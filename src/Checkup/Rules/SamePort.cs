using Checkup.Notes;
using Checkup.Probes;
using Checkup.Reach;
using Checkup.Records;
using Checkup.Redact;

namespace Checkup.Rules;

/// <summary>
/// A port can pass from one finding to another while it stays open: Docker can be read now, a program gave it to a
/// container, the system picked another number. Then the old finding is not gone. This is the one place that knows it.
/// </summary>
internal static class SamePort
{
    private sealed record Place(string Proto, string Port, IReadOnlyList<string> Addresses)
    {
        public string Name => $"{Port} ({Proto})";

        /// <summary>One of the addresses is the same, or one of the two is on all of them.</summary>
        public bool IsIn(Place other) =>
            (Proto, Port) == (other.Proto, other.Port)
            && Addresses.Any(a =>
                other.Addresses.Any(b =>
                    a == b
                    || Zones.IsEverywhere(a)
                    || Zones.IsEverywhere(b)
                    || Zones.Place(a) is { } place && place.Equals(Zones.Place(b))
                )
            );
    }

    /// <summary>The open ports that a finding is about. None: it is about something else.</summary>
    private static List<Place> Of(FindingRecord r)
    {
        var facts = Answers.Seen.Of(r).Facts;
        var rule = r.FindingInfo.Analytic.Uid;
        if (RuleTable.AboutPorts.Contains(rule))
        {
            // It may come from a damaged file.
            return
                facts.GetValueOrDefault("proto") is { } proto
                && PortList.In(facts) is { } ports
                && facts.GetValueOrDefault("addresses") is { } addresses
                ? [.. ports.Numbers.Select(p => new Place(proto, p, addresses.Split(Counted.Between)))]
                : [];
        }

        if (!RuleTable.IsAHostPort(rule, facts))
        {
            return [];
        }

        var on = (facts.GetValueOrDefault("host_addresses") ?? "").Split(Counted.Between);
        return
        [
            .. facts
                .Where(f => f.Key == "host_ports" || Counted.IsPartOf("host_ports", f.Key))
                .SelectMany(f => (f.Value ?? "").Split(Counted.Between))
                .Select(p => p.Split(' ', '(', ')'))
                .Where(p => p.Length > 2)
                .Select(p => new Place(p[2], p[0], on)),
        ];
    }

