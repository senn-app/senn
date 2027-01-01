using System.Text.RegularExpressions;
using Checkup.Answers;
using Checkup.Judge;
using Checkup.Notes;
using Checkup.Plugins.KnownHoles;
using Checkup.Probes;
using Checkup.Reach;
using Checkup.Records;
using Checkup.Rules;
using Checkup.Tests.Support;

namespace Checkup.Tests;

/// <summary>From where a finding can be reached, and what stands first because of it.</summary>
public class OrderTests
{
    private const string Yours = "Yours to decide";

    private static PortBinding On(string address, int port = 9999) => new(address, port, 80, "tcp");

    /// <summary>A container with a finding of medium severity: it is set to run as root.</summary>
    private static Container Root(string name, params PortBinding[] published) =>
        Build.Container(name, user: "root", project: "", published: published);

    private static ContainerHoles Holes(string name, string image, int critical, int high = 0) =>
        Build.HolesIn(name, criticalFix: critical, highFix: high) with
        {
            Image = image,
        };

    private static Observation[] Sites(params (string Name, string To)[] sites) =>
        [
            Build.Seen(
                "web",
                new WebState(
                    "www-data",
                    [.. sites.Select(s => new Site([s.Name], ["443 ssl"], [s.To], true, "/etc/nginx/x"))],
                    [],
                    []
                )
            ),
        ];

    private static IReadOnlyDictionary<string, string> Facts(FindingRecord r) => r.Unmapped.Ours.Evidence[0].Facts;

    private static FindingRecord About(Visit visit, string rule, string name) =>
        Assert.Single(visit.Records, r =>
            r.FindingInfo.Analytic.Uid == rule && r.Resources[0].Name == name && r.StatusId != FindingRecord.Gone
        );

    private static string[] Items(string note) =>
        Regex
            .Split(NoteTests.WithoutIds(CheckupTests.Section(note, Yours)), @"\n(?=\d+\. )")
            .Skip(1)
            .Select(i => Regex.Replace(i.Split("\n\n")[0], @"\s*\n\s+", " ").Trim())
            .ToArray();

    // ---- the facts ----

    [Theory]
    [InlineData("0.0.0.0", "anywhere", "Docker publishes its port on this server as port 9999, on every IPv4 address")]
    [InlineData(
        "10.0.0.5",
        "private_network",
        "Docker publishes its port on this server as port 9999, on the private address 10.0.0.5"
    )]
    [InlineData("127.0.0.1", "this_server", "Docker publishes its port on this server as port 9999, on 127.0.0.1")]
    [InlineData(null, "containers_only", "Docker publishes no port for it")]
    public void AFindingAboutAContainerSaysFromWhereAndWhy(string? address, string from, string rests)
    {
        var visit = NoteTests.VisitOf([
            .. Build.Listeners(("tcp", "127.0.0.1", 1)),
            .. Build.Docker(Root("shop", address is null ? [] : [On(address)])),
        ]);
        var facts = Facts(About(visit, "R-PRIV-02", "shop"));
        Assert.Equal((from, rests), (facts["reach_from"], facts["reach_rests_on"]));
        Assert.All(visit.Records, Schema.AssertValid);
    }

    [Fact]
    public void ASiteThatLeadsToAContainerIsItsWayIn()
    {
        var visit = NoteTests.VisitOf([
            .. Build.Listeners(("tcp", "0.0.0.0", 443), ("tcp", "127.0.0.1", 9999)),
            .. Build.Docker(Root("shop", On("127.0.0.1"))),
            .. Sites(("shop.example.org", "127.0.0.1:9999")),
        ]);
        var facts = Facts(About(visit, "R-PRIV-02", "shop"));
        Assert.Equal(
            ("anywhere", "the site shop.example.org passes it on", "docker, host.listeners, web"),
            (facts["reach_from"], facts["reach_rests_on"], facts["reach_seen_by"])
        );
    }

    [Fact]
    public void APortAndAnAppSayItToo()
    {
        var visit = NoteTests.VisitOf([
            .. Build.Listeners(("tcp", "0.0.0.0", 9100)),
            .. Build.Kube(Build.Workload(Build.KContainer(runAsUser: 0, hostPorts: [9998]))),
        ]);
        Assert.Equal("anywhere", Facts(About(visit, "R-REACH-02", "port 9100 (tcp)"))["reach_from"]);
        Assert.Equal(
            "it listens on every IPv4 address",
            Facts(About(visit, "R-REACH-02", "port 9100 (tcp)"))["reach_rests_on"]
        );
        Assert.Equal("anywhere", Facts(About(visit, "R-PRIV-02", "shop/web"))["reach_from"]);
        Assert.Contains("the cluster opens port 9998", Facts(About(visit, "R-PRIV-02", "shop/web"))["reach_rests_on"]);
    }

    [Fact]
    public void WhatCannotBeReachedHasNoSuchFact()
    {
        var visit = NoteTests.VisitOf(Build.Basics(units: ["a.service"], groups: ("docker", ["anna"])));
        Assert.NotEmpty(visit.Records);
        Assert.All(visit.Records, r => Assert.DoesNotContain(Facts(r).Keys, k => k.StartsWith("reach_")));
        Assert.Contains(
            "Rated medium. It is no port, container or app, so from where it can be reached does not count here.",
            NoteRenderer.Render(visit)
        );
    }

