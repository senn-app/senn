using System.Globalization;
using Checkup.Answers;
using Checkup.Records;

namespace Checkup.Rules;

/// <summary>
/// What an earlier visit saw of a finding and this one did not: the program on a port, or that there is none, and a way
/// in to a container with known holes. They come and go while nothing changes, so an answer is held against what we saw
/// last. The title still says what this visit saw. A question that waits is rated no lower because this visit saw less.
/// </summary>
internal static class LastSeen
{
    /// <summary>The program of a port, when this visit saw none.</summary>
    internal const string Program = "process_last_seen";

    /// <summary>
    /// The program that had a port, when another account has opened it since. So something else has the port, whoever looks
    /// and sees no name.
    /// </summary>
    internal const string Gone = "process_gone";

    /// <summary>A visit that could see every program found none on the port, and this one could not look.</summary>
    internal const string NoProgram = "no_program_last_seen";

    /// <summary>The day of the visit that saw one of these. Not there when an older version of us wrote the record.</summary>
    internal const string On = "last_seen_on";

    /// <summary>There was a way in from anywhere, and this visit saw none.</summary>
    internal const string WayIn = "open_port_before";

    /// <summary>The name of a list that this visit could not read, as an earlier one saw it.</summary>
    internal static string Before(string list) => list + "_last_seen";

    /// <summary>Takes them over from the visit before. What is gone, or new, has nothing to take over.</summary>
    public static IReadOnlyList<FindingRecord> Keep(
        IReadOnlyList<FindingRecord> records,
        IReadOnlyDictionary<string, FindingRecord> before
    )
    {
        return
        [
            .. records.Select(r =>
                r.StatusId != FindingRecord.Gone
                && before.TryGetValue(r.FindingInfo.Uid, out var then)
                && then.StatusId != FindingRecord.Gone
                // What nobody looked at has all of it already.
                && r.StatusDetail is null
                    ? WithMissing(r, then)
                    : r
            ),
        ];
    }

    private static FindingRecord WithMissing(FindingRecord r, FindingRecord then)
    {
        r = WithAccount(WithDevices(r, then), then);
        var (rule, facts, was) = (r.FindingInfo.Analytic.Uid, ReachFacts.Of(r), ReachFacts.Of(then));
        if (RuleTable.IsProgramUnseen(rule, facts))
        {
            (string, string)? holder =
                ProgramOf(was) is { Length: > 0 } program ? (CanBeOfOneAccount(r, then) ? Program : Gone, program)
                : was.GetValueOrDefault(Gone) is { } gone ? (Gone, gone)
                : was.ContainsKey(RuleTable.NoProgram) || was.ContainsKey(NoProgram) ? (NoProgram, "yes")
                : null;
            if (holder is { } last)
            {
                var isFromThen =
                    was.GetValueOrDefault("process") is { Length: > 0 } || was.ContainsKey(RuleTable.NoProgram);
                var day = isFromThen
                    ? then
                        .Unmapped.Ours.Evidence[0]
                        .SeenAt.UtcDateTime.ToString(DayFormat, CultureInfo.InvariantCulture)
                    : was.GetValueOrDefault(On);
                return With(r, [last, .. day is null ? [] : new[] { (On, day) }]) with
                {
                    SeverityId = Math.Max(r.SeverityId, then.SeverityId),
                };
            }
        }

        return !facts.ContainsKey(RuleTable.OpenPort) && (was.ContainsKey(RuleTable.OpenPort) || was.ContainsKey(WayIn))
            ? With(r, (WayIn, "yes"))
            : r;
    }

    /// <summary>
    /// The account that opened the port, when somebody could read it at last, or a list of several. null: nobody could.
    /// </summary>
    public static string? AccountOf(FindingRecord r) => AccountIn(ReachFacts.Of(r));

    private static string? AccountIn(IReadOnlyDictionary<string, string> facts) =>
        facts.GetValueOrDefault(RuleTable.SocketUid) ?? facts.GetValueOrDefault(Before(RuleTable.SocketUid));

    /// <summary>One account can have opened the ports of both. What we could not read says nothing against it.</summary>
    public static bool CanBeOfOneAccount(FindingRecord a, FindingRecord b) =>
        AccountOf(a) is not { } one || AccountOf(b) is not { } other || Share(one, other);

    /// <summary>One of the accounts is in both.</summary>
    public static bool Share(string accounts, string others) =>
        accounts.Split(Counted.Between).Intersect(others.Split(Counted.Between)).Any();

    private static FindingRecord WithAccount(FindingRecord r, FindingRecord then) =>
        RuleTable.HasAnAccount(r.FindingInfo.Analytic.Uid) && AccountOf(r) is null && AccountOf(then) is { } account
            ? With(r, (Before(RuleTable.SocketUid), account))
            : r;

    /// <summary>Which devices are up, when this visit could not read it. Else a yes that is over would hold again.</summary>
    private static FindingRecord WithDevices(FindingRecord r, FindingRecord then)
    {
        const string list = RuleTable.DevicesUp;
        var (facts, was) = (ReachFacts.Of(r), ReachFacts.Of(then));
        return
            facts.GetValueOrDefault("process") == ""
            && facts.GetValueOrDefault("proto") == "udp"
            && !facts.ContainsKey(list)
            && (Counted.Whole(list, was) ?? Counted.Whole(Before(list), was)) is { } last
            ? With(r, [.. Counting.Parts(Before(list), last)])
            : r;
    }

    private const string DayFormat = "yyyy-MM-dd";

