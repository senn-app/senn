using Checkup.Probes;
using Checkup.Reach;
using Checkup.Records;
using Checkup.Rules;
using Checkup.Run;
using Checkup.Tests.Support;
using static Checkup.Tests.ComesAndGoesTests;
using static Checkup.Tests.SamePortTests;

namespace Checkup.Tests;

/// <summary>When we may say "the kernel", when a port raises no question, and what one yes covers.</summary>
public class WhoHoldsItTests
{
    private const string Map = "What can reach what",
        ServersOwn = "pid:[4026531836]",
        FirstUser = "user:[4026531837]",
        AllRights = "000001ffffffffff";

    /// <summary>The files by which we know that no program can hide from us.</summary>
    private static TempTree Server(
        string pid = ServersOwn,
        string user = FirstUser,
        string rights = AllRights,
        string? first = ServersOwn,
        string range = "32768\t60999\n"
    )
    {
        var tree = new TempTree();
        tree.Add("proc/sys/net/ipv4/ip_local_port_range", range);
        return tree.AddServersRoot(pid, user, rights, first);
    }

    private static async Task<Observation> Look(string root, string tcp = "", string udp = "") =>
        await new HostListeners().RunAsync(
            new ProbeEnv(
                new FakeRunner([])
                    .With("ss.tcp", FakeRunner.Result(RunOutcome.Ok, tcp))
                    .With("ss.udp", FakeRunner.Result(RunOutcome.Ok, udp)),
                new FixedClock(),
                root,
                "/nonexistent.sock",
                null
            ),
            TestContext.Current.CancellationToken
        );

    private static Listeners Of(Observation seen) => Assert.IsType<Listeners>(seen.Data);

    // ---- who may say "the kernel" ----

    /// <summary>The probe as the program builds it, and the files of a server on which root looks.</summary>
    [Fact]
    public async Task RootOnTheServerItselfSeesEveryProgram()
    {
        using var tree = Server();
        var seen = Of(await Look(tree.Root, "LISTEN 0 64 0.0.0.0:2049 0.0.0.0:*\n"));
        Assert.True(seen.SeesEveryProgram);
        // So a port without a program hides nobody from us.
        Assert.True(seen.OwnersVisible);
    }

    public static TheoryData<string> LessThanRoot =>
        [
            "a user",
            "a container",
            "no right to look",
            "no right to list",
            "rights in a corner",
            "a fence",
            "no files",
            "a borrowed /proc",
        ];

    private static TempTree With(string less) =>
        less switch
        {
            "a user" => Server(rights: "0000000000000000", first: null),
            "a container" => Server(pid: "pid:[4026532841]", first: "pid:[4026532841]"),
            // What Docker gives root in a container that shares the processes of the server.
            "no right to look" => Server(rights: "00000000a80425fb"),
            "no right to list" => Server(rights: "0000000000080000"),
            "rights in a corner" => Server(user: "user:[4026532840]"),
            "a fence" => Server(first: null),
            // A container into which somebody put the files of the server.
            "a borrowed /proc" => Server(pid: "pid:[4026532841]"),
            _ => new TempTree(),
        };

    [Theory, MemberData(nameof(LessThanRoot))]
    public async Task WhoSeesLessThanEveryProgramNeverSaysTheKernel(string less)
    {
        using var tree = With(less);
        using var server = new SeenServer();
        var ss = await Look(
            tree.Root,
            "LISTEN 0 64 0.0.0.0:5432 0.0.0.0:*\nLISTEN 0 64 127.0.0.1:3000 0.0.0.0:*\n",
            "UNCONN 0 0 0.0.0.0:45123 0.0.0.0:*\n"
        );
        Assert.False(Of(ss).SeesEveryProgram);
        Assert.False(Of(ss).OwnersVisible);
        var visit = await server.Visit([ss], NoDocker);
        // Only the advice names it, as what root may find out.
        Assert.All(visit.Records, r =>
            Assert.DoesNotContain("kernel", r.FindingInfo.Title, StringComparison.OrdinalIgnoreCase)
        );
        Assert.DoesNotContain("The kernel", visit.Note);
        Assert.Contains("We cannot see what holds port 5432 (tcp)", visit.Note);
        Assert.Contains("Ports whose program we could not see: 3.", visit.Note);
        Assert.Contains(visit.Reach.Caveats, c => c.StartsWith(ReachBuilder.NoProgram, StringComparison.Ordinal));
        Assert.Contains("We run here without the right to see every program.", Part(visit, Map));
        Assert.Contains("We cannot see which program", await server.Answer(Its(visit, "R-REACH-01"), "intended"));
    }