    /// <summary>Every finding about something that can be reached has both, whichever rule it is from.</summary>
    [Fact]
    public void NoRuleIsLeftOut() =>
        Assert.All(RuleTests.All, c =>
            Assert.All(
                NoteTests
                    .VisitOf(c.Seen)
                    .Records.Where(r => r.FindingInfo.Analytic.Uid != KnownHoles.Rule) // they are without Docker's answer there
                    .Where(r => r.Resources[0].Type is "container" or "workload" or "app" or "listener"),
                r =>
                {
                    Assert.True(Facts(r).ContainsKey("reach_from"), $"{c.Name}: {r.FindingInfo.Title}");
                    Assert.NotEmpty(Facts(r)["reach_rests_on"]);
                    Assert.DoesNotContain("not among the ways in", Facts(r)["reach_rests_on"]);
                }
            )
        );

    /// <summary>An answer was given to the finding and not to its reach. A new way in asks again only by the severity.</summary>
    [Fact]
    public async Task TheFactsAskNothingAgain()
    {
        using var server = new SeenServer();
        var visit = await server.Visit(Build.Docker(Root("shop")));
        await server.Answer(About(visit, "R-PRIV-02", "shop"), "intended");
        visit = await server.Visit(Build.Docker(Root("shop", On("0.0.0.0"))));
        var record = About(visit, "R-PRIV-02", "shop");
        Assert.Equal((FindingRecord.Answered, "anywhere"), (record.StatusId, Facts(record)["reach_from"]));
    }

    // ---- kept from an earlier visit ----

    private static readonly Observation[] NoDocker = [Build.Blind("docker", Sight.Failed, "Docker gave no answer")];

    /// <summary>Nobody could look, so its reach is from then, and the line says so.</summary>
    [Fact]
    public async Task AKeptFindingSaysThatItsReachIsFromThen()
    {
        using var server = new SeenServer();
        await server.Visit(Build.Docker(Root("shop", On("0.0.0.0", 443))));
        for (var i = 0; i < 2; i++)
        {
            var visit = await server.Visit(NoDocker);
            var record = About(visit, "R-PRIV-02", "shop");
            Assert.NotNull(record.StatusDetail);
            Assert.Equal(("anywhere", "2030-03-05"), (Facts(record)["reach_from"], Facts(record)["reach_as_of"]));
            Assert.Contains(
                "That was so on 5 March 2030. This time we could not look.",
                Assert.Single(Items(visit.Note), l => l.Contains("shop"))
            );
            Schema.AssertValid(record);
        }

        var again = await server.Visit(Build.Docker(Root("shop")));
        Assert.DoesNotContain("reach_as_of", Facts(About(again, "R-PRIV-02", "shop")).Keys);
        Assert.DoesNotContain("That was so on", again.Note);
    }

    /// <summary>The scanner failed, and Docker did not. So somebody could look at the way in, and the list of ways in says the same.</summary>
    [Fact]
    public async Task AKeptFindingHasTheReachOfNowWhenTheMapStillKnowsIt()
    {
        using var server = new SeenServer();
        await server.Visit(Build.Docker(Build.Container("shop")), Build.Holes(Holes("shop", "shop:1", 1)));
        var visit = await server.Visit(
            Build.Docker(Build.Container("shop", published: [On("10.0.0.5")])),
            [Build.Blind("docker.holes", Sight.Failed, "trivy ended with an error")]
        );
        var record = About(visit, "R-HOLE-01", "shop");
        Assert.NotNull(record.StatusDetail);
        Assert.Equal("private_network", Facts(record)["reach_from"]);
        Assert.DoesNotContain("reach_as_of", Facts(record).Keys);
    }

    /// <summary>
    /// The scanner could not look, and the port was closed since. The title and the severity are from then, so the reach is
    /// too: a line never says that there is a way in and that there is none.
    /// </summary>
    [Fact]
    public async Task AKeptFindingWithAWayInDoesNotSayThatThereIsNone()
    {
        using var server = new SeenServer();
        await server.Visit([
            .. Build.Docker(Build.Container("shop", published: [On("0.0.0.0")])),
            .. Build.Holes(Holes("shop", "shop:1", 1)),
        ]);
        var visit = await server.Visit([
            .. Build.Docker(Build.Container("shop", published: [On("127.0.0.1")])),
            Build.Blind("docker.holes", Sight.Failed, "trivy ended with an error"),
        ]);
        var holes = About(visit, "R-HOLE-01", "shop");
        Assert.EndsWith("there is a way in from anywhere", holes.FindingInfo.Title);
        Assert.Equal((4, "anywhere"), (holes.SeverityId, Facts(holes)["reach_from"]));
        Assert.Contains("That was so on 5 March 2030. This time we could not look.", visit.Note);
    }

