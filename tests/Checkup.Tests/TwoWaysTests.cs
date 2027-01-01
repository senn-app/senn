using System.Text.Json.Nodes;
using Checkup.Judge;
using Checkup.Plugins.KnownHoles;
using Checkup.Probes;
using Checkup.Records;
using Checkup.Tests.Support;
using static Checkup.Tests.ComesAndGoesTests;

namespace Checkup.Tests;

/// <summary>Known holes that stand higher because of a way in stay there until each way we saw was seen closed.</summary>
public class TwoWaysTests
{
    private const string FileOfB = "/etc/nginx/sites-enabled/b",
        FileOfC = "/etc/nginx/sites-enabled/c",
        NotLooked = "This time we could not look.",
        Again = "it comes down as soon as we can check it again.";

    private static readonly (string, string) A = ("a.example.org", "127.0.0.1:9999"),
        B = ("b.example.org", "127.0.0.1:9999"),
        C = ("c.example.org", "127.0.0.1:9999");

    private static readonly Observation[] NoScan =
    [
        Build.Blind("docker.holes", Sight.Failed, "trivy ended with an error"),
    ];

    /// <summary>A container with a critical hole. Its port is open to anywhere, or only to this server.</summary>
    private static Observation[] Port(bool open) =>
        [
            .. Build.Listeners(("tcp", "0.0.0.0", 443), ("tcp", open ? "0.0.0.0" : "127.0.0.1", 9999)),
            .. Build.Docker(Inside(address: open ? "0.0.0.0" : "127.0.0.1")),
            .. Holes,
        ];

    private static readonly Observation[] Holes = Build.Holes(Build.HolesIn("shop", criticalFix: 1));

    private static Observation[] Without(string probe, Observation[] seen) => [.. seen.Where(o => o.Probe != probe)];

    private static string Until(string names) => $"it comes down as soon as we can read {names}.";

    private static void IsUp(Visit visit, string? until)
    {
        var record = Its(visit, "R-HOLE-01");
        Assert.Equal((4, "anywhere"), (record.SeverityId, Facts(record)["reach_from"]));
        Schema.AssertValid(record);
        var yours = Part(visit, Yours);
        if (until is null)
        {
            Assert.DoesNotContain(NotLooked, yours);
            Assert.DoesNotContain("it comes down", yours);
        }
        else
        {
            Assert.Contains(NotLooked, yours);
            Assert.Contains(until, yours);
        }
    }

    private static void IsDown(Visit visit)
    {
        var record = Its(visit, "R-HOLE-01");
        Assert.Equal((3, "this_server"), (record.SeverityId, Facts(record)["reach_from"]));
        Assert.DoesNotContain(NotLooked, Part(visit, Yours));
        Assert.Null(record.Unmapped.Ours.ReachUnreadThen);
        Schema.AssertValid(record);
    }

    // ---- each way we saw ----

    /// <summary>The one that is hidden first is not forgotten while the other one is seen.</summary>
    [Theory]
    [InlineData(1, 1)]
    [InlineData(3, 35)]
    [InlineData(35, 3)]
    public async Task TheSecondSiteKeepsItUp(int bothThere, int onlyHidden)
    {
        using var server = new SeenServer();
        IsUp(await server.Visit(Holed, Web([], A, B)), null);
        for (var i = 0; i < bothThere; i++)
        {
            IsUp(await server.Visit(Holed, Web([FileOfB], A)), null);
        }

        for (var i = 0; i < onlyHidden; i++)
        {
            var visit = await server.Visit(Holed, Web([FileOfB]));
            IsUp(visit, Until(FileOfB));
            Assert.Contains("the site b.example.org passes it on", Part(visit, Yours));
        }

        IsDown(await server.Visit(Holed, Web([])));
    }

    [Fact]
    public async Task TheSecondSiteIsSeenAgain()
    {
        using var server = new SeenServer();
        await server.Visit(Holed, Web([], A, B));
        await server.Visit(Holed, Web([FileOfB], A));
        await server.Visit(Holed, Web([FileOfB]));
        IsUp(await server.Visit(Holed, Web([], B)), null);
        // And it is one way again, that ends when it is seen closed.
        IsDown(await server.Visit(Holed, Web([])));
    }

