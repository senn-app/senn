using System.Text.Json;
using System.Text.Json.Nodes;
using Checkup.Json;
using Checkup.Judge;
using Checkup.Notes;
using Checkup.Probes;
using Checkup.Reach;
using Checkup.Records;
using Checkup.Rules;
using Checkup.Run;
using Checkup.Tests.Support;

namespace Checkup.Tests;

/// <summary>A program that passes ports on makes "only from this server" untrue. We say so, and we do not guess which port.</summary>
public class TunnelTests
{
    private const string Blind = "What we could not see",
        Reach = "What can reach what",
        Plain = "**Only from this server**";

    private static readonly Observation[] LocalPort = Build.Listeners(("tcp", "127.0.0.1", 3000));

    private static Observation[] Process(string name, string address = "127.0.0.1", string iface = "") =>
        [
            Build.Seen(
                "host.listeners",
                new Listeners(
                    [new("tcp", "127.0.0.1", 3000, "", "node", 1), new("tcp", address, 20241, iface, name, 2)],
                    true
                )
            ),
        ];

    private static Observation[] Image(string image, string state = "running", string name = "x") =>
        [.. LocalPort, .. Build.Docker(Build.Container(name, state: state) with { Image = image })];

    private static Observation[] Pod(string image) =>
        [.. LocalPort, .. Build.Kube(Build.Workload(Build.Healthy with { Image = image }))];

    private static Observation[] Unit(params string[] programs) =>
        [
            .. LocalPort,
            Build.Seen(
                "host.basics",
                new Basics([], [], new Dictionary<string, IReadOnlyList<string>>(), []) { TunnelUnits = programs }
            ),
        ];

    private static string Note(params Observation[] seen)
    {
        var (found, not) = Checker.Run(seen, Build.Now);
        return NoteRenderer.Render(
            new Visit("v", "testhost", Build.Now, true, seen, found, not, ReachBuilder.Build(seen), "", default)
        );
    }

    private static string Part(string note, string title) => CheckupTests.Section(note, title).TrimEnd();

    public static TheoryData<string, string> Recognised =>
        new()
        {
            { "cloudflared", "Cloudflare Tunnel (cloudflared)" },
            { "ngrok", "ngrok" },
            { "tailscaled", "Tailscale" },
            { "frpc", "frp" },
            { "bore", "bore" },
            { "zrok", "zrok" },
            { "zrok2", "zrok" },
            { "rathole", "rathole" },
            { "chisel", "chisel" },
        };

    [Theory, MemberData(nameof(Recognised))]
    public void ByTheProgramThatListens(string program, string title) =>
        Assert.Contains($"\n- {title}: ", Part(Note(Process(program)), Blind));

    [Theory]
    [InlineData("cloudflare/cloudflared:2030.1.0", "Cloudflare Tunnel (cloudflared)")]
    [InlineData("cloudflare/cloudflared", "Cloudflare Tunnel (cloudflared)")]
    [InlineData("registry.example.org:5000/mirror/cloudflared@sha256:0123", "Cloudflare Tunnel (cloudflared)")]
    [InlineData("ngrok/ngrok:3", "ngrok")]
    [InlineData("ngrok/ngrok-operator:1", "ngrok")]
    [InlineData("ghcr.io/tailscale/tailscale:v1", "Tailscale")]
    [InlineData("snowdreamtech/frpc:1", "frp")]
    [InlineData("ekzhang/bore", "bore")]
    [InlineData("openziti/zrok2", "zrok")]
    [InlineData("rapiz1/rathole", "rathole")]
    [InlineData("jpillora/chisel:1", "chisel")]
    public void ByTheImage(string image, string title)
    {
        Assert.Contains($"\n- {title}: ", Part(Note(Image(image)), Blind));
        Assert.Contains($"\n- {title}: ", Part(Note(Pod(image)), Blind));
        Assert.Contains($"\n- {title}: ", Part(Note(Image(image, state: "restarting")), Blind));
    }

    /// <summary>Its own network interface is there only while it runs, and the system does not hide it from us as it hides the program.</summary>
    [Theory]
    [InlineData("tailscale0")]
    [InlineData("tailscale1")]
    public void TailscaleByItsInterface(string iface) =>
        Assert.Contains("\n- Tailscale: ", Part(Note(Build.ListenersOn(iface, ("tcp", "100.64.0.7", 8443))), Blind));

