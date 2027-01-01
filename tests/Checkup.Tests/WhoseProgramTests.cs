using Checkup.Probes;
using Checkup.Records;
using Checkup.Rules;
using Checkup.Run;
using Checkup.Tests.Support;
using static Checkup.Tests.ComesAndGoesTests;
using static Checkup.Tests.SamePortTests;

namespace Checkup.Tests;

/// <summary>
/// The kernel tells everybody which account opened a port, also who does not see the program. So a program is somebody
/// else's only when another account opened the port. That we do not see a name says nothing.
/// </summary>
public class WhoseProgramTests
{
    internal const uint Root = 0,
        Mia = 1000,
        Tom = 1001;

    /// <summary>A program that runs and has a port.</summary>
    /// <param name="IsHidden">It has a right that its account has not, so Linux names it to root only.</param>
    internal sealed record Running(uint Owner, Listener Port, bool IsHidden = false);

    /// <summary>What one looks from: the server itself, or a container on its network that sees no program.</summary>
    /// <param name="ReadsOwners">The numbers of accounts that it reads are those of the server.</param>
    internal sealed record Place(bool SeesPrograms, bool ReadsOwners);

    internal static readonly Place OnServer = new(true, true),
        InContainer = new(false, true),
        WithOwnNumbers = new(false, false),
        // As every record from before we read the account.
        Before = new(true, false);

    internal static Observation[] By(uint who, Place place, params Running[] all) =>
        LooksAs(
            who,
            Seen(
                who == Root && place.SeesPrograms,
                [],
                [
                    .. all.Select(r =>
                        r.Port with
                        {
                            Process =
                                place.SeesPrograms && (who == Root || who == r.Owner && !r.IsHidden)
                                    ? r.Port.Process
                                    : "",
                            SocketUid = place.ReadsOwners ? r.Owner : null,
                        }
                    ),
                ]
            )
        );

    private static Observation[] LooksAs(uint _, Observation[] seen) => seen;

    private static Observation[] ByRoot(params Running[] all) => By(Root, OnServer, all);

    private static Observation[] ByMia(params Running[] all) => By(Mia, OnServer, all);

    private static Observation[] ByTom(params Running[] all) => By(Tom, OnServer, all);

