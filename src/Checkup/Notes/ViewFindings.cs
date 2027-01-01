using System.Globalization;
using System.Text.RegularExpressions;
using Checkup.Answers;
using Checkup.Json;
using Checkup.Judge;
using Checkup.Reach;
using Checkup.Records;
using Checkup.Redact;
using Checkup.Rules;

namespace Checkup.Notes;

/// <summary>What the owner did since the visit, as it is in the data folder now.</summary>
/// <param name="Replies">The answers that stand, by the id of the finding.</param>
/// <param name="PutAway">Those that were taken back or replaced, with the time of that in ms.</param>
internal sealed record AnswersNow(
    IReadOnlyDictionary<string, Reply> Replies,
    IReadOnlyList<(long At, Reply Reply)> PutAway
)
{
    /// <summary>The files of answers that nobody can read now, by the id of the finding, with the time of their last change.</summary>
    public IReadOnlyDictionary<string, DateTimeOffset> Broken { get; init; } = new Dictionary<string, DateTimeOffset>();

    /// <summary>The same of those that were put away, with the time of that when the name of the file says it.</summary>
    public IReadOnlyList<(long? At, string Uid)> BrokenPast { get; init; } = [];

    /// <summary>How many of our records nobody can read now.</summary>
    public int BrokenRecords { get; init; }
}

/// <summary>
/// The findings of a visit for the view. The note gathers those of one rule in a line and lists seven. Here each has all of
/// its sentences and its own answer. Only the containers of one image stay together, because one new image is all they need.
/// The sentences are those of the note: both come from the same functions.
/// </summary>
internal sealed partial class ViewFindings
{
    private readonly Visit _visit;
    private readonly ViewReach _reach;
    private readonly AnswersNow _now;
    private readonly Print _print;
    private readonly MarkedTexts _texts;
    private readonly NamedTwice _twice;
    private readonly Func<FindingRecord, IEnumerable<(string Kept, string Marked)>> _ways;
    private readonly ILookup<string, FindingRecord> _called;
    private readonly (PortList Ports, string Devices, bool AreSeveral)? _ofDevices;
    private readonly List<FindingRecord> _open;
    private readonly List<FindingRecord> _gone;
    private readonly long _since;

    /// <param name="all">The records of the data folder. Only a weekly note needs more of them than the visit has.</param>
    public ViewFindings(
        Visit visit,
        IReadOnlyCollection<FindingRecord> all,
        AnswersNow now,
        ViewReach reach,
        MarkedTexts texts,
        NamedTwice twice
    )
    {
        (_visit, _now, _reach, _texts, _twice) = (visit, now, reach, texts, twice);
        _ways = WaysWithKinds(visit.Reach, twice);
        _print = Print.WithMarks with { Text = texts.Of, Twice = twice };
        _open = [.. visit.Records.Where(r => r.StatusId != FindingRecord.Gone)];
        var isWeekly = visit.ComparedWith?.Kind == ComparedBaseline.WeeklyNote;
        _since = visit.ComparedWith?.At.ToUnixTimeMilliseconds() ?? long.MaxValue;
        var over = (isWeekly ? all.Where(r => r.Time > _since) : visit.Records)
            .Where(r => r.StatusId == FindingRecord.Gone)
            .InOrder()
            .ToList();
        // One whose port is still open is not gone: the finding that has the port now says what it was called.
        _gone = visit.ComparedWith is null ? [] : [.. over.Where(r => NoteRenderer.Ours(r).IsClosed)];
        _called = SamePort.WhoBecame(over);
        _ofDevices = RuleTable.SomeOfDevices(visit.Observations);
        Questions = InItems(NoteRenderer.IsToDecide, "");
        var asked = Questions.SelectMany(q => q.Each?.Select(p => p.Id) ?? [q.Id]).ToHashSet();
        Others =
        [
            .. InItems(r => !asked.Contains(r.FindingInfo.Uid), "/more").Where(f => !IsSaidElsewhere(f)),
            .. _gone.Select(Gone),
        ];
    }

    /// <summary>
    /// What we could not see has its own list and its own number. As a finding it stands here only when another number leads
    /// to it. Else the page would say it a third time.
    /// </summary>
    private static bool IsSaidElsewhere(ViewFinding f) =>
        f.Kind == CheckupJson.KindText(Kind.CouldNotSee) && f is { IsAnswered: false, HasChanged: false };

    /// <summary>What the owner has to decide, in the order of the note.</summary>
    public IReadOnlyList<ViewFinding> Questions { get; }

    /// <summary>
    /// All the others, in the same order, and last those that are gone. The page does not sort: it takes the order of the
    /// file for those that no number stands for.
    /// </summary>
    public IReadOnlyList<ViewFinding> Others { get; }

