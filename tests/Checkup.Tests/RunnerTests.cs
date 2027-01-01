using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Checkup.Run;
using Checkup.Tests.Support;

namespace Checkup.Tests;

public class RunnerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly CommandId Id = new("test");

    private static Runner With(
        string[] argv,
        Stream? trail = null,
        TimeSpan? limit = null,
        string? kubeconfig = null
    ) =>
        new(
            trail ?? Stream.Null,
            new RunConfig(kubeconfig),
            new Dictionary<CommandId, string[]> { [Id] = argv },
            limit ?? TimeSpan.FromSeconds(20)
        );

    [Fact]
    public async Task RefusesUnlisted()
    {
        using var trail = new MemoryStream();
        var r = await Runner.Create(trail, new RunConfig(null)).RunAsync(new CommandId("rm.everything"), Ct);
        Assert.Equal(RunOutcome.NotAllowed, r.Outcome);
        Assert.Equal(0, trail.Length);
    }

    [Fact]
    public async Task MissingBinary()
    {
        Assert.Equal(RunOutcome.Missing, (await With(["/nonexistent/x"]).RunAsync(Id, Ct)).Outcome);
        Assert.Equal(RunOutcome.Missing, (await With(["no-such-tool-here"]).RunAsync(Id, Ct)).Outcome);
    }

    [Fact]
    public async Task Timeout()
    {
        // The sleep is a grandchild, so this also shows that the whole tree goes.
        const string marker = "5.01370137";
        var clock = Stopwatch.StartNew();
        var r = await With(["sh", "-c", $"sleep {marker} & wait"], limit: TimeSpan.FromMilliseconds(100))
            .RunAsync(Id, Ct);
        Assert.Equal(RunOutcome.Timeout, r.Outcome);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(1), $"took {clock.Elapsed}");
        await Task.Delay(100, Ct);
        Assert.DoesNotContain(
            Directory.EnumerateDirectories("/proc").Where(d => char.IsAsciiDigit(Path.GetFileName(d)[0])),
            d =>
            {
                try
                {
                    return File.ReadAllText(d + "/cmdline").Contains(marker);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    return false;
                }
            }
        );
    }

    [Fact]
    public async Task ACommandStoppedFromOutsideIsInTheTrail()
    {
        // The probe's own limit, or somebody who stops the visit. The command was started, so it is written down.
        const string marker = "5.01370139";
        using var trail = new MemoryStream();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var run = With(["sleep", marker], trail).RunAsync(Id, stop.Token);
        stop.CancelAfter(100);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        var line = JsonDocument.Parse(Encoding.UTF8.GetString(trail.ToArray())).RootElement;
        Assert.Equal(("test", -1), (line.GetProperty("id").GetString(), line.GetProperty("exit").GetInt32()));
        Assert.DoesNotContain(
            Directory.EnumerateDirectories("/proc").Where(d => char.IsAsciiDigit(Path.GetFileName(d)[0])),
            d =>
            {
                try
                {
                    return File.ReadAllText(d + "/cmdline").Contains(marker);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    return false;
                }
            }
        );
    }

    [Fact]
    public async Task CapsOutput()
    {
        var r = await With(["head", "-c", "20971520", "/dev/zero"]).RunAsync(Id, Ct);
        Assert.Equal(RunOutcome.Ok, r.Outcome);
        Assert.Equal(16 << 20, r.Stdout.Length);
        Assert.True(r.Truncated);
    }

    [Fact]
    public async Task ReportsExitCodeAndStderr()
    {
        var r = await With(["sh", "-c", "echo out; echo trouble >&2; exit 3"]).RunAsync(Id, Ct);
        Assert.Equal((RunOutcome.Ok, 3, false), (r.Outcome, r.ExitCode, r.Truncated));
        Assert.Equal("out\n", Encoding.UTF8.GetString(r.Stdout.Span));
        Assert.Equal("trouble\n", r.StderrHead);
    }

    [Fact]
    public async Task KeepsOnlyTheHeadOfStderr()
    {
        var r = await With(["sh", "-c", "head -c 300000 /dev/zero | tr '\\0' x >&2"]).RunAsync(Id, Ct);
        Assert.Equal(RunOutcome.Ok, r.Outcome);
        Assert.InRange(r.StderrHead.Length, 1, 4096);
    }

    [Fact]
    public async Task ScrubsWhatItKeeps()
    {
        using var trail = new MemoryStream();
        var r = await With(["sh", "-c", $"echo password={Canary.Values[0]} >&2"], trail).RunAsync(Id, Ct);
        Assert.Equal("password=[removed]\n", r.StderrHead);
        Canary.AssertNone(Encoding.UTF8.GetString(trail.ToArray()));
    }

    [Fact]
    public async Task WritesTrail()
    {
        using var trail = new MemoryStream();
        await With(["echo", "hello-from-stdout"], trail).RunAsync(Id, Ct);
        var text = Encoding.UTF8.GetString(trail.ToArray());
        Assert.EndsWith("\n", text);
        var line = Assert.Single(text.TrimEnd('\n').Split('\n'));
        using var doc = JsonDocument.Parse(line);
        Assert.Equal(
            ["id", "argv", "exit", "ms", "bytes", "at"],
            doc.RootElement.EnumerateObject().Select(p => p.Name)
        );
        Assert.Equal("test", doc.RootElement.GetProperty("id").GetString());
        Assert.Equal(18, doc.RootElement.GetProperty("bytes").GetInt64());
        Assert.False(doc.RootElement.TryGetProperty("stdout", out _));
        Assert.Equal(1, text.Split("hello-from-stdout").Length - 1); // the argument, not the output
    }

    [Fact]
    public async Task CleanEnvironment()
    {
        var r = await With(["env"]).RunAsync(Id, Ct);
        var names = Encoding
            .UTF8.GetString(r.Stdout.Span)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Split('=')[0])
            .Order();
        Assert.Equal(["LC_ALL", "PATH"], names);
    }

    [Fact]
    public void AllowListHasNoWriters()
    {
        string[] tools = ["ss", "pro", "apt", "df", "systemctl", "kubectl"];
        string[] writers =
        [
            "delete",
            "apply",
            "create",
            "replace",
            "rm",
            "restart",
            "stop",
            "start",
            "exec",
            "patch",
            "edit",
            "scale",
            "cp",
            "logs",
        ];
        Assert.NotEmpty(CommandTable.All);
        Assert.All(CommandTable.All.Values, argv =>
        {
            Assert.Contains(argv[0], tools);
            Assert.DoesNotContain(argv, writers.Contains);
        });
    }

    [Fact]
    public async Task KubeconfigPlaceholder()
    {
        using var tree = TempTree.OnlyOurs();
        var file = tree.Add("config", "apiVersion: v1");
        var r = await With(["echo", "{kubeconfig}"], kubeconfig: file).RunAsync(Id, Ct);
        Assert.Equal(file + "\n", Encoding.UTF8.GetString(r.Stdout.Span));

        async Task Refused(string[] argv, string? config) =>
            Assert.Equal(RunOutcome.NotAllowed, (await With(argv, kubeconfig: config).RunAsync(Id, Ct)).Outcome);
        await Refused(["echo", "{kubeconfig}"], null);
        await Refused(["echo", "{kubeconfig}"], "/nonexistent/config");
        await Refused(["echo", "{kubeconfig}"], Path.GetTempPath());
        await Refused(["echo", "{kubeconfig}"], "/dev/null");
        await Refused(["echo", "{other}"], file);
        await Refused(["echo", "x{kubeconfig}"], file);
    }

    [Fact]
    public async Task TrailHoldsOnlyListedCommands()
    {
        // The real runner on this machine. The trail holds the whole command, and it is the one in the table.
        using var tree = CheckupTests.FullTree();
        var data = TempTree.NewData();
        var code = await Program.RunAsync(
            ["checkup", "--data", data, "--root", tree.Root, "--docker-socket", TestProbes.NoSocket],
            new StringWriter(),
            new StringWriter(),
            Runner.Create,
            new FixedClock(),
            TestProbes.With(TestProbes.NoDial),
            Ct
        );
        using var r = new CheckupTests.Result(code, "", "", data);
        Assert.Equal(0, r.Code);
        var lines = File.ReadAllLines(r.Files.Single(f => f.EndsWith("trail.jsonl")))
            .Select(l => JsonDocument.Parse(l).RootElement)
            .ToList();
        Assert.NotEmpty(lines);
        Assert.All(lines, l =>
            Assert.Equal(
                CommandTable.All[new CommandId(l.GetProperty("id").GetString()!)][1..],
                l.GetProperty("argv").EnumerateArray().Skip(1).Select(a => a.GetString()!)
            )
        );

        // And the probes ask for nothing that is not in the table, on a server where everything answers and where nothing does.
        var (full, empty) = (CheckupTests.FullRunner(), new FakeRunner([]));
        using var one = await CheckupTests.Run(full, tree);
        using var two = await CheckupTests.Run(empty, tree);
        Assert.Equal(
            CommandTable.All.Keys.Select(k => k.Value).Except(Plugins.LabelTests.RowsOfPlugins).Order(),
            full.Asked.Concat(empty.Asked).Distinct().Order()
        );
    }
}
