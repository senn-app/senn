using System.Text.RegularExpressions;
using Checkup.Answers;
using Checkup.Probes;
using Checkup.Records;
using Checkup.Rules;
using Checkup.Run;
using Checkup.Tests.Support;
using static Checkup.Tests.SamePortTests;
using static Checkup.Tests.WhoseProgramTests;

namespace Checkup.Tests;

/// <summary>
/// Visits by root and by a normal user in an order that nobody thought of, while programs come, go and get other numbers.
/// The seeds are fixed, so each run is the same one. What fails names its seed and all its steps.
/// </summary>
public partial class RandomVisitsTests
{
    private static readonly string[] Holders = ["", "alpha", "beta"];

    /// <summary>The open findings about ports that this visit looked at.</summary>
    private static List<FindingRecord> Ports(Visit visit) =>
        [
            .. visit.Records.Where(r =>
                r.FindingInfo.Analytic.Uid is "R-REACH-01" or "R-REACH-02"
                && r.StatusId != FindingRecord.Gone
                && r.StatusDetail is null
            ),
        ];

    /// <summary>A visit, and then the list of answers. Both say of the same findings that the answer holds, or that we ask again.</summary>
    private static async Task<Visit> Look(SeenServer server, params IEnumerable<Observation>[] seen)
    {
        var visit = await server.Visit(seen);
        var (code, list, _) = await AnswerCommandTests.Cli(server.Data, server.At, ["answers"]);
        Assert.Equal(0, code);
        var lines = AnAnswer().Matches(list).Select(m => (Uid: m.Groups[1].Value, State: m.Groups[2].Value)).ToList();
        string[] Of(Standing standing) =>
            [
                .. visit
                    .Records.Where(r => r.StatusId != FindingRecord.Gone && Standings.Of(r) == standing)
                    .Select(r => r.FindingInfo.Uid)
                    .Order(StringComparer.Ordinal),
            ];
        string[] Listed(string state) =>
            [
                .. lines
                    .Where(l => l.State.StartsWith(state, StringComparison.Ordinal))
                    .Select(l => l.Uid)
                    .Distinct()
                    .Order(StringComparer.Ordinal),
            ];
        var said = $"{list}\n{visit.Note}";
        Assert.True(Of(Standing.Holds).SequenceEqual(Listed("holds")), said);
        Assert.True(Of(Standing.AskedAgain).SequenceEqual(Listed("asked again")), said);
        Assert.True(
            lines.All(l => l.State == "holds" || l.State.StartsWith("asked again", StringComparison.Ordinal)),
            said
        );
        return visit;
    }

    /// <summary>"0123456789abcdef  intended  2030-03-05  holds  the title".</summary>
    [GeneratedRegex("^([0-9a-f]{16})  [a-z]+ *  [0-9-]{10}  (.+?)  ", RegexOptions.Multiline)]
    private static partial Regex AnAnswer();