    /// <summary>
    /// Before the findings are held against those of the last visit. When this visit saw less of a port than an earlier
    /// one, the finding of before goes on: as with the name of a program, the last thing we knew counts.
    /// </summary>
    /// <param name="answered">The findings that have an answer. When two could go on, the one with it does.</param>
    public static IReadOnlyList<FindingRecord> Recognise(
        IReadOnlyList<FindingRecord> found,
        IReadOnlyDictionary<string, FindingRecord> before,
        IReadOnlySet<string> answered,
        IReadOnlyList<NotChecked> notChecked,
        IReadOnlyList<Observation> observations
    )
    {
        var listeners = RuleTable.Get<Listeners>(observations)?.Data;
        var now = found.ToList();
        if (listeners is not null)
        {
            FindAgain(now, before, answered, listeners);
        }

        var ids = now.Select(f => f.FindingInfo.Uid).ToHashSet();
        var unseen = before
            .Values.Where(b => b.StatusId != FindingRecord.Gone && !ids.Contains(b.FindingInfo.Uid))
            .OrderByDescending(b => answered.Contains(b.FindingInfo.Uid))
            .ThenBy(b => b.FindingInfo.FirstSeenTime)
            .ThenBy(b => b.FindingInfo.Uid, StringComparer.Ordinal)
            .ToList();
        var range = listeners?.HandedOut;

        // There are two ways to write "every address" in an id. In the note they are one, so the finding goes on.
        for (var i = 0; i < now.Count; i++)
        {
            if (
                now[i].Resources[0].Type == "listener"
                && before.GetValueOrDefault(now[i].FindingInfo.Uid)?.StatusId is null or FindingRecord.Gone
                && unseen.Find(b =>
                    b.FindingInfo.Analytic.Uid == now[i].FindingInfo.Analytic.Uid
                    && b.Resources[0].Type == "listener"
                    && b.FindingInfo.Title == now[i].FindingInfo.Title
                    && LastSeen.CanBeOfOneAccount(b, now[i])
                )
                    is { } same
            )
            {
                now[i] = As(now[i], same);
                unseen.Remove(same);
            }
        }

        // Under its number: a version before this one called it so, or whoever looked saw no name. Its finding, and the
        // answer to it, are the holder's now.
        for (var i = 0; i < now.Count; i++)
        {
            if (
                Picked.IsUdp(now[i])
                && Picked.HolderIn(now[i]) is { } holder
                && before.GetValueOrDefault(now[i].FindingInfo.Uid)?.StatusId is null or FindingRecord.Gone
                && unseen.Find(b =>
                    Picked.IsUdp(b)
                    && Picked.ProgramIn(b) is null
                    && AddressIn(b) == AddressIn(now[i])
                    && LastSeen.CanBeOfOneAccount(b, now[i])
                    && Of(b) is { Count: > 0 } its
                    && (
                        Picked.LastProgramOf(b) is { } last
                            ? last == holder
                                // A number that somebody chose is not one that comes and goes.
                                && its.All(p => IsPicked(p, range))
                            // Then only the number tells us that it is the same. That it is the kernel's is no news, and
                            // no news either that another device may have it now, or one more.
                            : ReachFacts.Of(now[i]).ContainsKey(RuleTable.ByKernel)
                                && Of(now[i]).Any(p => its.Any(p.IsIn))
                    )
                )
                    is { } old
            )
            {
                now[i] = As(now[i], old);
                unseen.Remove(old);
            }
        }

        // The other way round: this visit sees no name. Then each port is found alone, and one of them may be found under
        // the number that the whole finding goes by. One that another account opened is somebody else's now.
        foreach (
            var old in unseen
                .Concat(before.Values.Where(b => b.StatusId != FindingRecord.Gone && ids.Contains(b.FindingInfo.Uid)))
                .Where(b => Picked.IsUdp(b) && Picked.LastHolderOf(b) is not null)
                .ToList()
        )
        {
            var ports = Of(old).Select(p => p.Port).ToHashSet();
            var its = now.Where(f =>
                    Picked.IsUdp(f)
                    && (
                        RuleTable.IsProgramUnseen(f.FindingInfo.Analytic.Uid, ReachFacts.Of(f))
                        // Root finds no program either, and nothing speaks for a device any more.
                        || Picked.LastProgramOf(old) is null
                            && Picked.HolderIn(f) is null
                            && ReachFacts.Of(f).ContainsKey(RuleTable.NoProgram)
                    )
                    && AddressIn(f) == AddressIn(old)
                    && LastSeen.CanBeOfOneAccount(f, old)
                    && Of(f) is { Count: > 0 } places
                    && places.All(p => ports.Contains(p.Port))
                )
                .ToList();
            // This visit does see a holder under this id. It is on another port of the same finding, or it moved, as a
            // device does: then whatever has its old numbers is somebody else's, and the answer is not for that.
            var named = now.Find(f => f.FindingInfo.Uid == old.FindingInfo.Uid && !its.Contains(f));
            var hasMoved = named is not null && !PortList.In(named).Numbers.Any(PortList.In(old).Numbers.Contains);
            if (its.Count > 0 && !hasMoved)
            {
                now[now.IndexOf(named ?? its[0])] = As(
                    named is null ? Picked.Together(its) : Picked.WithUnseen(named, its),
                    old
                );
                now.RemoveAll((named is null ? its.Skip(1) : its).Contains);
                unseen.Remove(old);
            }
        }

        // Docker could not be read. That the port is open says nothing new about a port that a container had.
        foreach (
            var old in unseen.Where(b => b.FindingInfo.Analytic.Uid == "R-REACH-03" && notChecked.Any(n => n.Covers(b)))
        )
        {
            var places = Of(old);
            now.RemoveAll(f =>
                f.Resources[0].Type == "listener"
                && ReachFacts.Of(f).GetValueOrDefault("process") is "" or RuleTable.DockersHelper
                // What another account opened is not Docker's.
                && ReachFacts.Of(f).GetValueOrDefault(RuleTable.SocketUid) is null or "0"
                && !ReachFacts.Of(f).ContainsKey(RuleTable.NoProgram)
                && Of(f) is { Count: > 0 } its
                && its.All(i => places.Any(i.IsIn))
            );
        }

        return now;
    }

