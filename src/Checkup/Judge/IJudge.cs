using System.Text;
using System.Text.Json;
using Checkup.Redact;
using Checkup.Run;

namespace Checkup.Judge;

/// <param name="Json">The one document with the answer, already taken out of any envelope.</param>
/// <param name="Start">What the program said it gave the model. Only for the owner's eyes, in "judge try".</param>
public sealed record JudgeReply(
    bool Ok,
    string? Why,
    ReadOnlyMemory<byte> Json,
    Usage? Usage = null,
    ClaudeStart? Start = null
)
{
    /// <summary>The text of the owner's key was in it. If it cannot be used, that is why.</summary>
    public bool HeldKey { get; init; }

    public static JudgeReply No(string why, Usage? usage = null, ClaudeStart? start = null) =>
        new(false, why, default, usage, start);
}

public interface IJudge
{
    string Adapter { get; }
    string? Model { get; }
    TrustClass Trust { get; }

    /// <summary>How long one question may take.</summary>
    TimeSpan Limit { get; }

    Task<JudgeReply> AskAsync(Chunk chunk, CancellationToken ct);

    /// <summary>Whether the owner's key is in a text. Asked once more about what is left of an answer when it is cleaned.</summary>
    bool HoldsKey(string text) => false;
}

/// <summary>As it came, for the owner's own eyes.</summary>
public sealed record RawAnswer(int Chunk, int Try, string Text);

public sealed record Round(Judgement Judgement, IReadOnlyList<RawAnswer> Answers);

/// <summary>Asks every question once, and some of them once more. It never throws: whatever goes wrong is a word in the outcome.</summary>
public static class JudgeRound
{
    private static readonly string[] WorthAnotherTry =
    [
        Why.NoAnswer,
        Why.NotJson,
        Why.WrongShape,
        Why.IdsDiffer,
        Why.WrongOrder,
        Why.CutOff,
    ];

    /// <summary>After one of these the next question would end the same way, or must not be sent at all.</summary>
    private static readonly string[] Final =
    [
        Why.ProgramMissing,
        Why.WrongTools,
        Why.Stopped,
        Why.BadKey,
        Why.HoldsKey,
        Why.NoLibssl,
        Why.NotProven,
    ];

    private static readonly TimeSpan ToClearUp = TimeSpan.FromSeconds(5);

    public static async Task<Round> RunAsync(
        IJudge judge,
        IReadOnlyList<Chunk> chunks,
        int maxCalls,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var at = clock.GetUtcNow();
        var outcomes = new List<ChunkOutcome>();
        var answers = new List<RawAnswer>();
        var used = new List<Usage>();
        var calls = 0;
        string? ended = null;
        foreach (var chunk in chunks)
        {
            var outcome = new ChunkOutcome(chunk.Index, chunk.Uids.Count, false, ended ?? Why.OverLimit, [], 0);
            for (var turn = 1; turn <= 2 && calls < maxCalls && ended is null; turn++)
            {
                calls++;
                (outcome, var reply) = await AskOnceAsync(judge, chunk, turn, ct);
                if (reply.Json.Length > 0)
                {
                    answers.Add(new RawAnswer(chunk.Index, turn, Encoding.UTF8.GetString(reply.Json.Span)));
                }

                if (reply.Usage is { } usage)
                {
                    used.Add(usage);
                }

                if (Final.Contains(outcome.Why))
                {
                    ended = outcome.Why;
                }

                if (!WorthAnotherTry.Contains(outcome.Why))
                {
                    break;
                }
            }
            outcomes.Add(outcome);
        }
        return new Round(new Judgement(judge.Adapter, judge.Model, judge.Trust, at, outcomes, Sum(used)), answers);
    }