    /// <summary>The web server's files could not be read this time. That closes no way in, and moves nothing down.</summary>
    [Fact]
    public async Task AWayThatNobodyCouldLookAtIsNotClosed()
    {
        Observation[] rest =
        [
            .. Build.Listeners(("tcp", "0.0.0.0", 443), ("tcp", "127.0.0.1", 9999)),
            .. Build.Docker(Build.Container("shop", published: [On("127.0.0.1")])),
            .. Build.Holes(Holes("shop", "shop:1", 1)),
        ];
        using var server = new SeenServer();
        var first = await server.Visit(rest, Sites(("shop.example.org", "127.0.0.1:9999")));
        Assert.Equal(4, About(first, "R-HOLE-01", "shop").SeverityId);
        await server.Answer(About(first, "R-HOLE-01", "shop"), "intended");
        for (var i = 0; i < 2; i++)
        {
            var blind = await server.Visit(rest, [Build.Blind("web", Sight.NotAllowed, "we may not read its files")]);
            var record = About(blind, "R-HOLE-01", "shop");
            Assert.Equal((4, FindingRecord.Answered), (record.SeverityId, record.StatusId));
            Assert.Equal(("anywhere", "2030-03-05"), (Facts(record)["reach_from"], Facts(record)["reach_as_of"]));
            Assert.EndsWith("1 critical, and there is a way in from anywhere", record.FindingInfo.Title);
        }

        // Somebody looked, and the site is not there any more.
        var closed = About(await server.Visit(rest, Sites(("shop.example.org", "127.0.0.1:1"))), "R-HOLE-01", "shop");
        Assert.Equal((3, "this_server"), (closed.SeverityId, Facts(closed)["reach_from"]));
    }

    /// <summary>A record of an older version has no such facts. It counts as not known, so it does not move down.</summary>
    [Fact]
    public async Task AKeptRecordOfAnOlderVersionCountsAsNotKnown()
    {
        using var server = new SeenServer();
        await server.Visit(Build.Docker(Root("shop")));
        foreach (var file in Directory.EnumerateFiles(Path.Combine(server.Data, "records")))
        {
            File.WriteAllText(file, Regex.Replace(File.ReadAllText(file), @",\s*""reach_\w+"": ""[^""]*""", ""));
            Assert.DoesNotContain("reach_", File.ReadAllText(file));
        }

        var visit = await server.Visit(NoDocker);
        Assert.Contains(
            "We do not know from where it can be reached, so we count it as open to anywhere. We know this from: we could not look this time, and the last note did not write it down.",
            Assert.Single(Items(visit.Note), l => l.Contains("shop"))
        );
    }

    // ---- the second opinion ----

    /// <summary>The name of a site is the one thing in the new facts that was not in a finding before.</summary>
    [Fact]
    public async Task NothingNewSlipsPastTheScrubbing()
    {
        const string secret = "ghp_0123456789abcdefghij0123456789abcdef";
        using var server = new SeenServer();
        var visit = await server.Visit(
            Build.Listeners(("tcp", "0.0.0.0", 443), ("tcp", "127.0.0.1", 9999)),
            Build.Docker(Root("shop", On("127.0.0.1"))),
            Sites(($"{secret}.example.org", "127.0.0.1:9999"))
        );
        Assert.Equal(
            "the site [removed].example.org passes it on",
            Facts(About(visit, "R-PRIV-02", "shop"))["reach_rests_on"]
        );
        var json = new RecordStore(server.Data).ReadFindings(visit.Id);
        var asked = Assert.Single(JudgePrompt.Build(json, HostProfile.From(visit.Observations, visit.Reach, 1))).Text;
        Assert.Contains("\"reach_from\":\"anywhere\"", asked);
        Assert.Contains("\"reach_rests_on\":\"the site [removed].example.org passes it on\"", asked);
        Assert.DoesNotContain(
            "0123456789abcdefghij",
            asked + visit.Note + System.Text.Encoding.UTF8.GetString(json.Span)
        );
    }

    // ---- the order ----

    private static readonly Observation[] Steps =
    [
        .. Build.Listeners(("tcp", "0.0.0.0", 443)),
        .. Build.Docker(
            Root("a-inside"),
            Root("b-private", On("10.0.0.5", 9991)),
            Root("c-unknown") with
            {
                NetworkMode = "host",
            },
            Root("d-open", On("0.0.0.0", 443))
        ),
    ];

    [Fact]
    public void AmongEqualsWhatIsOpenComesFirst()
    {
        var line = Assert.Single(Items(NoteRenderer.Render(NoteTests.VisitOf(Steps))), l => l.Contains("a-inside"));
        // Not known is no place behind open to anywhere, so between those two the name decides.
        Assert.Contains(": c-unknown, d-open, b-private, a-inside.", line);
        Assert.Contains("It stands here because of c-unknown. Rated medium. We do not know", line);
    }

    [Fact]
    public void HowBadItIsStaysFirst()
    {
        var items = Items(
            NoteRenderer.Render(
                NoteTests.VisitOf([
                    .. Build.Listeners(("tcp", "0.0.0.0", 443)),
                    .. Build.Docker(
                        Build.Container("z-powerful", privileged: true, project: ""),
                        Root("a-open", On("0.0.0.0", 443))
                    ),
                ])
            )
        );
        Assert.Contains("z-powerful", items[0]);
        Assert.Contains("a-open", items[1]);
        Assert.Contains("Rated high. No way in from outside that we saw", items[0]);
        Assert.Contains("Rated medium, and open to anywhere as far as we can see.", items[1]);
    }

