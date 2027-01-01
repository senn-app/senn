using System.Text;
using Checkup.Plugins;
using Checkup.Run;

namespace Checkup.Tests.Support;

/// <summary>Answers from a dictionary. An id nobody planned for is answered as a missing tool.</summary>
internal sealed class FakeRunner(Dictionary<CommandId, RunResult> answers) : IRunner
{
    public List<string> Asked { get; } = [];

    public Task<RunResult> RunAsync(CommandId id, CancellationToken ct)
    {
        Asked.Add(id.Value);
        return Task.FromResult(answers.TryGetValue(id, out var r) ? r : Result(RunOutcome.Missing));
    }

    IRunner IRunner.For(Asker asker) => new HeldFake(this, asker);

    private sealed class HeldFake(FakeRunner all, Asker asker) : IRunner
    {
        public Task<RunResult> RunAsync(CommandId id, CancellationToken ct) =>
            asker.May(id.Value) ? all.RunAsync(id, ct) : Task.FromResult(Result(RunOutcome.NotAllowed));

        IRunner IRunner.For(Asker other) => this;
    }

    public FakeRunner With(string id, RunResult result)
    {
        answers[new CommandId(id)] = result;
        return this;
    }

    public static RunResult Result(
        RunOutcome outcome,
        string stdout = "",
        int exit = 0,
        string stderr = "",
        bool truncated = false
    ) => new(outcome, Encoding.UTF8.GetBytes(stdout), stderr, exit, TimeSpan.FromMilliseconds(1), truncated);
}