    // ---- the program by which its owner signs in ----

    private static FindingRecord[] OnPorts(params (int Port, string Process)[] ports) =>
        [
            .. Checker
                .Run(
                    [
                        Build.Seen(
                            "host.listeners",
                            new Listeners(
                                [.. ports.Select(p => new Listener("tcp", "0.0.0.0", p.Port, "", p.Process, 1))],
                                true
                            )
                        ),
                    ],
                    Build.Now
                )
                .Found,
        ];

    /// <summary>Whoever signs in over a port and closes it as we say must not stand outside.</summary>
    [Theory]
    [InlineData(2222, "R-REACH-02", 3, "sshd")]
    [InlineData(2222, "R-REACH-02", 3, "sshd", "systemd")]
    [InlineData(2222, "R-REACH-02", 3, "sshd", "other")]
    [InlineData(2222, "R-REACH-02", 3, "systemd")] // after a restart it waits there for the first one who signs in
    [InlineData(9000, "R-REACH-01", 4, "sshd")]
    [InlineData(6443, "R-REACH-01", 4, "sshd")]
    public void NobodyIsToldToMoveTheirOwnWayIn(int port, string rule, int severity, params string[] programs)
    {
        var record = Assert.Single(OnPorts([.. programs.Select(p => (port, p))]));
        Assert.Equal((rule, severity), (record.FindingInfo.Analytic.Uid, record.SeverityId));
        Assert.Null(record.Unmapped.Ours.Proposal);
        Assert.Equal("n/a", record.Unmapped.Ours.Undo.Possible);
        Assert.Equal(
            "Many firewalls close everything that no rule allows, so allow SSH and your websites first. If this is how you sign in, leave it open, or let a firewall let in only the addresses you sign in from. If it is not, find out who started it.",
            record.Remediation!.Desc
        );
        Schema.AssertValid(record);
    }

    [Fact]
    public void BesideAnotherPortTheWayInIsNamedFirst()
    {
        var advices = RuleTable.Advices([
            .. OnPorts((9100, "node_exporter"), (2222, "sshd")).Select(r => r.Remediation!.Desc),
        ]);
        Assert.Equal(
            [
                "Many firewalls close everything that no rule allows, so allow SSH and your websites first.",
                "If one of these ports is how you sign in, leave that one open, or let a firewall let in only the addresses you sign in from. If sshd or systemd holds one and you do not sign in there, find out who started it.",
                "If nobody outside needs one, let its program listen on 127.0.0.1 or on the private network only.",
            ],
            advices
        );
    }

    /// <summary>On a port with a job of its own systemd waits for that job, and "leave it open" would be wrong.</summary>
    [Theory]
    [InlineData(2375)]
    [InlineData(5432)]
    public void SystemdOnAPortWithAnotherJobIsNoWayIn(int port)
    {
        var record = Assert.Single(OnPorts((port, "systemd")));
        Assert.NotNull(record.Unmapped.Ours.Proposal);
        Assert.StartsWith("If it should not be open to everybody, let the program listen", record.Remediation!.Desc);
    }

    /// <summary>A normal account does not see that it is sshd. So the advice has to be right for that too.</summary>
    [Fact]
    public async Task WhoDoesNotSeeTheProgramIsWarnedOfTheirWayIn()
    {
        using var server = new SeenServer();
        var yours = Flat(await server.Visit(Seen(false, [], Tcp("", 2222)), Build.Docker()), Yours);
        Assert.Contains("and it is not how you sign in, let it listen on 127.0.0.1", yours);
        yours = Flat(await server.Visit(Seen(false, [], Tcp("", 2222), Tcp("", 9100)), Build.Docker()), Yours);
        Assert.Contains("and that one is not how you sign in, let it listen on 127.0.0.1", yours);
    }

    /// <summary>Another program with a name like it is moved as before.</summary>
    [Fact]
    public void OnlySshdIsTheWayIn() =>
        Assert.NotNull(Assert.Single(OnPorts((2222, "sshd-exporter"))).Unmapped.Ours.Proposal);

    // ---- what neither a program nor the kernel says of itself ----

    private const string EveryNetwork = "on every network of this server";

    private static Device[] Devices(string names) =>
        [
            .. names
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(n => new Device(n, n.StartsWith("wg", StringComparison.Ordinal) ? "wireguard" : "vxlan")),
        ];

