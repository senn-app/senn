using System.Globalization;
using Checkup.Json;
using Checkup.Notes;
using Checkup.Plugins.KnownHoles;
using Checkup.Probes;
using Checkup.Reach;
using Checkup.Records;
using Checkup.Redact;

namespace Checkup.Rules;

/// <summary>
/// From where the thing a finding is about can be reached, and what that rests on. They are facts of the finding, so the
/// record and the second opinion have them too. None of them counts for an answer.
/// </summary>
internal static class ReachFacts
{
    /// <summary>A word of Zone.</summary>
    internal const string From = "reach_from";

    /// <summary>One sentence, without its full stop.</summary>
    internal const string RestsOn = "reach_rests_on";

    /// <summary>Who may pass it on to more than we saw. Only there when somebody may.</summary>
    internal const string Unless = "reach_unless";

    /// <summary>The probes that saw the way.</summary>
    internal const string SeenBy = "reach_seen_by";

    /// <summary>The day it was so. Only there when nobody could look this time.</summary>
    internal const string AsOf = "reach_as_of";

    private static readonly string[] All = [From, RestsOn, Unless, SeenBy, AsOf];

    /// <summary>A disk, an account or a certificate cannot be reached from anywhere, so nobody asks.</summary>
    public static bool Asks(FindingRecord r) => WaysIn.CanBeReached(r.Resources[0].Type);

    public static IReadOnlyDictionary<string, string> Of(FindingRecord r) => r.Unmapped.Ours.Evidence[0].Facts;

    /// <summary>What we do not know counts as not known, also in a record from before there was such a fact.</summary>
    public static Zone ZoneOf(FindingRecord r) => WordOf(Of(r).GetValueOrDefault(From)) ?? Zone.Unknown;

    private static Zone? WordOf(string? word) =>
        Enum.GetValues<Zone>().Cast<Zone?>().FirstOrDefault(z => CheckupJson.ZoneText(z!.Value) == word);

    /// <summary>0: open to anywhere, or not known. 1: the private network. 2: inside the server, or nothing that can be reached.</summary>
    public static int Step(FindingRecord r) => Asks(r) ? WaysIn.Order(ZoneOf(r)) : 2;

    /// <summary>Something we did not read may pass it on to more than we saw.</summary>
    public static bool IsInDoubt(FindingRecord r) => Of(r).ContainsKey(Unless);

    /// <summary>For the findings of this visit.</summary>
    public static IReadOnlyList<FindingRecord> Add(
        IReadOnlyList<FindingRecord> found,
        IReadOnlyList<Observation> observations,
        ReachMap map
    )
    {
        var ways = new Ways(map);
        return [.. found.Select(r => Asks(r) ? WithWay(r, ways.Of(r) ?? NotInTheMap, observations) : r)];
    }

    /// <summary>The sentences that Add would write into a finding for this map, with their marks. The view finds the names in a record by them.</summary>
    /// <param name="print">The one of the view, with which these sentences are written.</param>
    public static Func<FindingRecord, IEnumerable<string>> WithMarks(ReachMap map, Print? print = null)
    {
        var ways = new Ways(map, print ?? Print.WithMarks);
        return r =>
            Asks(r) && ways.Of(r) is { } way
                ? new[] { RestsOn, Unless }.Select(way.Facts.GetValueOrDefault).OfType<string>()
                : [];
    }