    /// <summary>
    /// The programs on picked ports, each with its finding of before. The name and the account say whose it is, and two
    /// accounts can have one of the same name. One account can have two as well, of which this visit sees only one: from a
    /// container, or because the other has a right that the account has not. So a finding goes on under other numbers only
    /// when nothing on its old ones can still be the program. The one that he answered goes on first. Records from before
    /// we read the account can have two findings for one program, and a yes must not go away with the wrong one.
    /// </summary>
    private static void FindAgain(
        List<FindingRecord> now,
        IReadOnlyDictionary<string, FindingRecord> before,
        IReadOnlySet<string> answered,
        Listeners listeners
    )
    {
        var nameless = Nameless(now, listeners);
        var open = before.Values.Where(b => b.StatusId != FindingRecord.Gone).ToList();
        var pairs =
            from found in now
            let program = Picked.ProgramIn(found)
            where program is not null
            from old in open
            where Picked.ProgramIn(old) == program && AddressIn(old) == AddressIn(found)
            where LastSeen.CanBeOfOneAccount(old, found)
            let shares = PortList.In(old).Numbers.Intersect(PortList.In(found).Numbers).Any()
            where shares || !nameless[AddressIn(old)].Any(p => CanBeOf(old, p))
            let isAnswered = answered.Contains(old.FindingInfo.Uid)
            let hasSameId = old.FindingInfo.Uid == found.FindingInfo.Uid
            orderby isAnswered descending, shares descending, hasSameId descending, old.FindingInfo.Uid
            select (Found: found, Old: old);
        var goesOn = new Dictionary<string, FindingRecord>();
        foreach (var (found, old) in pairs.ToList())
        {
            if (!goesOn.ContainsKey(found.FindingInfo.Uid) && !goesOn.ContainsValue(old))
            {
                goesOn.Add(found.FindingInfo.Uid, old);
            }
        }

        var taken = open.Select(b => b.FindingInfo.Uid).ToHashSet();
        for (var i = 0; i < now.Count; i++)
        {
            var found = now[i];
            if (goesOn.TryGetValue(found.FindingInfo.Uid, out var old))
            {
                now[i] = As(found, old);
            }
            else if (Picked.ProgramIn(found) is not null && taken.Contains(found.FindingInfo.Uid))
            {
                now[i] = Enumerable
                    .Range(2, before.Count + 1)
                    .Select(n => Under(Picked.Another(found, n), found))
                    .First(f => !before.ContainsKey(f.FindingInfo.Uid));
            }
        }

        // Without the account of both we know only that somebody has a port without a name.
        static bool CanBeOf(FindingRecord old, Nobody port) =>
            LastSeen.AccountOf(old) is not { } account
            || port.Account is not { } its
            || LastSeen.Share(account, its) && PortList.In(old).Numbers.Contains(port.Number);
    }

    /// <summary>A picked port whose holder this visit could not see.</summary>
    private sealed record Nobody(string Number, string? Account);