    /// <param name="ending">So that no item has parts in both lists.</param>
    private List<ViewFinding> InItems(Func<FindingRecord, bool> isIn, string ending)
    {
        var findings = new List<ViewFinding>();
        var ofImage = _open.Where(Order.IsOfImage).ToLookup(Order.ImageOf);
        foreach (var item in Order.PerImage(NoteRenderer.Items(_open.Where(isIn))))
        {
            // A container that has its answer already still runs the same image.
            List<List<FindingRecord>> groups = Order.IsOfImage(item[0])
                ? [.. item.Select(Order.ImageOf).Distinct().Select(image => ofImage[image].InOrder().ToList())]
                : [.. item.Select(r => new List<FindingRecord> { r })];
            var key = groups.Count == 1 ? null : NoteRenderer.Key(item[0])["rule.".Length..] + ending;
            findings.AddRange(groups.Select(g => Of(g) with { Item = key }));
        }

        return findings;
    }

    /// <summary>
    /// The sentences of a record that name another thing of the cluster, as the record has them and as the view writes them.
    /// Two of them can read the same in the record and be about two things, so each is looked for by its own finding.
    /// </summary>
    private static Func<FindingRecord, IEnumerable<(string Kept, string Marked)>> WaysWithKinds(
        ReachMap map,
        NamedTwice twice
    )
    {
        if (twice.IsNone)
        {
            return _ => [];
        }

        var (kept, marked) = (
            ReachFacts.WithMarks(map),
            ReachFacts.WithMarks(map, Print.WithMarks with { Twice = twice })
        );
        return r => kept(r).Select(way => Scrubber.Short(Marks.Plain(way))).Zip(marked(r));
    }

    /// <summary>How the sentences about this finding are written.</summary>
    private Print PrintOf(FindingRecord r)
    {
        if (_twice.IsNone)
        {
            return _print;
        }

        var ways = _ways(r).ToList();
        return _print with
        {
            Text = text =>
                text == r.FindingInfo.Title
                    ? _twice.InTitle(_texts.Of(text), r)
                    : ways.FirstOrDefault(w => w.Kept == text).Marked ?? _texts.Of(text),
        };
    }

    /// <param name="same">One finding, or those of one image, the worst first.</param>
    private ViewFinding Of(List<FindingRecord> same)
    {
        var first = same[0];
        var (earlier, more) = EarlierOf(same);
        var isOfImage = Order.IsOfImage(first);
        var todo = string.Join(" ", RuleTable.Advices([.. same.Select(r => r.Remediation?.Desc)]));
        // Those of one image are containers of Docker, and none of them has a name twice.
        var print = PrintOf(first);
        var says = SaysOf(same, print);
        says[0] = WithoutAdvice(says[0], todo);
        var finding = Start(first, [.. says, .. more], [.. NoteRenderer.Unchecked(same, print)]) with
        {
            WhyHere =
                NoteRenderer.Ours(first).Kind == Kind.CouldNotSee
                    ? null
                    : Sentence.Read(string.Join(" ", NoteRenderer.Why(same, print, alone: true))),
            Severity = JudgePrompt.Severities[first.SeverityId - 1],
            Reach = ReachOf(first),
            WhatToDo = todo == "" ? null : todo,
            Since = _visit.ComparedWith is not null && same.Any(IsNew) ? ViewFinding.New : null,
            EarlierAnswer = earlier,
        };
        return isOfImage
            ? finding with
            {
                Each =
                [
                    .. same.Select(r => new ViewPart(
                        r.FindingInfo.Uid,
                        PlainText.EverySign(r.Resources[0].Name),
                        _reach.RowsOf(r)
                    )
                    {
                        Until = UntilOf(r),
                        Answer = AnswerOf(r),
                        Later = LaterOf(r),
                    }),
                ],
            }
            : finding with
            {
                Rows = _reach.RowsOf(first),
                Until = UntilOf(first),
                Answer = AnswerOf(first),
                Later = LaterOf(first),
            };
    }

    /// <summary>
    /// The lists of the note have titles alone, so a title can end with "If you use WireGuard, leave it as it is." Here what
    /// to do stands beside it and says that already.
    /// </summary>
    private static string WithoutAdvice(string title, string todo) =>
        LeaveIt().Match(title) is { Success: true } it && todo.Contains(it.Groups["use"].Value)
            ? title[..it.Index]
            : title;

    /// <summary>Only our own words: no mark of a name is in it.</summary>
    [GeneratedRegex(@"(?<=\.) (?<use>If you use [^.\uE000-\uE003]+), leave it as it is\.$", RegexOptions.None, 250)]
    private static partial Regex LeaveIt();

