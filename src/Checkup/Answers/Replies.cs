using Checkup.Records;
using Checkup.Rules;

namespace Checkup.Answers;

/// <summary>What the owner's answers do to the findings of a visit. They move a finding and never remove one.</summary>
public static class Replies
{
    private const string ImageName = "image_name";

    /// <summary>
    /// An answer holds until the finding is more severe than it was, another case of its rule, or a fact that counts for
    /// the rule has changed. That is held against what we saw last: a visit that saw less takes no question away, and the
    /// next one that sees more asks none again.
    /// </summary>
    public static bool Holds(
        Reply reply,
        FindingRecord record,
        out string? changedHow,
        out IReadOnlyList<Change> changes
    )
    {
        var now = LastSeen.Of(record);
        // An answer that names no image counts for the first one that a visit saw after it. The record has kept that one.
        var then = reply.Seen.Facts;
        var last = record.Unmapped.Ours.Answer;
        if ((ImageOf(reply) ?? (last?.At == reply.At ? last.ImageName : null)) is { } image)
        {
            then = new Dictionary<string, string>(then) { [ImageName] = image };
        }

        changes = Changes.Between(record.FindingInfo.Analytic.Uid, then, now.Facts);
        changedHow =
            LastSeen.SeverityAgainst(reply.Seen, record) > reply.Seen.SeverityId ? Answer.SeverityRose
            : now.Case != reply.Seen.Case ? Answer.CaseChanged
            : changes.Any(c => !c.Rose) ? Answer.FactsChanged
            : changes.Count > 0 ? Answer.LevelRose
            : null;
        return changedHow is null;
    }

    /// <summary>
    /// The name of the image that the answer was given to. A version that did not hold an answer against it kept the
    /// image all the same, with its version. null: Docker named none then.
    /// </summary>
    private static string? ImageOf(Reply reply) =>
        reply.Seen.Facts.GetValueOrDefault(ImageName)
        ?? (reply.Seen.Facts.GetValueOrDefault("image") is { } image ? RuleTable.NameOfImage(image) : null);

    /// <summary>Given before we first saw this finding: then it was gone in between, or nobody can say that it was not.</summary>
    public static bool IsFromBefore(Reply reply, FindingRecord record) =>
        reply.At.ToUnixTimeMilliseconds() < record.FindingInfo.FirstSeenTime;

    /// <summary>
    /// Copies each answer into its record. A visit builds its records anew, and one that nobody could check still has the
    /// copy of last time, so the answer files alone decide what is in them. Retired are the answers whose finding is gone,
    /// or was. One that is only older than our record stays where it is: that happens when we could not read the record.
    /// </summary>
    public static (IReadOnlyList<FindingRecord> Records, IReadOnlyList<string> Retired) Apply(
        IReadOnlyList<FindingRecord> merged,
        IReadOnlyDictionary<string, Reply> replies,
        IReadOnlyDictionary<string, FindingRecord> before,
        DateTimeOffset now
    )
    {
        // Gone already last time: then its answer should have been put away, and does not count for what came back.
        var retired = replies
            .Keys.Where(uid => before.TryGetValue(uid, out var b) && b.StatusId == FindingRecord.Gone)
            .ToHashSet();
        var records = new List<FindingRecord>(merged.Count);
        foreach (var record in merged)
        {
            var uid = record.FindingInfo.Uid;
            if (record.StatusId == FindingRecord.Gone)
            {
                records.Add(record);
                if (replies.ContainsKey(uid))
                {
                    retired.Add(uid);
                }

                continue;
            }
            var reply = replies.GetValueOrDefault(uid);
            if (reply is not null && (retired.Contains(uid) || IsFromBefore(reply, record)))
            {
                reply = null;
            }

            if (reply is null)
            {
                records.Add(With(record, null));
                continue;
            }
            var last = before.GetValueOrDefault(uid)?.Unmapped.Ours.Answer;
            var holds = Holds(reply, With(record, last), out var changedHow, out var changes);
            DateTimeOffset? since =
                holds ? null
                : last is { Holds: false, ChangedAt: { } at } && last.At == reply.At ? at
                : now;
            var answered = With(
                record,
                new Answer(reply.Value, reply.At, reply.Why, holds, changedHow)
                {
                    ChangedAt = since,
                    ChangedFacts = changes.Count == 0 ? null : [.. changes.Select(c => c.Fact)],
                    Changes = changes,
                    ProgramUnseen =
                        RuleTable.IsProgramUnseen(reply.RuleId, Seen.Of(record).Facts)
                        // For the kernel's there was none that we could lose sight of.
                        && reply.Seen.Facts.GetValueOrDefault("process") is { Length: > 0 },
                    ImageName =
                        ImageOf(reply) is not null ? null
                        : last?.At == reply.At && last.ImageName is { } first ? first
                        : Seen.Of(record).Facts.GetValueOrDefault(ImageName),
                    PortsThen = Picked.PortsThen(reply.Seen.Facts, record),
                    WayInSince = changedHow == Answer.SeverityRose && LastSeen.IsWayInSince(reply.Seen, record),
                }
            );
            records.Add(holds ? answered with { StatusId = FindingRecord.Answered } : answered);
        }
        return (records, [.. retired.Order(StringComparer.Ordinal)]);
    }

