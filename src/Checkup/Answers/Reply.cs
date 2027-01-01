using System.Text.Json.Serialization;
using Checkup.Records;
using Checkup.Rules;

namespace Checkup.Answers;

/// <summary>What the owner can say about a finding. Taking an answer back is not a value: it moves the file.</summary>
public enum ReplyValue
{
    Intended,
    Wrong,
}

/// <summary>What was true when the owner answered. Case is the special case of the rule, if it was one.</summary>
public sealed record Seen(int SeverityId, string? Case, IReadOnlyDictionary<string, string> Facts)
{
    public static Seen Of(FindingRecord record)
    {
        var facts = new Dictionary<string, string>();
        foreach (var (name, value) in record.Unmapped.Ours.Evidence.SelectMany(e => e.Facts))
        {
            facts.TryAdd(name, value);
        }

        return new Seen(record.SeverityId, CaseOf(record), facts);
    }

    public static string? CaseOf(FindingRecord record) =>
        record.Unmapped.Ours.Evidence[0].Facts.GetValueOrDefault(RuleTable.Case);
}

/// <summary>The owner's answer to one finding, as a file. Only the answer command makes one.</summary>
public sealed record Reply(
    string Uid,
    ReplyValue Value,
    DateTimeOffset At,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Why,
    string RuleId,
    string Subject,
    Seen Seen
)
{
    internal const int LongestWhy = 200;

    /// <summary>Somebody may have changed the file.</summary>
    internal bool IsWhole() =>
        RecordId.IsOne(Uid)
        && Enum.IsDefined(Value)
        && RuleId is not null
        && Subject is not null
        && (Why is null || Why.Length <= LongestWhy && !Why.Any(char.IsControl))
        && Seen is { SeverityId: >= 1 and <= 5, Facts: not null }
        && Seen.Facts.Values.All(v => v is not null);
}
