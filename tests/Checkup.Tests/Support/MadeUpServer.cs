using Checkup.Probes;
using Checkup.Records;
using Checkup.Run;

namespace Checkup.Tests.Support;

/// <summary>A made-up server that is visited again and again. Each visit is an hour after the one before.</summary>
internal sealed class MadeUpServer : IDisposable
{
    /// <summary>The id of R-REACH-02 for tcp/0.0.0.0/9100, which this server has.</summary>
    public const string Port = "8b17492e006d7944";

    private readonly TempTree _tree = CheckupTests.FullTree();
    private int _visits;
    public string Data { get; } = TempTree.NewData();
    public TempTree Tree => _tree;
    public DateTimeOffset At => FixedClock.Now.AddHours(_visits);

    /// <summary>What the visit takes itself for. A golden note has to be the same whoever runs the tests.</summary>
    public bool AsRoot { get; init; }

    /// <param name="walk">The limits of the search for files, where they are not the usual ones.</param>
    public async Task<string> Visit(FakeRunner? runner = null, int code = 0, SecretWalk.Limits? walk = null)
    {
        _visits++;
        var r = await CheckupTests.Run(
            runner ?? CheckupTests.FullRunner(),
            _tree,
            data: Data,
            at: At,
            asRoot: AsRoot,
            walk: walk
        );
        Assert.Equal(code, r.Code);
        if (code == 0)
        {
            ReadAgain.HasTheSameNote(Data);
        }

        return Named(r.Note);
    }

    /// <summary>A note names the data folder, and here that is another one each time.</summary>
    public string Named(string note) => note.Replace(Data, "/srv/senn");

    /// <summary>The weekly note as it was printed.</summary>
    public async Task<string> Weekly(FakeRunner? runner = null, int code = 0, params string[] more)
    {
        _visits++;
        var output = new StringWriter();
        Assert.Equal(
            code,
            await Program.RunAsync(
                ["weekly", "--data", Data, "--root", _tree.Root, "--docker-socket", TestProbes.NoSocket, .. more],
                output,
                new StringWriter(),
                (_, _) => runner ?? CheckupTests.FullRunner(),
                new FixedClock(At),
                TestProbes.With(TestProbes.NoDial),
                TestContext.Current.CancellationToken,
                asRoot: AsRoot
            )
        );
        if (code == 0)
        {
            ReadAgain.HasTheSameNote(Data);
        }

        return output.ToString();
    }

    public async Task Answer(string uid, params string[] rest) =>
        Assert.Equal(0, (await AnswerCommandTests.Cli(Data, At, ["answer", uid, .. rest])).Code);

    public FindingRecord Record(string uid) => new RecordStore(Data).Load()[uid];

    /// <summary>As if the owner had answered when something else was true.</summary>
    public void AnsweredWhen(string uid, string was, string isNow)
    {
        var file = Path.Combine(Data, "answers", uid + ".json");
        var text = File.ReadAllText(file);
        Assert.Contains(isNow, text);
        File.WriteAllText(file, text.Replace(isNow, was));
    }

    public void Dispose()
    {
        _tree.Dispose();
        if (Directory.Exists(Data))
        {
            Directory.Delete(Data, true);
        }
    }

    public static FakeRunner NoPort() =>
        CheckupTests.FullRunner().With("ss.tcp", FakeRunner.Result(RunOutcome.Ok, "LISTEN 0 1 0.0.0.0:22 0.0.0.0:*\n"));

    /// <summary>The usual ports and one more.</summary>
    public static FakeRunner OnePortMore(int port) =>
        CheckupTests
            .FullRunner()
            .With(
                "ss.tcp",
                FakeRunner.Result(
                    RunOutcome.Ok,
                    Fixture.Text("host/ss_tcp.txt") + $"LISTEN 0 1 0.0.0.0:{port} 0.0.0.0:*\n"
                )
            );

    /// <summary>The disk at / is this full.</summary>
    public static FakeRunner DiskAt(int percent) =>
        CheckupTests
            .FullRunner()
            .With(
                "df.all",
                FakeRunner.Result(
                    RunOutcome.Ok,
                    $"Filesystem Type 1024-blocks Used Available Capacity Mounted on\n/dev/sda1 ext4 100000 {percent * 1000} {100000 - percent * 1000} {percent}% /\n"
                )
            );

    /// <summary>Another program holds port 9100.</summary>
    public static FakeRunner AnotherProgram(string name) =>
        CheckupTests
            .FullRunner()
            .With(
                "ss.tcp",
                FakeRunner.Result(RunOutcome.Ok, Fixture.Text("host/ss_tcp.txt").Replace("node_exporter", name))
            );

    public static FakeRunner BlindToPorts() =>
        CheckupTests.FullRunner().With("ss.tcp", FakeRunner.Result(RunOutcome.Missing));
}
