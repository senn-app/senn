using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Checkup.Json;
using Checkup.Notes;
using Checkup.Probes;
using Checkup.Reach;
using Checkup.Records;
using Checkup.Rules;
using Checkup.Run;
using Checkup.Tests.Support;

namespace Checkup.Tests;

/// <summary>Hostile and broken input, end to end where that is possible. Each case was seen to go wrong once.</summary>
public class ReviewTests
{
    private const UnixFileMode Mode644 = (UnixFileMode)0b110_100_100;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly DateTimeOffset Later = FixedClock.Now.AddHours(1);

    private static ProbeEnv Env(
        IRunner? runner = null,
        string root = "/nonexistent",
        string socket = "/nonexistent.sock",
        string? config = null
    ) => new(runner ?? new FakeRunner([]), new FixedClock(), root, socket, config);

    private static string Json(Observation o) => JsonSerializer.Serialize(o, CheckupJson.Default.Observation);

    private static FakeRunner Say(FakeRunner runner, string id, string text) =>
        runner.With(id, FakeRunner.Result(RunOutcome.Ok, text));

    /// <summary>A first visit that finds something, and a second that sees only a part.</summary>
    private static async Task<(string First, string Second)> TwoVisits(
        TempTree tree,
        FakeRunner first,
        FakeRunner second,
        Action? between = null,
        Web.Dialer? dial = null,
        Web.Dialer? dialAgain = null,
        string socket = "/nonexistent.sock",
        string? socketAgain = null
    )
    {
        using var one = await CheckupTests.Run(first, tree, socket, dial: dial);
        Assert.Equal(0, one.Code);
        between?.Invoke();
        using var two = await CheckupTests.Run(
            second,
            tree,
            socketAgain ?? socket,
            data: one.Data,
            at: Later,
            dial: dialAgain ?? dial
        );
        Assert.Equal(0, two.Code);
        return (one.Note, two.Note);
    }

    /// <summary>Still open, not under "Gone", and marked as not checked.</summary>
    private static void AssertNotClosed(string note, string title)
    {
        var since = CheckupTests.Section(note, "Since the last visit");
        Assert.DoesNotContain("Gone:", since);
        Assert.DoesNotContain("not checked this time: 0", since);
        Assert.Contains(title, CheckupTests.Section(note, "Everything we saw"));
        Assert.DoesNotContain("every area we know", note);
    }

    // ---- 1: targets of the web server ----

    [Theory]
    [InlineData("http://10.0.0.9?sig=hunter2hunter", "10.0.0.9:80")]
    [InlineData("http://10.0.0.9#hunter2hunter", "10.0.0.9:80")]
    [InlineData("https://bot:hunter2hunter@10.0.0.9/x", "10.0.0.9:443")]
    [InlineData("http://[fd00::1]:81/x", "[fd00::1]:81")]
    [InlineData("http://bot:hunter2/hunter@backend", "")]
    [InlineData("http://bot:1234/hunter2@backend", "")]
    [InlineData("http://bot:p@hunter2/x@backend", "")]
    [InlineData("http://10.0.0.9:hunter2hunter", "")]
    [InlineData("http://$backend", "")]
    public async Task OnlyHostAndPortOfATargetAreKept(string target, string kept)
    {
        using var tree = new TempTree();
        tree.Add(
            "etc/nginx/nginx.conf",
            $"user www-data; server {{ listen 80; server_name a.example.org; location / {{ proxy_pass {target}; }} }}"
        );
        var obs = await new Web(TestProbes.NoDial).RunAsync(Env(root: tree.Root), Ct);
        Assert.Equal(kept == "" ? [] : [kept], ((WebState)obs.Data!).Sites[0].Upstreams);
        Canary.AssertNone(Json(obs));
        Assert.Equal(kept == "", Json(obs).Contains("did not understand"));
    }

    [Theory]
    [InlineData("clone of https://git:pa/hunter2@git.example.org failed")]
    [InlineData("clone of https://git:p@hunter2x@git.example.org failed")]
    [InlineData("clone of https://hunter2hunter@git.example.org failed")]
    [InlineData("password=ab;hunter2")]
    [InlineData("see 10.0.0.9?sig=hunter2hunter")]
    public void ScrubsSignInsInAddresses(string text)
    {
        var (clean, removed) = Redact.Scrubber.Scrub(text);
        Assert.True(removed > 0);
        Canary.AssertNone(clean);
        Assert.Equal((clean, 0), Redact.Scrubber.Scrub(clean));
    }

    // ---- 2: free text ----

    [Fact]
    public async Task TextSomebodyElseWroteIsNotKept()
    {
        var obs = await new Kube().RunAsync(Env(KubeProbeTests.Cluster(), config: "/some/config"), Ct);
        Canary.AssertNone(JsonSerializer.Serialize((KubeState)obs.Data!), Json(obs));
        Assert.Contains("BuildFailed", Json(obs)); // the fixed word says enough
        var found = Checker.Run([obs], Build.Now).Found;
        Canary.AssertNone([.. found.Select(Schema.Json)]);
    }

    [Fact]
    public async Task AFaultInOurProgramDoesNotQuoteWhatItRead()
    {
        var obs = await ProbeList.RunGuarded(new Throws(), Env(), Ct);
        Assert.Equal(Sight.Failed, obs.Sight);
        Canary.AssertNone(Json(obs));
    }

    private sealed class Throws : IProbe
    {
        public string Id => "test.throws";
        public string Title => "Throws";

        public Task<Observation> RunAsync(ProbeEnv env, CancellationToken ct) =>
            throw new FormatException("could not read " + Canary.Plain);
    }

    // ---- 3: the kubeconfig ----

    [Theory]
    [InlineData("users:\n- name: a\n  user:\n    exec:\n      command: /usr/bin/touch\n")]
    [InlineData("users: [{name: a, user: {\"exec\": {command: x}}}]")]
    [InlineData("users: [{name: a, user: {? exec : {command: x}}}]")]
    [InlineData("{\"users\":[{\"name\":\"a\",\"user\":{\"\\u0065xec\":{\"command\":\"x\"}}}]}")]
    [InlineData("users:\n- name: a\n  user:\n    auth-provider:\n      name: oidc\n")]
    [InlineData("users:\n- name: a\n  user:\n    Exec:\n      command: x\n")]
    public async Task KubeconfigThatRunsAProgramIsRefused(string text)
    {
        using var tree = TempTree.OnlyOurs();
        foreach (var file in new[] { tree.Add("config", text), Encoded(tree, text) })
        {
            using var trail = new MemoryStream();
            var runner = new Runner(
                trail,
                new RunConfig(file),
                new Dictionary<CommandId, string[]> { [new("t")] = ["cat", "{kubeconfig}"] },
                TimeSpan.FromSeconds(5)
            );
            var r = await runner.RunAsync(new CommandId("t"), Ct);
            Assert.Equal(RunOutcome.NotAllowed, r.Outcome);
            Assert.NotEqual("", r.StderrHead); // says why
            Assert.Equal(0, trail.Length);
        }
    }

    private static string Encoded(TempTree tree, string text)
    {
        var path = tree.Add("config16");
        File.WriteAllBytes(path, [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(text)]);
        return path;
    }

