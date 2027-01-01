using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Checkup.Json;
using Checkup.Notes;
using Checkup.Plugins.KnownHoles;
using Checkup.Probes;
using Checkup.Reach;
using Checkup.Records;
using Checkup.Redact;
using Checkup.Rules;
using Checkup.Tests.Support;

namespace Checkup.Tests;

/// <summary>"What can reach what" as data. It says what the note says, and each row says all of it for itself.</summary>
public class ViewReachTests
{
    private static ViewReachPart Reach(params IEnumerable<Observation>[] parts)
    {
        Observation[] seen = [.. parts.SelectMany(p => p)];
        return new ViewReach(ReachBuilder.Build(seen), seen).Part;
    }

    private static ViewGroup Group(ViewReachPart reach, string key) => reach.Groups.Single(g => g.Key == key);

    private static ViewRow Row(ViewReachPart reach, string id) =>
        reach.Groups.SelectMany(g => g.Rows).Single(r => r.Id == id);

    /// <summary>A sentence of the file that has a name in it.</summary>
    private static string InWords(JsonNode? sentence) =>
        string.Concat(sentence!.AsArray().Select(p => (p is JsonObject o ? o["name"]! : p!).GetValue<string>()));

    private static string[] Words(IEnumerable<Sentence> sentences) => [.. sentences.Select(s => s.Words)];

    /// <summary>The headings of the note, in its order.</summary>
    private static string[] Headings(IEnumerable<Observation> seen)
    {
        Observation[] all = [.. seen];
        var (found, not) = Checker.Run(all, Build.Now);
        var note = NoteRenderer.Render(
            new Visit("v", "testhost", Build.Now, true, all, found, not, ReachBuilder.Build(all), "", default)
        );
        return
        [
            .. CheckupTests
                .Section(note, "What can reach what")
                .Split('\n')
                .Where(l => l.StartsWith("**") && l.EndsWith("**"))
                .Select(l => l[2..^2]),
        ];
    }

    private static string[] HeadingsOfServer(IEnumerable<Observation> seen) =>
        [.. Headings(seen).Where(h => h.Split(',')[0] == "Only from this server")];

    private static Container InNetwork(string name, string image, params PortBinding[] published) =>
        Build.Container(name, published: published) with
        {
            Image = image,
            ImageDigest = "sha256:" + name,
            NetworkMode = "shop_default",
            Networks = [new("shop_default", [])],
        };

    /// <summary>A port that everybody gets to, and one for this server only. So what it passes on can come from outside.</summary>
    private static Container Front(string name, string image, int number) =>
        InNetwork(
            name,
            image,
            new PortBinding("0.0.0.0", 8000 + number, 80, "tcp"),
            new PortBinding("127.0.0.1", 9000 + number, 81, "tcp")
        );

    private static PortBinding OnlyHere(int port) => new("127.0.0.1", port, 80, "tcp");

    private static Observation[] Held(params (string Addr, int Port, string Program)[] ports) =>
        [
            Build.Seen(
                "host.listeners",
                new Listeners([.. ports.Select(p => new Listener("tcp", p.Addr, p.Port, "", p.Program, 0))], true)
                {
                    HasPublicIPv4 = true,
                }
            ),
        ];

    [Fact]
    public void FiveGroupsInFixedOrderAlwaysPresent()
    {
        var reach = Reach();
        Assert.Equal(["anywhere", "unknown", "private", "containers", "server"], reach.Groups.Select(g => g.Key));
        Assert.All(reach.Groups, g =>
        {
            Assert.Empty(g.Rows);
            Assert.Empty(g.NotRead);
            Assert.Single(g.Titles);
        });
        Assert.Contains("We saw nothing that answers on the network.", Words(reach.Below));
    }

    [Fact]
    public void SplitZoneEmitsTwoTitlesAndRowTitleIndexes()
    {
        // From a network of its own the tunnel gets to the container, and not to a program that listens on 127.0.0.1.
        var reach = Reach(
            Held(("127.0.0.1", 81, "web")),
            Build.Docker(InNetwork("way-out", "cloudflare/cloudflared:1"), InNetwork("shop", "shop:1", OnlyHere(3001)))
        );
        var here = Group(reach, "server");
        Assert.Equal(
            ["Only from this server, unless Cloudflare Tunnel passes it on", "Only from this server"],
            Words(here.Titles)
        );
        Assert.Equal(0, Row(reach, "listener:tcp/127.0.0.1/3001").Title);
        Assert.Equal(1, Row(reach, "listener:tcp/127.0.0.1/81").Title);
    }

