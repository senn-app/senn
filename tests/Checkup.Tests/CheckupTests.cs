using System.Diagnostics;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Checkup.Probes;
using Checkup.Run;
using Checkup.Tests.Support;

namespace Checkup.Tests;

public class CheckupTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal sealed record Result(int Code, string Note, string Errors, string Data) : IDisposable
    {
        public IEnumerable<string> Files =>
            Directory.Exists(Data) ? Directory.EnumerateFiles(Data, "*", SearchOption.AllDirectories) : [];

        public void Dispose()
        {
            if (Directory.Exists(Data))
            {
                Directory.Delete(Data, true);
            }
        }
    }

    internal static string Section(string note, string title)
    {
        var at = note.IndexOf(title, note.IndexOf("\n## ", StringComparison.Ordinal), StringComparison.Ordinal);
        while (
            at >= 0
            && note.LastIndexOf("\n## ", at, StringComparison.Ordinal) is var line
            && note.IndexOf('\n', line + 1) < at
        )
        {
            at = note.IndexOf(title, at + 1, StringComparison.Ordinal);
        }

        Assert.True(at >= 0, $"no section {title} in:\n{note}");
        var end = note.IndexOf("\n## ", at, StringComparison.Ordinal);
        return note[at..(end < 0 ? note.Length : end)];
    }

    internal static async Task<Result> Run(
        IRunner runner,
        TempTree tree,
        string socket = "/nonexistent.sock",
        string? data = null,
        DateTimeOffset? at = null,
        Web.Dialer? dial = null,
        bool asRoot = false,
        SecretWalk.Limits? walk = null,
        params string[] more
    )
    {
        data ??= TempTree.NewData();
        var (output, errors) = (new StringWriter(), new StringWriter());
        var code = await Program.RunAsync(
            ["checkup", "--data", data, "--root", tree.Root, "--docker-socket", socket, .. more],
            output,
            errors,
            (_, _) => runner,
            new FixedClock(at ?? FixedClock.Now),
            [
                .. TestProbes
                    .With(dial ?? TestProbes.NoDial)
                    .Select(p => p is HostBasics && walk is not null ? new HostBasics(walk) : p),
            ],
            Ct,
            asRoot: asRoot
        );
        return new Result(code, output.ToString(), errors.ToString(), data);
    }

    internal static TempTree FullTree()
    {
        var tree = new TempTree().AddFixtures("host/etc", "etc").AddFixtures("web");
        tree.Add("etc/hostname", "testhost\n");
        tree.Add("srv/shop/.env", "PASSWORD=" + Canary.Values[0], (UnixFileMode)0b110_100_100);
        foreach (var folder in new[] { "", "srv", "srv/shop" })
        {
            File.SetUnixFileMode(Path.Combine(tree.Root, folder), (UnixFileMode)0b111_101_101);
        }

        return tree.AddPackageList("archive.example.org", age: TimeSpan.FromHours(5));
    }

    internal static FakeRunner FullRunner() =>
        KubeProbeTests
            .Cluster()
            .With("ss.tcp", "host/ss_tcp.txt")
            .With("ss.udp", "host/ss_udp.txt")
            .With("df.all", "host/df.txt")
            .With("systemctl.failed", "host/failed_units.txt")
            .With("pro.updates", "host/pro_updates.json")
            .With("pro.reboot", "host/pro_reboot.json")
            .With("pro.unattended", "host/pro_unattended.json");

    [Fact]
    public async Task WithBlindProbes()
    {
        await using var docker = await UnixSocketServer.Start(
            new Dictionary<string, string> { ["/containers/json"] = "status 403" }
        );
        using var tree = new TempTree();
        var config = tree.Add("config", "x");
        var runner = new FakeRunner([]) // ss is missing
            .With("kubectl.pods", FakeRunner.Result(RunOutcome.Ok, exit: 1, stderr: "Error from server (Forbidden)"))
            .With("pro.updates", FakeRunner.Result(RunOutcome.Timeout))
            .With("df.all", "host/df.txt")
            .With("systemctl.failed", "host/failed_units.txt");
        using var r = await Run(runner, tree, docker.SocketPath, more: ["--kubeconfig", config]);
        Assert.Equal(0, r.Code);
        Assert.Contains("## What we could not see", r.Note);
        var sides = Section(r.Note, "could not see").Split("We saw these only in part:");
        Assert.Equal([4, 2], sides.Select(s => s.Split("\n- ").Length - 1)); // of the server's own facts and the web server we saw a part
        Assert.Contains("ss is not installed", r.Note);
    }

    [Fact]
    public async Task PlainHost()
    {
        using var tree = new TempTree();
        var runner = Fake.With("ss.tcp", FakeRunner.Result(RunOutcome.Ok, "LISTEN 0 1 0.0.0.0:22 0.0.0.0:*\n"))
            .With("ss.udp", "host/ss_udp.txt")
            .With("df.all", "host/df.txt")
            .With("systemctl.failed", "host/failed_units.txt");
        using var r = await Run(runner, tree);
        Assert.Equal(0, r.Code);
        var blind = Section(r.Note, "What we could not see");
        Assert.All(["Docker", "Kubernetes", "nginx", "web server"], w =>
            Assert.DoesNotContain(w, blind, StringComparison.OrdinalIgnoreCase)
        );
    }

    [Fact]
    public async Task NoCanaryAnywhere()
    {
        await using var docker = await UnixSocketServer.Start(UnixSocketServer.DockerFixtures());
        using var tree = FullTree();
        using var r = await Run(FullRunner(), tree, docker.SocketPath);
        Assert.Equal(0, r.Code);
        Assert.NotEmpty(r.Files);
        Canary.AssertNone([r.Note, r.Errors, .. r.Files.Select(File.ReadAllText)]);
        foreach (
            var line in JsonDocument
                .Parse(File.ReadAllText(r.Files.Single(f => f.EndsWith("findings.json"))))
                .RootElement.EnumerateArray()
        )
        {
            Schema.AssertValid(line.GetRawText());
        }
    }

    [Fact]
    public async Task SecondVisitKnowsTheFirst()
    {
        using var tree = FullTree();
        using var first = await Run(FullRunner(), tree);
        using var second = await Run(FullRunner(), tree, data: first.Data, at: FixedClock.Now.AddHours(1));
        Assert.DoesNotContain("## Since the last visit", first.Note);
        Assert.Contains("new: 0, gone: 0, still there: ", second.Note);
        Assert.Equal(2, Directory.EnumerateDirectories(Path.Combine(first.Data, "visits")).Count());
    }

    /// <summary>The help, the weekly note and the data folder have the name of the program, and the version is said.</summary>
    [Fact]
    public async Task ItSaysItsName()
    {
        var help = new StringWriter();
        await Program.RunAsync(
            ["help"],
            help,
            help,
            (_, _) => FullRunner(),
            new FixedClock(FixedClock.Now),
            [],
            TestContext.Current.CancellationToken
        );
        using var server = new MadeUpServer();
        var version = new StringWriter();
        await Program.RunAsync(
            ["version"],
            version,
            version,
            (_, _) => FullRunner(),
            new FixedClock(FixedClock.Now),
            [],
            TestContext.Current.CancellationToken
        );
        Assert.NotEmpty(version.ToString());
        var folder = CheckupOptions.DefaultData();
        Assert.Equal("senn", Path.GetFileName(folder));
        Assert.StartsWith("Senn: looks at a server", help.ToString());
        Assert.StartsWith("# Weekly note", await server.Weekly());
    }

    [Fact]
    public async Task Large()
    {
        var ss = string.Concat(
            Enumerable
                .Range(0, 500)
                .Select(i => $"LISTEN 0 1 {(i % 5 == 0 ? "0.0.0.0" : "127.0.0.1")}:{10000 + i} 0.0.0.0:*\n")
        );
        var pods =
            "{\"items\":["
            + string.Join(
                ",",
                Enumerable
                    .Range(0, 2000)
                    .Select(i =>
                        $$$"""
                        {"metadata":{"namespace":"ns{{{i % 40}}}","name":"app{{{i
                            % 700}}}-6d5f7c9b8d-{{{i:x5}}}","ownerReferences":[{"kind":"ReplicaSet","name":"app{{{i
                            % 700}}}-6d5f7c9b8d","controller":true}]},"spec":{"containers":[{"name":"app","image":"app:1","env":[{"name":"A","value":"b"}]}]},"status":{"phase":"Running"}}
                        """
                    )
            )
            + "]}";
        var runner = FullRunner()
            .With("ss.tcp", FakeRunner.Result(RunOutcome.Ok, ss))
            .With("kubectl.pods", FakeRunner.Result(RunOutcome.Ok, pods));
        using var tree = FullTree();
        var clock = Stopwatch.StartNew();
        using var r = await Run(runner, tree);
        Assert.Equal(0, r.Code);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"took {clock.Elapsed}");
        Assert.InRange(r.Note.Split('\n').Length, 50, 399);
    }

    [Fact]
    public async Task WritesNothingElse()
    {
        // The real runner and the real dialler, and a certificate that makes .NET want to fetch and keep its issuer.
        using var tree = FullTree();
        using var server = new TlsServer(Ct);
        tree.Add(
            "etc/nginx/nginx.conf",
            $"user www-data; server {{ listen 127.0.0.1:{server.Port} ssl; server_name shop.example.org; }}"
        );
        var kept = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dotnet/corefx");
        string[] Look() =>
            [
                .. new[] { tree.Root, kept }
                    .Where(Directory.Exists)
                    .SelectMany(d => Directory.EnumerateFileSystemEntries(d, "*", SearchOption.AllDirectories))
                    .Select(f => $"{f} {File.GetLastWriteTimeUtc(f):O} {File.GetUnixFileMode(f)}")
                    .Order(),
            ];
        var before = Look();
        var data = TempTree.NewData();
        // Nothing listens for real except our own server, so no other port of this machine is asked.
        Web.Dialer onlyOurs = (e, ct) =>
            e.Port == server.Port ? Web.Dial(e, ct) : Task.FromResult<X509Certificate2?>(null);
        using var trail = new MemoryStream();
        var code = await Program.RunAsync(
            ["checkup", "--data", data, "--root", tree.Root, "--docker-socket", TestProbes.NoSocket],
            new StringWriter(),
            new StringWriter(),
            Runner.Create,
            new FixedClock(),
            TestProbes.With(onlyOurs),
            Ct
        );
        using var r = new Result(code, "", "", data);
        Assert.Equal(0, r.Code);
        Assert.Contains("CN=shop.example.org", File.ReadAllText(r.Files.Single(f => f.EndsWith("observations.json"))));
        Assert.False(await server.IssuerWasAsked(Ct));
        Assert.Equal(before, Look());
    }

    [Theory]
    [InlineData("--delete-everything")]
    [InlineData("--kubeconfig")]
    [InlineData("extra")]
    public async Task WrongFlagIsUsage(string flag)
    {
        using var tree = new TempTree();
        var runner = FullRunner();
        using var r = await Run(runner, tree, more: [flag]);
        Assert.Equal(2, r.Code);
        Assert.Contains("Usage:", r.Errors);
        Assert.Empty(runner.Asked);
        Assert.False(Directory.Exists(r.Data));
    }

    [Fact]
    public async Task DataFolderThatCannotBeWritten()
    {
        using var tree = new TempTree();
        var file = tree.Add("in-the-way");
        var runner = FullRunner();
        using var r = await Run(runner, tree, data: Path.Combine(file, "data"));
        Assert.Equal(1, r.Code);
        Assert.NotEmpty(r.Errors);
        Assert.Empty(runner.Asked); // said before the work, not after it
    }

    [Fact]
    public async Task NoteGoesToAFile()
    {
        using var tree = FullTree();
        using var place = new TempTree();
        var file = Path.Combine(place.Root, "note.md");
        using var r = await Run(FullRunner(), tree, more: ["--out", file]);
        Assert.Equal(0, r.Code);
        Assert.Equal(File.ReadAllText(r.Files.Single(f => f.EndsWith("note.md"))), File.ReadAllText(file));
        Assert.Contains(file, r.Note); // says where it went instead of printing it
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
    }
}