    /// <summary>
    /// For all records of a visit. One that was kept because nobody could look has the reach of now when the map still
    /// knows the thing, and else the one of then. When a probe that showed a way could not read this time what it read
    /// then, nobody looked at that way either, so it is not taken for closed. "Then" is every visit that saw it, and not
    /// only the last one. That holds for each way that we saw, also for one beside the way that we see now. The finding
    /// keeps what was not read then, so that this ends as soon as we look as well as we did, after one visit or after a
    /// hundred.
    /// </summary>
    public static IReadOnlyList<FindingRecord> Keep(
        IReadOnlyList<FindingRecord> merged,
        IReadOnlyDictionary<string, FindingRecord> before,
        IReadOnlyList<Observation> observations,
        ReachMap map,
        IReadOnlyList<EarlierVisit> earlier
    )
    {
        var ways = new Ways(map);
        var hidden = new Hidden(observations, map);
        var isAllRead = Shows.All(p => hidden.Of(p).Count == 0);
        // Only when somebody asks, and only as far back as somebody has to look.
        var past = earlier
            .Select(e => (Visit: e, Ways: new Lazy<Ways?>(() => e.Map is { Format: not null } m ? new Ways(m) : null)))
            .ToList();
        return [.. merged.Select(r => Kept(r))];

        FindingRecord Kept(FindingRecord r)
        {
            if (
                r.StatusId == FindingRecord.Gone
                || !Asks(r)
                || !before.TryGetValue(r.FindingInfo.Uid, out var then)
                || then.StatusId == FindingRecord.Gone
            )
            {
                return r;
            }

            // Whether it runs only the map says. The probe that found r may go by other states: the image of a container
            // that restarts is checked too.
            var way = ways.Of(r);
            if (r.StatusDetail is null)
            {
                var isStopped = way is { IsHere: false } && ZoneOf(then) is Zone.Anywhere or Zone.PrivateNetwork;
                // We do not know from where it can be reached, and that is no way in that we see.
                var now = isStopped && way!.Seen == Zone.Unknown ? Zone.ContainersOnly : ZoneOf(r);
                var open = NotSeenClosed(then, now, isStopped);
                return open.Count > 0 && WaysIn.Width(ZoneOf(then)) < WaysIn.Width(now)
                    ? Marked(
                        WithWay(r, new Way(ZoneOf(then), open[0].Facts, IsHere: false), observations),
                        open,
                        isStopped ? [] : Missing(open)
                    )
                    : WithOthers(r, open);
            }

            // Nobody saw this port. If ss could not be read, or a line of it, that is why.
            if (r.Resources[0].Type == "listener")
            {
                return Marked(
                    With(r, FromThen(Of(then), then.Time)),
                    [],
                    [.. hidden.Of(Ss).Select(part => (Ss, part))]
                );
            }

            // A port that nobody looked for can still be named in the web server's files. That is no look at the port.
            // And a finding that is worse because of its way in keeps both from then, or its title and its reach disagree.
            var isWorse = Of(r).ContainsKey(RuleTable.OpenPort);
            var isHere = way?.IsHere == true;
            var kept = NotSeenClosed(then, isHere ? way!.Seen : Zone.ContainersOnly, !isHere);
            if (
                isHere
                && (way!.Seen == Zone.Anywhere || !isWorse)
                && (kept.Count == 0 || WaysIn.Width(ZoneOf(then)) >= WaysIn.Width(way.Seen))
            )
            {
                return WithOthers(Marked(With(r, way.Facts), [], []), kept);
            }

            kept = kept.Count > 0 ? kept : [First(then)];
            var missing = Missing(kept);
            // To read the files is not enough when the finding itself has to be checked again.
            var isEnough = !isWorse && (isHere || missing.Any(m => m.Probe is "docker" or "kube"));
            return Marked(With(r, kept[0].Facts), kept, isEnough ? missing : []);
        }

        IReadOnlyList<(string Probe, string Part)> Missing(IReadOnlyList<WayOfThen> all) =>
            [
                .. all.SelectMany(w => w.Probes.SelectMany(p => hidden.MayMiss(p, w.Unread).Select(part => (p, part))))
                    .Distinct()
                    .OrderBy(m => m.part, StringComparer.Ordinal),
            ];

        // What the visit that saw the way could not read. The finding has it, unless this is the first visit without the
        // way. When no visit shows it any more, nobody knows, and then everything has to be read.
        WayOfThen First(FindingRecord then)
        {
            var unread = then.Unmapped.Ours.ReachUnreadThen is { } kept
                ? new Hidden(kept)
                : LastSight(then)?.Visit.Hidden;
            return new(FromThen(Of(then), then.Time), ShownBy(Of(then)), unread ?? Hidden.Nothing)
            {
                IsKnown = unread is not null,
            };
        }

        (EarlierVisit Visit, Way Way)? LastSight(FindingRecord then) =>
            WordOf(Of(then).GetValueOrDefault(From)) is { } zone
                ? past.Select(p =>
                        p.Ways.Value?.Of(then) is { } it && WaysIn.Width(it.Seen) <= WaysIn.Width(zone)
                            ? (p.Visit, it)
                            : ((EarlierVisit, Way)?)null
                    )
                    .FirstOrDefault(p => p is not null)
                : null;

        // Every way of then that is as wide as the one of the finding: that one first, then what the same visit saw beside
        // it, then what was kept already.
        IEnumerable<WayOfThen> AllOf(FindingRecord then)
        {
            var (zone, ours) = (ZoneOf(then), then.Unmapped.Ours);
            var first = First(then);
            yield return first;
            if (zone is not (Zone.Anywhere or Zone.PrivateNetwork))
            {
                yield break;
            }

            if (ours.ReachUnreadThen is null && LastSight(then) is var (visit, way) && way.Seen == zone)
            {
                foreach (var facts in way.Every.Where(f => f[RestsOn] != first.Facts[RestsOn]))
                {
                    yield return new(FromThen(facts, then.Time), ShownBy(facts), visit.Hidden);
                }
            }

            // It comes from a file, so any part of it may be missing.
            foreach (var kept in (ours.ReachKept ?? []).Where(k => k?.Facts is not null))
            {
                var facts = FromThen(kept.Facts, then.Time);
                if (WordOf(facts[From]) == zone)
                {
                    yield return new(
                        facts,
                        ShownBy(facts),
                        new Hidden(kept.UnreadThen ?? new Dictionary<string, IReadOnlyList<string>>())
                    );
                }
            }
        }

        // Each way once. A sentence that was shortened can stand for two ways. What was read while we saw one of them counts
        // for both. "Latest" is what the last sight of it alone says.
        IEnumerable<(WayOfThen Way, WayOfThen Latest)> WaysOf(FindingRecord then) =>
            AllOf(then)
                .GroupBy(w => w.Facts[RestsOn])
                .Select(same =>
                {
                    var known = same.Where(w => w.IsKnown).ToList();
                    var way = (known.Count > 0 ? known : [.. same]).Aggregate(
                        (a, b) => a with { Unread = a.Unread.And(b.Unread) }
                    );
                    return (way, same.First());
                });

        // The ways of then that are at least as wide as now, that we do not see now, and that nobody could look at. And of
        // those that we do see: what was not read on any visit that saw them, when that is less than what is not read now.
        // Else the next visit would take a file that is shut now for one that never showed anything.
        // What does not run, or is not in the map, shows no way. That says nothing about the ways of then: all stay.
        IReadOnlyList<WayOfThen> NotSeenClosed(FindingRecord then, Zone now, bool isStopped)
        {
            if (
                isAllRead && !isStopped
                || !Of(then).ContainsKey(From)
                || WaysIn.Width(ZoneOf(then)) > WaysIn.Width(now)
            )
            {
                return [];
            }

            var isAsWide = ZoneOf(then) == now;
            if (isAsWide && now is not (Zone.Anywhere or Zone.PrivateNetwork))
            {
                return [];
            }

            var seen = (isAsWide ? ways.Of(then)?.Every ?? [] : []).ToDictionary(f => f[RestsOn]);
            var kept = new List<(WayOfThen Way, bool HidNow)>();
            foreach (var (way, latest) in WaysOf(then))
            {
                if (seen.TryGetValue(way.Facts[RestsOn], out var facts))
                {
                    if (way.IsKnown && ShownBy(facts).Any(p => hidden.Misses(p, way.Unread)))
                    {
                        kept.Add((new(facts, ShownBy(facts), way.Unread.And(hidden)), true));
                    }
                }
                else if (isStopped || Missing([way]).Count > 0)
                {
                    kept.Add((way, Missing([latest]).Count > 0));
                }
            }

            // First the one that was still there when the last visit could read what is shut now.
            return [.. kept.OrderByDescending(k => k.HidNow).Select(k => k.Way)];
        }
    }