    [Fact]
    public void ByTheUnit()
    {
        var blind = Part(Note(Unit("cloudflared", "ngrok")), Blind);
        Assert.Contains("\n- Cloudflare Tunnel (cloudflared): ", blind);
        Assert.Contains("\n- ngrok: ", blind);
    }

    /// <summary>A name that only holds the word is another program.</summary>
    [Fact]
    public void NothingElseIsTaken()
    {
        Observation[][] others =
        [
            LocalPort,
            Process("ngrok-notes"),
            Process("mycloudflared"),
            Process("frps"),
            Process("nc", "10.0.0.9", "wg0"),
            Image("example.org/cloudflared-exporter:1"),
            Image("cloudflared/shop:1"),
            Image("example.org/shop:cloudflared"),
            Image("shop:1", name: "cloudflared"),
            Image("cloudflare/cloudflared", state: "exited"),
            Pod("example.org/tailscale-exporter"),
            Pod("ngrok.example.org/shop"),
            [.. LocalPort, .. Build.Docker(Build.Container() with { EnvNames = ["NGROK_AUTHTOKEN", "TUNNEL_TOKEN"] })],
            [
                .. LocalPort,
                .. Build.Basics(
                    units: ["cloudflared.service"],
                    files: [Build.File("/etc/cloudflared/tunnel.key", UnixFileMode.UserRead)]
                ),
            ],
        ];
        Assert.All(others, seen =>
        {
            var note = ReachRows.WithoutTheUnseenTunnel(Note(seen));
            Assert.Contains(Plain, note);
            Assert.Contains("every area we know how to look at let us in", note);
            Assert.DoesNotContain("pass", Part(note, Blind));
        });
    }

    [Fact]
    public void TheMapDoesNotSayOnlyFromThisServer()
    {
        var note = Note(Image("cloudflare/cloudflared"));
        // A tunnel in a container does not get to 127.0.0.1. One on the server does, and to a port in the private network too.
        Assert.Contains("\n**Only from this server**\n", Part(note, Reach));
        Assert.Contains(
            "\n**Only from this server, unless Cloudflare Tunnel passes it on**\n",
            Part(Note(Process("cloudflared")), Reach)
        );
        Assert.Contains(
            "\n**From the private network, unless ngrok passes it on**\n",
            Note([.. Process("ngrok", "10.0.0.9", "wg0")])
        );
        Assert.Contains(
            "**Only from this server, unless ngrok or Tailscale passes it on**",
            Note([
                .. Process("ngrok"),
                .. Build.Docker(Build.Container() with { Image = "tailscale/tailscale", NetworkMode = "host" }),
            ])
        );
    }

    [Fact]
    public void WhatItSays()
    {
        var note = Note([
            .. Process("cloudflared"),
            .. Build.Docker(Build.Container() with { Image = "tailscale/tailscale" }),
        ]);
        Assert.Equal(
            """
            What we could not see

            We cannot see yet which ports are passed on to somewhere else by a program we saw here:

            - Cloudflare Tunnel (cloudflared): it can make a port that listens on this server only reachable from somewhere else.
            - Tailscale: it can pass on a port that listens on this server only, to your private network (Serve) or to the internet (Funnel). We do not read yet whether it does.
            """,
            Part(note, Blind)
        );
        Assert.Contains(
            "\nWe could look into every area. We cannot see yet which ports Cloudflare Tunnel or Tailscale passes on.\n",
            note.Split("\n## ")[0]
        );
        Assert.DoesNotContain("let us in", note);
    }

    /// <summary>What was missing before is still said, and the tunnel comes after it.</summary>
    [Fact]
    public void BesideOtherGaps()
    {
        var note = Note([
            .. Process("ngrok"),
            .. Build.Basics().With(new Gap("how full the disks are", "df is not installed", "R-HOUSE-01")),
        ]);
        Assert.Contains("only in part: 1.", note.Split("\n## ")[0]);
        var blind = Part(note, Blind);
        Assert.InRange(
            blind.IndexOf("df is not installed", StringComparison.Ordinal),
            1,
            blind.IndexOf("- ngrok: ", StringComparison.Ordinal)
        );
    }

