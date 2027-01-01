using Checkup.Run;

namespace Checkup.Judge;

/// <summary>Asks through a program from JudgeTable.</summary>
public sealed class ProgramJudge(
    IJudgeRunner runner,
    JudgeProgram program,
    JudgeCall call,
    Func<string, string?>? environment = null
) : IJudge
{
    public string Adapter => program.Id;
    public string? Model => call.Model;
    public TrustClass Trust => program.Trust;
    public TimeSpan Limit => call.Limit;

    public async Task<JudgeReply> AskAsync(Chunk chunk, CancellationToken ct)
    {
        var result = await runner.AskAsync(program, call, System.Text.Encoding.UTF8.GetBytes(chunk.Text), ct);
        return result.Outcome switch
        {
            RunOutcome.Ok when result.Truncated => JudgeReply.No(Why.CutOff),
            RunOutcome.Ok => program.Shape switch
            {
                AnswerShape.ClaudeEnvelope => WithoutKey(Whole(result)),
                _ => JudgeReply.No(Why.NoAnswer),
            },
            RunOutcome.Stopped => WithoutKey(JudgeReply.No(Why.WrongTools, start: ClaudeStart.Read(result.Stdout))), // only for "judge try" to show
            RunOutcome.Timeout => JudgeReply.No(Why.Timeout),
            RunOutcome.Missing or RunOutcome.NotAllowed => JudgeReply.No(Why.ProgramMissing),
            _ => JudgeReply.No(Why.NoAnswer),
        };
    }

    /// <summary>A program that says it failed gave no answer, whatever else it printed.</summary>
    private static JudgeReply Whole(RunResult result) =>
        ClaudeAnswer.Open(result.Stdout) is var reply && reply.Ok && result.ExitCode != 0
            ? JudgeReply.No(Why.Refused, reply.Usage, reply.Start)
            : reply;

    private string? Key => call.KeyEnv is { } name ? (environment ?? Environment.GetEnvironmentVariable)(name) : null;

    public bool HoldsKey(string text) => KeyGuard.IsIn(text, Key);

    private JudgeReply WithoutKey(JudgeReply reply)
    {
        List<string> Names(IReadOnlyList<string> names) =>
            [.. names.Select(n => HoldsKey(n) ? Redact.Scrubber.Mark : n)];
        return KeyGuard.Without(reply, Key) with
        {
            Start = reply.Start is { } start ? new ClaudeStart(Names(start.Tools), Names(start.Servers)) : null,
        };
    }
}
