using System.Globalization;
using System.Text.RegularExpressions;
using Checkup.Answers;
using Checkup.Judge;
using Checkup.Probes;
using Checkup.Reach;
using Checkup.Records;
using Checkup.Redact;
using Checkup.Rules;
using static Checkup.Notes.NoteRenderer;

namespace Checkup.Notes;

/// <summary>
/// The short note, for once a week. It counts from the last weekly note, so a visit by hand in between takes no news
/// away. However much there is to say, it has at most 40 lines, and it says how much it left out.
/// </summary>
public static partial class WeeklyRenderer
{
    private const int MaxChanges = 10;
    private const int MaxBlind = 5;
    private const int MaxReason = 150;

    /// <summary>With less of it nobody knows what a line is about.</summary>
    private const int ShortestTitle = 40;

    /// <summary>
    /// Every line but those of the lists of changes and of the blind spots: 4 for the title and the opening, of which one is for what a plugin says at the top, 10 for what
    /// is to decide, 2 for the heading of the blind spots and 5 for the end, of which
    /// one is for a second opinion and one for what a plugin says last. They are kept free without them too, so that turning one on changes no other line. Each list of changes needs 2 for its heading.
    /// </summary>
    private const int MaxLines = 40,
        OtherLines = 21,
        LinesForChanges = 15;

    /// <summary>An item of a list, as it is printed. Ids and Count are for what one line stands for.</summary>
    private sealed record Item(string Text, IReadOnlyList<FindingRecord> Records);

