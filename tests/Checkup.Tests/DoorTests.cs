using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using Checkup.Outside;
using Checkup.Plugins;
using Checkup.Probes;
using Checkup.Tests.Support;
using Microsoft.AspNetCore.Http;

namespace Checkup.Tests;

/// <summary>The one door to the outside. Every server in here is made up, on this machine, and no name is looked up.</summary>
public class DoorTests
{
    private const string Host = "asked.example.org";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A root, and a certificate that it signed. With an address for the issuer, when somebody should be tempted to fetch it.</summary>
    internal sealed class Papers : IDisposable
    {
        public X509Certificate2 Root { get; }
        public X509Certificate2 Own { get; }

        public Papers(string? issuerAt = null, bool between = false, bool isLocalhost = true, string host = Host)
        {
            var (from, to) = (DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(9));
            X509Certificate2 Signed(string name, X509Certificate2? by, bool signs)
            {
                using var key = RSA.Create(2048);
                var request = new CertificateRequest(
                    "CN=" + name,
                    key,
                    HashAlgorithmName.SHA256,
                    RSASignaturePadding.Pkcs1
                );
                request.CertificateExtensions.Add(new X509BasicConstraintsExtension(signs, false, 0, true));
                if (!signs)
                {
                    var names = new SubjectAlternativeNameBuilder();
                    names.AddDnsName(host);
                    if (isLocalhost)
                    {
                        names.AddDnsName("localhost");
                    }

                    request.CertificateExtensions.Add(names.Build());
                    if (issuerAt is not null)
                    {
                        request.CertificateExtensions.Add(new X509AuthorityInformationAccessExtension([], [issuerAt]));
                    }
                }
                using var made = by is null
                    ? request.CreateSelfSigned(from, to)
                    : request.Create(by, from, to, RandomNumberGenerator.GetBytes(8)).CopyWithPrivateKey(key);
                return X509CertificateLoader.LoadPkcs12(
                    made.Export(X509ContentType.Pkcs12),
                    null,
                    X509KeyStorageFlags.Exportable
                );
            }
            Root = Signed("Made-up root", null, true);
            using var middle = between ? Signed("Made-up middle", Root, true) : null;
            Own = Signed("made-up", middle ?? Root, false);
        }

        public void Dispose()
        {
            Root.Dispose();
            Own.Dispose();
        }
    }

    /// <summary>To exactly the address that somebody named.</summary>
    private static Door Named(string url) => Door.ToWhatAPersonNamed(new Uri(url));

    private static Func<Door, Door> Nowhere =>
        door => door with { Connect = (_, _) => throw new InvalidOperationException("asked") };

    /// <summary>Makes a door lead every name to this server, and counts how often somebody goes through.</summary>
    private static Func<Door, Door> To(string url, X509Certificate2? trusted, ConcurrentQueue<string> went) =>
        door =>
            door with
            {
                Trusted = trusted,
                Connect = async (at, ct) =>
                {
                    went.Enqueue($"{at.Host}:{at.Port}");
                    var client = new TcpClient();
                    await client.ConnectAsync(IPAddress.Loopback, new Uri(url).Port, ct);
                    return client.GetStream();
                },
            };

    private static Errand Get(string url, double seconds = 20, int most = 1000) =>
        new(HttpMethod.Get, new Uri(url), TimeSpan.FromSeconds(seconds), most);

    private static async Task<(Brought Brought, Asker Asker)> AsPlugin(
        Func<Door, Door> way,
        Errand it,
        CancellationToken? ct = null
    )
    {
        var asker = Asker.Of(MadeUpPlugins.Asks);
        return (await way(Door.Of(asker)).AskAsync(it, ct ?? Ct), asker);
    }