    /// <summary>One port, and who holds it changes. Root sees it, the user does not.</summary>
    [Theory]
    [InlineData("udp", 45999, null)]
    [InlineData("udp", 45999, "wireguard")]
    [InlineData("udp", 51820, "wireguard")]
    [InlineData("udp", 8472, "vxlan")]
    [InlineData("tcp", 45999, null)]
    [InlineData("tcp", 5432, null)]
    [InlineData("tcp", 6443, null)]
    [InlineData("tcp", 2049, null)]
    public async Task AYesIsForWhoeverItWasGivenFor(string proto, int port, string? kind)
    {
        Device[] devices = kind is null ? [] : [new(kind == "vxlan" ? "flannel.1" : "wg0", kind)];
        for (var seed = 0; seed < 12; seed++)
        {
            var random = new Random(seed * 1000 + port);
            using var server = new SeenServer();
            var steps = new List<string>();
            // null: nobody saw it when the yes was given, or nobody has seen it at all.
            var (holder, lastSeen, given) = ("", (string?)null, (string?)null);
            var (isGiven, isChanged) = (false, false);
            for (var step = 0; step < 7; step++)
            {
                if (random.Next(3) == 0)
                {
                    holder = Holders[random.Next(Holders.Length)];
                }

                var root = random.Next(2) == 0;
                var visit = await Look(
                    server,
                    Seen(root, devices, new Listener(proto, "0.0.0.0", port, "", root ? holder : "", 0))
                );
                var record = Assert.Single(Ports(visit));
                var isQuiet = record.StatusId == FindingRecord.Answered;
                steps.Add($"{(root ? "root" : "user")} \"{holder}\" {(isQuiet ? "quiet" : "asks")}");
                var said = $"seed {seed}: {string.Join(", ", steps)}\n{visit.Note}";
                if (root)
                {
                    lastSeen = holder;
                    isChanged |= isGiven && holder != given;
                }

                if (isGiven && root && holder != (given ?? ""))
                {
                    Assert.False(isQuiet, said);
                }

                if (isGiven && !isChanged && (given is not null || lastSeen is null))
                {
                    Assert.True(isQuiet, said);
                }

                if (!isGiven)
                {
                    Assert.False(isQuiet, said);
                }

                if (!isQuiet && random.Next(2) == 0)
                {
                    await server.Answer(record, "intended");
                    (given, isGiven, isChanged) = (lastSeen, true, false);
                    steps.Add($"yes for \"{given ?? "whoever it is"}\"");
                }
            }
        }
    }

    /// <summary>Two programs with several ports each, whose numbers are others after each start.</summary>
    [Fact]
    public async Task AYesOutlivesNewNumbersWhoeverLooks()
    {
        for (var seed = 0; seed < 60; seed++)
        {
            var random = new Random(seed);
            using var server = new SeenServer();
            var steps = new List<string>();
            int[] alpha = [45000],
                beta = [],
                alphaSeen = alpha;
            // How many ports of alpha the yes was given to. 0: there is none.
            var allowed = 0;
            for (var step = 0; step < 8; step++)
            {
                if (random.Next(2) == 0)
                {
                    var numbers = Enumerable.Range(45000, 60).ToArray();
                    random.Shuffle(numbers);
                    var count = random.Next(1, random.Next(4) == 0 ? 40 : 5);
                    alpha = [.. numbers.Take(count).Order()];
                    beta = [.. numbers.Skip(count).Take(random.Next(3)).Order()];
                }

                var root = step == 0 || random.Next(3) > 0;
                var visit = await Look(
                    server,
                    Seen(
                        root,
                        [],
                        [
                            .. alpha.Select(p => Udp(root ? "alpha" : "", p)),
                            .. beta.Select(p => Udp(root ? "beta" : "", p)),
                        ]
                    )
                );
                var open = Ports(visit);
                var quiet = Numbers(open.Where(r => r.StatusId == FindingRecord.Answered)).ToHashSet();
                steps.Add(
                    $"{(root ? "root" : "user")} alpha {string.Join(' ', alpha)} beta {string.Join(' ', beta)}, quiet {quiet.Count}"
                );
                var said = $"seed {seed}: {string.Join("; ", steps)}\n{visit.Note}";
                // Each open port once, whatever else we could not look at.
                Assert.True(alpha.Concat(beta).Order().SequenceEqual(Numbers(open).Order()), said);
                if (root)
                {
                    alphaSeen = alpha;
                    Assert.False(beta.Any(quiet.Contains), said);
                    Assert.True(alpha.All(p => quiet.Contains(p) == alpha.Length <= allowed), said);
                    var its = open.Single(r => Picked.HolderIn(r) == "alpha");
                    if (its.StatusId != FindingRecord.Answered && random.Next(2) == 0)
                    {
                        await server.Answer(its, "intended");
                        allowed = alpha.Length;
                        steps.Add("yes for alpha");
                    }
                }
                else
                {
                    Assert.True(quiet.IsSubsetOf(alphaSeen), said);
                }
            }

            var (_, answers, _) = await AnswerCommandTests.Cli(server.Data, server.At, ["answers"]);
            Assert.True(allowed == 0 || !answers.Contains("not answered anything"), $"seed {seed}: {answers}");
        }
    }