    /// <summary>The rule of the first comes after the rule of the second in the table, and its container is open.</summary>
    [Fact]
    public void AnOpenOneOfALaterRuleStandsBeforeOneInside()
    {
        var items = Items(
            NoteRenderer.Render(
                NoteTests.VisitOf([
                    .. Build.Docker(
                        Root("inside"),
                        Build.Container("open", restarts: 20, published: [On("0.0.0.0", 443)])
                    ),
                ])
            )
        );
        Assert.Contains("open", items[0]);
        Assert.Contains("inside", items[1]);
    }

    /// <summary>Doubt moves nothing into another step, and among equals it goes first, so missing data never moves a finding down.</summary>
    [Fact]
    public void AmongEqualsWhatMayBeWiderComesFirst()
    {
        var note = NoteRenderer.Render(
            NoteTests.VisitOf([
                .. Build.Docker(
                    Root("a-alone") with
                    {
                        NetworkMode = "none",
                    },
                    Root("b-doubt"),
                    Root("c-private", On("10.0.0.5"))
                ),
                Build.Blind("web", Sight.NotAllowed, "we may not read its files"),
            ])
        );
        var line = Assert.Single(Items(note), l => l.Contains("a-alone"));
        Assert.Contains(": c-private, b-doubt, a-alone.", line);
        Assert.Contains("open to the private network, unless the web server passes it on.", line);
    }

    [Fact]
    public void TheReasonSaysTheDoubt()
    {
        var note = NoteRenderer.Render(
            NoteTests.VisitOf([
                .. Build.Docker(Root("shop")),
                Build.Blind("web", Sight.NotAllowed, "we may not read its files"),
            ])
        );
        Assert.Contains(
            "Rated medium. No way in from outside that we saw, unless the web server passes it on. We know this from: Docker publishes no port for it.",
            Assert.Single(Items(note), l => l.Contains("shop"))
        );
        Assert.Contains(", unless the web server passes it on**", note);
    }

    [Fact]
    public void ThenTheNumbersAndThenTheName()
    {
        var visit = NoteTests.VisitOf([
            .. Build.Docker([.. "abcd".Select(n => Build.Container($"{n}"))]),
            .. Build.Holes(Holes("a", "x", 2, 5), Holes("b", "y", 11), Holes("d", "z", 2, 70), Holes("c", "z", 2, 70)),
        ]);
        var found = WeeklyRenderer.Render(visit, [], null);
        Assert.Contains("with a fix: b, c, d, a.", found);
    }

    // ---- why it stands there ----

    /// <summary>A record can lack a number. Then we do not know how bad it is, and that moves it down behind nothing.</summary>
    [Fact]
    public void ANumberWeDoNotHaveMovesNothingDown()
    {
        var visit = NoteTests.VisitOf(Build.Holes(Holes("a", "a:1", 9), Holes("z", "z:1", 1)));
        var records = visit.Records.Select(r =>
        {
            if (r.Resources[0].Name != "z")
            {
                return r;
            }

            var ours = r.Unmapped.Ours;
            var facts = Facts(r).Where(f => f.Key != "critical_fix").ToDictionary();
            return r with { Unmapped = new(ours with { Evidence = [ours.Evidence[0] with { Facts = facts }] }) };
        });
        Assert.Equal(["z", "a"], NoteRenderer.Items(records).SelectMany(i => i).Select(r => r.Resources[0].Name));
    }

    /// <summary>Of every rule there is.</summary>
    [Fact]
    public void EveryLineEndsWithWhyItStandsThere() => Assert.All(RuleTests.All, c =>
        {
            var note = NoteRenderer.Render(NoteTests.VisitOf(c.Seen));
            Assert.All(Items(note), i =>
            {
                var said = i.Split(" What to do: ")[0];
                Assert.Matches("Rated (medium|high|critical)[.,]", said);
                Assert.Matches(
                    "(as far as we can see|No way in from outside that we saw|open to the private network|does not count here|we count it as open to anywhere|on every network of this server|on the public address|there is a way in from anywhere)",
                    said
                );
            });
            Assert.DoesNotMatch(new Regex(@"\b(safe|can wait|not reachable)\b"), CheckupTests.Section(note, Yours));
        });

