using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Checkup.Json;
using Checkup.Probes;
using Checkup.Rules;
using Checkup.Run;
using Checkup.Tests.Support;

namespace Checkup.Tests;

public class WebProbeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<Observation> Run(string root, IRunner? runner = null, Web.Dialer? dial = null) =>
        new Web(dial ?? TestProbes.NoDial).RunAsync(
            new ProbeEnv(runner ?? new FakeRunner([]), new FixedClock(), root, "/nonexistent.sock", null),
            Ct
        );

    [Fact]
    public async Task NginxMap()
    {
        using var tree = new TempTree().AddFixtures("web");
        var obs = await Run(tree.Root);
        var w = Assert.IsType<WebState>(obs.Data);
        Assert.Equal("www-data", w.WorkerUser);
        Assert.Equal(2, w.Sites.Count);
        Assert.Equal(["shop.example.org", "www.shop.example.org"], w.Sites[0].ServerNames);
        Assert.Equal(["443 ssl", "[::]:443 ssl"], w.Sites[0].Listen);
        Assert.True(w.Sites[0].Tls);
        Assert.False(w.Sites[1].Tls);
        Assert.Equal(["127.0.0.1:3000", "127.0.0.1:3001", "unix:/run/php.sock"], w.Sites[0].Upstreams);
        Assert.Equal(["10.0.0.5:8080"], w.Sites[1].Upstreams);
        Assert.Equal("/etc/nginx/sites-enabled/20-admin", w.Sites[1].File);
        Assert.Empty(w.Unreadable);
        Canary.AssertNone(JsonSerializer.Serialize(w), JsonSerializer.Serialize(obs, CheckupJson.Default.Observation));
    }

    [Fact]
    public async Task UnreadableInclude()
    {
        using var tree = new TempTree().AddFixtures("web");
        tree.AddUnreadable("etc/nginx/snippets/admin.conf");
        var obs = await Run(tree.Root);
        Assert.Equal(Sight.Seen, obs.Sight);
        Assert.Contains(obs.Gaps, g => g.What.StartsWith("1 file ") && g.Rules.Contains("R-EXP-01"));
        var w = Assert.IsType<WebState>(obs.Data);
        Assert.Equal(["/etc/nginx/snippets/admin.conf"], w.Unreadable);
        Assert.Equal(2, w.Sites.Count);
    }

    [Fact]
    public async Task FileThatIncludesItself()
    {
        using var tree = new TempTree();
        tree.Add("etc/nginx/nginx.conf", "user www-data; include nginx.conf; server { listen 80; }");
        Assert.Equal(Sight.Seen, (await Run(tree.Root)).Sight);
    }

    [Theory]
    [InlineData("unix:")]
    [InlineData("unix:shop.sock")] // from where, only nginx knows
    [InlineData("unix:/run/a\0b.sock")]
    public async Task AListenLineThatWeDoNotUnderstandEndsNoVisit(string listen)
    {
        using var tree = CheckupTests.FullTree();
        tree.Add("etc/nginx/nginx.conf", $"server {{ listen {listen}; server_name shop.example.org; }}");
        using var r = await CheckupTests.Run(CheckupTests.FullRunner(), tree);
        Assert.Equal(0, r.Code);
        Assert.NotEmpty(r.Files);
        Assert.Contains("lines that say where the web server listens, and that we did not understand (1)", r.Note);
    }

    [Fact]
    public async Task ASocketFileIsStillOne()
    {
        using var tree = new TempTree();
        tree.Add("etc/nginx/nginx.conf", "server { listen unix:/var/run/./shop.sock; server_name shop.example.org; }");
        var site = Checkup.Reach.ReachBuilder.Build([await Run(tree.Root)]).Nodes.Single(n => n.Kind == "site");
        Assert.Equal((Checkup.Reach.RestsOn.SocketFile, "unix:/run/shop.sock"), (site.RestsOn, site.Doors![0]));
    }

    [Theory]
    [InlineData("/etc/nginx/a\0b.conf")]
    [InlineData("/etc/nginx/a\0b*.conf")]
    [InlineData("/etc/ng\0inx/*.conf")]
    public async Task AnIncludeThatNamesNoFileIsNamed(string include)
    {
        using var tree = new TempTree();
        tree.Add("etc/nginx/nginx.conf", $"user www-data; include {include}; server {{ listen 80; }}");
        var obs = await ProbeList.RunGuarded(
            new Web(TestProbes.NoDial),
            new ProbeEnv(new FakeRunner([]), new FixedClock(), tree.Root, "/nonexistent.sock", null),
            Ct
        );
        var w = Assert.IsType<WebState>(obs.Data);
        Assert.Equal([include], w.Unreadable);
        Assert.Single(w.Sites); // the rest of the file counts
    }

    [Theory]
    [InlineData(100, 0)]
    [InlineData(101, 1)]
    [InlineData(100_000, 1)]
    public async Task AFileOfNothingButBracesIsNamed(int braces, int unreadable)
    {
        using var tree = CheckupTests.FullTree();
        tree.Add("etc/nginx/nginx.conf", "user www-data; include deep.conf; include good.conf;");
        tree.Add("etc/nginx/deep.conf", string.Concat(Enumerable.Repeat("a {", braces)));
        tree.Add("etc/nginx/good.conf", "server { listen 80; server_name shop.example.org; }");
        var w = Assert.IsType<WebState>((await Run(tree.Root)).Data);
        Assert.Equal(unreadable == 0 ? [] : ["/etc/nginx/deep.conf"], w.Unreadable);
        Assert.Single(w.Sites);
        using var r = await CheckupTests.Run(CheckupTests.FullRunner(), tree);
        Assert.Equal(0, r.Code);
    }

    // ---- a file with a name like a secret ----

    [Theory]
    [InlineData("include credentials.conf;", "/etc/nginx/credentials.conf")]
    [InlineData("include cred*.conf;", "/etc/nginx/credentials.conf")]
    [InlineData("include sites-enabled/*;", "/etc/nginx/sites-enabled/shop")] // a link to .env
    [InlineData("include sites-enabled/twice;", "/etc/nginx/sites-enabled/twice")] // a link to that link
    public async Task AFileWithANameLikeASecretIsNotOpened(string include, string named)
    {
        using var tree = new TempTree();
        const string site = "server { listen 80; server_name secret.example.org; }";
        using var credentials = new Opened(tree.Add("etc/nginx/credentials.conf", site));
        using var env = new Opened(tree.Add("srv/shop/.env", site));
        if (include.Contains("sites-enabled"))
        {
            tree.Link(
                "etc/nginx/sites-enabled/" + (named.EndsWith("twice") ? "next" : "shop"),
                "../../../srv/shop/.env"
            );
        }

        if (named.EndsWith("twice"))
        {
            tree.Link("etc/nginx/sites-enabled/twice", "next");
        }

        tree.Add("etc/nginx/nginx.conf", $"user www-data; {include} server {{ listen 81; }}");
        var obs = await Run(tree.Root);
        Assert.False(credentials.Was());
        Assert.False(env.Was());
        var w = Assert.IsType<WebState>(obs.Data);
        Assert.Equal([named], w.Unreadable);
        Assert.Single(w.Sites);
        var gap = Assert.Single(obs.Gaps, g => g.What == "1 file of the web server's configuration");
        Assert.Equal("we do not open files that look like secrets, so sites may be missing", gap.Why);
        Assert.Contains("R-EXP-01", gap.Rules);
        Assert.Null(gap.Subjects); // it may name any certificate
    }

    [Fact]
    public async Task BothReasonsAreSaid()
    {
        using var tree = new TempTree();
        tree.Add("etc/nginx/nginx.conf", "include credentials.conf; include shut.conf;");
        tree.Add("etc/nginx/credentials.conf");
        tree.AddUnreadable("etc/nginx/shut.conf");
        var obs = await Run(tree.Root);
        Assert.Contains(obs.Gaps, g =>
            g.What == "2 files of the web server's configuration"
            && g.Why
                == "we could not read all of them, and do not open files that look like secrets, so sites may be missing"
        );
        Assert.Contains(obs.Gaps, g => g.Why == "we did not find it, and it may be in a file we did not read");
    }

    [Fact]
    public async Task ANormalFileIsReadAsBefore()
    {
        using var tree = new TempTree();
        using var file = new Opened(
            tree.Add("etc/letsencrypt/options-ssl-nginx.conf", "server { listen 80; server_name shop.example.org; }")
        );
        tree.Add("etc/nginx/nginx.conf", "user www-data; include /etc/letsencrypt/options-ssl-nginx.conf;");
        var w = Assert.IsType<WebState>((await Run(tree.Root)).Data);
        Assert.True(file.Was());
        Assert.Empty(w.Unreadable);
        Assert.Single(w.Sites);
    }

    // ---- how much we read ----

    [Fact]
    public async Task AllFilesTogetherHaveALimit()
    {
        using var tree = new TempTree();
        var much = "#" + new string('x', 4_000_000);
        for (var i = 10; i < 20; i++)
        {
            tree.Add($"etc/nginx/much/{i}.conf", much);
        }

        tree.Add("etc/nginx/small.conf", "server { listen 80; server_name shop.example.org; }");
        tree.Add("etc/nginx/nginx.conf", "user www-data; include much/*.conf; include small.conf;");
        var obs = await Run(tree.Root);
        var w = Assert.IsType<WebState>(obs.Data);
        // 32 MB hold eight of them. What still fits after that is read.
        Assert.Equal(["/etc/nginx/much/18.conf", "/etc/nginx/much/19.conf"], w.Unreadable);
        Assert.Single(w.Sites);
        Assert.Contains(obs.Gaps, g =>
            g.What == "2 files of the web server's configuration"
            && g.Why == "we could not read all that is in there, so sites may be missing"
        );
    }

    [Fact]
    public async Task AVisitThatWasStoppedOpensNoFurtherFile()
    {
        using var tree = new TempTree();
        using var file = new Opened(tree.Add("etc/nginx/nginx.conf", "user www-data;"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new Web(TestProbes.NoDial).RunAsync(
                new ProbeEnv(new FakeRunner([]), new FixedClock(), tree.Root, "/nonexistent.sock", null),
                new CancellationToken(true)
            )
        );
        Assert.False(file.Was());
    }

    /// <summary>
    /// The size of the files alone is no limit: each of these holds hundreds of thousands of things, and what we keep of them
    /// takes far more room than the text. The memory of the test process stands in the output.
    /// </summary>
    [Theory]
    [InlineData("server {}")]
    [InlineData("server { server_name", " a#", "; }")]
    [InlineData("server { server_name shop.example.org; location / {", " proxy_pass http://10.0.0.1:#;", "} }")]
    public async Task ALargeFileThatIncludesItselfEnds(string start, string again = "", string end = "")
    {
        using var tree = CheckupTests.FullTree();
        var large = new System.Text.StringBuilder("user www-data; include nginx.conf; ").Append(start);
        for (var i = 1; large.Length < 4_100_000; i++)
        {
            large.Append(again == "" ? start : again.Replace("#", $"{i % 60_000 + 1}"));
        }

        large.Append(end);
        tree.Add("etc/nginx/nginx.conf", large.ToString());
        using var r = await CheckupTests.Run(CheckupTests.FullRunner(), tree);
        Assert.Equal(0, r.Code);
        Assert.Contains("1 file of the web server's configuration", r.Note);
        using var we = System.Diagnostics.Process.GetCurrentProcess();
        TestContext.Current.TestOutputHelper!.WriteLine($"most memory so far: {we.PeakWorkingSet64 >> 20} MB");
    }

    /// <summary>
    /// The map joins each name of a block with each listen line and each target of it, and the names on a socket file or an
    /// address with all that lead there. So a file far below every other limit can still ask for a thousand million lines.
    /// </summary>
    [Theory]
    [InlineData("targets", 50_000)]
    [InlineData("targets", 30_000)]
    [InlineData("listens", 30_000)]
    [InlineData("a socket", 15_000)]
    [InlineData("an address", 15_000)]
    [InlineData("its own socket", 30_000)]
    [InlineData("a pool", 40_000)]
    public async Task WhatTheMapWouldMakeOfAFileHasALimit(string kind, int count)
    {
        static string Many(string text, int count) =>
            string.Concat(Enumerable.Range(1, count).Select(i => text.Replace("#", $"{i}")));
        var names = "server_name" + Many(" a#", count) + ";";
        using var tree = CheckupTests.FullTree();
        tree.Add("etc/nginx/nginx.conf", "user www-data; include good.conf; include much.conf;");
        tree.Add(
            "etc/nginx/good.conf",
            "server { listen 80; server_name shop.example.org; location / { proxy_pass http://127.0.0.1:3000; } }"
        );
        tree.Add(
            "etc/nginx/much.conf",
            kind switch
            {
                "targets" => $"server {{ {names} location / {{ {Many("proxy_pass http://10.0.0.1:#;", count)} }} }}",
                "listens" => $"server {{ {names} {Many("listen 127.0.0.1:#;", count)} }}",
                "a socket" => $"server {{ {names} listen unix:/run/x; }} server {{ {names.Replace(" a", " b")} "
                    + "location / { proxy_pass http://unix:/var/run/x; } }",
                "a pool" => $"upstream p {{ {Many("server 10.0.0.1:80;", count)} }} "
                    + $"server {{ location / {{ {Many("proxy_pass http://p/#;", count)} }} }}",
                "an address" => $"server {{ {names} listen 127.0.0.9:80; }} server {{ {names.Replace(" a", " b")} "
                    + "location / { proxy_pass http://127.0.0.9:80; } }",
                _ => $"server {{ {names} listen unix:/run/x; location / {{ proxy_pass http://unix:/run/x; }} }}",
            }
        );
        using var r = await CheckupTests.Run(CheckupTests.FullRunner(), tree);
        Assert.Equal(0, r.Code);
        Assert.Contains("1 file of the web server's configuration", r.Note);
        using var we = System.Diagnostics.Process.GetCurrentProcess();
        TestContext.Current.TestOutputHelper!.WriteLine($"most memory so far: {we.PeakWorkingSet64 >> 20} MB");
        // It takes nothing from the file beside it.
        var w = Assert.IsType<WebState>((await Run(tree.Root)).Data);
        Assert.Equal(["/etc/nginx/much.conf"], w.Unreadable);
        Assert.Contains(w.Sites, s => s.ServerNames is ["shop.example.org"] && s.Upstreams is ["127.0.0.1:3000"]);
    }

    /// <summary>Thousands of addresses on one port are read within the limit.</summary>
    [Fact]
    public async Task ThousandsOfAddressesOnOnePortAreNoLongWait()
    {
        using var tree = CheckupTests.FullTree();
        var targets = string.Concat(
            Enumerable.Range(0, 45_000).Select(i => $"proxy_pass http://10.0.{i / 250}.{i % 250}:80;")
        );
        tree.Add("etc/nginx/nginx.conf", $"server {{ server_name shop.example.org; location / {{ {targets} }} }}");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        using var r = await CheckupTests.Run(CheckupTests.FullRunner(), tree);
        Assert.Equal(0, r.Code);
        Assert.InRange(clock.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task NoNginx()
    {
        using var tree = new TempTree();
        var obs = await Run(tree.Root);
        Assert.Equal((Sight.Seen, null), (obs.Sight, obs.Why));
        Assert.Empty(Assert.IsType<WebState>(obs.Data).Sites);
    }

    [Fact]
    public async Task CertExpiry()
    {
        var ends = DateTimeOffset.UtcNow.AddDays(5);
        using var key = RSA.Create(2048);
        var request = new CertificateRequest(
            "CN=shop.example.org",
            key,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1
        );
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("shop.example.org");
        request.CertificateExtensions.Add(names.Build());
        using var made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), ends);
        using var certificate = X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12), null);

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var askedFor = new List<string>();
        var serving = Task.Run(
            async () =>
            {
                for (var i = 0; i < 2; i++)
                {
                    using var client = await listener.AcceptTcpClientAsync(Ct);
                    await using var tls = new SslStream(client.GetStream());
                    try
                    {
                        await tls.AuthenticateAsServerAsync(
                            new SslServerAuthenticationOptions
                            {
                                ServerCertificateSelectionCallback = (_, name) =>
                                {
                                    askedFor.Add(name ?? "");
                                    return certificate;
                                },
                            },
                            Ct
                        );
                    }
                    catch (IOException) { }
                }
            },
            Ct
        );

        using var tree = new TempTree();
        tree.Add(
            "etc/nginx/nginx.conf",
            $$"""
            server { listen 127.0.0.1:{{port}} ssl; server_name shop.example.org; }
            server { listen 127.0.0.1:{{port}} ssl; server_name other.example.org; }
            """
        );
        var obs = await Run(tree.Root, dial: Web.Dial);
        await serving;
        var c = Assert.Single(Assert.IsType<WebState>(obs.Data).Certs); // the same certificate twice is one
        Assert.True((c.NotAfter - ends).Duration() < TimeSpan.FromMinutes(1));
        Assert.True(c.SelfSigned);
        Assert.Equal(($"127.0.0.1:{port}", "CN=shop.example.org"), (c.Endpoint, c.Subject));
        Assert.Equal(["shop.example.org"], c.DnsNames);
        Assert.Equal(["shop.example.org", "other.example.org"], askedFor); // each site is asked for by name
    }

    [Fact]
    public async Task CertDialRefused()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        using var tree = new TempTree();
        tree.Add("etc/nginx/nginx.conf", $"server {{ listen 127.0.0.1:{port} ssl; }}");
        var obs = await Run(tree.Root, dial: Web.Dial);
        Assert.Equal(Sight.Seen, obs.Sight);
        Assert.Empty(Assert.IsType<WebState>(obs.Data).Certs);
        Assert.Contains(obs.Gaps, g =>
            g.Why.Contains($"127.0.0.1:{port}") && g.Subjects is [var s] && s == $"certificate/127.0.0.1:{port}/*"
        );
    }

    /// <summary>.NET ends the whole program when it needs libssl and finds none, so nobody may even try.</summary>
    [Fact]
    public async Task WithoutLibsslNoPortIsAsked()
    {
        using var tree = new TempTree();
        tree.Add("etc/nginx/nginx.conf", "server { listen 127.0.0.1:8443 ssl; server_name shop.example.org; }");
        var asked = 0;
        var web = new Web(
            (_, _) =>
            {
                asked++;
                return Task.FromResult<X509Certificate2?>(null);
            },
            hasTls: () => false
        );
        var runner = new FakeRunner([]).With(
            "ss.tcp",
            FakeRunner.Result(RunOutcome.Ok, "LISTEN 0 1 0.0.0.0:443 0.0.0.0:*\n")
        );
        var obs = await web.RunAsync(new ProbeEnv(runner, new FixedClock(), tree.Root, TestProbes.NoSocket, null), Ct);
        Assert.Equal(0, asked);
        Assert.Equal(Sight.Seen, obs.Sight);
        Assert.Single(Assert.IsType<WebState>(obs.Data).Sites);
        var gap = Assert.Single(obs.Gaps);
        Assert.Equal(
            (
                "some certificates",
                "that needs OpenSSL (libssl), and we found none here that works, so we did not ask 127.0.0.1:8443, 127.0.0.1:443",
                "To see them, install the package openssl. If libssl is there already, install the package it came from again."
            ),
            (gap.What, gap.Why, gap.Unlock)
        );
        Assert.Equal(["R-EXP-01", "R-EXP-02"], gap.Rules);
        Assert.Equal(["certificate/127.0.0.1:8443/*", "certificate/127.0.0.1:443/*"], gap.Subjects!);
    }

    /// <summary>A certificate from the last visit, on a port that the web server's files name. That "ss" and a file are missing too is not why we did not see it.</summary>
    [Fact]
    public async Task MissingLibsslIsTheReasonThatCounts()
    {
        using var tree = new TempTree();
        tree.Add(
            "etc/nginx/nginx.conf",
            "include /etc/nginx/sites/*.conf; server { listen 127.0.0.1:8443 ssl; server_name shop.example.org; }"
        );
        tree.AddUnreadable("etc/nginx/sites/a.conf");
        var runner = new FakeRunner([]).With("ss.tcp", FakeRunner.Result(RunOutcome.Missing, ""));
        var obs = await new Web(TestProbes.NoDial, hasTls: () => false).RunAsync(
            new ProbeEnv(runner, new FixedClock(), tree.Root, TestProbes.NoSocket, null),
            Ct
        );
        Assert.Contains(obs.Gaps, g => g.What.StartsWith("certificates on ports"));
        Assert.Contains(obs.Gaps, g => g.Why.StartsWith("we could not read"));
        var before = Build.Record(
            "R-EXP-01",
            "certificate/127.0.0.1:8443/CN=shop.example.org",
            "web",
            FixedClock.Now.AddDays(-7)
        );
        var why = Checker.Run([obs], FixedClock.Now).NotChecked.First(n => n.Covers(before)).Why;
        Assert.StartsWith("some certificates: that needs OpenSSL (libssl)", why);
    }

    [Fact]
    public async Task WithoutLibsslAndWithoutAPortNothingIsMissing()
    {
        using var tree = new TempTree();
        var runner = new FakeRunner([]).With(
            "ss.tcp",
            FakeRunner.Result(RunOutcome.Ok, "LISTEN 0 1 0.0.0.0:22 0.0.0.0:*\n")
        );
        var obs = await new Web(TestProbes.NoDial, hasTls: () => false).RunAsync(
            new ProbeEnv(runner, new FixedClock(), tree.Root, TestProbes.NoSocket, null),
            Ct
        );
        Assert.Empty(obs.Gaps);
    }

    /// <summary>The files may name an address that moved to another server, or never was here. To ask there would leave this server.</summary>
    [Fact]
    public async Task AnAddressOfAnotherServerIsNotAsked()
    {
        using var tree = new TempTree();
        tree.Add(
            "etc/nginx/nginx.conf",
            "server { listen 203.0.113.5:8443 ssl; } server { listen 127.0.0.1:8443 ssl; }"
        );
        var asked = new List<string>();
        Task<Observation> Look(Func<bool>? tls = null, Func<Outside.ThisServer>? server = null) =>
            new Web(
                (e, _) =>
                {
                    asked.Add(e.Address.ToString());
                    return Task.FromResult<X509Certificate2?>(null);
                },
                hasTls: tls,
                server: server ?? Outside.ThisServer.Now
            ).RunAsync(
                new ProbeEnv(
                    new FakeRunner([]).With("ss.tcp", FakeRunner.Result(RunOutcome.Ok, "")),
                    new FixedClock(),
                    tree.Root,
                    TestProbes.NoSocket,
                    null
                ),
                Ct
            );
        var gap = (await Look()).Gaps[0];
        Assert.Equal(["127.0.0.1"], asked);
        Assert.Equal(
            (
                "some certificates",
                "we ask only this server, and could not tell whether 203.0.113.5:8443 belongs to it: none of its network cards has that address"
            ),
            (gap.What, gap.Why)
        );
        Assert.Equal(["certificate/203.0.113.5:8443/*"], gap.Subjects!); // what we saw there before stays open
        Assert.Contains(
            "found none here that works, so we did not ask 127.0.0.1:8443",
            (await Look(() => false)).Gaps[0].Why
        );

        tree.Add("etc/nginx/nginx.conf", "server { listen 203.0.113.5:8443 ssl; listen 203.0.113.6:8443 ssl; }");
        Assert.EndsWith(
            "whether 203.0.113.5:8443, 203.0.113.6:8443 belong to it: none of its network cards has those addresses",
            (await Look()).Gaps[0].Why
        );

        // The system does not tell. Then nothing is said about the address, and only loopback is asked.
        asked.Clear();
        tree.Add(
            "etc/nginx/nginx.conf",
            "server { listen 203.0.113.5:8443 ssl; } server { listen 127.0.0.1:8443 ssl; }"
        );
        gap = (await Look(server: () => new((IReadOnlySet<string>?)null))).Gaps[0];
        Assert.Equal(["127.0.0.1"], asked);
        Assert.Equal(
            "we ask only this server, and could not tell whether 203.0.113.5:8443 belongs to it: the system did not tell us its addresses",
            gap.Why
        );
    }

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("127.9.9.9", true)]
    [InlineData("::1", true)]
    [InlineData("::ffff:127.0.0.1", true)]
    [InlineData("0.0.0.0", false)]
    [InlineData("203.0.113.5", false)]
    [InlineData("::ffff:203.0.113.5", false)]
    [InlineData("2001:db8::5", false)]
    public void OnlyItsOwnAddressesAreThisServer(string address, bool ours) =>
        Assert.Equal(ours, Outside.ThisServer.Now().Has(IPAddress.Parse(address)));

    [Fact]
    public void EveryCardOfThisServerIsThisServer()
    {
        var here = Outside.ThisServer.Now();
        Assert.All(
            System
                .Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                .SelectMany(c => c.GetIPProperties().UnicastAddresses),
            a =>
            {
                Assert.True(here.Has(a.Address));
                Assert.True(here.Has(new IPAddress(a.Address.GetAddressBytes()))); // as nginx writes it, without the card
                Assert.True(here.Has(a.Address.MapToIPv6()));
            }
        );
    }

    [Fact]
    public void EndpointsToAsk()
    {
        Site[] sites =
        [
            new(["_"], ["80", "443 ssl"], [], true, "f"),
            new(["*.shop.example.org"], ["[::]:443 ssl"], [], true, "f"),
            new(["x"], ["80"], [], false, "f"),
        ];
        Listener[] listeners =
        [
            new("tcp", "0.0.0.0", 443, "", "", 0),
            new("tcp", "::", 443, "", "", 0),
            new("tcp", "*", 6443, "", "", 0),
            new("tcp", "100.64.0.7", 8443, "tailscale0", "", 0),
            new("tcp", "127.0.0.1", 5432, "", "", 0),
            new("udp", "0.0.0.0", 443, "", "", 0),
        ];
        Assert.Equal(
            ["127.0.0.1:443 as ", "127.0.0.1:443 as www.shop.example.org", "127.0.0.1:6443 as ", "100.64.0.7:8443 as "],
            Web.Endpoints(sites, listeners).Select(e => $"{e.Address}:{e.Port} as {e.Name}")
        );
    }
}