    private static ViewFinding Start(FindingRecord r, List<string> says, List<string> notChecked) =>
        new(
            r.FindingInfo.Uid,
            r.FindingInfo.Analytic.Uid,
            CheckupJson.KindText(NoteRenderer.Ours(r).Kind),
            NoteRenderer.Ours(r).Decision.Owner,
            [.. says.Select(s => s.Trim()).Where(s => s != "").Select(Sentence.Read)],
            notChecked.Count == 0 ? null : Sentence.Read(string.Join(" ", notChecked))
        )
        {
            Rating = r.SeverityId,
        };

    /// <summary>What the last note said about it, and the answer it had.</summary>
    private ViewFinding Gone(FindingRecord r) =>
        Start(
            r,
            [
                NoteRenderer.Ended(NoteRenderer.GoneOf(r, PrintOf(r))),
                .. NoteRenderer.AnswerTo(r, _visit, _print) is { } answer ? [answer] : (string[])[],
            ],
            []
        ) with
        {
            Since = ViewFinding.Gone,
            Each = Order.IsOfImage(r) ? [new(r.FindingInfo.Uid, PlainText.EverySign(r.Resources[0].Name), [])] : null,
        };

    private bool IsNew(FindingRecord r) =>
        _visit.ComparedWith?.Kind == ComparedBaseline.WeeklyNote
            ? r.FindingInfo.FirstSeenTime > _since
            : r.StatusId == FindingRecord.New;

    private List<string> SaysOf(List<FindingRecord> same, Print print)
    {
        var said = NoteRenderer
            .Sentences(same, more: false, critical: same.Any(NoteRenderer.HasCritical), print: print)
            .ToList();
        // The note says "the program" of one container and "such a program" of several. The page gathers the same sentences,
        // so here one way to say it is enough.
        if (same is [var one] && Order.IsOfImage(one) && NoteRenderer.HasCritical(one))
        {
            said = [said[0], .. Wording.Pieces($"rule.{one.FindingInfo.Analytic.Uid}.critical.means")];
        }
        else if (same[0].FindingInfo.Analytic.Uid == RuleTable.AsRoot)
        {
            said[^1] = Wording.Say($"view.rule.{RuleTable.AsRoot}.means");
        }

        if (
            _ofDevices is var (ports, devices, areSeveral)
            && same.Any(r => NoteRenderer.IsToDecide(r) && NoteRenderer.HasOneOf(r, ports))
        )
        {
            said.Add(NoteRenderer.OfDevices(ports, devices, areSeveral, _print));
        }

        foreach (var r in same)
        {
            var saw = NoteRenderer.LastSaw(r, ofSeveral: same.Count > 1, _print).ToList();
            if (Standings.Of(r) == Standing.NotAnswered)
            {
                said.AddRange(saw);
            }
            else if (NoteRenderer.Ours(r).Answer is { Holds: true } answer)
            {
                List<string> since =
                [
                    .. !answer.ProgramUnseen ? []
                    : saw.Count > 0 ? saw
                    : [Wording.Say("told.unseen")],
                    .. answer.PortsThen is { } then
                        ? [Wording.Say("told.ports", ("ports", _print.Ours(then)))]
                        : (string[])[],
                ];
                said.AddRange(since.Count > 0 ? [.. since, Wording.Say("told.still")] : []);
            }

            said.AddRange(
                _called[r.FindingInfo.Uid]
                    .Select(old => NoteRenderer.SaidBefore(old, r, ofSeveral: same.Count > 1, _print))
            );
        }

        return said;
    }

    private ViewFindingReach? ReachOf(FindingRecord r)
    {
        if (!ReachFacts.Asks(r))
        {
            return null;
        }

        var rows = _reach.RowsOf(r);
        var zone = _reach.GroupOf(ReachFacts.ZoneOf(r), rows);
        return new(
            ViewReach.KeyOf(zone),
            ReachFacts.Of(r).GetValueOrDefault(ReachFacts.RestsOn) is { Length: > 0 } rests
                ? [Sentence.Read(NoteRenderer.Ended(NoteRenderer.Begin(PrintOf(r).Text(rests))))]
                : [],
            _reach.NotReadOf(zone, rows)
        );
    }

    // ---- answers ----

    /// <summary>What still brings it back once it has an answer, in the words of the answer command.</summary>
    private static Sentence UntilOf(FindingRecord r) =>
        Sentence.Plain(
            Changes.Ahead(r) is { Count: > 0 } ahead
                ? Wording.Say("answer.asks_again", ("when", string.Join(", or ", ahead)))
                : Wording.Say("answer.never_again")
        );

    private static ViewAnswer? AnswerOf(FindingRecord r) =>
        NoteRenderer.Ours(r).Answer is { Holds: true } answer
            ? new(Says(answer.Value), Why(answer.Why), At(answer.At))
            : null;