    /// <param name="all">Every record there is, the gone ones too.</param>
    /// <param name="last">null when there is no weekly note to count from.</param>
    /// <param name="lost">There was a weekly note, and nobody can tell where it stood.</param>
    /// <param name="then">What the visit of the last weekly note found.</param>
    /// <param name="cannotCompare">That visit cannot be read any more.</param>
    /// <param name="before">What the visit of the last weekly note saw. null: nobody knows.</param>
    /// <param name="fullNote">Where the full note of this visit is.</param>
    public static string Render(
        Visit visit,
        IReadOnlyCollection<FindingRecord> all,
        WeeklyMark? last,
        bool lost = false,
        IReadOnlyList<FindingRecord>? then = null,
        bool cannotCompare = false,
        string? fullNote = null,
        IReadOnlyList<Observation>? before = null
    )
    {
        // Later than now: a clock was wrong. Counted from there, nothing would ever be new.
        if (IsLaterThanNow(last, visit))
        {
            (last, lost, then, cannotCompare, before) = (null, true, null, false, null);
        }

        var since = last?.At.ToUnixTimeMilliseconds() ?? long.MaxValue;
        var open = visit.Records.Where(r => r.StatusId != FindingRecord.Gone).ToList();
        var fresh = open.Where(r => r.FindingInfo.FirstSeenTime > since).ToList();
        var gone = all.Where(r => r.StatusId == FindingRecord.Gone && r.Time > since && Ours(r).IsClosed)
            .InOrder()
            .ToList();
        var called = SamePort.WhoBecame(all.Where(r => r.Time > since).InOrder());
        // What the last weekly note could know under another name. It may have had more than one since then.
        List<FindingRecord> Before(FindingRecord r, HashSet<string> seen) =>
            [
                .. called[r.FindingInfo.Uid]
                    .Where(b => seen.Add(b.FindingInfo.Uid))
                    .SelectMany(b => b.FindingInfo.FirstSeenTime <= since ? [b] : Before(b, seen)),
            ];
        string TakenOver(FindingRecord r) => string.Join(" ", MovedFrom(visit.Moved[r.FindingInfo.Uid][0], r));
        string Known(List<FindingRecord> item)
        {
            // Those that we only count have no finding, so nobody can say how many of them are new.
            var isLeast = item.Count > 1 && AreSecretFiles(item) && visit.OnlyCounted > 0;
            var text = $"{Ids(item)} {Sentence(item, isLeast: isLeast)}";
            var old = item.Select(r => Before(r, [r.FindingInfo.Uid])).Where(b => b.Count > 0).ToList();
            var taking = item.Count(r => Ours(r).TookOver);
            string[] more = item is [var one]
                ?
                [
                    .. old.SelectMany(b => b.Take(1)).Select(b => SaidBefore(b, one)),
                    .. taking > 0 ? [TakenOver(one)] : (string[])[],
                ]
                :
                [
                    .. old.Count > 0 ? [Wording.Say("weekly.called", ("count", Number(old.Count)))] : (string[])[],
                    .. taking > 0 ? [Wording.Say("weekly.took_over", ("count", Number(taking)))] : (string[])[],
                ];
            return more.Length == 0 ? text
                : item.Count == 1 ? Whole(item[0], string.Join(" ", more))
                : $"{text} {string.Join(" ", more)}";
        }
        var back = open.Except(fresh)
            .Where(r =>
                Ours(r).Answer is { Holds: false, ChangedAt: { } at } && at.ToUnixTimeMilliseconds() > since
                // It was here before, and took over an answer since.
                || Ours(r).TookOver && called[r.FindingInfo.Uid].Any()
            )
            .InOrder()
            .ToList();
        var worse = Worse(open.Except(fresh).Except(back), then ?? []);
        var decide = open.Where(IsToDecide).ToList();
        var known = AlreadySaid(
            decide
                .Where(r => r.FindingInfo.FirstSeenTime <= since)
                .Except(back)
                .Except(worse.SelectMany(w => w.Records)),
            last,
            then,
            cannotCompare
        );

        var note = new Lines();
        note.Add(
            "# "
                + Wording.Say(
                    "weekly.title",
                    ("host", Clean(visit.Host)),
                    ("date", Day(visit.At.ToUniversalTime())),
                    ("time", visit.At.UtcDateTime.ToString("HH:mm", CultureInfo.InvariantCulture))
                )
        );
        note.Add("");
        var yours = ("yours", Number(Items(decide).Count));
        note.Add(
            last is null
                ? Wording.Say("weekly.opening.first", yours)
                : Wording.Say(
                    "weekly.opening",
                    ("new", Number(fresh.Count)),
                    ("gone", Number(gone.Count)),
                    ("back", Number(back.Count)),
                    yours
                )
        );
        if (visit.TopLines.Count > 0)
        {
            note.Add(string.Join(" ", visit.TopLines));
        }

        var blind = BlindSpots(visit, cannotCompare, last?.Tunnels ?? [], before ?? []);
        (string Key, List<Item> Items, string More)[] lists =
        [
            ("weekly.new", [.. Items(fresh).Select(i => new Item(Known(i), i))], "weekly.more"),
            (
                "weekly.gone",
                [
                    .. gone.Select(r => new Item(
                        GoneOf(r, visit)
                            + (
                                r.FindingInfo.FirstSeenTime > since && Before(r, [r.FindingInfo.Uid]).Count == 0
                                    ? $" ({Wording.Say("weekly.came_and_went")})"
                                    : ""
                            ),
                        [r]
                    )),
                ],
                "since.more"
            ),
            (
                "weekly.back",
                [.. back.Select(r => new Item(Whole(r, Ours(r).TookOver ? TakenOver(r) : Reason(r)), [r]))],
                "weekly.more"
            ),
            ("weekly.worse", worse, "weekly.more"),
        ];
        lists = [.. lists.Where(l => l.Items.Count > 0)];
        var listed = new HashSet<FindingRecord>();
        if (last is null || lists.Length == 0)
        {
            note.Add("");
            note.Add(
                Wording.Say(
                    lost ? Lost
                    : last is null ? NoneYet
                    : "weekly.quiet"
                )
            );
        }
        else
        {
            var shown = Share(
                [.. lists.Select(l => l.Items.Count)],
                Math.Min(LinesForChanges, MaxLines - OtherLines - 2 * lists.Length - blind.Count)
            );
            foreach (var ((key, items, more), count) in lists.Zip(shown))
            {
                List(note, key, items, count, more);
                listed.UnionWith(items.Take(count).SelectMany(i => i.Records));
            }
        }
        Decide(
            note,
            last is null && !lost ? "weekly.yours.first" : "weekly.yours",
            Items(decide.Except(listed)),
            known,
            any: decide.Count > 0,
            low: open.Count(r => !IsAnswered(r) && IsForOwner(r)),
            visit
        );
        Heading(note, "section.blind");
        blind.ForEach(note.Add);

        note.Add("");
        note.Add(Close(Number(open.Count(r => r.StatusId == FindingRecord.Answered)), visit, fullNote));
        if (visit.Judgement is { } judgement)
        {
            note.Add(Opinion(judgement, open));
        }

        note.Add(
            HowToAnswer(
                "weekly.how",
                "ID",
                visit,
                " "
                    + Wording.Say("weekly.how.id")
                    + (
                        IdsLeftOut().IsMatch(note.ToString())
                            ? " " + Wording.Say(IsWhole(visit) ? "weekly.how.ids" : "weekly.how.ids.long")
                            : ""
                    )
                    + (gone.Count > 0 ? " " + Wording.Say("weekly.how.gone") : "")
            )
        );
        if (visit.LastLines.Count > 0)
        {
            note.Add(string.Join(" ", visit.LastLines));
        }

        return note.ToString();
    }

