using Checkup.Answers;
using Checkup.Notes;
using Checkup.Probes;
using Checkup.Records;
using Checkup.Tests.Support;

namespace Checkup.Tests;

/// <summary>What we see comes and goes: the name of a program, a site, a file we may read. That is no news, and no reason to ask twice.</summary>
public class ComesAndGoesTests
{
    internal const string Yours = "Yours to decide",
        Told = "What you told us",
        Since = "Since the last visit";

    internal static Observation[] Ports(params (string Address, int Port, string Program)[] ports) =>
        [
            Build.Seen(
                "host.listeners",
                new Listeners([.. ports.Select(p => new Listener("tcp", p.Address, p.Port, "", p.Program, 0))], true)
                {
                    HasPublicIPv4 = true,
                }
            ),
        ];

    internal static Observation[] Player(string name) => Ports(("0.0.0.0", 8096, name));

    /// <param name="shut">The files that we could not read.</param>
    internal static Observation[] Web(string[] shut, params (string Name, string To)[] sites) =>
        [
            Build.Seen(
                "web",
                new WebState(
                    "www-data",
                    [.. sites.Select(s => new Site([s.Name], ["443 ssl"], [s.To], true, "/etc/nginx/x"))],
                    [],
                    shut
                )
            ),
        ];

    internal static readonly Observation[] NoWeb = [Build.Blind("web", Sight.Failed, "it took too long")];
    internal static readonly Observation[] NoSs = [Build.Blind("host.listeners", Sight.ToolMissing, "ss is not here")];
    internal static readonly Observation[] NoDocker = [Build.Blind("docker", Sight.Failed, "Docker gave no answer")];

    internal static readonly (string, string) Shop = ("shop.example.org", "127.0.0.1:9999");

    internal static Container Inside(string name = "shop", string address = "127.0.0.1", int port = 9999) =>
        Build.Container(name, published: [new(address, port, 80, "tcp")]);

    /// <summary>A container with a critical hole that only a site leads to.</summary>
    internal static readonly Observation[] Holed =
    [
        .. Build.Listeners(("tcp", "0.0.0.0", 443), ("tcp", "127.0.0.1", 9999)),
        .. Build.Docker(Inside()),
        .. Build.Holes(Build.HolesIn("shop", criticalFix: 1)),
    ];

    internal static FindingRecord Its(Visit visit, string rule) =>
        Assert.Single(visit.Records, r => r.FindingInfo.Analytic.Uid == rule && r.StatusId != FindingRecord.Gone);

    internal static IReadOnlyDictionary<string, string> Facts(FindingRecord r) => r.Unmapped.Ours.Evidence[0].Facts;

    internal static string Part(Visit visit, string heading) => CheckupTests.Section(visit.Note, heading);

    // ---- a question is asked once ----

    public enum Answers
    {
        BeforeTheNextVisit,
        OnlyTheFirst,
        AfterAVisitThatSawLess,
    }

    /// <summary>How often he is asked. One that stays open is one question.</summary>
    private static async Task<int> Questions(string rule, int visits, Answers when, Func<int, Observation[]?> more)
    {
        using var server = new SeenServer();
        var (questions, isOpen, answered) = (0, false, 0);
        var less = rule == "R-HOLE-01" ? [.. Holed, .. Web([])] : Player("");
        for (var i = 0; i < visits; i++)
        {
            var seen = more(i);
            var record = Its(await server.Visit(seen ?? less), rule);
            var isAsked = record.StatusId != FindingRecord.Answered;
            Assert.True(isAsked || !isOpen, $"the question went away by itself on visit {i + 1}");
            questions += isAsked && !isOpen ? 1 : 0;
            isOpen = isAsked;
            if (
                isAsked
                && when switch
                {
                    Answers.OnlyTheFirst => answered == 0,
                    Answers.AfterAVisitThatSawLess => seen is null,
                    _ => true,
                }
            )
            {
                await server.Answer(record, "intended");
                (isOpen, answered) = (false, answered + 1);
            }
        }

        return questions;
    }