    [Fact]
    public async Task APluginGetsThroughToTheHostOnItsLabel()
    {
        using var papers = new Papers();
        await using var server = await LoopbackHttpServer.Start(
            (c, _) =>
            {
                c.Response.Headers.SetCookie = "who=you";
                return c.Response.WriteAsync("0.3.1");
            },
            papers.Own
        );
        var went = new ConcurrentQueue<string>();
        using var somebodyCounts = new Activity("a visit").Start(); // .NET would pass its number on
        var door = To(server.Url, papers.Root, went);
        for (var i = 0; i < 2; i++)
        {
            var (brought, asker) = await AsPlugin(
                door,
                Get($"https://{Host}/made-up?x=1") with
                {
                    UserAgent = "made-up/1",
                }
            );
            Assert.Equal(
                (Came.Answered, 200, "0.3.1", true),
                (brought.How, brought.Status, Encoding.UTF8.GetString(brought.Body), brought.Left)
            );
            Assert.Empty(asker.Refused);
        }
        Assert.Equal([$"{Host}:443", $"{Host}:443"], went);
        // Nothing but this: no cookie, no number, no word about the system.
        Assert.All(server.Requests, r =>
            Assert.Equal(["Host: " + Host, "User-Agent: made-up/1"], r.Headers.Order(StringComparer.Ordinal))
        );
    }

    [Theory]
    [InlineData("https://other.example.org/", "a request to other.example.org")]
    [InlineData("https://www.asked.example.org/", "a request to www.asked.example.org")]
    [InlineData("https://asked.example.org.example.net/", "a request to asked.example.org.example.net")]
    [InlineData("https://asked.example.org./", "a request to asked.example.org.")]
    [InlineData("http://asked.example.org/", "a request to asked.example.org")]
    [InlineData("https://asked.example.org:8443/", "a request to asked.example.org")]
    [InlineData("https://asked.example.org@other.example.org/", "a request to other.example.org")]
    [InlineData("https://anna:secret@asked.example.org/", "a request to asked.example.org")]
    [InlineData("http://127.0.0.1:1/", "a request to 127.0.0.1")]
    [InlineData("http://localhost:1/", "a request to localhost")]
    [InlineData("file:///etc/hostname", "a request to nobody")]
    public async Task APluginGetsNowhereElse(string url, string refused)
    {
        var (brought, asker) = await AsPlugin(Nowhere, Get(url));
        Assert.Equal((Came.NotAllowed, 0, false), (brought.How, brought.Status, brought.Left));
        Assert.Equal([refused], asker.Refused); // and the visit says so
    }

    /// <summary>The core asks what a person named. In the open only on this machine.</summary>
    [Theory]
    [InlineData("http://192.0.2.1/")]
    [InlineData("http://example.org/")]
    [InlineData("http://localhost.example.org/")]
    [InlineData("http://127.0.0.1.example.org/")]
    [InlineData("http://0.0.0.0/")]
    [InlineData("https://anna:secret@example.org/")]
    [InlineData("ftp://127.0.0.1/")]
    public async Task InTheOpenOnlyOnThisMachine(string url) =>
        Assert.Equal(Came.NotAllowed, (await Nowhere(Named(url)).AskAsync(Get(url), Ct)).How);