    /// <summary>A way in that an earlier visit saw.</summary>
    /// <param name="Probes">Those that showed it, also when the facts of a damaged file say nothing else.</param>
    /// <param name="Unread">What no visit that saw it could read. It did not hide this way.</param>
    private sealed record WayOfThen(
        IReadOnlyDictionary<string, string> Facts,
        IReadOnlyList<string> Probes,
        Hidden Unread
    )
    {
        /// <summary>false: the visit that saw it is gone, so nobody can say what was not read.</summary>
        public bool IsKnown { get; init; } = true;

        public Dictionary<string, IReadOnlyList<string>> UnreadThen => ShownBy(Facts).ToDictionary(p => p, Unread.Of);
    }

    /// <param name="ways">Those of an earlier visit, the one of the finding first. None: it has the one of now.</param>
    private static FindingRecord Marked(
        FindingRecord r,
        IReadOnlyList<WayOfThen> ways,
        IReadOnlyList<(string, string)> missing
    ) =>
        WithOthers(
            r with
            {
                Unmapped = new Unmapped(
                    r.Unmapped.Ours with
                    {
                        ReachUnreadThen = ways.Count == 0 ? null : ways[0].UnreadThen,
                        ReachMissing = missing,
                    }
                ),
            },
            [.. ways.Skip(1)]
        );

