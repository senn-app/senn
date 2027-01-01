using System.Globalization;
using Checkup.Notes;
using Checkup.Probes;
using Checkup.Records;

namespace Checkup.Rules;

/// <summary>
/// A finding about a part of Flux from an earlier visit, when this visit meets Flux busy with that part. Nobody can check
/// it then, but this visit read something newer. So the finding is over, or it stays in words that are true now.
/// </summary>
internal static class FluxBefore
{
    /// <summary>The fact that says since when the trouble is there, by the clock of the cluster.</summary>
    internal const string Since = "since";

    /// <param name="merged">After Lifecycle.Merge: what nobody could check is still there.</param>
    public static IReadOnlyList<FindingRecord> Settle(
        IReadOnlyList<FindingRecord> merged,
        IReadOnlyList<Observation> observations,
        DateTimeOffset now
    )
    {
        if (RuleTable.Get<KubeState>(observations) is not var (seen, kube))
        {
            return merged;
        }

        var busy = kube.Flux.Where(f => f.WorkAt(seen.SeenAt) == FluxWork.Going).ToLookup(f => f.Subject);
        return
        [
            .. merged.Select(r =>
                r is { StatusId: FindingRecord.StillThere, StatusDetail: not null }
                && busy[r.Resources[0].Uid].FirstOrDefault() is { } flux
                    ? Settle(r, flux, now)
                    : r
            ),
        ];
    }

    private static FindingRecord Settle(FindingRecord record, KFlux flux, DateTimeOffset now)
    {
        var facts = ReachFacts.Of(record);
        var state = facts.GetValueOrDefault("state");
        // A pause is over once we see Flux busy. The rest is over when a round ended well after the trouble began.
        if (state == RuleTable.Paused || flux.EndedWell > TimeOf(facts.GetValueOrDefault(Since)))
        {
            return record.WithActivity(FindingRecord.Closed, FindingRecord.Gone, now);
        }
        // The facts stay: they are what an answer was given to, and the time to hold the next good round against.
        return state != RuleTable.TooLong
            ? record
            : record with
            {
                FindingInfo = record.FindingInfo with
                {
                    Title = Marks.Plain(
                        RuleTable.FluxTitle(flux.Kind, flux.Name, "took too long before, and is not ready now")
                    ),
                },
                Remediation = new Remediation(RuleTable.FluxRemedy(flux)),
            };
    }

    private static DateTimeOffset? TimeOf(string? fact) =>
        DateTimeOffset.TryParse(fact, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time)
            ? time
            : null;
}