    /// <summary>Nobody is asked where that is. It may stand on either of the two addresses.</summary>
    [Fact]
    public async Task LocalhostIsThisMachine()
    {
        foreach (var address in new[] { IPAddress.Loopback, IPAddress.IPv6Loopback })
        {
            using var listener = new TcpListener(address, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var serving = Task.Run(
                async () =>
                {
                    using var client = await listener.AcceptTcpClientAsync(Ct);
                    var read = new byte[4096];
                    _ = await client.GetStream().ReadAsync(read, Ct);
                    await client
                        .GetStream()
                        .WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 2\r\n\r\nok"u8.ToArray(), Ct);
                },
                Ct
            );
            var brought = await Named($"http://localhost:{port}/").AskAsync(Get($"http://localhost:{port}/"), Ct);
            Assert.Equal((Came.Answered, "ok"), (brought.How, Encoding.UTF8.GetString(brought.Body)));
            await serving;
        }
    }

    [Theory]
    [InlineData(301)]
    [InlineData(302)]
    [InlineData(307)]
    [InlineData(308)]
    public async Task ARedirectIsNotFollowed(int status)
    {
        using var papers = new Papers();
        await using var other = await LoopbackHttpServer.Start((c, _) => c.Response.WriteAsync("here"));
        await using var server = await LoopbackHttpServer.Start(
            (c, _) =>
            {
                c.Response.StatusCode = status;
                c.Response.Headers.Location = c.Request.Path == "/away" ? other.Url : "/hello/"; // the same host counts too: one try
                return c.Response.WriteAsync("moved");
            },
            papers.Own
        );
        foreach (var path in new[] { "away", "hello" })
        {
            var went = new ConcurrentQueue<string>();
            var brought = await To(server.Url, papers.Root, went)(Named($"https://{Host}/"))
                .AskAsync(Get($"https://{Host}/{path}"), Ct);
            Assert.Equal((Came.Answered, status, 0), (brought.How, brought.Status, brought.Body.Length)); // what it says beside is not read
            Assert.Single(went);
        }
        Assert.Equal(2, server.Requests.Count);
        Assert.Empty(other.Requests);
    }

    [Fact]
    public async Task ThereIsOneTry()
    {
        var went = new ConcurrentQueue<string>();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var url = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/";
        // The first is answered and stays open: .NET would use it again. The others hang up without a word: .NET would ask three times more.
        var serving = Task.Run(
            async () =>
            {
                for (var i = 0; ; i++)
                {
                    using var client = await listener.AcceptTcpClientAsync(Ct);
                    var read = new byte[4096];
                    while (await client.GetStream().ReadAsync(read, Ct) > 0 && i == 0 && went.Count < 2)
                    {
                        await client
                            .GetStream()
                            .WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 2\r\n\r\nok"u8.ToArray(), Ct);
                    }
                }
            },
            Ct
        );
        var door = To(url, null, went)(Named(url));
        Assert.Equal(Came.Answered, (await door.AskAsync(Get(url), Ct)).How);
        var second = await door.AskAsync(Get(url), Ct);
        Assert.Equal((Came.Broke, true), (second.How, second.Left));
        Assert.Equal(2, went.Count);
        Assert.False(serving.IsCompletedSuccessfully);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ItWaitsOnlySoLong(bool afterTheHead)
    {
        await using var server = await LoopbackHttpServer.Start(
            async (c, _) =>
            {
                if (afterTheHead)
                {
                    await c.Response.WriteAsync("a");
                    await c.Response.Body.FlushAsync();
                }
                await Task.Delay(TimeSpan.FromSeconds(30), c.RequestAborted)
                    .ContinueWith(_ => { }, TaskScheduler.Default);
            }
        );
        var took = Stopwatch.StartNew();
        var brought = await Named(server.Url).AskAsync(Get(server.Url, seconds: 0.5), Ct);
        Assert.Equal((Came.TooSlow, afterTheHead ? 200 : 0), (brought.How, brought.Status));
        Assert.InRange(took.Elapsed.TotalSeconds, 0.4, 10);

        using var stop = new CancellationTokenSource(300);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Named(server.Url).AskAsync(Get(server.Url), stop.Token)
        ); // a stop is no answer
    }

    [Fact]
    public async Task ItReadsOnlySoMuch()
    {
        using var papers = new Papers();
        await using var server = await LoopbackHttpServer.Start(
            async (c, _) =>
            {
                for (var i = 0; i < 1000 && !c.RequestAborted.IsCancellationRequested; i++)
                {
                    await c
                        .Response.Body.WriteAsync(new byte[1024], c.RequestAborted)
                        .AsTask()
                        .ContinueWith(_ => { }, TaskScheduler.Default);
                }
            },
            papers.Own
        );
        var door = To(server.Url, papers.Root, []);
        Assert.Equal(
            (Came.TooLong, 1001),
            await door(Named($"https://{Host}/")).AskAsync(Get($"https://{Host}/"), Ct) is var r
                ? (r.How, r.Body.Length)
                : default
        );
        // A plugin cannot ask for more than we give to one.
        Assert.Equal(
            (Came.TooLong, (64 << 10) + 1),
            (await AsPlugin(door, Get($"https://{Host}/", most: 10_000_000))).Brought is var p
                ? (p.How, p.Body.Length)
                : default
        );
        // As much as it may be is not too much.
        await using var exact = await LoopbackHttpServer.Start((c, _) => c.Response.WriteAsync(new string('a', 1000)));
        Assert.Equal(
            (Came.Answered, 1000),
            await Named(exact.Url).AskAsync(Get(exact.Url), Ct) is var e ? (e.How, e.Body.Length) : default
        );
    }

    [Fact]
    public async Task APluginWaitsNoLongerThanWeLetIt()
    {
        Assert.Equal(TimeSpan.FromSeconds(10), Named("https://example.org/").ForPlugin);
        using var papers = new Papers();
        await using var server = await LoopbackHttpServer.Start(
            (c, _) =>
                Task.Delay(TimeSpan.FromSeconds(30), c.RequestAborted).ContinueWith(_ => { }, TaskScheduler.Default),
            papers.Own
        );
        var to = To(server.Url, papers.Root, []);
        var took = Stopwatch.StartNew();
        Assert.Equal(
            Came.TooSlow,
            (
                await AsPlugin(
                    door => to(door) with { ForPlugin = TimeSpan.FromSeconds(0.5) },
                    Get($"https://{Host}/", seconds: 3600)
                )
            )
                .Brought
                .How
        );
        Assert.InRange(took.Elapsed.TotalSeconds, 0.4, 10);
    }

    [Fact]
    public async Task WithoutLibsslNobodyIsAsked()
    {
        Door Way(Door door) => Nowhere(door) with { HasTls = () => false };
        Assert.Equal(
            (Came.NoLibssl, false),
            (await AsPlugin(Way, Get($"https://{Host}/"))).Brought is var r ? (r.How, r.Left) : default
        );
        Assert.Equal(
            Came.NoLibssl,
            (await Way(Named("https://example.org/")).AskAsync(Get("https://example.org/"), Ct)).How
        );
        // The library is looked for only when it is needed.
        await using var server = await LoopbackHttpServer.Start((c, _) => c.Response.WriteAsync("ok"));
        Assert.Equal(
            Came.Answered,
            (
                await (Named(server.Url) with { HasTls = () => throw new InvalidOperationException() }).AskAsync(
                    Get(server.Url),
                    Ct
                )
            ).How
        );
        Assert.Null(Door.CannotAsk(new Uri("https://example.org/"))); // this machine has it
    }

    /// <summary>Whoever cannot show who they are gets nothing from us.</summary>
    [Fact]
    public async Task ACertificateMustBeGood()
    {
        using var papers = new Papers();
        await using var server = await LoopbackHttpServer.Start((c, _) => c.Response.WriteAsync("ok"), papers.Own);
        foreach (
            var (url, trusted) in new[] { ($"https://{Host}/", null), ("https://other.example.org/", papers.Root) }
        )
        {
            Assert.Equal(
                (Came.NotProven, false),
                await To(server.Url, trusted, [])(Named(url)).AskAsync(Get(url), Ct) is var r
                    ? (r.How, r.Left)
                    : default
            );
        }

        Assert.Empty(server.Requests);
        // Somebody who speaks no TLS at all has no bad certificate.
        await using var plain = await LoopbackHttpServer.Start((c, _) => c.Response.WriteAsync("ok"));
        Assert.Equal(
            Came.NobodyThere,
            (await To(plain.Url, null, [])(Named($"https://{Host}/")).AskAsync(Get($"https://{Host}/"), Ct)).How
        );
    }

    /// <summary>
    /// The whole program with a second opinion over https, started where a proxy is named. In the second round the server
    /// does not send who signed its certificate, and the certificate says where to fetch that.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OverHttpsNobodyElseIsAsked(bool issuerIsMissing)
    {
        await using var other = await LoopbackHttpServer.Start(
            (c, _) =>
            {
                c.Response.StatusCode = 404;
                return Task.CompletedTask;
            }
        );
        using var papers = new Papers(other.Url + "/issuer.crt", between: issuerIsMissing);
        await using var server = await LoopbackHttpServer.Start((c, _) => c.Response.WriteAsync("{}"), papers.Own);
        using var data = TempTree.OnlyOurs();
        var root = data.Add("root.pem", papers.Root.ExportCertificatePem());
        var url = server.Url.Replace("127.0.0.1", "localhost");
        var proxy = other.Url[..^3];
        async Task<string> Senn(params string[] args)
        {
            using var senn = OpinionTests.Senn(
                $"export SSL_CERT_FILE='{root}' SSL_CERT_DIR=/nonexistent https_proxy={proxy} HTTPS_PROXY={proxy} all_proxy={proxy} ALL_PROXY={proxy} no_proxy= NO_PROXY=; exec \"$@\" 2>&1",
                [.. args, "--data", Path.Combine(data.Root, "data")]
            );
            var said = await senn.StandardOutput.ReadToEndAsync(Ct);
            await senn.WaitForExitAsync(Ct);
            return said;
        }
        await Senn("judge", "use", "http", "--url", url, "--model", "m");
        var said = await Senn("judge", "try");
        Assert.Contains(
            "There is no answer we can use: "
                + (
                    issuerIsMissing
                        ? "its certificate did not pass our check. It must be one that this server trusts and come with its whole chain, because we do not fetch a missing part."
                        : "the answer had other"
                ),
            said
        );
        Assert.Equal(issuerIsMissing ? 0 : 1, server.Requests.Count);
        Assert.Empty(other.Requests);
    }

    /// <summary>A door leads where it was made to lead, whoever holds it. There is no other way to get one.</summary>
    [Fact]
    public async Task ADoorLeadsOnlyWhereItWasMadeToLead()
    {
        Assert.Empty(typeof(Door).GetConstructors(BindingFlags.Instance | BindingFlags.Public));
        foreach (
            var other in new[]
            {
                "https://example.org:8443/",
                "http://example.org/",
                "https://www.example.org/",
                "https://example.com/",
                "http://127.0.0.1:1/",
            }
        )
        {
            Assert.Equal(Came.NotAllowed, (await Nowhere(Named("https://example.org/")).AskAsync(Get(other), Ct)).How);
        }
        // Who makes one: see WaysOutTests.WhoMakesADoorOrAJudgeIsKnown.
    }

    /// <summary>"localhost" goes to this machine without a lookup. Who answers there still has to show that name.</summary>
    [Fact]
    public async Task AWrongNameIsNotTakenOnThisMachineEither()
    {
        using var papers = new Papers(isLocalhost: false);
        await using var server = await LoopbackHttpServer.Start((c, _) => c.Response.WriteAsync("ok"), papers.Own);
        var url = $"https://localhost:{new Uri(server.Url).Port}/";
        Assert.Equal(
            (Came.NotProven, false),
            await (Named(url) with { Trusted = papers.Root }).AskAsync(Get(url), Ct) is var r
                ? (r.How, r.Left)
                : default
        );
        Assert.Empty(server.Requests);
    }

    private sealed class Probing(string id, Action<ProbeEnv> look) : IProbe
    {
        public string Id => id;
        public string Title => id;

        public Task<Observation> RunAsync(ProbeEnv env, CancellationToken ct)
        {
            look(env);
            return Task.FromResult(new Observation(id, Sight.NotPresent, "made up", null, env.Clock.GetUtcNow(), null));
        }
    }

    /// <summary>The check of a plugin gets a door that leads to the hosts on its label. Our own checks get none.</summary>
    [Fact]
    public async Task TheCheckOfAPluginGetsItsDoor()
    {
        var plugin = MadeUpPlugins.ByItself with
        {
            Label = MadeUpPlugins.ByItself.Label with { Sends = Place.Address, Hosts = [Host] },
        };
        var doors = new Dictionary<string, Door?>();
        IProbe[] probes =
        [
            .. new[] { "host.basics", MadeUpPlugins.Probe }.Select(id => new Probing(id, env => doors[id] = env.Door)),
        ];
        using var data = TempTree.OnlyOurs();
        using var tree = new TempTree();
        Assert.Equal(
            0,
            (
                await CheckupCommand.VisitAsync(
                    new CheckupOptions(data.Root, null, TestProbes.NoSocket, tree.Root, "-"),
                    TextWriter.Null,
                    (_, _) => MadeUpServer.NoPort(),
                    new FixedClock(),
                    probes,
                    Ct,
                    plugins: [.. PluginList.All, plugin]
                )
            ).Code
        );
        Assert.Null(doors["host.basics"]);
        var door = doors[MadeUpPlugins.Probe]! with { Connect = (_, _) => throw new SocketException() };
        Assert.Equal(Came.NobodyThere, (await door.AskAsync(Get($"https://{Host}/"), Ct)).How);
        Assert.Equal(Came.NotAllowed, (await door.AskAsync(Get("https://other.example.org/"), Ct)).How);
    }

    /// <summary>Code of a plugin that the core did not start as such, or that stepped out of what the core can follow. It has only the door it was given.</summary>
    [Theory]
    [InlineData("straight")]
    [InlineData("beside")]
    [InlineData("without the flow")]
    [InlineData("on a thread")]
    public async Task HoweverAPluginRunsItsDoorIsTheSame(string how)
    {
        var asker = Asker.Of(MadeUpPlugins.Asks);
        var door = Nowhere(Door.Of(asker));
        Task<Brought> Ask() => door.AskAsync(Get("https://nobody-named-this.example.net/"), Ct);
        async Task<Brought> WithoutTheFlow()
        {
            Task<Brought> asking;
            using (ExecutionContext.SuppressFlow())
            {
                asking = Task.Run(Ask);
            }

            return await asking;
        }
        var brought = await asker.RunAsync(() =>
            how switch
            {
                "beside" => Task.Run(Ask),
                "without the flow" => WithoutTheFlow(),
                "on a thread" => Task.Factory.StartNew(
                    () => Ask().GetAwaiter().GetResult(),
                    Ct,
                    TaskCreationOptions.LongRunning,
                    TaskScheduler.Default
                ),
                _ => Ask(),
            }
        );
        Assert.Equal(Came.NotAllowed, brought.How);
        Assert.Equal(["a request to nobody-named-this.example.net"], asker.Refused);
    }

    /// <summary>.NET says when it looks a name up. This hears it only for what the test itself does.</summary>
    private sealed class Lookups : System.Diagnostics.Tracing.EventListener
    {
        private static readonly AsyncLocal<ConcurrentQueue<string>?> Mine = new();
        public ConcurrentQueue<string> Names { get; } = new();

        public void Hear() => Mine.Value = Names;

        protected override void OnEventSourceCreated(System.Diagnostics.Tracing.EventSource source)
        {
            if (source.Name == "System.Net.NameResolution")
            {
                EnableEvents(source, System.Diagnostics.Tracing.EventLevel.Informational);
            }
        }

        protected override void OnEventWritten(System.Diagnostics.Tracing.EventWrittenEventArgs e)
        {
            if (e.EventName == "ResolutionStart")
            {
                Mine.Value?.Enqueue((string)e.Payload![0]!);
            }
        }
    }

    [Theory]
    [InlineData("http")]
    [InlineData("https")]
    public async Task NobodyIsAskedWhereLocalhostIs(string scheme)
    {
        using var heard = new Lookups();
        heard.Hear();
        using var papers = new Papers();
        await using var server = await LoopbackHttpServer.Start(
            (c, _) => c.Response.WriteAsync("ok"),
            scheme == "https" ? papers.Own : null
        );
        var url = $"{scheme}://localhost:{new Uri(server.Url).Port}/";
        Assert.Equal(Came.Answered, (await (Named(url) with { Trusted = papers.Root }).AskAsync(Get(url), Ct)).How);
        Assert.Empty(heard.Names);
        await System.Net.Dns.GetHostAddressesAsync("localhost", Ct); // it would have been heard. This name is in a file of this machine
        Assert.Equal(["localhost"], heard.Names);
    }

    /// <summary>What an answer that says no says beside that is not read, and nobody waits for it. A connection is closed at once.</summary>
    [Fact]
    public async Task WhatWeDoNotReadIsNotFetched()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var url = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/";
        var serving = Task.Run(
            async () =>
            {
                using var client = await listener.AcceptTcpClientAsync(Ct);
                var stream = client.GetStream();
                _ = await stream.ReadAsync(new byte[4096], Ct);
                await stream.WriteAsync("HTTP/1.1 404 Not Found\r\nContent-Length: 100000\r\n\r\nno"u8.ToArray(), Ct);
                var open = Stopwatch.StartNew();
                try
                {
                    while (await stream.ReadAsync(new byte[10], Ct) > 0) { }
                }
                catch (IOException) { }
                return open.Elapsed;
            },
            Ct
        );
        Assert.Equal(
            (Came.Answered, 404, 0),
            await Named(url).AskAsync(Get(url), Ct) is var r ? (r.How, r.Status, r.Body.Length) : default
        );
        Assert.InRange((await serving).TotalSeconds, 0, 1);
    }