    /// <summary>What Ids writes when a line stands for more findings than it names.</summary>
    [GeneratedRegex(@"^(?:- |\d+\. )(?:`[0-9a-f]{16}`, )+`[0-9a-f]{16}` and \d+ more", RegexOptions.Multiline, 250)]
    private static partial Regex IdsLeftOut();

    /// <summary>null: it counts from nothing.</summary>
    internal static ComparedBaseline? CountsFrom(WeeklyMark? last, Visit visit) =>
        last is null || IsLaterThanNow(last, visit)
            ? null
            : new(ComparedBaseline.WeeklyNote, last.At)
            {
                Folder = RecordStore.IsVisit(last.Visit) ? last.Visit : null,
            };

    private const string NoneYet = "weekly.first",
        Lost = "weekly.lost";

    /// <summary>The sentences for a note that counts from nothing.</summary>
    internal static readonly IReadOnlyList<string> CountsFromNothing = [NoneYet, Lost];

    /// <summary>Which of them this one needs. null: it counts from the last one.</summary>
    internal static string? WhyFromNothing(WeeklyMark? last, bool lost, Visit visit) =>
        CountsFrom(last, visit) is not null ? null
        : lost || last is not null ? Lost
        : NoneYet;

    private static bool IsLaterThanNow(WeeklyMark? last, Visit visit) => last?.At > visit.At;

    private static string Explanation(Tunnel t) =>
        $"{t.InFull}: {Can(t)}{(t.Id == Tunnels.Tailscale ? "" : " " + Wording.Say("weekly.tunnels.yet"))}";

    /// <summary>
    /// The tunnel programs that are here and that this note or one before it explained. We look for the line in the note
    /// itself: one that had no room was only counted, and the next note has to explain it.
    /// </summary>
    internal static IReadOnlyList<string> Explained(string note, Visit visit, WeeklyMark? last)
    {
        var before = IsLaterThanNow(last, visit) ? [] : last?.Tunnels ?? [];
        return
        [
            .. Tunnels
                .Of(visit.Reach.Tunnels)
                .Where(t => before.Contains(t.Id) || note.Contains($"\n- {Explanation(t)}\n", StringComparison.Ordinal))
                .Select(t => t.Id),
        ];
    }

    /// <summary>One line, because the full note has the rest. With the title: what is rated low is nowhere else in this note.</summary>
    private static string Opinion(Judgement judgement, List<FindingRecord> open) =>
        judgement.Chunks.All(c => !c.Judged) ? Wording.Say("weekly.opinion.none", ("why", Why(judgement)))
        : Said(judgement, open) is not { Count: > 0 } said ? Wording.Say("weekly.opinion.closed")
        : Next(judgement, said) is [var (first, _), ..]
            ? Wording.Say(
                "weekly.opinion",
                ("id", Ids([first])),
                ("title", Escape(PlainText.ShortWords(first.FindingInfo.Title, MaxReason)))
            )
        : Wording.Say("weekly.opinion.nothing");

    /// <summary>The full path only when it stays whole on its way out: a part of it may look like a secret, or make the line too long.</summary>
    private static string Close(string count, Visit visit, string? fullNote)
    {
        if (
            fullNote is not null
            && !fullNote.Contains('`')
            && PlainText.OneLine(fullNote) == fullNote
            && Wording.Say("weekly.close", ("count", count), ("path", fullNote)) is { Length: <= MaxLine } line
            && Scrubber.Scrub(line).Text == line
        )
        {
            return line;
        }

        return Wording.Say("weekly.close.short", ("count", count), ("path", $"visits/{visit.Id}/note.md"));
    }

