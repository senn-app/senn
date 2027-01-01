using System.Text;
using System.Text.Json.Serialization;
using Checkup.Answers;
using Checkup.Probes;
using Checkup.Redact;
using Checkup.Rules;

namespace Checkup.Records;

/// <summary>An OCSF 1.10 finding, restricted to these fields. The format is in schema/ and docs/record-format.md.</summary>
public sealed record FindingRecord(
    int ClassUid, // 2004 Detection Finding for every record
    int CategoryUid, // 2
    int ActivityId, // 1 Create, 2 Update, 3 Close
    int TypeUid, // class_uid * 100 + activity_id
    long Time, // ms since epoch
    int SeverityId, // 1 Informational, 2 Low, 3 Medium, 4 High, 5 Critical
    int StatusId, // 1 New, 2 In Progress (= still there), 3 Suppressed (= the owner answered), 4 Resolved (= gone)
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? StatusDetail, // "not checked this time: <why>"
    Metadata Metadata,
    FindingInfo FindingInfo,
    IReadOnlyList<Resource> Resources,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Remediation? Remediation,
    Unmapped Unmapped
)
{
    public const int Class = 2004;
    public const int Created = 1,
        Updated = 2,
        Closed = 3;
    public const int New = 1,
        StillThere = 2,
        Answered = 3,
        Gone = 4;

    /// <summary>
    /// Whether a record from a file has all its parts, and only values we write. Somebody may have changed the file,
    /// and its uid becomes a file name again.
    /// </summary>
    internal bool IsWhole() =>
        FindingInfo is { Uid: not null, Title: not null, Desc: not null, Types: not null, Analytic.Uid: not null } info
        && RecordId.IsOne(info.Uid)
        && RuleTable.All.Any(r => r.Id == info.Analytic.Uid)
        && StatusId is New or StillThere or Answered or Gone
        && SeverityId is >= 1 and <= 5
        && Metadata is { Product: not null }
        && Resources is { Count: > 0 }
        && Resources.All(r => r is { Type: not null, Uid: not null, Name: not null })
        && Remediation is null or { Desc: not null }
        && Unmapped?.Ours
            is {
                Format: Brand.RecordFormat,
                Decision.Owner: "you" or "crew",
                Undo: { Possible: "yes" or "partly" or "no" or "n/a", How: not null },
                Evidence.Count: > 0
            } ours
        && ours.Proposal is null or { Action: not null, Target: not null, Effect: not null }
        && ours.Evidence.All(e => e is { Probe: not null, Facts: not null })
        && ours.Became?.Contains(null!) != true
        && ours.ClosedPorts?.Contains(null!) != true
        && (
            ours.Answer is null
                ? StatusId != Answered
                : ours.Answer.IsWhole() && (StatusId != Answered || ours.Answer.Holds)
        );

    /// <summary>null: the number is no time, because the file is damaged.</summary>
    internal static DateTimeOffset? TimeOf(long ms) =>
        ms >= DateTimeOffset.MinValue.ToUnixTimeMilliseconds() && ms <= DateTimeOffset.MaxValue.ToUnixTimeMilliseconds()
            ? DateTimeOffset.FromUnixTimeMilliseconds(ms)
            : null;

    public FindingRecord WithActivity(int activity, int status, DateTimeOffset now) =>
        this with
        {
            ActivityId = activity,
            TypeUid = Class * 100 + activity,
            StatusId = status,
            StatusDetail = null,
            Time = now.ToUnixTimeMilliseconds(),
        };
}

public sealed record Metadata(string Version, Product Product)
{
    public static Metadata Ours { get; } = new("1.10.0", new Product(Brand.Product, Program.Version));
}

public sealed record Product(string Name, string Version);

public sealed record FindingInfo(
    string Uid,
    string Title,
    string Desc,
    IReadOnlyList<string> Types,
    long FirstSeenTime,
    long LastSeenTime,
    Analytic Analytic
);

public sealed record Analytic(string Uid, int TypeId); // the rule; 1 = Rule

public sealed record Resource(
    string Type,
    string Uid,
    string Name,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Namespace
);

public sealed record Remediation(string Desc);

public sealed record Unmapped([property: JsonPropertyName(Brand.Key)] Ours Ours);

