using System.Text;
using System.Text.Json;
using Checkup.Json;
using Checkup.Probes;
using Checkup.Reach;
using Checkup.Records;
using Checkup.Redact;
using Checkup.Rules;

namespace Checkup.Notes;

/// <summary>A visit as the one file that senn view prints. It reads nothing and writes nothing: everything it needs is given to it.</summary>
internal static class ViewBuilder
{
    /// <summary>What the page takes at most (portal/src/read.ts).</summary>
    internal const int MostCharacters = 2_000_000,
        MostValues = 60_000;

    /// <summary>Three quarters of it. Above that we leave findings out, but never a question, and never a part of the map or of what changed.</summary>
    internal const int MaxCharacters = 1_500_000,
        MaxValues = 45_000;

    /// <returns>null: also without any finding that can go, it is more than the page takes.</returns>
    public static ViewDocument? Build(Visit visit, IReadOnlyCollection<FindingRecord> all, AnswersNow now)
    {
        var texts = new MarkedTexts(visit, all);
        var twice = new NamedTwice(visit.Reach);
        var reach = new ViewReach(visit.Reach, visit.Observations, twice);
        var findings = new ViewFindings(visit, all, now, reach, texts, twice);
        var unasked = new ViewUnasked(visit, reach);
        var (notSeen, inPart) = Blind(visit, now, Print.WithMarks with { Text = texts.Of });
        var ofVisit = VisitOf(visit, sawEverything: notSeen.Count + inPart.Count == 0, isInPart: inPart.Count > 0);
        // A group that may miss rows says so, and then the page looks for the reason in these lists.
        if (notSeen.Count + inPart.Count == 0)
        {
            notSeen.AddRange(reach.Part.Groups.Select(g => g.CouldNotSee).OfType<Sentence>().Distinct());
        }

        ViewDocument With(IReadOnlySet<ViewFinding> left)
        {
            ViewFinding[] others = [.. findings.Others.Where(f => !left.Contains(f))];
            return new(
                Brand.ViewFormat,
                PlainText.EverySign(visit.Host),
                ofVisit,
                findings.Questions,
                others,
                unasked.Changes,
                ViewFindings.AnswersThatWeTake,
                left.Count,
                Tiles(visit, reach.Part, findings.Questions, others, unasked, left, notSeen.Count + inPart.Count, now),
                reach.Part,
                notSeen,
                inPart
            );
        }

        return Fit(With, findings.Others);
    }

    /// <summary>
    /// First those go that no number of the page stands for. Of these, and then of the others, the lowest rated go first, and
    /// among equals the last in the list.
    /// </summary>
    private static ViewDocument? Fit(
        Func<IReadOnlySet<ViewFinding>, ViewDocument> with,
        IReadOnlyList<ViewFinding> others
    )
    {
        var whole = with(new HashSet<ViewFinding>());
        if (IsWithin(whole, MaxCharacters, MaxValues))
        {
            return whole;
        }

        ViewFinding[] order =
        [
            .. others.Reverse().OrderBy(IsCounted).ThenBy(f => f.Rating), // equal ones stay as they are
        ];
        ViewDocument Without(int count) =>
            with(order.Take(count).ToHashSet<ViewFinding>(ReferenceEqualityComparer.Instance));
        var (tooFew, enough) = (0, order.Length);
        while (enough - tooFew > 1)
        {
            var middle = tooFew + (enough - tooFew) / 2;
            (tooFew, enough) = IsWithin(Without(middle), MaxCharacters, MaxValues)
                ? (tooFew, middle)
                : (middle, enough);
        }

        var fitting = Without(enough);
        return IsWithin(fitting, MostCharacters, MostValues) ? fitting : null;
    }

    private static bool IsWithin(ViewDocument view, int characters, int values)
    {
        var json = ViewJson.Of(view, ViewJson.Compact.ViewDocument);
        return json.Length <= characters && ValuesIn(json) <= values;
    }

    /// <summary>
    /// Texts, numbers, true, false, null, lists and objects, as the page counts them (limits in portal/src/read.ts): an object
    /// with only one text in it, as a name in a sentence is, counts as that text.
    /// </summary>
    internal static int ValuesIn(string json)
    {
        var count = 0;
        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(json));
        while (reader.Read())
        {
            count +=
                reader.TokenType is JsonTokenType.EndArray or JsonTokenType.EndObject or JsonTokenType.PropertyName
                || reader.TokenType == JsonTokenType.StartObject && HasOnlyOneText(reader)
                    ? 0
                    : 1;
        }