    /// <summary>
    /// All of them, by address. Root on the server itself has none: there we found no program, and do not just not see it.
    /// </summary>
    private static ILookup<string, Nobody> Nameless(IEnumerable<FindingRecord> found, Listeners listeners) =>
        found
            .Where(f => Picked.IsUdp(f) && RuleTable.IsProgramUnseen(f.FindingInfo.Analytic.Uid, ReachFacts.Of(f)))
            .SelectMany(f =>
                Of(f)
                    .Where(p => IsPicked(p, listeners.HandedOut))
                    .Select(p => (Address: AddressIn(f), Port: new Nobody(p.Port, LastSeen.AccountOf(f))))
            )
            .ToLookup(p => p.Address, p => p.Port);

    /// <summary>
    /// After Recognise: the holders of picked ports that this visit cannot call gone. Whoever does not see every program
    /// cannot tell that one stopped from that it started again and has another number. A port without a name may be the
    /// new one, when the same account opened it. Without such a port it is gone.
    /// </summary>
    public static IReadOnlyList<NotChecked> MayHaveMoved(
        IReadOnlyList<FindingRecord> found,
        IReadOnlyDictionary<string, FindingRecord> before,
        IReadOnlyList<Observation> observations
    )
    {
        if (RuleTable.Get<Listeners>(observations) is not var (seen, listeners))
        {
            return [];
        }

        var ids = found.Select(f => f.FindingInfo.Uid).ToHashSet();
        var nameless = Nameless(found, listeners);
        return
        [
            .. from old in before.Values
            where old.StatusId != FindingRecord.Gone && !ids.Contains(old.FindingInfo.Uid) && Picked.IsUdp(old)
            let isKernels = ReachFacts.Of(old).ContainsKey(RuleTable.ByKernel)
            let account = isKernels ? null : LastSeen.AccountOf(old)
            where
                nameless[AddressIn(old)]
                    .Any(p => account is null || p.Account is null || LastSeen.Share(p.Account, account))
            // What the kernel holds for a part of its own that we cannot name goes by its number, whoever looks.
            let holder = isKernels ? Picked.HolderIn(old) : Picked.LastHolderOf(old)
            where holder is not null && Of(old).Any(p => IsPicked(p, listeners.HandedOut))
            select new NotChecked(
                seen.Probe,
                null,
                [old.Resources[0].Uid],
                [],
                Wording.Say(
                    "since.may_have_moved",
                    ("holder", isKernels ? "the kernel" : PlainText.Name(holder)),
                    ("ports", Picked.Name(PortList.In(old), "udp"))
                )
            ),
        ];
    }

    private static bool IsPicked(Place place, PortRange? range) =>
        int.TryParse(place.Port, out var port) && Picked.Is(place.Proto, port, range);