    /// <summary>The day of the visit that saw the holder. null: the record does not say, or somebody changed it.</summary>
    public static DateOnly? DayOf(FindingRecord r) =>
        DateOnly.TryParseExact(
            ReachFacts.Of(r).GetValueOrDefault(On),
            DayFormat,
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out var day
        )
            ? day
            : null;

    /// <summary>The program that this visit saw, or the last one before it.</summary>
    private static string? ProgramOf(IReadOnlyDictionary<string, string> facts) =>
        facts.GetValueOrDefault("process") is { Length: > 0 } now ? now : facts.GetValueOrDefault(Program);

    /// <summary>What we call a holder of which we know only that it is not this one. No program has such a name: Linux cuts them at 15 signs.</summary>
    private static string OtherThan(string program) => $"something other than {program}";

    public static bool IsOther(string holder) => holder.StartsWith(OtherThan(""), StringComparison.Ordinal);

    /// <summary>What an answer to this finding is given to, and held against.</summary>
    public static Seen Of(FindingRecord record)
    {
        var seen = Seen.Of(record);
        if (AccountIn(seen.Facts) is { } account)
        {
            seen = seen with { Facts = new Dictionary<string, string>(seen.Facts) { [RuleTable.SocketUid] = account } };
        }

        if (IsProgramOfBefore(record))
        {
            return seen with
            {
                Facts = new Dictionary<string, string>(seen.Facts) { ["process"] = seen.Facts[Program] },
            };
        }

        if (IsProgramGone(record))
        {
            return seen with
            {
                Facts = new Dictionary<string, string>(seen.Facts) { ["process"] = OtherThan(seen.Facts[Gone]) },
            };
        }

        if (IsNoProgramOfBefore(record))
        {
            return seen with
            {
                Facts = new Dictionary<string, string>(seen.Facts) { [RuleTable.NoProgram] = seen.Facts[NoProgram] },
            };
        }

        return IsWayInOfBefore(record) ? seen with { SeverityId = seen.SeverityId + 1 } : seen;
    }

    /// <summary>We know the program only from an earlier visit.</summary>
    public static bool IsProgramOfBefore(FindingRecord r) =>
        RuleTable.IsProgramUnseen(r.FindingInfo.Analytic.Uid, ReachFacts.Of(r))
        && ReachFacts.Of(r).GetValueOrDefault(Program) is { Length: > 0 };

    /// <summary>We do not see who has the port, and know that it is not the program any more that we saw there.</summary>
    public static bool IsProgramGone(FindingRecord r) =>
        RuleTable.IsProgramUnseen(r.FindingInfo.Analytic.Uid, ReachFacts.Of(r)) && ReachFacts.Of(r).ContainsKey(Gone);

    /// <summary>The program that an earlier visit saw there, whether or not it is still the one. null: none did.</summary>
    public static string? NameOf(FindingRecord r) =>
        ReachFacts.Of(r) is var facts ? facts.GetValueOrDefault(Program) ?? facts.GetValueOrDefault(Gone) : null;

    /// <summary>We know only from an earlier visit that no program holds the port.</summary>
    public static bool IsNoProgramOfBefore(FindingRecord r) =>
        RuleTable.IsProgramUnseen(r.FindingInfo.Analytic.Uid, ReachFacts.Of(r))
        && ReachFacts.Of(r).ContainsKey(NoProgram);

    /// <summary>There was a way in, and this visit saw none.</summary>
    public static bool IsWayInOfBefore(FindingRecord r) =>
        ReachFacts.Of(r).ContainsKey(WayIn) && !ReachFacts.Of(r).ContainsKey(RuleTable.OpenPort);

    /// <summary>
    /// Only a way in that we saw since his answer asks again, and this time we did not see it. When his answer counted a
    /// way in, or the finding is worse without one too, that is not the reason.
    /// </summary>
    public static bool IsWayInSince(Seen given, FindingRecord r) =>
        IsWayInOfBefore(r) && !CountsAWayIn(given) && r.SeverityId <= given.SeverityId;

    /// <summary>
    /// How bad it is now, held against such an answer. The step for a way in of before counts only when he did not know of
    /// one. How bad a port is depends on who holds it. A visit that does not see that cannot say that it got worse. And of a
    /// port that had no name when he said yes, and has none now, another rating says only what we can tell of it this time.
    /// </summary>
    public static int SeverityAgainst(Seen given, FindingRecord r) =>
        IsProgramOfBefore(r) || IsProgramGone(r) || IsNoProgramOfBefore(r) || HasNoName(given.Facts) && HasNoName(r)
            ? Math.Min(r.SeverityId, given.SeverityId)
        : CountsAWayIn(given) ? r.SeverityId
        : Of(r).SeverityId;

    private static bool HasNoName(FindingRecord r) =>
        r.FindingInfo.Analytic.Uid is "R-REACH-01" or "R-REACH-02" && HasNoName(ReachFacts.Of(r));

    private static bool HasNoName(IReadOnlyDictionary<string, string> facts) =>
        facts.GetValueOrDefault("process") == "";

    private static bool CountsAWayIn(Seen given) =>
        given.Facts.ContainsKey(RuleTable.OpenPort) || given.Facts.ContainsKey(WayIn);

    private static FindingRecord With(FindingRecord r, params ReadOnlySpan<(string Name, string Value)> more)
    {
        var (ours, first) = (r.Unmapped.Ours, r.Unmapped.Ours.Evidence[0]);
        var facts = new Dictionary<string, string>(first.Facts);
        foreach (var (name, value) in more)
        {
            facts[name] = value;
        }

        first = first with { Facts = facts };
        return r with { Unmapped = new Unmapped(ours with { Evidence = [first, .. ours.Evidence.Skip(1)] }) };
    }
}