    [Theory]
    [InlineData("users:\n- name: executor\n  user:\n    token: abcexecabc\n")]
    [InlineData("users:\n- name: a\n  user:\n    client-certificate-data: QUJDRA==\n")]
    public async Task OrdinaryKubeconfigIsUsed(string text)
    {
        using var tree = TempTree.OnlyOurs();
        var runner = new Runner(
            Stream.Null,
            new RunConfig(tree.Add("config", text)),
            new Dictionary<CommandId, string[]> { [new("t")] = ["cat", "{kubeconfig}"] },
            TimeSpan.FromSeconds(5)
        );
        Assert.Equal(RunOutcome.Ok, (await runner.RunAsync(new CommandId("t"), Ct)).Outcome);
    }

    [Fact]
    public async Task KubeconfigNeverStartsAProgram()
    {
        // The real runner with its real table. Where kubectl is installed, this is the whole way.
        using var tree = TempTree.OnlyOurs();
        var marker = Path.Combine(tree.Root, "started");
        var config = tree.Add(
            "config",
            $$"""
            apiVersion: v1
            kind: Config
            current-context: a
            clusters: [{name: a, cluster: {server: "https://127.0.0.1:1"} }]
            contexts: [{name: a, context: {cluster: a, user: a} }]
            users:
            - name: a
              user:
                exec: {apiVersion: client.authentication.k8s.io/v1, command: /usr/bin/touch, args: ["{{marker}}"], interactiveMode: Never}
            """
        );
        using var trail = new MemoryStream();
        var obs = await new Kube().RunAsync(Env(Runner.Create(trail, new RunConfig(config)), config: config), Ct);
        Assert.False(File.Exists(marker));
        Assert.Equal(0, trail.Length);
        if (obs.Sight != Sight.ToolMissing)
        {
            Assert.Equal(Sight.NotAllowed, obs.Sight);
            Assert.Contains("names a program to sign in, or uses that word", obs.Why);
        }
    }

    [Theory]
    [InlineData("# never put exec here\nusers: []\n")]
    [InlineData("users:\n- name: x-exec-y\n")]
    public void AWordInACommentIsNotCalledAProgram(string text)
    {
        using var tree = TempTree.OnlyOurs();
        var why = KubeconfigCheck.Refusal(tree.Add("config", text));
        Assert.Contains("names a program to sign in, or uses that word", why);
        Assert.DoesNotContain("runs a program", why);
    }

    private const UnixFileMode GroupMayWrite = UnixFileMode.GroupWrite,
        OthersMayWrite = UnixFileMode.OtherWrite;

    /// <summary>
    /// top/here/config is the kubeconfig, or a link to top/there/real. Whatever is above the tree is root's and closed, whoever runs the tests.
    /// </summary>
    private static (string Config, Func<string, FileStat.Facts?> Look) KubeconfigIn(TempTree tree, bool linked)
    {
        foreach (var folder in new[] { "top", "top/here", "top/there" })
        {
            Directory.CreateDirectory(Path.Combine(tree.Root, folder), (UnixFileMode)0b111_101_101);
        }

        File.SetUnixFileMode(tree.Root, (UnixFileMode)0b111_101_101);
        var config = Path.Combine(tree.Root, "top/here/config");
        tree.Add(linked ? "top/there/real" : "top/here/config", "users: []");
        if (linked)
        {
            File.CreateSymbolicLink(config, "../there/real");
        }

        return (config, path =>
            path != tree.Root && (tree.Root + "/").StartsWith(path.TrimEnd('/') + "/", StringComparison.Ordinal)
                ? new FileStat.Facts(0, 0, (UnixFileMode)0b111_101_101, default)
                : FileStat.Behind(path)
        );
    }

    /// <summary>As if the link had been turned to another file while we were on our way.</summary>
    [Fact]
    public void WhereWeEndedIsWhatOpeningTheFileFinds()
    {
        using var tree = TempTree.OnlyOurs();
        var (config, look) = KubeconfigIn(tree, linked: true);
        Assert.IsType<OnlyOurs.Way.Ours>(OnlyOurs.Walk(config, look: look));
        var another = FileStat.Behind(tree.Add("top/another"));
        Assert.Equal(
            new OnlyOurs.Way.Unclear(null),
            OnlyOurs.Walk(config, look: path => path == config ? another : look(path))
        );
    }

    /// <summary>Between our look at the file and kubectl's, nobody else may be able to change it.</summary>
    [Theory]
    [InlineData("top/here/config", OthersMayWrite, "the file")]
    [InlineData("top/here/config", GroupMayWrite, "the file")]
    [InlineData("top/here", OthersMayWrite, "its folder")]
    [InlineData("top/here", GroupMayWrite, "its folder")]
    [InlineData("top", OthersMayWrite, "a folder above it")]
    [InlineData("top", GroupMayWrite, "a folder above it")]
    [InlineData("top", OthersMayWrite | UnixFileMode.StickyBit, "a folder above it")]
    [InlineData("top/there/real", OthersMayWrite, "the file it links to")]
    [InlineData("top/there", OthersMayWrite, "the folder of the file it links to")]
    [InlineData("", UnixFileMode.None, null)]
    public void AKubeconfigOthersCanChangeIsRefused(string open, UnixFileMode more, string? what)
    {
        using var tree = new TempTree();
        var (config, look) = KubeconfigIn(tree, linked: open is "" || open.StartsWith("top/there"));
        if (open != "")
        {
            File.SetUnixFileMode(
                Path.Combine(tree.Root, open),
                File.GetUnixFileMode(Path.Combine(tree.Root, open)) | more
            );
        }
        // Somebody else is in every group here.
        Assert.True(FileStat.TryGet(tree.Root, out var uid, out var gid, out _, out _));
        tree.Add("etc/passwd", $"me:x:{uid}:{gid}::/:/bin/sh\nother:x:4242:{gid}::/:/bin/sh\n");
        tree.Add("etc/group", $"us:x:{gid}:\n");
        var why = KubeconfigCheck.Refusal(config, Accounts.Read(tree.Root, []), look);
        if (what is null)
        {
            Assert.Null(why);
        }
        else
        {
            Assert.Contains("can be changed by others", why);
            Assert.Contains($"({what} is open to them)", why);
        }
        // A group with nobody else in it opens nothing. Many systems give every account one, and new files are open to it.
        if (more == GroupMayWrite)
        {
            tree.Add("etc/passwd", $"me:x:{uid}:{gid}::/:/bin/sh\n");
            Assert.Null(KubeconfigCheck.Refusal(config, Accounts.Read(tree.Root, []), look));
        }
    }

