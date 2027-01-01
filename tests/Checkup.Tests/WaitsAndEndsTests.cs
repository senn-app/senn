using Checkup.Notes;
using Checkup.Plugins.KnownHoles;
using Checkup.Probes;
using Checkup.Records;
using Checkup.Rules;
using Checkup.Tests.Support;
using static Checkup.Tests.ComesAndGoesTests;

namespace Checkup.Tests;

/// <summary>A question waits until he answers, and what we kept because we could not look comes down once we look as well as we did then.</summary>
public class WaitsAndEndsTests
{
    private const string Private = "/etc/nginx/private.conf",
        Other = "/etc/nginx/sites-enabled/other";

    /// <summary>A container behind a port that only this server gets to.</summary>
    private static Observation[] Image(int critical, int high = 2) =>
        [
            .. Build.Listeners(("tcp", "0.0.0.0", 443), ("tcp", "127.0.0.1", 9999)),
            .. Build.Docker(Inside()),
            .. Build.Holes(Build.HolesIn("shop", criticalFix: critical, highFix: high)),
        ];

    private static async Task<string> Answers(SeenServer server) =>
        (await AnswerCommandTests.Cli(server.Data, server.At, "answers")).Out;

    private static string Weekly(Visit visit) => WeeklyRenderer.Render(visit, [], null);

    // ---- a way in since his answer ----

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // he answered after the way in was gone, and his answer counts for it
    public async Task AWayInThatHisAnswerCountedIsNoReasonToAsk(bool later)
    {
        using var server = new SeenServer();
        var seen = await server.Visit(Image(0), Web([], Shop));
        if (later)
        {
            seen = await server.Visit(Image(0), Web([]));
        }

        await server.Answer(Its(seen, "R-HOLE-01"), "intended", "I know it");
        Assert.Equal(FindingRecord.Answered, Its(await server.Visit(Image(0), Web([])), "R-HOLE-01").StatusId);

        var asked = await server.Visit(Image(1), Web([]));
        var yours = Part(asked, Yours);
        Assert.Contains("It is not the same case any more, so we ask again. Your answer was: intended", yours);
        Assert.Contains("Then: only high holes with a fix. Now: critical holes with a fix.", yours);
        Assert.DoesNotContain("Since then we saw a way in", asked.Note);
        Assert.Contains("asked again, another case now", await Answers(server));

        // With the way in it is worse than it ever was.
        var worse = await server.Visit(Image(1), Web([], Shop));
        Assert.Contains("It is more severe now than it was then", Part(worse, Yours));
        Assert.Contains("asked again, more severe now", await Answers(server));
    }

    [Fact]
    public async Task AWayInSinceHisAnswerIsSaidInBothPlaces()
    {
        using var server = new SeenServer();
        await server.Answer(Its(await server.Visit(Image(1), Web([])), "R-HOLE-01"), "intended");
        await server.Visit(Image(1), Web([], Shop));
        var closed = await server.Visit(Image(1), Web([]));
        Assert.Contains(
            "Since then we saw a way in from anywhere to it, so we ask again. This time we did not see one.",
            Part(closed, Yours)
        );
        Assert.Contains("asked again, more severe in between", await Answers(server));
    }

    // ---- a question that waits is asked where he reads ----

    [Fact]
    public async Task AQuestionThatWaitsIsShownThoughItIsRatedLow()
    {
        using var server = new SeenServer();
        var first = await server.Visit(Image(0), Web([]));
        Assert.Equal(2, Its(first, "R-HOLE-01").SeverityId);
        Assert.DoesNotContain("The image of shop", Part(first, Yours)); // low, and never asked
        await server.Answer(Its(first, "R-HOLE-01"), "wrong", "I will replace it");
        await server.Visit(Image(0), Web([], Shop));
        Visit? last = null;
        for (var i = 0; i < 3; i++)
        {
            last = await server.Visit(Image(0), Web([]));
            Assert.Equal(
                (2, "yes"),
                (Its(last, "R-HOLE-01").SeverityId, Facts(Its(last, "R-HOLE-01"))["open_port_before"])
            );
            var yours = Part(last, Yours);
            Assert.Matches(
                @"1\. `[0-9a-f]{6}` The image of shop \(shop:1\) has known holes with a fix: 2 high\.",
                yours
            );
            Assert.Contains("Rated low. No way in from outside that we saw", yours);
            Assert.Contains("Your answer was: wrong, because \"I will replace it\".", yours);
            Assert.Contains("Things that are yours to decide: 1.", last.Note);
            Assert.Contains("The image of shop", CheckupTests.Section(Weekly(last), "Yours to decide"));
        }

        await server.Answer(Its(last!, "R-HOLE-01"), "wrong", "still to come");
        foreach (var sites in new[] { Web([]), Web([], Shop), Web([]) })
        {
            var held = await server.Visit(Image(0), sites);
            Assert.DoesNotContain("The image of shop", Part(held, Yours));
            Assert.Contains("still to come", Part(held, Told));
        }
    }