    private static FindingRecord WithOthers(FindingRecord r, IReadOnlyList<WayOfThen> others) =>
        r with
        {
            Unmapped = new Unmapped(
                r.Unmapped.Ours with
                {
                    ReachKept = others.Count == 0 ? null : [.. others.Select(w => new KeptWay(w.Facts, w.UnreadThen))],
                }
            ),
        };

    private const string Ss = "host.listeners";

    /// <summary>The probes that can show a way.</summary>
    private static readonly string[] Shows = [Ss, "docker", "kube", "web"];

    /// <summary>
    /// The probes without which we would not have seen the way. ss only sees the port too: that it leads to a container or
    /// an app, Docker, the cluster or the web server's files say. So what ss could not read keeps no such way open.
    /// </summary>
    private static IReadOnlyList<string> ShownBy(IReadOnlyDictionary<string, string> facts)
    {
        // It comes from a file, so a word in it may be none of ours.
        List<string> all = [.. (facts.GetValueOrDefault(SeenBy) ?? "").Split(Counted.Between).Intersect(Shows)];
        var others = all.Where(p => p != Ss).ToList();
        return others.Count > 0 ? others : all;
    }

    private static Dictionary<string, string> FromThen(IReadOnlyDictionary<string, string> then, long time)
    {
        // The file may be damaged: a value of it can be missing, or a time that is none.
        var facts = then.Where(f => All.Contains(f.Key) && f.Value is not null).ToDictionary();
        if (!facts.TryGetValue(From, out var from) || WordOf(from) is null || !facts.ContainsKey(RestsOn))
        {
            return NotWrittenDown;
        }

        if (!facts.ContainsKey(AsOf))
        {
            if (FindingRecord.TimeOf(time) is not { } day)
            {
                return NotWrittenDown;
            }

            facts[AsOf] = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        return facts;
    }

    /// <summary>The title of a finding about an image, when somebody gets to the container from anywhere.</summary>
    internal static string WithAWayIn(string title) => title + HolesRule.AndAWayIn;

    private static FindingRecord WithWay(FindingRecord r, Way way, IReadOnlyList<Observation> observations)
    {
        var with = With(r, way.Facts);
        return way.Seen == Zone.Anywhere && r.FindingInfo.Analytic.Uid == KnownHoles.Rule
            ? HolesRule.WithAWayIn(with, observations.FirstOrDefault(o => o.Data is DockerState))
            : with;
    }

    private static FindingRecord With(FindingRecord r, IReadOnlyDictionary<string, string> way)
    {
        var (ours, first) = (r.Unmapped.Ours, r.Unmapped.Ours.Evidence[0]);
        var facts = Evidence.Of(
            first.Probe,
            first.Sight,
            first.SeenAt,
            [
                .. first.Facts.Where(f => !All.Contains(f.Key)).Select(f => (f.Key, f.Value)),
                .. way.Select(f => (f.Key, f.Value)),
            ]
        );
        return r with { Unmapped = new Unmapped(ours with { Evidence = [facts, .. ours.Evidence.Skip(1)] }) };
    }

    private static Dictionary<string, string> NotKnown(string why) =>
        new() { [From] = CheckupJson.ZoneText(Zone.Unknown), [RestsOn] = Wording.Say(why) };

    private static Way NotInTheMap => new(Zone.Unknown, NotKnown("why.rests.not_in_map"), IsHere: false);

    private static Dictionary<string, string> NotWrittenDown => NotKnown("why.rests.not_written_down");

    /// <param name="IsHere">The map knows it, and it runs.</param>
    private sealed record Way(Zone Seen, IReadOnlyDictionary<string, string> Facts, bool IsHere)
    {
        /// <summary>The facts of every way that is as wide as this one, as a record has them.</summary>
        public IEnumerable<IReadOnlyDictionary<string, string>> Every { get; init; } = [];
    }

    private sealed class Ways(ReachMap map, Print? withMarks = null)
    {
        private readonly WaysIn _ways = new(map);
        private readonly NodesBySubject _nodes = new(map);
        private readonly ReachWords _words = new(map, withMarks);

        /// <summary>The widest way to any part of it. null: the map does not know it.</summary>
        public Way? Of(FindingRecord r)
        {
            var (type, subject) = (r.Resources[0].Type, r.Resources[0].Uid);
            var parts = (
                type == "listener" ? Picked.SubjectsOf(subject, ReachFacts.Of(r)) : new HashSet<string> { subject }
            )
                .SelectMany(s => _nodes.Of(type, s))
                .Distinct()
                .Select(n => (Node: n, Way: _ways.Of(n.Id)))
                .OrderBy(p => WaysIn.Width(p.Way.Seen))
                .ThenByDescending(p => p.Way.Unread.Any(u => WaysIn.Widens(u, p.Way.Seen)))
                .ThenBy(p => p.Node.Id, StringComparer.Ordinal)
                .ToList();
            if (parts.Count == 0)
            {
                return null;
            }

            var widest = parts[0].Way.Seen;
            return new Way(
                widest,
                FactsOf(parts[0].Node, parts[0].Way),
                parts.Any(p => p.Node.RestsOn != Reach.RestsOn.NotRunning)
            )
            {
                Every = parts
                    .Where(p => p.Way.Seen == widest)
                    .SelectMany(p => _ways.Every(p.Node.Id).Select(way => FactsOf(p.Node, way)))
                    .Select(facts => facts.ToDictionary(f => f.Key, f => Scrubber.Short(f.Value)))
                    .DistinctBy(facts => facts[RestsOn]),
            };
        }

        private Dictionary<string, string> FactsOf(Node node, Reach.Way way)
        {
            var facts = new Dictionary<string, string>
            {
                [From] = CheckupJson.ZoneText(way.Seen),
                [RestsOn] = _words.Why(node, way),
            };
            if (way.Unread.Where(u => WaysIn.Widens(u, way.Seen)).Distinct().ToList() is { Count: > 0 } unread)
            {
                facts[Unless] = _words.Who(unread);
            }

            var probes = way
                .Path.SelectMany(s => (s.Node.SeenBy ?? []).Concat(s.Next is { } next ? [next.Probe] : []))
                .Distinct()
                .Order(StringComparer.Ordinal);
            if (string.Join(Counted.Between, probes) is { Length: > 0 } seenBy)
            {
                facts[SeenBy] = seenBy;
            }

            return facts;
        }
    }
}
