using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using Checkup.Crypto;
using Checkup.Notes;
using Checkup.Plugins;

namespace Checkup.Outside;

/// <summary>One request, and how much of it we are ready to wait for and to read.</summary>
internal sealed record Errand(HttpMethod Method, Uri To, TimeSpan Limit, int MostRead)
{
    public byte[]? Body { get; init; }
    public string BodyType { get; init; } = "application/json";
    public AuthenticationHeaderValue? Key { get; init; }

    /// <summary>What we call ourselves. null: nothing is said.</summary>
    public string? UserAgent { get; init; }
}

/// <summary>How a request ended. NotAllowed: this door does not lead there. NotProven: its certificate did not pass. TooLong: there was more than we read.</summary>
internal enum Came
{
    Answered,
    NotAllowed,
    NoLibssl,
    NobodyThere,
    NotProven,
    Broke,
    TooSlow,
    TooLong,
}

/// <param name="Status">0 when there was none.</param>
/// <param name="Body">Only of an answer that says yes (2xx). What another one says stays unread.</param>
internal sealed record Brought(Came How, int Status, byte[] Body)
{
    /// <summary>Whether there was a connection to send it on. Without one it did not leave, however long we waited.</summary>
    public bool Connected { get; init; } = true;

    public bool Left =>
        Connected && How is not (Came.NotAllowed or Came.NoLibssl or Came.NobodyThere or Came.NotProven);
}

/// <summary>
/// The one door to the outside: nothing else in Senn asks anybody beyond this server. Each door belongs to somebody and leads
/// nowhere else, whoever holds it and wherever it is used. That of a plugin leads to the hosts on its label, by https. The
/// other kind leads to one address that a person named: by https, or by http on this machine. There is none for everywhere.
/// One try, no redirect, no proxy, no cookies, and nothing fetched on the side.
/// </summary>
internal sealed record Door
{
    private readonly Func<Uri, bool> _leadsTo;
    private readonly bool _isOfPlugin;

    private Door(Func<Uri, bool> leadsTo, bool isOfPlugin) => (_leadsTo, _isOfPlugin) = (leadsTo, isOfPlugin);

    /// <summary>The core hands it to the plugin. What the plugin asks for beside its label is remembered.</summary>
    public static Door Of(Asker plugin) => new(plugin.MayAsk, true);

    /// <summary>Only for the address in what a person typed after "judge use". A test names who calls this.</summary>
    public static Door ToWhatAPersonNamed(Uri address) =>
        new(
            to => MayPerson(to) && (to.Scheme, to.Host, to.Port) == (address.Scheme, address.Host, address.Port),
            false
        );