    /// <summary>It is a gap in what we see and no finding: no level, no question to the owner, the same ids.</summary>
    [Fact]
    public void ItIsNoFinding()
    {
        Observation[] With(string process) =>
            [
                Build.Seen(
                    "host.listeners",
                    new Listeners(
                        [
                            new("tcp", "0.0.0.0", 9100, "", "node_exporter", 1),
                            new("tcp", "127.0.0.1", 20241, "", process, 2),
                        ],
                        true
                    )
                ),
                .. Build.Docker(Build.Container(published: [new("0.0.0.0", 5000, 80, "tcp")])),
            ];
        var (without, with) = (Checker.Run(With("node"), Build.Now), Checker.Run(With("cloudflared"), Build.Now));
        Assert.NotEmpty(without.Found);
        Assert.Equal(
            without.Found.Select(r => (r.FindingInfo.Uid, r.FindingInfo.Title, r.SeverityId)),
            with.Found.Select(r => (r.FindingInfo.Uid, r.FindingInfo.Title, r.SeverityId))
        );
        Assert.Equal(without.NotChecked.Count, with.NotChecked.Count);
        Assert.All(with.Found, r => Schema.AssertValid(JsonSerializer.Serialize(r, CheckupJson.Default.FindingRecord)));
    }

    private const string OrPrivate = "Only programs on this server, or on the private network, can reach it.",
        OnlyHere = "Only programs on this server can reach the container through this port.";

    /// <summary>A record says what comes of a proposal. "Only programs on this server can reach it" is not the whole truth beside a tunnel.</summary>
    [Fact]
    public void ARecordPromisesNoMoreThanIsTrue()
    {
        var open = Build.Docker(Build.Container(published: [new("0.0.0.0", 5000, 80, "tcp")]));
        static Listener Port(int port, string process) => new("tcp", "0.0.0.0", port, "", process, 1);
        Dictionary<string, string> Effects(params string[] programs)
        {
            Observation[] seen =
            [
                Build.Seen(
                    "host.listeners",
                    new Listeners(
                        [
                            Port(5432, "postgres"),
                            Port(9100, "node_exporter"),
                            .. programs.Select(p => new Listener("tcp", "127.0.0.1", 20241, "", p, 2)),
                        ],
                        true
                    )
                ),
                .. open,
            ];
            return Checker
                .WithTunnels(Checker.Run(seen, Build.Now).Found, seen)
                .Where(r => r.FindingInfo.Analytic.Uid.StartsWith("R-REACH-0"))
                .ToDictionary(r => r.FindingInfo.Analytic.Uid, r => r.Unmapped.Ours.Proposal!.Effect);
        }
        Dictionary<string, string> Want(string more) =>
            new()
            {
                ["R-REACH-01"] = OrPrivate + more,
                ["R-REACH-02"] = OrPrivate + more,
                ["R-REACH-03"] = OnlyHere + more,
            };
        Assert.Equal(Want(""), Effects());
        Assert.Equal(Want(" ngrok may still pass it on to somewhere else."), Effects("ngrok"));
        Assert.Equal(
            Want(" ngrok or Tailscale may still pass it on to somewhere else."),
            Effects("ngrok", "tailscaled")
        );

        Observation[] all = [.. Process("ngrok"), .. RuleTests.All.SelectMany(c => c.Seen)];
        Assert.All(
            Checker
                .WithTunnels(Checker.Run(all, Build.Now).Found, all)
                .Where(r => !r.FindingInfo.Analytic.Uid.StartsWith("R-REACH-0")),
            r => Assert.DoesNotContain("ngrok", r.Unmapped.Ours.Proposal?.Effect ?? "")
        );
    }

    /// <summary>A pod with this image and this state. The rest of the cluster is as usual.</summary>
    private static string Pods(string image, string phase, string state, int restarts = 0) => $$$"""
        {"items":[{"metadata":{"namespace":"shop","name":"way-out"},"spec":{"containers":[{"name":"t","image":"{{{image}}}"}]},
          "status":{"phase":"{{{phase}}}","containerStatuses":[{"name":"t","restartCount":{{{restarts}}},"state":{{{state}}}}]}}]}
        """;