    /// <summary>The owner can change a thing, or let others in, whatever its mode says. Only root and we may be one.</summary>
    [Theory]
    [InlineData("top/here/config", false, "the file")]
    [InlineData("top/here", false, "its folder")]
    [InlineData("top", false, "a folder above it")]
    [InlineData("/", false, "a folder above it")]
    [InlineData("top/there/real", true, "the file it links to")]
    [InlineData("top/there", true, "the folder of the file it links to")]
    [InlineData("top/here", true, "its folder")]
    public void AKubeconfigOfAnotherAccountIsRefused(string path, bool linked, string what)
    {
        using var tree = new TempTree();
        var (config, look) = KubeconfigIn(tree, linked);
        var owned = Path.Combine(tree.Root, path);
        FileStat.Facts? OwnedBy(uint uid, string at) =>
            look(at) is { } f && look(owned) is { } o
                ? at == owned || f.Same != default && f.Same == o.Same
                    ? f with
                    {
                        Uid = uid,
                    }
                    : f
                : null;
        var why = KubeconfigCheck.Refusal(config, look: at => OwnedBy(4242, at));
        Assert.Contains("can be changed by others", why);
        Assert.Contains($"({what} belongs to another account)", why);
        Assert.Null(KubeconfigCheck.Refusal(config, look: at => OwnedBy(0, at)));
    }

    /// <summary>The file and all its folders can belong to one other account. That is no better.</summary>
    [Fact]
    public void AKubeconfigThatIsWhollySomebodyElsesIsRefused()
    {
        using var tree = new TempTree();
        var (config, look) = KubeconfigIn(tree, linked: false);
        Assert.Contains(
            "belongs to another account",
            KubeconfigCheck.Refusal(config, look: at =>
                look(at) is { } f && at.StartsWith(tree.Root, StringComparison.Ordinal)
                    ? f with
                    {
                        Uid = 4242,
                    }
                    : look(at)
            )
        );
    }

    /// <summary>A folder on the way can be a link. Then the folders it really leads through count.</summary>
    [Fact]
    public void FoldersBehindALinkedFolderAreLookedAtToo()
    {
        using var tree = new TempTree();
        var (_, look) = KubeconfigIn(tree, linked: true);
        Directory.CreateDirectory(Path.Combine(tree.Root, "open/inner"), (UnixFileMode)0b111_101_101);
        File.WriteAllText(Path.Combine(tree.Root, "open/inner/config"), "users: []");
        File.CreateSymbolicLink(Path.Combine(tree.Root, "top/way"), "../open/inner");
        var config = Path.Combine(tree.Root, "top/way/config");
        File.SetUnixFileMode(Path.Combine(tree.Root, "open"), (UnixFileMode)0b111_101_101);
        Assert.Null(KubeconfigCheck.Refusal(config, look: look));
        File.SetUnixFileMode(Path.Combine(tree.Root, "open"), (UnixFileMode)0b111_111_111);
        Assert.Contains("(a folder above it is open to them)", KubeconfigCheck.Refusal(config, look: look));
    }

    [Fact]
    public void OurOwnKubeconfigPassesAndALinkInCirclesDoesNot()
    {
        using var tree = TempTree.OnlyOurs();
        Assert.Null(KubeconfigCheck.Refusal(tree.Add("config", "users: []")));
        File.CreateSymbolicLink(Path.Combine(tree.Root, "round"), "round");
        Assert.NotNull(KubeconfigCheck.Refusal(Path.Combine(tree.Root, "round")));
    }

    [Fact]
    public async Task SeveralKubeconfigsAreSaidPlainly()
    {
        using var tree = new TempTree();
        var both = tree.Add("a", "kind: Config") + ":" + tree.Add("b", "kind: Config");
        var runner = new Runner(
            Stream.Null,
            new RunConfig(both),
            new Dictionary<CommandId, string[]> { [new("t")] = ["cat", "{kubeconfig}"] },
            TimeSpan.FromSeconds(5)
        );
        var r = await runner.RunAsync(new CommandId("t"), Ct);
        Assert.Equal(RunOutcome.NotAllowed, r.Outcome);
        Assert.Contains("one file only", r.StderrHead);
    }

    // ---- 4: reading a certificate ----

    [Fact]
    public async Task ReadingACertificateAsksNobodyElse()
    {
        using var server = new TlsServer(Ct);
        using var got = await Web.Dial(new Web.Endpoint(IPAddress.Loopback, server.Port, "shop.example.org"), Ct);
        Assert.Equal("CN=shop.example.org", got?.Subject);
        Assert.False(await server.IssuerWasAsked(Ct), "the address in the certificate was asked");
    }

    // ---- 5: records ----

    [Fact]
    public async Task ARecordCannotChooseWhereWeWrite()
    {
        using var tree = new TempTree();
        using var place = new TempTree();
        var victim = Path.Combine(place.Root, "victim");
        var good = Build.Record("R-REACH-01", "a", "host.listeners");
        var bad = good with { FindingInfo = good.FindingInfo with { Uid = victim } };
        var data = Path.Combine(place.Root, "data");
        Directory.CreateDirectory(Path.Combine(data, "records"));
        File.WriteAllText(Path.Combine(data, "records", "a.json"), Schema.Json(bad));
        File.WriteAllText(Path.Combine(data, "records", "0123456789abcdef.json"), Schema.Json(good)); // whole, but under another name
        File.WriteAllText(Path.Combine(data, "records", "0000000000000000.json"), "{}");
        File.WriteAllText(Path.Combine(data, "records", "0000000000000001.json"), "");
        using var r = await CheckupTests.Run(CheckupTests.FullRunner(), tree, data: data);
        Assert.Equal(0, r.Code);
        Assert.False(File.Exists(victim + ".json"));
        Assert.Contains("records from earlier visits: 4 could not be read", r.Note);
    }

    // ---- 6: Docker refuses ----

    [Theory]
    [InlineData("status 401")]
    [InlineData("status 403")]
    [InlineData("status 500")]
    public async Task DetailsRefusedIsNotAnEmptyDocker(string answer)
    {
        await using var docker = await UnixSocketServer.Start(UnixSocketServer.DockerFixtures());
        var refusing = UnixSocketServer.DockerFixtures();
        foreach (var path in refusing.Keys.Where(k => k.StartsWith("/containers/") && k != "/containers/json").ToList())
        {
            refusing[path] = answer;
        }

        await using var refused = await UnixSocketServer.Start(refusing);
        using var tree = CheckupTests.FullTree();
        var (_, second) = await TwoVisits(
            tree,
            CheckupTests.FullRunner(),
            CheckupTests.FullRunner(),
            socket: docker.SocketPath,
            socketAgain: refused.SocketPath
        );
        Assert.DoesNotContain("running Docker containers: 0", second);
        AssertNotClosed(second, "Docker publishes port 5432 of db");
        Assert.Contains("Docker", CheckupTests.Section(second, "What we could not see"));
    }

    [Fact]
    public async Task TooLongAnAnswerFromDockerIsSaidSo()
    {
        await using var server = await UnixSocketServer.Start(
            new Dictionary<string, string> { ["/containers/json"] = "[" + new string(' ', 17 << 20) + "]" }
        );
        var obs = await new Docker().RunAsync(Env(socket: server.SocketPath), Ct);
        Assert.Equal(Sight.Failed, obs.Sight);
        Assert.Contains("longer than we read", obs.Why);
    }

    // ---- 7: a probe that saw only a part ----

