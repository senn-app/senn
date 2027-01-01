using System.Text.RegularExpressions;
using Checkup.Notes;
using Checkup.Probes;
using Checkup.Reach;
using Checkup.Records;
using Checkup.Rules;
using Checkup.Tests.Support;

namespace Checkup.Tests;

public class NoteTests
{
    private static int Count(string text, string part) => text.Split(part).Length - 1;

    internal static Visit VisitOf(
        IReadOnlyList<Observation> seen,
        IReadOnlyDictionary<string, FindingRecord>? prev = null,
        DateTimeOffset? at = null
    )
    {
        var isFirst = prev is null;
        var map = ReachBuilder.Build(seen);
        var (found, notChecked) = Checker.Run(seen, at ?? Build.Now, map);
        prev ??= new Dictionary<string, FindingRecord>();
        var records = ReachFacts.Keep(Lifecycle.Merge(prev, found, notChecked, at ?? Build.Now), prev, seen, map, []);
        return new Visit("v", "testhost", at ?? Build.Now, isFirst, seen, records, notChecked, map, "", default);
    }

    /// <summary>The short ids beside the names, for tests that are about the words.</summary>
    internal static string WithoutIds(string note) => Regex.Replace(note, " `[0-9a-f]{6}`", "");

    /// <summary>One for a normal user and one for root, whoever runs the tests.</summary>
    [Theory]
    [InlineData(false, "note/first.golden.md")]
    [InlineData(true, "note/first-root.golden.md")]
    public async Task ANoteIsAsItWasFoundGood(bool asRoot, string name)
    {
        await using var docker = await UnixSocketServer.Start(UnixSocketServer.DockerFixtures());
        using var tree = CheckupTests.FullTree();
        if (asRoot)
        {
            tree.AddServersRoot();
        }

        using var result = await CheckupTests.Run(CheckupTests.FullRunner(), tree, docker.SocketPath, asRoot: asRoot);
        Assert.Equal(0, result.Code);
        await Golden.Check(name, result.Note.Replace(result.Data, "/srv/senn"));
    }

    [Fact]
    public void SecondVisit()
    {
        Observation[] first =
        [
            .. Build.Listeners(("tcp", "0.0.0.0", 5432), ("tcp", "0.0.0.0", 6379)),
            .. Build.Basics(units: ["a.service"]),
            .. Build.Updates(reboot: true),
            .. Build.Docker(0, 0, 3),
        ];
        var prev = VisitOf(first, at: Build.Earlier).Records.ToDictionary(r => r.FindingInfo.Uid);
        Assert.Equal(5, prev.Count);
        Observation[] second =
        [
            .. Build.Listeners(("tcp", "0.0.0.0", 5432), ("tcp", "0.0.0.0", 6379)), // two still there
            .. Build.Basics(units: ["b.service"]), // one gone, one new
            .. Build.Updates(reboot: true), // still there
            Build.Blind("docker", Sight.NotAllowed, "this account may not use the Docker socket"),
        ];
        var note = NoteRenderer.Render(VisitOf(second, prev));
        Assert.Contains("## Since the last visit", note);
        // The blind Docker probe is a finding of its own, and it is new too.
        Assert.Contains("new: 2, gone: 1, still there: 3, not checked this time: 1", note);
        Assert.Contains("a.service", note);
        Assert.DoesNotContain("## Since the last visit", NoteRenderer.Render(VisitOf(first)));
    }