    /// <summary>A record that nobody could check this time is kept from before the tunnel was there. It must not go on promising.</summary>
    [Fact]
    public async Task AnOldRecordPromisesNoMoreEither()
    {
        const string more = " ngrok may still pass it on to somewhere else.",
            port = MadeUpServer.Port;
        using var server = new MadeUpServer();
        string Effect() => server.Record(port).Unmapped.Ours.Proposal!.Effect;
        FakeRunner Ngrok(FakeRunner runner) =>
            runner.With(
                "kubectl.pods",
                FakeRunner.Result(RunOutcome.Ok, Pods("ngrok/ngrok:3", "Running", """{"running":{}}"""))
            );

        await server.Visit();
        await server.Answer(port, "intended");
        Assert.Equal(OrPrivate, Effect());
        for (var i = 0; i < 2; i++) // the second time it is there already, and comes once
        {
            await server.Visit(Ngrok(MadeUpServer.BlindToPorts()));
            Assert.StartsWith("not checked this time", server.Record(port).StatusDetail);
            Assert.Equal(OrPrivate + more, Effect());
            Assert.Equal(FindingRecord.Answered, server.Record(port).StatusId);
        }
        // Neither the port nor a tunnel can be seen. Nobody knows that it is gone, so the sentence stays.
        await server.Visit(MadeUpServer.BlindToPorts());
        Assert.Equal(OrPrivate + more, Effect());
        await server.Visit(Ngrok(CheckupTests.FullRunner()));
        Assert.Equal(OrPrivate + more, Effect());
        // Seen again, and no tunnel beside it.
        await server.Visit();
        Assert.Equal((OrPrivate, FindingRecord.Answered), (Effect(), server.Record(port).StatusId));
        // What is gone is closed as it was.
        await server.Visit(Ngrok(MadeUpServer.NoPort()));
        Assert.Equal((OrPrivate, FindingRecord.Gone), (Effect(), server.Record(port).StatusId));
    }

    /// <summary>In the cluster as in Docker: what runs or is started again. A job that is done is no tunnel that is here.</summary>
    [Theory]
    [InlineData("Running", """{"running":{"startedAt":"2030-03-05T00:00:00Z"}}""", 0, true)]
    [InlineData("Running", """{"waiting":{"reason":"CrashLoopBackOff"}}""", 0, true)]
    [InlineData("Running", """{"terminated":{"exitCode":1}}""", 3, true)]
    [InlineData("Succeeded", """{"terminated":{"exitCode":0}}""", 0, false)]
    [InlineData("Failed", """{"terminated":{"exitCode":1}}""", 3, false)]
    [InlineData("Running", """{"terminated":{"exitCode":0}}""", 0, false)] // done, and another container of the pod goes on
    [InlineData("Pending", """{"waiting":{"reason":"ImagePullBackOff"}}""", 0, false)]
    public async Task OnlyAPodThatRuns(string phase, string state, int restarts, bool here)
    {
        var seen = await new Kube().RunAsync(
            new ProbeEnv(
                KubeProbeTests
                    .Cluster()
                    .With(
                        "kubectl.pods",
                        FakeRunner.Result(RunOutcome.Ok, Pods("cloudflare/cloudflared:1", phase, state, restarts))
                    ),
                new FixedClock(),
                "/nonexistent",
                "/nonexistent.sock",
                "/some/config"
            ),
            TestContext.Current.CancellationToken
        );
        Assert.Equal(here ? ["cloudflared"] : [], ReachBuilder.Build([seen]).Tunnels);
    }

    /// <summary>Of two copies one waits for its image and the other runs. Then the tunnel is here.</summary>
    [Fact]
    public async Task OneCopyThatRunsIsEnough()
    {
        static string Copy(string name, string state) => $$$"""
            {"metadata":{"namespace":"shop","name":"{{{name}}}","ownerReferences":[{"kind":"StatefulSet","name":"way-out","controller":true}]},"spec":{"containers":[{"name":"t","image":"ngrok/ngrok"}]},
             "status":{"phase":"Running","containerStatuses":[{"name":"t","restartCount":0,"state":{{{state}}}}]}}
            """;
        var pods =
            $$"""{"items":[{{Copy("way-out-0", """{"waiting":{"reason":"ImagePullBackOff"}}""")}},{{Copy("way-out-1", """{"running":{}}""")}}]}""";
        var seen = await new Kube().RunAsync(
            new ProbeEnv(
                KubeProbeTests.Cluster().With("kubectl.pods", FakeRunner.Result(RunOutcome.Ok, pods)),
                new FixedClock(),
                "/nonexistent",
                "/nonexistent.sock",
                "/some/config"
            ),
            TestContext.Current.CancellationToken
        );
        Assert.Equal(["ngrok"], ReachBuilder.Build([seen]).Tunnels);
    }