    private static X509Certificate2 EndsSoon(string name)
    {
        using var key = RSA.Create(2048);
        return new CertificateRequest(
            "CN=" + name,
            key,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1
        ).CreateSelfSigned(FixedClock.Now.AddDays(-80), FixedClock.Now.AddDays(3));
    }

    [Fact]
    public async Task ACertificateThatDidNotComeBackIsNotGone()
    {
        using var tree = CheckupTests.FullTree();
        var (_, second) = await TwoVisits(
            tree,
            CheckupTests.FullRunner(),
            CheckupTests.FullRunner(),
            dial: (e, _) => Task.FromResult<X509Certificate2?>(EndsSoon("shop.example.org")),
            dialAgain: TestProbes.NoDial
        );
        AssertNotClosed(second, "The certificate for");
    }

    /// <summary>A star in the name of a certificate is a letter. The one that answered says nothing about its neighbour.</summary>
    [Fact]
    public async Task ACertificateForAllNamesDoesNotStandForOneOfThem()
    {
        using var tree = CheckupTests.FullTree();
        // Both on one port, where the name that is asked for decides which certificate comes.
        tree.Add(
            "etc/nginx/nginx.conf",
            "server { listen 443 ssl; server_name a.example.org; } server { listen 443 ssl; server_name shop.example.org; }"
        );
        Task<X509Certificate2?> Two(Web.Endpoint e, string? shops) =>
            Task.FromResult(
                e.Name == "a.example.org" ? EndsSoon("*.example.org")
                : e.Name == "shop.example.org" && shops is not null ? EndsSoon(shops)
                : null
            );
        var runner = CheckupTests.FullRunner();
        using var one = await CheckupTests.Run(runner, tree, dial: (e, _) => Two(e, "shop.example.org"));
        var shop = new RecordStore(one.Data)
            .Load()
            .Values.Single(r => r.Resources[0].Uid.EndsWith("CN=shop.example.org"));
        var answered = await AnswerCommandTests.Cli(
            one.Data,
            FixedClock.Now.AddHours(1),
            ["answer", shop.FindingInfo.Uid, "intended"]
        );
        Assert.Equal(0, answered.Code);
        using var two = await CheckupTests.Run(runner, tree, data: one.Data, at: Later, dial: (e, _) => Two(e, null));
        var after = new RecordStore(one.Data).Load()[shop.FindingInfo.Uid];
        Assert.Equal(FindingRecord.Answered, after.StatusId);
        Assert.NotNull(after.Unmapped.Ours.Answer);
    }

    [Fact]
    public async Task AWebServerFileThatWeDoNotOpenClosesNothing()
    {
        using var tree = CheckupTests.FullTree();
        const string site = "server { listen 9443 ssl; server_name shop.example.org; }";
        tree.Add("etc/nginx/nginx.conf", "user www-data; include sites-enabled/*;");
        tree.Add("etc/nginx/sites-enabled/shop", site);
        var (_, second) = await TwoVisits(
            tree,
            CheckupTests.FullRunner(),
            CheckupTests.FullRunner(),
            () =>
            {
                File.Delete(Path.Combine(tree.Root, "etc/nginx/sites-enabled/shop"));
                tree.Add("srv/web/.env", site);
                tree.Link("etc/nginx/sites-enabled/shop", "../../../srv/web/.env");
            },
            dial: (e, _) => Task.FromResult<X509Certificate2?>(e.Port == 9443 ? EndsSoon("shop.example.org") : null)
        );
        AssertNotClosed(second, "The certificate for");
    }

    [Fact]
    public async Task AWebServerFileThatStayedShutClosesNothing()
    {
        using var tree = CheckupTests.FullTree();
        tree.Add("etc/nginx/nginx.conf", "user root;");
        var (_, second) = await TwoVisits(tree, CheckupTests.FullRunner(), CheckupTests.FullRunner(), () =>
            tree.AddUnreadable("etc/nginx/nginx.conf")
        );
        AssertNotClosed(second, "The web server works as root");
    }

