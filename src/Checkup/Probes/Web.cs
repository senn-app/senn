using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Checkup.Crypto;
using Checkup.Outside;
using Checkup.Run;

namespace Checkup.Probes;

public sealed record Site(
    IReadOnlyList<string> ServerNames,
    IReadOnlyList<string> Listen, // Listen as "443 ssl" or "53 udp"
    // Upstreams as host:port, credentials stripped
    IReadOnlyList<string> Upstreams,
    bool Tls,
    string File
);

public sealed record Cert(
    string Endpoint,
    string Subject,
    IReadOnlyList<string> DnsNames,
    DateTimeOffset NotAfter,
    bool SelfSigned
);

public sealed record WebState(
    string WorkerUser,
    IReadOnlyList<Site> Sites,
    IReadOnlyList<Cert> Certs,
    IReadOnlyList<string> Unreadable
) : ProbeData
{
    /// <summary>How many targets we did not understand: made of variables, or not a plain address.</summary>
    public int UnknownTargets { get; init; }
}

/// <summary>What the web server fronts, from its files, and when the certificates on this server end.</summary>
internal sealed class Web(
    Web.Dialer dial,
    TimeSpan? dialTime = null,
    Func<bool>? hasTls = null,
    Func<ThisServer>? server = null
) : IProbe
{
    /// <summary>Asks an address for its certificate. Tests put their own here, so they never dial the machine they run on.</summary>
    internal delegate Task<X509Certificate2?> Dialer(Endpoint endpoint, CancellationToken ct);

    public Web()
        : this(Dial, hasTls: OpenSsl.IsThere, server: ThisServer.Now) { }

    private readonly Func<bool> _hasTls = hasTls ?? (() => true);

    private static readonly TimeSpan DialLimit = TimeSpan.FromSeconds(3);
    private readonly TimeSpan _allDials = dialTime ?? TimeSpan.FromSeconds(60);

    // 6443 is the door of a cluster: once its certificate has ended, nobody can manage the cluster.
    private static readonly int[] UsualPorts = [443, 6443, 8443];

    public string Id => "web";
    public string Title => "Sites the web server fronts, and when certificates end";

    public async Task<Observation> RunAsync(ProbeEnv env, CancellationToken ct)
    {
        var nginx = NginxConfig.Read(env.Root, ct);
        var ss = await env.Runner.RunAsync(new CommandId("ss.tcp"), ct);
        var (sight, why) = SightOf.Result(ss, "ss");
        var (listeners, unread) =
            sight == Sight.Seen ? HostListeners.ParseAll(ss, "tcp", new Dictionary<string, string>()) : ([], 0);

        var certs = new List<Cert>();
        var seen = new HashSet<(string, string)>();
        var silent = new List<string>();
        var notAsked = new List<string>();
        var withoutTls = new List<string>();
        var elsewhere = new List<string>();
        var here = server?.Invoke(); // null: a test that asks nobody
        var started = env.Clock.GetTimestamp();
        foreach (var endpoint in Endpoints(nginx.Sites, listeners))
        {
            var where = new IPEndPoint(endpoint.Address, endpoint.Port).ToString();
            if (here?.Has(endpoint.Address) == false)
            {
                elsewhere.Add(where);
                continue;
            }
            if (!_hasTls())
            {
                withoutTls.Add(where);
                continue;
            }
            if (env.Clock.GetElapsedTime(started) > _allDials)
            {
                notAsked.Add(where);
                continue;
            }
            using var certificate = await dial(endpoint, ct);
            if (certificate is null || !TryDescribe(where, certificate, out var cert))
            {
                silent.Add(where);
            }
            else if (seen.Add((where, certificate.Thumbprint)))
            {
                certs.Add(cert);
            }
        }

        // A certificate we did see is judged by what we saw. The others on the same port were not looked at.
        string[] looked = [.. certs.Select(Subject)];
        var gaps = new List<Gap>();
        void NoCertificate(string what, string because, List<string>? endpoints, string? unlock = null) =>
            gaps.Add(
                new Gap(what, because, "R-EXP-01", "R-EXP-02")
                {
                    Subjects = endpoints is null ? null : [.. endpoints.Distinct().Select(e => $"certificate/{e}/*")],
                    Except = looked,
                    Unlock = unlock,
                }
            );

        // Before all others: what we saw last time gets the first reason that fits, and with this one no port was asked at all.
        if (withoutTls.Count > 0)
        {
            NoCertificate(
                "some certificates",
                $"that needs OpenSSL (libssl), and we found none here that works, so we did not ask {Some(withoutTls)}",
                withoutTls,
                "To see them, install the package openssl. If libssl is there already, install the package it came from again."
            );
        }

        if (nginx.Unreadable.Count > 0)
        {
            var files =
                $"{nginx.Unreadable.Count} {(nginx.Unreadable.Count == 1 ? "file" : "files")} of the web server's configuration";
            var because =
                nginx.LikeSecrets == 0 ? "we could not read all that is in there"
                : nginx.LikeSecrets == nginx.Unreadable.Count ? "we do not open files that look like secrets"
                : "we could not read all of them, and do not open files that look like secrets";
            NoCertificate(files, because + ", so sites may be missing", null);
            if (nginx.WorkerUser == "")
            {
                gaps.Add(
                    new Gap(
                        "which account the web server works as",
                        "we did not find it, and it may be in a file we did not read",
                        "R-PRIV-05"
                    )
                );
            }
        }
        if (nginx.UnknownTargets > 0)
        {
            gaps.Add(
                new Gap(
                    "where some sites lead to",
                    $"we did not understand {nginx.UnknownTargets} {(nginx.UnknownTargets == 1 ? "target" : "targets")} in the web server's files (made of variables, or not a plain address)"
                )
                {
                    OnlyPart = true,
                }
            );
        }

        if (sight != Sight.Seen || unread > 0)
        {
            NoCertificate(
                "certificates on ports that the web server's files do not name",
                sight != Sight.Seen ? why : SightOf.UnreadLines(unread, "ss"),
                null
            );
        }

        if (elsewhere.Count > 0)
        {
            NoCertificate(
                "some certificates",
                $"we ask only this server, and could not tell whether {Some(elsewhere)} {(elsewhere.Distinct().Count() == 1 ? "belongs" : "belong")} to it: {(here!.OnCards is null ? "the system did not tell us its addresses" : "none of its network cards has " + (elsewhere.Distinct().Count() == 1 ? "that address" : "those addresses"))}",
                elsewhere
            );
        }

        if (silent.Count > 0)
        {
            NoCertificate("some certificates", $"we asked {Some(silent)} and got none", silent);
        }

        if (notAsked.Count > 0)
        {
            NoCertificate(
                "some certificates",
                $"we stopped after {_allDials.TotalSeconds:0} seconds, before we had asked {Some(notAsked)}",
                notAsked
            );
        }

        return new Observation(
            Id,
            Sight.Seen,
            null,
            null,
            env.Clock.GetUtcNow(),
            new WebState(nginx.WorkerUser, nginx.Sites, certs, nginx.Unreadable)
            {
                UnknownTargets = nginx.UnknownTargets,
            }
        )
        {
            Gaps = gaps,
        };
    }

    /// <summary>What a finding about this certificate is called. The rules use the same.</summary>
    internal static string Subject(Cert c) => $"certificate/{c.Endpoint}/{c.Subject}";

    private static string Some(IEnumerable<string> endpoints)
    {
        var all = endpoints.Distinct().ToList();
        return string.Join(", ", all.Take(5)) + (all.Count > 5 ? $" and {all.Count - 5} more" : "");
    }

    internal sealed record Endpoint(IPAddress Address, int Port, string Name);

    /// <summary>Each site is asked for by its first name, because one port can serve many certificates.</summary>
    internal static IEnumerable<Endpoint> Endpoints(IReadOnlyList<Site> sites, IEnumerable<Listener> listeners)
    {
        var fromSites = sites
            .SelectMany(s =>
                s.Listen.Where(l => l.EndsWith(" ssl"))
                    .Select(l =>
                        ParseListen(l[..^4]) is { } at ? new Endpoint(at.Address, at.Port, AskFor(s.ServerNames)) : null
                    )
            )
            .OfType<Endpoint>()
            .Distinct()
            .ToList();
        var named = fromSites.Select(e => (e.Address, e.Port)).ToHashSet();
        return fromSites.Concat(
            listeners
                .Where(l => l.Proto == "tcp" && UsualPorts.Contains(l.Port))
                .Select(l => Reachable(l.Addr) is { } a ? new Endpoint(a, l.Port, "") : null)
                .OfType<Endpoint>()
                .Where(e => !named.Contains((e.Address, e.Port)))
                .Distinct()
        );
    }

    private static (IPAddress Address, int Port)? ParseListen(string listen)
    {
        var colon = listen.LastIndexOf(':');
        var (host, port) =
            colon > listen.LastIndexOf(']') ? (listen[..colon], listen[(colon + 1)..])
            : listen.All(char.IsAsciiDigit) ? ("*", listen)
            : (listen, "443");
        return int.TryParse(port, out var p) && p is > 0 and <= 65535 && Reachable(host.Trim('[', ']')) is { } address
            ? (address, p)
            : null;
    }

    /// <summary>
    /// "All interfaces" is asked on loopback. For both families that is the IPv4 one, so that a port that is open
    /// on both is asked once.
    /// </summary>
    private static IPAddress? Reachable(string address) =>
        address switch
        {
            "*" or "0.0.0.0" or "::" => IPAddress.Loopback,
            "localhost" => IPAddress.Loopback,
            _ => IPAddress.TryParse(address, out var parsed) ? parsed : null,
        };

    private static string AskFor(IReadOnlyList<string> names) =>
        names.FirstOrDefault(n => n.Contains('.') && !n.StartsWith('~'))?.TrimStart('.') switch
        {
            null => "",
            ['*', .. var rest] => "www" + rest,
            var name => name,
        };

    internal static async Task<X509Certificate2?> Dial(Endpoint endpoint, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(DialLimit);
        try
        {
            using var client = new TcpClient(endpoint.Address.AddressFamily);
            await client.ConnectAsync(endpoint.Address, endpoint.Port, limit.Token);
            await using var tls = new SslStream(client.GetStream());
            await tls.AuthenticateAsClientAsync(
                new SslClientAuthenticationOptions
                {
                    TargetHost = endpoint.Name,
                    RemoteCertificateValidationCallback = (_, _, _, _) => true, // we only read the dates and send nothing
                    // .NET looks at the chain before it asks us, and would fetch a missing issuer from the internet.
                    CertificateChainPolicy = new X509ChainPolicy
                    {
                        DisableCertificateDownloads = true,
                        RevocationMode = X509RevocationMode.NoCheck,
                    },
                },
                limit.Token
            );
            return tls.RemoteCertificate is { } c ? X509CertificateLoader.LoadCertificate(c.GetRawCertData()) : null;
        }
        catch (Exception e)
            when (e is SocketException or IOException or AuthenticationException or CryptographicException
                || (e is OperationCanceledException && !ct.IsCancellationRequested)
            )
        {
            return null;
        }
    }

    /// <summary>False when the certificate is so broken that its names cannot be read.</summary>
    private static bool TryDescribe(string where, X509Certificate2 c, [NotNullWhen(true)] out Cert? cert)
    {
        try
        {
            cert = Describe(where, c);
            return true;
        }
        catch (CryptographicException)
        {
            cert = null;
            return false;
        }
    }

    private static Cert Describe(string where, X509Certificate2 c) =>
        new(
            where,
            c.Subject,
            [.. c.Extensions.OfType<X509SubjectAlternativeNameExtension>().SelectMany(e => e.EnumerateDnsNames())],
            new DateTimeOffset(c.NotAfter.ToUniversalTime()),
            c.SubjectName.RawData.AsSpan().SequenceEqual(c.IssuerName.RawData)
        );
}