    /// <summary>A tunnel often stands beside the app in one pod, and after it.</summary>
    [Fact]
    public void AsSecondContainerOfAPod() =>
        Assert.Equal(
            ["cloudflared"],
            ReachBuilder
                .Build(
                    Build.Kube(
                        Build.Workload(
                            Build.Healthy,
                            Build.KContainer("side") with
                            {
                                Image = "cloudflare/cloudflared",
                            }
                        )
                    )
                )
                .Tunnels
        );

    [Fact]
    public void TheMapFileSaysItToo()
    {
        var map = ReachBuilder.Build(Process("cloudflared"));
        Assert.Equal(["cloudflared"], map.Tunnels);
        Assert.Contains(
            "We saw Cloudflare Tunnel (cloudflared) here. The zone this_server only says where a port listens. We cannot see yet which ports are passed on from there.",
            map.Caveats
        );
        var back = JsonSerializer.Deserialize(
            JsonSerializer.Serialize(map, CheckupJson.Default.ReachMap),
            CheckupJson.Default.ReachMap
        )!;
        Assert.Equal(["cloudflared"], back.Tunnels);
        Assert.DoesNotContain("this_server", Note(Process("cloudflared"))); // that is a word of the file
        Assert.Empty(ReachBuilder.Build(LocalPort).Tunnels);
        Assert.Contains(
            ReachBuilder
                .Build([.. Process("ngrok"), .. Build.Docker(Build.Container() with { Image = "tailscale/tailscale" })])
                .Caveats,
            c => c.StartsWith("We saw ngrok, Tailscale here. ")
        );
    }

    // The weekly note.

    private static WeeklyMark Told(params string[] tunnels) => new(Build.Earlier, "before") { Tunnels = tunnels };

    private static string Weekly(WeeklyMark? last, params Observation[] seen) =>
        Part(
            WeeklyRenderer.Render(
                new Visit("v", "testhost", Build.Now, false, seen, [], [], ReachBuilder.Build(seen), "", default),
                [],
                last
            ),
            Blind
        );

    private static FakeRunner Running(params string[] programs) =>
        CheckupTests
            .FullRunner()
            .With(
                "ss.tcp",
                FakeRunner.Result(
                    RunOutcome.Ok,
                    Fixture.Text("host/ss_tcp.txt")
                        + string.Concat(
                            programs.Select(
                                (p, i) => $"LISTEN 0 1 127.0.0.1:{20241 + i} 0.0.0.0:* users:((\"{p}\",pid=5,fd=3))\n"
                            )
                        )
                )
            );

    [Fact]
    public async Task TheWeeklyNoteTellsItOnce()
    {
        const string told =
                "- ngrok: it can make a port that listens on this server only reachable from somewhere else. We cannot see yet which ports it passes on.",
            known = "- As before: which ports ngrok passes on.";
        using var server = new MadeUpServer();
        var first = Part(await server.Weekly(Running("ngrok")), Blind);
        Assert.Contains(told, first);
        Assert.DoesNotContain("As before", first);
        await server.Visit(); // by hand, and it does not count
        var second = await server.Weekly(Running("ngrok"));
        Assert.Contains("Nothing new", second);
        Assert.DoesNotContain(told, second);
        Assert.EndsWith(known, Part(second, Blind).Split("\n\nAnswers")[0]);
        var third = Part(await server.Weekly(Running("ngrok", "chisel")), Blind);
        Assert.Contains("- chisel: it can make", third);
        Assert.Contains(known, third);
        Assert.DoesNotContain(told, third);
    }

    /// <summary>One that started after the last weekly note is told in the next, although a visit by hand saw it in between.</summary>
    [Fact]
    public async Task AVisitInBetweenTakesNoNewsAway()
    {
        using var server = new MadeUpServer();
        await server.Weekly();
        await server.Visit(Running("ngrok"));
        Assert.Contains("- ngrok: it can make", await server.Weekly(Running("ngrok")));
    }

    private static string LastJson(MadeUpServer server) => Path.Combine(server.Data, "weekly/last.json");