    private static string Flat(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static FindingRecord On(Visit visit, int port) => Assert.Single(Open(visit, $"{port}"));

    private static bool IsAnswered(FindingRecord r) => r.StatusId == FindingRecord.Answered;

    private static Listener Of(string proto, string program, int port) => new(proto, "0.0.0.0", port, "", program, 0);

    private const string NotSeen = "This time we could not see which program it is.",
        SomethingElse = "something else has";

    // ---- the same account, and no name ----

    /// <summary>setcap, or AmbientCapabilities= of a unit: Linux keeps mia out of her own program. Nothing else has the port.</summary>
    [Theory]
    [InlineData("tcp", 8099)]
    [InlineData("udp", 8099)]
    [InlineData("udp", 39991)]
    public async Task AProgramWithARightOfItsOwnIsStillHers(string proto, int port)
    {
        using var server = new SeenServer();
        var node = new Running(Mia, Of(proto, "node", port));
        await server.Answer(On(await server.Visit(ByMia(node)), port), "intended", "mine");
        for (var i = 0; i < 2; i++)
        {
            var visit = await server.Visit(ByMia(node with { IsHidden = true }));
            Assert.True(IsAnswered(On(visit, port)), visit.Note);
            Assert.Contains(NotSeen, Flat(Part(visit, Told)));
            Assert.DoesNotContain(SomethingElse, visit.Note, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Empty(server.PutAway());
        Assert.True(IsAnswered(On(await server.Visit(ByRoot(node)), port)));
        Assert.True(IsAnswered(On(await server.Visit(ByMia(node)), port)));
    }

    /// <summary>It starts again with that right, and the system picks another number. It may be this one, so nobody calls it gone.</summary>
    [Fact]
    public async Task AProgramWithARightOfItsOwnAndANewNumberIsNotGone()
    {
        using var server = new SeenServer();
        await server.Answer(On(await server.Visit(ByMia(new Running(Mia, Udp("game", 39756)))), 39756), "intended");
        var visit = await server.Visit(ByMia(new Running(Mia, Udp("game", 40100), IsHidden: true)));
        Assert.Contains("We could not check this one again", Flat(Part(visit, Told)));
        Assert.Empty(server.PutAway());
        Assert.True(IsAnswered(On(await server.Visit(ByMia(new Running(Mia, Udp("game", 40100)))), 40100)));
    }

    /// <summary>
    /// A container on the network of the server, with its programs or without them, whoever looks there: it sees no name.
    /// Both programs run from the beginning to the end.
    /// </summary>
    [Theory]
    [InlineData(Mia, true)]
    [InlineData(Root, true)]
    [InlineData(Mia, false)]
    [InlineData(Root, false)]
    public async Task WhoLooksFromAContainerTakesNoYesAway(uint who, bool readsOwners)
    {
        using var server = new SeenServer();
        Running[] all = [new(Mia, Udp("game", 39756)), new(Mia, Tcp("node", 8099))];
        var then = await server.Visit(ByMia(all));
        await server.Answer(On(then, 39756), "intended");
        await server.Answer(On(then, 8099), "intended");
        var visit = await server.Visit(By(who, readsOwners ? InContainer : WithOwnNumbers, all));
        Assert.True(IsAnswered(On(visit, 39756)), visit.Note);
        Assert.True(IsAnswered(On(visit, 8099)), visit.Note);
        Assert.DoesNotContain(SomethingElse, visit.Note, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(server.PutAway());
        visit = await server.Visit(ByMia(all));
        Assert.Contains("Things that are yours to decide: 0.", visit.Note);
    }

    /// <summary>Two containers on one network, and root in each. The second one has a program of that name too, of root or of another account.</summary>
    [Theory]
    [InlineData(Root)]
    [InlineData(Mia)]
    public async Task RootInAnotherContainerDoesNotTakeTheYes(uint owner)
    {
        using var server = new SeenServer();
        var (one, two) = (new Running(Root, Udp("game", 39756)), new Running(owner, Udp("game", 40100)));
        static Observation[] Inside(Running hers, Running others) =>
            Seen(
                false,
                [],
                hers.Port with
                {
                    SocketUid = hers.Owner,
                },
                others.Port with
                {
                    SocketUid = others.Owner,
                    Process = "",
                }
            );
        await server.Answer(On(await server.Visit(Inside(one, two)), 39756), "intended", "mine");
        for (var i = 0; i < 2; i++)
        {
            var visit = await server.Visit(Inside(two, one));
            Assert.True(IsAnswered(On(visit, 39756)), visit.Note);
            Assert.False(IsAnswered(On(visit, 40100)), visit.Note);
            visit = await server.Visit(Inside(one, two));
            Assert.True(IsAnswered(On(visit, 39756)), visit.Note);
            Assert.False(IsAnswered(On(visit, 40100)), visit.Note);
        }

        Assert.Empty(server.PutAway());
    }

    /// <summary>
    /// A visit that could not read who opened the ports knows nothing that takes an answer away. What an earlier one knew
    /// of it goes on, also over several such visits.
    /// </summary>
    [Fact]
    public async Task WhoCannotReadTheAccountSaysNothingOfIt()
    {
        using var server = new SeenServer();
        Running hers = new(Mia, Tcp("shop", 8099)),
            roots = new(Root, Tcp("shop", 8099));
        await server.Answer(On(await server.Visit(ByMia(hers)), 8099), "intended");
        for (var i = 0; i < 2; i++)
        {
            var visit = await server.Visit(By(Tom, WithOwnNumbers, roots));
            Assert.True(IsAnswered(On(visit, 8099)), visit.Note);
            Assert.DoesNotContain(SomethingElse, visit.Note, StringComparison.OrdinalIgnoreCase);
        }

        Assert.False(IsAnswered(On(await server.Visit(ByTom(roots)), 8099)));
    }

    // ---- another account ----

    private const string NotHers =
        "On 5 March 2030 we saw player there. Since then another account has opened the port, so something else has it. We could not see which program it is.";

    /// <summary>mia says yes for a program of hers. It stops, and root's program takes the port. Everybody who looks knows it.</summary>
    [Theory]
    [InlineData("tcp")]
    [InlineData("udp")]
    public async Task HerYesIsNotForTheProgramThatCameAfterHers(string proto)
    {
        Func<Running[], Observation[]>[] lookers =
        [
            ByMia,
            ByTom,
            all => By(Tom, InContainer, all),
            all => By(Root, InContainer, all),
        ];
        foreach (var others in lookers)
        {
            using var server = new SeenServer();
            Running hers = new(Mia, Of(proto, "player", 8099)),
                roots = new(Root, Of(proto, "other", 8099));
            await server.Answer(On(await server.Visit(ByMia(hers)), 8099), "intended", "my own");
            for (var i = 0; i < 2; i++)
            {
                var visit = await server.Visit(others([roots]));
                Assert.Contains("Things that are yours to decide: 1.", visit.Note);
                var yours = Flat(Part(visit, Yours));
                Assert.Contains("because \"my own\"", yours);
                Assert.Contains($"Then: player. {NotHers}", yours);
            }

            // Hers is back, and her yes was for that one.
            Assert.True(IsAnswered(On(await server.Visit(ByMia(hers)), 8099)));
        }
    }

    /// <summary>The name is the same, and it is somebody else's program. The note says what is another one now.</summary>
    [Theory]
    [InlineData("tcp")]
    [InlineData("udp")]
    public async Task TheSameNameOfAnotherAccountIsAnotherProgram(string proto)
    {
        using var server = new SeenServer();
        Running hers = new(Mia, Of(proto, "game", 8099)),
            roots = new(Root, Of(proto, "game", 8099));
        var said = await server.Answer(On(await server.Visit(ByRoot(hers)), 8099), "intended");
        Assert.Contains("another account opens it", said);
        var visit = await server.Visit(ByRoot(roots));
        Assert.False(IsAnswered(On(visit, 8099)));
        Assert.Contains(
            "Then: the account with the number 1000 opened it. Now: root opened it.",
            Flat(Part(visit, Yours))
        );
        Assert.True(IsAnswered(On(await server.Visit(ByRoot(hers)), 8099)));
    }

    /// <summary>Another program is reason enough. That its account is another one too is not said beside it.</summary>
    [Fact]
    public async Task AnotherProgramIsOneChangeAndNotTwo()
    {
        using var server = new SeenServer();
        await server.Answer(On(await server.Visit(ByRoot(new Running(Mia, Tcp("game", 8099)))), 8099), "intended");
        var yours = Flat(Part(await server.Visit(ByRoot(new Running(Tom, Tcp("chat", 8099)))), Yours));
        Assert.Contains("Then: game. Now: chat.", yours);
        Assert.DoesNotContain("opened it", yours);
    }

    /// <summary>Nobody ever saw the program. The yes is for the one that was there, and another account is another one.</summary>
    [Fact]
    public async Task APortWithoutANameAsksWhenAnotherAccountOpensIt()
    {
        using var server = new SeenServer();
        await server.Answer(On(await server.Visit(ByTom(new Running(Mia, Tcp("game", 8099)))), 8099), "intended");
        Assert.True(IsAnswered(On(await server.Visit(ByTom(new Running(Mia, Tcp("chat", 8099)))), 8099)));
        var visit = await server.Visit(ByTom(new Running(Root, Tcp("game", 8099))));
        Assert.False(IsAnswered(On(visit, 8099)));
        Assert.Contains("Now: root opened it.", Flat(Part(visit, Yours)));
    }

    /// <summary>A new yes is for whatever is there now, and not for hers.</summary>
    [Fact]
    public async Task ANewYesIsForWhateverIsThereNow()
    {
        using var server = new SeenServer();
        Running hers = new(Mia, Tcp("player", 8099)),
            roots = new(Root, Tcp("cloudflared", 8099));
        await server.Visit(ByMia(hers));
        var said = await server.Answer(On(await server.Visit(ByMia(roots)), 8099), "intended");
        Assert.Contains("We cannot see which program holds this port", said);
        Assert.Contains("unless we see which program listens there", said);
        foreach (var look in new[] { ByMia(roots), ByTom(roots), By(Mia, InContainer, roots), ByMia(roots) })
        {
            var visit = await server.Visit(look);
            Assert.True(IsAnswered(On(visit, 8099)), visit.Note);
        }

        var back = await server.Visit(ByMia(hers));
        Assert.Contains("Then: something other than player. Now: player.", Flat(Part(back, Yours)));
        var root = await server.Visit(ByRoot(roots));
        Assert.Contains("Then: something other than player. Now: cloudflared.", Flat(Part(root, Yours)));
    }

    /// <summary>Nobody answered it. The visit says all the same what it knows.</summary>
    [Fact]
    public async Task APortThatNobodyAnsweredIsNotHersEither()
    {
        using var server = new SeenServer();
        await server.Visit(ByMia(new Running(Mia, Tcp("player", 8099)), new Running(Mia, Tcp("shop", 8098))));
        var yours = Flat(Part(await server.Visit(ByMia(new Running(Root, Tcp("x", 8099)))), Yours));
        Assert.Contains(NotHers, yours);
        using var second = new SeenServer();
        await second.Visit(ByMia(new Running(Mia, Tcp("player", 8099)), new Running(Mia, Tcp("shop", 8098))));
        yours = Flat(
            Part(await second.Visit(ByMia(new Running(Root, Tcp("x", 8099)), new Running(Root, Tcp("y", 8098)))), Yours)
        );
        Assert.Contains("On 5 March 2030 we saw player on port 8099 (tcp). Since then another account", yours);
        Assert.Contains("On 5 March 2030 we saw shop on port 8098 (tcp). Since then another account", yours);
    }

    /// <summary>
    /// A yes for a program that is no question, and then others took its port, one after the other. That the port is rated
    /// higher since then is the same news, and is not told as one more.
    /// </summary>
    [Fact]
    public async Task ThatTheProgramIsGoneIsTheOnlyReason()
    {
        using var server = new SeenServer();
        var record = On(await server.Visit(ByRoot(new Running(Root, Udp("dhclient", 68)))), 68);
        Assert.Equal(RuleTable.Low, record.SeverityId);
        await server.Answer(record, "intended");
        await server.Visit(ByRoot(new Running(Tom, Udp("nc", 68))));
        var visit = await server.Visit(ByMia(new Running(1002, Udp("socat", 68))));
        record = On(visit, 68);
        Assert.False(IsAnswered(record));
        Assert.True(record.SeverityId > RuleTable.Low);
        var yours = Flat(Part(visit, Yours));
        Assert.Contains("we saw nc there. Since then another account has opened the port", yours);
        Assert.DoesNotContain("more severe", yours);
    }

    // ---- a number that the system picked ----

    /// <summary>The system picked the number. Hers is gone, whoever has it now.</summary>
    [Fact]
    public async Task ThatSomebodyElseHasItsPickedNumberIsNoReasonToStay()
    {
        using var server = new SeenServer();
        await server.Answer(
            On(await server.Visit(ByMia(new Running(Mia, Udp("player", 46111)))), 46111),
            "intended",
            "my own"
        );
        for (var i = 0; i < 2; i++)
        {
            var visit = await server.Visit(ByMia(new Running(Root, Udp("other", 46111))));
            Assert.False(IsAnswered(On(visit, 46111)));
            var yours = Flat(Part(visit, Yours));
            Assert.Contains("You answered port 46111 (udp) for every address on 5 March 2030: intended", yours);
            Assert.Contains(
                "That was for player. Something else has the port now, and we could not see which program it is. So we ask again.",
                yours
            );
        }
    }

    /// <summary>Every port that is left is another account's. So hers is gone, whoever looks, and nobody has to guess.</summary>
    [Fact]
    public async Task WhenNoPortCanBeHersSheIsGone()
    {
        foreach (var place in new[] { OnServer, InContainer })
        {
            using var server = new SeenServer();
            await server.Answer(
                On(await server.Visit(ByMia(new Running(Mia, Udp("player", 39756)))), 39756),
                "intended"
            );
            var visit = await server.Visit(By(Tom, place, new Running(Root, Udp("other", 52990))));
            Assert.Contains("port 39756 (udp)", Flat(Part(visit, Since)));
            Assert.Single(server.PutAway());
        }
    }

    /// <summary>One of its ports is left, and somebody else took it. Or hers goes on with one, and lost the other.</summary>
    [Fact]
    public async Task OfSeveralPortsTheOneThatIsLeftIsNotHers()
    {
        using var server = new SeenServer();
        Running first = new(Mia, Udp("player", 46111)),
            second = new(Mia, Udp("player", 46112)),
            others = new(Root, Udp("other", 46112));
        await server.Answer(On(await server.Visit(ByMia(first, second)), 46111), "intended");
        var visit = await server.Visit(ByMia(first, others));
        Assert.True(IsAnswered(On(visit, 46111)));
        Assert.False(IsAnswered(On(visit, 46112)));
        visit = await server.Visit(ByMia(others));
        Assert.False(IsAnswered(On(visit, 46112)));
        Assert.Single(server.PutAway());
    }

    /// <summary>
    /// Hers starts again under another number, and a program of root takes the one it had. The yes goes with hers, and
    /// never covers the port that is somebody else's now.
    /// </summary>
    [Fact]
    public async Task TheYesGoesWithHersAndNotWithItsOldNumber()
    {
        using var server = new SeenServer();
        await server.Answer(On(await server.Visit(ByMia(new Running(Mia, Udp("game", 39756)))), 39756), "intended");
        for (var i = 0; i < 2; i++)
        {
            var visit = await server.Visit(
                ByMia(new Running(Root, Udp("other", 39756)), new Running(Mia, Udp("game", 40100)))
            );
            Assert.True(IsAnswered(On(visit, 40100)));
            Assert.False(IsAnswered(On(visit, 39756)));
            Assert.NotEqual(On(visit, 39756).FindingInfo.Uid, On(visit, 40100).FindingInfo.Uid);
            Assert.Contains("port 39756 (udp)", Flat(Part(visit, Yours)));
        }

        Assert.Empty(server.PutAway());
    }

    // ---- root and mia on one folder ----

    /// <summary>Root says yes to a program of mia's. It gets another number, while a port of root's is open. mia looks, and then root.</summary>
    [Fact]
    public async Task AVisitOfHersDoesNotPutTheYesOfRootAway()
    {
        using var server = new SeenServer();
        Running others = new(Root, Udp("other", 41000)),
            then = new(Mia, Udp("game", 39756)),
            now = new(Mia, Udp("game", 40100));
        await server.Answer(On(await server.Visit(ByRoot(then, others)), 39756), "intended");
        foreach (var look in new[] { ByMia(now, others), ByRoot(now, others), ByTom(now, others), ByRoot(now, others) })
        {
            var visit = await server.Visit(look);
            Assert.True(server.PutAway().Count == 0, visit.Note);
            Assert.DoesNotContain("game listens on port 39756", Part(visit, Since));
        }

        var last = await server.Visit(ByRoot(now, others));
        Assert.True(IsAnswered(On(last, 40100)), last.Note);
        Assert.Contains("When you answered, it was port 39756 (udp).", Flat(Part(last, Told)));
    }

    /// <summary>Two programs of two accounts with one name are two things, for root as well.</summary>
    [Fact]
    public async Task TwoProgramsOfTwoAccountsAreTwoThings()
    {
        using var server = new SeenServer();
        Running roots = new(Root, Udp("player", 45001)),
            hers = new(Mia, Udp("player", 46000));
        await server.Answer(On(await server.Visit(ByRoot(roots)), 45001), "intended");
        foreach (var look in new[] { ByMia, ByRoot, ByTom, ByMia, ByRoot })
        {
            var both = await server.Visit(look([roots, hers]));
            Assert.True(IsAnswered(On(both, 45001)), both.Note);
            // Hers is a question of its own.
            Assert.False(IsAnswered(On(both, 46000)), both.Note);
            Assert.NotEqual(On(both, 45001).FindingInfo.Uid, On(both, 46000).FindingInfo.Uid);
        }

        // Hers stops. The one of root never did.
        foreach (var look in new[] { ByMia, ByTom, ByRoot })
        {
            Assert.True(IsAnswered(On(await server.Visit(look([roots])), 45001)));
            Assert.Empty(server.PutAway());
        }
    }

    /// <summary>Hers has a yes of its own, and goes on under its new number.</summary>
    [Fact]
    public async Task EachOfTheTwoHasItsOwnAnswer()
    {
        using var server = new SeenServer();
        Running roots = new(Root, Udp("player", 45001)),
            hers = new(Mia, Udp("player", 46000)),
            later = new(Mia, Udp("player", 47000));
        await server.Answer(On(await server.Visit(ByRoot(roots)), 45001), "intended", "of root");
        await server.Answer(On(await server.Visit(ByMia(roots, hers)), 46000), "intended", "of mia");
        var both = await server.Visit(ByMia(roots, later));
        Assert.True(IsAnswered(On(both, 45001)));
        Assert.True(IsAnswered(On(both, 47000)));
        await server.Visit(ByMia(roots));
        Assert.Equal("of mia", Assert.Single(server.PutAway()).Why);
    }

    /// <summary>
    /// Each of three accounts has a program of the same name, which comes, goes and gets other numbers. Whoever looks, and
    /// from wherever: a yes is never put away while its program runs, and never goes to the port of somebody else.
    /// </summary>
    [Fact]
    public async Task InEveryOrderAYesStaysWithItsProgram()
    {
        uint[] accounts = [Root, Mia, Tom];
        for (var seed = 0; seed < 200; seed++)
        {
            var random = new Random(seed);
            using var server = new SeenServer();
            var steps = new List<string>();
            var ports = new Dictionary<uint, int>();
            // The accounts whose program has a yes, and runs since then.
            var given = new HashSet<uint>();
            var ended = 0;
            for (var step = 0; step < 10; step++)
            {
                var free = Enumerable.Range(45000, 8).ToArray();
                random.Shuffle(free);
                foreach (var (account, i) in accounts.Select((a, i) => (a, i)))
                {
                    if (random.Next(6) == 0 && ports.Remove(account))
                    {
                        ended += given.Remove(account) ? 1 : 0;
                    }
                    else if (random.Next(3) == 0 && !ports.ContainsValue(free[i]))
                    {
                        ports[account] = free[i];
                    }
                }

                Running[] all = [.. ports.Select(p => new Running(p.Key, Udp("player", p.Value)))];
                var (who, place) = (accounts[random.Next(3)], random.Next(4) == 0 ? InContainer : OnServer);
                var visit = await server.Visit(By(who, place, all));
                var open = visit
                    .Records.Where(r => r.StatusId != FindingRecord.Gone && r.StatusDetail is null)
                    .ToList();
                steps.Add($"{who} {(place == OnServer ? "" : "in a container ")}{string.Join(' ', ports)}");
                var said = $"seed {seed}: {string.Join("; ", steps)}\n{visit.Note}";
                Assert.True(
                    open.SelectMany(r => PortList.In(r).Numbers)
                        .Order()
                        .SequenceEqual(ports.Values.Order().Select(p => $"{p}")),
                    said
                );
                Assert.True(server.PutAway().Count <= ended, said);
                foreach (var (account, port) in ports)
                {
                    var its = Assert.Single(open, r => PortList.In(r).Numbers.Contains($"{port}"));
                    Assert.True(given.Contains(account) || !IsAnswered(its), said);
                    var isSeen = place == OnServer && (who == Root || who == account);
                    Assert.True(!isSeen || !given.Contains(account) || IsAnswered(its), said);
                    if (isSeen && !IsAnswered(its) && random.Next(2) == 0)
                    {
                        await server.Answer(its, "intended");
                        given.Add(account);
                        steps.Add($"yes for {account}");
                    }
                }
            }
        }
    }

    // ---- records from before we read the account ----

    /// <summary>The first visit that reads the account finds the same things again, under the same ids and with their answers.</summary>
    [Fact]
    public async Task ARecordWithoutTheAccountGoesOn()
    {
        using var server = new SeenServer();
        Running[] all =
        [
            new(Mia, Udp("game", 39756)),
            new(Mia, Tcp("shop", 8099)),
            new(Root, Udp("cloudflared", 45001)),
            new(Tom, Udp("chat", 47000)),
        ];
        var then = await server.Visit(By(Root, Before, all));
        foreach (var r in then.Records)
        {
            Assert.DoesNotContain(RuleTable.SocketUid, ReachFacts.Of(r).Keys);
            await server.Answer(r, "intended");
        }

        foreach (var look in new[] { ByMia(all), ByRoot(all), ByTom(all) })
        {
            var visit = await server.Visit(look);
            Assert.All(visit.Records, r => Assert.True(IsAnswered(r), visit.Note));
            Assert.Equal(
                then.Records.Select(r => r.FindingInfo.Uid).Order(),
                visit.Records.Select(r => r.FindingInfo.Uid).Order()
            );
        }

        Assert.Empty(server.PutAway());
    }

    /// <summary>
    /// Root saw two programs of one name as one, and said yes. Now they are two. The yes stays with one of them, and the
    /// other one is a question.
    /// </summary>
    [Fact]
    public async Task OneFindingOfTwoProgramsBecomesTwo()
    {
        using var server = new SeenServer();
        Running[] both = [new(Root, Udp("player", 45001)), new(Mia, Udp("player", 46000))];
        var then = Assert.Single((await server.Visit(By(Root, Before, both))).Records);
        await server.Answer(then, "intended");
        for (var i = 0; i < 2; i++)
        {
            var visit = await server.Visit(ByRoot(both));
            Assert.Equal(2, visit.Records.DistinctBy(r => r.FindingInfo.Uid).Count());
            Assert.Equal(then.FindingInfo.Uid, Assert.Single(visit.Records, IsAnswered).FindingInfo.Uid);
            Assert.Empty(server.PutAway());
        }
    }

    /// <summary>The same, and who looks now sees no name. The two ports are of two accounts, so the finding names none.</summary>
    [Fact]
    public async Task AFindingOfTwoAccountsNamesNeither()
    {
        using var server = new SeenServer();
        Running[] both = [new(Root, Udp("player", 45001)), new(Mia, Udp("player", 46000))];
        await server.Answer(Assert.Single((await server.Visit(By(Root, Before, both))).Records), "intended");
        var visit = await server.Visit(ByTom(both));
        var record = Assert.Single(visit.Records);
        Assert.True(IsAnswered(record));
        Assert.DoesNotContain("socket_uid", ReachFacts.Of(record).Keys);
    }

    /// <summary>
    /// A visit that could not read which numbers the system hands out calls the port by its number. That finding goes on
    /// with the program, and not with one of the same name that another account started.
    /// </summary>
    [Theory]
    [InlineData(Mia, true)]
    [InlineData(Root, false)]
    public async Task AFindingUnderItsNumberGoesOnWithItsOwnProgram(uint owner, bool holds)
    {
        using var server = new SeenServer();
        var byNumber = ByRoot(new Running(Mia, Udp("game", 46000)))
            .Select(o => o with { Data = (Listeners)o.Data! with { HandedOut = null } });
        var then = Assert.Single((await server.Visit(byNumber)).Records);
        Assert.Equal("udp/0.0.0.0/46000", then.Resources[0].Uid);
        await server.Answer(then, "intended");
        var record = On(await server.Visit(ByRoot(new Running(owner, Udp("game", 47000)))), 47000);
        Assert.Equal(holds, IsAnswered(record));
        Assert.Equal(holds, record.FindingInfo.Uid == then.FindingInfo.Uid);
    }

    /// <summary>Two findings of one name are left from such a time, and one program. The one with the yes goes on, whatever its number is.</summary>
    [Theory]
    [InlineData(45001, 46000)]
    [InlineData(46000, 45001)]
    [InlineData(45001, 47000)]
    public async Task OfTwoFindingsTheAnsweredOneGoesOn(int answered, int left)
    {
        using var server = new SeenServer();
        await server.Visit(By(Root, Before, new Running(Root, Udp("player", 45001))));
        var both = await server.Visit(
            By(Mia, Before, new Running(Root, Udp("player", 45001)), new Running(Mia, Udp("player", 46000)))
        );
        Assert.NotEqual(On(both, 45001).FindingInfo.Uid, On(both, 46000).FindingInfo.Uid);
        await server.Answer(On(both, answered), "intended");
        var visit = await server.Visit(ByRoot(new Running(Mia, Udp("player", left))));
        Assert.True(IsAnswered(On(visit, left)), visit.Note);
        Assert.Empty(server.PutAway());
    }

    /// <summary>Both have a yes. The one that had this number goes on, and only the other one is put away.</summary>
    [Theory]
    [InlineData(45001, "of root")]
    [InlineData(46000, "of mia")]
    public async Task OfTwoAnsweredOnesTheOneWithThisNumberGoesOn(int left, string why)
    {
        using var server = new SeenServer();
        await server.Answer(
            On(await server.Visit(By(Root, Before, new Running(Root, Udp("player", 45001)))), 45001),
            "intended",
            "of root"
        );
        var both = await server.Visit(
            By(Mia, Before, new Running(Root, Udp("player", 45001)), new Running(Mia, Udp("player", 46000)))
        );
        await server.Answer(On(both, 46000), "intended", "of mia");
        var visit = await server.Visit(ByRoot(new Running(Mia, Udp("player", left))));
        Assert.Contains("You answered on", Flat(Part(visit, Told)));
        Assert.Contains(why, Flat(Part(visit, Told)));
        Assert.NotEqual(why, Assert.Single(server.PutAway()).Why);
    }

    // ---- where it comes from ----

    private const string Head =
        "  sl  local_address rem_address   st tx_queue rx_queue tr tm->when retrnsmt   uid  timeout inode\n";

    /// <summary>A line as the kernel writes it.</summary>
    private static string Line(string local, string state, string account) =>
        $"   0: {local} 00000000:0000 {state} 00000000:00000000 00:00000000 00000000 {account, 5}        0 92571132 1 0000000000000000 100 0 0 10 0\n";

    private static async Task<Listeners> Look(TempTree tree, string tcp, string udp = "") =>
        Assert.IsType<Listeners>(
            (
                await new HostListeners(() => new Dictionary<string, string>()).RunAsync(
                    new ProbeEnv(
                        new FakeRunner([])
                            .With("ss.tcp", FakeRunner.Result(RunOutcome.Ok, tcp))
                            .With("ss.udp", FakeRunner.Result(RunOutcome.Ok, udp)),
                        new FixedClock(),
                        tree.Root,
                        "/nonexistent.sock",
                        null
                    ),
                    TestContext.Current.CancellationToken
                )
            ).Data
        );

    private const string OnServersNumbers = "user:[4026531837]";

    private static uint?[] Owners(Listeners seen) => [.. seen.Items.Select(i => i.SocketUid)];

    /// <summary>Four files, two ways to write an address, and "*" for both families.</summary>
    [Fact]
    public async Task TheProbeReadsWhoOpenedAPort()
    {
        using var tree = new TempTree();
        tree.Link("proc/self/ns/user", OnServersNumbers);
        tree.Add(
            "proc/net/tcp",
            Head
                + Line("00000000:0016", "0A", "0")
                + Line("0100007F:1F90", "0A", "1000")
                // An open connection, from the same port. Who has it says nothing of who listens.
                + Line("00000000:01BB", "01", "33")
        );
        tree.Add(
            "proc/net/tcp6",
            Head
                + Line("00000000000000000000000000000000:0050", "0A", "33")
                + Line("B80D0120000000000000000001000000:2328", "0A", "1001")
        );
        tree.Add("proc/net/udp", Head + Line("00000000:9B4C", "07", "1000") + Line("00000000:9B4D", "01", "1000"));
        tree.Add("proc/net/udp6", Head + Line("00000000000000000000000000000000:14E9", "07", "107"));
        var seen = await Look(
            tree,
            """
            LISTEN 0 64 0.0.0.0:22 0.0.0.0:*
            LISTEN 0 64 127.0.0.1:8080 0.0.0.0:*
            LISTEN 0 64 0.0.0.0:443 0.0.0.0:*
            LISTEN 0 64 *:80 *:*
            LISTEN 0 64 [2001:db8::1]:9000 [::]:*

            """,
            """
            UNCONN 0 0 0.0.0.0:39756 0.0.0.0:*
            UNCONN 0 0 0.0.0.0:39757 0.0.0.0:*
            UNCONN 0 0 *:5353 *:*

            """
        );
        Assert.Equal([0u, 1000u, null, 33u, 1001u, 1000u, null, 107u], Owners(seen));
    }

    /// <summary>Two accounts share a port. Neither of them is the one, so both are kept.</summary>
    [Fact]
    public async Task OfAPortWithTwoOwnersWeKeepBoth()
    {
        using var tree = new TempTree();
        tree.Link("proc/self/ns/user", OnServersNumbers);
        tree.Add("proc/net/udp", Head + Line("00000000:14E9", "07", "1000") + Line("00000000:14E9", "07", "107"));
        var seen = await Look(tree, "", "UNCONN 0 0 0.0.0.0:5353 0.0.0.0:*\n");
        Assert.Equal([null], Owners(seen));
        Assert.Equal([107u, 1000u], Assert.Single(seen.Items).SharedBy!.Select(o => o.Uid!.Value));
    }

    /// <summary>In a container with numbers of its own the same account has another one, so we read none. Nor when we cannot tell.</summary>
    [Theory]
    [InlineData(OnServersNumbers, true)]
    [InlineData("user:[4026532201]", false)]
    [InlineData(null, false)]
    public async Task OnlyTheNumbersOfTheServerCount(string? numbers, bool isRead)
    {
        using var tree = new TempTree();
        if (numbers is not null)
        {
            tree.Link("proc/self/ns/user", numbers);
        }

        tree.Add("proc/net/tcp", Head + Line("00000000:0016", "0A", "65534"));
        Assert.Equal([isRead ? 65534u : null], Owners(await Look(tree, "LISTEN 0 64 0.0.0.0:22 0.0.0.0:*\n")));
    }

    /// <summary>A line that is not as it should be, or a file that is not there: no owner, and the port is there all the same.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("nonsense")]
    [InlineData("0: 00000000:0016 00000000:0000 0A 0:0 0:0 0\n")]
    [InlineData("0: 00000000:0016 00000000:0000 0A 0:0 0:0 0 -1 0 1\n")]
    [InlineData("0: 00000000:0016 00000000:0000 0A 0:0 0:0 0 4294967296 0 1\n")]
    [InlineData("0: 0000000:0016 00000000:0000 0A 0:0 0:0 0 0 0 1\n")]
    [InlineData("0: 0000000G:0016 00000000:0000 0A 0:0 0:0 0 0 0 1\n")]
    [InlineData("0: 00000000:10016 00000000:0000 0A 0:0 0:0 0 0 0 1\n")]
    [InlineData("0: 00000000 00000000:0000 0A 0:0 0:0 0 0 0 1\n")]
    [InlineData(null)]
    public async Task ADamagedLineNamesNobody(string? line)
    {
        using var tree = new TempTree();
        tree.Link("proc/self/ns/user", OnServersNumbers);
        if (line is not null)
        {
            tree.Add("proc/net/tcp", Head + line);
        }

        Assert.Equal([null], Owners(await Look(tree, "LISTEN 0 64 0.0.0.0:22 0.0.0.0:*\n")));
    }

    /// <summary>What the kernel of this machine says, held against a port that we opened ourselves.</summary>
    [Fact]
    public async Task TheKernelOfThisMachineSaysThatOursIsOurs()
    {
        using var udp = new System.Net.Sockets.UdpClient(0);
        using var tcp = new System.Net.Sockets.TcpListener(System.Net.IPAddress.IPv6Loopback, 0);
        Assert.SkipWhen(!System.Net.Sockets.Socket.OSSupportsIPv6, "no IPv6 here");
        tcp.Start();
        var ports = (
            Udp: ((System.Net.IPEndPoint)udp.Client.LocalEndPoint!).Port,
            Tcp: ((System.Net.IPEndPoint)tcp.LocalEndpoint).Port
        );
        using var tree = new TempTree();
        tree.Link("proc/self/ns/user", OnServersNumbers);
        foreach (var file in new[] { "tcp", "tcp6", "udp", "udp6" })
        {
            tree.Add(
                $"proc/net/{file}",
                await File.ReadAllTextAsync($"/proc/net/{file}", TestContext.Current.CancellationToken)
            );
        }

        var seen = await Look(
            tree,
            $"LISTEN 0 64 [::1]:{ports.Tcp} [::]:*\n",
            $"UNCONN 0 0 0.0.0.0:{ports.Udp} 0.0.0.0:*\n"
        );
        Assert.All(Owners(seen), o => Assert.Equal(FileStat.OwnUser(), o));
    }

    /// <summary>The record has the account as a fact. When a visit cannot read it, the last one that could still counts, and says so.</summary>
    [Fact]
    public async Task TheRecordSaysWhoOpenedIt()
    {
        using var server = new SeenServer();
        var hers = new Running(Mia, Tcp("player", 8099));
        IReadOnlyDictionary<string, string> Facts(Visit v) => ReachFacts.Of(On(v, 8099));
        Assert.Equal("1000", Facts(await server.Visit(ByMia(hers)))["socket_uid"]);
        for (var i = 0; i < 2; i++)
        {
            var facts = Facts(await server.Visit(By(Mia, WithOwnNumbers, hers)));
            Assert.False(facts.ContainsKey("socket_uid"));
            Assert.Equal("1000", facts["socket_uid_last_seen"]);
        }

        var now = Facts(await server.Visit(ByRoot(new Running(Root, Tcp("player", 8099)))));
        Assert.Equal("0", now["socket_uid"]);
        Assert.False(now.ContainsKey("socket_uid_last_seen"));
    }
}