    private static readonly string[] Harmless =
    [
        "IPAddress",
        "IPEndPoint",
        "EndPoint",
        "IPNetwork",
        "HttpMethod",
        "HttpStatusCode",
        "NetworkInterface",
        "NetworkInformationException",
        "UnicastIPAddressInformation",
        "SocketException",
        "SocketError",
        "AuthenticationException",
    ];

    /// <summary>Every type of .NET that has to do with a network, by name. So a way that nobody thought of is in here too.</summary>
    private static Regex Network()
    {
        string[] libraries =
        [
            "Http",
            "Http.Json",
            "Sockets",
            "Security",
            "NameResolution",
            "Ping",
            "Requests",
            "WebClient",
            "WebSockets",
            "WebSockets.Client",
            "Quic",
            "Mail",
            "HttpListener",
            "NetworkInformation",
            "ServicePoint",
            "Primitives",
            "WebProxy",
        ];
        var names = libraries
            .SelectMany(l =>
                Assembly.Load("System.Net." + l) is var it ? it.GetExportedTypes().Concat(it.GetForwardedTypes()) : []
            )
            .Where(t => !t.IsNested && t.Namespace?.StartsWith("System.Net") == true)
            .Select(t => t.Name.Split('`')[0])
            .Append("NamedPipeClientStream")
            .Append("X509Chain")
            .Except(Harmless)
            .Distinct()
            .ToArray();
        Assert.True(names.Length > 150, $"only {names.Length} names");
        return new Regex(
            $@"\b({string.Join('|', names)})\b(?!\s*=>)|\.Verify\(\)|\bSystem\s*\.\s*Net\s*\.\s*(Http|Sockets|Security|Mail|WebSockets|Quic)\b|\bGet(String|Stream|ByteArray)Async\(|""connect"""
        );
    }

