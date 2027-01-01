using System.Text;
using Checkup.Notes;
using Checkup.Probes;
using Checkup.Reach;
using Checkup.Records;
using Checkup.Run;
using Checkup.Tests.Support;

namespace Checkup.Tests;

/// <summary>
/// Somebody broke the program in these places on purpose, and no test noticed. The others are in EmptyAnswerTests (the
/// package lists) and in SecondReadTests (the ids, and the weekly "nothing").
/// </summary>
public class UnnoticedTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---- who we are ----

    private sealed class Asks(List<bool> told) : IProbe
    {
        public string Id => "host.basics";
        public string Title => "x";

        public Task<Observation> RunAsync(ProbeEnv env, CancellationToken ct)
        {
            told.Add(env.AsRoot);
            return Task.FromResult(Build.Listeners(("tcp", "0.0.0.0", 8000))[0]);
        }
    }

    /// <summary>The probes, the runner and the note each hear it, and all from the same place.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheVisitTellsEverybodyWhetherItIsRoot(bool asRoot)
    {
        using var data = new TempTree();
        var told = new List<bool>();
        var (_, visit) = await CheckupCommand.VisitAsync(
            new CheckupOptions(data.Root, null, TestProbes.NoSocket, "/nonexistent", "-") { AsRoot = asRoot },
            TextWriter.Null,
            (_, config) =>
            {
                told.Add(config.AsRoot);
                return new FakeRunner([]);
            },
            new FixedClock(),
            [new Asks(told)],
            Ct,
            plugins: []
        );
        Assert.Equal([asRoot, asRoot], told);
        Assert.Equal(!asRoot, visit!.Note.Contains("only to the account that runs it, and to root."));
        Assert.Equal(asRoot, visit.Note.Contains("We run here without the right to see every program."));
    }

    // ---- the log of pro ----

    private static Runner Real(RecordStore store, string id, params string[] command) =>
        new(
            new MemoryStream(),
            new RunConfig(null) { Folders = store, AsRoot = false },
            new Dictionary<CommandId, string[]> { [new(id)] = command },
            TimeSpan.FromSeconds(30)
        );

    private static string? Cache(RunResult result) =>
        Encoding.UTF8.GetString(result.Stdout.Span).Split('\n').SingleOrDefault(l => l.StartsWith("XDG_CACHE_HOME="));

    [Fact]
    public async Task EveryCallOfProGetsTheFolder()
    {
        using var data = new TempTree();
        var calls = CommandTable.All.Keys.Where(k => k.Value.StartsWith("pro.")).ToList();
        Assert.Equal(3, calls.Count);
        foreach (var id in calls)
        {
            var result = await Real(new RecordStore(data.Root), id.Value, "env").RunAsync(id, Ct);
            Assert.StartsWith($"XDG_CACHE_HOME={data.Root}/tmp/", Cache(result));
        }
    }

    [Fact]
    public async Task TheFolderGoesWhenTheVisitIsStopped()
    {
        using var data = new TempTree();
        var id = new CommandId("pro.updates");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var running = Real(new RecordStore(data.Root), id.Value, "sleep", "20").RunAsync(id, stop.Token);
        var tmp = Path.Combine(data.Root, "tmp");
        string[] Folders() => Directory.Exists(tmp) ? Directory.GetDirectories(tmp) : [];
        while (Folders().Length == 0)
        {
            Assert.False(running.IsCompleted);
            await Task.Delay(10, Ct);
        }

        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        Assert.Empty(Folders());
    }

    /// <summary>Then pro writes where it always does, and we still get its answer.</summary>
    [Fact]
    public async Task WithoutAFolderProStillAnswers()
    {
        using var data = new TempTree();
        data.Add("tmp", "a file in the place of the folder, so that root cannot make one either");
        var id = new CommandId("pro.updates");
        var result = await Real(new RecordStore(data.Root), id.Value, "env").RunAsync(id, Ct);
        Assert.Equal((RunOutcome.Ok, 0), (result.Outcome, result.ExitCode));
        Assert.Null(Cache(result));
    }

    // ---- the cluster ----

    [Theory]
    [InlineData("Succeeded", "Succeeded", true)]
    [InlineData("Succeeded", "Failed", false)]
    [InlineData("Failed", "Succeeded", false)]
    public async Task AnAppIsDoneWhenAllItsPodsAre(string one, string other, bool isDone)
    {
        static string Pod(int n, string phase) => $$$"""
            {"metadata":{"namespace":"shop","name":"load-{{{n}}}","ownerReferences":[{"kind":"Job","name":"load","controller":true}]},
             "spec":{"containers":[{"name":"load","image":"load:1"}]},"status":{"phase":"{{{phase}}}"}}
            """;
        var pods = $$"""{"items":[{{Pod(1, one)}},{{Pod(2, other)}}]}""";
        var seen = await new Kube().RunAsync(
            new ProbeEnv(
                KubeProbeTests.Cluster().With("kubectl.pods", FakeRunner.Result(RunOutcome.Ok, pods)),
                new FixedClock(),
                "/nonexistent",
                TestProbes.NoSocket,
                "/some/config"
            ),
            Ct
        );
        Assert.Equal(isDone, Assert.Single(((KubeState)seen.Data!).Workloads).Done);
    }

    // ---- what answers, and who holds a port ----

    [Theory]
    [InlineData("docker")]
    [InlineData("kube")]
    [InlineData("web")]
    public void NothingAnswersIsHalfTheTruthWhenAnAreaWasShut(string area)
    {
        var note = NoteRenderer.Render(
            NoteTests.VisitOf([.. Build.Listeners(), Build.Blind(area, Sight.Failed, "it did not answer")])
        );
        const string nothing = "We saw nothing that answers on the network";
        Assert.DoesNotContain(nothing + ".", note);
        Assert.Contains(Wording.Say("reach.none.partly"), note);
        Assert.StartsWith(nothing, Wording.Say("reach.none.partly"));
    }

    /// <summary>One of the containers that Docker told us nothing about may hold the port.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AContainerWithoutDetailsMayHoldThePort(bool hidden)
    {
        var docker = Build.Docker(Build.Container())[0];
        if (hidden)
        {
            docker = docker with { Data = (DockerState)docker.Data! with { HiddenApps = ["blog"] } };
        }

        var visit = NoteTests.VisitOf([.. Build.Listeners(("tcp", "0.0.0.0", 8000)), docker]);
        var port = Assert.Single(visit.Records, r => r.FindingInfo.Analytic.Uid == "R-REACH-02");
        Assert.Equal(hidden, port.Remediation!.Desc.Contains("If Docker published this port"));
    }

    // ---- Docker ----

    [Theory]
    [InlineData("/containers/json", "the list of containers")]
    [InlineData("/containers/bbb222/json", "the details of a container")]
    public async Task TheReasonNamesTheQuestionThatDockerRefused(string path, string question)
    {
        var answers = UnixSocketServer.DockerFixtures();
        answers[path] = "status 403";
        await using var docker = await UnixSocketServer.Start(answers);
        var seen = await new Docker().RunAsync(
            new ProbeEnv(new FakeRunner([]), new FixedClock(), "/nonexistent", docker.SocketPath, null),
            Ct
        );
        Assert.Equal((Sight.NotAllowed, $"Docker refused our question for {question}"), (seen.Sight, seen.Why));
    }
}