    /// <summary>We cannot see every program and saw none. So we call it neither a program nor the kernel's.</summary>
    [Theory]
    [InlineData("udp", 43495, "", "port 43495 (udp)", "")]
    [InlineData("udp", 43495, "wg0", "port 43495 (udp)", ". Perhaps it is the kernel, for its WireGuard device wg0")]
    [InlineData(
        "udp",
        43495,
        "wg0 wg1",
        "port 43495 (udp)",
        ". Perhaps it is the kernel, for its WireGuard device wg0 or wg1"
    )]
    [InlineData(
        "udp",
        51820,
        "wg0 wg1",
        "port 51820 (udp, usually WireGuard)",
        ". Perhaps it is the kernel, for its WireGuard device wg0 or wg1. If you use WireGuard, leave it as it is"
    )]
    [InlineData(
        "udp",
        4789,
        "vxlan0 wg0",
        "port 4789 (udp)",
        ". On a server with the network device vxlan0, that is usually the port of that device"
    )]
    // Another program is known for this number, and WireGuard has no TCP port.
    [InlineData(
        "udp",
        41641,
        "wg0",
        "port 41641 (udp, usually Tailscale)",
        ". If you use Tailscale, leave it as it is"
    )]
    [InlineData("tcp", 5432, "wg0", "port 5432 (tcp)", "")]
    public async Task APortWeKnowNothingMoreOfIsCalledJustThat(
        string proto,
        int port,
        string devices,
        string name,
        string more
    )
    {
        using var server = new SeenServer();
        var visit = await server.Visit(
            Seen(false, Devices(devices), new Listener(proto, "0.0.0.0", port, "", "", 0)),
            Build.Docker()
        );
        var record = Assert.Single(visit.Records);
        Assert.Equal($"We cannot see what holds {name} {EveryNetwork}{more}", record.FindingInfo.Title);
        Assert.StartsWith(
            "We cannot see what holds this port. It can be a program, or the kernel itself.",
            record.FindingInfo.Desc
        );
        // We do not offer to change the settings of a program that may not be there.
        Assert.Null(record.Unmapped.Ours.Proposal);
        Assert.DoesNotContain("A program listens", visit.Note);
        // A TCP port is mostly a program's.
        Assert.Equal(
            proto == "tcp",
            Part(visit, Yours)
                .Contains("If a program holds it that nobody outside needs, and it is not how you sign in")
        );
    }

    private const string Safe =
            " at your provider. One on the server itself can also cut off what runs on it: a cluster, containers or a VPN.",
        Look1 =
            "To see what holds it, run the check-up as root on the server itself, without --data: each account keeps its own records. Many firewalls close everything that no rule allows, so allow SSH and your websites first. If nobody outside needs it, close it in a firewall"
            + Safe,
        Look2 =
            "To see what holds them, run the check-up as root on the server itself, without --data: each account keeps its own records. If a program holds one that nobody outside needs, and that one is not how you sign in, let it listen on 127.0.0.1 or on the private network only. Many firewalls close everything that no rule allows, so allow SSH and your websites first. If nobody outside needs one of these ports, close it in a firewall"
            + Safe;