    /// <summary>Ten visits, and ss names the program every other time.</summary>
    [Theory]
    [InlineData(Answers.BeforeTheNextVisit, 0)]
    [InlineData(Answers.BeforeTheNextVisit, 1)]
    [InlineData(Answers.OnlyTheFirst, 0)]
    [InlineData(Answers.OnlyTheFirst, 1)]
    [InlineData(Answers.AfterAVisitThatSawLess, 0)]
    [InlineData(Answers.AfterAVisitThatSawLess, 1)]
    public async Task ANameThatComesAndGoesAsksAtMostTwice(Answers when, int first) =>
        Assert.InRange(await Questions("R-REACH-02", 10, when, i => i % 2 == first ? Player("player") : null), 1, 2);

    [Theory]
    [InlineData(Answers.BeforeTheNextVisit, 0)]
    [InlineData(Answers.BeforeTheNextVisit, 1)]
    [InlineData(Answers.OnlyTheFirst, 0)]
    [InlineData(Answers.OnlyTheFirst, 1)]
    [InlineData(Answers.AfterAVisitThatSawLess, 0)]
    [InlineData(Answers.AfterAVisitThatSawLess, 1)]
    public async Task ASiteThatComesAndGoesAsksAtMostTwice(Answers when, int first) =>
        Assert.InRange(
            await Questions("R-HOLE-01", 8, when, i => i % 2 == first ? [.. Holed, .. Web([], Shop)] : null),
            1,
            2
        );

    [Fact]
    public async Task AnotherNameThanTheLastOneSeenAsksAgain()
    {
        using var server = new SeenServer();
        await server.Answer(Its(await server.Visit(Player("player")), "R-REACH-02"), "intended");
        Assert.Equal(FindingRecord.Answered, Its(await server.Visit(Player("")), "R-REACH-02").StatusId);
        var asked = await server.Visit(Player("miner"));
        Assert.Contains("Then: player. Now: miner.", Part(asked, Yours));

        // It stays open, and says that the name is the one we saw last.
        var open = await server.Visit(Player(""));
        Assert.Contains(
            "Then: player. On 7 March 2030 we saw miner there. This time we could not see which program it is.",
            Part(open, Yours)
        );
        Assert.DoesNotContain("miner listens", Part(open, Yours)); // the title says what this visit saw
        Schema.AssertValid(Its(open, "R-REACH-02"));

        // Answered now, the answer is for that one, and the command says so.
        var said = await server.Answer(Its(open, "R-REACH-02"), "intended");
        Assert.Contains(
            "On the last visit we could not see which program holds this port. The last one we saw was miner, so your yes is for that one.",
            said
        );
        Assert.Contains("We do not ask again, unless another program listens there, or none.", said);
        var holds = await server.Visit(Player("miner"));
        Assert.Equal(FindingRecord.Answered, Its(holds, "R-REACH-02").StatusId);
        Assert.Contains("Then: miner. Now: player.", Part(await server.Visit(Player("player")), Yours));
    }

    [Fact]
    public async Task AWayInThatIsGoneAgainLeavesTheQuestionAndSaysWhatIsSoNow()
    {
        using var server = new SeenServer();
        await server.Answer(Its(await server.Visit(Holed, Web([])), "R-HOLE-01"), "wrong", "it is only a test");
        Assert.Equal(4, Its(await server.Visit(Holed, Web([], Shop)), "R-HOLE-01").SeverityId);
        var closed = await server.Visit(Holed, Web([]));
        var record = Its(closed, "R-HOLE-01");
        Assert.Equal((3, false), (record.SeverityId, record.Unmapped.Ours.Answer!.Holds));
        Assert.DoesNotContain("way in from anywhere", record.FindingInfo.Title);
        var yours = Part(closed, Yours);
        Assert.Contains(
            "You answered this on 5 March 2030 for shop. Since then we saw a way in from anywhere to it, so we ask again. This time we did not see one.",
            yours
        );
        Assert.DoesNotContain("It is more severe now", yours);
        Schema.AssertValid(record);
        Assert.Contains(
            "On an earlier visit we saw a way in from anywhere to it. Your answer counts for that too.",
            await server.Answer(record, "intended")
        );
        Assert.Equal(FindingRecord.Answered, Its(await server.Visit(Holed, Web([], Shop)), "R-HOLE-01").StatusId);
    }

