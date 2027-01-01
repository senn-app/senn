using System.Globalization;
using System.Text;
using Checkup.Answers;
using Checkup.Reach;
using Checkup.Records;
using Checkup.Redact;

namespace Checkup.Rules;

/// <summary>
/// Which facts of a finding count for the owner's answer. When one of them changes, the answer was given to something
/// else, and we ask again. A rule on which nothing counts says why.
/// </summary>
public sealed record Counting(IReadOnlyList<Counted> Facts, string? NothingBecause)
{
    private const int LongestFact = 200;

    /// <summary>The most severe that a finding of this rule can get while it stays the same finding. 0: it stays as severe as it is.</summary>
    public int Worst { get; init; }

    public static Counting On(params Counted[] facts) => new(facts, null);

    public static Counting Nothing(string because) => new([], because);

    /// <summary>
    /// A list that counts is kept whole: what does not fit into one fact goes on in the next, "host_ports_2". Cut at its
    /// end, nobody could tell later whether something came to it.
    /// </summary>
    internal IEnumerable<(string Name, string Value)> InParts(string name, string value)
    {
        return Facts.Any(f => f.Fact == name && f.GoesOnInParts || f.OverWhenNoneIsIn == name)
            ? Parts(name, value)
            : [(name, value)];
    }

    internal static IEnumerable<(string Name, string Value)> Parts(string name, string value)
    {
        if (value.Length <= LongestFact)
        {
            return [(name, value)];
        }

        var parts = new List<string>();
        foreach (var item in value.Split(Counted.Between).Select(i => Scrubber.Short(i, LongestFact)))
        {
            if (parts.Count > 0 && parts[^1].Length + Counted.Between.Length + item.Length <= LongestFact)
            {
                parts[^1] += Counted.Between + item;
            }
            else
            {
                parts.Add(item);
            }
        }
        return parts.Select((p, i) => (i == 0 ? name : Counted.Part(name, i + 1), p));
    }
}

/// <summary>
/// One fact that counts. Without steps every change counts, and for a list only what came to it. With steps only a move
/// into a worse one does. When says it to the owner: "We ask again if ...".
/// </summary>
public sealed record Counted(string Fact, string When)
{
    internal const string Between = ", ";

    /// <summary>The first number of each worse step.</summary>
    public IReadOnlyList<int>? Steps { get; init; }

    /// <summary>Less is worse, as with days that are left.</summary>
    public bool Down { get; init; }

    /// <summary>Several values with ", " between them. Their order says nothing.</summary>
    public bool Several { get; init; }

    /// <summary>Several addresses. There are many ways to write "every network", and all are the same.</summary>
    public bool Addresses { get; init; }

    /// <summary>
    /// What we say when nobody knew it. An answer was then given without it, so it asks again once when we know it. null:
    /// knowing it now and not then is no change.
    /// </summary>
    public (string Then, string When)? NotKnown { get; init; }

    /// <summary>Of a list only how many there are counts, and only more of them. Which ones they are does not.</summary>
    public bool OnlyMore { get; init; }

    internal bool IsList => Several || Addresses;

    /// <summary>What does not fit into one fact stands in the next one.</summary>
    internal bool GoesOnInParts => IsList || OnlyMore;

    /// <summary>
    /// The fact that is there when we could see all, and there is none. An empty value alone only says that we saw none.
    /// And what we call it: that it came to this, and that it is no more, are changes like any other.
    /// </summary>
    public (string Fact, string Name)? Nobody { get; init; }

    /// <summary>
    /// The fact with the list of what is there now. The value is a list of names, and what counts is only that none of them
    /// is in that one any more. Something new asks nothing. null: this fact is held against itself.
    /// </summary>
    public string? OverWhenNoneIsIn { get; init; }

    /// <summary>When that fact changed for the worse, this one says no more. null: it always says something.</summary>
    public string? NotWith { get; init; }

    /// <summary>No other value is better than this one, so a change to it is not for the worse. For a list: it is empty.</summary>
    public string? Mildest { get; init; }

    /// <summary>From this value the mildest one is no better: the two are different troubles.</summary>
    public string? Apart { get; init; }

    /// <summary>From this value the mildest one also shows up by chance, while nothing changed. Then it is no change.</summary>
    public string? Flickers { get; init; }

    /// <summary>How the value reads in a sentence.</summary>
    public Func<string, string> Say { get; init; } = v => v;

    /// <summary>When, with only the steps that are still ahead: "50 or 200".</summary>
    public Func<string, string>? Reaches { get; init; }

    /// <summary>When, for the state the finding is in. null: nothing about this fact can bring it back.</summary>
    public Func<IReadOnlyDictionary<string, string>, string?>? Ahead { get; init; }