    /// <summary>
    /// After that: a finding that nobody made this time, and whose port another one has now, says which one. That one
    /// saw the port, so it counts also when nobody could look where the old one was seen.
    /// </summary>
    public static IReadOnlyList<FindingRecord> Link(
        IReadOnlyList<FindingRecord> merged,
        IReadOnlyList<FindingRecord> found,
        DateTimeOffset now
    )
    {
        var ids = found.Select(f => f.FindingInfo.Uid).ToHashSet();
        if (merged.All(r => ids.Contains(r.FindingInfo.Uid)))
        {
            return merged;
        }

        var open = merged
            .Where(r => r.StatusId != FindingRecord.Gone)
            .Select(r => (Uid: r.FindingInfo.Uid, Places: Of(r)))
            .Where(r => r.Places.Count > 0)
            .ToList();
        return [.. merged.Select(r => ids.Contains(r.FindingInfo.Uid) ? r : Followed(r))];

        FindingRecord Followed(FindingRecord r)
        {
            var (isGone, places) = (r.StatusId == FindingRecord.Gone, Of(r));
            if (!isGone && Picked.HolderIn(r) is not null)
            {
                return r; // it goes by its holder, who may have another number now
            }

            var next = places
                .Select(p =>
                    (
                        Place: p,
                        Uid: open.Where(o => o.Uid != r.FindingInfo.Uid && (isGone || ids.Contains(o.Uid)))
                            .FirstOrDefault(o => o.Places.Any(p.IsIn))
                            .Uid
                    )
                )
                .ToLookup(n => n.Uid is null);
            var (closed, still) = (next[true].Select(n => n.Place.Name).Distinct().ToList(), next[false].ToList());
            if (
                still.Count == 0
                // Nobody could look, so what we did not find again may be open too. And a host port is opened by a rule
                // of the firewall, beside whatever listens.
                || !isGone && (closed.Count > 0 || !RuleTable.AboutPorts.Contains(r.FindingInfo.Analytic.Uid))
            )
            {
                return r;
            }

            return r.WithActivity(FindingRecord.Closed, FindingRecord.Gone, now) with
            {
                Unmapped = new Unmapped(
                    r.Unmapped.Ours with
                    {
                        Became = [.. still.Select(n => n.Uid).Distinct()],
                        ClosedPorts = closed.Count == 0 ? null : closed,
                    }
                ),
            };
        }
    }

    /// <summary>The findings that are gone and whose port another one has now, by the id of that one.</summary>
    public static ILookup<string, FindingRecord> WhoBecame(IEnumerable<FindingRecord> records) =>
        records
            .Where(r => r.StatusId == FindingRecord.Gone)
            .SelectMany(r => (r.Unmapped.Ours.Became ?? []).Select(id => (Id: id, Record: r)))
            .ToLookup(b => b.Id, b => b.Record);

    /// <summary>The ports that these findings are about, each one once: "5432 (tcp)". A port on two addresses is one.</summary>
    public static (IReadOnlyList<string> Ports, bool IsCut) PortsOf(IEnumerable<FindingRecord> records)
    {
        var all = records
            .Select(r => (Proto: ReachFacts.Of(r).GetValueOrDefault("proto"), Ports: PortList.In(r)))
            .ToList();
        return (
            [.. all.SelectMany(r => r.Ports.Numbers.Select(p => $"{p} ({r.Proto})")).Distinct()],
            all.Any(r => r.Ports.IsCut)
        );
    }

    /// <summary>The ports of the old finding that the new one has: "5432 (tcp)".</summary>
    public static IReadOnlyList<string> InBoth(FindingRecord old, FindingRecord now) =>
        Of(now) is var its ? [.. Of(old).Where(p => its.Any(p.IsIn)).Select(p => p.Name).Distinct()] : [];

    private static string AddressIn(FindingRecord r) =>
        r.Resources[0].Uid.Split('/') is [_, var address, ..] ? address : "";

    /// <summary>The same finding as an old one, with what this visit saw.</summary>
    private static FindingRecord As(FindingRecord now, FindingRecord old) =>
        old.FindingInfo.Uid == now.FindingInfo.Uid
            ? now
            : now with
            {
                FindingInfo = now.FindingInfo with { Uid = old.FindingInfo.Uid },
                Resources = [now.Resources[0] with { Uid = old.Resources[0].Uid }],
            };

    /// <summary>The same finding about a thing of another name.</summary>
    private static FindingRecord Under(string subject, FindingRecord now) =>
        now with
        {
            FindingInfo = now.FindingInfo with { Uid = RecordId.For(now.FindingInfo.Analytic.Uid, subject) },
            Resources = [now.Resources[0] with { Uid = subject }],
        };
}

/// <summary>
/// A UDP port with a number that the system hands out to whoever asks for none. The number is another one after each
/// start, so the finding goes by who holds it. A socket without a name keeps its number, or all of them would be one.
/// </summary>
internal static class Picked
{
    private const string By = "by",
        OfAccount = "of ",
        Next = " #";