    [Fact]
    public async Task AFolderThatStayedShutClosesNothing()
    {
        TempTree.NotAsRoot();
        using var tree = CheckupTests.FullTree();
        var folder = Path.Combine(tree.Root, "srv/shop");
        try
        {
            var (_, second) = await TwoVisits(tree, CheckupTests.FullRunner(), CheckupTests.FullRunner(), () =>
                File.SetUnixFileMode(folder, UnixFileMode.None)
            );
            AssertNotClosed(second, "/srv/shop/.env can be read by");
        }
        finally
        {
            File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public async Task ADiskThatRefusedIsNotGone()
    {
        const string head =
            "Filesystem Type 1024-blocks Used Available Capacity Mounted on\n/dev/a ext4 100 10 90 10% /\n";
        using var tree = CheckupTests.FullTree();
        var (_, second) = await TwoVisits(
            tree,
            Say(CheckupTests.FullRunner(), "df.all", head + "/dev/b ext4 100 95 5 95% /srv/data\n"),
            CheckupTests
                .FullRunner()
                .With(
                    "df.all",
                    FakeRunner.Result(RunOutcome.Ok, head, exit: 1, stderr: "df: /srv/data: Permission denied\n")
                )
        );
        AssertNotClosed(second, "The disk at /srv/data is 95 % full");
    }

    [Fact]
    public async Task WhatWasCheckedInSpiteOfAGapIsClosed()
    {
        TempTree.NotAsRoot();
        // The other side: a folder that stays shut for good must not keep everything else open for ever.
        using var tree = CheckupTests.FullTree();
        tree.Add("srv/shut/x");
        var shut = Path.Combine(tree.Root, "srv/shut");
        File.SetUnixFileMode(shut, UnixFileMode.None);
        try
        {
            var (_, second) = await TwoVisits(tree, CheckupTests.FullRunner(), CheckupTests.FullRunner(), () =>
                File.SetUnixFileMode(Path.Combine(tree.Root, "srv/shop/.env"), UnixFileMode.UserRead)
            );
            Assert.Contains("gone: 1,", second);
            Assert.Contains("/srv/shop/.env", CheckupTests.Section(second, "Since the last visit"));
        }
        finally
        {
            File.SetUnixFileMode(shut, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    // ---- 8: garbage with exit code 0 ----

    [Theory]
    [InlineData("ss.tcp", "what is this\nand this\n", "port 9100")]
    [InlineData("df.all", "what is this\nand this\n", "The disk at /")]
    [InlineData("systemctl.failed", "Broken pipe while talking\n", "nightly-report.service")]
    [InlineData("kubectl.pods", "{}", "does not declare a non-root user")]
    [InlineData("kubectl.pods", "", "does not declare a non-root user")]
    [InlineData("kubectl.pods", "{\"items\":null}", "does not declare a non-root user")]
    [InlineData("kubectl.networkpolicies", "{}", "does not declare a non-root user")]
    public async Task GarbageIsNotAnAllClear(string command, string output, string earlier)
    {
        using var tree = CheckupTests.FullTree();
        var (first, second) = await TwoVisits(
            tree,
            CheckupTests.FullRunner(),
            Say(CheckupTests.FullRunner(), command, output)
        );
        Assert.Contains(earlier, first);
        AssertNotClosed(second, earlier);
        Assert.Contains(command.Split('.')[0], CheckupTests.Section(second, "What we could not see"));
        Assert.DoesNotContain("The service Broken", second);
        Assert.DoesNotContain("listeners: 0", second);
    }

    [Fact]
    public async Task OneLineThatCannotBeReadIsSaid()
    {
        using var tree = CheckupTests.FullTree();
        var runner = Say(CheckupTests.FullRunner(), "ss.tcp", Fixture.Text("host/ss_tcp.txt") + "LISTEN what\n");
        using var r = await CheckupTests.Run(runner, tree);
        Assert.Contains("1 line", CheckupTests.Section(r.Note, "What we could not see"));
        Assert.Contains("port 9100", r.Note);
    }

    [Theory]
    [InlineData("""{"data":{"attributes":{"summary":{}}}}""")]
    [InlineData("{}")]
    public async Task CountsThatAreMissingAreNotZero(string answer)
    {
        var obs = await new HostUpdates().RunAsync(Env(Say(new FakeRunner([]), "pro.updates", answer)), Ct);
        Assert.Equal(Sight.Failed, obs.Sight);
    }

    // ---- 9: sentences ----

    private static string Note(params Observation[] seen)
    {
        var (found, blind) = Checker.Run(seen, Build.Now);
        return NoteRenderer.Render(
            new Visit(
                "v",
                "testhost",
                Build.Now,
                true,
                seen,
                Lifecycle.Merge(new Dictionary<string, FindingRecord>(), found, blind, Build.Now),
                blind,
                ReachBuilder.Build(seen),
                "",
                default
            )
        );
    }

    [Fact]
    public void UpdatesFromExtendedSupportAreSecurityUpdates()
    {
        var note = Note(Build.Seen("host.updates", new Updates(25, 0, 25, false, true, Build.Now, TimeSpan.Zero)));
        Assert.DoesNotContain("not about security", note);
        Assert.Contains("25 security updates", note);
    }

    [Fact]
    public void APortPublishedOnOneAddressIsNotOnEveryNetwork()
    {
        var one = Build.Container("a", published: [new("203.0.113.5", 3000, 3000, "tcp")]);
        var note = Note(Build.Docker(one));
        Assert.DoesNotContain("every network", note);
        Assert.Contains("203.0.113.5", CheckupTests.Section(note, "Yours to decide"));
        Assert.DoesNotContain("every network", Note(Build.Docker(one, one with { Name = "b" })));
    }

    private const string PodWithPort = """
        {"items":[{"metadata":{"namespace":"shop","name":"m-0","ownerReferences":[{"kind":"StatefulSet","name":"m","controller":true}]},
          "spec":{"containers":[{"name":"m","image":"m:1","ports":[{"containerPort":9090,"hostPort":9090,"protocol":"PROTO","hostIP":"ADDRESS"}]}]},"status":{"phase":"Running"}}]}
        """;

    private static async Task<Observation> Pod(string proto, string address, string name = "m") =>
        await new Kube().RunAsync(
            Env(
                Say(
                    KubeProbeTests.Cluster(),
                    "kubectl.pods",
                    PodWithPort.Replace("PROTO", proto).Replace("ADDRESS", address).Replace("\"m\"", $"\"{name}\"")
                ),
                config: "/some/config"
            ),
            Ct
        );

    [Fact]
    public async Task AHostPortIsNotTheServersNetwork()
    {
        var note = Note(await Pod("TCP", ""));
        Assert.Contains("opens port 9090", note);
        Assert.DoesNotContain("rules between apps", note);
        var obs = await Pod("TCP", "");
        var kube = (KubeState)obs.Data!;
        var many = Note(
            obs with
            {
                Data = kube with { Workloads = [kube.Workloads[0], kube.Workloads[0] with { Name = "n" }] },
            }
        );
        Assert.DoesNotContain("share the server's own network", many);
        Assert.DoesNotContain("rules between apps", many);
    }

    [Fact]
    public async Task AHostPortKeepsItsAddressAndProtocol()
    {
        var map = ReachBuilder.Build([await Pod("UDP", "127.0.0.1")]);
        var door = Assert.Single(map.Nodes, n => n.Id.EndsWith("/9090"));
        Assert.Equal(("listener:udp/127.0.0.1/9090", Zone.ThisServer), (door.Id, door.Zone));
        var services = Fixture.Text("kube/services.json").Replace("\"TCP\"", "\"UDP\"");
        var obs = await new Kube().RunAsync(
            Env(Say(KubeProbeTests.Cluster(), "kubectl.services", services), config: "/some/config"),
            Ct
        );
        Assert.Contains(ReachBuilder.Build([obs]).Nodes, n => n.Id == "listener:udp/0.0.0.0/30080");
    }

    [Fact]
    public void CertificatesThatEndedDoNotEndSoon()
    {
        var note = Note(
            Build.Web(Build.Cert(TimeSpan.FromDays(-30)), Build.CertOn("127.0.0.1:8443", TimeSpan.FromDays(-30)))
        );
        Assert.Contains("2 certificates have ended or end soon", note);
    }

    [Fact]
    public void TenRestartsAreNotAgainAndAgain()
    {
        var note = Note(Build.Docker(Build.Container("a", restarts: 10), Build.Container("b", restarts: 11)));
        Assert.DoesNotContain("do not come up", note);
        Assert.DoesNotContain("again and again", note);
        Assert.Contains("have restarted 10 times or more", note);
    }

    // ---- should fix ----

    [Fact]
    public void WordingSaysWhatWasSeen()
    {
        var ports = Note(Build.Listeners(("tcp", "0.0.0.0", 5432), ("tcp", "0.0.0.0", 9100), ("udp", "0.0.0.0", 9101)));
        Assert.DoesNotContain("answers", CheckupTests.Section(ports, "Yours to decide"));
        Assert.Equal(2, ports.Split("We cannot see whether a firewall").Length - 1);
        var flux = Note(
            Build.Kube(s =>
                s with
                {
                    Flux = [new("flux-system", "kustomization", "shop", false, false, "Progressing")],
                }
            )
        );
        Assert.DoesNotContain("nothing else says so", flux);
        Assert.DoesNotContain("do not arrive", flux);
    }

    [Fact]
    public void NotEveryClusterIsK3s()
    {
        Assert.DoesNotContain("k3s", Note(Build.Web(Build.CertOn(":6443", TimeSpan.FromDays(5)))));
        var k3s = Build.CertOn(":6443", TimeSpan.FromDays(5)) with { Subject = "CN=k3s, O=k3s", DnsNames = [] };
        var note = Note(Build.Web(k3s));
        // It looks at this one every few hours. So when it is about to end, a restart that nobody made is not the cause.
        Assert.Contains("k3s renews it by itself long before, and that has not happened.", note);
        Assert.Contains("Look why k3s did not renew it.", note);
        Assert.DoesNotContain("only when it restarts", note);
    }

    [Fact]
    public void SitesOfAWebServerThatDoesNotRunAreNotOpen()
    {
        Observation web = Build.Seen(
            "web",
            new WebState("www-data", [new(["a.example.org"], ["443 ssl"], [], true, "f")], [], [])
        );
        var stopped = ReachBuilder.Build([.. Build.Listeners(("tcp", "0.0.0.0", 22)), web]);
        Assert.Equal(Zone.Unknown, stopped.Nodes.Single(n => n.Kind == "site").Zone);
        Assert.Contains(stopped.Caveats, c => c.Contains("nothing listens"));
        var running = ReachBuilder.Build([.. Build.Listeners(("tcp", "0.0.0.0", 443)), web]);
        Assert.Equal(Zone.Anywhere, running.Nodes.Single(n => n.Kind == "site").Zone);
        Assert.Contains(running.Caveats, c => c.Contains("its files"));
    }

    [Fact]
    public async Task ASocketPathThatIsWrongIsSaid()
    {
        await using var docker = await UnixSocketServer.Start(UnixSocketServer.DockerFixtures());
        using var tree = CheckupTests.FullTree();
        var (_, second) = await TwoVisits(
            tree,
            CheckupTests.FullRunner(),
            CheckupTests.FullRunner(),
            socket: docker.SocketPath,
            socketAgain: "/nonexistent/dokcer.sock"
        );
        AssertNotClosed(second, "Docker publishes port 5432 of db");
        Assert.Contains("--docker-socket", CheckupTests.Section(second, "What we could not see"));
    }

    [Fact]
    public async Task WhatWasThereLastTimeIsNotGoneAtOnce()
    {
        await using var docker = await UnixSocketServer.Start(UnixSocketServer.DockerFixtures());
        using var tree = CheckupTests.FullTree();
        using var one = await CheckupTests.Run(CheckupTests.FullRunner(), tree, docker.SocketPath);
        // Nobody named a socket and none is there: on its own that is a server without Docker.
        using var two = await CheckupTests.Run(CheckupTests.FullRunner(), tree, data: one.Data, at: Later);
        AssertNotClosed(two.Note, "Docker publishes port 5432 of db");
        Assert.Contains("we saw it last time", CheckupTests.Section(two.Note, "What we could not see"));
        // Still away the time after that: then it is gone.
        using var three = await CheckupTests.Run(
            CheckupTests.FullRunner(),
            tree,
            data: one.Data,
            at: Later.AddHours(1)
        );
        Assert.Contains(
            "Docker publishes port 5432 of db",
            CheckupTests.Section(three.Note, "Since the last visit").Split("\nGone. ")[1]
        );
        Assert.DoesNotContain("Docker", CheckupTests.Section(three.Note, "What we could not see"));
    }

    [Fact]
    public async Task AVisitThatCouldNotSeeIsNotTheOneOfGrace()
    {
        await using var docker = await UnixSocketServer.Start(UnixSocketServer.DockerFixtures());
        await using var broken = await UnixSocketServer.Start(
            new Dictionary<string, string> { ["/containers/json"] = "status 500" }
        );
        using var tree = CheckupTests.FullTree();
        using var one = await CheckupTests.Run(CheckupTests.FullRunner(), tree, docker.SocketPath);
        using var two = await CheckupTests.Run(
            CheckupTests.FullRunner(),
            tree,
            broken.SocketPath,
            data: one.Data,
            at: Later
        );
        AssertNotClosed(two.Note, "Docker publishes port 5432 of db");
        // The first visit on which it is away. We cannot say that we saw it last time.
        using var three = await CheckupTests.Run(
            CheckupTests.FullRunner(),
            tree,
            data: one.Data,
            at: Later.AddHours(1)
        );
        AssertNotClosed(three.Note, "Docker publishes port 5432 of db");
        Assert.DoesNotContain("we saw it last time", three.Note);
        Assert.Contains(
            "last time we could not see whether it was there",
            CheckupTests.Section(three.Note, "What we could not see")
        );
        using var four = await CheckupTests.Run(CheckupTests.FullRunner(), tree, data: one.Data, at: Later.AddHours(2));
        Assert.Contains(
            "Docker publishes port 5432 of db",
            CheckupTests.Section(four.Note, "Since the last visit").Split("Gone:")[^1]
        );
    }

    [Fact]
    public async Task AFileFromTheFarFutureBlindsNothing()
    {
        using var tree = new TempTree();
        var file = tree.Add("srv/.env", "", Mode644);
        using var touch = Process.Start("touch", ["-d", "@300000000000", file])!;
        await touch.WaitForExitAsync(Ct);
        var obs = await ProbeList.RunGuarded(new HostBasics(), Env(root: tree.Root), Ct);
        Assert.Equal("/srv/.env", Assert.Single(Assert.IsType<Basics>(obs.Data).SecretLikeFiles).Path);
        Json(obs);
    }

    [Fact]
    public async Task APipeDoesNotHoldUpTheVisit()
    {
        using var tree = new TempTree();
        tree.Add("etc/nginx/nginx.conf", "user www-data; include pipe.conf;");
        using var mkfifo = Process.Start("mkfifo", [Path.Combine(tree.Root, "etc/nginx/pipe.conf")])!;
        await mkfifo.WaitForExitAsync(Ct);
        var obs = await Task.Run(() => new Web(TestProbes.NoDial).RunAsync(Env(root: tree.Root), Ct), Ct)
            .WaitAsync(TimeSpan.FromSeconds(3), Ct);
        Assert.Equal(["/etc/nginx/pipe.conf"], ((WebState)obs.Data!).Unreadable);
    }

    [Fact]
    public async Task WhatIsThereAlreadyIsClosedToOthers()
    {
        using var tree = CheckupTests.FullTree();
        using var place = new TempTree();
        var data = Directory.CreateDirectory(Path.Combine(place.Root, "data"), (UnixFileMode)0b111_101_101).FullName;
        var note = place.Add("note.md", "old and much longer " + new string('x', 100_000), Mode644);
        using var r = await CheckupTests.Run(CheckupTests.FullRunner(), tree, data: data, more: ["--out", note]);
        Assert.Equal((UnixFileMode)0b111_000_000, File.GetUnixFileMode(data));
        Assert.Equal((UnixFileMode)0b110_000_000, File.GetUnixFileMode(note));
        Assert.Equal(File.ReadAllText(r.Files.Single(f => f.EndsWith("note.md"))), File.ReadAllText(note));
    }

    [Fact]
    public async Task AFolderWithOtherThingsInItKeepsItsMode()
    {
        // Named by hand, a data folder can be one that is used for more. Only what is ours is closed.
        using var tree = CheckupTests.FullTree();
        using var place = new TempTree();
        place.Add("something/else.txt");
        File.SetUnixFileMode(place.Root, (UnixFileMode)0b111_101_101);
        Directory.CreateDirectory(Path.Combine(place.Root, "records"), (UnixFileMode)0b111_101_101);
        await CheckupTests.Run(CheckupTests.FullRunner(), tree, data: place.Root); // the folder goes away with "place"
        Assert.Equal((UnixFileMode)0b111_101_101, File.GetUnixFileMode(place.Root));
        Assert.All(["records", "visits"], f =>
            Assert.Equal((UnixFileMode)0b111_000_000, File.GetUnixFileMode(Path.Combine(place.Root, f)))
        );
    }

    [Fact]
    public async Task TheFirstGroupOfAnAccountCounts()
    {
        using var tree = new TempTree().AddFixtures("host/etc", "etc");
        tree.Add("etc/passwd", Fixture.Text("host/etc/passwd") + "carl:x:1002:999::/home/carl:/bin/bash\n");
        var b = (Basics)(await new HostBasics().RunAsync(Env(root: tree.Root), Ct)).Data!;
        Assert.Equal(["anna", "carl", "deploy"], b.RootEquivalent["docker"].Order());
    }

    // ---- notes ----

    [Fact]
    public async Task AnEscapedSignStillEndsTheName()
    {
        var answers = UnixSocketServer.DockerFixtures();
        answers["/containers/aaa111/json"] = answers["/containers/aaa111/json"].Replace("PLAIN=", "PLAIN\\u003d");
        await using var server = await UnixSocketServer.Start(answers);
        var obs = await new Docker().RunAsync(Env(socket: server.SocketPath), Ct);
        Assert.Equal(
            ["DB_PASSWORD", "PORT", "PLAIN"],
            ((DockerState)obs.Data!).Containers.Single(c => c.Name == "shop-app").EnvNames
        );
    }

    [Fact]
    public async Task AFolderThatIsALinkIsSaid()
    {
        using var tree = CheckupTests.FullTree();
        Directory.CreateSymbolicLink(Path.Combine(tree.Root, "home"), "srv");
        using var r = await CheckupTests.Run(CheckupTests.FullRunner(), tree);
        Assert.Contains("/home is a link", CheckupTests.Section(r.Note, "What we could not see"));
    }

    // ---- limits ----

    private sealed class Hangs : IProbe
    {
        public string Id => "test.hangs";
        public string Title => "Hangs";
        public ManualResetEventSlim Enough { get; } = new();

        /// <summary>Like a read from a dead network folder: it looks at no token and does not come back.</summary>
        public Task<Observation> RunAsync(ProbeEnv env, CancellationToken ct)
        {
            Enough.Wait(CancellationToken.None);
            return Task.FromResult(Build.Seen(Id, new Listeners([], true)));
        }
    }

    [Fact]
    public async Task AProbeThatHangsIsLeftBehind()
    {
        var probe = new Hangs();
        var clock = Stopwatch.StartNew();
        var obs = await ProbeList.RunGuarded(probe, Env(), Ct, TimeSpan.FromMilliseconds(100));
        probe.Enough.Set();
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"took {clock.Elapsed}");
        Assert.Equal((Sight.Failed, "test.hangs"), (obs.Sight, obs.Probe));
        Assert.Contains("not finished", obs.Why);
    }

    private static async Task<(string[] Files, Gap[] Gaps)> Walk(TempTree tree, SecretWalk.Limits limits)
    {
        var obs = await new HostBasics(limits).RunAsync(Env(root: tree.Root), Ct);
        return (
            [.. ((Basics)obs.Data!).SecretLikeFiles.Select(f => f.Path)],
            [.. obs.Gaps.Where(g => g.What.Contains("secret-like"))]
        );
    }

    [Fact]
    public async Task CodeUnderHomeIsLookedAtEightLevelsDeep()
    {
        using var tree = new TempTree();
        // The start is the first level, as it always was.
        tree.Add("home/2/3/4/5/6/7/8/.env");
        tree.Add("srv/2/3/4/5/.env");
        var (files, gaps) = await Walk(tree, new());
        Assert.Equal(["/home/2/3/4/5/6/7/8/.env", "/srv/2/3/4/5/.env"], files);
        Assert.Empty(gaps);

        tree.Add("home/2/3/4/5/6/7/8/9/.env");
        tree.Add("srv/2/3/4/5/6/.env");
        (files, gaps) = await Walk(tree, new());
        Assert.Equal(2, files.Length);
        var gap = Assert.Single(gaps);
        Assert.Contains("2 folders further down", gap.What);
        Assert.Equal(["file/home/2/3/4/5/6/7/8/9/*", "file/srv/2/3/4/5/6/*"], gap.Subjects!);
        Assert.Equal(["R-SECRET-01"], gap.Rules);
    }

    [Fact]
    public async Task TheWalkStopsAtItsCountAndSaysSo()
    {
        using var tree = new TempTree();
        tree.Add("home/a/.env");
        for (var i = 0; i < 20; i++)
        {
            tree.Add($"srv/b/{i:00}.txt");
        }

        tree.Add("srv/c/.env");
        var (files, gaps) = await Walk(tree, new(Entries: 10));
        Assert.Equal(["/home/a/.env"], files);
        var gap = Assert.Single(gaps);
        Assert.Contains("10 files and folders", gap.Why);
        Assert.Contains("file/srv/c/*", gap.Subjects!);
        Assert.Contains("file/home/a/.env", gap.Except); // seen, so it can still be found gone
    }

    [Fact]
    public async Task TheWalkStopsAtItsTimeAndSaysSo()
    {
        using var tree = new TempTree();
        tree.Add("home/a/.env");
        tree.Add("srv/dead/.env");
        using var enough = new ManualResetEventSlim();
        var clock = Stopwatch.StartNew();
        var (files, gaps) = await Walk(tree, new(Time: TimeSpan.FromMilliseconds(500), List: path =>
            {
                if (path.EndsWith("dead"))
                {
                    enough.Wait(CancellationToken.None);
                }

                return FolderNames.In(path);
            }));
        enough.Set();
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"took {clock.Elapsed}");
        Assert.Equal(["/home/a/.env"], files); // what was found before is kept
        Assert.Equal(["file/srv/dead/*"], Assert.Single(gaps).Subjects!);
    }

    /// <summary>A clock that moves only when a test says so, so that no machine is too fast or too slow for it.</summary>
    private sealed class HandClock : TimeProvider
    {
        public TimeSpan Passed { get; set; }
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Passed.Ticks;

        public override DateTimeOffset GetUtcNow() => FixedClock.Now + Passed;
    }

    [Fact]
    public async Task AskingForCertificatesHasALimitToo()
    {
        using var tree = new TempTree();
        tree.Add(
            "etc/nginx/nginx.conf",
            "server { listen 127.0.0.1:81 ssl; } server { listen 127.0.0.1:82 ssl; } server { listen 127.0.0.1:83 ssl; }"
        );
        var clock = new HandClock();
        var asked = new List<int>();
        var web = new Web(
            (e, _) =>
            {
                asked.Add(e.Port);
                clock.Passed += TimeSpan.FromSeconds(40);
                return TestProbes.NoDial(e, default);
            }
        );
        var obs = await web.RunAsync(Env(root: tree.Root) with { Clock = clock }, Ct);
        Assert.Equal([81, 82], asked); // at 0 and at 40 seconds; at 80 it is over
        Assert.Contains(obs.Gaps, g => g.Why.Contains("127.0.0.1:83") && g.Subjects is ["certificate/127.0.0.1:83/*"]);
    }

    /// <summary>Notices the stop, and needs a moment to clean up after itself.</summary>
    private sealed class CleansUp : IProbe
    {
        public string Id => "test.cleans-up";
        public string Title => "Cleans up";
        public TaskCompletionSource Started { get; } = new();
        public bool Clean { get; private set; }

        public async Task<Observation> RunAsync(ProbeEnv env, CancellationToken ct)
        {
            Started.SetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            finally
            {
                await Task.Delay(200, CancellationToken.None);
                Clean = true;
            }
            throw new InvalidOperationException();
        }
    }

    [Fact]
    public async Task AStoppedVisitWaitsForItsProbe()
    {
        var probe = new CleansUp();
        using var stop = new CancellationTokenSource();
        var visit = ProbeList.RunGuarded(probe, Env(), stop.Token);
        await probe.Started.Task;
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => visit);
        Assert.True(probe.Clean, "we left before the probe was done");
    }

    [Fact]
    public async Task AStoppedVisitDoesNotWaitForEver()
    {
        var probe = new Hangs();
        using var stop = new CancellationTokenSource();
        var visit = ProbeList.RunGuarded(probe, Env(), stop.Token);
        var clock = Stopwatch.StartNew();
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => visit);
        probe.Enough.Set();
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"took {clock.Elapsed}");
    }