    /// <summary>Caddy passes on to all but itself, and so does Traefik. So there is one heading for each of them, and one for the rest.</summary>
    [Fact]
    public void EveryHeadingOfTheNoteIsATitleInItsOrder()
    {
        var seen = Build.Docker(
            Front("front", "caddy:2", 1),
            Front("edge", "traefik:3", 2),
            InNetwork("shop", "shop:1", OnlyHere(3001))
        );
        var group = Group(Reach(seen), "server");
        Assert.Equal(
            [
                "Only from this server, unless Caddy in container front or Traefik in container edge passes it on",
                "Only from this server, unless Traefik in container edge passes it on",
                "Only from this server, unless Caddy in container front passes it on",
            ],
            Words(group.Titles)
        );
        Assert.Equal(HeadingsOfServer(seen), Words(group.Titles));
        AssertTitles(group);
        Assert.Contains(SentencePart.Name("front"), group.Titles[0].Parts);
    }

    private static void AssertTitles(ViewGroup group)
    {
        Assert.Equal(group.Titles.Count, group.Titles.Distinct().Count());
        Assert.Equal(group.Rows.Select(r => r.Title).Order(), group.Rows.Select(r => r.Title));
        if (group.Rows.Count > 0)
        {
            Assert.Equal(Enumerable.Range(0, group.Titles.Count), group.Rows.Select(r => r.Title).Distinct());
        }
    }

    /// <summary>The note cuts a heading with very many names. Then it can have two with the same words, and the view has one.</summary>
    [Fact]
    public void TwoHeadingsThatWereCutToTheSameWordsAreOneTitle()
    {
        string[] images =
        [
            "caddy:2",
            "httpd:2",
            "haproxy:3",
            "traefik:3",
            "envoy:1",
            "lighttpd:1",
            "varnish:7",
            "squid:6",
        ];
        var seen = Build.Docker([
            .. images.Select((image, i) => Front($"front-with-a-long-name-{i}-{new string('x', 30)}", image, i)),
            InNetwork("shop", "shop:1", OnlyHere(3001)),
        ]);
        var headings = HeadingsOfServer(seen);
        TestContext.Current.TestOutputHelper?.WriteLine(string.Join('\n', headings));
        Assert.NotEqual(headings.Length, headings.Distinct().Count());
        var group = Group(Reach(seen), "server");
        AssertTitles(group);
        Assert.Equal(images.Length + 1, group.Rows.Count);
        Assert.Equal(headings.Distinct(), Words(group.Titles));
    }

    [Fact]
    public void MergedListenerRowUsesDeterministicFirstId()
    {
        string[][] orders =
        [
            ["::", "0.0.0.0"],
            ["0.0.0.0", "::"],
        ];
        foreach (var order in orders)
        {
            var row = Assert.Single(Group(Reach(Held([.. order.Select(a => (a, 9100, "nc"))])), "anywhere").Rows);
            Assert.Equal("listener:tcp/0.0.0.0/9100", row.Id);
            Assert.Equal(new(9100, "tcp"), row.Port);
            Assert.Equal(["process:nc"], row.LeadsTo);
        }
    }

    [Fact]
    public void ProtocolsAreNormalizedToClosedList()
    {
        var ports = new[] { "tcp", "udp", "sctp", "other" }.Select(
            (p, i) => Build.Container($"c{i}", published: [new PortBinding("0.0.0.0", 5000 + i, 80, p)])
        );
        var rows = Group(Reach(Build.Docker([.. ports])), "anywhere").Rows;
        Assert.Equal(["tcp", "udp", "sctp", null], rows.Select(r => r.Port?.Protocol));
        Assert.Equal("port 5003 (other)", rows[3].What);
    }