    /// <summary>
    /// What got worse without being new, by the same comparison that the answers are held against. A change that is
    /// neither better nor worse, such as another program on a port, is in here: nobody else would say it.
    /// </summary>
    private static List<Item> Worse(IEnumerable<FindingRecord> open, IReadOnlyList<FindingRecord> then)
    {
        var before = then.Where(r => r.StatusId != FindingRecord.Gone)
            .DistinctBy(r => r.FindingInfo.Uid)
            .ToDictionary(r => r.FindingInfo.Uid);
        var worse = new List<Item>();
        foreach (var r in open.Where(r => r.StatusId != FindingRecord.Answered).InOrder())
        {
            if (!before.TryGetValue(r.FindingInfo.Uid, out var was) || r.SeverityId < was.SeverityId)
            {
                continue;
            }

            var changes = Changes
                .Between(r.FindingInfo.Analytic.Uid, LastSeen.Of(was).Facts, LastSeen.Of(r).Facts)
                .Where(c => !c.Better)
                .ToList();
            if (changes.Count > 0 || r.SeverityId > was.SeverityId)
            {
                worse.Add(
                    new Item(
                        Whole(r, changes.Count > 0 ? ThenAndNow(r, changes) : Wording.Say("weekly.more_severe")),
                        [r]
                    )
                );
            }
        }
        return worse;
    }

    /// <summary>How many items each list shows. The longest gives way first, and a list that has something keeps at least one.</summary>
    private static int[] Share(int[] counts, int room)
    {
        int[] shown = [.. counts.Select(c => Math.Min(c, MaxChanges))];
        int Lines(int i) => shown[i] + (shown[i] < counts[i] ? 1 : 0);
        while (Enumerable.Range(0, shown.Length).Sum(Lines) > room)
        {
            shown[Enumerable.Range(0, shown.Length).MaxBy(i => shown[i])]--;
        }

        return shown;
    }

    private static void List(Lines note, string key, List<Item> items, int shown, string more)
    {
        Heading(note, key);
        foreach (var item in items.Take(shown))
        {
            note.Add("- " + item.Text);
        }

        if (items.Count > shown)
        {
            note.Add("- " + Wording.Say(more, ("count", Number(items.Skip(shown).Sum(i => i.Records.Count)))));
        }
    }

    /// <summary>Without the empty line after it: the lines are counted.</summary>
    private static void Heading(Lines note, string key)
    {
        note.Add("");
        note.Add("## " + Wording.Say(key));
    }

    /// <summary>
    /// What the last weekly note had already, so that its ids and its title are enough this time. That note said at most
    /// seven things to decide: what was left out there, or was answered, the owner has not read there.
    /// </summary>
    private static HashSet<FindingRecord> AlreadySaid(
        IEnumerable<FindingRecord> same,
        WeeklyMark? last,
        IReadOnlyList<FindingRecord>? then,
        bool cannotCompare
    )
    {
        if (last is null || cannotCompare)
        {
            return [];
        }

        var tookOver = same.Where(r => Ours(r).TookOver).Select(r => r.FindingInfo.Uid).ToHashSet();
        var said = then is null
            ? null
            // That a finding took over an answer is not in its record.
            : Items(then.Where(r => IsToDecide(r) || tookOver.Contains(r.FindingInfo.Uid)))
                .Take(MaxDecisions)
                .SelectMany(i => i)
                .Select(r => r.FindingInfo.Uid)
                .ToHashSet();
        return [.. same.Where(r => said?.Contains(r.FindingInfo.Uid) ?? true)];
    }

    /// <summary>One finding with its whole sentence and what is said about it here. When a line cannot hold both, what is said here matters more.</summary>
    private static string Whole(FindingRecord r, string more)
    {
        if ($"{Ids([r])} {Sentence([r])} {more}" is { Length: < MaxLine - 2 } whole)
        {
            return whole;
        }

        var title = Escape(r.FindingInfo.Title);
        var over = $"- {Ids([r])} {title}. {more}".Length - MaxLine;
        return over <= 0
            ? $"{Ids([r])} {title}. {more}"
            : $"{Ids([r])} {Escape(PlainText.ShortWords(r.FindingInfo.Title, Math.Max(title.Length - over, ShortestTitle)))} {more}";
    }