    /// <summary>As long as Docker, a cluster and a web server let a name get, in every sentence there is.</summary>
    [Fact]
    public async Task NoLineIsEverCut()
    {
        static string Long(char c, int i) => $"{new string(c, 70)}-{i:00000}";
        // Later everything is worse, so each thing that was answered is asked again.
        Container[] Containers(bool later) =>
            Enumerable
                .Range(0, 12)
                .Select(i =>
                    Build.Container(
                        Long('c', i),
                        user: i % 2 == 0 ? "root" : "1000",
                        project: "",
                        privileged: i % 3 == 0,
                        restarts: 2000,
                        published: i % 4 == 0
                            ? [On("127.0.0.1", 7000 + i), On("2001:db8:1111:2222:3333:4444:5555:6666", 5432)]
                            : []
                    ) with
                    {
                        NetworkMode = i == 1 ? "host" : "bridge",
                        Mounts = later ? [new("bind", "/", "/host", true), new("bind", "/etc", "/host-etc", true)] : [],
                    }
                )
                .ToArray();
        Observation[] Seen(bool later)
        {
            var containers = Containers(later);
            return
            [
                .. Build.Listeners([
                    .. Enumerable.Range(0, 9).Select(i => ("tcp", "0.0.0.0", 65000 + i)),
                    ("tcp", "0.0.0.0", 443),
                ]),
                .. Build.Basics(units: [.. Enumerable.Range(0, 5).Select(i => Long('u', i) + ".service")]),
                .. Build.Docker(containers),
                .. Build.Kube(
                    Build.Workload(
                        Build.KContainer(Long('k', 1), runAsUser: 0, hostPorts: [5432, 6379], restarts: 2000)
                    ) with
                    {
                        Namespace = Long('n', 1)[..60],
                        Name = Long('w', 1),
                    }
                ),
                .. Build.Holes([
                    .. containers.Select(
                        (c, i) =>
                            Holes(
                                c.Name,
                                $"registry.example.org/{Long('i', i)}/{Long('j', i)}:latest",
                                (later ? 1000 : 1) + i,
                                10000
                            )
                    ),
                ]),
                Build.Seen(
                    "web",
                    new WebState(
                        "root",
                        [
                            .. containers.Select(
                                (_, i) =>
                                    new Site(
                                        [$"{Long('s', i)}.example.org"],
                                        ["443 ssl"],
                                        [$"127.0.0.1:{7000 + i}"],
                                        true,
                                        "f"
                                    )
                            ),
                        ],
                        [],
                        [.. Enumerable.Range(0, 9).Select(i => "sites-enabled/" + Long('f', i))]
                    )
                ),
            ];
        }

        using var server = new SeenServer();
        var visit = await server.Visit(Seen(false));
        foreach (var r in visit.Records.Where(r => r.SeverityId >= 3 && r.Unmapped.Ours.Decision.Owner == "you"))
        {
            await server.Answer(r, "intended", string.Join(' ', Enumerable.Repeat("because", 24)));
        }

        foreach (
            var seen in new[] { Seen(true), Seen(true).Where(o => o.Probe != "docker").Append(NoDocker[0]).ToArray() }
        )
        {
            foreach (
                var note in new[] { NoteRenderer.Render(NoteTests.VisitOf(seen)), (await server.Visit(seen)).Note }
            )
            {
                var yours = CheckupTests.Section(note, Yours);
                Assert.Contains("\n5. ", yours);
                Assert.All(yours.Split('\n'), l => Assert.InRange(l.Length, 0, NoteRenderer.MaxLine));
                // A name may be shortened by itself. A line never is.
                Assert.All(yours.Split('\n'), l => Assert.False(l.Length > 390 && l.EndsWith('…'), l));
                Assert.All(Items(note), i => Assert.Contains("Rated ", i));
                Assert.DoesNotMatch(@"\n   ?[#>+\-\d]", yours);
            }
        }
    }

    /// <summary>In the weekly note too: what he said, and what is not the same any more, stand at the end of the line.</summary>
    [Fact]
    public void WhatWasSaidIsNeverCutInTheWeeklyNote()
    {
        var name = $"{new string('c', 100)}-0";
        FindingRecord Its(int critical, Answer? answer)
        {
            var visit = NoteTests.VisitOf(Images((name, $"registry.example.org/{new string('i', 90)}", critical, 4)));
            var r = Assert.Single(visit.Records);
            return r with { Unmapped = new(r.Unmapped.Ours with { Answer = answer }) };
        }

        var (then, now) = (Its(1, null), Its(30, null));
        IReadOnlyList<Change> changes =
        [
            new("critical_fix", "critical holes with a fix: 1", "critical holes with a fix: 30", true, false),
        ];
        now = Its(
            30,
            new Answer(ReplyValue.Intended, Build.Earlier, "because", false, Answer.LevelRose)
            {
                ChangedAt = Build.Now,
                ChangedFacts = ["critical_fix"],
                Changes = changes,
            }
        );
        now = now with { FindingInfo = now.FindingInfo with { FirstSeenTime = 0 } };
        var weekly = WeeklyRenderer.Render(
            Build.Visit("v", now),
            [now],
            new WeeklyMark(Build.Earlier, "v0"),
            then: [then]
        );
        var line = Assert.Single(weekly.Split('\n'), l => l.Contains("You answered this"));
        Assert.EndsWith(
            "so we ask again. Your answer was: intended. Then: critical holes with a fix: 1. Now: critical holes with a fix: 30.",
            line
        );
        Assert.InRange(line.Length, 0, NoteRenderer.MaxLine);
    }

