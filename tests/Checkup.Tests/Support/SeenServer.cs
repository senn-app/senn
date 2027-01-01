using Checkup.Answers;
using Checkup.Probes;
using Checkup.Records;
using Checkup.Run;

namespace Checkup.Tests.Support;

/// <summary>A server of which only what the probes answer is made up. The visits, the data folder and the answers are the real ones. Each visit is a day after the one before.</summary>
internal sealed class SeenServer(string? data = null) : IDisposable
{
    private readonly bool _isOurs = data is null;
    private int _visits;

    public string Data { get; } = data ?? TempTree.NewData();

    public DateTimeOffset At { get; set; } = FixedClock.Now;

    public async Task<Visit> Visit(params IEnumerable<Observation>[] seen)
    {
        if (_visits++ > 0)
        {
            At = At.AddDays(1);
        }

        var (code, visit) = await CheckupCommand.VisitAsync(
            new CheckupOptions(Data, null, TestProbes.NoSocket, "/nonexistent", "-") { AsRoot = false }, // whoever runs the tests
            TextWriter.Null,
            (_, _) => new FakeRunner([]),
            new FixedClock(At),
            [.. seen.SelectMany(s => s).Select(o => new Said(o))],
            TestContext.Current.CancellationToken,
            plugins: []
        );
        Assert.Equal(0, code);
        ReadAgain.HasTheSameNote(Data);
        return visit! with { Host = "testhost" };
    }

    /// <summary>Six hours after the last visit. Returns what the command printed.</summary>
    public async Task<string> Answer(FindingRecord record, string value, string? why = null)
    {
        var (code, said, _) = await AnswerCommandTests.Cli(
            Data,
            At.AddHours(6),
            ["answer", record.FindingInfo.Uid, value, .. why is null ? (string[])[] : ["--why", why]]
        );
        Assert.Equal(0, code);
        return said;
    }

    public IReadOnlyList<Reply> PutAway() =>
        [
            .. Directory.Exists(Path.Combine(Data, "answers/past"))
                ? Directory
                    .EnumerateFiles(Path.Combine(Data, "answers/past"), "*.json")
                    .Select(f =>
                        System.Text.Json.JsonSerializer.Deserialize(
                            File.ReadAllText(f),
                            Checkup.Json.CheckupJson.Default.Reply
                        )!
                    )
                : [],
        ];

    public void Dispose()
    {
        if (_isOurs && Directory.Exists(Data))
        {
            Directory.Delete(Data, true);
        }
    }

    private sealed class Said(Observation answer) : IProbe
    {
        public string Id => answer.Probe;
        public string Title => answer.Probe;

        public Task<Observation> RunAsync(ProbeEnv env, CancellationToken ct) =>
            Task.FromResult(answer with { SeenAt = env.Clock.GetUtcNow() });
    }
}
