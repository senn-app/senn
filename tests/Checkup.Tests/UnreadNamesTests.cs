using System.Text;
using Checkup.Probes;
using Checkup.Records;
using Checkup.Rules;
using Checkup.Run;
using Checkup.Tests.Support;
using static Checkup.Tests.ComesAndGoesTests;
using static Checkup.Tests.SamePortTests;

namespace Checkup.Tests;

/// <summary>
/// A program chooses its name, and ss before 7.4 writes it as it is. A name that we cannot read is not "no program", and
/// what somebody else than root opened is not the kernel's. The lines of ss are those that it wrote for such programs.
/// </summary>
public class UnreadNamesTests
{
    private const string Unread = "a program with a name that we cannot read",
        Every = "on every network of this server",
        Rarely = "Programs rarely have such a name, so find out what it is",
        Hides = "A program that hides from us looks the same";

    private const uint Root = 0,
        Networkd = 998,
        Eve = 1000,
        WithoutName = 61234;

    private static string Flat(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>A small server. Who looks is root on it, or an account that sees only its own programs.</summary>
    private static TempTree Server(bool root, params (string Proto, int Port, uint Account)[] opened)
    {
        var tree = new TempTree().AddServersRoot(
            rights: root ? "000001ffffffffff" : "0000000000000000",
            first: root ? "pid:[4026531836]" : null
        );
        tree.Add("proc/sys/net/ipv4/ip_local_port_range", "32768\t60999\n");
        tree.Add(
            "etc/passwd",
            "root:x:0:0::/root:/bin/sh\nsystemd-network:x:998:998::/:/usr/sbin/nologin\neve:x:1000:1000::/home/eve:/bin/sh\n"
        );
        foreach (var proto in new[] { "tcp", "udp" })
        {
            var lines = opened
                .Where(o => o.Proto == proto)
                .Select(o =>
                    $" 0: 00000000:{o.Port:X4} 00000000:0000 {(proto == "tcp" ? "0A" : "07")} 0:0 00:0 0 {o.Account} 0 1 1\n"
                );
            tree.Add($"proc/net/{proto}", "sl local rem st\n" + string.Concat(lines));
        }

        return tree;
    }

    private static void AddDevice(TempTree tree, string name, string kind)
    {
        tree.Add($"sys/class/net/{name}/uevent", $"DEVTYPE={kind}\nINTERFACE={name}\n");
        tree.Add($"sys/class/net/{name}/flags", "0x91\n");
    }

    private static async Task<Observation> Look(TempTree tree, string tcp = "", string udp = "") =>
        await new HostListeners(() => new Dictionary<string, string>()).RunAsync(
            new ProbeEnv(
                new FakeRunner([])
                    // Nobody asks about port 22, and an ss that names nothing at all is no answer.
                    .With("ss.tcp", FakeRunner.Result(RunOutcome.Ok, Tcp(22, "sshd") + tcp))
                    .With("ss.udp", FakeRunner.Result(RunOutcome.Ok, udp)),
                new FixedClock(),
                tree.Root,
                "/nonexistent.sock",
                null
            ),
            TestContext.Current.CancellationToken
        );

    private static string Line(string state, int port, string programs) =>
        $"{state} 0      5      0.0.0.0:{port} 0.0.0.0:* {(programs == "" ? "" : $"users:({programs})")}        \n";

    private static string Program(string name, int pid = 33) => $"(\"{name}\",pid={pid},fd=3)";

    private static string Tcp(int port, params string[] names) =>
        Line("LISTEN", port, string.Join(',', names.Select((n, i) => Program(n, 33 + i))));

    private static string Udp(int port, params string[] names) =>
        Line("UNCONN", port, string.Join(',', names.Select((n, i) => Program(n, 33 + i))));

    private static Listeners Of(Observation seen) => Assert.IsType<Listeners>(seen.Data);

    private static Listener On(Observation seen, int port) => Assert.Single(Of(seen).Items, l => l.Port == port);

    private static int Lines(Observation seen) =>
        seen.Gaps.Where(g => g.What == "some listeners").Sum(g => g.Lines ?? 0);

    // ---- a name counts when all of it fits ----

    /// <summary>Names that do not fit, one with a real beginning among them. With how many lines stay that are no port.</summary>
    public static TheoryData<string, int> Names =>
        new()
        {
            { "a\"b", 0 },
            { "", 0 }, // what ss makes of ")x"
            { "sshd\",pid=1", 0 },
            { "\"\nA 0 0 *:6379 ", 1 },
            { "\nLISTEN 0 0 :1 ", 1 },
            { "\nLISTEN 0 0 *:1", 1 },
            { "\nLISTEN 0 *:1 ", 1 },
            { "x\",pid=1,fd=2", 0 },
            { "\",(\"a", 0 },
            { "\t", 0 },
            { " ", 0 },
            { "\u200b", 0 },
            { "sixteen signs ab", 0 },
        };

    [Theory, MemberData(nameof(Names))]
    public async Task ANameThatDoesNotFitIsNeverNoProgram(string name, int others)
    {
        foreach (var root in new[] { true, false })
        {
            foreach (var port in new[] { 44444, 2049, 5432 })
            {
                using var tree = Server(root, ("tcp", port, Eve));
                using var server = new SeenServer();
                var seen = await Look(tree, Tcp(port, name));
                Assert.Equal((Unread, 0), (On(seen, port).Process, On(seen, port).Pid));
                // No line that eve wrote is a port.
                Assert.Equal([22, port], Of(seen).Items.Select(l => l.Port));
                Assert.Equal(others, Lines(seen));
                Assert.False(Of(seen).OwnersVisible);

                var visit = await server.Visit([seen]);
                var its = Assert.Single(visit.Records, r => r.Resources[0].Type == "listener");
                Assert.Equal(
                    $"A program with a name that we cannot read listens on port {port} (tcp) {Every}. The account eve opened it. {Rarely}",
                    its.FindingInfo.Title
                );
                Assert.Equal(port == 5432 ? 4 : 3, its.SeverityId);
                Assert.Contains(its.FindingInfo.Title, Flat(Part(visit, Yours)));
                Assert.NotNull(its.Unmapped.Ours.Proposal);
                Assert.Equal((Unread, "yes"), (Facts(its)["process"], Facts(its)["name_not_read"]));
                Assert.DoesNotContain("held_by_kernel", Facts(its).Keys);
                Assert.DoesNotContain("no_program", Facts(its).Keys);
                Assert.DoesNotContain("kernel", visit.Note, StringComparison.OrdinalIgnoreCase);
                Assert.Contains($"port {port} (tcp): {Unread}", Flat(Part(visit, "What can reach what")));
            }
        }
    }

    [Theory]
    [InlineData("a")]
    [InlineData("fifteen signs 1")]
    [InlineData("a b")]
    [InlineData("x)y(")]
    [InlineData("kworker/0:1")]
    [InlineData("a,b=c")]
    [InlineData("caféééé")]
    public async Task ANameThatFitsIsReadAsItIs(string name)
    {
        using var tree = Server(true, ("tcp", 44444, Eve));
        var seen = await Look(tree, Tcp(44444, name) + Tcp(44445, name, "other"));
        Assert.Equal((name, 33), (On(seen, 44444).Process, On(seen, 44444).Pid));
        Assert.Equal((name, 33), (On(seen, 44445).Process, On(seen, 44445).Pid));
        Assert.True(Of(seen).OwnersVisible);
        Assert.Empty(seen.Gaps);
    }

    /// <summary>The number is the usual one of WireGuard. That does not make a program harmless whose name we cannot read.</summary>
    [Fact]
    public async Task AKnownNumberDoesNotMakeItHarmless()
    {
        using var tree = Server(true, ("udp", 51820, Eve));
        using var server = new SeenServer();
        var its = Assert.Single((await server.Visit([await Look(tree, udp: Udp(51820, "a\"b"))])).Records);
        Assert.StartsWith("A program with a name that we cannot read listens on port 51820", its.FindingInfo.Title);
        Assert.Equal(3, its.SeverityId);
        Assert.NotNull(its.Unmapped.Ours.Proposal);
    }

    /// <summary>Linux counts bytes: eight signs of two bytes are one too many.</summary>
    [Fact]
    public async Task ANameIsAsLongAsItsBytes()
    {
        using var tree = Server(true);
        var seen = await Look(tree, Tcp(44444, new string('é', 7)) + Tcp(44445, new string('é', 8)));
        Assert.Equal((new string('é', 7), Unread), (On(seen, 44444).Process, On(seen, 44445).Process));
    }

    /// <summary>It is one socket, so whoever is first in the line does not stand for the others.</summary>
    [Theory]
    [InlineData("plain", "a\"b")]
    [InlineData("a\"b", "plain")]
    [InlineData("plain", "")]
    [InlineData("plain", "\nx")]
    public async Task OneSuchNameAmongSeveralIsEnough(string first, string second)
    {
        using var tree = Server(true, ("tcp", 44444, Eve));
        Assert.Equal(Unread, On(await Look(tree, Tcp(44444, first, second)), 44444).Process);
    }

    /// <summary>What comes after the names does not fit either.</summary>
    [Theory]
    [InlineData("(\"a\",pid=1,fd=2)", true)]
    [InlineData("(\"a\",pid=1,fd=2),", false)]
    [InlineData("(\"a\",pid=1,fd=2))", false)]
    [InlineData("(\"a\",pid=1,fd=2) x", false)]
    [InlineData("(\"a\",pid=1)", false)]
    [InlineData("(\"a\",1,2)", false)]
    [InlineData("(\"a\",pid=x,fd=2)", false)]
    public async Task AllOfTheLineCounts(string programs, bool isRead)
    {
        using var tree = Server(true);
        Assert.Equal(isRead ? "a" : Unread, On(await Look(tree, Line("LISTEN", 44444, programs)), 44444).Process);
    }

    // ---- only what ss calls a port is one ----

    /// <summary>
    /// Two programs of one socket have 15 bytes each, with ss's own signs between them. Those must not become a part of a
    /// line that fits: not as a number, not as the name of an interface, and not as an address.
    /// </summary>
    [Theory]
    [InlineData("\nLISTEN 0 0 *%", ":6379 ")]
    [InlineData("\nLISTEN 0 0 *%", ":6379 *:* ")]
    [InlineData("\nLISTEN 0 ", " *:6379 x ")]
    [InlineData("\nLISTEN ", " 0 *:6379 x ")]
    [InlineData("\nLISTEN 0 0 ", ":6379 ")]
    [InlineData("\nUNCONN 0 0 *:1", " x")]
    public async Task TwoNamesTogetherMakeNoPort(string first, string second)
    {
        using var tree = Server(true, ("tcp", 44444, Eve), ("udp", 44445, Eve));
        var seen = await Look(tree, Tcp(44444, first, second), Udp(44445, first, second));
        Assert.Equal([22, 44444, 44445], Of(seen).Items.Select(l => l.Port));
        Assert.Equal(2, Lines(seen));
    }

    [Theory]
    [InlineData("LISTEN 0 0 :1 x", false)]
    [InlineData("LISTEN 0 0 []:1 x", false)]
    [InlineData("LISTEN 0 0 %lo:1 x", false)]
    [InlineData("LISTEN 0 0 *:1", false)]
    [InlineData("LISTEN 0 0 *:65536 x", false)]
    [InlineData("ESTAB 0 0 *:1 *:*", false)]
    [InlineData("listen 0 0 *:1 *:*", false)]
    [InlineData(" LISTEN 0 0 *:1 *:*", false)]
    [InlineData("LISTENS 0 0 *:1 *:*", false)]
    [InlineData("LISTEN 0 0 *:1 *:*", true)]
    [InlineData("UNCONN 0 0 *:1 *:*", true)]
    [InlineData("LISTEN 0 0 [fe80::1]%eth0:1 [::]:*", true)]
    public async Task OnlyALineOfAPortIsOne(string line, bool isPort)
    {
        using var tree = Server(true);
        var seen = await Look(tree, line + "\n");
        Assert.Equal(isPort ? 2 : 1, Of(seen).Items.Count);
        Assert.Equal(isPort ? 0 : 1, Lines(seen));
    }

    // ---- who opened it ----

    /// <summary>Root's file server, and a number that nobody chose. Without the account all stays as it was.</summary>
    [Theory]
    [InlineData(2049, Root, null)]
    [InlineData(2049, null, null)]
    [InlineData(2049, Eve, "eve")]
    [InlineData(2049, Networkd, "systemd-network")]
    [InlineData(2049, WithoutName, "with the number 61234")]
    [InlineData(45123, Root, null)]
    [InlineData(45123, null, null)]
    [InlineData(45123, Eve, "eve")]
    [InlineData(45123, Networkd, "systemd-network")]
    [InlineData(45123, WithoutName, "with the number 61234")]
    public async Task WhatAnotherAccountOpenedIsNotTheKernels(int port, uint? account, string? name)
    {
        using var tree = Server(true, [.. account is { } a ? [("tcp", port, a)] : Array.Empty<(string, int, uint)>()]);
        using var server = new SeenServer();
        var visit = await server.Visit([await Look(tree, Tcp(port))]);
        var its = Assert.Single(visit.Records);
        Assert.Equal(
            name is not null
                    ? $"We found no program that holds port {port} (tcp) {Every}. {Hides}. The account {name} opened it"
                : port == 2049 ? $"The kernel's file server (NFS) probably holds port 2049 (tcp) {Every}"
                : $"We found no program that holds port {port} (tcp) {Every}, so it is probably the kernel's",
            its.FindingInfo.Title
        );
        Assert.Equal(3, its.SeverityId);
        Assert.Contains(its.FindingInfo.Title, Flat(Part(visit, Yours)));
        Assert.Equal(name is null, Facts(its).ContainsKey("held_by_kernel"));
        Assert.Equal("yes", Facts(its)["no_program"]);
        // There is no program whose address somebody could change.
        Assert.Null(its.Unmapped.Ours.Proposal);
        Assert.Equal("n/a", its.Unmapped.Ours.Undo.Possible);
        Assert.Equal(name is not null, its.FindingInfo.Desc.Contains("probably not the kernel's"));
    }

    /// <summary>systemd-networkd brings devices up under an account of its own. So does root. Nobody else's port is a device's.</summary>
    [Theory]
    [InlineData(Root, true)]
    [InlineData(Networkd, true)]
    [InlineData(null, true)]
    [InlineData(Eve, false)]
    [InlineData(WithoutName, false)]
    public async Task ADeviceHasThePortThatRootOrNetworkdOpened(uint? account, bool isDevices)
    {
        foreach (
            var (device, kind, port) in new[]
            {
                ("wg0", "wireguard", 45123),
                ("wg0", "wireguard", 51820),
                ("flannel.1", "vxlan", 8472),
            }
        )
        {
            foreach (var root in new[] { true, false })
            {
                using var tree = Server(
                    root,
                    [.. account is { } a ? [("udp", port, a)] : Array.Empty<(string, int, uint)>()]
                );
                AddDevice(tree, device, kind);
                using var server = new SeenServer();
                var visit = await server.Visit([await Look(tree, udp: Udp(port))]);
                var its = Assert.Single(visit.Records);
                Assert.Equal(isDevices, its.FindingInfo.Title.Contains(device));
                // Whoever reads the record must not close what the note calls the kernel's, and cannot move what has no program.
                Assert.Null(its.Unmapped.Ours.Proposal);
                Assert.Equal("n/a", its.Unmapped.Ours.Undo.Possible);
                Assert.Equal(root && isDevices, Facts(its).ContainsKey("held_by_kernel"));
                Assert.Equal(root && !isDevices, its.FindingInfo.Title.Contains($"{Hides}. The account "));
                if (root && !isDevices)
                {
                    Assert.DoesNotContain("leave port", its.Remediation!.Desc);
                    Assert.Equal(3, its.SeverityId);
                }
            }
        }
    }

    /// <summary>Two accounts share a port of UDP. When neither is root, the port is not the kernel's, whatever else speaks for that.</summary>
    [Theory]
    [InlineData(Eve, WithoutName, "eve and number 61234")]
    [InlineData(WithoutName, Eve, "eve and number 61234")]
    [InlineData(Networkd, Eve, "systemd-network and eve")]
    [InlineData(Root, Eve, null)]
    public async Task WhatTwoAccountsShareIsNotTheKernels(uint one, uint other, string? names)
    {
        foreach (var hasDevice in new[] { false, true })
        {
            using var tree = Server(true, ("udp", 45123, one), ("udp", 45123, other));
            if (hasDevice)
            {
                AddDevice(tree, "wg0", "wireguard");
            }

            using var server = new SeenServer();
            var its = Assert.Single((await server.Visit([await Look(tree, udp: Udp(45123))])).Records);
            Assert.Equal(names is null, Facts(its).ContainsKey("held_by_kernel"));
            Assert.Equal(names is null, its.FindingInfo.Title.Contains("probably the kernel's"));
            if (names is not null)
            {
                Assert.EndsWith($"{Hides}. Two accounts opened it: {names}", its.FindingInfo.Title);
            }
        }
    }

    /// <summary>Eve's port is not one more that may be the device's, so the true one keeps its name.</summary>
    [Fact]
    public async Task APortOfEveDoesNotStandInForTheDevice()
    {
        using var tree = Server(true, ("udp", 45123, Eve), ("udp", 45124, Networkd));
        AddDevice(tree, "wg0", "wireguard");
        using var server = new SeenServer();
        var visit = await server.Visit([await Look(tree, udp: Udp(45123) + Udp(45124))]);
        Assert.Contains("The account eve opened it", Assert.Single(Open(visit, "45123")).FindingInfo.Title);
        Assert.Contains(
            "probably the kernel's, perhaps for its WireGuard device wg0",
            Assert.Single(Open(visit, "45124")).FindingInfo.Title
        );
    }

    /// <summary>Docker's network between servers, and a port that clusters use: the number alone is no reason when eve opened it.</summary>
    [Theory]
    [InlineData(Root)]
    [InlineData(Eve)]
    public async Task ANumberOfASwarmOrAClusterIsNoReason(uint account)
    {
        using var tree = Server(true, ("tcp", 2377, Root), ("tcp", 10250, account), ("udp", 4789, account));
        using var server = new SeenServer();
        var visit = await server.Visit([
            await Look(tree, Tcp(2377, "dockerd") + Tcp(10250), Udp(4789)),
            .. Build.Kube(Build.Workload(Build.Healthy)),
        ]);
        foreach (var port in new[] { "10250", "4789" })
        {
            var title = Assert.Single(Open(visit, port)).FindingInfo.Title;
            Assert.Equal(account == Eve, title.EndsWith($"{Hides}. The account eve opened it"));
        }

        // The title is the same for both. What it means and what to do are not.
        var clusters = Assert.Single(Open(visit, "10250"));
        Assert.Null(clusters.Unmapped.Ours.Proposal);
        Assert.Equal(
            account == Root,
            clusters.FindingInfo.Desc.StartsWith("This port is one that clusters usually use")
        );
        Assert.Equal(account == Eve, clusters.FindingInfo.Desc.Contains("it was not root who opened it"));

        Assert.Equal(account == Root, Assert.Single(Open(visit, "4789")).FindingInfo.Title.Contains("Docker Swarm"));
    }

    /// <summary>A container has processes of its own, and a list of accounts that is not the server's. So 998 can be systemd-networkd.</summary>
    [Fact]
    public async Task InAContainerANumberAloneSaysNothingAgainstADevice()
    {
        using var tree = new TempTree().AddServersRoot(pid: "pid:[4026532558]", first: null);
        tree.Add("etc/passwd", "root:x:0:0::/root:/bin/sh\nmia:x:998:998::/home/mia:/bin/sh\n");
        tree.Add("proc/net/udp", $"sl local rem st\n 0: 00000000:{45123:X4} 00000000:0000 07 0:0 00:0 0 998 0 1 1\n");
        AddDevice(tree, "wg0", "wireguard");
        using var server = new SeenServer();
        var title = Assert.Single((await server.Visit([await Look(tree, udp: Udp(45123))])).Records).FindingInfo.Title;
        Assert.Contains("Perhaps it is the kernel, for its WireGuard device wg0", title);
        Assert.DoesNotContain("mia", title);
    }

    /// <summary>In a container the list of accounts is another one. The number is that of the server all the same.</summary>
    [Fact]
    public async Task TheNameIsFromTheListOfTheServer()
    {
        using var tree = Server(true, ("tcp", 45123, Eve));
        tree.Add("proc/1/root/etc/passwd", "root:x:0:0::/root:/bin/sh\nmia:x:1000:1000::/home/mia:/bin/sh\n");
        using var server = new SeenServer();
        Assert.Contains(
            "The account mia opened it",
            Assert.Single((await server.Visit([await Look(tree, Tcp(45123))])).Records).FindingInfo.Title
        );
    }

    /// <summary>A list without a line that we can read tells no names. So 998 can be systemd-networkd, and we say nothing against it.</summary>
    [Theory]
    [InlineData("shut")]
    [InlineData("empty")]
    [InlineData("too large")]
    [InlineData("a folder")]
    [InlineData("nothing that fits")]
    public async Task AListThatWeCannotReadSaysNothingAgainstADevice(string how)
    {
        if (how == "shut")
        {
            TempTree.NotAsRoot();
        }

        foreach (var port in new[] { 45123, 51820 })
        {
            using var tree = Server(true, ("udp", port, Networkd));
            AddDevice(tree, "wg0", "wireguard");
            var list = Path.Combine(tree.Root, "etc/passwd");
            switch (how)
            {
                case "shut":
                    File.SetUnixFileMode(list, UnixFileMode.None);
                    break;
                case "a folder":
                    File.Delete(list);
                    Directory.CreateDirectory(list);
                    break;
                default:
                    File.WriteAllText(
                        list,
                        how == "empty" ? ""
                            : how == "too large" ? new string('x', 5 << 20)
                            : "systemd-network\n"
                    );
                    break;
            }

            var seen = await Look(tree, udp: Udp(port));
            Assert.False(Of(seen).NamesAccounts);
            using var server = new SeenServer();
            var its = Assert.Single((await server.Visit([seen])).Records);
            Assert.Contains("WireGuard device wg0", its.FindingInfo.Title);
            Assert.DoesNotContain("998", its.FindingInfo.Title);
            Assert.Equal(port == 51820 ? 2 : 3, its.SeverityId);
            Assert.Null(its.Unmapped.Ours.Proposal);
        }
    }

    // ---- whose fault it is that we do not know ----

    /// <summary>Root may see every program. That one has a name with a line break in it takes no right away.</summary>
    [Theory]
    [InlineData(true, "a\"b", "ngrok")]
    [InlineData(true, "\nx", "ngrok")]
    [InlineData(true, "a\"b", "node")]
    [InlineData(true, "\nx", "node")]
    [InlineData(false, "a\"b", "ngrok")]
    [InlineData(false, "\nx", "node")]
    public async Task OnlyWhoHasNotTheRightIsToldSo(bool root, string name, string other)
    {
        using var tree = Server(root, ("tcp", 7001, Eve));
        using var server = new SeenServer();
        static string Local(string line) => line.Replace("0.0.0.0:7", "127.0.0.1:7");
        var visit = await server.Visit([
            await Look(tree, Local(Tcp(7001, name)) + Local(Tcp(7002, other)) + Local(Tcp(7003))),
        ]);
        var reach = Part(visit, "What can reach what");
        const string none = "without the right to see every program";
        Assert.Equal(!root, reach.Contains(none));
        Assert.Equal(root, reach.Contains("There is a program whose name we could not read, and it may be one."));
        Assert.Equal(other == "ngrok", reach.Contains("Another tunnel that somebody started"));
        // Port 7003 alone has no program. For the one at 7001 the table says what we know.
        Assert.Contains(
            root ? "Ports for which we found no program: 1." : "Ports whose program we could not see: 1.",
            reach
        );
        Assert.Contains($"port 7001 (tcp) on 127.0.0.1: {Unread}", Flat(reach));
        Assert.DoesNotContain("no program that holds port 7001", Flat(visit.Note));
    }

    // ---- several in one line of the note ----

    [Fact]
    public async Task SeveralOfThemKeepWhatWeKnow()
    {
        using var tree = Server(
            true,
            ("tcp", 44441, Eve),
            ("tcp", 44442, Eve),
            ("tcp", 44443, Eve),
            ("tcp", 44444, Eve)
        );
        using var server = new SeenServer();
        var yours = Flat(
            Part(
                await server.Visit([await Look(tree, Tcp(44441, "a\"b") + Tcp(44442, "\"") + Tcp(44443) + Tcp(44444))]),
                Yours
            )
        );
        Assert.Contains("Programs with a name that we cannot read listen on 2 ports", yours);
        Assert.Contains("Programs rarely have such a name, so find out what they are.", yours);
        Assert.Contains("We found no program that holds 2 ports", yours);
        Assert.Contains($"{Hides}. It was not root who opened them.", yours);
    }

    /// <summary>Under IPv4 a program that we can name, and under IPv6 one that we cannot.</summary>
    [Fact]
    public async Task BesideAProgramWithANameItIsNotLost()
    {
        using var tree = Server(true);
        using var server = new SeenServer();
        var visit = await server.Visit([
            await Look(tree, Tcp(44444, "node") + "LISTEN 0 5 [::]:44444 [::]:* users:((\"a\"b\",pid=5,fd=3))\n"),
        ]);
        Assert.Equal(
            $"node and {Unread} listen on port 44444 (tcp) {Every}. {Rarely}",
            Assert.Single(visit.Records).FindingInfo.Title
        );
    }

    // ---- the way in, beside a name that we cannot read ----

    private const string IfYouSignIn =
            "Many firewalls close everything that no rule allows, so allow SSH and your websites first. If this is how you sign in, leave it open, ",
        MoveIt = "let the program listen on 127.0.0.1 or on the private network only.";

    /// <summary>The first name has the port under IPv4, and the second one under IPv6.</summary>
    private static async Task<FindingRecord> Alone(
        bool root,
        uint account,
        string proto,
        int port,
        params string[] names
    )
    {
        using var tree = Server(root, (proto, port, account));
        using var server = new SeenServer();
        string[] first = [.. names.Take(1)],
            second = [.. names.Skip(1)];
        string Lines(Func<int, string[], string> of) =>
            of(port, first) + (second.Length > 0 ? of(port, second).Replace("0.0.0.0:", "[::]:") : "");
        var seen = proto == "tcp" ? await Look(tree, Lines(Tcp)) : await Look(tree, udp: Lines(Udp));
        return Assert.Single((await server.Visit([seen])).Records);
    }

    /// <summary>A number that we know makes a port harmless when we can read the name, or when root opened one without a program.</summary>
    [Theory]
    [InlineData(Root, true, "tailscaled")]
    [InlineData(Root, true)]
    [InlineData(Root, false, "a\"b")]
    [InlineData(Eve, false, "a\"b")]
    [InlineData(Eve, false, "tailscaled", "a\"b")]
    [InlineData(Eve, false)]
    public async Task AKnownNumberCountsOnlyWithANameOrWithRoot(uint account, bool isHarmless, params string[] names)
    {
        var its = await Alone(true, account, "udp", 41641, names);
        Assert.Equal(isHarmless || names.Length == 0, its.Unmapped.Ours.Proposal is null);
        Assert.Equal(
            isHarmless,
            !its.FindingInfo.Title.Contains("The account ")
                && !its.FindingInfo.Title.Contains(Unread, StringComparison.OrdinalIgnoreCase)
        );
    }

    /// <summary>Whoever else is there, and whoever opened it: closing it could shut its owner out.</summary>
    [Theory]
    [InlineData(2222, "sshd")]
    [InlineData(2222, "sshd", "a\"b")]
    [InlineData(2222, "a\"b", "sshd")]
    [InlineData(5432, "sshd", "a\"b")]
    [InlineData(2222, "systemd")]
    public async Task TheWayInStaysOpenBesideANameThatWeCannotRead(int port, params string[] names)
    {
        foreach (var account in new[] { Root, Eve })
        {
            var its = await Alone(true, account, "tcp", port, names);
            Assert.Null(its.Unmapped.Ours.Proposal);
            Assert.Equal("n/a", its.Unmapped.Ours.Undo.Possible);
            Assert.StartsWith(IfYouSignIn, its.Remediation!.Desc);
            Assert.Equal(names.Length > 1, its.FindingInfo.Title.Contains(Unread, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>What only looks like the name of the way in is not it, and it is not "no program" either.</summary>
    [Theory]
    [InlineData("a\"b")]
    [InlineData("sshd\",pid=1")]
    [InlineData("systemd\",pid=1")]
    [InlineData("systemd\",pid=1,fd=2")]
    [InlineData("")]
    [InlineData("systemd", "a\"b")]
    public async Task ANameThatWeCannotReadIsNoWayIn(params string[] names)
    {
        foreach (var root in new[] { true, false })
        {
            var its = await Alone(root, Eve, "tcp", 2222, names);
            Assert.Contains(Unread, its.FindingInfo.Title, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("sshd", its.FindingInfo.Title);
            Assert.Equal(names.Length > 1, its.FindingInfo.Title.Contains("systemd"));
            Assert.DoesNotContain("no_program", Facts(its).Keys);
            Assert.NotNull(its.Unmapped.Ours.Proposal);
            Assert.DoesNotContain("how you sign in", its.Remediation!.Desc);
            Assert.EndsWith(MoveIt, its.Remediation.Desc);
        }
    }

    /// <summary>A normal account sees no name, whoever opened the port. So it is told about its way in each time.</summary>
    [Theory]
    [InlineData(Root)]
    [InlineData(Eve)]
    [InlineData(WithoutName)]
    public async Task WhoSeesNoNameIsWarnedOfTheirWayIn(uint account)
    {
        const string One =
                "If a program holds it that nobody outside needs, and it is not how you sign in, let it listen on 127.0.0.1 or on the private network only.",
            Several =
                "If a program holds one that nobody outside needs, and that one is not how you sign in, let it listen on 127.0.0.1 or on the private network only.";
        var its = await Alone(false, account, "tcp", 2222);
        Assert.StartsWith("We cannot see what holds port 2222", its.FindingInfo.Title);
        Assert.Contains(One, its.Remediation!.Desc);

        using var tree = Server(false, ("tcp", 2222, account), ("tcp", 2223, account));
        using var server = new SeenServer();
        Assert.Contains(Several, Flat(Part(await server.Visit([await Look(tree, Tcp(2222) + Tcp(2223))]), Yours)));
    }

    // ---- from one visit to the next ----

    /// <summary>A yes was for something else: a program with a name, or what looked like none.</summary>
    [Theory]
    [InlineData("tcp", 44444, "node")]
    [InlineData("tcp", 44444, "")]
    [InlineData("tcp", 2049, "")]
    [InlineData("udp", 44444, "node")]
    [InlineData("udp", 44444, "")]
    public async Task AYesForAnotherOneDoesNotCount(string proto, int port, string then)
    {
        using var tree = Server(true, (proto, port, Eve));
        using var server = new SeenServer();
        async Task<Observation> With(params string[] names) =>
            proto == "tcp" ? await Look(tree, Tcp(port, names)) : await Look(tree, udp: Udp(port, names));
        var first = Assert.Single((await server.Visit([await (then == "" ? With() : With(then))])).Records);
        await server.Answer(first, "intended", "mine");
        for (var i = 0; i < 2; i++)
        {
            var visit = await server.Visit([await With("a\"b")]);
            var its = Assert.Single(Open(visit, $"{port}"));
            Assert.NotEqual(FindingRecord.Answered, its.StatusId);
            Assert.Contains($"port {port} ({proto})", Flat(Part(visit, Yours)));
        }
    }

    /// <summary>A yes for the one without a readable name holds as long as it is one, and no longer.</summary>
    [Fact]
    public async Task AYesForItCountsForItAlone()
    {
        using var tree = Server(true, ("tcp", 44444, Eve));
        using var hers = Server(false, ("tcp", 44444, Eve));
        using var server = new SeenServer();
        var said = await server.Answer(
            Assert.Single((await server.Visit([await Look(tree, Tcp(44444, "a\"b"))])).Records),
            "intended"
        );
        Assert.Contains("a program listens there whose name we can read, or none", Flat(said));
        Assert.Equal(
            FindingRecord.Answered,
            Assert.Single((await server.Visit([await Look(tree, Tcp(44444, "a\"b"))])).Records).StatusId
        );
        // Another account sees no name. What an earlier visit saw still counts.
        var blind = await server.Visit([await Look(hers, Tcp(44444))]);
        Assert.Equal(FindingRecord.Answered, Assert.Single(blind.Records).StatusId);
        Assert.Contains("we saw a program without a readable name there. This time we could not", Flat(blind.Note));
        var named = await server.Visit([await Look(tree, Tcp(44444, "node"))]);
        Assert.NotEqual(FindingRecord.Answered, Assert.Single(named.Records).StatusId);
        Assert.Contains(Unread, Flat(Part(named, Yours)));
    }

    /// <summary>Two programs whose names we cannot read may be two. So one yes is not for both, also where the system picks the numbers.</summary>
    [Fact]
    public async Task TwoOfThemAreTwoFindings()
    {
        using var tree = Server(true, ("udp", 45123, Eve), ("udp", 45124, Eve));
        using var server = new SeenServer();
        var visit = await server.Visit([await Look(tree, udp: Udp(45123, "a\"b") + Udp(45124, "c\"d"))]);
        Assert.Equal(["udp/0.0.0.0/45123", "udp/0.0.0.0/45124"], visit.Records.Select(r => r.Resources[0].Uid).Order());
    }

    /// <summary>A record that an older version wrote calls the same port the kernel's. It goes on, and says what we know now.</summary>
    [Theory]
    [InlineData("tcp", 2049)]
    [InlineData("tcp", 45123)]
    [InlineData("udp", 45123)]
    public async Task ARecordOfBeforeStillLoads(string proto, int port)
    {
        using var server = new SeenServer();
        // As it was then: the account stood there, and nobody looked at it. Without it the record says the same.
        using var then = Server(true);
        using var tree = Server(true, (proto, port, Eve));
        async Task<Visit> At(TempTree t) =>
            await server.Visit([proto == "tcp" ? await Look(t, Tcp(port)) : await Look(t, udp: Udp(port))]);
        var old = Assert.Single((await At(then)).Records);
        Assert.Contains("held_by_kernel", Facts(old).Keys);
        var now = Assert.Single((await At(tree)).Records);
        Assert.Equal((old.FindingInfo.Uid, FindingRecord.StillThere), (now.FindingInfo.Uid, now.StatusId));
        Assert.EndsWith("The account eve opened it", now.FindingInfo.Title);
    }
}