    /// <summary>
    /// A port that moved to another address is another finding, and its answer was put away with the old one. The new one
    /// shows it: by its finding, the answers for the same port that were put away on the visit that first saw it. When what
    /// went away then had no answer, but took the place of another one itself, it is that one's. A finding that has an
    /// answer of its own shows only those that went away on this visit.
    /// </summary>
    /// <param name="before">All records of the visits before, also of what is gone.</param>
    /// <param name="now">This visit. null: there is none, somebody only looks at the answers.</param>
    public static IReadOnlyDictionary<string, IReadOnlyList<Reply>> Moved(
        IReadOnlyList<FindingRecord> records,
        IReadOnlyDictionary<string, FindingRecord> before,
        Func<long, IEnumerable<Reply>> putAwayAt,
        DateTimeOffset? now = null
    )
    {
        static (string?, string?) Port(IReadOnlyDictionary<string, string> facts) =>
            (
                facts.GetValueOrDefault("proto"),
                PortList.In(facts) is { IsCut: false } ports ? string.Join(Counted.Between, ports.Numbers) : null
            );
        var gone = records
            .Concat(before.Values)
            .DistinctBy(r => r.FindingInfo.Uid)
            .Where(r => r.StatusId == FindingRecord.Gone && RuleTable.AboutPorts.Contains(r.FindingInfo.Analytic.Uid))
            .ToLookup(r => r.Time);
        // Whose place a finding took, also when it was there before, or has several ports.
        var became = SamePort.WhoBecame(records.Concat(before.Values).DistinctBy(r => r.FindingInfo.Uid));
        // One that was gone itself in between began anew. What it took over before that is not its own any more.
        IEnumerable<FindingRecord> WhosePlace(FindingRecord r) =>
            became[r.FindingInfo.Uid].Where(g => g.Time >= r.FindingInfo.FirstSeenTime);
        IEnumerable<Reply> Taken(FindingRecord g, HashSet<string> seen) =>
            putAwayAt(g.Time).Where(a => a.Uid == g.FindingInfo.Uid).Concat(Old(g, Port(Seen.Of(g).Facts), seen));
        IEnumerable<Reply> Old(FindingRecord r, (string?, string?) port, HashSet<string> seen)
        {
            var isPort = port is (not null, not null);
            var away = putAwayAt(r.FindingInfo.FirstSeenTime)
                .Where(a => isPort && RuleTable.AboutPorts.Contains(a.RuleId) && Port(a.Seen.Facts) == port)
                .ToList();
            foreach (var g in WhosePlace(r).Where(g => seen.Add(g.FindingInfo.Uid)))
            {
                away.AddRange(Taken(g, seen));
            }

            return away.Concat(
                gone[r.FindingInfo.FirstSeenTime]
                    .Where(g => isPort && Port(Seen.Of(g).Facts) == port && away.All(a => a.Uid != g.FindingInfo.Uid))
                    .Where(g => seen.Add(g.FindingInfo.Uid))
                    .SelectMany(g => Old(g, port, seen))
            );
        }

        var moved = new Dictionary<string, IReadOnlyList<Reply>>();
        foreach (
            var r in records.Where(r =>
                r.StatusId != FindingRecord.Gone
                && (RuleTable.AboutPorts.Contains(r.FindingInfo.Analytic.Uid) || became.Contains(r.FindingInfo.Uid))
            )
        )
        {
            HashSet<string> seen = [r.FindingInfo.Uid];
            var its = r.Unmapped.Ours.Answer is null
                ? Old(r, Port(Seen.Of(r).Facts), seen)
                : WhosePlace(r)
                    .Where(g => g.Time == now?.ToUnixTimeMilliseconds() && seen.Add(g.FindingInfo.Uid))
                    .ToList()
                    .SelectMany(g => Taken(g, seen));
            List<Reply> old =
            [
                .. its.Where(a => a.Uid != r.FindingInfo.Uid)
                    .DistinctBy(a => a.Uid)
                    .OrderByDescending(a => a.At)
                    .ThenBy(a => a.Uid, StringComparer.Ordinal),
            ];
            if (old.Count > 0)
            {
                moved[r.FindingInfo.Uid] = old;
            }
        }

        return moved;
    }

    /// <summary>Marks the findings without an answer that took over one of these, so that they are asked however they are rated.</summary>
    public static IReadOnlyList<FindingRecord> Mark(
        IReadOnlyList<FindingRecord> records,
        IReadOnlyDictionary<string, IReadOnlyList<Reply>> moved
    ) =>
        moved.Count == 0
            ? records
            :
            [
                .. records.Select(r =>
                    r.Unmapped.Ours.Answer is null && moved.ContainsKey(r.FindingInfo.Uid)
                        ? r with
                        {
                            Unmapped = new Unmapped(r.Unmapped.Ours with { TookOver = true }),
                        }
                        : r
                ),
            ];

    private static FindingRecord With(FindingRecord record, Answer? answer) =>
        record with
        {
            Unmapped = new Unmapped(record.Unmapped.Ours with { Answer = answer }),
        };
}