    /// <summary>The last critical hole is fixed. What is left is rated low, and it is another case than the one he answered.</summary>
    [Fact]
    public async Task AQuestionThatIsRatedLowerThanHisAnswerIsShownToo()
    {
        using var server = new SeenServer();
        await server.Answer(Its(await server.Visit(Image(1), Web([])), "R-HOLE-01"), "intended", "only a test");
        var visit = await server.Visit(Image(0), Web([]));
        Assert.Equal(2, Its(visit, "R-HOLE-01").SeverityId);
        Assert.Contains("Rated low.", Part(visit, Yours));
        Assert.Contains("because \"only a test\"", Part(visit, Yours));
    }

    [Fact]
    public async Task AWaitingQuestionThatIsRatedLowComesLast()
    {
        using var server = new SeenServer();
        await server.Answer(Its(await server.Visit(Image(1), Web([])), "R-HOLE-01"), "intended");
        var visit = await server.Visit(
            Build.Listeners(("tcp", "0.0.0.0", 443), ("tcp", "127.0.0.1", 9999), ("tcp", "0.0.0.0", 8096)),
            Image(0).Where(o => o.Probe != "host.listeners"),
            Web([])
        );
        var yours = Part(visit, Yours);
        Assert.InRange(
            yours.IndexOf("8096", StringComparison.Ordinal),
            0,
            yours.IndexOf("The image of shop", StringComparison.Ordinal)
        );
    }

    /// <summary>Seven others stand before it. It keeps its place, and his answer is still where he reads.</summary>
    [Fact]
    public async Task AQuestionThatWaitsBehindTheSevenShowsHisAnswer()
    {
        // The big server, and one container more.
        static Observation[] At(int critical) =>
            [
                .. FullServer
                    .Seen()
                    .Select(o =>
                        o.Data switch
                        {
                            DockerState d => o with
                            {
                                Data = d with { Containers = [.. d.Containers, Inside("extra")] },
                            },
                            ImageHolesData h => o with
                            {
                                Data = h with
                                {
                                    Containers =
                                    [
                                        .. h.Containers,
                                        Build.HolesIn("extra", criticalFix: critical, highFix: 2),
                                    ],
                                },
                            },
                            _ => o,
                        }
                    ),
            ];
        static FindingRecord Extra(Visit visit) =>
            Assert.Single(visit.Records, r =>
                r.FindingInfo.Analytic.Uid == "R-HOLE-01" && r.Resources[0].Name == "extra"
            );
        using var server = new SeenServer();
        await server.Answer(Extra(await server.Visit(At(1))), "wrong", "it goes next week");
        var yours = NoteTests.WithoutIds(Part(await server.Visit(At(0)), Yours));
        var more = yours.IndexOf(" more below, under", StringComparison.Ordinal);
        Assert.InRange(more, 0, yours.IndexOf("- The image of extra (", StringComparison.Ordinal));
        Assert.Contains("Your answer was: wrong, because \"it goes next week\".", yours);
    }

    [Fact]
    public async Task TheLastNameIsStillThereAfterTwoVisitsWithoutOne()
    {
        using var server = new SeenServer();
        await server.Answer(Its(await server.Visit(Player("player")), "R-REACH-02"), "intended");
        await server.Visit(Player(""));
        Assert.Equal("player", Facts(Its(await server.Visit(Player("")), "R-REACH-02"))["process_last_seen"]);
        Assert.Contains("Then: player. Now: miner.", Part(await server.Visit(Player("miner")), Yours));
        await server.Visit(Player(""));
        Assert.Contains(
            "Then: player. On 8 March 2030 we saw miner there. This time we could not see which program it is.",
            string.Join(
                ' ',
                Part(await server.Visit(Player("")), Yours).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            )
        );
    }

    // ---- a way in that he closed comes down ----

    private static (int, string) Place(Visit visit) =>
        (Its(visit, "R-HOLE-01").SeverityId, Facts(Its(visit, "R-HOLE-01"))["reach_from"]);