        return count;
    }

    /// <param name="ahead">A copy, so the one that counts stays where it is.</param>
    private static bool HasOnlyOneText(Utf8JsonReader ahead) =>
        ahead.Read()
        && ahead.TokenType == JsonTokenType.PropertyName
        && ahead.Read()
        && ahead.TokenType == JsonTokenType.String
        && ahead.Read()
        && ahead.TokenType == JsonTokenType.EndObject;

    // ---- the visit ----

    /// <summary>
    /// How much we looked at, and in one sentence whether something is missing. What we saw in numbers stands in the note.
    /// How many areas we could not see stands here in the words of the note: whoever reads only this must not take "nearly
    /// nothing read" for "all is well".
    /// </summary>
    private static ViewVisit VisitOf(Visit visit, bool sawEverything, bool isInPart)
    {
        var areas = visit.Observations.Count(o => o.Sight is Sight.Seen or Sight.Stale);
        var looked =
            areas == 1
                ? Wording.Say("opening.looked.one")
                : Wording.Say("opening.looked", ("areas", NoteRenderer.Number(areas)));
        var blind = visit.Observations.Count(Checker.CouldNotSee);
        string[] missing =
            blind > 0 ? [Wording.Say("opening.blind", ("count", NoteRenderer.Number(blind)))]
            : sawEverything ? [Wording.Say("view.visit.every_area")]
            : [];
        return new(
            ViewFindings.At(visit.At),
            Sentence.Plain(string.Join(" ", [looked, .. missing])),
            isInPart ? Sentence.Plain(Wording.Say(blind > 0 ? "view.visit.partly.rest" : "view.visit.partly")) : null,
            visit.ComparedWith is { } with ? new(with.Kind, ViewFindings.At(with.At)) : null
        );
    }

    private static bool IsPartly(Observation o) => o.Sight == Sight.Seen && o.ToldGaps.Any();

    /// <summary>
    /// What we could not do with our own files: at the visit, as the note has it, and now, because the view reads some of
    /// them again. A file that was broken then and still is counts once.
    /// </summary>
    private static IEnumerable<string> OwnFiles(Visit visit, AnswersNow now, Print print)
    {
        var both = visit with
        {
            DamagedRecords = Math.Max(visit.DamagedRecords, now.BrokenRecords),
            DamagedReplies = Math.Max(visit.DamagedReplies, now.Broken.Count),
        };
        return NoteRenderer
            .OwnFiles(both, print: print)
            .Select(own => own.Text)
            .Concat(
                new[] { ("view.blind.past", now.BrokenPast.Count), ("view.blind.same_name", visit.FellTogether) }
                    .Where(own => own.Item2 > 0)
                    .Select(own => Wording.Say(own.Item1, ("count", NoteRenderer.Number(own.Item2))))
            );
    }

    /// <summary>The section "What we could not see" of the note, and apart from it what we saw only in part.</summary>
    private static (List<Sentence> NotSeen, List<Sentence> InPart) Blind(Visit visit, AnswersNow now, Print print) =>
        (
            [
                .. visit
                    .Observations.Where(Checker.CouldNotSee)
                    .SelectMany(o =>
                        o.ToldGaps.Select(g => NoteRenderer.OfGap(g, print)).Prepend(NoteRenderer.OfArea(o, print))
                    )
                    .Concat(OwnFiles(visit, now, print))
                    .Select(Sentence.Read),
            ],
            [
                .. visit
                    .Observations.Where(IsPartly)
                    .SelectMany(o => o.ToldGaps.Select(g => NoteRenderer.OfGap(g, print)))
                    .Concat(NoteRenderer.OfTunnels(visit))
                    .Select(Sentence.Read),
            ]
        );

    // ---- the numbers ----

    /// <summary>It stands behind one of the numbers, so it is the last to go.</summary>
    private static bool IsCounted(ViewFinding f) => f.IsAnswered || f.HasChanged || IsOfHoles(f);

    private static bool IsOfHoles(ViewFinding f) => Order.IsOfImage(f.Rule) && f.Since != ViewFinding.Gone;

    private static IReadOnlyList<ViewTile> Tiles(
        Visit visit,
        ViewReachPart reach,
        IReadOnlyList<ViewFinding> questions,
        IReadOnlyList<ViewFinding> others,
        ViewUnasked unasked,
        IReadOnlySet<ViewFinding> left,
        int notSeen,
        AnswersNow now
    )
    {
        ViewFinding[] all = [.. questions, .. others];
        var changed = all.Where(f => f.HasChanged).ToList();
        // One that we saw with an old list is not one that we did not look at.
        var missesAnArea = visit.Observations.Any(IsNotSeen);
        var images = new ViewImages(visit.Observations);
        // The page counts on it: when a row says that there may be more, the tile says so too.
        var aRowHasDoubt = reach.Groups.SelectMany(g => g.Rows).Any(r => r.HolesNotChecked is not null);
        return
        [
            Of(ViewTile.OpenQuestions, _ => false, questions, [InDoubt("view.tile.questions", visit)], missesAnArea),
            Of(
                ViewTile.Holes,
                IsOfHoles,
                [.. all.Where(IsOfHoles)],
                [images.NotSeen ?? (aRowHasDoubt ? Wording.Say("view.tile.holes") : null)],
                !images.HasOne
            ),
            new(ViewTile.NotSeen, [], 0, null) { Count = notSeen },
            Of(ViewTile.Answered, f => f.IsAnswered, [.. all.Where(f => f.IsAnswered)], [], false),
            SinceLastVisit(),
        ];

        ViewTile SinceLastVisit()
        {
            // With nothing to compare with there is nothing to count, and a 0 would say that nothing changed.
            if (visit.ComparedWith is null)
            {
                return new(
                    ViewTile.SinceLastVisit,
                    [],
                    0,
                    visit.ComparedWithNothing is { } why ? Sentence.Plain(Wording.Pieces(why).First()) : null
                );
            }

            var tile = Of(
                ViewTile.SinceLastVisit,
                f => f.HasChanged,
                changed,
                [
                    InDoubt("view.tile.since", visit),
                    // After a weekly note what is gone stands in our records, and nowhere in the files of the visit.
                    visit.DamagedRecords > 0
                    || now.BrokenRecords > 0 && visit.ComparedWith.Kind == ComparedBaseline.WeeklyNote
                        ? Wording.Say("view.tile.since.records")
                        : null,
                    .. unasked.Doubts,
                ],
                missesAnArea
            );
            return tile with
            {
                Count = null,
                New = tile.Count is null ? null : changed.Count(f => f.Since == ViewFinding.New),
                Gone = tile.Count is null ? null : changed.Count(f => f.Since == ViewFinding.Gone),
                WithoutQuestion = unasked.Count,
            };
        }

        // A finding that did not fit is in no number, so the tile that would count it says that there are more.
        // When we found nothing and did not look at all where it could be, there is no number: not even 0 is true.
        ViewTile Of(
            string key,
            Func<ViewFinding, bool> counts,
            IReadOnlyList<ViewFinding> its,
            IReadOnlyList<string?> blind,
            bool didNotLook
        )
        {
            var someLeft = left.Any(counts);
            string[] doubts =
            [
                .. blind.OfType<string>(),
                .. someLeft ? [Wording.Say("view.tile.left_out")] : (string[])[],
            ];
            return new(
                key,
                [.. its.Select(f => f.Id)],
                its.Count(f => f.NotChecked is not null),
                doubts.Length == 0 ? null : Sentence.Plain(string.Join(" ", doubts))
            )
            {
                Count = didNotLook && its.Count == 0 && !someLeft && doubts.Length > 0 ? null : its.Count,
            };
        }
    }

    /// <summary>An area that we did not see at all. One that we saw with an old list is not one of them.</summary>
    internal static bool IsNotSeen(Observation o) => Checker.CouldNotSee(o) && o.Sight != Sight.Stale;

    /// <summary>
    /// The sentence of a number that may be too low: one when we did not see an area at all, another when we only miss
    /// parts, and one for a tunnel, because a port that it passes on would be a question. null: we saw all of it.
    /// </summary>
    private static string? InDoubt(string key, Visit visit) =>
        visit.Observations.Any(IsNotSeen) ? Wording.Say(key)
        : !NoteRenderer.SawAll(visit) ? Wording.Say(key + ".part")
        : visit.Reach.Tunnels is { Count: > 0 } tunnels
            ? Wording.Say(key + ".tunnel", ("names", Tunnels.Names(tunnels)))
        : null;
}