    /// <summary>What is asked again stands in the order of the note, whatever the ids are.</summary>
    [Fact]
    public void WhatIsAskedAgainIsInOrderInTheWeeklyNote()
    {
        var again = new Answer(ReplyValue.Intended, Build.Earlier, null, false, Answer.SeverityRose)
        {
            ChangedAt = Build.Now,
        };
        var visit = NoteTests.VisitOf(Steps);
        var records = visit
            .Records.Select(r =>
                r with
                {
                    FindingInfo = r.FindingInfo with { FirstSeenTime = 0 },
                    Unmapped = new(r.Unmapped.Ours with { Answer = again }),
                }
            )
            .OrderByDescending(r => r.Resources[0].Name, StringComparer.Ordinal)
            .ToList();
        foreach (var some in new[] { records, [.. records.AsEnumerable().Reverse()] })
        {
            var weekly = WeeklyRenderer.Render(
                visit with
                {
                    Records = some,
                },
                some,
                new WeeklyMark(Build.Earlier, "v0"),
                then: some
            );
            var names = Regex.Matches(
                CheckupTests.Section(weekly, "Asked again"),
                "The container ([a-d]-[a-z]+) is set"
            );
            Assert.Equal(["c-unknown", "d-open", "b-private", "a-inside"], names.Select(m => m.Groups[1].Value));
        }
    }

    // ---- several parts ----

    /// <summary>A project is as open as its most open part, and in doubt when one of its equal parts is.</summary>
    [Fact]
    public void AProjectTakesItsWidestPart()
    {
        static Container Part(string name, string network, params PortBinding[] published) =>
            Build.Container(name, project: "shop", user: "", published: published) with
            {
                NetworkMode = network,
            };
        var record = Assert.Single(
            NoteTests
                .VisitOf(Build.Docker(Part("a", "bridge"), Part("b", "bridge", On("0.0.0.0")), Part("c", "bridge")))
                .Records,
            r => r.Resources[0].Uid == "docker-app/shop"
        );
        Assert.Equal("anywhere", Facts(record)["reach_from"]);

        // Of two that no port leads to, a proxy in a container gets to the one that has a network.
        record = Assert.Single(
            NoteTests
                .VisitOf(
                    Build.Docker(
                        Part("a", "none"),
                        Part("b", "bridge"),
                        Build.Container("front", project: "", published: [On("0.0.0.0", 443)]) with
                        {
                            Image = "traefik:3",
                        }
                    )
                )
                .Records,
            r => r.Resources[0].Uid == "docker-app/shop"
        );
        Assert.Equal("containers_only", Facts(record)["reach_from"]);
        Assert.Contains("reach_unless", Facts(record).Keys);
    }

    /// <summary>The web server's files can still name a port that nobody looked for. That is no look at the port.</summary>
    [Fact]
    public async Task AKeptPortDoesNotTakeTheReachOfTheFiles()
    {
        using var server = new SeenServer();
        var first = await server.Visit(Build.Listeners(("tcp", "203.0.113.9", 8096)));
        var then = Facts(About(first, "R-REACH-02", "port 8096 (tcp)"));
        var visit = await server.Visit([
            Build.Blind("host.listeners", Sight.ToolMissing, "ss is not here"),
            Build.Seen(
                "web",
                new WebState(
                    "www-data",
                    [new Site(["a.example.org"], ["443 ssl"], ["203.0.113.9:8096"], false, "f")],
                    [],
                    []
                )
            ),
        ]);
        var record = Facts(About(visit, "R-REACH-02", "port 8096 (tcp)"));
        Assert.Contains(visit.Reach.Nodes, n => n.Id == "listener:tcp/203.0.113.9/8096"); // the map does know it
        Assert.Equal((then["reach_rests_on"], "2030-03-05"), (record["reach_rests_on"], record["reach_as_of"]));
    }

    /// <summary>Of days that are left, fewer are worse.</summary>
    [Fact]
    public void FewerDaysLeftStandFirst()
    {
        Cert Ends(string name, int days) => new("127.0.0.1:443", name, [name], Build.Now.AddDays(days), false);
        var visit = NoteTests.VisitOf([
            Build.Seen("web", new WebState("www-data", [], [Ends("a.example.org", 12), Ends("b.example.org", 9)], [])),
        ]);
        var names = visit.Records.InOrder().Where(r => r.FindingInfo.Analytic.Uid == "R-EXP-01").ToList();
        Assert.Equal(names[0].SeverityId, names[1].SeverityId);
        Assert.Contains("b.example.org", names[0].FindingInfo.Title);
    }

    /// <summary>Two with the same way in and other reasons for it: then the line gives none, and not the one of the first.</summary>
    [Fact]
    public void ReasonsThatDifferAreNotSaidForAll()
    {
        var item = Assert.Single(
            Items(
                NoteRenderer.Render(
                    NoteTests.VisitOf(Build.Docker(Root("a", On("10.0.0.5", 9991)), Root("b", On("10.0.0.6", 9992))))
                )
            )
        );
        Assert.Contains("Rated medium, and open to the private network", item);
        Assert.DoesNotContain("We know this from", item);
    }