    [Theory]
    [InlineData(1)]
    [InlineData(29)]
    [InlineData(30)]
    [InlineData(35)]
    public async Task AClosedWayComesDownHoweverLongWeCouldNotLook(int blind)
    {
        using var server = new SeenServer();
        await server.Visit(Holed, Web([Private], Shop));
        for (var i = 0; i < blind; i++)
        {
            var visit = await server.Visit(Holed, NoWeb);
            Assert.Equal((4, "anywhere"), Place(visit));
            Assert.Contains(
                "That was so on 5 March 2030. This time we could not look. If it is closed, it comes down as soon as we can read the files of the web server.",
                Part(visit, Yours)
            );
        }

        // One more file than then is shut: that one may hide it.
        var shut = await server.Visit(Holed, Web([Private, Other]));
        Assert.Equal((4, "anywhere"), Place(shut));
        Assert.Contains($"it comes down as soon as we can read {Other}.", Part(shut, Yours));
        Assert.Equal((3, "this_server"), Place(await server.Visit(Holed, Web([Private]))));
    }

    private static Observation Unread(Observation[] ss, int lines) =>
        ss[0] with
        {
            Gaps =
            [
                new Gap("some listeners", SightOf.UnreadLines(lines, "ss"), "R-REACH-01", "R-REACH-02")
                {
                    Lines = lines,
                },
            ],
        };

    /// <summary>Docker showed the port, and Docker says that it is closed. A line of ss that nobody can read does not keep it open.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task WhatDidNotShowTheWayDoesNotKeepItOpen(int lines)
    {
        Observation[] At(string address, int unread) =>
            [
                Unread(Build.Listeners(("tcp", "0.0.0.0", 443), ("tcp", address, 9999)), unread),
                .. Build.Docker(Inside(address: address)),
                .. Build.Holes(Build.HolesIn("shop", criticalFix: 1)),
                .. Web([]),
            ];
        using var server = new SeenServer();
        Assert.Equal((4, "anywhere"), Place(await server.Visit(At("0.0.0.0", 2))));
        for (var i = 0; i < 3; i++)
        {
            var visit = await server.Visit(At("127.0.0.1", lines));
            Assert.Equal((3, "this_server"), Place(visit));
            Assert.DoesNotContain("we could not look", Part(visit, Yours));
        }
    }

    [Fact]
    public async Task AFileThatIsShutSinceKeepsTheWayAndTheLineNamesIt()
    {
        using var server = new SeenServer();
        await server.Visit(Holed, Web([Private], Shop));
        for (var i = 0; i < 35; i++)
        {
            var visit = await server.Visit(Holed, Web([Private, Other]));
            Assert.Equal((4, "anywhere"), Place(visit));
            Assert.Contains(
                $"This time we could not look. If it is closed, it comes down as soon as we can read {Other}.",
                Part(visit, Yours)
            );
            Schema.AssertValid(Its(visit, "R-HOLE-01"));
        }

        Assert.Equal((3, "this_server"), Place(await server.Visit(Holed, Web([Private]))));
    }

    /// <summary>Nobody can say what that visit read. Then it counts as closed when we can read everything.</summary>
    [Fact]
    public async Task AWayThatNoEarlierVisitShowsHasAnEndToo()
    {
        using var server = new SeenServer();
        await server.Visit(Holed, Web([Private], Shop));
        Directory.Delete(Path.Combine(server.Data, "visits"), true);
        for (var i = 0; i < 2; i++)
        {
            var visit = await server.Visit(Holed, Web([Private]));
            Assert.Equal((4, "anywhere"), Place(visit));
            Assert.Contains($"as soon as we can read {Private}.", Part(visit, Yours));
        }

        Assert.Equal((3, "this_server"), Place(await server.Visit(Holed, Web([]))));
    }

    /// <summary>Our files have such a path without its secret, so nobody can say that it is still the same one.</summary>
    [Fact]
    public async Task APathThatLooksLikeASecretHasToBeRead()
    {
        const string path = "/etc/nginx/password=hunter2hunter2.conf";
        Assert.NotEqual(path, Redact.Scrubber.Scrub(path).Text);
        using var server = new SeenServer();
        await server.Visit(Holed, Web([path], Shop));
        Assert.Equal((4, "anywhere"), Place(await server.Visit(Holed, Web([path, Other]))));
        Assert.Equal((4, "anywhere"), Place(await server.Visit(Holed, Web([path]))));
        Assert.Equal((3, "this_server"), Place(await server.Visit(Holed, Web([]))));
    }

