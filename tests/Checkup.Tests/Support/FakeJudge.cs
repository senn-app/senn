using System.Text;
using System.Text.Json;
using Checkup.Judge;
using Checkup.Run;

namespace Checkup.Tests.Support;

/// <summary>Stands in for a model. It answers each question with a function, and keeps what it was asked.</summary>
internal sealed class FakeJudge(Func<Chunk, CancellationToken, Task<JudgeReply>> answer) : IJudge
{
    public string Adapter => "claude";
    public string? Model => "made-up-model";
    public TrustClass Trust => TrustClass.NoTools;
    public TimeSpan Limit { get; init; } = TimeSpan.FromSeconds(30);
    public List<Chunk> Asked { get; } = [];
    public string? Key { get; init; }

    public bool HoldsKey(string text) => KeyGuard.IsIn(text, Key);

    public FakeJudge(Func<Chunk, JudgeReply> answer)
        : this((c, _) => Task.FromResult(answer(c))) { }

    public FakeJudge(params string[] answers)
        : this(Next(answers)) { }

    private static Func<Chunk, JudgeReply> Next(string[] answers)
    {
        var turn = 0;
        return _ => Ok(answers[Math.Min(turn++, answers.Length - 1)]);
    }

    public Task<JudgeReply> AskAsync(Chunk chunk, CancellationToken ct)
    {
        Asked.Add(chunk);
        return answer(chunk, ct);
    }

    public static JudgeReply Ok(string json, Usage? usage = null) =>
        new(true, null, Encoding.UTF8.GetBytes(json), usage);

    /// <summary>Says the same about every finding.</summary>
    public static FakeJudge Always(string importance, string note = "", Usage? usage = null, params string[] reasons) =>
        new(c => Ok(Answer(c.Uids.Select(id => (id, importance, reasons, note)), without: c.Answered), usage));

    /// <param name="next">What it would do next. If nobody says it: what it would look at first, as far as there is room.</param>
    /// <param name="without">What the owner has answered.</param>
    public static string Answer(
        IEnumerable<(string Id, string Importance, string[] Reasons, string Note)> said,
        IEnumerable<string>? next = null,
        IEnumerable<string>? without = null
    )
    {
        var all = said.ToList();
        next ??= all.Where(s => s.Importance == "look_first").Select(s => s.Id).Except(without ?? []).Take(3);
        return "{\"judgements\":["
            + string.Join(
                ",",
                all.Select(s =>
                    $"{{\"id\":{Text(s.Id)},\"importance\":{Text(s.Importance)},\"reasons\":[{string.Join(",", s.Reasons.Select(Text))}],\"note\":{Text(s.Note)}}}"
                )
            )
            + $"],\"next\":[{string.Join(",", next.Select(Text))}]}}";
    }

    private static string Text(string text) => "\"" + JsonEncodedText.Encode(text) + "\"";
}