    /// <summary>An answer that came or went after the visit. This visit does not count it, and the next one will.</summary>
    private ViewLater? LaterOf(FindingRecord r)
    {
        var (uid, then) = (r.FindingInfo.Uid, NoteRenderer.Ours(r).Answer);
        if (_now.Replies.TryGetValue(uid, out var reply))
        {
            return reply.At > (then?.At ?? _visit.At)
                ? new(At(reply.At), new(Says(reply.Value), Why(reply.Why), At(reply.At)))
                : null;
        }

        if (then is not { Holds: true })
        {
            return null;
        }

        // An answer that nobody can read does not count, and the next visit asks again. So it must not look as if it held.
        if (_now.Broken.TryGetValue(uid, out var changed))
        {
            return new(At(changed > _visit.At ? changed : _visit.At), null);
        }

        // Without the file that was put away we do not know that somebody took it back. Its name is enough.
        return
            _now
                .PutAway.Select(p => ((long?)p.At, p.Reply.Uid))
                .Concat(_now.BrokenPast)
                .Where(p => p.Item2 == uid && p.Item1 >= _visit.At.ToUnixTimeMilliseconds())
                .Select(p => FindingRecord.TimeOf(p.Item1!.Value))
                .Max()
                is { } away
            ? new(At(away), null)
            : null;
    }

    /// <summary>
    /// The answers that were given to something else, because of which we ask again. The file has room for one. What the
    /// others were stands with the sentences.
    /// </summary>
    private (ViewEarlierAnswer? First, IReadOnlyList<string> More) EarlierOf(List<FindingRecord> same)
    {
        ViewEarlierAnswer? first = null;
        var more = new List<string>();
        foreach (var r in same)
        {
            if (NoteRenderer.Ours(r).Answer is { Holds: false } answer)
            {
                List<string> changed =
                [
                    .. NoteRenderer.Again(r, _print),
                    .. NoteRenderer.ThenAndNowPieces(r, answer.Changes, _print),
                ];
                if (first is null)
                {
                    first = Earlier(answer.Value, answer.Why, answer.At, changed, ThingBefore(answer.Changes));
                }
                else
                {
                    more.AddRange(changed);
                }
            }

            var holds = Standings.Of(r) == Standing.Holds;
            foreach (var reply in _visit.Moved.GetValueOrDefault(r.FindingInfo.Uid, []))
            {
                if (first is null && !holds)
                {
                    first = Earlier(
                        reply.Value,
                        reply.Why,
                        reply.At,
                        NoteRenderer.MovedFrom(reply with { Why = null }, r, _print),
                        ThingBefore(reply, r)
                    );
                }
                else
                {
                    more.AddRange(NoteRenderer.MovedFrom(reply, r, _print));
                }
            }
        }

        return (first, more);
    }

    private ViewEarlierAnswer Earlier(
        ReplyValue value,
        string? why,
        DateTimeOffset at,
        IEnumerable<string> changed,
        string? then
    ) =>
        new(
            Says(value),
            Why(why),
            At(at),
            Sentence.Read(string.Join(" ", changed)),
            then is null ? null : _reach.IdOf(then)
        );

    /// <summary>What was there, when we know both that and what is there now.</summary>
    private static string? ThingBefore(IReadOnlyList<Change> changes) =>
        changes.FirstOrDefault(c => c.Fact is "process" or "image_name") switch
        {
            { Fact: "process" } c when MarkedTexts.IsProgram(c.Then) && MarkedTexts.IsProgram(c.Now) => "process:"
                + c.Then,
            { Fact: "image_name", Then.Length: > 0 } c => "image:" + c.Then,
            _ => null,
        };

    private static string? ThingBefore(Reply reply, FindingRecord now)
    {
        var (then, facts) = (reply.Seen.Facts, ReachFacts.Of(now));
        var (was, isNow) = (then.GetValueOrDefault("process", ""), facts.GetValueOrDefault("process", ""));
        return
            then.GetValueOrDefault("addresses") == facts.GetValueOrDefault("addresses")
            && was != isNow
            && MarkedTexts.IsProgram(was)
            && MarkedTexts.IsProgram(isNow)
            ? "process:" + was
            : null;
    }

    /// <summary>The second one is called "wrong" on the command line, and means that what we say is not true.</summary>
    private static string Says(ReplyValue value) => value == ReplyValue.Intended ? "intended" : "not_true";

    /// <summary>All that this version takes.</summary>
    public static IReadOnlyList<string> AnswersThatWeTake => [Says(ReplyValue.Intended), Says(ReplyValue.Wrong)];

    private static string? Why(string? why) => string.IsNullOrWhiteSpace(why) ? null : why;

    internal static string At(DateTimeOffset at) =>
        at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
}