    /// <summary>When nobody can tell what was explained, it is explained again. Too often is better than never.</summary>
    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("""{"at":"2030-03-05T13:00:00+00:00","visit":"20300305T130000.000Z"}""")] // from before there were tunnels in it
    [InlineData("""{"at":"2030-03-05T13:00:00+00:00","visit":"20300305T130000.000Z","tunnels":null}""")]
    [InlineData("""{"at":"2030-03-05T13:00:00+00:00","visit":"20300305T130000.000Z","tunnels":[null]}""")]
    [InlineData("""{"at":"2031-01-01T00:00:00+00:00","visit":"20300305T130000.000Z","tunnels":["ngrok"]}""")] // a clock that was wrong
    public async Task AMarkThatDoesNotSayIt(string mark)
    {
        using var server = new MadeUpServer();
        await server.Weekly(Running("ngrok"));
        File.WriteAllText(LastJson(server), mark);
        var note = await server.Weekly(Running("ngrok"));
        Assert.Contains("- ngrok: it can make", note);
        Assert.DoesNotContain("As before", note);
        Assert.Contains("As before: which ports ngrok passes on.", await server.Weekly(Running("ngrok")));
    }

    /// <summary>A tunnel that a full list only counted was not explained. The next note with room does it, and only then comes "as before".</summary>
    [Fact]
    public async Task AsBeforeOnlyAfterABefore()
    {
        string[] all = ["cloudflared", "ngrok", "tailscaled", "frpc", "bore", "zrok", "rathole", "chisel"];
        using var server = new MadeUpServer();
        Assert.DoesNotContain("chisel", await server.Weekly(Running(all)));
        var second = Part(await server.Weekly(Running(all)), Blind);
        Assert.Contains("- chisel: it can make", second);
        Assert.DoesNotContain("As before: which ports chisel", second);
        var third = Part(await server.Weekly(Running("chisel", "ngrok")), Blind);
        Assert.Contains("- As before: which ports ngrok or chisel passes on.", third);
        // The first week it is away, and then it is back: that is told again.
        await server.Weekly(Running("ngrok"));
        var back = Part(await server.Weekly(Running("chisel", "ngrok")), Blind);
        Assert.Contains("- chisel: it can make", back);
        Assert.Contains("- As before: which ports ngrok passes on.", back);
    }

    /// <summary>What a mark from the future calls explained does not count, also not for the one that had no room this time.</summary>
    [Fact]
    public async Task AfterAWrongClockTheCountedOneIsExplainedToo()
    {
        string[] all = ["cloudflared", "ngrok", "tailscaled", "frpc", "bore", "zrok", "rathole", "chisel"];
        using var server = new MadeUpServer();
        await server.Weekly(Running(all));
        File.WriteAllText(
            LastJson(server),
            $$"""{"at":"2031-01-01T00:00:00+00:00","visit":"20300305T130000.000Z","tunnels":["{{string.Join("\",\"", all)}}"]}"""
        );
        Assert.DoesNotContain("chisel", await server.Weekly(Running(all)));
        Assert.Contains("- chisel: it can make", await server.Weekly(Running(all)));
    }

    /// <summary>The line can say both ways that Tailscale has, and it needs no second sentence about what we cannot see.</summary>
    [Fact]
    public void TheWeeklyNoteTellsBothWaysOfTailscale() =>
        Assert.Equal(
            "What we could not see\n- Tailscale: it can pass on a port that listens on this server only, to your private network (Serve) or to the internet (Funnel). We do not read yet whether it does.",
            Weekly(Told(), Process("tailscaled")).Split("\n\n")[0]
        );

    /// <summary>Each new tunnel has its line before another area gets a second one.</summary>
    [Fact]
    public void EachTunnelIsAnAreaOfItsOwn()
    {
        static Gap[] Two(string name) => [new Gap(name + " one", "x"), new Gap(name + " two", "x")];
        var blind = Weekly(
            Told(),
            [
                Process("ngrok")[0] with
                {
                    Gaps = Two("ports"),
                },
                Build.Basics()[0] with
                {
                    Gaps = Two("disks"),
                },
                .. Build.Docker(Build.Container() with { Image = "jpillora/chisel" }),
            ]
        );
        Assert.Contains("- ngrok: ", blind);
        Assert.Contains("- chisel: ", blind);
        Assert.Contains("and 1 more in the full note", blind);
    }

    /// <summary>What was said before gives way to what was not, and is counted.</summary>
    [Fact]
    public async Task TheWeeklyNoteStaysShort()
    {
        string[] all = ["cloudflared", "ngrok", "tailscaled", "frpc", "bore", "zrok", "rathole", "chisel"];
        using var server = new MadeUpServer();
        var note = await server.Weekly(Running(all));
        Assert.InRange(note.TrimEnd('\n').Split('\n').Length, 1, 40);
        Assert.Contains("more in the full note", Part(note, Blind));
        Assert.Equal(6, Part(note, Blind).Split("\n- ").Length - 1);

        var gaps = Enumerable.Range(1, 5).Select(i => new Gap($"part {i}", "x")).ToArray();
        Observation[] seen = [Process("ngrok")[0] with { Gaps = gaps }];
        var visit = new Visit("v", "testhost", Build.Now, false, seen, [], [], ReachBuilder.Build(seen), "", default);
        var quiet = Part(WeeklyRenderer.Render(visit, [], Told("ngrok")), Blind);
        Assert.Contains("Part 5", quiet);
        Assert.DoesNotContain("ngrok", quiet);
        Assert.Contains("and 1 more in the full note", quiet);
    }

    [Fact]
    public async Task WithoutOtherGapsTheWeeklyNoteDoesNotSayNothing()
    {
        var seen = Process("ngrok");
        var visit = new Visit("v", "testhost", Build.Now, false, seen, [], [], ReachBuilder.Build(seen), "", default);
        var note = WeeklyRenderer.Render(visit, [], Told("ngrok"));
        Assert.Contains("- As before: which ports ngrok passes on.", Part(note, Blind));
        Assert.DoesNotContain("let us in", note);
        await Task.CompletedTask;
    }

    // What the probe takes from the disk.

    private static async Task<Basics> OnDisk(TempTree tree, string? failed = "") =>
        (Basics)
            (
                await new HostBasics().RunAsync(
                    new ProbeEnv(
                        new FakeRunner([]).With(
                            "systemctl.failed",
                            failed is null
                                ? FakeRunner.Result(RunOutcome.Missing)
                                : FakeRunner.Result(RunOutcome.Ok, failed)
                        ),
                        new FixedClock(),
                        tree.Root,
                        "/nonexistent",
                        null
                    ),
                    TestContext.Current.CancellationToken
                )
            ).Data!;

    private static void Enable(
        TempTree tree,
        string unit,
        string wants = "etc/systemd/system/multi-user.target.wants",
        bool there = true
    )
    {
        var target = Path.Combine(tree.Root, "usr/lib/systemd/system", unit);
        if (there)
        {
            tree.Add("usr/lib/systemd/system/" + unit);
        }

        Directory.CreateDirectory(Path.Combine(tree.Root, wants));
        File.CreateSymbolicLink(Path.Combine(tree.Root, wants, unit), target);
    }

    /// <summary>A tunnel that runs as a service belongs to root, so ss does not name it. That it starts with the server can be seen by everybody.</summary>
    [Fact]
    public async Task AServiceThatStartsWithTheServer()
    {
        using var tree = new TempTree();
        Enable(tree, "cloudflared.service");
        Enable(tree, "ngrok@shop.service", "home/anna/.config/systemd/user/default.target.wants");
        Enable(tree, "nginx.service");
        Enable(tree, "cloudflared-update.timer");
        Assert.Equal(["cloudflared", "ngrok"], (await OnDisk(tree)).TunnelUnits);
        Assert.Equal(["nginx"], (await OnDisk(tree)).ProxyUnits);
        Enable(tree, "chisel.service"); // in the same folder as another
        Assert.Equal(["chisel", "cloudflared", "ngrok"], (await OnDisk(tree)).TunnelUnits);
        // When systemctl does not say what has failed, what starts with the server still counts.
        Assert.Equal(["chisel", "cloudflared", "ngrok"], (await OnDisk(tree, failed: null)).TunnelUnits);
    }

    [Fact]
    public async Task AServiceThatDoesNotRun()
    {
        using var tree = new TempTree();
        Enable(tree, "cloudflared.service"); // it failed
        Enable(tree, "ngrok.service", there: false); // nothing is behind the link any more
        Enable(tree, "chisel.service", "etc/elsewhere/multi-user.target.wants"); // not systemd's
        Enable(tree, "bore.service", "etc/systemd/system"); // only another name for it
        Directory.CreateDirectory(Path.Combine(tree.Root, "srv/folder")); // a link to a folder starts nothing
        File.CreateSymbolicLink(
            Path.Combine(tree.Root, "etc/systemd/system/multi-user.target.wants/rathole.service"),
            Path.Combine(tree.Root, "srv/folder")
        );
        tree.Add("etc/systemd/system/frpc.service"); // installed, and not set to start
        Assert.Empty((await OnDisk(tree, "cloudflared.service loaded failed failed x\n")).TunnelUnits);
    }

    // Secrets.

    /// <summary>A tunnel often has its token on its command line or in a variable. We read neither, so it can be nowhere.</summary>
    [Fact]
    public async Task ATokenIsNowhere()
    {
        const string token = Canary.Plain;
        var answers = UnixSocketServer.DockerFixtures();
        var app = JsonNode.Parse(answers["/containers/aaa111/json"])!;
        app["Path"] = "cloudflared";
        app["Args"] = new JsonArray("tunnel", "run", "--token", token);
        app["Config"]!["Image"] = "cloudflare/cloudflared:1";
        app["Config"]!["Cmd"] = new JsonArray("tunnel", "run", "--token", token, "--authtoken=" + token);
        app["Config"]!["Entrypoint"] = new JsonArray("sh", "-c", "cloudflared tunnel run --token " + token);
        app["Config"]!["Env"] = new JsonArray("TUNNEL_TOKEN=" + token, "NGROK_AUTHTOKEN=" + token, token);
        answers["/containers/aaa111/json"] = app.ToJsonString();
        var pods = JsonNode.Parse(Fixture.Text("kube/pods.json"))!;
        var container = pods["items"]![0]!["spec"]!["containers"]![0]!;
        container["image"] = "ngrok/ngrok:3";
        container["command"] = new JsonArray("ngrok", "http", "80", "--authtoken", token);
        container["args"] = new JsonArray("--authtoken=" + token);
        container["env"] = JsonNode.Parse($$"""[{"name":"NGROK_AUTHTOKEN","value":"{{token}}"}]""");

        await using var docker = await UnixSocketServer.Start(answers);
        using var tree = CheckupTests.FullTree();
        tree.Add(
            "usr/lib/systemd/system/tailscaled.service",
            "[Service]\nExecStart=/usr/sbin/tailscaled --authkey " + token
        );
        Enable(tree, "tailscaled.service");
        tree.Add(
            "etc/systemd/system/cloudflared.service",
            "[Service]\nExecStart=/usr/bin/cloudflared tunnel run --token " + token
        );
        tree.Add("etc/cloudflared/config.yml", "token: " + token);
        var runner = Running("cloudflared").With("kubectl.pods", FakeRunner.Result(RunOutcome.Ok, pods.ToJsonString()));
        using var r = await CheckupTests.Run(runner, tree, docker.SocketPath);

        string File(string name) => r.Files.Single(f => Path.GetFileName(f) == name);
        var questions = JudgePrompt.Build(
            System.IO.File.ReadAllBytes(File("findings.json")),
            new HostProfile("seen", "seen", "seen", 3, 3, 2, 1, 1)
        );
        Assert.NotEmpty(questions);
        Assert.All(["observations.json", "findings.json", "reach.json", "note.md", "trail.jsonl"], name =>
            Assert.NotNull(File(name))
        );
        Canary.AssertNone([
            r.Note,
            r.Errors,
            .. questions.Select(q => q.Text),
            .. r.Files.Select(System.IO.File.ReadAllText),
        ]);
        // And yet all three are seen.
        Assert.All(["Cloudflare Tunnel (cloudflared)", "ngrok", "Tailscale"], t =>
            Assert.Contains($"- {t}: ", Part(r.Note, Blind))
        );
    }

    /// <summary>The trail of the real runner holds what we asked, not what came back.</summary>
    [Fact]
    public async Task TheTrailHoldsNoAnswer()
    {
        using var tree = new TempTree();
        var answer = tree.Add(
            "answer",
            $"cloudflared tunnel run --token {Canary.Plain}\nTUNNEL_TOKEN={Canary.Plain}\n"
        );
        using var trail = new MemoryStream();
        var result = await new Runner(
            trail,
            new RunConfig(null),
            new Dictionary<CommandId, string[]> { [new("ss.tcp")] = ["cat", answer] },
            TimeSpan.FromSeconds(20)
        ).RunAsync(new CommandId("ss.tcp"), TestContext.Current.CancellationToken);
        Assert.Contains(Canary.Plain, System.Text.Encoding.UTF8.GetString(result.Stdout.Span));
        var text = System.Text.Encoding.UTF8.GetString(trail.ToArray());
        Assert.Contains("ss.tcp", text);
        Canary.AssertNone(text);
    }
}