    [Fact]
    public void GroupAndRowNotReadAreDisjoint()
    {
        var reach = Reach(FullServer.Seen());
        Assert.All(reach.Groups, g =>
        {
            AssertTitles(g);
            Assert.Equal(g.NotRead.Count, g.NotRead.Distinct().Count());
            Assert.All(g.Rows, r => Assert.Empty(r.NotRead.Intersect(g.NotRead)));
            Assert.All(g.Rows, r => Assert.Equal(r.NotRead.Count, r.NotRead.Distinct().Count()));
        });
        Assert.Contains(reach.Groups, g => g.Rows.Any(r => r.NotRead.Count > 0));
        var ids = reach.Groups.SelectMany(g => g.Rows).Select(r => r.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
    }

    /// <summary>The note has a limit for the rows of a list. The view has all of them.</summary>
    [Fact]
    public void EveryRowIsThere() =>
        Assert.Equal(
            50,
            Group(Reach(Held([.. Enumerable.Range(3000, 50).Select(p => ("0.0.0.0", p, "x"))])), "anywhere").Rows.Count
        );

    [Fact]
    public void TheHolesOfARowAreThoseOfTheWorstImage()
    {
        PortBinding At(string address, int port) => new(address, port, 80, "tcp");
        var reach = Reach(
            Build.Docker(
                InNetwork("clean", "clean:1", At("0.0.0.0", 8001)),
                InNetwork("proxy", "proxy:1", At("203.0.113.9", 8002)),
                InNetwork("shop", "shop:1", At("100.64.0.7", 8002)),
                InNetwork("cache", "cache:7", At("0.0.0.0", 8003)),
                InNetwork("new", "new:1", At("0.0.0.0", 8004))
            ),
            Build
                .Holes(
                    Build.HolesIn("clean"),
                    Build.HolesIn("proxy", highFix: 3),
                    Build.HolesIn("shop", criticalFix: 13, highFix: 118)
                )
                .With(
                    new Gap(
                        "the image of cache",
                        "we did not look into it, because the scanner for known holes (trivy) ended with an error",
                        "R-HOLE-01"
                    )
                    {
                        Subjects = ["docker/cache"],
                    }
                )
        );
        ViewRow At8(int port) => reach.Groups.SelectMany(g => g.Rows).First(r => r.Port?.Number == port);
        Assert.Equal((new ViewHoles(0, 0), null), (At8(8001).Holes, At8(8001).HolesNotChecked));
        Assert.Equal(new(0, 3), Row(reach, "listener:tcp/203.0.113.9/8002").Holes);
        Assert.Equal(new(13, 118), Row(reach, "listener:tcp/100.64.0.7/8002").Holes);
        Assert.Null(At8(8003).Holes);
        Assert.Equal(
            Sentence.Of(
                SentencePart.Plain("We did not look into the image of "),
                SentencePart.Name("cache"),
                SentencePart.Plain(", because the scanner for known holes (trivy) ended with an error.")
            ),
            At8(8003).HolesNotChecked
        );
        Assert.Equal("We did not look into the image of new.", At8(8004).HolesNotChecked?.Words);
    }

    /// <summary>
    /// A site in front of ports with a container behind each. What nobody looked into is named by the port, because that is
    /// what the row leads to.
    /// </summary>
    [Theory]
    [InlineData("one two", "0/3", null)]
    [InlineData("one", "0/3", "Nobody looked into the image behind port 9201.")]
    [InlineData("clean", "0/0", "Nobody looked into the images behind port 9200 and behind port 9201.")]
    [InlineData("", null, "We did not look into the image of one.")]
    public void ASiteHasTheHolesOfAllItLeadsTo(string looked, string? holes, string? notChecked)
    {
        string[] names = ["one", "two", .. looked == "clean" ? ["clean"] : (string[])[]];
        var reach = Reach(
            Build.Docker([
                .. names.Select((n, i) => InNetwork(n, n + ":1", new PortBinding("127.0.0.1", 9200 + i, 80, "tcp"))),
            ]),
            Build.Holes([
                .. looked
                    .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .Select(n => Build.HolesIn(n, highFix: n == "one" ? 3 : 0)),
            ]),
            [
                Build.Seen(
                    "web",
                    new WebState(
                        "www-data",
                        [
                            new(
                                ["shop.example.org"],
                                ["443 ssl"],
                                [.. names.Select((_, i) => $"127.0.0.1:{9200 + i}")],
                                false,
                                "/etc/nginx/x"
                            ),
                        ],
                        [],
                        []
                    )
                ),
            ]
        );
        var row = Row(reach, "site:shop.example.org");
        Assert.Equal(
            (holes, notChecked),
            (row.Holes is { } h ? $"{h.Critical}/{h.High}" : null, row.HolesNotChecked?.Words)
        );
    }

    /// <summary>One port of two containers cannot be, but one port on two addresses can lead to one container each time.</summary>
    [Fact]
    public void ACleanImageBesideOneNobodyLookedIntoSaysSo()
    {
        var reach = Reach(
            Held(("127.0.0.1", 8001, "")),
            Build.Docker(
                InNetwork("clean", "clean:1", new PortBinding("127.0.0.1", 8001, 80, "tcp")),
                InNetwork("other", "other:1", new PortBinding("127.0.0.1", 8001, 80, "tcp"))
            ),
            Build.Holes(Build.HolesIn("clean"))
        );
        var row = Row(reach, "listener:tcp/127.0.0.1/8001");
        Assert.Equal(["container:clean", "container:other"], row.LeadsTo.Order(StringComparer.Ordinal));
        Assert.Equal(new(0, 0), row.Holes);
        Assert.Equal(
            Sentence.Of(
                SentencePart.Plain("Nobody looked into the image of "),
                SentencePart.Name("other"),
                SentencePart.Plain(".")
            ),
            row.HolesNotChecked
        );
    }

    /// <summary>
    /// Somebody looked into the image, and not into all of it. "Found none" alone would say too much then. The words come from
    /// the scanner's plugin, and they are all that a saved visit has.
    /// </summary>
    [Theory]
    [InlineData("java", "java.off", "We did not look into Java archives.")]
    [InlineData("java", "java.no_list", "We did not look into Java archives.")]
    [InlineData("java.new", "java.old_list", "The scanner's list for Java is old.")]
    [InlineData(
        "no_updates",
        "no_updates.why",
        "A system in there gets no more updates, so the scanner may miss some."
    )]
    [InlineData("odd_word", "odd_word.why", "The scanner used a word for how severe a hole is that we do not know.")]
    [InlineData("hidden", "hidden.why", "We did not get to see everything in there.")]
    [InlineData("cluster", "cluster.why", null)]
    public void AnImageThatWasSeenInPartSaysWhy(string what, string why, string? said)
    {
        static string Say(string key) => Wording.Say("plugin.known-holes." + key, ("images", "x"), ("days", "9 days"));
        var ofOne = what is "no_updates" or "odd_word" or "hidden";
        var gap = new Gap(Say(what), Say(why)) { Subjects = ofOne ? ["docker/shop"] : null };
        var reach = Reach(
            Build.Docker(InNetwork("shop", "shop:1"), InNetwork("other", "other:1")),
            Build.Holes(Build.HolesIn("shop"), Build.HolesIn("other", highFix: 1)).With(gap)
        );
        Assert.Equal(new(0, 0), Row(reach, "container:shop").Holes);
        Assert.Equal(said, Row(reach, "container:shop").HolesNotChecked?.Words);
        Assert.Equal(ofOne || said is null, Row(reach, "container:other").HolesNotChecked is null);
    }

    [Fact]
    public void AnOldListIsSaidOnTheRowBesideWhatNobodyLookedInto()
    {
        var holes = Build.Holes(Build.HolesIn("clean"))[0] with { Sight = Sight.Stale, Why = "the list is 9 days old" };
        var reach = Reach(
            Held(("127.0.0.1", 8001, "")),
            Build.Docker(
                InNetwork("clean", "clean:1", OnlyHere(8001)),
                InNetwork("other", "other:1", OnlyHere(8001)),
                InNetwork("alone", "clean:1")
            ),
            [holes]
        );
        Assert.Equal(
            "Nobody looked into the image of other, and the scanner's list of known holes is old.",
            Row(reach, "listener:tcp/127.0.0.1/8001").HolesNotChecked?.Words
        );
        Assert.Equal("We did not look into the image of alone.", Row(reach, "container:alone").HolesNotChecked?.Words);
    }

    /// <summary>Each reason has a comma of its own, because one of them has a comma in it.</summary>
    [Theory]
    [InlineData(
        false,
        "We did not look into Java archives, and a system in there gets no more updates, so the scanner may miss some."
    )]
    [InlineData(
        true,
        "The scanner's list of known holes is old, we did not look into Java archives, and a system in there gets no more updates, so the scanner may miss some."
    )]
    public void SeveralReasonsAreOneSentence(bool isOld, string said)
    {
        var holes = Build.Holes(Build.HolesIn("mail"))[0];
        var reach = Reach(
            Build.Docker(InNetwork("mail", "mail:1")),
            new[] { isOld ? holes with { Sight = Sight.Stale, Why = "the list is 9 days old" } : holes }.With(
                new Gap(KnownHoles.Say("java"), KnownHoles.Say("java.off")),
                new Gap(
                    KnownHoles.Say("no_updates", ("images", KnownHoles.Say("image", ("name", "mail")))),
                    KnownHoles.Say("no_updates.why")
                )
                {
                    Subjects = ["docker/mail"],
                }
            )
        );
        Assert.Equal(said, Row(reach, "container:mail").HolesNotChecked?.Words);
    }

    private const string Helper = "process:docker-proxy";

    /// <summary>
    /// On a normal server Docker's helper holds every port that Docker publishes. Beside the container it says nothing. Without
    /// one we do not know what it is, and a program of somebody else only has the name.
    /// </summary>
    [Theory]
    [InlineData("docker-proxy", 0u, true, "container:shop")]
    [InlineData("docker-proxy", null, true, "container:shop")] // we could not read who opened it, and as a rule it is Docker
    [InlineData("docker-proxy", 1001u, true, "container:shop process:docker-proxy")]
    [InlineData("nc", 0u, true, "container:shop process:nc")]
    [InlineData("docker-proxy", 0u, false, "process:docker-proxy")]
    public void TheHelperOfDockerIsNoTargetBesideItsContainer(string program, uint? uid, bool published, string leadsTo)
    {
        Observation[] seen =
        [
            Build.Seen(
                "host.listeners",
                new Listeners([new("tcp", "127.0.0.1", 8001, "", program, 7) { SocketUid = uid }], true)
            ),
            .. Build.Docker(InNetwork("shop", "shop:1", published ? [OnlyHere(8001)] : [])),
        ];
        var row = Row(Reach(seen), "listener:tcp/127.0.0.1/8001");
        Assert.Equal(leadsTo.Split(' '), row.LeadsTo.Order(StringComparer.Ordinal));
        // The map keeps all of it.
        Assert.Contains(ReachBuilder.Build(seen).Edges, e => e.Kind == "held_by" && e.To == "process:" + program);
    }

    /// <summary>A port on two addresses is one row. When the program on one of them is a stranger's, it stays.</summary>
    [Theory]
    [InlineData(0u, false)]
    [InlineData(1001u, true)]
    public void AStrangerBesideTheHelperOfDockerIsSeen(uint uid, bool isThere)
    {
        var reach = Reach(
            [
                Build.Seen(
                    "host.listeners",
                    new Listeners(
                        [
                            new("tcp", "0.0.0.0", 8001, "", "docker-proxy", 7) { SocketUid = 0 },
                            new("tcp", "::", 8001, "", "docker-proxy", 8) { SocketUid = uid },
                        ],
                        true
                    )
                ),
            ],
            Build.Docker(
                InNetwork("shop", "shop:1", new("0.0.0.0", 8001, 80, "tcp"), new PortBinding("::", 8001, 80, "tcp"))
            )
        );
        var rows = reach.Groups.SelectMany(g => g.Rows).Where(r => r.Port?.Number == 8001).ToList();
        Assert.All(rows, r => Assert.Contains("container:shop", r.LeadsTo));
        Assert.Equal(isThere, rows.Any(r => r.LeadsTo.Contains(Helper)));
    }

    /// <summary>
    /// What the note has in brackets behind a target, the view says in a sentence. Otherwise a site whose target is dead looks
    /// like any other on the page.
    /// </summary>
    [Fact]
    public async Task WhatTheNoteSaysBehindATargetIsInTheView()
    {
        var said = new Dictionary<string, string>
        {
            ["nothing listens there"] = "Nothing listens on {0}.",
            ["not seen on this server"] = "We did not see {0} on this server.",
            ["a name, and we look up none"] = "We look up no names, so we do not know where {0} leads.",
            ["we found no pods for it"] = "We found no pods for the service {0}.",
            ["we do not see who answers"] = "We do not see who answers at the socket file {0}.",
        };
        static Site Site(string name, params string[] to) => new([name], ["443 ssl"], to, false, "/etc/nginx/x");
        static KService Service(string name, string address) =>
            new("shop", name, "ClusterIP", address, [80], [], new Dictionary<string, string> { ["app"] = name });
        using var server = new SeenServer();
        var visit = await server.Visit(
            Held(("0.0.0.0", 443, "nginx"), ("127.0.0.1", 3000, "node")),
            Build.Kube(s =>
                s with
                {
                    Services =
                    [
                        Service("gone", "10.43.0.7"),
                        Service("open", "10.43.0.8") with
                        {
                            HasOutsideAddress = true,
                        },
                    ],
                }
            ),
            [
                Build.Seen(
                    "web",
                    new WebState(
                        "www-data",
                        [
                            Site("a.example.org", "127.0.0.1:3000"),
                            Site("b.example.org", "127.0.0.1:3001", "unix:/run/app.sock", "10.0.0.5:8080"),
                            Site("c.example.org", "app.example.org:3000"),
                            Site("d.example.org", "10.43.0.7:80"),
                        ],
                        [],
                        []
                    )
                ),
            ]
        );
        var note = CheckupTests.Section(NoteRenderer.Render(visit), "What can reach what");
        string[] expected =
        [
            .. Regex
                .Matches(note, @$"(\S+) \(({string.Join('|', said.Keys)})\)")
                .Select(m => string.Format(said[m.Groups[2].Value], m.Groups[1].Value)),
        ];
        Assert.All(said.Values, s => Assert.Contains(expected, e => e.StartsWith(s[..s.IndexOf('{')])));

        var file = JsonNode.Parse((await ViewCommandTests.View(server.Data)).Out)!;
        var rows = file["reach"]!["groups"]!.AsArray().SelectMany(g => g!["rows"]!.AsArray()).ToList();
        Assert.Equal(expected, rows.SelectMany(r => r!["about_targets"]?.AsArray() ?? []).Select(InWords));
        var alive = rows.Single(r => (string)r!["id"]! == "site:a.example.org")!.AsObject();
        Assert.False(alive.ContainsKey("about_targets"));
        var several = rows.Single(r => (string)r!["id"]! == "site:b.example.org")!["about_targets"]!.AsArray();
        Assert.Equal(3, several.Count);
        Assert.Equal("""["Nothing listens on ",{"name":"127.0.0.1:3001"},"."]""", several[0]!.ToJsonString());
    }

    /// <summary>
    /// One program hides a sign in its name, and the other has the code of that sign in it. Shown on the page both look the
    /// same. In the file they are two, and the page compares what stands there.
    /// </summary>
    [Fact]
    public async Task TwoNamesThatOnlyLookAlikeAreTwoHeadings()
    {
        using var server = new SeenServer();
        await server.Visit(
            Held(
                ("0.0.0.0", 80, "a\u200b"),
                ("127.0.0.1", 9000, "a\u200b"),
                ("0.0.0.0", 443, "aU+200B"),
                ("127.0.0.1", 9001, "aU+200B")
            )
        );
        var json = (await ViewCommandTests.View(server.Data)).Out;
        PageReads.Whole(json);
        string[] titles = [.. JsonNode.Parse(json)!["reach"]!["groups"]![4]!["titles"]!.AsArray().Select(InWords)];
        Assert.Equal(2, titles.Distinct().Count());
        Assert.Single(titles.Select(t => t.Replace("\u200b", "U+200B")).Distinct());
    }

    [Fact]
    public void WithoutDockerNobodyKnowsWhetherAPortIsAContainer()
    {
        var reach = Reach(
            Build.Listeners(("tcp", "0.0.0.0", 443)),
            [Build.Blind("docker", Sight.NotAllowed, "this account may not use the Docker socket")]
        );
        var row = Row(reach, "listener:tcp/0.0.0.0/443");
        Assert.Null(row.Holes);
        Assert.StartsWith("This may be a container.", row.HolesNotChecked?.Words);
        // It is the only row, so what was not read for it holds for the whole group.
        Assert.Contains("Not read: which program holds this port.", Words(Group(reach, "anywhere").NotRead));
        Assert.All(reach.Groups, g => Assert.Contains("what runs in Docker", g.CouldNotSee?.Words));
    }

    /// <summary>A plugin that is off says so, and a port without a container has no image.</summary>
    [Fact]
    public void WithTheScannerOffEveryContainerSaysWhy()
    {
        var reach = Reach(
            Held(("0.0.0.0", 22, "sshd")),
            Build.Docker(InNetwork("shop", "shop:1")),
            [Build.Blind("docker.holes", Sight.Off, "not checked, because it is off (plugin known-holes)")]
        );
        Assert.Equal(
            Sentence.Plain("Not checked, because it is off (plugin known-holes)."),
            Row(reach, "container:shop").HolesNotChecked
        );
        var ssh = Row(reach, "listener:tcp/0.0.0.0/22");
        Assert.Null(ssh.Holes);
        Assert.Null(ssh.HolesNotChecked);
    }

    [Fact]
    public void ARowSaysWhatItRestsOnAsWholeSentences()
    {
        var reach = Reach(
            Held(("0.0.0.0", 8001, "docker-proxy"), ("127.0.0.1", 5432, "postgres")),
            Build.Docker(
                InNetwork("shop", "shop:1", new PortBinding("0.0.0.0", 8001, 80, "tcp")),
                InNetwork("worker", "shop:1")
            )
        );
        Assert.Equal(
            ["It listens on every IPv4 address.", "Docker publishes it."],
            Words(Row(reach, "listener:tcp/0.0.0.0/8001").RestsOn)
        );
        Assert.Equal(["Docker publishes no port for it."], Words(Row(reach, "container:worker").RestsOn));
        // The note leaves it out for this group, because the row has the address already.
        Assert.Equal(["It listens on 127.0.0.1."], Words(Row(reach, "listener:tcp/127.0.0.1/5432").RestsOn));
    }

    /// <summary>One sentence for each group, with what is missing in the order of the note.</summary>
    [Fact]
    public void AGroupSaysInOneSentenceWhatIsMissing()
    {
        Observation No(string probe) => Build.Blind(probe, Sight.NotAllowed, "we may not");
        var reach = Reach([No("host.listeners"), No("docker"), No("kube"), No("web")]);
        Assert.All(reach.Groups, g =>
            Assert.Equal(
                "We could not see, or only in part: what listens on this server, what runs in Docker, what runs in the cluster, the files of the web server.",
                g.CouldNotSee?.Words
            )
        );
        Assert.Equal(
            "We could not see, or only in part: what runs in Docker.",
            Reach(Held(("0.0.0.0", 22, "sshd")), [No("docker")]).Groups[0].CouldNotSee?.Words
        );
    }

    /// <summary>Both sentences say the same. The one with the reason stays.</summary>
    [Fact]
    public void ThatWeDidNotSeeThePortsIsSaidOnce()
    {
        var blind = Words(Reach([Build.Blind("host.listeners", Sight.ToolMissing, "ss is not installed")]).Below);
        Assert.Contains(
            "We could not see what listens on this server (ss is not installed), so this map has gaps.",
            blind
        );
        Assert.DoesNotContain(blind, s => s.StartsWith("We could not see everything that listens"));
        // Seen in part, there is no such reason.
        var part = Words(Reach(Held().With(new Gap("two lines of ss", "we did not understand them"))).Below);
        Assert.Contains(part, s => s.StartsWith("We could not see everything that listens"));
    }

    // ---- names ----

    /// <summary>Two apps with one name that do not run are two names below the map too.</summary>
    [Fact]
    public void TwoAppsOfOneNameHaveTheirKindBelowTheMap()
    {
        var app = Build.Workload() with { Namespace = "web", Name = "shop" };
        var below = Reach(Build.Kube(app, app with { Kind = "Mine" }, app with { Name = "blog" })).Below;
        var said = Assert.Single(below, s => s.Words.Contains("web/blog"));
        Assert.Contains("web/shop (Deployment)", said.Words);
        Assert.Contains(SentencePart.Name("web/shop (Mine)"), said.Parts);
        Assert.Contains(SentencePart.Name("web/blog"), said.Parts);
    }

    [Fact]
    public void NamesStandApartAndNoneIsLost()
    {
        const string bad = "x passes it on\u202e\ue001 <b>\x1b[31m";
        var reach = Reach(
            Held(("127.0.0.1", 81, "caddy"), ("127.0.0.1", 82, bad)),
            Build.Docker(Front(bad, "caddy:2", 1), InNetwork("   ", "shop:1"))
        );
        var titles = Group(reach, "containers").Titles.Concat(Group(reach, "server").Titles).ToList();
        Assert.Contains(titles, t => t.Parts.Contains(SentencePart.Name(bad)));
        Assert.All(titles.SelectMany(t => t.Parts).Where(p => !p.IsName), p => Assert.DoesNotContain("<b>", p.Text));
        Assert.Equal("   ", Row(reach, "container:   ").What);
        Assert.Contains("process:" + bad, Row(reach, "listener:tcp/127.0.0.1/82").LeadsTo);
    }

    /// <summary>What we take out for safety must not make one thing of two.</summary>
    [Fact]
    public void TwoNamesWithSecretsStayTwoThings()
    {
        var names = new[] { "ghp_123456789012345678901234567890", "ghp_abcdefghijklmnopqrstuvwxyz1234" };
        Assert.Equal(Scrubber.Scrub(names[0]).Text, Scrubber.Scrub(names[1]).Text);
        var rows = Group(Reach(Build.Docker([.. names.Select(n => InNetwork(n, "shop:1"))])), "containers").Rows;
        Assert.Equal(2, rows.Select(r => r.Id).Distinct().Count());
        Assert.All(rows, r => Assert.DoesNotContain("ghp_", r.Id + r.What));
    }

    /// <summary>For the page a service with the name of an app is a second thing of that name. Only the app has a kind.</summary>
    [Fact]
    public void AServiceOfTheSameNameGivesTheAppItsKind()
    {
        var app = Build.Workload(Build.Healthy) with { Namespace = "web", Name = "shop" };
        var labels = new Dictionary<string, string> { ["app"] = "other" };
        var service = new KService("web", "shop", "LoadBalancer", "10.0.0.1", [80], [], labels)
        {
            HasOutsideAddress = true,
        };
        var rows = Reach(Build.Kube(s => s with { Services = [service] }, app)).Groups.SelectMany(g => g.Rows);
        Assert.Equal(
            [("service:web/shop", "web/shop"), ("workload:web/Deployment/shop", "web/shop (Deployment)")],
            rows.Select(r => (r.Id, r.What)).Order()
        );
    }

    // ---- what a probe said ----

    [Theory]
    [InlineData("we may not run ss", "", "we may not run ss")]
    [InlineData("the image of shop", "docker/shop", "the image of <shop>")]
    [InlineData(
        "the images of 2 containers (shop, shop-db)",
        "docker/shop-db docker/shop",
        "the images of 2 containers (<shop>, <shop-db>)"
    )]
    [InlineData("the image of a", "docker/a", "the image of <a>")]
    [InlineData("the image of the", "docker/the", "the image of <the>")]
    [InlineData(
        "/opt/apps is a link, and we follow no links",
        "file/opt/apps",
        "</opt/apps> is a link, and we follow no links"
    )]
    [InlineData("we could not read /srv/x", "", null)]
    [InlineData("we could not read /srvx", "", null)]
    [InlineData("secret files in /srv", "", "secret files in /srv")]
    [InlineData("/srv is a link, and we follow no links", "file/srv/*", "/srv is a link, and we follow no links")]
    [InlineData("secret-like files under /var/www", "file/var/www/*", "secret-like files under /var/www")]
    [InlineData("/srv and /srv/x", "file/srv/x", "/srv and </srv/x>")]
    [InlineData(
        "we go eight folders deep in /home, with /home itself as the first, and five elsewhere",
        "file/home/a/*",
        "we go eight folders deep in /home, with /home itself as the first, and five elsewhere"
    )]
    [InlineData("the Flux kustomization shop", "flux/web/kustomization/shop", "the Flux kustomization <shop>")]
    [InlineData("some certificates", "certificate/127.0.0.1:443/*", "some certificates")]
    public void TheWordsOfAProbeAreSplitOnlyWhereThatIsCertain(string text, string subjects, string? split)
    {
        var sentence = Sentence.Read(
            ProbeWords.Marked(text, subjects.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        );
        Assert.Equal(text, sentence.Words);
        Assert.Equal(split is null, sentence.IsUnsplit);
        if (split is not null)
        {
            Assert.Equal(split, string.Concat(sentence.Parts.Select(p => p.IsName ? $"<{p.Text}>" : p.Text)));
        }
    }

    // ---- titles of findings ----

    /// <summary>The record has the title as before, and the names in it can be told apart.</summary>
    [Fact]
    public void EveryRuleMarksItsNames()
    {
        Assert.All(RuleTests.All.SelectMany(c => RuleTable.All.SelectMany(r => r.Find([.. c.Seen]))), hit =>
        {
            Assert.Equal(hit.Title, Marks.Plain(hit.Marked));
            Assert.DoesNotContain(hit.Title, c => c is >= '\ue000' and <= '\ue003');
            if (hit.ResourceType is "container" or "workload" or "namespace" or "account" or "disk" or "service")
            {
                Assert.Contains(Sentence.Read(hit.Marked).Parts, p => p.IsName);
            }
        });
    }

    /// <summary>Everything that is awkward at once. In whatever order the probes answer, the file is the same.</summary>
    [Fact]
    public void CombinedDualStackSctpTunnelAndSplitGroup()
    {
        Listener[] ports =
        [
            new("tcp", "0.0.0.0", 9100, "", "metricsd", 0),
            new("tcp", "::", 9100, "", "metricsd", 0),
            new("tcp", "127.0.0.1", 81, "", "web", 0),
            new("tcp", "127.0.0.1", 82, "", "other", 0),
            new("sctp", "0.0.0.0", 3868, "", "diameterd", 0),
        ];
        Observation[] Seen(bool turned) =>
            [
                Build.Seen(
                    "host.listeners",
                    new Listeners([.. turned ? ports.Reverse() : ports], true) { HasPublicIPv4 = true }
                ),
                .. Build.Docker(
                    Build.Container("alone") with
                    {
                        NetworkMode = "none",
                    },
                    InNetwork("way-out", "cloudflare/cloudflared:1"),
                    InNetwork("shop", "shop:1", OnlyHere(3001))
                ),
                Build.Seen(
                    "web",
                    new WebState("www-data", [new(["a.example.org"], ["8080"], ["127.0.0.1:81"], false, "x")], [], [])
                ),
            ];

        ViewReachPart Of(bool turned)
        {
            var seen = Seen(turned);
            return Reach(turned ? seen.Reverse() : seen);
        }

        var reach = Of(false);
        Assert.Equal(Written(reach), Written(Of(true)));
        Assert.All(reach.Groups, AssertTitles);
        Assert.Single(reach.Groups.SelectMany(g => g.Rows), r => r.Port?.Number == 9100);
        Assert.Contains(reach.Groups.SelectMany(g => g.Rows), r => r.Port is { Protocol: "sctp", Number: 3868 });
        var here = Group(reach, "server");
        Assert.Equal(2, here.Titles.Count);
        Assert.Equal([0, 1], here.Rows.Select(r => r.Title).Distinct());
        Assert.Null(Row(reach, "container:alone").Port);
    }

    private static string Written(ViewReachPart reach) =>
        ViewJson.Of(
            new ViewDocument(
                Brand.ViewFormat,
                "testhost",
                new("2026-01-01T00:00:00Z", Sentence.Plain("We looked."), null, null),
                [],
                [],
                [],
                [],
                0,
                [],
                reach,
                [],
                []
            ),
            ViewJson.Types.ViewDocument
        );
}