    /// <summary>The port is closed while nobody can read the web server, or the one file.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ASiteKeepsItUpWhenThePortIsClosed(bool whole, bool hiddenBefore)
    {
        var hidden = whole ? NoWeb : Web([FileOfB]);
        var until = Until(whole ? "the files of the web server" : FileOfB);
        using var server = new SeenServer();
        await server.Visit(Port(open: true), Web([], B));
        for (var i = 0; hiddenBefore && i < 3; i++)
        {
            IsUp(await server.Visit(Port(open: true), hidden), null);
        }

        for (var i = 0; i < 4; i++)
        {
            IsUp(await server.Visit(Port(open: false), hidden), until);
        }

        IsDown(await server.Visit(Port(open: false), Web([])));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task APortKeepsItUpWhenTheSiteIsRemoved(bool stillOpen)
    {
        using var server = new SeenServer();
        await server.Visit(Port(open: true), Web([], B));
        for (var i = 0; i < 4; i++)
        {
            IsUp(await server.Visit(Without("docker", Port(open: true)), NoDocker, Web([])), Until("all of Docker"));
        }

        var visit = await server.Visit(Port(stillOpen), Web([]));
        if (stillOpen)
        {
            IsUp(visit, null);
            visit = await server.Visit(Port(open: false), Web([]));
        }

        IsDown(visit);
    }

    [Fact]
    public async Task WhatIsClosedAndReadComesDownOnThatVisit()
    {
        using var server = new SeenServer();
        await server.Visit(Port(open: true), Web([], A, B));
        IsUp(await server.Visit(Port(open: false), Web([], A, B)), null);
        IsUp(await server.Visit(Port(open: false), Web([], B)), null);
        IsDown(await server.Visit(Port(open: false), Web([])));
    }

    /// <summary>One of three was seen closed. The line names what the other two need, and each of them ends by itself.</summary>
    [Fact]
    public async Task EachWayEndsByItself()
    {
        using var server = new SeenServer();
        await server.Visit(Holed, Web([], A, B));
        await server.Visit(Holed, Web([FileOfB], A, C));
        IsUp(await server.Visit(Holed, Web([FileOfB, FileOfC], A)), null);
        IsUp(await server.Visit(Holed, Web([FileOfB, FileOfC])), Until($"{FileOfB} and {FileOfC}"));
        // The file of c was read, and c is not in it. The one of b is still shut.
        IsUp(await server.Visit(Holed, Web([FileOfB])), Until(FileOfB));
        // Now c is closed for good. Its file can only hide b, which may have moved there.
        var both = await server.Visit(Holed, Web([FileOfB, FileOfC]));
        IsUp(both, Until($"{FileOfB} and {FileOfC}"));
        Assert.DoesNotContain("c.example.org", RecordOf(server).ToJsonString());
        IsDown(await server.Visit(Holed, Web([])));
    }

    /// <summary>A file that was shut on the last visit that saw a way does not hide that one, and a site we never saw keeps nothing up.</summary>
    [Fact]
    public async Task AWayThatWeNeverSawKeepsNothingUp()
    {
        using var server = new SeenServer();
        await server.Visit(Holed, Web([FileOfB], A));
        var visit = await server.Visit(Holed, Web([FileOfB]));
        IsDown(visit);
        Assert.Contains("unless the web server", Part(visit, Yours));
    }

    /// <summary>The scanner failed on the visit on which the first way was closed.</summary>
    [Fact]
    public async Task AVisitWithoutTheScannerForgetsNoWay()
    {
        using var server = new SeenServer();
        await server.Visit(Holed, Web([], A, B));
        IsUp(await server.Visit(Without("docker.holes", Holed), NoScan, Web([FileOfB], A)), null);
        for (var i = 0; i < 2; i++)
        {
            IsUp(await server.Visit(Without("docker.holes", Holed), NoScan, Web([FileOfB])), Again);
        }

        IsUp(await server.Visit(Holed, Web([FileOfB])), Until(FileOfB));
        IsDown(await server.Visit(Holed, Web([])));
    }

    /// <summary>The same container behind a web server that only the private network gets to.</summary>
    private static Observation[] AtHome(string state = "running") =>
        [
            .. Build.Listeners(("tcp", "10.0.0.5", 443), ("tcp", "127.0.0.1", 9999)),
            .. Build.Docker(Inside() with { State = state }),
            .. Holes,
        ];

    private static Observation[] HomeWeb(string[] shut, params (string, string)[] sites) =>
        [
            .. Web(shut, sites)
                .Select(o =>
                    o.Data is WebState web
                        ? o with
                        {
                            Data = web with
                            {
                                Sites = [.. web.Sites.Select(s => s with { Listen = ["10.0.0.5:443 ssl"] })],
                            },
                        }
                        : o
                ),
        ];

    [Fact]
    public async Task TwoWaysFromThePrivateNetworkAreTwoWaysToo()
    {
        using var server = new SeenServer();
        await server.Visit(AtHome(), HomeWeb([], A, B));
        await server.Visit(AtHome(), HomeWeb([FileOfB], A));
        var kept = await server.Visit(AtHome(), HomeWeb([FileOfB]));
        Assert.Equal("private_network", Facts(Its(kept, "R-HOLE-01"))["reach_from"]);
        Assert.Contains(Until(FileOfB), Part(kept, Yours));
        IsDown(await server.Visit(AtHome(), HomeWeb([])));
    }

    /// <summary>It does not run and the scanner failed. The files of the web server say nothing about such a container.</summary>
    [Fact]
    public async Task AStoppedContainerKeepsItsWaysAndTheLineNamesNoFile()
    {
        using var server = new SeenServer();
        await server.Visit(AtHome(), HomeWeb([], A, B));
        var stopped = Without("docker.holes", AtHome("exited"));
        foreach (var web in new[] { HomeWeb([FileOfB]), HomeWeb([]) })
        {
            var visit = await server.Visit(stopped, NoScan, web);
            Assert.Equal("private_network", Facts(Its(visit, "R-HOLE-01"))["reach_from"]);
            Assert.Contains(Again, Part(visit, Yours));
            Assert.DoesNotContain(FileOfB, Part(visit, Yours));
            if (visit.Observations.Any(o => o.Data is WebState { Unreadable.Count: > 0 }))
            {
                Assert.Contains("b.example.org", RecordOf(server)["unmapped"]!["senn"]!["reach_kept"]!.ToJsonString());
            }
        }

        IsDown(await server.Visit(AtHome(), HomeWeb([])));
    }

    /// <summary>How many ways there are does not count for an answer.</summary>
    [Fact]
    public async Task NoQuestionComesFromASecondWay()
    {
        using var server = new SeenServer();
        await server.Answer(Its(await server.Visit(Port(open: true), Web([], B)), "R-HOLE-01"), "intended");
        foreach (
            var seen in new Observation[][]
            {
                [.. Port(open: true), .. Web([FileOfB])],
                [.. Port(open: false), .. Web([FileOfB])],
                [.. Port(open: false), .. NoWeb],
                [.. Port(open: false), .. Web([], A, B)],
                [.. Port(open: false), .. Web([])],
                [.. Port(open: true), .. Web([], A)],
            }
        )
        {
            Assert.Equal(FindingRecord.Answered, Its(await server.Visit(seen), "R-HOLE-01").StatusId);
        }
    }

    [Fact]
    public async Task NoModelIsToldOfAKeptWay()
    {
        using var server = new SeenServer();
        await server.Visit(Holed, Web([FileOfC], A, B));
        var visit = await server.Visit(Holed, Web([FileOfB, FileOfC], A));
        Assert.Contains("b.example.org", RecordOf(server).ToJsonString());
        var asked = string.Join(
            "\n",
            JudgePrompt
                .Build(
                    new RecordStore(server.Data).ReadFindings(visit.Id),
                    HostProfile.From(visit.Observations, visit.Reach, 1)
                )
                .Select(c => c.Text)
        );
        Assert.Contains("The image of shop", asked);
        Assert.DoesNotContain("b.example.org", asked);
        Assert.DoesNotContain(FileOfB, asked);
        Assert.DoesNotContain(FileOfC, asked);
    }

    // ---- a container that does not run ----

    /// <summary>Docker shows no port of it then, and the scanner leaves it out or fails.</summary>
    private static Observation[] Stopped(bool isThere = true, bool scan = true) =>
        [
            .. Build.Listeners(("tcp", "0.0.0.0", 443)),
            .. isThere ? Build.Docker(Inside() with { State = "exited", Published = [] }) : Build.Docker(),
            .. scan
                ? Build
                    .Holes()
                    .Select(o =>
                        o with
                        {
                            Gaps =
                            [
                                new Gap("the image of shop", "it does not run", "R-HOLE-01")
                                {
                                    Subjects = ["docker/shop"],
                                },
                            ],
                        }
                    )
                : NoScan,
        ];

    /// <summary>All is read while it is stopped, and that says nothing about its ways.</summary>
    [Theory]
    [InlineData(1, true, true, false)]
    [InlineData(1, true, true, true)]
    [InlineData(3, true, false, true)]
    [InlineData(1, false, false, false)] // it is not there at all, and the scanner failed
    [InlineData(3, false, false, true)]
    public async Task AStoppedContainerForgetsNoWay(int visits, bool isThere, bool scan, bool whole)
    {
        using var server = new SeenServer();
        await server.Visit(Port(open: true), Web([], B));
        for (var i = 0; i < visits; i++)
        {
            IsUp(await server.Visit(Stopped(isThere, scan), Web([], B)), Again);
        }

        for (var i = 0; i < 3; i++)
        {
            IsUp(
                await server.Visit(Port(open: false), whole ? NoWeb : Web([FileOfB])),
                Until(whole ? "the files of the web server" : FileOfB)
            );
        }

        IsUp(await server.Visit(Port(open: false), Web([], B)), null);
        IsDown(await server.Visit(Port(open: false), Web([])));
    }

    /// <summary>The file of b was shut already on the visit before the stop.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AStopForgetsNoWayThatWasHiddenBefore(bool scan)
    {
        using var server = new SeenServer();
        await server.Visit(Holed, Web([], A, B));
        IsUp(await server.Visit(Holed, Web([FileOfB], A)), null);
        IsUp(await server.Visit(Stopped(scan: scan), Web([], A, B)), Again);
        Assert.Contains("b.example.org", RecordOf(server)["unmapped"]!["senn"]!["reach_kept"]!.ToJsonString());
        IsUp(await server.Visit(Holed, Web([FileOfB])), Until(FileOfB));
        IsDown(await server.Visit(Holed, Web([])));
    }

    [Fact]
    public async Task AStoppedContainerComesDownWhenItRunsAndAllIsClosed()
    {
        using var server = new SeenServer();
        await server.Visit(Port(open: true), Web([], B));
        for (var i = 0; i < 3; i++)
        {
            IsUp(await server.Visit(Stopped(), Web([])), Again);
        }

        IsDown(await server.Visit(Port(open: false), Web([])));
    }

    /// <summary>Docker shows no port of it then either, but the scanner checks its image, so the finding is a fresh one.</summary>
    private static Observation[] Restarting(string state = "restarting") =>
        [
            .. Build.Listeners(("tcp", "0.0.0.0", 443)),
            .. Build.Docker(Inside() with { State = state, Published = [] }),
            .. Holes,
        ];

    /// <summary>
    /// The rule asks the map whether a container runs. The scanner goes by another list of states, and in these the two
    /// do not agree.
    /// </summary>
    [Theory]
    [InlineData("restarting", true)]
    [InlineData("restarting", false)]
    [InlineData("removing", true)]
    [InlineData("a state that Docker does not have yet", true)]
    public async Task ARestartingContainerForgetsNoWay(string state, bool isOpen)
    {
        using var server = new SeenServer();
        await server.Visit(Holed, Web([], B));
        for (var i = 0; i < 2; i++)
        {
            var visit = await server.Visit(Restarting(state), isOpen ? Web([], B) : Web([]));
            Assert.Null(Its(visit, "R-HOLE-01").StatusDetail); // it was checked
            IsUp(visit, Again);
        }

        IsUp(await server.Visit(Restarting(state), Web([FileOfB])), Again);
        IsUp(await server.Visit(Holed, Web([FileOfB])), Until(FileOfB));
        IsDown(await server.Visit(Holed, Web([])));
    }

    /// <summary>The port, and a site beside it whose file was shut before.</summary>
    [Fact]
    public async Task ARestartForgetsNoneOfTwoWays()
    {
        using var server = new SeenServer();
        await server.Visit(Port(open: true), Web([], B));
        IsUp(await server.Visit(Port(open: true), Web([FileOfB])), null);
        IsUp(await server.Visit(Restarting(), Web([])), Again);
        IsUp(await server.Visit(Port(open: false), Web([FileOfB])), Until(FileOfB));
        IsDown(await server.Visit(Port(open: false), Web([])));
    }

    /// <summary>Docker still names the port of a container that is about to go. We see that way, and the other one stays.</summary>
    [Fact]
    public async Task AWayThatWeStillSeeWhileItDoesNotRunClosesNoOther()
    {
        Observation[] going =
        [
            .. Without("docker", Port(open: true)),
            .. Build.Docker(Inside(address: "0.0.0.0") with { State = "removing" }),
        ];
        using var server = new SeenServer();
        await server.Visit(Port(open: true), Web([], B));
        IsUp(await server.Visit(going, Web([])), null);
        var kept = RecordOf(server)["unmapped"]!["senn"]!["reach_kept"]!.AsArray();
        Assert.Contains("b.example.org", Assert.Single(kept)!.ToJsonString());
        IsUp(await server.Visit(Port(open: false), Web([FileOfB])), Until(FileOfB));
        IsDown(await server.Visit(Port(open: false), Web([])));
    }

    [Fact]
    public async Task ARestartForgetsNoWayFromThePrivateNetwork()
    {
        using var server = new SeenServer();
        await server.Visit(AtHome(), HomeWeb([], B));
        foreach (var seen in new[] { Restarting(), AtHome() })
        {
            var visit = await server.Visit(seen, HomeWeb([FileOfB]));
            Assert.Equal("private_network", Facts(Its(visit, "R-HOLE-01"))["reach_from"]);
        }

        var end = await server.Visit(AtHome(), HomeWeb([]));
        Assert.Equal("this_server", Facts(Its(end, "R-HOLE-01"))["reach_from"]);
    }

    /// <summary>One that nobody outside gets to has nothing to keep. What we say of it is what we see.</summary>
    [Fact]
    public async Task ARestartKeepsNothingWhenThereWasNoWayIn()
    {
        using var server = new SeenServer();
        await server.Visit(Holed, Web([]));
        for (var i = 0; i < 2; i++)
        {
            var visit = await server.Visit(Restarting(), Web([]));
            Assert.Equal(
                (3, "unknown"),
                (Its(visit, "R-HOLE-01").SeverityId, Facts(Its(visit, "R-HOLE-01"))["reach_from"])
            );
            Assert.Null(RecordOf(server)["unmapped"]!["senn"]!["reach_kept"]);
            Assert.DoesNotContain(NotLooked, Part(visit, Yours));
        }
    }

    /// <summary>Two containers of one project, with a site for each.</summary>
    private static Observation[] Till(string state = "running")
    {
        Container In(string name, int port) =>
            Build.Container(name, project: "till", published: [new("127.0.0.1", port, 80, "tcp")]) with
            {
                HasHealthcheck = false,
            };
        List<Container> all = [In("till-a", 9999), In("till-b", 9998)];
        return state == "running"
            ?
            [
                .. Build.Listeners(("tcp", "0.0.0.0", 443), ("tcp", "127.0.0.1", 9998), ("tcp", "127.0.0.1", 9999)),
                .. Build.Docker([.. all]),
            ]
            :
            [
                .. Build.Listeners(("tcp", "0.0.0.0", 443)),
                .. Build.Docker([.. all.Select(c => c with { State = state, Published = [] })]),
            ];
    }

    private static readonly (string, string) OfTillB = ("b.example.org", "127.0.0.1:9998");

    private static (string, string) ReachOfTill(Visit visit)
    {
        var facts = Facts(visit.Records.First(r => r.Resources[0].Uid == "docker-app/till"));
        return (facts["reach_from"], facts["reach_rests_on"]);
    }

    [Fact]
    public async Task AProjectWhoseContainersAllRestartForgetsNoWay()
    {
        var open = ("anywhere", "the site b.example.org passes it on");
        using var server = new SeenServer();
        await server.Visit(Till(), Web([], OfTillB));
        Assert.Equal(open, ReachOfTill(await server.Visit(Till("restarting"), Web([], OfTillB))));
        Assert.Equal(open, ReachOfTill(await server.Visit(Till("restarting"), Web([FileOfB]))));
        Assert.Equal(open, ReachOfTill(await server.Visit(Till(), Web([FileOfB]))));
        Assert.Equal("this_server", ReachOfTill(await server.Visit(Till(), Web([]))).Item1);
    }

    // ---- what counts as the same way ----

    /// <summary>Two names that are too long for the sentence, and the same as far as it goes.</summary>
    [Fact]
    public async Task TwoSitesWithTheSameShortenedNameAreNotOne()
    {
        var start = string.Join('.', Enumerable.Repeat(new string('x', 60), 3));
        using var server = new SeenServer();
        await server.Visit(
            Holed,
            Web([], (start + ".one.example.org", A.Item2), (start + ".two.example.org", A.Item2))
        );
        IsUp(await server.Visit(Holed, Web([FileOfB], (start + ".one.example.org", A.Item2))), null);
        IsUp(await server.Visit(Holed, Web([FileOfB])), Until(FileOfB));
        IsDown(await server.Visit(Holed, Web([])));
    }

    /// <summary>Two notes about one way disagree on what was not read. Only what neither of them could read counts.</summary>
    [Fact]
    public async Task OfTwoNotesAboutOneWayBothCount()
    {
        using var server = new SeenServer();
        await server.Visit(Holed, Web([], B, B));
        await server.Visit(Holed, Web([FileOfB], B));
        Change(server, ours => ours["reach_kept"]![0]!["unread_then"]!["web"] = new JsonArray(FileOfC));
        IsUp(await server.Visit(Holed, Web([FileOfB, FileOfC])), Until($"{FileOfB} and {FileOfC}"));
    }

    /// <summary>The list holds a way from the private network. It keeps nothing up that was open to anywhere.</summary>
    [Fact]
    public async Task AKeptWayOfAnotherWidthDoesNotCount()
    {
        using var server = new SeenServer();
        await server.Visit(Holed, Web([], A, B));
        await server.Visit(Holed, Web([FileOfB], A));
        Change(server, ours =>
        {
            var kept = ours["reach_kept"]!.AsArray();
            var b = kept.Single(k => k!.ToJsonString().Contains("b.example.org"))!.DeepClone();
            b["facts"]!["reach_from"] = "private_network";
            ours["reach_kept"] = new JsonArray(b);
        });
        IsDown(await server.Visit(Holed, Web([FileOfB])));
    }

    /// <summary>The map of the last visit is gone. The one before it saw a way from anywhere, and that one was seen closed.</summary>
    [Fact]
    public async Task AnOlderVisitThatSawAWiderWayBringsNothingBack()
    {
        using var server = new SeenServer();
        await server.Visit(Holed, Web([], A));
        await server.Visit(AtHome(), HomeWeb([], B));
        File.Delete(
            Path.Combine(Directory.EnumerateDirectories(Path.Combine(server.Data, "visits")).Max()!, "reach.json")
        );
        var kept = await server.Visit(AtHome(), HomeWeb([FileOfB]));
        Assert.Equal("private_network", Facts(Its(kept, "R-HOLE-01"))["reach_from"]);
        Assert.Null(RecordOf(server)["unmapped"]!["senn"]!["reach_kept"]);
    }

    /// <summary>Another file is shut on each visit that sees the site, so each was read once. Only the record remembers it.</summary>
    [Fact]
    public async Task WhatIsReadNowCountsForAWayThatWeSee()
    {
        using var server = new SeenServer();
        await server.Visit(Holed, Web([FileOfC], B));
        await server.Visit(Holed, Web([FileOfB], B));
        Directory.Delete(Path.Combine(server.Data, "visits"), true);
        IsUp(await server.Visit(Holed, Web([FileOfC])), Until(FileOfC));
        IsDown(await server.Visit(Holed, Web([])));
    }

    /// <summary>A project has the ways of all its containers.</summary>
    [Fact]
    public async Task AProjectKeepsTheWaysOfAllItsContainers()
    {
        using var server = new SeenServer();
        await server.Visit(Till(), Web([], A, OfTillB));
        await server.Visit(Till(), Web([FileOfB], A));
        Assert.Equal(
            ("anywhere", "the site b.example.org passes it on"),
            ReachOfTill(await server.Visit(Till(), Web([FileOfB])))
        );
        Assert.Equal("this_server", ReachOfTill(await server.Visit(Till(), Web([]))).Item1);
    }

    // ---- a file that we could read while we saw the way ----

    /// <summary>One name in two files. The first file is shut while the second one still shows the site, and then the second one goes.</summary>
    [Theory]
    [InlineData(1, true)]
    [InlineData(1, false)]
    [InlineData(35, true)]
    [InlineData(35, false)]
    public async Task ASiteInTwoFilesStaysUntilBothAreRead(int shutBefore, bool isStillThere)
    {
        using var server = new SeenServer();
        await server.Visit(Holed, Web([], B, B));
        for (var i = 0; i < shutBefore; i++)
        {
            IsUp(await server.Visit(Holed, Web([FileOfB], B)), null);
        }

        for (var i = 0; i < 3; i++)
        {
            IsUp(await server.Visit(Holed, Web([FileOfB])), Until(FileOfB));
        }

        if (isStillThere)
        {
            IsUp(await server.Visit(Holed, Web([], B)), null);
        }

        IsDown(await server.Visit(Holed, Web([])));
    }

    /// <summary>The same when the scanner fails while the file is shut, and when the way was hidden in between.</summary>
    [Fact]
    public async Task WhatWasReadOnceIsNotForgottenInBetween()
    {
        using var server = new SeenServer();
        await server.Visit(Holed, Web([], B, B));
        IsUp(await server.Visit(Without("docker.holes", Holed), NoScan, Web([FileOfB], B)), null);
        IsUp(await server.Visit(Holed, NoWeb), Until("the files of the web server"));
        IsUp(await server.Visit(Holed, Web([FileOfB], B)), null);
        IsUp(await server.Visit(Holed, Web([FileOfB])), Until(FileOfB));
        IsDown(await server.Visit(Holed, Web([])));
    }

    /// <summary>One file was shut on every visit that saw the way, the other one only on the later ones.</summary>
    [Fact]
    public async Task OnlyWhatWasReadOnceHasToBeReadAgain()
    {
        using var server = new SeenServer();
        await server.Visit(Holed, Web([FileOfC], B, B));
        IsUp(await server.Visit(Holed, Web([FileOfB, FileOfC], B)), null);
        var visit = await server.Visit(Holed, Web([FileOfB, FileOfC]));
        IsUp(visit, Until(FileOfB));
        Assert.DoesNotContain(FileOfC, Part(visit, Yours));
        IsDown(await server.Visit(Holed, Web([FileOfC])));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(35)]
    public async Task AFileThatWasNeverReadKeepsNothingUp(int seen)
    {
        using var server = new SeenServer();
        for (var i = 0; i < seen; i++)
        {
            await server.Visit(Holed, Web([FileOfC], B));
            Assert.Null(RecordOf(server)["unmapped"]!["senn"]!["reach_kept"]);
        }

        IsDown(await server.Visit(Holed, Web([FileOfC])));
    }

    /// <summary>The saved visits are gone, so nobody can say what was read. The next visit that sees the way starts anew.</summary>
    [Fact]
    public async Task WithoutTheSavedVisitsTheNextSightCounts()
    {
        using var server = new SeenServer();
        await server.Visit(Holed, Web([FileOfC], B));
        Directory.Delete(Path.Combine(server.Data, "visits"), true);
        await server.Visit(Holed, Web([FileOfC], B));
        IsDown(await server.Visit(Holed, Web([FileOfC])));
    }

    /// <summary>The saved visits are gone, and the record still knows what was read while we saw the way.</summary>
    [Fact]
    public async Task WhatTheRecordRemembersCountsWithoutTheSavedVisits()
    {
        using var server = new SeenServer();
        await server.Visit(Holed, Web([FileOfC], B, B));
        await server.Visit(Holed, Web([FileOfB, FileOfC], B));
        Directory.Delete(Path.Combine(server.Data, "visits"), true);
        IsUp(await server.Visit(Holed, Web([FileOfB, FileOfC])), Until(FileOfB));
        IsDown(await server.Visit(Holed, Web([FileOfC])));
    }

    // ---- our own files ----

    private static string FileOf(SeenServer server) =>
        Directory
            .EnumerateFiles(Path.Combine(server.Data, "records"))
            .Single(f => File.ReadAllText(f).Contains("\"R-HOLE-01\""));

    private static JsonObject RecordOf(SeenServer server) =>
        JsonNode.Parse(File.ReadAllText(FileOf(server)))!.AsObject();

    private static void Change(SeenServer server, Action<JsonNode> change)
    {
        var record = RecordOf(server);
        change(record["unmapped"]!["senn"]!);
        File.WriteAllText(FileOf(server), record.ToJsonString());
    }

    /// <summary>A record as the version before this one wrote it: one kept way, and what was not read then.</summary>
    [Fact]
    public async Task ARecordWithOneKeptWayIsReadAsThatWay()
    {
        using var server = new SeenServer();
        await server.Answer(Its(await server.Visit(Holed, Web([FileOfC], A, B)), "R-HOLE-01"), "intended");
        await server.Visit(Holed, Web([FileOfB, FileOfC]));
        Change(server, ours =>
        {
            ours.AsObject().Remove("reach_kept");
            Assert.Equal("""{"web":["/etc/nginx/sites-enabled/c"],"docker":[]}""", Sorted(ours));
        });
        for (var i = 0; i < 2; i++)
        {
            var visit = await server.Visit(Holed, Web([FileOfB, FileOfC]));
            var record = Its(visit, "R-HOLE-01");
            Assert.Equal((4, FindingRecord.Answered), (record.SeverityId, record.StatusId));
            Assert.Null(RecordOf(server)["unmapped"]!["senn"]!["reach_kept"]);
        }

        var down = Its(await server.Visit(Holed, Web([FileOfC])), "R-HOLE-01");
        Assert.Equal((3, FindingRecord.Answered), (down.SeverityId, down.StatusId));

        static string Sorted(JsonNode ours) =>
            new JsonObject
            {
                ["web"] = ours["reach_unread_then"]!["web"]!.DeepClone(),
                ["docker"] = ours["reach_unread_then"]!["docker"]!.DeepClone(),
            }.ToJsonString();
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("[null, {}, { \"facts\": null }, { \"facts\": {} }]")]
    [InlineData(
        "[{ \"facts\": { \"reach_from\": \"everywhere\", \"reach_rests_on\": null }, \"unread_then\": { \"web\": null } }]"
    )]
    [InlineData("[{ \"facts\": { \"reach_from\": \"anywhere\", \"reach_rests_on\": \"x\" }, \"unread_then\": null }]")]
    [InlineData("7")]
    public async Task ADamagedListOfWaysEndsNoVisit(string kept)
    {
        using var server = new SeenServer();
        await server.Visit(Holed, Web([], A, B));
        await server.Visit(Holed, Web([FileOfB], A));
        Change(server, ours => ours["reach_kept"] = JsonNode.Parse(kept));
        await server.Visit(Holed, Web([FileOfB], A));
        await server.Visit(Holed, Web([FileOfB]));
        IsDown(await server.Visit(Holed, Web([])));
    }

    // ---- the line promises only what brings it down ----

    [Fact]
    public async Task TheLineDoesNotNameAFileWhenTheScannerFailsToo()
    {
        using var server = new SeenServer();
        await server.Visit(Holed, Web([], A));
        var noScan = Without("docker.holes", Holed);
        var both = await server.Visit(noScan, NoScan, Web([FileOfB]));
        IsUp(both, Again);
        Assert.DoesNotContain(FileOfB, Part(both, Yours));
        IsUp(await server.Visit(noScan, NoScan, Web([])), Again);
        IsDown(await server.Visit(Holed, Web([])));
    }

    /// <summary>Two containers of one image are one item. For one of them the scanner gave nothing, so the file alone does not bring it down.</summary>
    [Fact]
    public async Task OneOfTwoThatWasNotCheckedCountsForTheLineOfBoth()
    {
        static Observation[] Two(bool all) =>
            [
                .. Build.Listeners(("tcp", "0.0.0.0", 443), ("tcp", "127.0.0.1", 9999), ("tcp", "127.0.0.1", 9998)),
                .. Build.Docker(Inside(), Inside("till", port: 9998) with { Image = Inside().Image }),
                Build.Seen(
                    "docker.holes",
                    ((ImageHolesData)Build.Holes(Build.HolesIn("shop", criticalFix: 1))[0].Data!) with
                    {
                        Containers =
                        [
                            Build.HolesIn("shop", criticalFix: 1),
                            .. all
                                ? [Build.HolesIn("till", criticalFix: 1) with { Image = "shop:1" }]
                                : (ContainerHoles[])[],
                        ],
                    }
                ) with
                {
                    Gaps = all
                        ? []
                        :
                        [
                            new Gap("the image of till", "the scanner gave no answer", "R-HOLE-01")
                            {
                                Subjects = ["docker/till"],
                            },
                        ],
                },
            ];
        using var server = new SeenServer();
        var first = await server.Visit(Two(all: true), Web([], A, ("till.example.org", "127.0.0.1:9998")));
        Assert.Contains("2 containers", Part(first, Yours));
        var visit = await server.Visit(Two(all: false), Web([FileOfB]));
        var yours = Part(visit, Yours);
        Assert.Contains(Again, yours);
        Assert.DoesNotContain(FileOfB, yours);
    }

    // ---- two files that look the same without their secret ----

    [Fact]
    public async Task AnotherFileWithSomethingLikeASecretIsAnotherFile()
    {
        const string start = "/etc/nginx/sites-enabled/ghp_",
            one = start + "0123456789abcdefghij0123456789abcdef",
            other = start + "9876543210abcdefghij0123456789abcdef";
        using var server = new SeenServer();
        await server.Visit(Holed, Web([one], A));
        foreach (var shut in new[] { [other], [one, other], new[] { one } })
        {
            var visit = await server.Visit(Holed, Web(shut));
            IsUp(visit, Until("/etc/nginx/sites-enabled/\\[removed\\]"));
            Assert.DoesNotContain("0123456789abcdef", visit.Note);
            Assert.DoesNotContain("0123456789abcdef", RecordOf(server).ToJsonString());
        }

        IsDown(await server.Visit(Holed, Web([])));
    }

    /// <summary>Two sites whose names differ only in that are not one site either.</summary>
    [Fact]
    public async Task AnotherSiteWithSomethingLikeASecretIsAnotherSite()
    {
        var one = ("ghp_0123456789abcdefghij0123456789abcdef.example.org", "127.0.0.1:9999");
        var other = ("ghp_9876543210abcdefghij0123456789abcdef.example.org", "127.0.0.1:9999");
        using var server = new SeenServer();
        await server.Visit(Holed, Web([], one, other));
        IsUp(await server.Visit(Holed, Web([FileOfB], one)), null);
        IsUp(await server.Visit(Holed, Web([FileOfB])), Until(FileOfB));
        IsDown(await server.Visit(Holed, Web([])));
    }

    // ---- at random ----

    /// <summary>
    /// Two sites and a port come and go, one of the sites in two files, and so does what we can read. Now and then the container is stopped, or it restarts. It never stands lower than on the visit before while
    /// a way that we saw was not seen closed, and once all is read it says what is so.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task ItNeverComesDownWhileAWayWeSawMayBeOpen(int seed)
    {
        const string fileOfA = "/etc/nginx/sites-enabled/a";
        var random = new Random(seed);
        bool Is(int oneIn) => random.Next(oneIn) == 0;
        for (var run = 0; run < 60; run++)
        {
            using var server = new SeenServer();
            var (a, b, more, port) = (Is(2), true, Is(2), Is(3)); // more: b stands in a second file
            var (shutA, shutB, shutMore) = (false, false, false);
            bool openA = false,
                openB = false,
                openMore = false,
                openPort = false; // what we saw, and did not see closed since
            var (trail, last) = ("", 0);
            for (var i = 0; i < 10; i++)
            {
                if (i > 0)
                {
                    (a, b, more, port) = (a ^ Is(4), b ^ Is(4), more ^ Is(4), port ^ Is(5));
                }

                var all = i is 0 or 9;
                bool Hidden(int oneIn) => !all && Is(oneIn);
                // A file that is shut mostly stays so for some visits.
                (shutA, shutB, shutMore) = (!all && shutA ^ Is(3), !all && shutB ^ Is(3), !all && shutMore ^ Is(3));
                var (noWeb, noDocker, noSs, noScan) = (Hidden(8), Hidden(8), Hidden(8), Hidden(8));
                var web = noWeb
                    ? NoWeb
                    : Web(
                        [.. Those((shutA, fileOfA), (shutB, FileOfB), (shutMore, FileOfC))],
                        [.. Those((a && !shutA, A), (b && !shutB, B), (more && !shutMore, B))]
                    );
                var isStopped = Hidden(8);
                var restarts = isStopped && Is(2);
                var seen =
                    restarts ? Restarting()
                    : isStopped ? Stopped()
                    : Port(port);
                seen = noDocker ? [.. Without("docker", seen), .. NoDocker] : seen;
                seen = noSs ? [.. Without("host.listeners", seen), .. NoSs] : seen;
                seen = noScan ? [.. Without("docker.holes", seen), .. NoScan] : seen;
                openA = noWeb || noDocker || isStopped || shutA ? openA : a;
                openB = noWeb || noDocker || isStopped || shutB ? openB : b;
                openMore = noWeb || noDocker || isStopped || shutMore ? openMore : more;
                openPort = noDocker || isStopped ? openPort : port;
                var record = Its(await server.Visit(seen, web), "R-HOLE-01");
                trail +=
                    $" {(a ? "a" : "")}{(b ? "b" : "")}{(more ? "m" : "")}{(port ? "p" : "")}"
                    + $"[{(shutA ? "a" : "")}{(shutB ? "b" : "")}{(shutMore ? "m" : "")}{(noWeb ? "W" : "")}{(noDocker ? "D" : "")}{(noSs ? "S" : "")}{(noScan ? "H" : "")}{(restarts ? "restarting" : isStopped ? "stopped" : "")}]"
                    + $":{record.SeverityId}";
                // Without the scanner, or stopped, a finding is as bad as on the visit before, so a new way does not raise it yet.
                var mayBeLow = !(openA || openB || openMore || openPort) || (noScan || isStopped) && last == 3;
                Assert.True(record.SeverityId == 4 || mayBeLow, $"too low, run {run}:{trail}");
                last = record.SeverityId;
                Assert.True(
                    !all || record.SeverityId == (a || b || more || port ? 4 : 3),
                    $"not true, run {run}:{trail}"
                );
            }
        }

        static IEnumerable<T> Those<T>(params (bool Is, T It)[] all) => all.Where(x => x.Is).Select(x => x.It);
    }
}