    /// <param name="any">Whether there is anything to decide, even if it all stands in the lists above.</param>
    /// <param name="low">When there is nothing: how many are the owner's too, and rated lower than what we ask about here.</param>
    private static void Decide(
        Lines note,
        string heading,
        List<List<FindingRecord>> items,
        HashSet<FindingRecord> known,
        bool any,
        int low,
        Visit visit
    )
    {
        if (items.Count > 0)
        {
            List(
                note,
                heading,
                [
                    .. items.Select(i => new Item(
                        $"{Ids(i)}{(i.Any(r => r.StatusDetail is not null) ? $" ({Wording.Say("weekly.unchecked")})" : "")} {Sentence(i, first: i.All(known.Contains))}",
                        i
                    )),
                ],
                MaxDecisions,
                "weekly.more"
            );
        }
        else
        {
            Heading(note, heading);
            note.Add(
                any ? Wording.Say("weekly.yours.above")
                : low > 0 ? OnlyLow("weekly.yours.only_low", visit, low)
                : Nothing("yours.none", visit)
            );
        }
    }

    /// <summary>
    /// One line per blind spot. Each area gets one before any gets a second, and among those that are shown, what hides
    /// whole things comes first. What the full note says too is counted when there is no room for it.
    /// </summary>
    private static List<string> BlindSpots(
        Visit visit,
        bool cannotCompare,
        IReadOnlyList<string> explained,
        IReadOnlyList<Observation> lastTime
    )
    {
        var lines = new List<string>();
        if (cannotCompare)
        {
            lines.Add("- " + Wording.Say("weekly.blind.compare")); // nobody else says this one, so it always has its line
        }

        // It was in the last weekly note, or was counted there, and nothing about it changed.
        bool IsOld(string probe, Gap gap) =>
            gap.Standing
            && lastTime.Any(o => o.Probe == probe && o.Gaps.Any(g => (g.What, g.Why) == (gap.What, gap.Why)));
        static string Why(string? why) =>
            Escape(PlainText.ShortWords(why ?? "", MaxReason)) is var text && text.EndsWith('…') ? text : text + ".";
        var spots = OwnFiles(visit, MaxLine - 2)
            .Select(own => (Area: own.Key, Part: false, own.Text))
            .Concat(
                visit
                    .Observations.Where(Checker.CouldNotSee)
                    .Select(o =>
                        (
                            Area: o.Probe,
                            Part: false,
                            Text: Wording.Say(
                                "weekly.blind.area",
                                ("area", Escape(RuleTable.ProbeTitle(o.Probe))),
                                ("why", Why(o.Why))
                            )
                        )
                    )
            )
            .Concat(
                visit
                    .Observations.Where(o => o.Sight != Sight.Off)
                    .SelectMany(o =>
                        o.ToldGaps.Where(g => !IsOld(o.Probe, g))
                            .Select(g =>
                                (
                                    Area: o.Probe,
                                    Part: g.OnlyPart,
                                    Text: Wording.Say(
                                        o.Probe == "kube" ? "weekly.blind.cluster" : "weekly.blind.part",
                                        ("part", Begin(Escape(PlainText.ShortWords(g.What, MaxReason)))),
                                        ("why", Why(g.Why))
                                    )
                                )
                            )
                    )
            )
            .Concat(
                Tunnels
                    .Of(visit.Reach.Tunnels)
                    .Where(t => !explained.Contains(t.Id))
                    .Select(t => (Area: "tunnel " + t.Id, Part: false, Text: Explanation(t)))
            )
            .ToList();
        var shown = spots
            .GroupBy(s => s.Area)
            .SelectMany(area => area.OrderBy(s => s.Part).Select((s, turn) => (Spot: s, Turn: turn)))
            .OrderBy(s => s.Turn)
            .ThenBy(s => s.Spot.Part)
            .Select(s => s.Spot)
            .Take(MaxBlind - lines.Count)
            .ToList();
        lines.AddRange(shown.OrderBy(s => s.Part).Select(s => "- " + s.Text));
        // What an earlier weekly note explained is no news. It gets the last line, and only when there is one left.
        var left = spots.Count - shown.Count + visit.Observations.Sum(o => o.ToldGaps.Count(g => IsOld(o.Probe, g)));
        if (Tunnels.Names([.. visit.Reach.Tunnels.Where(explained.Contains)]) is { Length: > 0 } before)
        {
            if (lines.Count < MaxBlind)
            {
                lines.Add("- " + Wording.Say("weekly.tunnels.before", ("names", before)));
            }
            else
            {
                left++;
            }
        }
        if (left > 0)
        {
            lines.Add("- " + Wording.Say("weekly.more", ("count", Number(left))));
        }

        return lines.Count > 0 ? lines : [Wording.Say("blind.none")];
    }
}