    /// <summary>What the numbers mean is said for the images in the seven lines, and not for one below them.</summary>
    [Fact]
    public void ACriticalImageBelowTheSevenChangesNoLine()
    {
        Container Open(string name, int port) =>
            Build.Container(name, project: "", restarts: 2000, published: [On("0.0.0.0", port)]) with
            {
                Image = name + ":1",
            };
        var visit = NoteTests.VisitOf([
            .. Build.Listeners(("tcp", "0.0.0.0", 8096)),
            .. Build.Docker(
                Open("i1", 9991) with
                {
                    Privileged = true,
                },
                Open("i2", 9992),
                Open("i3", 9993),
                Build.Container("inside", project: "")
            ),
            .. Build.Holes(
                Holes("i1", "i1:1", 0, 9),
                Holes("i2", "i2:1", 0, 8),
                Holes("i3", "i3:1", 0, 7),
                Holes("inside", "inside:1", 5)
            ),
        ]);
        var items = Items(NoteRenderer.Render(visit));
        Assert.Equal(7, items.Length);
        Assert.Equal(3, items.Count(i => i.Contains("has known holes")));
        Assert.DoesNotContain(items, i => i.Contains("inside"));
        Assert.DoesNotContain(items, i => i.Contains("may be able to use one"));
    }

    // ---- known holes ----

    private static Observation[] Images(params (string Container, string Image, int Critical, int High)[] holes) =>
        [
            .. Build.Docker([.. holes.Select(h => Build.Container(h.Container, project: "") with { Image = h.Image })]),
            .. Build.Holes([.. holes.Select(h => Holes(h.Container, h.Image, h.Critical, h.High))]),
        ];

    [Fact]
    public void TheWorstThreeImagesHaveALineEachAndTheRestShareOne()
    {
        var visit = NoteTests.VisitOf(
            Images(
                ("web", "web:1", 2, 1),
                ("db", "db:17", 9, 40),
                ("db-old", "db:17", 9, 40),
                ("cache", "cache:7", 3, 0),
                ("queue", "queue:3", 1, 0),
                ("mail", "mail:2", 1, 7),
                ("small", "small:1", 0, 4) // low, so it is not here
            )
        );
        var items = Items(NoteRenderer.Render(visit));
        Assert.Equal(4, items.Length);
        Assert.StartsWith(
            "1. The image db:17 has known holes with a fix: 9 critical, 40 high. These 2 containers use it: db, db-old. Somebody who can reach such a program may be able to use one.",
            items[0]
        );
        Assert.StartsWith(
            "2. The image of cache (cache:7) has known holes with a fix: 3 critical. Rated medium.",
            items[1]
        );
        Assert.StartsWith(
            "3. The image of web (web:1) has known holes with a fix: 2 critical, 1 high. Rated medium.",
            items[2]
        );
        Assert.StartsWith(
            "4. 2 more images have known holes with a fix. The 2 containers that use them: mail, queue. The worst of these images, mail:2, has 1 critical, 7 high. Rated medium.",
            items[3]
        );
        Assert.All(items.Skip(1), i => Assert.EndsWith("What to do: the same as for 1.", i));
        Assert.Contains("Things that are yours to decide: 4.", NoteRenderer.Render(visit));
        // An answer stays one for each container.
        Assert.Equal(7, visit.Records.Count(r => r.FindingInfo.Analytic.Uid == "R-HOLE-01"));
    }

    /// <summary>What is open stands first, also when it has fewer holes. The numbers are those of the worst one.</summary>
    [Fact]
    public void TheLineOfSeveralImagesHasTheNumbersOfItsWorst()
    {
        Container Is(string name, params PortBinding[] published) =>
            Build.Container(name, project: "", published: published) with
            {
                Image = name + ":1",
            };
        var visit = NoteTests.VisitOf([
            .. Build.Docker([.. "abcd".Select((n, i) => Is($"{n}", On("0.0.0.0", 9990 + i))), Is("inside")]),
            .. Build.Holes([
                .. "abcd".Select((n, i) => Holes($"{n}", $"{n}:1", 0, 20 - i)),
                Holes("inside", "inside:1", 9, 2),
            ]),
        ]);
        var line = Assert.Single(Items(NoteRenderer.Render(visit)), i => i.Contains("2 more images"));
        Assert.Contains(
            "The 2 containers that use them: d, inside. The worst of these images, inside:1, has 9 critical, 2 high. It stands here because of d. Rated medium, and open to anywhere as far as we can see.",
            line
        );
    }

    /// <summary>One name, and an old image behind it in one of the two containers.</summary>
    [Fact]
    public void TheSameNameWithOtherNumbersIsAnotherImage()
    {
        var items = Items(NoteRenderer.Render(NoteTests.VisitOf(Images(("a", "db:17", 9, 40), ("b", "db:17", 1, 0)))));
        Assert.Equal(2, items.Length);
        Assert.Contains("db:17) has known holes with a fix: 9 critical, 40 high.", items[0]);
        Assert.Contains("db:17) has known holes with a fix: 1 critical.", items[1]);
    }