    /// <summary>What a person reads, wherever a line ends.</summary>
    private static string Flat(Visit visit, string part) =>
        string.Join(' ', Part(visit, part).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    [Fact]
    public async Task TheAdviceForOneIsOneThatAPersonCanFollow()
    {
        using var server = new SeenServer();
        Assert.Contains(Look1, Flat(await server.Visit(Seen(false, [Wg], Udp("", 43495)), Build.Docker()), Yours));
        // Docker goes past a firewall of the server, so where the port may be one of Docker's that is said too.
        Assert.Contains(
            Look1.Replace(
                " Many firewalls",
                " If a program holds it that nobody outside needs, and it is not how you sign in, let it listen on 127.0.0.1 or on the private network only. Many firewalls"
            ) + " If Docker published this port, publish it on 127.0.0.1 instead.",
            Flat(await server.Visit(Seen(false, [], Tcp("", 5432)), NoDocker), Yours)
        );
    }

    /// <summary>WireGuard uses UDP only.</summary>
    [Fact]
    public async Task ALineOfTcpPortsDoesNotSpeakOfWireGuard()
    {
        using var server = new SeenServer();
        var visit = await server.Visit(Seen(false, [Wg], Tcp("", 3000), Tcp("", 8000)), Build.Docker());
        Assert.Contains("It can be programs or the kernel itself. We cannot see whether", Flat(visit, Yours));
        Assert.DoesNotContain("WireGuard", Part(visit, Yours));
    }

    [Fact]
    public async Task SeveralOfThemAreNotCalledProgramsEither()
    {
        using var server = new SeenServer();
        var yours = Flat(
            await server.Visit(
                Seen(false, [Wg], Udp("", 4790), Udp("", 45001), Tcp("", 5432), Tcp("", 6379), Tcp("app", 8000)),
                Build.Docker()
            ),
            Yours
        );
        Assert.Contains("We cannot see what holds 2 ports that databases and admin tools use, on addresses", yours);
        Assert.Contains("We cannot see what holds 2 ports, on addresses", yours);
        Assert.Contains("It can be programs or the kernel, which holds the port of WireGuard for example.", yours);
        Assert.Contains(Look2, yours);
        Assert.DoesNotContain("Programs listen", yours);
        // A program with a name keeps its sentence, and its own advice.
        Assert.Contains("app listens on port 8000 (tcp)", yours);
        Assert.Contains("let the program listen on 127.0.0.1", yours);
    }

    /// <summary>One finding with several ports, whose program this visit does not name.</summary>
    [Fact]
    public async Task SeveralPortsOfOneFindingReadAsWell()
    {
        using var server = new SeenServer();
        await server.Visit(Seen(true, [], Udp("game", 45001), Udp("game", 45002)));
        var record = Assert.Single((await server.Visit(Seen(false, [Wg], Udp("", 45001), Udp("", 45002)))).Records);
        Assert.Equal($"We cannot see what holds ports 45001 and 45002 (udp) {EveryNetwork}", record.FindingInfo.Title);
    }

    [Theory]
    [InlineData(false, "We cannot see what holds")]
    [InlineData(true, "We found no program that holds")]
    public async Task APortOfAClusterSaysAsMuch(bool root, string start)
    {
        using var server = new SeenServer();
        var visit = await server.Visit([
            .. Seen(root, [], Tcp("", 6443), Tcp("", 10250)),
            .. Build.Kube(Build.Workload(Build.Healthy)),
        ]);
        Assert.All(visit.Records.Where(r => r.Resources[0].Type == "listener"), r =>
        {
            Assert.StartsWith(start + " port ", r.FindingInfo.Title);
            Assert.Contains(start + " it.", r.FindingInfo.Desc);
        });
        Assert.Contains("We found no program behind 2 ports that clusters use", Part(visit, Yours));
    }

    /// <summary>Docker is read every other time, by root in a container. That is one question, as for everybody.</summary>
    [Fact]
    public async Task RootInAContainerAsksNoMoreThanAUser()
    {
        using var tree = With("a container");
        using var server = new SeenServer();
        var ss = await Look(tree.Root, "LISTEN 0 64 0.0.0.0:5432 0.0.0.0:*\n");
        await server.Answer(Its(await server.Visit([ss], Db()), "R-REACH-03"), "intended");
        foreach (var docker in new[] { NoDocker, Db(), NoDocker, Db() })
        {
            Assert.Equal(FindingRecord.Answered, Its(await server.Visit([ss], docker), "R-REACH-03").StatusId);
        }
    }

    [Theory]
    [InlineData("32768\t60999", 32768, 60999)]
    [InlineData("1024 65535", 1024, 65535)]
    [InlineData("0 65535", 0, 0)]
    [InlineData("1000 65535", 0, 0)]
    [InlineData("60999 32768", 0, 0)]
    [InlineData("none", 0, 0)]
    public async Task OnlyARangeThatCanBeOneIsBelieved(string text, int first, int last)
    {
        using var tree = Server(range: text);
        Assert.Equal(
            first == 0 ? null : new PortRange(first, last),
            Of(await Look(tree.Root, "LISTEN 0 64 0.0.0.0:22 0.0.0.0:*\n")).HandedOut
        );
    }

    private static readonly Device Wg = new("wg0", "wireguard");

    /// <summary>Where nothing speaks for a part of the kernel, that no program holds it is all we know.</summary>
    [Theory]
    [InlineData(
        "tcp",
        9999,
        false,
        "We found no program that holds port 9999 (tcp) on every network of this server. A program that hides from us looks the same"
    )]
    [InlineData(
        "tcp",
        5432,
        false,
        "We found no program that holds port 5432 (tcp) on every network of this server. A program that hides from us looks the same"
    )]
    [InlineData("tcp", 2049, false, "The kernel's file server (NFS) probably holds port 2049 (tcp) on every network")]
    [InlineData(
        "udp",
        1111,
        true,
        "We found no program that holds port 1111 (udp) on every network of this server, so it is probably the kernel's, perhaps for its WireGuard device wg0"
    )]
    [InlineData(
        "udp",
        51820,
        true,
        "The kernel's WireGuard device wg0 probably holds port 51820 (udp, usually WireGuard) on"
    )]
    public async Task TheKernelIsNamedAsFarAsWeKnow(string proto, int port, bool wireGuard, string title)
    {
        using var server = new SeenServer();
        var visit = await server.Visit(
            Seen(true, wireGuard ? [Wg] : [], new Listener(proto, "0.0.0.0", port, "", "", 0))
        );
        Assert.StartsWith(title, Assert.Single(visit.Records).FindingInfo.Title);
        Assert.Equal(port == 5432, visit.Note.Contains("admin tools"));
        Assert.DoesNotContain("We run here without", visit.Note);
        // Nobody hides from us, so that is no gap.
        Assert.Contains("Ports for which we found no program: 1.", Part(visit, Map));
        Assert.DoesNotContain(visit.Reach.Caveats, c => c.StartsWith(ReachBuilder.NoProgram, StringComparison.Ordinal));
    }

    [Fact]
    public async Task PortsOfDatabasesAreNotCalledTheKernels()
    {
        using var server = new SeenServer();
        var yours = Part(await server.Visit(SsAsRoot(Tcp("", 5432), Tcp("", 6379))), Yours);
        Assert.Contains("We found no program that holds 2 ports that databases and admin tools use", yours);
        Assert.DoesNotContain("probably", yours);
    }

    [Fact]
    public async Task TheDevicesOfAKernelAreNamedByTheirKind()
    {
        async Task<string> Title(Device[] devices, int port)
        {
            using var server = new SeenServer();
            return Assert.Single((await server.Visit(Seen(true, devices, Udp("", port)))).Records).FindingInfo.Title;
        }

        // With two of them we cannot tell which one has the usual port.
        Assert.Contains(
            "perhaps for its WireGuard device wg0 or wg1",
            await Title([Wg, new("wg1", "wireguard")], 51820)
        );
        Assert.StartsWith(
            "The cluster's network between its servers (vxlan.calico)",
            await Title([new("vxlan.calico", "vxlan")], 4789)
        );
        Assert.StartsWith(
            "The cluster's network between its servers (cilium_vxlan)",
            await Title([new("cilium_vxlan", "vxlan"), new("vxlan0", "vxlan")], 8472)
        );
    }

    /// <summary>WireGuard without a number of its own has another one after each start. The device stays.</summary>
    [Fact]
    public async Task ANewNumberOfWireGuardIsNoNews()
    {
        using var server = new SeenServer();
        var first = Assert.Single((await server.Visit(Seen(true, [Wg], Udp("", 45123)))).Records);
        Assert.Equal(
            "We found no program that holds port 45123 (udp) on every network of this server, so it is probably the kernel's, perhaps for its WireGuard device wg0. The number is one of those that the system hands out, so it can change",
            first.FindingInfo.Title
        );
        await server.Answer(first, "intended");
        foreach (var port in new[] { 45999, 50001 })
        {
            var visit = await server.Visit(Seen(true, [Wg], Udp("", port)));
            Assert.Equal(FindingRecord.Answered, Assert.Single(visit.Records).StatusId);
            Assert.Contains(Counts(visit, 0, 0), Part(visit, Since));
        }

        // A user does not see that it is the kernel's, and it is the same port.
        var blind = await server.Visit(Seen(false, [Wg], Udp("", 50001)));
        Assert.Equal(FindingRecord.Answered, Assert.Single(blind.Records).StatusId);
        // Without the device nothing says that two numbers are one thing.
        var other = await server.Visit(SsAsRoot(Udp("", 50002)));
        Assert.Equal(FindingRecord.New, Assert.Single(Open(other, "50002")).StatusId);
    }

    /// <summary>He answered as somebody who sees no names. That root knows more is no reason to ask.</summary>
    [Fact]
    public async Task AYesForTheNumberIsOneForTheKernel()
    {
        using var server = new SeenServer();
        await server.Answer(Assert.Single((await server.Visit(Ss(Udp("", 45123)))).Records), "intended");
        foreach (var root in new[] { true, false, true })
        {
            var visit = await server.Visit(Seen(root, [Wg], Udp("", 45123)));
            Assert.Equal(FindingRecord.Answered, Assert.Single(visit.Records).StatusId);
        }

        // Another number than the one he saw is not the one he answered.
        using var second = new SeenServer();
        await second.Answer(Assert.Single((await second.Visit(Ss(Udp("", 45123)))).Records), "intended");
        var other = await second.Visit(Seen(true, [Wg], Udp("", 50002)));
        Assert.Equal(FindingRecord.New, Assert.Single(Open(other, "50002")).StatusId);
    }

    // ---- which port raises no question ----

    [Theory]
    [InlineData("cloudflared")]
    [InlineData("ngrok")]
    public async Task TheWayOutOfATunnelIsWrittenDownAndNotAsked(string program)
    {
        using var server = new SeenServer();
        FindingRecord? first = null;
        foreach (var port in new[] { 44640, 39004 })
        {
            var visit = await server.Visit(SsAsRoot(Udp(program, port)));
            var its = Assert.Single(visit.Records);
            first ??= its;
            Assert.Equal((first.FindingInfo.Uid, 2), (its.FindingInfo.Uid, its.SeverityId));
            // With its number and its name, so that a person can notice a false one.
            Assert.Contains($"{program} listens on port {port} (udp)", Part(visit, All));
            Assert.Contains($"port {port} (udp)", Part(visit, Map));
            Assert.Contains(visit.Reach.Nodes, n => n.Name.EndsWith($":{port}", StringComparison.Ordinal));
            Assert.DoesNotContain($"{port}", Part(visit, Yours));
            Assert.Contains("is its own connection out", Part(visit, Blind));
        }
    }

    /// <summary>Such a number has a meaning of its own, whoever holds it.</summary>
    [Theory]
    [InlineData(41641)]
    [InlineData(51820)]
    public async Task ATunnelOnAPortOfAnotherServiceIsNotCalledItsWayOut(int port)
    {
        using var server = new SeenServer();
        var visit = await server.Visit(SsAsRoot(Udp("cloudflared", port)));
        Assert.DoesNotContain("own connection out", visit.Note);
        Assert.DoesNotContain("only calls out", Assert.Single(visit.Records).FindingInfo.Desc);
    }

    /// <summary>Two programs with one number, under IPv4 and IPv6. The one we do not know is asked about.</summary>
    [Fact]
    public async Task AnotherProgramBesideATunnelIsAsked()
    {
        using var server = new SeenServer();
        var its = Assert.Single(
            // Both have a name, so neither is the kernel's.
            (await server.Visit(Seen(true, [Wg], Udp("cloudflared", 45123), Udp("player", 45123, "::")))).Records
        );
        Assert.Equal((3, "udp/0.0.0.0/45123"), (its.SeverityId, its.Resources[0].Uid));
        Assert.StartsWith("cloudflared and player listen on port 45123 (udp)", its.FindingInfo.Title);
    }

    /// <summary>These can wait for others, so the number may be a door.</summary>
    [Theory]
    [InlineData("chisel")]
    [InlineData("rathole")]
    [InlineData("frpc")]
    [InlineData("bore")]
    [InlineData("zrok")]
    [InlineData("tailscaled")]
    public async Task ATunnelThatCanWaitForOthersIsAsked(string program)
    {
        using var server = new SeenServer();
        var visit = await server.Visit(SsAsRoot(Udp(program, 40000)));
        Assert.Equal(3, Assert.Single(visit.Records).SeverityId);
        Assert.Contains("40000", Part(visit, Yours));
        Assert.DoesNotContain("own connection out", visit.Note);
    }

    /// <summary>Where the system hands out low numbers too, a number says nothing about who chose it.</summary>
    [Theory]
    [InlineData("0 65535", 53)]
    [InlineData("0 65535", 45123)]
    [InlineData("1024 65535", 5053)]
    [InlineData("1024 65535", 32767)]
    public async Task ALowNumberOfATunnelIsAsked(string range, int port)
    {
        using var tree = Server(range: range);
        using var server = new SeenServer();
        var visit = await server.Visit([
            await Look(tree.Root, udp: $"UNCONN 0 0 0.0.0.0:{port} 0.0.0.0:* users:((\"cloudflared\",pid=7,fd=3))\n"),
        ]);
        Assert.Equal(3, Assert.Single(visit.Records).SeverityId);
        Assert.Contains($"{port}", Part(visit, Yours));
        Assert.DoesNotContain("own connection out", visit.Note);
    }

    /// <summary>A user sees the port, and then root sees whose it is. The port is not gone, and is asked until he answers for the program.</summary>
    [Fact]
    public async Task ATunnelsPortThatHadNoNameIsNotGone()
    {
        using var server = new SeenServer();
        var first = await server.Visit(Ss(Udp("", 44640)));
        var old = Assert.Single(first.Records);
        await server.Answer(old, "intended");
        foreach (var root in new[] { true, false, true, false })
        {
            var visit = await server.Visit(root ? SsAsRoot(Udp("cloudflared", 44640)) : Ss(Udp("", 44640)));
            Assert.Contains("gone: 0", Part(visit, Since));
            Assert.Contains("44640", Part(visit, Yours));
            Assert.Contains(
                root ? "cloudflared listens on port 44640" : "We cannot see what holds port 44640",
                visit.Note
            );
        }
    }

    // ---- what one yes covers ----

    [Fact]
    public async Task MorePortsThanAtTheAnswerAskAgainOnce()
    {
        using var server = new SeenServer();
        var record = Assert.Single((await server.Visit(SsAsRoot(Udp("python3", 40001)))).Records);
        Assert.Contains("it holds more such ports than now", await server.Answer(record, "intended", "my game"));
        // Another number, and still one.
        var visit = await server.Visit(SsAsRoot(Udp("python3", 41000)));
        Assert.Equal(FindingRecord.Answered, Assert.Single(visit.Records).StatusId);
        Assert.Contains("When you answered, it was port 40001 (udp). Your answer still holds.", Part(visit, Told));

        var two = SsAsRoot(Udp("python3", 41000), Udp("python3", 50002));
        visit = await server.Visit(two);
        var its = Assert.Single(visit.Records);
        Assert.Equal(record.FindingInfo.Uid, its.FindingInfo.Uid);
        Assert.False(its.Unmapped.Ours.Answer!.Holds);
        var yours = Part(visit, Yours);
        Assert.Contains("because \"my game\"", yours);
        Assert.Contains("Then: port 40001. Now: ports 41000 and 50002.", yours);

        await server.Answer(its, "intended");
        visit = await server.Visit(two);
        Assert.Equal(FindingRecord.Answered, Assert.Single(visit.Records).StatusId);
        Assert.DoesNotContain("When you answered, it was", visit.Note);
        // Fewer are no reason to ask, and neither is that the second one is back.
        foreach (var seen in new[] { SsAsRoot(Udp("python3", 41000)), two })
        {
            Assert.Equal(FindingRecord.Answered, Assert.Single((await server.Visit(seen)).Records).StatusId);
        }
    }

    /// <summary>An answer that an older version kept under the number was for one port.</summary>
    [Fact]
    public async Task AnOlderAnswerCoversOnePort()
    {
        using var server = new SeenServer();
        Observation[] older =
        [
            Build.Seen("host.listeners", new Listeners([Udp("python3", 40001)], true) { HasPublicIPv4 = true }),
        ];
        await server.Answer(Assert.Single((await server.Visit(older)).Records), "intended");
        var visit = await server.Visit(SsAsRoot(Udp("python3", 40001), Udp("python3", 50002)));
        Assert.False(Assert.Single(visit.Records).Unmapped.Ours.Answer!.Holds);
    }

    [Fact]
    public async Task ThatThereAreMoreIsNewsForTheWeek()
    {
        using var server = new SeenServer();
        var then = await server.Visit(SsAsRoot(Udp("python3", 40001)));
        var now = await server.Visit(SsAsRoot(Udp("python3", 41000), Udp("python3", 50002)));
        Assert.Contains("Then: port 40001. Now: ports 41000 and 50002.", Weekly(now, then));
        Assert.DoesNotContain("Then: port", Weekly(await server.Visit(SsAsRoot(Udp("python3", 42000))), then));
    }

    [Fact]
    public async Task OnlyAProgramWithPickedPortsCanHoldMoreOfThem()
    {
        using var server = new SeenServer();
        var record = Assert.Single((await server.Visit(Ss(Tcp("player", 9999)))).Records);
        Assert.DoesNotContain("more such ports", await server.Answer(record, "intended"));
    }

    // ---- a tunnel that nobody can see ----

    private const string Heading = "**Only from this server**",
        ForUser =
            "\nA tunnel that somebody started could pass on what is listed here. We run here without the right to see every program.\n",
        ForRoot =
            "\nA tunnel that holds no port of its own could pass on what is listed here. We do not look for one yet.\n";

    [Fact]
    public async Task TheDoubtAboutATunnelStandsUnderTheHeading()
    {
        using var server = new SeenServer();
        var local = Tcp("", 3000, "127.0.0.1");
        var named = Tcp("node", 3000, "127.0.0.1");
        foreach (
            var (seen, line) in new[]
            {
                (Ss(local), ForUser),
                (Ss(local, Tcp("", 3001, "127.0.0.1")), ForUser),
                (SsAsRoot(local), ForRoot),
                (SsAsRoot(named), ForRoot),
                // That his own programs have names does not mean that he sees all of them.
                (Ss(named), ForUser),
            }
        )
        {
            var reach = Part(await server.Visit(seen), Map);
            Assert.Contains(Heading, reach);
            Assert.Contains(line, reach);
            Assert.DoesNotContain(line == ForUser ? ForRoot : ForUser, reach);
        }
    }

    /// <summary>A line of ss that we could not read may be the program of a tunnel, also for root.</summary>
    [Fact]
    public async Task RootThatCouldNotReadAllOfItDoesNotSayThatItDid()
    {
        using var tree = Server();
        using var server = new SeenServer();
        var ss = await Look(tree.Root, "LISTEN 0 64 127.0.0.1:3000 0.0.0.0:*\nnothing we know\n");
        Assert.NotEmpty(ss.Gaps);
        var reach = Part(await server.Visit([ss]), Map);
        // Nor that a right is missing: it is there.
        Assert.DoesNotContain("without the right", reach);
        Assert.DoesNotContain(ForRoot, reach);
        Assert.Contains(
            "\nA tunnel that somebody started could pass on what is listed here. We could not read everything about what listens.\n",
            reach
        );
        Assert.Contains("Ports for which we found no program: 1.", reach);
    }

    [Fact]
    public async Task TheDoubtIsSaidOnceAndOnlyWhereItCounts()
    {
        using var server = new SeenServer();
        // No port of this server only, no line about it.
        Assert.DoesNotContain("A tunnel that", (await server.Visit(Ss(Tcp("")))).Note);
        // The other doubts keep the heading.
        var docker = Part(await server.Visit(Ss(Tcp("", 3000, "127.0.0.1")), NoDocker), Map);
        Assert.Contains("**Only from this server, unless a container that we did not see passes it on**", docker);
        Assert.Contains(ForUser, docker);
    }

    /// <summary>That we name one tunnel says nothing about another. One line, however many we name.</summary>
    [Theory]
    [InlineData(false, "ngrok")]
    [InlineData(true, "ngrok")]
    [InlineData(false, "ngrok", "frpc")]
    [InlineData(true, "ngrok", "frpc")]
    public async Task ATunnelThatWeNameLeavesTheDoubtAboutAnother(bool root, params string[] tunnels)
    {
        const string user =
                "\nAnother tunnel that somebody started could pass these on too. We run here without the right to see every program.\n",
            all =
                "\nAnother tunnel, one that holds no port of its own, could pass these on too. We do not look for one yet.\n";
        using var server = new SeenServer();
        Listener[] ports =
        [
            Tcp("node", 3000, "127.0.0.1"),
            .. tunnels.Select((name, i) => Tcp(name, 4040 + i, "127.0.0.1")),
        ];
        var reach = Part(await server.Visit(root ? SsAsRoot(ports) : Ss(ports)), Map);
        Assert.Contains("**Only from this server, unless ", reach);
        Assert.Contains(root ? all : user, reach);
        Assert.Equal(2, reach.Split("nother tunnel").Length);
        Assert.DoesNotContain("A tunnel that", reach);
    }

    // ---- a name that looks like a secret ----

    [Fact]
    public async Task ANameThatLooksLikeASecretStandsNowhere()
    {
        const string name = "token=hunter2a";
        using var server = new SeenServer();
        var visit = await server.Visit(SsAsRoot(Udp(name, 45123)));
        var record = Assert.Single(visit.Records);
        Assert.Equal("udp/0.0.0.0/45123", record.Resources[0].Uid);
        await server.Answer(record, "intended");
        visit = await server.Visit(SsAsRoot(Udp(name, 45124)));
        Assert.Contains("gone: 1", Part(visit, Since));
        Assert.DoesNotContain("hunter2a", visit.Note);
        Assert.All(visit.Records, r => Assert.DoesNotContain("hunter2a", r.Resources[0].Uid));
        foreach (var file in Directory.EnumerateFiles(server.Data, "*", SearchOption.AllDirectories))
        {
            Assert.DoesNotContain("hunter2a", await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken));
        }
    }
}