    [Fact]
    public void HostileNames()
    {
        var hostile =
            "x](http://evil.example) <img src=x onerror=1>\n# Yours to decide {title} | `code` "
            + new string('y', 300)
            + "\u200B\u202E";
        Observation[] seen =
        [
            .. Build.Docker(
                Build.Container(
                    hostile,
                    privileged: true,
                    health: false,
                    project: "",
                    published: [new("0.0.0.0", 5432, 5432, "tcp")]
                )
            ),
            .. Build.Kube(
                Build.Workload(Build.KContainer(hostile, runAsUser: null)) with
                {
                    Name = hostile,
                    Namespace = hostile,
                }
            ),
            .. Build.Basics(
                units: [hostile],
                files: [Build.File("/" + hostile, (UnixFileMode)0b110_100_100, everyone: true)],
                groups: ("docker", [hostile])
            ),
            Build.Seen(
                "web",
                new WebState(
                    hostile,
                    [new([hostile], ["443 ssl"], ["127.0.0.1:1"], true, hostile)],
                    [Build.Cert(TimeSpan.FromDays(2)) with { DnsNames = [hostile] }],
                    []
                )
            ),
        ];
        var note = NoteRenderer.Render(VisitOf(seen));
        Assert.DoesNotContain("<img", note);
        Assert.DoesNotContain("](http", note);
        Assert.DoesNotContain("http://evil", note);
        Assert.DoesNotContain('\u200B', note);
        Assert.DoesNotContain('\u202E', note);
        Assert.Equal(1, Count(note, "\n## Yours to decide"));
        Assert.Equal(0, Count(note, "\n# Yours to decide"));
        Assert.Contains("{title}", note); // a name cannot bring a slot of its own
        Assert.All(note.Split('\n'), line => Assert.True(line.Length <= 400, line));
        // A row of the reach list begins with a word of ours, so that no name can begin a line.
        var rows = CheckupTests
            .Section(note, "What can reach what")
            .Split('\n')
            .Where(l => l.StartsWith("- "))
            .ToList();
        Assert.Contains(rows, r => r.StartsWith("- site "));
        Assert.All(rows, r => Assert.Matches("^- (site|port|container|app) ", r));
        Assert.All(RuleTests.All.Count > 0 ? VisitOf(seen).Records : [], Schema.AssertValid);
    }

    [Fact]
    public void ManyOfOneKindAreOneItem()
    {
        var containers = Enumerable.Range(0, 30).Select(i => Build.Container($"app-{i:00}", user: "root")).ToArray();
        var note = NoteRenderer.Render(VisitOf(Build.Docker(containers)));
        var yours = CheckupTests.Section(note, "Yours to decide");
        Assert.Equal(1, Count(yours, "\n1. "));
        Assert.Equal(0, Count(yours, "\n2. "));
        Assert.Contains("30 containers", yours);
        Assert.Contains("app-00", yours);
        Assert.Contains("more", yours);
    }

    [Fact]
    public void AtMostSevenThingsToDecide()
    {
        Observation[] seen =
        [
            .. Build.Listeners(("tcp", "0.0.0.0", 5432), ("tcp", "0.0.0.0", 9100)),
            .. Build.Updates(reboot: true, auto: false),
            .. Build.Basics(disks: [new("/", "ext4", 100, 95)], units: ["a.service"], groups: ("docker", ["anna"])),
            .. Build.Docker(Build.Container(user: "root", privileged: true, restarts: 20)),
            Build.Seen("web", new WebState("root", [], [Build.Cert(TimeSpan.FromDays(2))], [])),
        ];
        var note = NoteRenderer.Render(VisitOf(seen));
        var yours = CheckupTests.Section(note, "Yours to decide");
        Assert.Contains("\n7. ", yours);
        Assert.DoesNotContain("\n8. ", yours);
        Assert.Matches(@"^1\. `[0-9a-f]{6}` The certificate", yours.Split("\n\n")[2].TrimStart()); // the most severe first
        Assert.Matches(@"And \d+ more below", yours);
    }