    /// <summary>The kernel hands out numbers from here on when nobody told it otherwise. Below it people choose the numbers.</summary>
    private const int UsuallyHandedOut = 32768;

    /// <summary>
    /// The one place that says whether the system picked this number, for the rules and for what goes on from visit to
    /// visit. A number that is known for something was chosen, also where the system hands out numbers around it.
    /// </summary>
    public static bool Is(string proto, int port, PortRange? handedOut) =>
        proto == "udp" && IsNobodysChoice(port, handedOut);

    /// <summary>The same for TCP too: the kernel gives such a number to a part of its own, as to that of its file server.</summary>
    public static bool IsNobodysChoice(int port, PortRange? handedOut) =>
        port >= UsuallyHandedOut && !RuleTable.IsKnownFor(port) && handedOut?.Has(port) == true;

    /// <param name="account">The one that opened it. null: we could not read it, or it is the kernel's.</param>
    public static string Subject(string proto, string address, string holder, string? account) =>
        $"{proto}/{address}/{(account is null ? By : OfAccount + account)}/{holder}";

    /// <summary>For one more program with the same name and account: "of 1000 #2" in the place of "of 1000".</summary>
    public static string Another(FindingRecord r, int number) =>
        r.Resources[0].Uid.Split('/', 4) is [var proto, var address, var whose, var holder]
            ? $"{proto}/{address}/{whose}{Next}{number}/{holder}"
            : r.Resources[0].Uid;

    /// <summary>
    /// The program, by its name. Whoever starts one chooses it, and it becomes a part of the id and of our files. One
    /// that looks like a secret may not stand there, so that port goes by its number.
    /// </summary>
    public static string? HolderOf(string program) => Scrubber.Scrub(program).Text == program ? program : null;

    private const string Kernels = "the kernel, ";

    /// <summary>The kernel, for a device that asked for no number. No program has that name: Linux cuts them at 15 signs.</summary>
    public static string KernelFor(string device) => $"{Kernels}perhaps {device}";

    /// <summary>null: the finding goes by a number.</summary>
    public static string? HolderIn(FindingRecord r) =>
        r.Resources[0].Type == "listener"
        && r.Resources[0].Uid.Split('/', 4) is [_, _, var by, var holder]
        && (by.Split(Next)[0] == By || by.StartsWith(OfAccount, StringComparison.Ordinal))
            ? holder
            : null;

    /// <summary>The same, and null also when it is the kernel.</summary>
    public static string? ProgramIn(FindingRecord r) =>
        HolderIn(r) is { } holder && !holder.StartsWith(Kernels, StringComparison.Ordinal) ? holder : null;

    /// <summary>The program that held it when we last saw one. null: we never did, or there was none.</summary>
    public static string? LastProgramOf(FindingRecord r) =>
        LastSeen.Of(r).Facts.GetValueOrDefault("process") is { Length: > 0 } program ? program : ProgramIn(r);

    /// <summary>The same, or the kernel. null: we never saw who held it.</summary>
    public static string? LastHolderOf(FindingRecord r) =>
        LastProgramOf(r) is { } program ? program
        : ReachFacts.Of(r).GetValueOrDefault(RuleTable.ByKernel) is { } kernel ? Kernels + kernel
        : HolderIn(r);

    /// <summary>
    /// The tunnel programs that hold more picked ports than on the last visit that saw them. Their ports are no question,
    /// so another program with the same name would pass without a word.
    /// </summary>
    public static IReadOnlyList<(string Program, int Then, int Now)> MoreThan(
        IReadOnlyDictionary<string, FindingRecord> before,
        IReadOnlyList<FindingRecord> records
    )
    {
        return
        [
            .. from now in records
            where now.StatusId != FindingRecord.Gone && now.SeverityId == RuleTable.Low && now.StatusDetail is null
            // The name is part of the subject, so the finding of before is about the same one. Only their way out is rated low.
            let program = HolderIn(now)
            let then = before.GetValueOrDefault(now.FindingInfo.Uid)
            where program is not null && then is not null && then.StatusId != FindingRecord.Gone
            let ports = (Then: PortList.In(then), Now: PortList.In(now))
            // Of a list that an older version cut, nobody knows how many there were.
            where !ports.Then.IsCut && ports.Now.Numbers.Count > ports.Then.Numbers.Count
            select (program, ports.Then.Numbers.Count, ports.Now.Numbers.Count),
        ];
    }