    // ---- links and folders that were left out, on a second visit ----

    [Fact]
    public async Task AFolderThatMovedBehindALinkIsNotGone()
    {
        using var tree = CheckupTests.FullTree();
        var (_, second) = await TwoVisits(tree, CheckupTests.FullRunner(), CheckupTests.FullRunner(), () =>
        {
            Directory.CreateDirectory(Path.Combine(tree.Root, "data"));
            Directory.Move(Path.Combine(tree.Root, "srv/shop"), Path.Combine(tree.Root, "data/shop"));
            Directory.CreateSymbolicLink(Path.Combine(tree.Root, "srv/shop"), "../data/shop");
        });
        AssertNotClosed(second, "/srv/shop/.env can be read by");
        Assert.Contains("behind 1 link", CheckupTests.Section(second, "What we could not see"));
    }

    [Fact]
    public async Task AFileThatMovedBehindALinkIsNotGone()
    {
        using var tree = CheckupTests.FullTree();
        var (_, second) = await TwoVisits(tree, CheckupTests.FullRunner(), CheckupTests.FullRunner(), () =>
        {
            File.Move(Path.Combine(tree.Root, "srv/shop/.env"), Path.Combine(tree.Root, "settings"));
            File.CreateSymbolicLink(Path.Combine(tree.Root, "srv/shop/.env"), "../../settings");
        });
        AssertNotClosed(second, "/srv/shop/.env can be read by");
    }

