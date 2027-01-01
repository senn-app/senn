using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Checkup.Json;
using Checkup.Redact;

namespace Checkup.Judge;

/// <summary>
/// The only door for a model's answer. It is taken whole or not at all: fixed words, the ids we asked about, each once,
/// one short sentence that is cleaned, and an order that fits both the ids and the model's own grades.
/// </summary>
public static partial class JudgeAnswer
{
    public const int LongestNote = 200;
    public const int MostNext = 3;
    private const int MostReasons = 3;

    private static readonly Dictionary<string, Importance> Importances = Words<Importance>();
    private static readonly Dictionary<string, Reason> Reasons = Words<Reason>();

    /// <summary>Our own table and not the converter, which would also take other spellings of a word.</summary>
    private static Dictionary<string, T> Words<T>()
        where T : struct, Enum =>
        Enum.GetValues<T>()
            .ToDictionary(v => JsonNamingPolicy.SnakeCaseLower.ConvertName(v.ToString()), StringComparer.Ordinal);

    public static ChunkOutcome Not(Chunk chunk, string why, int tries) =>
        new(chunk.Index, chunk.Uids.Count, false, why, [], tries);

    public static ChunkOutcome Read(Chunk chunk, ReadOnlyMemory<byte> json, int tries)
    {
        try
        {
            using var _ = JsonDocument.Parse(json); // whole or not, before anybody asks what is in it
        }
        catch (JsonException)
        {
            return Not(chunk, Why.NotJson, tries);
        }

        List<WireJudgement> wire;
        List<string> next;
        try
        {
            (wire, next) = JsonSerializer.Deserialize(json.Span, JudgeJson.Default.WireAnswer)!;
            if (
                next.Contains(null!)
                || wire.Any(w =>
                    w is null
                    || !Importances.ContainsKey(w.Importance)
                    || w.Reasons.Any(r => r is null || !Reasons.ContainsKey(r))
                )
            )
            {
                return Not(chunk, Why.WrongShape, tries);
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or NullReferenceException)
        {
            return Not(chunk, Why.WrongShape, tries);
        }

        var said = wire.Select(w => w.Id).ToHashSet(StringComparer.Ordinal);
        if (said.Count != wire.Count || !said.SetEquals(chunk.Uids))
        {
            return Not(chunk, Why.IdsDiffer, tries);
        }

        var byId = wire.ToDictionary(w => w.Id, StringComparer.Ordinal);
        if (!Fits(next, chunk, id => Importances[byId[id].Importance]))
        {
            return Not(chunk, Why.WrongOrder, tries);
        }

        return new ChunkOutcome(
            chunk.Index,
            chunk.Uids.Count,
            true,
            null,
            [
                .. chunk.Uids.Select(id => new Opinion(
                    id,
                    Importances[byId[id].Importance],
                    [.. byId[id].Reasons.Select(r => Reasons[r]).Distinct().Take(MostReasons)],
                    Clean(byId[id].Note)
                )),
            ],
            tries
        )
        {
            Next = next,
        };
    }

    /// <summary>
    /// Whether the order is one of open findings of ours, each once, that says nothing else than the grades do: none stands
    /// behind one that is graded lower, or is left out for one. What is to be looked at first is in it while there is room.
    /// </summary>
    private static bool Fits(List<string> next, Chunk chunk, Func<string, Importance> grade)
    {
        var left = chunk.Uids.Except(chunk.Answered, StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
        if (next.Count > MostNext || !next.All(left.Remove)) // so nothing can be named twice
        {
            return false;
        }

        var grades = next.Select(grade).ToList(); // the first word of the list is the highest
        return grades.SequenceEqual(grades.Order())
            && left.All(id =>
                grade(id) is var other
                && (grades.Count == 0 || other >= grades[^1])
                && (other != Importance.LookFirst || grades.Count == MostNext)
            );
    }

    /// <summary>
    /// One plain line of letters, digits and plain punctuation. If anything else is in it, or if it says what it is, could
    /// become a link, or reads like an order to run something, the sentence is left out whole. Better none than half a one.
    /// </summary>
    private static string Clean(string note)
    {
        try
        {
            // The marks that people's keyboards do not have, and models like.
            var said = note.Replace('\u2019', '\'')
                .Replace('\u2018', '\'')
                .Replace('\u201c', '\'')
                .Replace('\u201d', '\'')
                .Replace('"', '\'')
                .Replace('\u2013', '-')
                .Replace('\u2014', '-');
            if (!Plain().IsMatch(said) || Dotted().IsMatch(said))
            {
                return "";
            }

            var line = PlainText.OneLine(said).Replace('!', '.');
            if (
                ItsOwnName().IsMatch(line)
                || ItsOwnNameInCapitals().IsMatch(line)
                || Order().IsMatch(line)
                || Scrubber.Scrub(line).Text != line
            )
            {
                return "";
            }

            return PlainText.Short(line, LongestNote);
        }
        catch (RegexMatchTimeoutException)
        {
            return "";
        }
    }

    [GeneratedRegex(@"\A[A-Za-z0-9 \t\r\n.,;:?!'()%-]*\z", RegexOptions.CultureInvariant, 250)]
    private static partial Regex Plain();

    /// <summary>"example.org", "tel:123": some viewers make links of these.</summary>
    [GeneratedRegex(@"[.:][A-Za-z0-9]", RegexOptions.CultureInvariant, 250)]
    private static partial Regex Dotted();

    [GeneratedRegex(
        @"\bA[ .-]*I\b|\bA[.-]*Is\b|artificial(?:ly)?[ -]*intelligen|\bL[ .-]*L[ .-]*Ms?\b|language[ -]*model|machine[ -]*learning|chat[ -]*bot",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        250
    )]
    private static partial Regex ItsOwnName();

    [GeneratedRegex(@"\w*AIs?\b|\bA[ .-]+Is\b", RegexOptions.CultureInvariant, 250)]
    private static partial Regex ItsOwnNameInCapitals();

    [GeneratedRegex(
        @"\b(?:"
            + Brand.Name
            + @"|sudo|doas|rm|chmod|chown|curl|wget|kubectl|systemctl|bash)\b|\b(?:run|execute|type|enter|paste)\s*:|(?<!\S)-{1,2}[A-Za-z]",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        250
    )]
    private static partial Regex Order();
}

// What the model's answer is read into. There is no place in here for anything we did not ask for.

internal sealed record WireAnswer(
    [property: JsonRequired] List<WireJudgement> Judgements,
    [property: JsonRequired] List<string> Next
);

internal sealed record WireJudgement(
    [property: JsonRequired] string Id,
    [property: JsonRequired] string Importance,
    [property: JsonRequired] List<string> Reasons,
    [property: JsonRequired] string Note
);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    AllowDuplicateProperties = false,
    RespectNullableAnnotations = true
)]
[JsonSerializable(typeof(WireAnswer))]
internal sealed partial class JudgeJson : JsonSerializerContext;