    /// <summary>Gone and back is a new finding. What we saw of the old one does not count for it.</summary>
    [Fact]
    public async Task WhatIsGoneTakesItsLastNameWithIt()
    {
        using var server = new SeenServer();
        await server.Visit(Player("player"));
        await server.Visit(Ports(("0.0.0.0", 22, "sshd")));
        var said = await server.Answer(Its(await server.Visit(Player("")), "R-REACH-02"), "intended");
        Assert.Contains("so your yes is for the port and the address.", said);
    }

    [Fact]
    public async Task TheWeeklyNoteComparesWithTheLastNameToo()
    {
        using var server = new SeenServer();
        await server.Visit(Player("player"));
        var then = await server.Visit(Player(""));
        var now = await server.Visit(Player("miner"));
        var weekly = WeeklyRenderer.Render(now, [], new WeeklyMark(then.At, then.Id), then: then.Records);
        Assert.Contains("Then: player. Now: miner.", weekly);
    }

    // ---- since the last visit ----

    internal static async Task<string> SinceOf(params Observation[][] visits)
    {
        using var server = new SeenServer();
        foreach (var seen in visits.SkipLast(1))
        {
            await server.Visit(seen);
        }

        return Part(await server.Visit(visits[^1]), Since);
    }

    internal static readonly Observation[] Nginx = Ports(("0.0.0.0", 443, "nginx"));

    [Fact]
    public async Task ANewSiteIsSaidWhileOneFileStaysShut()
    {
        string[] shut = ["/etc/nginx/private.conf"];
        (string, string) old = ("old.example.org", "127.0.0.1:1"),
            fresh = ("new.example.org", "127.0.0.1:2");
        Assert.Contains(
            "- New: site new.example.org.",
            await SinceOf([.. Nginx, .. Web([], old)], [.. Nginx, .. Web([], old, fresh)])
        );
        var since = await SinceOf([.. Nginx, .. Web(shut, old)], [.. Nginx, .. Web(shut, old, fresh)]);
        Assert.Contains("- New: site new.example.org.", since);
        Assert.DoesNotContain("old.example.org", since);

        // The file that opened now may have had it all the time.
        since = await SinceOf([.. Nginx, .. Web(shut, old)], [.. Nginx, .. Web([], old, fresh)]);
        Assert.DoesNotContain("- New", since);
        Assert.Contains(
            "Some ports or sites may be new without a word about it here: before this visit we did not read all files of the web server.",
            since
        );
        // Before that visit we could read it, and then the site was not there.
        since = await SinceOf(
            [.. Nginx, .. Web([], old)],
            [.. Nginx, .. Web(shut, old)],
            [.. Nginx, .. Web([], old, fresh)]
        );
        Assert.Contains("- New: site new.example.org.", since);
        Assert.DoesNotContain("may be new", since);
    }

    [Fact]
    public async Task AnotherProgramIsSaidAfterAVisitThatSawNoName()
    {
        var (none, miner) = (Ports(("0.0.0.0", 443, "")), Ports(("0.0.0.0", 443, "miner")));
        const string said = "- Another program: port 443 (tcp) on every IPv4 address. Then: nginx. Now: miner.";
        Assert.Contains(said, await SinceOf(Nginx, none, miner));
        Assert.Contains(said, await SinceOf(Nginx, NoSs, miner));
        Assert.DoesNotContain("Another program", await SinceOf(Nginx, none, miner, none, miner)); // said once
        Assert.DoesNotContain("Another program", await SinceOf(Nginx, none, Nginx));
        // It was away in between, and new without a name. Then nobody knows who it was.
        Assert.DoesNotContain("Another program", await SinceOf(Nginx, Ports(("127.0.0.1", 1, "x")), none, miner));
    }

    [Fact]
    public async Task ANewPortIsSaidAfterABlindVisitOrWeSayThatWeCannotTell()
    {
        var more = Ports(("0.0.0.0", 443, "nginx"), ("10.0.0.5", 8443, "panel"));
        var since = await SinceOf(Nginx, NoSs, more);
        Assert.Contains("- New: port 8443 (tcp) on the private address 10.0.0.5: panel.", since);
        Assert.DoesNotContain("port 443", since);
        Assert.DoesNotContain("New: port", await SinceOf(Nginx, NoSs, more, more)); // said once

        since = await SinceOf(NoSs, more);
        Assert.DoesNotContain("New: port", since);
        Assert.Contains(
            "Some ports or sites may be new without a word about it here: before this visit we did not read what listens on this server.",
            since
        );
        Assert.DoesNotContain("may be new", await SinceOf(NoSs, more, more)); // and that only as long as it is so
        Assert.DoesNotContain("may be new", await SinceOf(Nginx, NoSs, Nginx)); // nothing was left open
    }