    [Fact]
    public async Task OnlyLinksThatCanHideSomethingAreSaid()
    {
        using var tree = new TempTree();
        tree.Add("etc/plain.conf");
        File.CreateSymbolicLink(Path.Combine(tree.Root, "etc/other.conf"), "plain.conf"); // a file whose name says nothing
        File.CreateSymbolicLink(Path.Combine(tree.Root, "etc/masked.service"), "/dev/null");
        Assert.Empty((await Walk(tree, new())).Gaps);
        File.CreateSymbolicLink(Path.Combine(tree.Root, "etc/unmounted"), "/nonexistent/disk"); // nobody knows what is there
        Assert.Equal(
            ["file/etc/unmounted", "file/etc/unmounted/*"],
            Assert.Single((await Walk(tree, new())).Gaps).Subjects!
        );
    }

    [Fact]
    public async Task AFixedFileIsGoneHoweverManyFoldersWereLeftOut()
    {
        using var tree = CheckupTests.FullTree();
        for (var i = 0; i < 250; i++)
        {
            Directory.CreateDirectory(Path.Combine(tree.Root, $"home/anna/p{i:000}/4/5/6/7/8/9"));
        }

        var old = tree.Add("home/anna/old/.env", "", Mode644);
        foreach (var folder in new[] { "home", "home/anna", "home/anna/old" })
        {
            File.SetUnixFileMode(Path.Combine(tree.Root, folder), (UnixFileMode)0b111_101_101);
        }

        var (first, second) = await TwoVisits(tree, CheckupTests.FullRunner(), CheckupTests.FullRunner(), () =>
            File.Delete(old)
        );
        Assert.Contains("250 folders further down", first);
        Assert.Contains(
            "/home/anna/old/.env can be read by",
            CheckupTests.Section(second, "Since the last visit").Split("Gone:")[^1]
        );
        Assert.DoesNotContain("/home/anna/old/.env", CheckupTests.Section(second, "Everything we saw"));
    }