    internal static string Part(string fact, int number) => $"{fact}_{number.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>"port_2" of "port".</summary>
    internal static bool IsPartOf(string fact, string name) =>
        name.StartsWith(fact + "_", StringComparison.Ordinal) && name[(fact.Length + 1)..].All(char.IsAsciiDigit);

    /// <summary>A fact with all its parts. null: it is not there.</summary>
    internal static string? Whole(string fact, IReadOnlyDictionary<string, string> facts)
    {
        if (!facts.TryGetValue(fact, out var whole))
        {
            return null;
        }

        var text = new StringBuilder(whole);
        for (var i = 2; facts.TryGetValue(Part(fact, i), out var more); i++)
        {
            text.Append(Between).Append(more);
        }

        return text.ToString();
    }

    internal static string Or(IReadOnlyList<int> steps) =>
        steps.Count == 1 ? $"{steps[0]}" : $"{string.Join(Between, steps.SkipLast(1))} or {steps[^1]}";
}

/// <summary>A counting fact that is not what it was, in words for the owner. Rose: into a worse step.</summary>
public sealed record Change(string Fact, string Then, string Now, bool Rose, bool Better);

/// <summary>The one comparison of then and now, for the answers and for the weekly note.</summary>
public static class Changes
{
    private const string Everywhere = "*";

    /// <summary>A list longer than this is said by its count and by what is new in it, or then and now could read the same.</summary>
    private const int LongList = 90;

    /// <summary>
    /// A fact that nobody knew then, or nobody knows now, is no change: going blind is not the world changing. For a few
    /// facts it is one to know them now, because the answer was given without them.
    /// </summary>
    public static IReadOnlyList<Change> Between(
        string ruleId,
        IReadOnlyDictionary<string, string> then,
        IReadOnlyDictionary<string, string> now
    )
    {
        var changes = new List<Change>();
        foreach (var fact in RuleTable.All.Single(r => r.Id == ruleId).Counts.Facts)
        {
            if (fact.OverWhenNoneIsIn is not null)
            {
                if (Over(fact, then, now) is { } over)
                {
                    changes.Add(over);
                }

                continue;
            }

            if (
                Whole(fact, then) is { } was
                && Whole(fact, now) is { } isNow
                && (fact.Steps is null ? Changed(fact, was, isNow, then) : Rose(fact, was, isNow)) is { } change
                && !changes.Any(c => c.Fact == fact.NotWith && !c.Better)
            )
            {
                changes.Add(change);
            }
        }
        return changes;
    }

    /// <summary>
    /// What stood behind the answer is not there any more. Only as long as no program has the port: a program is another
    /// change. What we could not read is not gone, and what an earlier visit saw of it still counts.
    /// </summary>
    private static Change? Over(
        Counted fact,
        IReadOnlyDictionary<string, string> then,
        IReadOnlyDictionary<string, string> now
    )
    {
        var list = fact.OverWhenNoneIsIn!;
        if (
            Counted.Whole(fact.Fact, then) is not { Length: > 0 } names
            || now.GetValueOrDefault("process") is { Length: > 0 }
            || (Counted.Whole(list, now) ?? Counted.Whole(LastSeen.Before(list), now)) is not { } there
            || names.Split(Counted.Between).Intersect(there.Split(Counted.Between)).Any()
        )
        {
            return null;
        }

        var (isOne, isOld) = (!names.Contains(Counted.Between), !now.ContainsKey(list));
        return new Change(
            fact.Fact,
            fact.Say(names),
            (isOne, isOld) switch
            {
                (true, false) => "it is not up any more",
                (true, true) => "it was not up any more when we last could look",
                (false, false) => "none of them is up any more",
                (false, true) => "none of them was up any more when we last could look",
            },
            Rose: false,
            Better: false
        );
    }

    /// <summary>What can still bring an answered finding back, from the state it is in. Between must agree with it.</summary>
    public static IReadOnlyList<string> Ahead(FindingRecord record)
    {
        var counts = RuleTable.All.Single(r => r.Id == record.FindingInfo.Analytic.Uid).Counts;
        var now = LastSeen.Of(record);
        return
        [
            .. (IEnumerable<string>)(now.SeverityId < counts.Worst ? ["it gets more severe"] : []),
            .. counts.Facts.Select(f => Ahead(f, now.Facts)).OfType<string>(),
        ];
    }