    /// <summary>Somebody changed the file. The visit goes on, and the way still has an end.</summary>
    [Theory]
    [InlineData("\"docker.holes, docker.holes\"", "{ \"web\": null }")]
    [InlineData("\"nobody, web, web\"", "{ \"web\": [null, \"*\"], \"\": [] }")]
    [InlineData("\"\"", "{}")]
    [InlineData("\"host.listeners, host.listeners\"", "{}")]
    [InlineData("\"web\"", "null")]
    public async Task ADamagedWayOfThenEndsNoVisit(string seenBy, string unread)
    {
        using var server = new SeenServer();
        await server.Visit(Holed, Web([], Shop));
        await server.Visit(Holed, Web([Other]));
        foreach (var file in Directory.EnumerateFiles(Path.Combine(server.Data, "records")))
        {
            var ours = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file))!;
            var mine = ours["unmapped"]!["senn"]!;
            if (mine["reach_unread_then"] is not null)
            {
                mine["reach_unread_then"] = System.Text.Json.Nodes.JsonNode.Parse(unread);
                mine["evidence"]![0]!["facts"]!["reach_seen_by"] = System.Text.Json.Nodes.JsonNode.Parse(seenBy);
                File.WriteAllText(file, ours.ToJsonString());
            }
        }

        var noScan = Build.Blind("docker.holes", Sight.Failed, "trivy ended with an error");
        await server.Visit(Holed.Where(o => o.Probe != "docker.holes"), Web([Other]), [noScan]);
        await server.Visit(Holed, Web([Other]));
        Assert.Equal((3, "this_server"), Place(await server.Visit(Holed, Web([]))));
    }

    /// <summary>The scanner did not run, so severity and way in are both from then. The way itself we saw closed.</summary>
    [Fact]
    public async Task AKeptFindingSaysWhenItComesDown()
    {
        using var server = new SeenServer();
        await server.Visit(Holed, Web([], Shop));
        var visit = await server.Visit(
            Holed.Where(o => o.Probe != "docker.holes"),
            Web([]),
            [Build.Blind("docker.holes", Sight.Failed, "trivy ended with an error")]
        );
        Assert.Contains(
            "This time we could not look. If it is closed, it comes down as soon as we can check it again.",
            Part(visit, Yours)
        );
    }

    /// <summary>One line of ss is never readable, and he can do nothing about it.</summary>
    [Fact]
    public async Task APortThatMayBeInAnUnreadLineSaysThatHisAnswerEndsIt()
    {
        using var server = new SeenServer();
        await server.Visit(Player("player"));
        for (var i = 0; i < 2; i++)
        {
            var visit = await server.Visit([Unread(Nginx, 1)]);
            Assert.Contains(
                "This time we could not look. There are lines about what listens on this server that we cannot read. While that is so, only your answer takes this off the list.",
                Part(visit, Yours)
            );
        }
    }

    // ---- what hides something ----

    private const string CannotTell =
        "Some ports or sites may be new without a word about it here: before this visit we did not read ";
    private static readonly Observation[] Panel = Ports(("0.0.0.0", 443, "nginx"), ("10.0.0.5", 8443, "panel"));

    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(1, 0, false)] // it may have been in that line
    [InlineData(2, 1, false)]
    [InlineData(1, 1, true)]
    [InlineData(1, 2, true)] // fewer than now is nothing new
    public async Task UnreadLinesOfSsHideAPort(int then, int now, bool isNew)
    {
        static Observation[] With(Observation[] ss, int lines) => lines == 0 ? ss : [Unread(ss, lines)];
        var since = await SinceOf(With(Nginx, then), With(Panel, now));
        Assert.Equal(isNew, since.Contains("New: port 8443"));
        Assert.Equal(!isNew, since.Contains(CannotTell + "what listens on this server."));
    }

    private static Observation[] Docker(string[] hidden, params Container[] containers) =>
        [
            .. Build
                .Docker(containers)
                .Select(o => o with { Data = ((DockerState)o.Data!) with { HiddenApps = hidden } }),
        ];

    [Fact]
    public async Task AnAppThatDockerDoesNotShowUsHidesAPort()
    {
        var shop = Inside("shop", "127.0.0.1", 8443);
        Observation[] now = [.. Nginx, .. Docker([], shop)];
        Assert.Contains(CannotTell + "Docker.", await SinceOf([.. Nginx, .. Docker(["shop"])], now));
        Assert.Contains("New: port 8443", await SinceOf([.. Nginx, .. Docker([])], now));
        Assert.Contains(
            "New: port 8443",
            await SinceOf([.. Nginx, .. Docker(["mail"])], [.. Nginx, .. Docker(["mail"], shop)])
        );
    }

    [Fact]
    public async Task AListOfTheClusterThatWeMayNotReadHidesAPort()
    {
        static Observation[] Cluster(string[] denied, params KService[] services) =>
            [
                .. Nginx,
                Build.Seen("kube", new KubeState([], services, [], [], [], new Dictionary<string, int>(), denied)),
            ];
        var service = new KService(
            "shop",
            "web",
            "NodePort",
            "10.43.0.9",
            [80],
            [new("", 30080, "tcp")],
            new Dictionary<string, string> { ["app"] = "web" }
        );
        Assert.Contains(CannotTell + "the cluster.", await SinceOf(Cluster(["services"]), Cluster([], service)));
        Assert.Contains("New: port 30080", await SinceOf(Cluster(["cronjobs"]), Cluster([], service)));
    }

    [Theory]
    [InlineData("[null, {\"probe\": null}, 3]")]
    [InlineData("{")]
    [InlineData("")]
    public async Task ADamagedListOfWhatWasSeenStillSaysWhatWasNotRead(string damaged)
    {
        using var server = new SeenServer();
        await server.Visit(Nginx, Web([Private]));
        File.WriteAllText(
            Directory.EnumerateFiles(server.Data, "observations.json", SearchOption.AllDirectories).Single(),
            damaged
        );
        var since = Part(await server.Visit(Nginx, Web([], Shop)), Since);
        Assert.Contains(CannotTell + "all files of the web server.", since);
        Assert.DoesNotContain("New: site", since);
    }

    /// <summary>We look back 30 visits and no further.</summary>
    [Theory]
    [InlineData(29, true)]
    [InlineData(30, false)]
    public async Task LookingBackEndsAfterThirtyVisits(int blind, bool isNew)
    {
        var since = await SinceOf([Nginx, .. Enumerable.Repeat(NoSs, blind), Panel]);
        Assert.Equal(isNew, since.Contains("New: port 8443"));
        Assert.Equal(!isNew, since.Contains(CannotTell));
    }

    // ---- a name that nobody saw ----

    [Fact]
    public async Task ANameFromTheFilesIsNotHeldAgainstOneThatWasSeen()
    {
        var files = Web([], ("old.example.org", "127.0.0.1:1"));
        Observation[] At(string program) => [.. Ports(("0.0.0.0", 443, program)), .. files];
        using var server = new SeenServer();
        foreach (var program in new[] { "caddy", "", "caddy", "", "", "caddy" })
        {
            Assert.DoesNotContain("Another program", (await server.Visit(At(program))).Note);
        }

        // Another one that was seen is news, also when a visit in between had only the files.
        await server.Visit(At(""));
        Assert.Contains("Then: caddy. Now: miner.", Part(await server.Visit(At("miner")), Since));
        // A port that is new still has the name that the files give it.
        Assert.Matches("New: port 443 .*: nginx\\.", await SinceOf([.. Ports(), .. Web([])], At("")));
        // And nginx is, once somebody sees it.
        Assert.Contains("Then: miner. Now: nginx.", Part(await server.Visit(At("nginx")), Since));
    }

    // ---- a word that we do not know ----

    /// <summary>The way in of then stands in the file with another word. It is not "inside", so nothing comes down from it.</summary>
    [Fact]
    public async Task AWordForTheReachThatWeDoNotKnowIsNotInside()
    {
        using var server = new SeenServer();
        await server.Visit(Holed, Web([], Shop));
        foreach (var file in Directory.EnumerateFiles(Path.Combine(server.Data, "records")))
        {
            var text = File.ReadAllText(file);
            File.WriteAllText(file, text.Replace("\"reach_from\": \"anywhere\"", "\"reach_from\": \"everywhere\""));
        }

        var record = Its(await server.Visit(Holed, Web([Other])), "R-HOLE-01");
        Assert.Equal((Reach.Zone.Unknown, 0), (ReachFacts.ZoneOf(record), ReachFacts.Step(record)));
        foreach (var word in new[] { "everywhere", "", "Anywhere", "0" })
        {
            var facts = new Dictionary<string, string>(Facts(record)) { ["reach_from"] = word };
            var ours = record.Unmapped.Ours;
            var with = record with
            {
                Unmapped = new Unmapped(ours with { Evidence = [ours.Evidence[0] with { Facts = facts }] }),
            };
            Assert.Equal(Reach.Zone.Unknown, ReachFacts.ZoneOf(with));
        }
    }
}