    // ---- the user of a container ----

    [Theory]
    [InlineData("\"User\":\"\"", "", 0)]
    [InlineData("\"Shell\":null", "", 0)] // newer Docker leaves an empty user out
    [InlineData("\"User\":\"app\"", "app", 0)]
    [InlineData("status 403", null, 1)]
    [InlineData("status 404", null, 1)]
    [InlineData("status 500", null, 1)]
    [InlineData("whole {}", null, 1)] // one odd image says nothing about the others
    [InlineData("whole {\"Config\":null}", null, 1)]
    [InlineData("whole <html>hunter2hunter", null, 1)]
    public async Task TheImageIsAskedWhenTheContainerSaysNothing(string answer, string? user, int gaps)
    {
        var answers = UnixSocketServer.DockerFixtures();
        var image = answers.Keys.Single(k => k.StartsWith("/images/"));
        answers[image] =
            answer.StartsWith("status") ? answer
            : answer.StartsWith("whole ") ? answer[6..]
            : answers[image].Replace("\"User\":\"\"", answer);
        await using var server = await UnixSocketServer.Start(answers);
        var obs = await new Docker().RunAsync(Env(socket: server.SocketPath), Ct);
        Assert.Equal(user, ((DockerState)obs.Data!).Containers.Single(c => c.Name == "db").ImageUser);
        Canary.AssertNone(Json(obs));
        var found = Checker.Run([obs], Build.Now).Found.Where(f => f.FindingInfo.Analytic.Uid == "R-PRIV-06").ToList();
        Assert.Equal(user == "" ? 1 : 0, found.Count);
        Assert.Equal(gaps, obs.Gaps.Count);
        if (gaps > 0)
        {
            Assert.Equal(["R-PRIV-02", "R-PRIV-06"], obs.Gaps[0].Rules);
            Assert.Equal(["docker/db", "docker-app/db"], obs.Gaps[0].Subjects!);
        }
    }

    [Fact]
    public void AContainerWithoutAUserIsCountedForItsProject()
    {
        Container[] shop = [Build.Container("a", user: ""), Build.Container("b", user: ""), Build.Container("c")];
        var note = Note(Build.Docker(shop));
        Assert.Contains("No user is set for 2 of 3 containers of the Compose project shop (a, b), so they start", note);
        Assert.Contains("container's root", note);
        Assert.DoesNotContain("root on the server", note);
        // One of them kept its details to itself. A count over a part would be wrong, so nothing is said.
        var seen = Build.Docker(shop)[0];
        Assert.DoesNotContain(
            "No user is set",
            Note(seen with { Data = (DockerState)seen.Data! with { HiddenApps = ["shop"] } })
        );
    }
}