    /// <summary>
    /// Two accounts have a program each, and root has a third. All get new numbers from the same few, so one takes the
    /// number that another one had. The yes is for the program of the first account, whoever looks and from wherever.
    /// </summary>
    [Fact]
    public async Task AYesNeverGoesToThePortOfSomebodyElse()
    {
        (uint Account, Place Place)[] lookers =
        [
            (Mia, OnServer),
            (Tom, OnServer),
            (Root, OnServer),
            (Mia, InContainer),
        ];
        for (var seed = 0; seed < 150; seed++)
        {
            var random = new Random(seed);
            using var server = new SeenServer();
            var steps = new List<string>();
            var (hers, roots, toms) = (45000, 45001, 45002);
            // Where somebody last saw its name.
            var seen = hers;
            for (var step = 0; step < 10; step++)
            {
                if (random.Next(2) == 0)
                {
                    var numbers = Enumerable.Range(45000, 5).ToArray();
                    random.Shuffle(numbers);
                    (hers, roots, toms) = (numbers[0], numbers[1], numbers[2]);
                }

                var (account, place) = step == 0 ? lookers[0] : lookers[random.Next(lookers.Length)];
                var visit = await Look(
                    server,
                    By(
                        account,
                        place,
                        new Running(Mia, Udp("game", hers)),
                        new Running(Root, Udp("other", roots)),
                        new Running(Tom, Udp("chat", toms))
                    )
                );
                var open = Ports(visit);
                var quiet = Numbers(open.Where(r => r.StatusId == FindingRecord.Answered)).ToHashSet();
                steps.Add($"{account} {place} game {hers} other {roots} chat {toms}, quiet {string.Join(' ', quiet)}");
                var said = $"seed {seed}: {string.Join("; ", steps)}\n{visit.Note}";
                Assert.True(new[] { hers, roots, toms }.Order().SequenceEqual(Numbers(open).Order()), said);
                var seesHers = place == OnServer && account != Tom;
                seen = seesHers ? hers : seen;
                if (step == 0)
                {
                    await server.Answer(open.Single(r => PortList.In(r).Numbers.Contains($"{hers}")), "intended");
                    continue;
                }

                // Never on the port of another account. And without a name only where we saw it last.
                Assert.True(quiet.IsSubsetOf([hers]), said);
                Assert.True(quiet.Contains(hers) == (hers == seen), said);
                Assert.True(server.PutAway().Count == 0, said);
            }
        }
    }

    /// <summary>What somebody who read every note so far knows of the program on a port. "" for nothing at all.</summary>
    /// <param name="Owner">The account that opened the port when somebody last could read it.</param>
    /// <param name="IsOver">It is known not to be there any more.</param>
    private sealed record Known(string Program, uint? Owner, bool IsOver);