    /// <summary>ss does not know the port in the network of a container. Docker names it, and Docker could not be asked.</summary>
    [Fact]
    public async Task WhatOnlyDockerShowsIsNotNewAfterAVisitWithoutDocker()
    {
        var docker = Build.Docker(Inside("shop", "127.0.0.1", 8443));
        var since = await SinceOf([.. NoDocker, .. Nginx], [.. docker, .. Nginx]);
        Assert.DoesNotContain("New: port", since);
        Assert.Contains("before this visit we did not read Docker.", since);
        Assert.Contains(
            "- New: port 8443 (tcp) on 127.0.0.1: shop.",
            await SinceOf([.. Build.Docker(), .. Nginx], [.. docker, .. Nginx])
        );
    }

    [Fact]
    public async Task ANameThatOneLookAddsIsNoOtherProgram()
    {
        Observation[] With(string name) =>
            [.. Ports(("0.0.0.0", 443, name)), .. Build.Docker(Inside("proxy", "0.0.0.0", 443))];
        Assert.DoesNotContain("Another program", await SinceOf(With(""), With("docker-proxy")));
        Assert.DoesNotContain("Another program", await SinceOf(With("docker-proxy"), With(""), With("docker-proxy")));
        // A program gave its port to a container, and the other way round.
        Assert.Contains("Then: nginx. Now: proxy.", await SinceOf([.. Nginx, .. Build.Docker()], With("")));
        Assert.Contains("Then: proxy. Now: nginx.", await SinceOf(With(""), [.. Nginx, .. Build.Docker()]));
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("0.0.0.0")]
    public async Task ASiteIsNotNewAfterAVisitThatCouldNotReadTheWebServer(string address)
    {
        var nginx = Ports((address, 443, "nginx"));
        Observation[] seen =
        [
            .. nginx,
            Build.Seen(
                "web",
                new WebState(
                    "www-data",
                    [new Site([Shop.Item1], [$"{address}:443 ssl"], [Shop.Item2], true, "/etc/nginx/x")],
                    [],
                    []
                )
            ),
        ];
        Assert.DoesNotContain("New:", await SinceOf(seen, [.. nginx, .. NoWeb], seen));
        var since = await SinceOf([.. nginx, .. NoWeb], seen);
        Assert.DoesNotContain("New:", since);
        Assert.Contains("before this visit we did not read all files of the web server.", since);
    }

    /// <summary>Only its files name the port, and nothing listens there. That is no port we saw.</summary>
    [Fact]
    public async Task APortThatOnlyTheFilesNameIsNotNew()
    {
        var site = Web([], ("old.example.org", "127.0.0.1:1"));
        Assert.DoesNotContain("New: port", await SinceOf([.. NoSs, .. Web([])], [.. NoSs, .. site]));
        Assert.DoesNotContain("New: port", await SinceOf([.. Ports(), .. Web([])], [.. Ports(), .. site]));
        // So it is not known either, when we see it for the first time.
        var named = Web([], ("old.example.org", "127.0.0.1:8443"));
        Assert.Contains(
            "before this visit we did not read what listens on this server.",
            await SinceOf([.. NoSs, .. named], [.. Ports(("127.0.0.1", 8443, "panel")), .. named])
        );
        // The files did not name it last time, and that says nothing about the port.
        Assert.DoesNotContain(
            "New: port",
            await SinceOf([.. NoSs, .. Web([])], [.. Ports(("127.0.0.1", 8443, "panel")), .. named])
        );
    }

    [Fact]
    public async Task APortThatDockerAsksAboutIsNotSaidTwice()
    {
        var since = await SinceOf(
            [.. Nginx, .. Build.Docker()],
            [
                .. Ports(("0.0.0.0", 443, "nginx"), ("0.0.0.0", 9999, "docker-proxy")),
                .. Build.Docker(Inside(address: "0.0.0.0")),
            ]
        );
        Assert.Contains("- Docker publishes port 9999 of shop", since);
        Assert.DoesNotContain("New: port", since);
    }