    /// <summary>One question and what became of it.</summary>
    internal static async Task<(ChunkOutcome Outcome, JudgeReply Reply)> AskOnceAsync(
        IJudge judge,
        Chunk chunk,
        int turn,
        CancellationToken ct
    )
    {
        JudgeReply reply;
        Task<JudgeReply>? asking = null;
        try
        {
            ct.ThrowIfCancellationRequested();
            // The judge keeps the limit itself. This is for one that does not.
            asking = judge.AskAsync(chunk, ct);
            reply = await asking.WaitAsync(judge.Limit + TimeSpan.FromSeconds(5), ct);
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            // It ends what it started, clears up and writes that down. We are about to end ourselves, so we let it.
            if (asking is not null)
            {
                await Task.WhenAny(asking, Task.Delay(ToClearUp, CancellationToken.None));
            }

            reply = JudgeReply.No(Why.Stopped);
        }
        catch (TimeoutException)
        {
            reply = JudgeReply.No(Why.Timeout);
        }
        catch (Exception)
        {
            reply = JudgeReply.No(Why.NoAnswer); // the message may quote what was sent or read, so it stays here
        }
        if (!reply.Ok)
        {
            return (JudgeAnswer.Not(chunk, reply.Why ?? Why.NoAnswer, turn), reply);
        }

        var outcome = JudgeAnswer.Read(chunk, reply.Json, turn);
        if (reply.HeldKey && !outcome.Judged)
        {
            return (JudgeAnswer.Not(chunk, Why.HoldsKey, turn), reply);
        }

        return (
            outcome with
            {
                Opinions = [.. outcome.Opinions.Select(o => judge.HoldsKey(o.Note) ? o with { Note = "" } : o)],
            },
            reply
        );
    }

    private static Usage Sum(List<Usage> used)
    {
        static long? Add(IEnumerable<long?> n) => n.Any(x => x is not null) ? n.Sum() : null;
        var cost = used.Select(u => u.CostUsd).Where(c => c is not null).ToList();
        return new Usage(
            Add(used.Select(u => u.TokensIn)),
            Add(used.Select(u => u.TokensOut)),
            cost.Count > 0 ? cost.Sum() : null
        );
    }
}

/// <summary>Takes the owner's key out of whatever a tool or an endpoint sends back, before anybody else sees it.</summary>
internal static class KeyGuard
{
    /// <summary>
    /// Whether the key is in there, also in pieces: signs that nobody sees, or that are taken out later, do not count, and
    /// neither do capitals.
    /// </summary>
    public static bool IsIn(string text, string? key) =>
        !string.IsNullOrEmpty(key)
        && (
            text.Contains(key, StringComparison.Ordinal)
            || Bare(key) is { Length: >= 6 } bare && Bare(text).Contains(bare, StringComparison.OrdinalIgnoreCase)
        );

    private static string Bare(string text) => string.Concat(text.Where(char.IsAsciiLetterOrDigit));

    public static JudgeReply Without(JudgeReply reply, string? key)
    {
        var json = Without(reply.Json, key);
        return reply with { Json = json, HeldKey = !json.Span.SequenceEqual(reply.Json.Span) };
    }

    public static ReadOnlyMemory<byte> Without(ReadOnlyMemory<byte> text, string? key)
    {
        if (string.IsNullOrEmpty(key))
        {
            return text;
        }

        var said = Encoding.UTF8.GetString(text.Span);
        var without = said.Replace(key, Scrubber.Mark, StringComparison.Ordinal)
            .Replace(JsonEncodedText.Encode(key).ToString(), Scrubber.Mark, StringComparison.Ordinal);
        return Holds(without, key) ? Encoding.UTF8.GetBytes(Scrubber.Mark)
            : without == said ? text
            : Encoding.UTF8.GetBytes(without);
    }

    /// <summary>JSON can write one text in many ways. If the key is still in there in any of them, nothing of the answer is kept.</summary>
    private static bool Holds(string text, string key)
    {
        try
        {
            var json = new Utf8JsonReader(Encoding.UTF8.GetBytes(text));
            while (json.Read())
            {
                if (
                    json.TokenType is JsonTokenType.String or JsonTokenType.PropertyName
                    && IsIn(json.GetString()!, key)
                )
                {
                    return true;
                }
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            // It is no JSON, so nobody will read it as such.
        }
        return IsIn(text, key);
    }
}