    /// <summary>
    /// Root, two accounts, a container, and one with numbers of its own. The port passes from one program to the other. A
    /// yes holds exactly as long as we know no other than when it was given.
    /// </summary>
    [Theory]
    [InlineData("tcp", 8099)]
    [InlineData("udp", 8099)]
    [InlineData("tcp", 45999)]
    [InlineData("tcp", 5432)]
    public async Task AYesHoldsAsLongAsWeKnowNoOther(string proto, int port)
    {
        (string Program, uint Owner)[] holders = [("alpha", Root), ("alpha", Mia), ("beta", Mia), ("beta", Tom)];
        (uint Account, Place Place)[] lookers =
        [
            (Root, OnServer),
            (Mia, OnServer),
            (Tom, OnServer),
            (Mia, InContainer),
            (Mia, WithOwnNumbers),
        ];
        for (var seed = 0; seed < 40; seed++)
        {
            var random = new Random(seed * 1000 + port);
            using var server = new SeenServer();
            var steps = new List<string>();
            var holder = holders[random.Next(holders.Length)];
            Known known = new("", null, false);
            Known? given = null;
            for (var step = 0; step < 12; step++)
            {
                if (random.Next(3) == 0)
                {
                    holder = holders[random.Next(holders.Length)];
                }

                var (account, place) = lookers[random.Next(lookers.Length)];
                var visit = await Look(
                    server,
                    By(
                        account,
                        place,
                        new Running(holder.Owner, new Listener(proto, "0.0.0.0", port, "", holder.Program, 0))
                    )
                );
                var owner = place.ReadsOwners ? holder.Owner : known.Owner;
                known =
                    place.SeesPrograms && (account == Root || holder.Owner == account)
                        ? new(holder.Program, owner, false)
                        : new(
                            known.Program,
                            owner,
                            known.IsOver || known.Program != "" && known.Owner is { } was && owner != was
                        );
                var record = Assert.Single(Ports(visit));
                var isQuiet = record.StatusId == FindingRecord.Answered;
                steps.Add($"{account} {place} \"{holder}\" {(isQuiet ? "quiet" : "asks")}");
                Assert.True(
                    isQuiet
                        == (
                            given is not null
                            && (given.Program, given.IsOver) == (known.Program, known.IsOver)
                            && (given.Owner is null || given.Owner == known.Owner)
                        ),
                    $"seed {seed}: {string.Join("; ", steps)}\n{visit.Note}"
                );
                if (!isQuiet && random.Next(2) == 0)
                {
                    await server.Answer(record, "intended");
                    given = known;
                    steps.Add("yes");
                }
            }
        }
    }

    /// <summary>Devices come, go and cannot be read, and root and a user look in turn. A yes ends with the last device that its sentence named.</summary>
    [Theory]
    [InlineData(51820)]
    [InlineData(5353)]
    [InlineData(45999)]
    public async Task AYesEndsWithItsDeviceAndNoEarlier(int port)
    {
        Device[] all = [new("wg0", "wireguard"), new("wg1", "wireguard"), new("vx0", "vxlan")];
        for (var seed = 0; seed < 40; seed++)
        {
            var random = new Random(seed * 1000 + port);
            using var server = new SeenServer();
            var steps = new List<string>();
            Device[] up = [];
            string[]? lastUp = null;
            string[]? given = null;
            for (var step = 0; step < 10; step++)
            {
                if (random.Next(2) == 0)
                {
                    up = [.. all.Where(_ => random.Next(2) == 0)];
                }

                var (root, isRead) = (random.Next(2) == 0, random.Next(4) > 0);
                // One more port than devices, now and then: the sentence is another one then, and the yes is not.
                Listener[] more = random.Next(3) == 0 ? [Udp("", 1194), Udp("", 1195), Udp("", 1196)] : [];
                var visit = await Look(server, Seen(root, isRead ? up : null, [Udp("", port), .. more]));
                lastUp = isRead ? [.. up.Select(d => d.Name)] : lastUp;
                var record = Assert.Single(Ports(visit), r => PortList.In(r).Numbers.Contains($"{port}"));
                var isQuiet = record.StatusId == FindingRecord.Answered;
                steps.Add(
                    $"{(root ? "root" : "user")} {(isRead ? string.Join(' ', up.Select(d => d.Name)) : "not read")} and {more.Length} {(isQuiet ? "quiet" : "asks")}"
                );
                Assert.True(
                    isQuiet
                        == (
                            given is not null && (given.Length == 0 || lastUp is null || given.Intersect(lastUp).Any())
                        ),
                    $"seed {seed}: {string.Join("; ", steps)}\n{visit.Note}"
                );
                if (!isQuiet && random.Next(2) == 0)
                {
                    await server.Answer(record, "intended");
                    var facts = ReachFacts.Of(record);
                    given = facts.GetValueOrDefault(RuleTable.Devices)?.Split(", ") ?? [];
                    steps.Add($"yes with {string.Join(' ', given)}");
                }
            }
        }
    }

    private static IEnumerable<int> Numbers(IEnumerable<FindingRecord> records) =>
        records.SelectMany(r => PortList.In(r).Numbers).Select(int.Parse);
}
