using Checkup.Probes;
using Checkup.Reach;
using Checkup.Records;

namespace Checkup.Rules;

/// <summary>Observations to findings. No model, no guessing: the same observations give the same findings.</summary>
public static class Checker
{
    /// <summary>NotChecked says what nobody looked at, so that "not found" is never taken for "gone".</summary>
    /// <param name="map">The one of these observations, for whoever has it already.</param>
    public static (IReadOnlyList<FindingRecord> Found, IReadOnlyList<NotChecked> NotChecked) Run(
        IReadOnlyList<Observation> observations,
        DateTimeOffset now,
        ReachMap? map = null
    )
    {
        var found = RuleTable
            .All.SelectMany(rule =>
                rule.Find(observations).DistinctBy(h => h.Subject).Select(hit => ToRecord(rule, hit, now))
            )
            .ToList();
        return (ReachFacts.Add(found, observations, map ?? ReachBuilder.Build(observations)), Unchecked(observations));
    }

    private static FindingRecord ToRecord(Rule rule, Hit hit, DateTimeOffset now)
    {
        var ms = now.ToUnixTimeMilliseconds();
        var kind = rule.Kind;
        var target = hit.Target ?? hit.Subject;
        return new FindingRecord(
            FindingRecord.Class,
            2,
            FindingRecord.Created,
            FindingRecord.Class * 100 + FindingRecord.Created,
            ms,
            hit.Severity,
            FindingRecord.New,
            null,
            Metadata.Ours,
            new FindingInfo(
                RecordId.For(rule.Id, hit.Subject),
                hit.Title,
                hit.Means ?? rule.Means,
                [Json.CheckupJson.KindText(kind)],
                ms,
                ms,
                new Analytic(rule.Id, 1)
            ),
            [new Resource(hit.ResourceType, hit.Subject, hit.Name, hit.Namespace)],
            new Remediation(RuleTable.Careful(hit.Remedy ?? rule.Remedy)),
            new Unmapped(
                new Ours(
                    Brand.RecordFormat,
                    kind,
                    rule.Action is null || hit.NothingToDo ? null : new Proposal(rule.Action, target, rule.Effect),
                    hit.NothingToDo ? new Undo("n/a", RuleTable.NothingToUndo) : new Undo(rule.Undo, rule.UndoHow),
                    new Decision(rule.Owner, NeedsApproval: true),
                    [
                        .. hit.From.Select(o =>
                            Evidence.Of(
                                o.Probe,
                                o.Sight,
                                o.SeenAt,
                                [
                                    .. hit
                                        .Facts.Where(f => f != (RuleTable.Case, ""))
                                        .SelectMany(f => rule.Counts.InParts(f.Name, f.Value)),
                                ]
                            )
                        ),
                    ]
                )
            )
        );
    }

    /// <summary>
    /// For all records of a visit, also those kept from an earlier one: beside a tunnel program, listening on this server
    /// only may not be the end of it, and the effect says so. When we see none, a kept record stays as it is: nobody looked at it.
    /// </summary>
    public static IReadOnlyList<FindingRecord> WithTunnels(
        IReadOnlyList<FindingRecord> records,
        IReadOnlyList<Observation> observations
    )
    {
        var tunnels = Tunnels.Seen(observations);
        if (tunnels.Count == 0)
        {
            return records;
        }

        var rules = RuleTable.All.Where(r => r.EndsAtThisServer).ToDictionary(r => r.Id);
        return
        [
            .. records.Select(r =>
                r.StatusId != FindingRecord.Gone
                && r.Unmapped.Ours is { Proposal: { } proposal } ours
                && rules.TryGetValue(r.FindingInfo.Analytic.Uid, out var rule)
                    ? r with
                    {
                        Unmapped = new Unmapped(
                            ours with
                            {
                                Proposal = proposal with
                                {
                                    Effect =
                                        $"{rule.Effect} {Tunnels.Names(tunnels)} may still pass it on to somewhere else.",
                                },
                            }
                        ),
                    }
                    : r
            ),
        ];
    }

    public static bool CouldNotSee(Observation o) =>
        o.Sight is Sight.NotAllowed or Sight.ToolMissing or Sight.Stale or Sight.Failed;

    /// <summary>The one place that says what was not checked. It knows no probe by name: each says its own gaps.</summary>
    private static List<NotChecked> Unchecked(IReadOnlyList<Observation> observations) =>
        [
            .. observations.Where(CouldNotSee).Select(o => new NotChecked(o.Probe, null, null, [], o.Why ?? "")),
            // Of a plugin that is off: all that rests on its probe, and its rules whatever they rest on.
            .. observations
                .Where(o => o.Sight == Sight.Off)
                .SelectMany(
                    o => o.Gaps.Select(g => g.Rules).Prepend(null),
                    (o, rules) => new NotChecked(o.Probe, rules, null, [], o.Why ?? "") { Off = true }
                ),
            .. from o in observations
            where o.Sight != Sight.Off
            from g in o.Gaps
            where g.Rules.Count > 0
            select NotChecked.Of(o.Probe, g),
        ];
}