    /// <summary>Who opens a connection. A new place goes through the door, or gets a line here with where it goes.</summary>
    [Fact]
    public void OnlyThesePlacesOpenAConnection()
    {
        var network = Network();
        string[] Places(IEnumerable<Sources.Source> sources) =>
            [.. sources.Where(s => network.IsMatch(s.Text)).Select(s => s.Name).Order(StringComparer.Ordinal)];
        string[] known =
        [
            "Outside/Door.cs",
            "Probes/Docker.cs", // the Docker socket, a file on this server
            "Probes/Web.cs", // this server's own ports, see ThisServer
        ];
        Assert.True(
            known.SequenceEqual(Places(Sources.All())),
            string.Join(
                '\n',
                Sources
                    .All()
                    .Where(s => !known.Contains(s.Name))
                    .SelectMany(s => network.Matches(s.Text).Select(m => $"{s.Name}: {m.Value}").Distinct())
            )
        );
        foreach (
            var way in new[]
            {
                "new HttpClient()",
                "new TcpClient(host, 443)",
                "new Socket(SocketType.Stream, ProtocolType.Tcp)",
                "Dns.GetHostEntry(host)",
                "new Ping().Send(host)",
                "WebRequest.Create(url)",
                "new ClientWebSocket()",
                "new SmtpClient(host)",
                "QuicConnection.ConnectAsync(o)",
                "new UdpClient()",
                "http.GetStringAsync(url)",
                "chain.Build(c); X509Chain x",
                "new HttpMessageInvoker(h)",
            }
        )
        {
            Assert.Equal(["Notes/Other.cs"], Places([new("Notes/Other.cs", way)]));
        }

        // The judge has no way of its own, and nobody else in the core goes through the door: whom it asks, a person named. The check-up, and what comes after it, only make one for each plugin and hand it over.
        Assert.DoesNotMatch(
            @"\b(\w*Handler|HttpClient|HttpMessageInvoker|\w*Socket\w*|TcpClient)\b",
            Sources.All().Single(s => s.Name == "Judge/HttpJudge.cs").Text
        );
        Assert.Equal(
            [
                "CheckupCommand.cs",
                "Judge/HttpJudge.cs",
                "Judge/JudgeSettings.cs",
                "LastWord.cs",
                "Outside/Door.cs",
                "Probes/Probe.cs",
            ],
            Sources
                .All()
                .Where(s => !s.Name.StartsWith("Plugins/") && Regex.IsMatch(s.Text, @"\bDoor\b"))
                .Select(s => s.Name)
                .Order(StringComparer.Ordinal)
        );
        // And the web probe asks for its ports only after it asked whose they are.
        Assert.Contains("server: ThisServer.Now", Sources.All().Single(s => s.Name == "Probes/Web.cs").Text);
    }
}