    [Fact]
    public async Task AListOfAnOlderVersionIsSaid()
    {
        const string said =
            "The list of ports and sites of the last visit is from an older Senn, so we cannot say which are new.";
        using var server = new SeenServer();
        await server.Visit(Nginx);
        var file = Directory.EnumerateFiles(server.Data, "reach.json", SearchOption.AllDirectories).Single();
        var text = File.ReadAllText(file);
        var older = System.Text.RegularExpressions.Regex.Replace(text, @"\s*""format"": ""[^""]*"",", "");
        Assert.NotEqual(text, older);
        File.WriteAllText(file, older);
        var more = Ports(("0.0.0.0", 443, "nginx"), ("10.0.0.5", 8443, "panel"));
        var since = Part(await server.Visit(more), Since);
        Assert.Contains(said, since);
        Assert.DoesNotContain("New: port", since);
        Assert.DoesNotContain(said, (await server.Visit(more)).Note);
    }

    // ---- nothing moves down because of what we could not read ----

    [Fact]
    public async Task AWayThroughAFileThatIsShutNowIsKept()
    {
        string[] always = ["/etc/nginx/private.conf"],
            two = [.. always, "/etc/nginx/sites-enabled/shop"];
        using var server = new SeenServer();
        await server.Visit(Holed, Web(always, Shop));
        for (var i = 0; i < 3; i++)
        {
            var visit = await server.Visit(Holed, Web(two));
            var record = Its(visit, "R-HOLE-01");
            Assert.Equal(
                (4, "anywhere", "2030-03-05"),
                (record.SeverityId, Facts(record)["reach_from"], Facts(record).GetValueOrDefault("reach_as_of"))
            );
            Assert.EndsWith("there is a way in from anywhere", record.FindingInfo.Title);
            Assert.Contains("That was so on 5 March 2030. This time we could not look.", Part(visit, Yours));
        }

        // We read what we read then, and the site is not there any more.
        var closed = Its(await server.Visit(Holed, Web(always)), "R-HOLE-01");
        Assert.Equal((3, "this_server"), (closed.SeverityId, Facts(closed)["reach_from"]));
    }

    /// <summary>The scanner could not look either. Then the finding is kept, and its reach is no less than it was.</summary>
    [Fact]
    public async Task AKeptFindingDoesNotMoveDownEither()
    {
        Observation[] At(string[] shut, params Site[] sites) =>
            [
                .. Ports(("10.0.0.5", 443, "nginx"), ("127.0.0.1", 9999, "")),
                .. Build.Docker(Inside()),
                Build.Seen("web", new WebState("www-data", sites, [], shut)),
            ];
        using var server = new SeenServer();
        var first = await server.Visit([
            .. At([], new Site([Shop.Item1], ["10.0.0.5:443 ssl"], [Shop.Item2], true, "/etc/nginx/x")),
            .. Build.Holes(Build.HolesIn("shop", criticalFix: 1)),
        ]);
        Assert.Equal("private_network", Facts(Its(first, "R-HOLE-01"))["reach_from"]);
        var visit = await server.Visit(
            At(["/etc/nginx/sites-enabled/shop"]),
            [Build.Blind("docker.holes", Sight.Failed, "trivy ended with an error")]
        );
        var record = Its(visit, "R-HOLE-01");
        Assert.NotNull(record.StatusDetail);
        Assert.Equal(("private_network", "2030-03-05"), (Facts(record)["reach_from"], Facts(record)["reach_as_of"]));
    }

    /// <summary>A line of ss that we cannot read may be the port of the site.</summary>
    [Fact]
    public async Task APortThatMayBeInAnUnreadLineIsNotClosed()
    {
        Observation[] rest = [.. Holed.Where(o => o.Probe != "host.listeners"), .. Web([], Shop)];
        using var server = new SeenServer();
        await server.Visit(Nginx, rest);
        var visit = await server.Visit(
            [
                Ports()[0] with
                {
                    Gaps = [new Gap("some listeners", "we could not read 1 line of ss", "R-REACH-01", "R-REACH-02")],
                },
            ],
            rest
        );
        Assert.Equal("anywhere", Facts(Its(visit, "R-HOLE-01"))["reach_from"]);
    }

    // ---- what the old yes was for ----