    [Fact]
    public void Wording()
    {
        var records = RuleTests.All.Select(c => NoteRenderer.Render(VisitOf(c.Seen)));
        foreach (var text in records.Append(Checkup.Notes.Wording.RawText))
        {
            Assert.DoesNotContain("!", text);
            Assert.DoesNotMatch(@"\p{So}|\p{Cs}", text);
            Assert.DoesNotMatch(
                new Regex(@"\b(AI|powered|smart|revolution|seamless)\b", RegexOptions.IgnoreCase),
                text
            );
        }
        Assert.Contains("we", Checkup.Notes.Wording.RawText.Split(' '), StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void EveryRuleHasASentence()
    {
        var words = Checkup.Notes.Wording.All;
        Assert.All(RuleTable.All, r =>
        {
            Assert.NotEmpty(words[$"rule.{r.Id}"]);
            Assert.NotEmpty(words[$"rule.{r.Id}.many"]);
        });
        Assert.All(["opening.looked", "opening.yours", "opening.blind"], k => Assert.NotEmpty(words[k]));
    }

    [Fact]
    public void EverySlotIsKnown()
    {
        Assert.All(Checkup.Notes.Wording.All, line =>
            Assert.All(Regex.Matches(line.Value, @"\{([^}]*)\}").Select(m => m.Groups[1].Value), slot =>
                Assert.Contains(slot, NoteRenderer.SlotsFor(line.Key))
            )
        );
        Assert.All(RuleTests.All, c => Assert.DoesNotContain("{", NoteRenderer.Render(VisitOf(c.Seen))));
    }

    [Fact]
    public void WhatWasNotCheckedStaysAndSaysSo()
    {
        var prev = VisitOf(Build.Listeners(("tcp", "0.0.0.0", 5432)), at: Build.Earlier)
            .Records.ToDictionary(r => r.FindingInfo.Uid);
        var note = NoteRenderer.Render(
            VisitOf([Build.Blind("host.listeners", Sight.ToolMissing, "ss is not installed")], prev)
        );
        Assert.Contains(
            "   We could not check this one again, so it may have changed. The reason: ss is not installed.\n",
            CheckupTests.Section(note, "Yours to decide")
        );
    }

    /// <summary>A line can be about several, and we may have looked at some of them.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void WhatWasNotCheckedIsSaidOfSeveral(bool sawOne, bool asRoot)
    {
        static Container Root(string name) => Build.Container(name, user: "0");
        var first = VisitOf(Build.Docker(Root("shop"), Root("mail")), at: Build.Earlier);
        var seen = Build.Docker(sawOne ? [Root("shop")] : [])[0];
        var gap = new Gap("which user 1 container runs as", "Docker gave no answer", "R-PRIV-02")
        {
            Except = sawOne ? ["docker/shop"] : [],
        };
        var note = NoteRenderer.Render(
            VisitOf([seen with { Gaps = [gap] }], first.Records.ToDictionary(r => r.FindingInfo.Uid)) with
            {
                AsRoot = asRoot,
            }
        );
        Assert.Contains(
            (
                sawOne
                    ? "   We could not check all of these again, so some may have changed."
                    : "   We could not check these again, so they may have changed."
            ) + " Which user 1 container runs as: Docker gave no answer.\n",
            CheckupTests.Section(note, "Yours to decide")
        );
        Assert.DoesNotContain("not checked this time", CheckupTests.Section(note, "Yours to decide"));
    }

    [Fact]
    public void OpeningNeverSaysMoreThanWeSaw()
    {
        static string Opening(params Observation[] seen) => NoteRenderer.Render(VisitOf(seen)).Split("\n## ")[0];
        var fine = Build.Updates()[0];
        var partly = Build.Basics().With(new Gap("how full the disks are", "df is not installed", "R-HOUSE-01"))[0];
        var blind = Build.Blind("docker", Sight.NotAllowed, "x");
        Assert.Contains("looked at 2 areas", Opening(fine, partly, blind));
        Assert.Contains("could not see: 1.", Opening(fine, partly, blind));
        Assert.Contains("only in part: 1", Opening(fine, partly));
        Assert.EndsWith("\nWe could look into every area we know how to look at.\n", Opening(fine));
        Assert.DoesNotContain("every area we know", Opening(fine, partly));
    }

    [Fact]
    public void OpeningCountsWhatWasSeen()
    {
        var note = NoteRenderer.Render(
            VisitOf([
                .. Build.Listeners(("tcp", "0.0.0.0", 22), ("tcp", "127.0.0.1", 81)),
                .. Build.Docker(Build.Container(), Build.Container("b", state: "exited")),
                .. Build.Kube(
                    s =>
                        s with
                        {
                            CronJobs =
                            [
                                new("shop", "db-backup", "", null, false),
                                new("shop", "mail", "", null, false),
                            ],
                        },
                    Build.Workload(Build.Healthy),
                    Build.Workload(Build.Healthy) with
                    {
                        Kind = "CronJob",
                        Name = "db-backup",
                    }
                ),
                Build.Seen(
                    "web",
                    new WebState(
                        "www-data",
                        [
                            new(["a.example.org", "www.a.example.org"], ["443 ssl"], [], true, "f"),
                            new(["a.example.org"], ["80"], [], false, "f"),
                        ],
                        [],
                        []
                    )
                ),
            ])
        );
        Assert.Contains(
            "listeners: 2, running Docker containers: 1, apps in the cluster: 1 (namespaces: 1), scheduled jobs: 2, of these with a name like a backup: 1, sites: 2",
            note
        );
    }

    /// <summary>The number at the top is that of the sites the note names below, with or without a name of their own.</summary>
    [Fact]
    public void OpeningCountsEverySiteOfTheNote()
    {
        static Observation Web(params Site[] sites) => Build.Seen("web", new WebState("www-data", sites, [], []));
        static string Seen(params Observation[] seen) =>
            NoteRenderer.Render(VisitOf(seen)).Split('\n').Single(l => l.StartsWith("What we saw there: "));
        var ports = Build.Listeners(("tcp", "0.0.0.0", 80))[0];

        // What `apt install nginx` brings.
        var fresh = new Site(["_"], ["80 default_server", "[::]:80 default_server"], [], false, "/etc/nginx/default");
        Assert.Equal("What we saw there: listeners: 1, sites: 1.", Seen(ports, Web(fresh)));
        Assert.Contains("site without a name in default", NoteRenderer.Render(VisitOf([ports, Web(fresh)])));

        Assert.EndsWith("sites: 2.", Seen(ports, Web(fresh, fresh with { ServerNames = [], File = "/etc/nginx/b" })));
        Assert.EndsWith(
            "sites: 3.",
            Seen(ports, Web(fresh, new Site(["a.example.org", "_", "b.example.org"], ["80"], [], false, "f")))
        );
        // Nothing listens there, and the note says that it does not know what leads to it.
        Assert.EndsWith("sites: 1.", Seen(ports, Web(new Site(["c.example.org"], ["8080"], [], false, "f"))));
        Assert.EndsWith("listeners: 1.", Seen(ports, Web()));
    }

    /// <summary>The line below the lists counts names too, so the two numbers fit.</summary>
    [Fact]
    public void SitesWhereNothingListensAreCountedByTheirNames()
    {
        static string Note(params Site[] sites) =>
            NoteRenderer.Render(
                VisitOf([
                    .. Build.Listeners(("tcp", "0.0.0.0", 80)),
                    Build.Seen("web", new WebState("www-data", sites, [], [])),
                ])
            );
        static string Below(int count) =>
            count == 1
                ? "\n1 site is in the web server's files, but nothing listens where they say, or another web server does. It is not in the lists.\n"
                : $"\n{count} sites are in the web server's files, but nothing listens where they say, or another web server does. They are not in the lists.\n";
        static Site On(string port, params string[] names) => new(names, [port], [], false, "/etc/nginx/f");

        var note = Note(On("8080", "a.example.org", "b.example.org", "c.example.org"));
        Assert.Contains("sites: 3.", note);
        Assert.Contains(Below(3), note);

        // A dead port that a site passes on to is no site.
        note = Note(new Site(["a.example.org"], ["8080"], ["127.0.0.1:3001"], false, "/etc/nginx/f"));
        Assert.Contains("sites: 1.", note);
        Assert.Contains(Below(1), note);

        // The same name twice is one site, and one that is served elsewhere is in the lists.
        note = Note(
            On("8080", "a.example.org", "b.example.org"),
            On("8081", "b.example.org"),
            On("80", "a.example.org")
        );
        Assert.Contains("sites: 2.", note);
        Assert.Contains("site a.example.org", note);
        Assert.Contains(Below(1), note);
        Assert.DoesNotContain("nothing listens where", Note(On("80", "a.example.org"), On("8080", "a.example.org")));
    }

    /// <summary>A cluster serves sites too, also where there is no web server beside it.</summary>
    [Fact]
    public void OpeningCountsTheSitesOfTheCluster()
    {
        var visit = VisitOf(
            Build.Kube(s => s with { Ingresses = [new("shop", "web", ["shop.example.org"], [], false)] })
        );
        Assert.Contains(visit.Reach.Nodes, n => n.Name == "shop.example.org");
        Assert.Contains(", sites: 1.", NoteRenderer.Render(visit));
    }

    [Fact]
    public void WordingClaimsNoMoreThanWeKnow()
    {
        // The program may ask for a login, and a port may sit on one address only.
        var note = NoteRenderer.Render(
            VisitOf(
                Build.Listeners(
                    ("tcp", "0.0.0.0", 6443),
                    ("tcp", "203.0.113.9", 5432),
                    ("udp", "203.0.113.9", 70),
                    ("udp", "0.0.0.0", 71)
                )
            )
        );
        Assert.DoesNotContain("keeps strangers out", note);
        Assert.DoesNotContain("on every network of this server: ", note);
        Assert.Contains("login", CheckupTests.Section(note, "Yours to decide"));
    }

    /// <summary>"Nothing this time." and "And 5 more below" cannot both stand there.</summary>
    [Fact]
    public void WithNothingToDecideItSaysWhatTheRestIs()
    {
        static string Yours(params Observation[] seen) =>
            CheckupTests.Section(NoteRenderer.Render(VisitOf(seen)), "Yours to decide");
        var low = Yours([.. Build.Updates(total: 50, esm: 44), .. Build.Listeners(("udp", "0.0.0.0", 41641))]);
        Assert.Equal(
            "Yours to decide\n\nNothing that we rate medium or higher. Rated low and yours too, if you want to look: 2. They are listed below, under \"Everything we saw\".",
            low.TrimEnd()
        );
        Assert.DoesNotContain("Nothing this time", low);
        Assert.DoesNotContain("more below", low);
        // With nothing at all it says so, and with something to decide the rest is "more".
        Assert.Contains("\nNothing this time.", Yours(Build.Updates()));
        var both = Yours([.. Build.Updates(esm: 44), .. Build.Listeners(("tcp", "0.0.0.0", 5432))]);
        Assert.Contains("\n1. ", both);
        Assert.Contains("\nAnd 1 more below, under \"Everything we saw\".", both);
        Assert.DoesNotContain("Nothing", both);
    }

    [Fact]
    public void GroupedItemKeepsEveryAdvice()
    {
        var visit = VisitOf(Build.Listeners(("tcp", "0.0.0.0", 9100), ("tcp", "0.0.0.0", 9101)));
        Assert.Equal(2, visit.Records.Count);
        visit = visit with
        {
            Records =
            [
                visit.Records[0],
                visit.Records[1] with
                {
                    Remediation = new Remediation("Ask the one who set it up."),
                },
            ],
        };
        var yours = CheckupTests.Section(NoteRenderer.Render(visit), "Yours to decide");
        Assert.Contains("what holds 2 ports, on", yours);
        Assert.Contains("close it in a firewall", yours);
        Assert.Contains("Ask the one who set it up.", yours);
    }

    /// <summary>A port that is plumbing of the network is written down, and asks nothing.</summary>
    [Theory]
    [InlineData(68, "DHCP", "374b72caef626029")]
    [InlineData(546, "DHCP", "ebaae9f7d4e868d9")]
    [InlineData(41641, "Tailscale", "53e9d48c4842a4d3")]
    [InlineData(51820, "WireGuard", "e31d7dd25c71c405")]
    public void PlumbingOfTheNetworkIsOnlyWrittenDown(int port, string need, string id)
    {
        var note = NoteRenderer.Render(
            VisitOf(Build.Listeners(("udp", "0.0.0.0", port), ("tcp", "0.0.0.0", 9100), ("udp", "0.0.0.0", 5353)))
        );
        var yours = CheckupTests.Section(note, "Yours to decide");
        Assert.DoesNotContain(port.ToString(), yours);
        Assert.DoesNotContain("usually " + need, yours);
        // Every other port keeps its place, also the same number over TCP.
        Assert.Contains("port 9100 (tcp)", yours);
        Assert.Contains("port 5353 (udp)", yours);
        Assert.Contains(
            $"port {port} (tcp)",
            CheckupTests.Section(
                NoteRenderer.Render(VisitOf(Build.Listeners(("tcp", "0.0.0.0", port)))),
                "Yours to decide"
            )
        );

        Assert.Contains(
            $"- `{id}` We cannot see what holds port {port} (udp, usually {need}) on every network of this server. If you use {need}, leave it as it is",
            CheckupTests.Section(note, "Everything we saw")
        );
        Assert.Contains(
            $"\n- port {port} (udp)\n  We know this from: it listens on every IPv4 address.\n",
            ReachRows.Apart(note)
        );
    }

    [Fact]
    public void OpenPortReadsWithoutSigns()
    {
        var note = NoteRenderer.Render(
            VisitOf([
                .. Build.Listeners(("tcp", "*", 6443), ("tcp", "0.0.0.0", 443)),
                Build.Seen(
                    "web",
                    new WebState(
                        "www-data",
                        [new(["a.example.org"], ["443 ssl"], ["127.0.0.1:6443"], true, "f")],
                        [],
                        []
                    )
                ),
            ])
        );
        Assert.Contains("\n- site a.example.org, passed on to port 6443\n", note);
    }

    [Fact]
    public void PartlySeenIsSaid()
    {
        // Every gap has a line of its own, also one that no finding rests on.
        var seen = Build
            .Kube()
            .With(
                new Gap("helmreleases", "we may not list them", "R-QUIET-01")
                {
                    Unlock = "Let the account list helmreleases.",
                },
                new Gap("services", "no answer came")
            );
        var blind = CheckupTests.Section(NoteRenderer.Render(VisitOf(seen)), "What we could not see");
        Assert.Contains("\n  - Helmreleases: we may not list them. Let the account list helmreleases.\n", blind);
        Assert.Contains("\n  - Services: no answer came.\n", blind);
        Assert.DoesNotContain("Nothing:", blind);
    }

    /// <summary>What would close a gap can hold a name from the server. So it is only text.</summary>
    [Theory]
    [InlineData("Type `reboot`.", "Type \\`reboot\\`.")]
    [InlineData("Make it yours: `chown root:root /usr/bin/ss`.", "Make it yours: \\`chown root:root /usr/bin/ss\\`.")]
    [InlineData("Look at <b>this</b>.", "Look at &lt;b&gt;this&lt;/b&gt;.")]
    public void WhatWouldCloseAGapIsOnlyText(string unlock, string says) =>
        Assert.Contains(
            $"\n  - Services: no answer came. {says}\n",
            NoteRenderer.Render(
                VisitOf(Build.Kube().With(new Gap("services", "no answer came", "R-QUIET-01") { Unlock = unlock }))
            )
        );
}
