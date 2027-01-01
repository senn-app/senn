using System.Text.Json.Serialization;
using Checkup.Run;

namespace Checkup.Judge;

public enum Importance
{
    LookFirst,
    Normal,
    CanWait,
}

public enum Reason
{
    ReachableFromOutside,
    HoldsData,
    HoldsSecrets,
    WideRights,
    NoWayBack,
    EasyToFix,
    ManyAtOnce,
    ProbablyMeant,
    LittleAtStake,
}

/// <summary>What the model said about one finding, after our checks.</summary>
/// <param name="Note">One plain sentence of the model's own, or nothing.</param>
public sealed record Opinion(string Uid, Importance Importance, IReadOnlyList<Reason> Reasons, string Note);

/// <summary>One question. Text is what goes to the model, beside the policy and the schema.</summary>
public sealed record Chunk(int Index, IReadOnlyList<string> Uids, string Text)
{
    /// <summary>Those the owner has answered. The model is to rate them, and not to name them as something to do.</summary>
    public IReadOnlyList<string> Answered { get; init; } = [];
}

/// <param name="Findings">How many findings were in the question.</param>
/// <param name="Why">One of the words in Why when it was not judged.</param>
public sealed record ChunkOutcome(
    int Index,
    int Findings,
    bool Judged,
    string? Why,
    IReadOnlyList<Opinion> Opinions,
    int Tries
)
{
    /// <summary>What the model would do next, in its order: at most three ids of open findings.</summary>
    public IReadOnlyList<string> Next { get; init; } = [];
}

/// <summary>Why there is no opinion. Each has a sentence in the wording file.</summary>
public static class Why
{
    public const string NoAnswer = "no_answer",
        NotJson = "not_json",
        WrongShape = "wrong_shape",
        IdsDiffer = "ids_differ",
        CutOff = "cut_off",
        Timeout = "timeout",
        ProgramMissing = "program_missing",
        Refused = "refused",
        OverLimit = "over_limit",
        WrongTools = "wrong_tools",
        Stopped = "stopped",
        BadKey = "bad_key",
        HoldsKey = "holds_key",
        WrongOrder = "wrong_order",
        NoLibssl = "no_libssl",
        NotProven = "not_proven";

    public static readonly string[] All =
    [
        NoAnswer,
        NotJson,
        WrongShape,
        IdsDiffer,
        CutOff,
        Timeout,
        ProgramMissing,
        Refused,
        OverLimit,
        WrongTools,
        Stopped,
        BadKey,
        HoldsKey,
        WrongOrder,
        NoLibssl,
        NotProven,
    ];
}

/// <summary>As the tool or the endpoint reported it. null when it did not.</summary>
public sealed record Usage(long? TokensIn, long? TokensOut, decimal? CostUsd);

public sealed record Judgement(
    string Adapter,
    string? Model,
    TrustClass Trust,
    DateTimeOffset At,
    IReadOnlyList<ChunkOutcome> Chunks,
    Usage Total
)
{
    [JsonIgnore]
    public IEnumerable<Opinion> Opinions => Chunks.SelectMany(c => c.Opinions);
}