    /// <summary>The ports that an answer was given to, when the finding has others now.</summary>
    public static string? PortsThen(IReadOnlyDictionary<string, string> then, FindingRecord now) =>
        PortList.In(then) is { } was
        && then.GetValueOrDefault("proto") is { } proto
        && PortList.In(ReachFacts.Of(now)) is { } ports
        && !was.IsSameAs(ports)
            ? Name(was, proto)
            : null;

    public static bool IsUdp(FindingRecord r) =>
        r.Resources[0].Type == "listener" && r.Resources[0].Uid.StartsWith("udp/", StringComparison.Ordinal);

    /// <summary>What the map calls the ports of a listener finding: its subject, with the numbers of now.</summary>
    public static IReadOnlySet<string> SubjectsOf(string subject, IReadOnlyDictionary<string, string> facts) =>
        subject.Split('/') is ["udp", var address, _, ..] && PortList.In(facts) is { } ports
            ? ports.Numbers.Select(p => $"udp/{address}/{p}").ToHashSet()
            : new HashSet<string> { subject };

    /// <summary>"port 45123 (udp)", "ports 45123 and 50001 (udp)".</summary>
    public static string Name(PortList ports, string inBrackets) => $"{ports.Name} ({inBrackets})";

    /// <summary>The ports of one program that an earlier visit saw, of which this one sees the name only on some.</summary>
    public static FindingRecord WithUnseen(FindingRecord named, IReadOnlyList<FindingRecord> unseen)
    {
        var all = Together([named, .. unseen]);
        var others = new PortList([.. unseen.SelectMany(r => PortList.In(r).Numbers)], IsCut: false);
        return all with
        {
            FindingInfo = all.FindingInfo with
            {
                Title = $"{named.FindingInfo.Title}. An earlier visit saw it on {Name(others, "udp")} too",
            },
        };
    }

    /// <summary>Several ports of one program, on a visit that did not see its name.</summary>
    public static FindingRecord Together(IReadOnlyList<FindingRecord> all)
    {
        if (all is [var only])
        {
            return only;
        }

        var first = all[0];
        var ports = new PortList(
            [
                .. all.SelectMany(r => PortList.In(r).Numbers)
                    .Distinct()
                    .OrderBy(p => int.TryParse(p, out var number) ? number : int.MaxValue),
            ],
            IsCut: false
        );
        var (one, name) = (first.Resources[0].Name, Name(ports, "udp"));
        var (ours, evidence) = (first.Unmapped.Ours, first.Unmapped.Ours.Evidence[0]);
        var isOfOne = all.Select(r => ReachFacts.Of(r).GetValueOrDefault(RuleTable.SocketUid)).Distinct().Count() == 1;
        return first with
        {
            FindingInfo = first.FindingInfo with { Title = first.FindingInfo.Title.Replace(one, name) },
            Resources = [first.Resources[0] with { Name = name }],
            Unmapped = new Unmapped(
                ours with
                {
                    Evidence =
                    [
                        evidence with
                        {
                            // Who opened it says something only when that is true of each port.
                            Facts = ports
                                .InsteadOfThoseIn(evidence.Facts)
                                .Where(f => isOfOne || f.Key != RuleTable.SocketUid)
                                .ToDictionary(),
                        },
                        .. ours.Evidence.Skip(1),
                    ],
                }
            ),
        };
    }
}