    private static string? Ahead(Counted fact, IReadOnlyDictionary<string, string> now)
    {
        if (fact.OverWhenNoneIsIn is not null)
        {
            return now.GetValueOrDefault(fact.Fact) is { Length: > 0 } ? fact.When : null;
        }

        if (Whole(fact, now) is not { } value)
        {
            return null;
        }

        if (fact.Steps is { } steps)
        {
            if (Step(fact, value) is not { } step)
            {
                return null;
            }

            int[] left = [.. fact.Down ? steps.SkipLast(step) : steps.Skip(step)];
            return left.Length == 0 ? null
                : left.Length == steps.Count ? fact.When
                : fact.Reaches!(Counted.Or(left));
        }
        var values = Values(fact, value).Values;
        return fact.Nobody is var (_, none)
            && (value == none || values.Count == 0 && now.ContainsKey(RuleTable.ByKernel))
                ? "a program listens there"
            : values.Count == 0 && fact.NotKnown is { } notKnown ? notKnown.When
            : values.Count == 0 || values.Contains(Everywhere) ? null
            : fact.NotKnown is not null && LastSeen.IsOther(value) ? fact.NotKnown?.When
            : fact.Ahead is { } ahead ? ahead(now)
            : fact.When;
    }

    /// <summary>A fact with all its parts. That there is none, when we could see that, is a value too.</summary>
    private static string? Whole(Counted fact, IReadOnlyDictionary<string, string> facts)
    {
        var whole = fact.GoesOnInParts ? Counted.Whole(fact.Fact, facts) : facts.GetValueOrDefault(fact.Fact);
        return whole == "" && fact.Nobody is var (isThere, name) && facts.ContainsKey(isThere) ? name : whole;
    }

    private static Change? Rose(Counted fact, string then, string now) =>
        Step(fact, then) is { } was && Step(fact, now) is { } isNow && isNow > was
            ? new Change(fact.Fact, fact.Say(then), fact.Say(now), Rose: true, Better: false)
            : null;

    private static int? Step(Counted fact, string value) =>
        int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n)
            ? fact.Steps!.Count(s => fact.Down ? n <= s : n >= s)
            : null;

    private static Change? Changed(Counted fact, string then, string now, IReadOnlyDictionary<string, string> allThen)
    {
        if (fact.OnlyMore)
        {
            return PortList.Of(now).Numbers.Count > PortList.Of(then).Numbers.Count
                ? new Change(fact.Fact, fact.Say(then), fact.Say(now), Rose: false, Better: false)
                : null;
        }

        var (was, wasCut) = Values(fact, then);
        var (isNow, _) = Values(fact, now);
        if (was.Count == 0 && isNow.Count > 0 && now != fact.Nobody?.Name && fact.NotKnown is { } notKnown)
        {
            // Better: nothing got worse, so it is no news for the weekly note. Only an answer asks for it.
            // What we took for the kernel's was no program that hid from us.
            var none = allThen.ContainsKey(RuleTable.ByKernel) ? fact.Nobody?.Name : null;
            return new Change(fact.Fact, none ?? notKnown.Then, fact.Say(now), Rose: false, Better: true);
        }

        // Also when we now see that there is none: then nobody said that there was one.
        if (was.Count == 0 || isNow.Count == 0)
        {
            return null;
        }
        // Only what is new counts: a list that lost something is no reason to ask. What an older version of us cut off a
        // list is not known, so nothing in it can be new either.
        if (wasCut || isNow.IsSubsetOf(was) || was.Contains(Everywhere))
        {
            return null;
        }

        var mildest = now == fact.Mildest;
        if (mildest && (fact.IsList || then == fact.Flickers))
        {
            return null;
        }

        var (saidThen, saidNow) = (then, now);
        if (fact.IsList && Math.Max(then.Length, now.Length) > LongList)
        {
            (saidThen, saidNow) = (
                $"{was.Count}",
                $"{isNow.Count}, new in it {string.Join(Counted.Between, isNow.Except(was).Order(StringComparer.Ordinal))}"
            );
        }

        if (isNow.Contains(Everywhere))
        {
            saidNow = "every network of this server";
        }

        return new Change(
            fact.Fact,
            fact.Say(saidThen),
            fact.Say(saidNow),
            Rose: false,
            Better: mildest && then != fact.Apart
        );
    }

    private static (HashSet<string> Values, bool Cut) Values(Counted fact, string text)
    {
        if (!fact.IsList)
        {
            return (text is "" or RuleTable.NotKnown ? [] : [text], false);
        }

        var parts = text.Split(Counted.Between);
        if (fact.Addresses && parts.Any(Zones.IsEverywhere))
        {
            return ([Everywhere], false);
        }

        var cut = text.EndsWith('…');
        return ([.. (cut ? parts[..^1] : parts).Where(p => p != "")], cut);
    }
}