    /// <summary>The one place where a severity changes: not only a port that Docker publishes is a way in.</summary>
    [Theory]
    [InlineData("127.0.0.1", "127.0.0.1:9999", 4)] // a site passes it on
    [InlineData("127.0.0.1", "127.0.0.1:1", 3)] // it passes on to something else
    [InlineData("10.0.0.5", "127.0.0.1:1", 3)]
    [InlineData("0.0.0.0", "127.0.0.1:1", 4)]
    public void EveryWayInFromAnywhereMakesKnownHolesOneStepWorse(string address, string to, int severity)
    {
        var visit = NoteTests.VisitOf([
            .. Build.Listeners(("tcp", "0.0.0.0", 443), ("tcp", address, 9999)),
            .. Build.Docker(Root("shop", On(address))),
            .. Build.Holes(Holes("shop", "shop:1", 1)),
            .. Sites(("shop.example.org", to)),
        ]);
        var holes = About(visit, "R-HOLE-01", "shop");
        Assert.Equal(severity, holes.SeverityId);
        Assert.Equal(severity == 4, holes.FindingInfo.Title.EndsWith(", and there is a way in from anywhere"));
        Assert.Equal(3, About(visit, "R-PRIV-02", "shop").SeverityId); // and of no other rule
    }

    /// <summary>Not known is no way in that the map shows. It moves the line up among its equals, and changes no severity.</summary>
    [Fact]
    public void NotKnownMakesNoHoleWorse()
    {
        var visit = NoteTests.VisitOf([
            .. Build.Docker(Build.Container("shop") with { NetworkMode = "host" }),
            .. Build.Holes(Holes("shop", "shop:1", 1)),
        ]);
        Assert.Equal(3, About(visit, "R-HOLE-01", "shop").SeverityId);
        Assert.Equal("unknown", Facts(About(visit, "R-HOLE-01", "shop"))["reach_from"]);
    }

    // ---- what the second opinion would do next ----

    [Fact]
    public void NextStillGetsTheMostSevereFirst()
    {
        var visit = NoteTests.VisitOf([
            .. Build.Docker(
                Build.Container("powerful", privileged: true, project: ""),
                Root("open", On("0.0.0.0", 443)),
                Root("inside")
            ),
        ]);
        // The questions are asked in this order, and of two that it would do next the one from the earlier question stands first.
        var severities = NoteRenderer.Items(visit.Records).SelectMany(i => i).Select(r => r.SeverityId).ToList();
        Assert.Equal(4, severities[0]);
        Assert.Equal(severities.OrderDescending(), severities);
    }

    // ---- the weekly note ----

    [Fact]
    public void TheWeeklyNoteHasTheSameOrderAndStaysShort()
    {
        var visit = NoteTests.VisitOf([
            .. Steps,
            .. Build.Holes([.. "abcdefgh".Select((n, i) => Holes($"{n}", $"{n}:1", i + 1))]),
        ]);
        var weekly = WeeklyRenderer.Render(visit, [], null);
        Assert.Contains(": c-unknown, d-open, b-private, a-inside.", weekly);
        Assert.Single(weekly.Split('\n'), l => l.Contains("known holes with a fix"));
        Assert.DoesNotContain("Rated ", weekly);
    }

    /// <summary>A line has room for a few ids. When it leaves some out, the note says where all of them are.</summary>
    [Theory]
    [InlineData(2, false)]
    [InlineData(12, true)]
    public void IdsThatDoNotFitAreInTheFullNote(int containers, bool said)
    {
        var visit = NoteTests.VisitOf(Build.Docker([.. Enumerable.Range(0, containers).Select(i => Root($"c{i:00}"))]));
        var weekly = WeeklyRenderer.Render(visit, [], null);
        Assert.Equal(
            said,
            weekly.Contains("""The IDs that did not fit on a line are in the full note, under "Everything we saw".""")
        );
        Assert.Equal(!said, visit.Records.All(r => weekly.Contains(r.FindingInfo.Uid)));
        var all = CheckupTests.Section(NoteRenderer.Render(visit), "Everything we saw");
        Assert.All(visit.Records, r => Assert.Contains(r.FindingInfo.Uid, all));
    }

    // ---- the whole server ----

    /// <summary>The first visit, an answer, and what the next one says about it.</summary>
    [Fact]
    public async Task GoldenOfAFullServer()
    {
        using var server = new SeenServer();
        var first = await server.Visit(FullServer.Seen(player: ""));
        await server.Answer(About(first, "R-REACH-02", "port 8096 (tcp)"), "intended", "the music at home");
        await server.Answer(About(first, "R-REACH-02", "port 5222 (tcp)"), "intended", "our chat");
        var second = await server.Visit(
            FullServer.Seen(web: "caddy", cacheRuns: false, dbHoles: 12, chat: "203.0.113.10", newRow: true)
        );
        string[] parts = [Yours, "What you told us", "Since the last visit"];
        await Golden.Check(
            "note/order-full.golden.md",
            string.Join(
                    "\n",
                    parts
                        .Take(1)
                        .Select(p => "# The first visit\n\n## " + CheckupTests.Section(first.Note, p))
                        .Concat(
                            parts
                                .Where(p => second.Note.Contains("\n## " + p))
                                .Select(
                                    (p, i) =>
                                        (i == 0 ? "# The second visit\n\n## " : "## ")
                                        + CheckupTests.Section(second.Note, p)
                                )
                        )
                )
                .Replace(server.Data, "/srv/senn")
        );
    }
}
