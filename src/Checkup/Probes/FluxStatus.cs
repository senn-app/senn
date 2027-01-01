using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Checkup.Redact;

namespace Checkup.Probes;

/// <summary>
/// What a kustomization or a helmrelease says of itself. All that can be missing or of another shape is read as "it does
/// not say", so an odd field never costs us the rest of the cluster.
/// </summary>
internal static partial class FluxStatus
{
    internal const string Kustomization = "kustomization",
        Release = "helmrelease";

    /// <summary>The reason that Flux gives while it is at work. Ready is "Unknown" then, and we take "False" for the same.</summary>
    private const string Progressing = "Progressing";

    /// <summary>The reason while a part that this one depends on is not ready. Then Flux looks again every 30 seconds.</summary>
    private const string Waiting = "DependencyNotReady";

    private const string Succeeded = "ReconciliationSucceeded";

    /// <summary>
    /// How far the start of a round may be from the last good one, beside twice the interval: the part may have had to wait
    /// for another, and for its turn.
    /// </summary>
    private static readonly TimeSpan Delay = TimeSpan.FromMinutes(15);

    public static KFlux Read(WireFlux f, string kind)
    {
        var ready = Condition(f, "Ready");
        var isReady = ready?.Status == "True";
        var since = isReady ? null : Time(ready?.LastTransitionTime);
        FluxTask? task =
            isReady ? null
            : ready?.Reason == Progressing ? FluxTask.AtWork
            : ready?.Reason == Waiting ? FluxTask.Waits
            : null;
        var last = kind == Release ? LastRelease(f) : LastRound(f.Status);
        var failed = task is not null && last.Failed;
        var isBusy =
            task is not null
            && !failed
            && Condition(f, "Stalled")?.Status != "True"
            && (kind == Release || InRhythm(f, since, last.At));
        return new KFlux(
            f.Metadata.Namespace,
            kind,
            f.Metadata.Name,
            isReady,
            f.Spec?.Suspend ?? false,
            FixedWord.Of(failed && last.Word != "" ? last.Word : ready?.Reason)
        )
        {
            Since = since,
            BusyWith = isBusy ? task : null,
            Timeout = isBusy && task == FluxTask.AtWork ? Duration(Text(f.Spec?.Timeout)) : null,
            EndedWell = isBusy ? last.At : null,
        };
    }

    private static WireCondition? Condition(WireFlux f, string type) =>
        f.Status?.Conditions?.FirstOrDefault(c => c.Type == type);

    /// <summary>
    /// How the round before this one ended. After a bad one Flux only tries again, and would look as if it were at work on
    /// most visits. A kustomization keeps its last rounds with a word and a time for each.
    /// </summary>
    /// <returns>Word: "" when there is none. At: only of a good round that says when it ended.</returns>
    private static (bool Failed, string Word, DateTimeOffset? At) LastRound(WireFluxStatus? status)
    {
        var last = Newest(status);
        return Text(Field(last, "lastReconciledStatus")) is not { Length: > 0 } said ? (false, "", null)
            : said != Succeeded ? (true, said, null)
            : (false, said, Time(Field(last, "lastReconciled")));
    }

    /// <summary>
    /// The same for a helmrelease. It counts its failures, but mostly keeps the count when the next try went well. So a
    /// version that went well since then is the newer word. "deployed" alone does not say that: after a failure Helm goes
    /// back to the version before, and a chart that cannot be built leaves the old one as it was.
    /// </summary>
    /// <returns>At: when Helm began the version that went well. It writes down no time of its end.</returns>
    private static (bool Failed, string Word, DateTimeOffset? At) LastRelease(WireFlux f)
    {
        var last = Newest(f.Status);
        if (
            Text(Field(last, "status")) == "deployed"
            && Condition(f, "Released")?.Status == "True"
            && Condition(f, "Remediated") is null
            && Condition(f, "TestSuccess")?.Status is null or "True"
        )
        {
            return (false, "", Time(Field(last, "lastDeployed")));
        }

        var hasFailed =
            f.Status?.Failures is { ValueKind: JsonValueKind.Number } failures
            && failures.TryGetInt64(out var count)
            && count > 0;
        return (hasFailed, "", null);
    }

    /// <summary>The first entry of the history. Both kinds write the newest one there, each with fields of its own.</summary>
    private static JsonElement? Newest(WireFluxStatus? status) =>
        status?.History is { ValueKind: JsonValueKind.Array } history && history.GetArrayLength() > 0
            ? history[0]
            : null;

    private static JsonElement? Field(JsonElement? of, string name) =>
        of is { ValueKind: JsonValueKind.Object } it && it.TryGetProperty(name, out var value) ? value : null;

    /// <summary>
    /// A round that fails before its build is done leaves no word: the source cannot be loaded, or the path is not there. All
    /// that tells is that the last good round is older than the interval explains. A part that had none yet has the time since
    /// it was made. So with a controller before 1.7.0, which keeps no rounds, only a new part is taken for busy. A helmrelease
    /// needs none of this: it is at work only when it changes something, and it says how the last change went.
    /// </summary>
    private static bool InRhythm(WireFlux f, DateTimeOffset? began, DateTimeOffset? endedWell)
    {
        if (began is null || (endedWell ?? Time(f.Metadata.CreationTimestamp)) is not { } good)
        {
            return false;
        }

        var between = began.Value - good;
        var interval = Duration(Text(f.Spec?.Interval)) ?? TimeSpan.Zero;
        return between >= -KFlux.ClockSkew && (between - Delay) / 2 <= interval;
    }

    private static string? Text(JsonElement? value) =>
        value is { ValueKind: JsonValueKind.String } text ? text.GetString() : null;

    /// <summary>Only with its zone, else it could be hours off. The year 1 is how Flux's language writes "no time".</summary>
    private static DateTimeOffset? Time(JsonElement? value) =>
        value is { ValueKind: JsonValueKind.String } text
        && Zone().IsMatch(text.GetString()!)
        && text.TryGetDateTimeOffset(out var time)
        && time.Year > 1
            ? time
            : null;

    [GeneratedRegex(@"T.*(?:Z|[+-][0-9]{2}:[0-9]{2})\z", RegexOptions.None, 250)]
    private static partial Regex Zone();

    /// <summary>A duration as Flux takes it, such as "5m" or "1h30m0s". null when it is not one, or longer than we can count.</summary>
    private static TimeSpan? Duration(string? text)
    {
        if (text is null || DurationText().Match(text) is not { Success: true } match)
        {
            return null;
        }

        var seconds = match
            .Groups["number"]
            .Captures.Zip(match.Groups["unit"].Captures, (number, unit) =>
                double.Parse(number.ValueSpan, CultureInfo.InvariantCulture)
                * unit.Value switch
                {
                    "h" => 3600,
                    "m" => 60,
                    "s" => 1,
                    _ => 0.001,
                }
            )
            .Sum();
        return seconds < TimeSpan.MaxValue.TotalSeconds ? TimeSpan.FromSeconds(seconds) : null;
    }

    [GeneratedRegex(@"\A(?:(?<number>[0-9]{1,18}(?:\.[0-9]{1,18})?)(?<unit>ms|s|m|h)){1,8}\z", RegexOptions.None, 250)]
    private static partial Regex DurationText();
}
