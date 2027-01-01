using Checkup.Records;

namespace Checkup.Answers;

/// <summary>How a finding stands with the owner.</summary>
public enum Standing
{
    /// <summary>Nobody answered it, nor another finding whose port it has now. How bad it is decides whether we ask.</summary>
    NotAnswered,

    /// <summary>The answer counts, and is listed.</summary>
    Holds,

    /// <summary>The answer was given to something else. We ask, however low it is rated, until there is a new one.</summary>
    AskedAgain,
}

/// <summary>
/// The one place that decides whether an answer holds or is asked again. The note, the weekly note and the list of
/// answers go by it, so an answer never goes away without a word.
/// </summary>
public static class Standings
{
    public static Standing Of(FindingRecord record) =>
        record.Unmapped.Ours switch
        {
            { Answer.Holds: true } => Standing.Holds,
            { Answer: not null } or { TookOver: true } => Standing.AskedAgain,
            _ => Standing.NotAnswered,
        };
}