    private static async Task<string> AfterTheMove(Observation[] then, string rule, Observation[] now)
    {
        using var server = new SeenServer();
        await server.Answer(Its(await server.Visit(then), rule), "intended", "I know it");
        return Part(await server.Visit(now), Yours);
    }

    [Fact]
    public async Task ARenamedContainerIsNoOtherAddress()
    {
        Observation[] Named(string name) =>
            Build.Docker(Build.Container(name, published: [new("0.0.0.0", 8096, 80, "tcp")]));
        var yours = await AfterTheMove(Named("music"), "R-REACH-03", Named("music-2"));
        Assert.Contains(
            "You answered port 8096 (tcp) for every address on 5 March 2030: intended, because \"I know it\". That was for music. It is music-2 now, so we ask again.",
            yours
        );
        Assert.DoesNotContain("another address", yours);
    }

    [Fact]
    public async Task AProgramThatGaveItsPortToAContainerIsNoOtherAddress()
    {
        var yours = await AfterTheMove(
            [.. Player("player"), .. Build.Docker()],
            "R-REACH-02",
            [
                .. Player("docker-proxy"),
                .. Build.Docker(Build.Container("music", published: [new("0.0.0.0", 8096, 80, "tcp")])),
            ]
        );
        Assert.Contains("That was for player. It is music now, so we ask again.", yours);
        Assert.DoesNotContain("another address", yours);
    }

    [Fact]
    public async Task AStrangerAtAnotherAddressDoesNotGetTheYesOfTheOther()
    {
        var yours = await AfterTheMove(
            Ports(("203.0.113.9", 8096, "a")),
            "R-REACH-02",
            Ports(("203.0.113.10", 8096, "stranger"))
        );
        Assert.Contains("That was for a. It is stranger now, and at another address, so we ask again.", yours);
        yours = await AfterTheMove(
            Ports(("203.0.113.9", 8096, "")),
            "R-REACH-02",
            Ports(("203.0.113.10", 8096, "stranger"))
        );
        Assert.Contains("That was for a program we could not see. It is stranger now, and at another address,", yours);
        yours = await AfterTheMove(Ports(("203.0.113.9", 8096, "a")), "R-REACH-02", Ports(("203.0.113.10", 8096, "")));
        Assert.Contains("That was for a. It is a program we could not see now, and at another address,", yours);
    }

    /// <summary>The page says that the old answer is shown until the new one is given, however often the port moves.</summary>
    [Fact]
    public async Task TheOldAnswerIsShownUntilTheNewOneIsGiven()
    {
        const string said = "You answered port 8096 (tcp) for 203.0.113.9 on 5 March 2030";
        Observation[] At(int n) => Ports(($"203.0.113.{n}", 8096, "player"));
        using var server = new SeenServer();
        await server.Answer(Its(await server.Visit(At(9)), "R-REACH-02"), "intended", "I know it");
        foreach (var n in new[] { 10, 11, 11, 12 })
        {
            Assert.Contains(said, Part(await server.Visit(At(n)), Yours));
        }

        var last = await server.Visit(At(13));
        Assert.Contains(said, Part(last, Yours));
        await server.Answer(Its(last, "R-REACH-02"), "intended");
        var next = Part(await server.Visit(At(14)), Yours);
        Assert.DoesNotContain(said, next);
        Assert.Contains("You answered port 8096 (tcp) for 203.0.113.13 on", next);
    }

    [Fact]
    public async Task TheSamePortUnderTheOtherProtocolIsAnotherPort()
    {
        static Observation[] At(string proto, string address) =>
            [
                Build.Seen(
                    "host.listeners",
                    new Listeners([new(proto, address, 8096, "", "player", 0)], true) { HasPublicIPv4 = true }
                ),
            ];
        var now = await AfterTheMove(At("tcp", "203.0.113.9"), "R-REACH-02", At("udp", "203.0.113.10"));
        Assert.Contains("port 8096 (udp)", now);
        Assert.DoesNotContain("You answered port", now);
    }