    /// <summary>A plugin asks something small. What it wants beyond this is cut down to it.</summary>
    private const int MostForPlugin = 64 << 10;
    internal TimeSpan ForPlugin { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>For tests: whether we can speak TLS, where a host really is, and whose signature counts in the place of the usual ones.</summary>
    internal Func<bool> HasTls { get; init; } = OpenSsl.IsThere;
    internal Func<DnsEndPoint, CancellationToken, ValueTask<Stream>>? Connect { get; init; }
    internal X509Certificate2? Trusted { get; init; }

    /// <summary>In plain words why this address cannot be asked from here, or null.</summary>
    public static string? CannotAsk(Uri to) =>
        NeedsTls(to) && !OpenSsl.IsThere() ? Wording.Say("opinion.why.no_libssl") : null;

    /// <summary>By what is written, before any lookup. A name that only begins like this machine is another machine.</summary>
    public static bool IsThisMachine(Uri uri) =>
        uri.Host == "localhost" || IPAddress.TryParse(uri.DnsSafeHost, out var ip) && IPAddress.IsLoopback(ip);

    private static bool NeedsTls(Uri to) => to.Scheme == Uri.UriSchemeHttps;

    private static bool MayPerson(Uri to) =>
        to.UserInfo == "" && (NeedsTls(to) || to.Scheme == Uri.UriSchemeHttp && IsThisMachine(to));

    /// <summary>Only a stop throws. Everything else is an answer.</summary>
    public async Task<Brought> AskAsync(Errand it, CancellationToken ct)
    {
        if (!it.To.IsAbsoluteUri || !_leadsTo(it.To))
        {
            return new(Came.NotAllowed, 0, []);
        }

        if (NeedsTls(it.To) && !HasTls())
        {
            return new(Came.NoLibssl, 0, []);
        }

        var (time, most) = !_isOfPlugin
            ? (it.Limit, it.MostRead)
            : (it.Limit < ForPlugin ? it.Limit : ForPlugin, Math.Min(it.MostRead, MostForPlugin));
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(time);
        var (status, connected, proven, open) = (0, 0, true, false);
        // .NET asks again by itself, up to three times, when somebody hangs up without a word.
        ValueTask<Stream> Once(DnsEndPoint at, CancellationToken stop) =>
            connected++ == 0 ? ConnectAsync(at, stop) : throw new IOException("one try");
        try
        {
            using var request = new HttpRequestMessage(it.Method, it.To);
            if (it.Body is { } body)
            {
                request.Content = new ByteArrayContent(body) { Headers = { ContentType = new(it.BodyType) } };
            }

            request.Headers.Authorization = it.Key;
            if (it.UserAgent is { } name)
            {
                request.Headers.UserAgent.ParseAdd(name);
            }

            using var http = new HttpMessageInvoker(Handler(Once, () => proven = false, () => open = true)); // a new one each time, so no connection is left over from before
            using var response = await http.SendAsync(request, limit.Token);
            status = (int)response.StatusCode;
            if (!response.IsSuccessStatusCode)
            {
                return new(Came.Answered, status, []);
            }

            await using var stream = await response.Content.ReadAsStreamAsync(limit.Token);
            var room = new byte[most + 1];
            var length = await stream.ReadAtLeastAsync(room, room.Length, throwOnEndOfStream: false, limit.Token);
            return new(length > most ? Came.TooLong : Came.Answered, status, room[..length]);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new(Came.TooSlow, status, []) { Connected = open };
        }
        catch (Exception e) when (e is HttpRequestException or IOException)
        {
            var nobody =
                connected < 2
                && e
                    is HttpRequestException
                    {
                        HttpRequestError: HttpRequestError.ConnectionError
                            or HttpRequestError.NameResolutionError
                            or HttpRequestError.SecureConnectionError
                    };
            return new(
                !proven ? Came.NotProven
                    : nobody ? Came.NobodyThere
                    : Came.Broke,
                status,
                []
            )
            {
                Connected = open,
            };
        }
    }

    private SocketsHttpHandler Handler(
        Func<DnsEndPoint, CancellationToken, ValueTask<Stream>> connect,
        Action notProven,
        Action open
    )
    {
        // A certificate may name an address where its issuer can be fetched. .NET would go there, and that is somebody nobody named.
        var chain = new X509ChainPolicy
        {
            DisableCertificateDownloads = true,
            RevocationMode = X509RevocationMode.NoCheck,
        };
        if (Trusted is not null)
        {
            chain.TrustMode = X509ChainTrustMode.CustomRootTrust;
            chain.CustomTrustStore.Add(Trusted);
        }
        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            UseCookies = false,
            ActivityHeadersPropagator = null, // it would add a number that joins two requests
            // what we do not read, we do not fetch either
            MaxResponseDrainSize = 0,
            ResponseDrainTimeout = TimeSpan.Zero,
            SslOptions = new SslClientAuthenticationOptions
            {
                CertificateChainPolicy = chain,
                RemoteCertificateValidationCallback = (_, _, _, errors) =>
                {
                    if (errors != SslPolicyErrors.None)
                    {
                        notProven(); // .NET would only say that something went wrong
                    }

                    return errors == SslPolicyErrors.None;
                },
            },
            ConnectCallback = (c, ct) => connect(c.DnsEndPoint, ct),
            PlaintextStreamFilter = (c, _) => // asked when the certificate has passed, right before the request goes
            {
                open();
                return ValueTask.FromResult(c.PlaintextStream);
            },
        };
    }

    /// <summary>Nobody is asked where "localhost" is: it could be told to be elsewhere, and without TLS nobody would notice.</summary>
    private async ValueTask<Stream> ConnectAsync(DnsEndPoint to, CancellationToken ct)
    {
        if (Connect is { } other)
        {
            return await other(to, ct);
        }

        EndPoint[] all =
            to.Host == "localhost"
                ? [new IPEndPoint(IPAddress.Loopback, to.Port), new IPEndPoint(IPAddress.IPv6Loopback, to.Port)]
            : IPAddress.TryParse(to.Host, out var one) ? [new IPEndPoint(one, to.Port)]
            : [to];
        for (var i = 0; ; i++)
        {
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true }; // for both kinds of address
            try
            {
                await socket.ConnectAsync(all[i], ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException) when (i + 1 < all.Length)
            {
                socket.Dispose();
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }
    }
}