public sealed record Ours(
    string Format,
    Kind Kind,
    Proposal? Proposal, // null when there is nothing for us to do
    Undo Undo,
    Decision Decision,
    IReadOnlyList<Evidence> Evidence
)
{
    /// <summary>What the owner said about it. Not in the JSON when there is no answer.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Answer? Answer { get; init; }

    /// <summary>
    /// Only when the reach is from an earlier visit: what no visit that saw it could read, by the probes that showed the
    /// way. When a visit reads all the rest and does not see the way, it is closed, however long ago that was.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, IReadOnlyList<string>>? ReachUnreadThen { get; init; }

    /// <summary>
    /// The ways in beside the reach of the finding itself that we saw on an earlier visit, and that no visit saw closed
    /// since. Also a way that we see now, when a file that we read then is shut: only this remembers it. null: there is none.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<KeptWay>? ReachKept { get; init; }

    /// <summary>
    /// It has no answer, and has the port of a finding whose answer was put away. Every visit finds that out from the
    /// answers themselves. Not in the JSON.
    /// </summary>
    [JsonIgnore]
    public bool TookOver { get; init; }

    /// <summary>Only when it is gone and a port of it is still open: the ids of the findings that have its ports now.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Became { get; init; }

    /// <summary>Only beside Became, when others of its ports are closed: which ones, as "6379 (tcp)".</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? ClosedPorts { get; init; }

    /// <summary>Nothing of it is open any more, or a part of it is not. A port that is still open is not gone, whatever we call it now.</summary>
    internal bool IsClosed => Became is null || ClosedPorts is not null;

    /// <summary>What this visit would have to read before the reach can come down. For its note. Not in the JSON.</summary>
    [JsonIgnore]
    public IReadOnlyList<(string Probe, string Part)> ReachMissing { get; init; } = [];
}

/// <param name="Facts">The facts of a reach, as in the evidence.</param>
/// <param name="UnreadThen">What no visit that saw it could read, by the probes that showed it.</param>
public sealed record KeptWay(
    IReadOnlyDictionary<string, string> Facts,
    IReadOnlyDictionary<string, IReadOnlyList<string>> UnreadThen
);

/// <summary>A copy of the owner's answer, as it stood at this visit. The answer itself is a file of its own.</summary>
public sealed record Answer(
    ReplyValue Value,
    DateTimeOffset At,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Why,
    bool Holds,
    // null while it holds
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ChangedHow
)
{
    public const string SeverityRose = "severity_rose",
        CaseChanged = "case_changed",
        FactsChanged = "facts_changed",
        LevelRose = "level_rose";

    /// <summary>The visit that first saw that it no longer holds.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? ChangedAt { get; init; }

    /// <summary>The names of the facts that are not what they were. What they were is in the answer's own file.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? ChangedFacts { get; init; }

    /// <summary>
    /// The image that the answer counts for, when the answer itself does not name one: it is from before we kept that, or
    /// the container had no name of an image then. It is the first name that a visit saw after that.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ImageName { get; init; }

    /// <summary>Then and now, for the note of this visit. Not in the JSON.</summary>
    [JsonIgnore]
    public IReadOnlyList<Change> Changes { get; init; } = [];

    /// <summary>The ports that the program had when it was given, when they are others now: "port 45123 (udp)". For the note of this visit. Not in the JSON.</summary>
    [JsonIgnore]
    public string? PortsThen { get; init; }

    /// <summary>When it was given we saw which program holds the port, and now we do not. For the note of this visit. Not in the JSON.</summary>
    [JsonIgnore]
    public bool ProgramUnseen { get; init; }

    /// <summary>It is asked again only because of a way in that we saw since then, and not this time. For the note of this visit. Not in the JSON.</summary>
    [JsonIgnore]
    public bool WayInSince { get; init; }

    internal bool IsWhole() =>
        Enum.IsDefined(Value)
        && ChangedFacts?.Any(f => f is null) != true
        && (
            Holds
                ? ChangedHow is null && ChangedFacts is null
                : ChangedHow is SeverityRose or CaseChanged
                    || ChangedHow is FactsChanged or LevelRose && ChangedFacts is { Count: > 0 }
        );
}

public sealed record Proposal(string Action, string Target, string Effect);

public sealed record Undo(string Possible, string How); // "yes" | "partly" | "no" | "n/a"

public sealed record Decision(string Owner, bool NeedsApproval); // "you" | "crew"

public sealed record Evidence(
    string Probe,
    Sight Sight,
    DateTimeOffset SeenAt,
    IReadOnlyDictionary<string, string> Facts
)
{
    /// <summary>Every fact is scrubbed and at most 200 characters long.</summary>
    public static Evidence Of(
        string probe,
        Sight sight,
        DateTimeOffset seenAt,
        params ReadOnlySpan<(string Name, string Value)> facts
    )
    {
        var kept = new Dictionary<string, string>();
        foreach (var (name, value) in facts)
        {
            kept[name] = Scrubber.Short(value);
        }

        return new Evidence(probe, sight, seenAt, kept);
    }
}

public enum Kind
{
    SecretsInWrongPlace,
    TooMuchPrivilege,
    TooMuchReachable,
    SilentExpiry,
    QuietFailure,
    OutOfDate,
    NoWayBack,
    Housekeeping,
    CouldNotSee,
}

public static class RecordId
{
    /// <summary>Whether a text has the shape of an id. It becomes a file name, so nothing else will do.</summary>
    internal static bool IsOne(string? text) => text is { Length: 16 } && text.All(char.IsAsciiHexDigitLower);

    /// <summary>The same rule and subject give the same id on every visit.</summary>
    public static string For(string ruleId, string subject) =>
        Convert.ToHexStringLower(Crypto.Sha256.Hash(Encoding.UTF8.GetBytes(ruleId + "\0" + subject)))[..16];
}