    /// <summary>Two answers for one port on two addresses, and both went away on one visit.</summary>
    [Fact]
    public async Task TheNewestOldAnswerStandsFirstAndIsSafe()
    {
        using var server = new SeenServer();
        var first = await server.Visit(Ports(("203.0.113.9", 8096, "a"), ("203.0.113.10", 8096, "b")));
        FindingRecord On(string address) =>
            Assert.Single(first.Records, r => Facts(r).GetValueOrDefault("addresses") == address);
        await server.Answer(On("203.0.113.9"), "intended", "the *old* one <b>");
        server.At = server.At.AddHours(1);
        await server.Answer(On("203.0.113.10"), "wrong", "the [new](http://x.example) one");
        var yours = Part(await server.Visit(Ports(("203.0.113.11", 8096, "c"))), Yours);
        var (newer, older) = (yours.IndexOf("for 203.0.113.10 on"), yours.IndexOf("for 203.0.113.9 on"));
        Assert.True(newer > 0 && older > newer, yours);
        Assert.DoesNotContain("the *old* one", yours);
        Assert.DoesNotContain("](http", yours);
        Assert.DoesNotContain("<b>", yours);
    }

    // ---- a damaged answer ----

    [Theory]
    [InlineData("addresses")]
    [InlineData("process")]
    [InlineData("port")]
    [InlineData("proto")]
    public async Task ADamagedValueInAnOldAnswerLeavesItOut(string fact)
    {
        using var server = new SeenServer();
        await server.Answer(Its(await server.Visit(Ports(("203.0.113.9", 8096, "a"))), "R-REACH-02"), "intended");
        await server.Visit(Ports(("203.0.113.10", 8096, "a")));
        var file = Directory.EnumerateFiles(Path.Combine(server.Data, "answers/past")).Single();
        var text = File.ReadAllText(file);
        var damaged = System.Text.RegularExpressions.Regex.Replace(text, $@"(""{fact}"": )""[^""]*""", "$1null");
        Assert.NotEqual(text, damaged);
        File.WriteAllText(file, damaged);
        var visit = await server.Visit(Ports(("203.0.113.10", 8096, "a")));
        Assert.Contains("8096", Part(visit, Yours));
        Assert.DoesNotContain("You answered port", visit.Note);
    }

    /// <summary>An answer that counts is told as damaged, like any other that nobody can read.</summary>
    [Fact]
    public async Task ADamagedValueInAnAnswerIsCounted()
    {
        using var server = new SeenServer();
        var record = Its(await server.Visit(Player("a")), "R-REACH-02");
        await server.Answer(record, "intended");
        var file = Path.Combine(server.Data, "answers", record.FindingInfo.Uid + ".json");
        File.WriteAllText(file, File.ReadAllText(file).Replace("\"process\": \"a\"", "\"process\": null"));
        Assert.Equal(1, (await server.Visit(Player("a"))).DamagedReplies);
    }

    [Theory]
    [InlineData("reach_from", "\"everywhere\"", "unknown")]
    [InlineData("reach_from", "null", "unknown")]
    [InlineData("reach_unless", "null", "this_server")]
    public async Task AWordWeDoNotKnowCountsAsNotKnown(string fact, string value, string zone)
    {
        using var server = new SeenServer();
        await server.Visit(Build.Docker(Build.Container("shop", user: "root")), NoSs);
        foreach (var file in Directory.EnumerateFiles(Path.Combine(server.Data, "records")))
        {
            var text = File.ReadAllText(file);
            File.WriteAllText(
                file,
                System.Text.RegularExpressions.Regex.Replace(text, $@"(""{fact}"": )""[^""]*""", "$1" + value)
            );
        }

        var visit = await server.Visit(NoDocker, NoSs);
        var record = Its(visit, "R-PRIV-02");
        Assert.All(Facts(record).Values, Assert.NotNull);
        Assert.Equal(zone == "unknown", Rules.ReachFacts.Step(record) == 0);
    }

    // ---- the order of the input ----

    [Fact]
    public async Task TheSequenceOfWhatWeSeeChangesNothing()
    {
        (string, int, string)[] ports =
        [
            ("203.0.113.9", 8096, "a"),
            ("203.0.113.10", 8096, "a"),
            ("203.0.113.11", 8096, "a"),
        ];
        var notes = new List<string>();
        foreach (var seen in new[] { ports, [.. ports.Reverse()], [ports[1], ports[2], ports[0]] })
        {
            using var server = new SeenServer();
            var visit = await server.Visit(Ports(seen));
            notes.Add((visit.Note + WeeklyRenderer.Render(visit, [], null)).Replace(server.Data, "/srv/senn"));
        }

        Assert.Single(notes.Distinct());
    }
}
