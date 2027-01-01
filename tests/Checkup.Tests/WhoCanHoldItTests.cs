using System.Text.RegularExpressions;
using Checkup.Probes;
using Checkup.Records;
using Checkup.Run;
using Checkup.Tests.Support;
using static Checkup.Tests.ComesAndGoesTests;
using static Checkup.Tests.SamePortTests;

namespace Checkup.Tests;

/// <summary>What we say of a port on which we saw no program: who can have it, and what a person may do about it.</summary>
public class WhoCanHoldItTests
{
    private static readonly Device Wg = new("wg0", "wireguard"),
        Wg1 = new("wg1", "wireguard"),
        Flannel = new("flannel.1", "vxlan");

    private const string OneOf = "One of these may be the port of the kernel's WireGuard device wg0: ";

    private static string Flat(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static async Task<Visit> Look(bool root, Device[] devices, params Listener[] items)
    {
        using var server = new SeenServer();
        return await server.Visit(Seen(root, devices, items), Build.Docker());
    }

    // ---- advice that breaks nothing ----

    /// <summary>Who does not see the cluster closes its ports all the same.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task ThePortsOfAClusterKeepTheirWordsAndTheirWarning(bool root, bool withKubeconfig)
    {
        foreach (var ports in new int[][] { [6443], [10250], [6443, 10250], [5432, 6443, 10250] })
        {
            using var server = new SeenServer();
            var visit = await server.Visit([
                .. Seen(root, [], [.. ports.Select(p => Tcp("", p))]),
                .. withKubeconfig ? Build.Kube(Build.Workload(Build.Healthy)) : Build.Docker(),
            ]);
            var yours = Flat(Part(visit, Yours));
            if (ports.Contains(6443))
            {
                Assert.Contains("port 6443 (tcp, usually a cluster's own API)", yours);
            }

            if (ports.Contains(10250))
            {
                Assert.Contains("port 10250 (tcp, usually the part of a cluster that runs on each server)", yours);
            }

            Assert.Contains("on the server itself can cut", yours);
            Assert.Contains("through the server's own address", yours);
        }
    }

    /// <summary>Every advice that names a firewall says that one on the server can cut off what runs there, or is for a port that only other servers use.</summary>
    [Fact]
    public async Task NoAdviceForAFirewallComesWithoutItsWarning()
    {
        foreach (var root in new[] { true, false })
        {
            foreach (var devices in new Device[][] { [], [Wg], [Wg, Wg1], [Flannel], [new("vx0", "vxlan"), Wg] })
            {
                foreach (
                    var (proto, port) in new[]
                    {
                        ("tcp", 2377),
                        ("tcp", 7946),
                        ("udp", 7946),
                        ("tcp", 2379),
                        ("tcp", 5432),
                        ("tcp", 6443),
                        ("tcp", 9345),
                        ("tcp", 10250),
                        ("tcp", 40000),
                        ("tcp", 2049),
                        ("udp", 4789),
                        ("udp", 8472),
                        ("udp", 41641),
                        ("udp", 51820),
                        ("udp", 51821),
                        ("udp", 51999),
                        ("udp", 1194),
                    }
                )
                {
                    var visit = await Look(root, devices, new Listener(proto, "0.0.0.0", port, "", "", 0));
                    var its = Assert.Single(visit.Records);
                    var advice = its.Remediation!.Desc;
                    Assert.True(
                        !advice.Contains("firewall")
                            || Regex.IsMatch(advice, "on the server itself can (also )?cut")
                            || advice.StartsWith($"{AllowFirst} Only other servers of the cluster use this port.")
                            || advice.Contains("let a firewall allow only them.")
                            || advice.StartsWith($"{AllowFirst} Only other servers of the swarm use this port."),
                        $"{port} {proto}: {advice}"
                    );
                    if (its.SeverityId > 2)
                    {
                        Assert.Contains(advice, Flat(Part(visit, Yours)));
                    }
                }
            }
        }
    }

    private const string AllowFirst =
        "Many firewalls close everything that no rule allows, so allow SSH and your websites first.";

    /// <summary>
    /// A port of a cluster and another one, for who sees no names. What a cluster needs is said with more care. "Close it"
    /// beside that would be for both.
    /// </summary>
    [Fact]
    public async Task BesideAPortOfAClusterNobodyIsToldToCloseBoth()
    {
        var yours = Flat(Part(await Look(false, [], Tcp("", 16443), Tcp("", 3000)), Yours));
        Assert.Contains("We cannot see what holds 2 ports", yours);
        Assert.Contains("If a cluster runs on this server, a firewall on the server itself can cut it off", yours);
        Assert.DoesNotContain("close it in a firewall", yours);
        // Alone the other one is told so.
        yours = Flat(Part(await Look(false, [], Tcp("", 3000)), Yours));
        Assert.Contains("close it in a firewall at your provider", yours);
    }

    /// <summary>Several ports of a cluster in one line, each for somebody else.</summary>
    [Fact]
    public async Task SeveralPortsOfAClusterAreForWhomTheyAre()
    {
        var yours = Flat(
            Part(await Look(true, [], Tcp("kubelite", 16443), Tcp("kubelite", 10256), Tcp("rke2-server", 9345)), Yours)
        );
        Assert.Contains("If not everybody should reach them, let a firewall allow only you", yours);
        Assert.Contains(
            "Ports on which the servers of the cluster talk to each other are for those servers only.",
            yours
        );
        Assert.Contains("Only a load balancer in front of the cluster asks on port 10256", yours);
        Assert.DoesNotContain("Only other servers of the cluster use this port", yours);
    }

    /// <summary>A port with a job and one without, in one line. To move a program is said once.</summary>
    [Fact]
    public async Task AnAdviceForSeveralSaysNothingTwice()
    {
        using var server = new SeenServer();
        var visit = await server.Visit(SsAsRoot(Udp("nc", 41641), Tcp("node_exporter", 9100)));
        var yours = Part(visit, Yours);
        Assert.Contains("If you use Tailscale, leave port 41641 as it is.", yours);
        Assert.Equal(2, yours.Split("listen on 127.0.0.1").Length);
    }

    /// <summary>A firewall can lock somebody out of the server. Every advice that names one says so, once, in the note and in the record.</summary>
    [Fact]
    public async Task EveryAdviceForAFirewallSaysWhatToAllowFirst()
    {
        var ports = new[]
        {
            Tcp("", 2377),
            Tcp("dockerd", 2377),
            Udp("dockerd", 7946),
            Tcp("", 2379),
            Tcp("k3s-server", 2379),
            Tcp("etcd", 2380),
            Tcp("", 5432),
            Tcp("", 6443),
            Tcp("k3s-server", 6443),
            Tcp("haproxy", 6443),
            Tcp("", 9345),
            Tcp("rke2-server", 9345),
            Tcp("kubelet", 10250),
            Tcp("kubelite", 16443),
            Tcp("", 10256),
            Tcp("kube-proxy", 10256),
            Tcp("", 40000),
            Tcp("", 2049),
            Udp("", 68),
            Udp("", 4789),
            Udp("", 8472),
            Udp("", 41641),
            Udp("", 51820),
            Udp("", 51999),
            Udp("", 1194),
        };
        var named = 0;
        foreach (var root in new[] { true, false })
        {
            foreach (var devices in new Device[][] { [], [Wg], [Flannel] })
            {
                foreach (var port in ports)
                {
                    var visit = await Look(root, devices, port);
                    var advice = Assert.Single(visit.Records).Remediation!.Desc;
                    Assert.Equal(advice.Contains("a firewall") ? 2 : 1, advice.Split(AllowFirst).Length);
                    Assert.True(
                        !advice.Contains("a firewall")
                            || advice.IndexOf(AllowFirst, StringComparison.Ordinal)
                                < advice.IndexOf("a firewall", StringComparison.Ordinal),
                        advice
                    );
                    Assert.DoesNotContain("best", advice);
                    Assert.DoesNotContain("the safe place", advice);
                    named += advice.Contains(AllowFirst) ? 1 : 0;
                    if (Assert.Single(visit.Records).SeverityId > 2)
                    {
                        Assert.Contains(advice, Flat(Part(visit, Yours)));
                    }
                }

                // Several in one line say it once.
                var yours = Flat(Part(await Look(root, devices, Tcp("", 9999), Tcp("", 9998), Tcp("", 9997)), Yours));
                Assert.Equal(2, yours.Split(AllowFirst).Length);
                Assert.DoesNotContain("in a firewall", yours.Split(AllowFirst)[0]);
            }
        }

        Assert.True(named > 60, $"{named}");
    }

    /// <summary>A program that we do not know, on a port whose job we know. The advice begins with the job.</summary>
    [Theory]
    [InlineData("tcp", "somebody", 9345, "The servers of a cluster usually talk to each other on this port.")]
    [InlineData("tcp", "etcd", 2379, "The servers of a cluster usually talk to each other on this port.")]
    [InlineData("tcp", "etcd", 2380, "The servers of a cluster usually talk to each other on this port.")]
    [InlineData("tcp", "nc", 10256, "On port 10256 a load balancer in front of a cluster usually asks")]
    [InlineData("tcp", "haproxy", 16443, "If not everybody should reach it, let a firewall allow only you, and")]
    [InlineData("tcp", "haproxy", 6443, "If not everybody should reach it, let a firewall allow only you, and")]
    [InlineData("tcp", "nc", 10250, "If not everybody should reach it, let a firewall allow only you, and")]
    [InlineData("tcp", "nc", 2377, "If Docker Swarm holds it, only the other servers of its swarm need it.")]
    [InlineData("udp", "nc", 7946, "If Docker Swarm holds it, only the other servers of its swarm need it.")]
    public async Task TheAdviceGoesByThePort(string proto, string program, int port, string starts)
    {
        foreach (var root in new[] { true, false })
        {
            var visit = await Look(root, [], new Listener(proto, "0.0.0.0", port, "", program, 0));
            var advice = Assert.Single(visit.Records).Remediation!.Desc;
            // The job stands first, behind the warning when that is needed.
            Assert.StartsWith(starts, advice.Replace(AllowFirst + " ", ""));
            Assert.Contains(
                "If this is not what you want, let the program listen on 127.0.0.1 or on the private network only.",
                advice
            );
            Assert.Equal(2, advice.Split("127.0.0.1").Length);
            Assert.Contains(advice, Flat(Part(visit, Yours)));
        }
    }

    /// <summary>
    /// A client of DHCP that listens on 127.0.0.1 gets no address, and nobody reaches the server any more. So of a port
    /// that the network itself needs nobody is told to move the program, whatever its name is.
    /// </summary>
    [Theory]
    [InlineData("wickedd-dhcp4", 68, "DHCP")]
    [InlineData("wickedd-dhcp6", 546, "DHCP")]
    [InlineData("netbird", 51820, "WireGuard")]
    [InlineData("python3", 41641, "Tailscale")]
    public async Task NobodyIsToldToMoveWhatTheNetworkNeeds(string program, int port, string name)
    {
        foreach (var root in new[] { true, false })
        {
            var visit = await Look(root, [], Udp(program, port));
            var record = Assert.Single(visit.Records);
            Assert.Equal(
                $"If you use {name}, leave port {port} as it is. If you do not use {name}, find out what the program on port {port} is.",
                record.Remediation!.Desc
            );
            // Nor do we offer to do it.
            Assert.Null(record.Unmapped.Ours.Proposal);
            Assert.DoesNotContain("127.0.0.1", Part(visit, Yours));
            // Beside a port that can be moved, that one still is.
            var yours = Flat(Part(await Look(root, [], Udp(program, port), Tcp("node_exporter", 9100)), Yours));
            Assert.Contains($"If you use {name}, leave port {port} as it is.", yours);
            Assert.Contains("listen on 127.0.0.1", yours);
        }
    }

    /// <summary>MetalLB has the number of Docker Swarm. On 127.0.0.1 its parts would not find each other.</summary>
    [Fact]
    public async Task TheLoadBalancerOfAClusterIsNoSwarm()
    {
        foreach (var root in new[] { true, false })
        {
            foreach (var port in new[] { Tcp("speaker", 7946), Udp("speaker", 7946) })
            {
                var visit = await Look(root, [], port);
                var record = Assert.Single(visit.Records);
                Assert.Contains("MetalLB", record.FindingInfo.Title);
                Assert.Equal($"{AllowFirst} {BetweenServers}", record.Remediation!.Desc);
                Assert.Null(record.Unmapped.Ours.Proposal);
                Assert.DoesNotContain("Swarm", visit.Note);
                Assert.DoesNotContain("127.0.0.1", Part(visit, Yours));
            }
        }

        // dockerd there is the swarm's, and a program without a name can be either.
        Assert.Contains(
            "Docker Swarm",
            Assert.Single((await Look(true, [], Tcp("dockerd", 7946))).Records).FindingInfo.Title
        );
        Assert.DoesNotContain("MetalLB", (await Look(false, [], Tcp("", 7946))).Note);
        // And on another port it is a program like any other.
        Assert.DoesNotContain("MetalLB", (await Look(true, [], Tcp("speaker", 7472))).Note);
    }

    private const string BetweenServers =
        "Only other servers of the cluster use this port. If there are none, let a firewall close it. If there are some, let it allow only them.";

    /// <summary>The cluster's own program on such a port: nobody is told to move it.</summary>
    [Theory]
    [InlineData("rke2-server", 9345)]
    [InlineData("k3s-server", 2379)]
    [InlineData("k3s-server", 2380)]
    [InlineData("kubelite", 16443)]
    [InlineData("kube-proxy", 10256)]
    [InlineData("k3s-server", 10256)]
    public async Task ThePartsOfAClusterAreNotToldToMove(string program, int port)
    {
        foreach (var root in new[] { true, false })
        {
            var record = Assert.Single((await Look(root, [], Tcp(program, port))).Records);
            Assert.DoesNotContain("127.0.0.1", record.Remediation!.Desc);
            Assert.Contains("cluster", record.Remediation.Desc);
            Assert.Null(record.Unmapped.Ours.Proposal);
        }
    }

    /// <summary>Docker keeps the device of a swarm in a network of its own. dockerd on the ports of a swarm is the sign.</summary>
    [Fact]
    public async Task TheNetworkOfASwarmIsTheSwarms()
    {
        foreach (var one in new[] { Tcp("dockerd", 2377), Tcp("dockerd", 7946), Udp("dockerd", 7946) })
        {
            var record = Assert.Single(Open(await Look(true, [], one, Udp("", 4789)), "4789"));
            Assert.StartsWith(
                "Docker Swarm's network between its servers probably holds port 4789",
                record.FindingInfo.Title
            );
            Assert.StartsWith($"{AllowFirst} Only other servers of the swarm use this port.", record.Remediation!.Desc);
            // No device of ours, no yes that hangs on one.
            Assert.DoesNotContain(
                "wg0",
                (await Look(true, [Wg], one, Udp("", 4789), Udp("", 51820)))
                    .Records.Single(r => r.Resources[0].Uid.EndsWith("4789"))
                    .FindingInfo.Title
            );
        }

        var all = Flat(Part(await Look(true, [], [.. Swarm("dockerd"), Udp("", 4789)]), Yours));
        Assert.Contains("Docker Swarm holds 4 ports of its own", all);
        // mia sees no dockerd, and is told what it can be.
        var user = await Look(false, [], [.. Swarm(""), Udp("", 4789)]);
        Assert.Contains("port 4789 (udp, usually Docker Swarm)", Flat(user.Note));
        Assert.DoesNotContain("probably", user.Note);
        // Without a sign of a swarm it is none.
        foreach (var other in new[] { Tcp("dockerd", 2375), Tcp("nc", 2377), Tcp("docker-proxy", 8080) })
        {
            Assert.DoesNotContain(
                "Swarm",
                Assert.Single(Open(await Look(true, [], other, Udp("", 4789)), "4789")).FindingInfo.Title
            );
        }
    }

    /// <summary>"hostip is not supported", says Docker Swarm.</summary>
    [Fact]
    public async Task APortOfAServiceIsNotSentTo127001()
    {
        const string takeOut = "Docker Swarm cannot publish a port on 127.0.0.1 alone.";
        // Its own network holds the port, and dockerd stands for it.
        var visit = await Look(true, [], [.. Swarm("dockerd"), Tcp("dockerd", 8091)]);
        var record = Assert.Single(Open(visit, "8091"));
        Assert.StartsWith(takeOut, record.Remediation!.Desc);
        Assert.Null(record.Unmapped.Ours.Proposal);
        // Published by the server itself, a container of the service has it.
        using var server = new SeenServer();
        visit = await server.Visit(
            Build.Docker(
                Build.Container("shop_web.1.k5t0dvb0nbmjs5l4t5mzbh3kq", published: [new("0.0.0.0", 8091, 80, "tcp")]),
                Build.Container("blog.1", published: [new("0.0.0.0", 8092, 80, "tcp")])
            )
        );
        record = visit.Records.Single(r => ReachFactsOf(r).GetValueOrDefault("port") == "8091");
        Assert.StartsWith(takeOut, record.Remediation!.Desc);
        Assert.Null(record.Unmapped.Ours.Proposal);
        record = visit.Records.Single(r => ReachFactsOf(r).GetValueOrDefault("port") == "8092");
        Assert.Contains("publish the port on 127.0.0.1", record.Remediation!.Desc);
        // mia sees neither Docker nor dockerd.
        using var second = new SeenServer();
        visit = await second.Visit(
            Seen(false, [], [.. Swarm(""), Tcp("", 8091)]),
            [Build.Blind("docker", Sight.NotAllowed, "we may not ask it")]
        );
        var advice = Assert.Single(Open(visit, "8091")).Remediation!.Desc;
        Assert.Contains("If Docker published this port, publish it on 127.0.0.1 instead.", advice);
        Assert.Contains("If a service of Docker Swarm did, take it out of the service", advice);
    }

    private const string TakeOut = "Docker Swarm cannot publish a port on 127.0.0.1 alone.",
        PublishItThere = "publish it on 127.0.0.1",
        PublishOneThere = "publish that one on 127.0.0.1";

    private static async Task<Visit> OnASwarm(bool root, Observation docker, params Listener[] items)
    {
        using var server = new SeenServer();
        return await server.Visit(Seen(root, [], [.. Swarm(root ? "dockerd" : ""), .. items]), [docker]);
    }

    /// <summary>
    /// "docker service create -p 8088:80", as nearly everybody does it. Docker's helper holds the port, as it does for a
    /// container, and no container has it. What a swarm refuses is no advice.
    /// </summary>
    [Fact]
    public async Task RootIsNotSentTo127001ForAServiceOfASwarm()
    {
        var docker = Build.Docker()[0];
        var visit = await OnASwarm(true, docker, Tcp("docker-proxy", 8088));
        var record = Assert.Single(Open(visit, "8088"));
        Assert.StartsWith(TakeOut, record.Remediation!.Desc);
        Assert.Null(record.Unmapped.Ours.Proposal);
        Assert.DoesNotContain(PublishItThere, visit.Note);

        visit = await OnASwarm(
            true,
            docker,
            Tcp("docker-proxy", 8088),
            Tcp("docker-proxy", 8089),
            Udp("docker-proxy", 8090)
        );
        foreach (var port in new[] { "8088", "8089", "8090" })
        {
            Assert.StartsWith(TakeOut, Assert.Single(Open(visit, port)).Remediation!.Desc);
        }

        var yours = Flat(Part(visit, Yours));
        Assert.Contains("If nobody outside needs one of a service, take it out of the service", yours);
        Assert.DoesNotContain(PublishItThere, yours);
        Assert.DoesNotContain(PublishOneThere, yours);
        Assert.DoesNotContain("listen on 127.0.0.1", yours);
    }

    /// <summary>Root could not ask Docker. Then the port can be that of a container or of a service, and we say both.</summary>
    [Fact]
    public async Task WhoCouldNotAskDockerIsToldBoth()
    {
        var visit = await OnASwarm(
            true,
            Build.Blind("docker", Sight.NotAllowed, "we may not ask it"),
            Tcp("docker-proxy", 8088)
        );
        var advice = Assert.Single(Open(visit, "8088")).Remediation!.Desc;
        Assert.Contains(PublishItThere, advice);
        Assert.Contains("If a service of Docker Swarm did, take it out of the service", advice);
    }

    /// <summary>On 2375 and 2376 dockerd takes orders. That is no service, on a swarm either, and there is nothing to take out of one.</summary>
    [Theory]
    [InlineData(2375)]
    [InlineData(2376)]
    public async Task WhereDockerTakesOrdersIsNoService(int port)
    {
        var visit = await OnASwarm(true, Build.Docker()[0], Tcp("dockerd", port));
        var advice = Assert.Single(Open(visit, $"{port}")).Remediation!.Desc;
        Assert.DoesNotContain("service", advice);
        Assert.Contains("listen on 127.0.0.1", advice);
    }

    /// <summary>Without a swarm a port of Docker's helper is that of a container, and Docker does what we say.</summary>
    [Fact]
    public async Task WithoutASwarmDockersPortGoesTo127001()
    {
        var visit = await Look(true, [], Tcp("docker-proxy", 8088));
        var advice = Assert.Single(visit.Records).Remediation!.Desc;
        Assert.Contains(PublishItThere, advice);
        Assert.DoesNotContain("Swarm", advice);
    }

    /// <summary>On a swarm a container of its own can publish a port too. Docker tells us of it, and there it is no service.</summary>
    [Fact]
    public async Task AContainerBesideASwarmIsNoService()
    {
        using var server = new SeenServer();
        var visit = await server.Visit(
            Seen(true, [], [.. Swarm("dockerd"), Tcp("docker-proxy", 8092), Tcp("docker-proxy", 8088)]),
            Build.Docker(Build.Container("blog", published: [new("0.0.0.0", 8092, 80, "tcp")]))
        );
        var record = Assert.Single(Open(visit, "8092"));
        Assert.Contains("publish the port on 127.0.0.1", record.Remediation!.Desc);
        Assert.StartsWith(TakeOut, Assert.Single(Open(visit, "8088")).Remediation!.Desc);
    }

    /// <summary>4789 is the swarm's when there is one. So it is none of the ports among which we look for that of a device.</summary>
    [Fact]
    public async Task ThePortOfASwarmsNetworkIsNotCountedForADevice()
    {
        var visit = await Look(true, [Wg], [.. Swarm("dockerd"), Udp("", 4789), Udp("", 45001)]);
        Assert.DoesNotContain("One of these may be", Flat(visit.Note));
        Assert.Contains("perhaps for its WireGuard device wg0", Assert.Single(Open(visit, "45001")).FindingInfo.Title);
        Assert.DoesNotContain("wg0", Assert.Single(Open(visit, "4789")).FindingInfo.Title);
    }

    private static IReadOnlyDictionary<string, string> ReachFactsOf(FindingRecord r) =>
        r.Unmapped.Ours.Evidence[0].Facts;

    private static Listener[] Swarm(string program) => [Tcp(program, 2377), Tcp(program, 7946), Udp(program, 7946)];

    /// <summary>Docker Swarm holds its ports itself. dockerd cannot be told to hold them for this server only, and still be a swarm.</summary>
    [Fact]
    public async Task ThePortsOfDockerSwarmAreClosedInAFirewall()
    {
        var visit = await Look(true, [], Swarm("dockerd"));
        var yours = Flat(Part(visit, Yours));
        Assert.Contains(
            "Docker Swarm holds 3 ports of its own beyond this server and its private network: port 2377 (tcp, Docker Swarm)",
            yours
        );
        Assert.Contains(
            $"What to do: {AllowFirst} Only other servers of the swarm use these ports. If there are none, let a firewall close them. If there are some, let it allow only those servers.",
            yours
        );
        Assert.DoesNotContain("127.0.0.1", yours);

        visit = await Look(true, [], Tcp("dockerd", 2377));
        var its = Assert.Single(visit.Records);
        Assert.Equal(
            "Docker Swarm (dockerd) listens on port 2377 (tcp) on every network of this server",
            its.FindingInfo.Title
        );
        Assert.Equal(3, its.SeverityId);
        Assert.Contains("Only other servers of the swarm use this port. If there are none", Flat(Part(visit, Yours)));
    }

    /// <summary>A user does not see that it is dockerd. The line may have ports of other programs too.</summary>
    [Fact]
    public async Task WhoDoesNotSeeDockerSwarmIsNotSentTo127001()
    {
        foreach (var others in new Listener[][] { [], [Tcp("", 8080)] })
        {
            var visit = await Look(false, [], [.. Swarm(""), .. others]);
            var yours = Flat(Part(visit, Yours));
            Assert.Contains("port 2377 (tcp, usually Docker Swarm)", yours);
            Assert.Contains("port 7946 (udp, usually Docker Swarm)", yours);
            Assert.Contains(
                $"If Docker Swarm holds one, only the other servers of its swarm need that one. {AllowFirst} If nobody outside needs one of these ports, close it in a firewall",
                yours
            );
            Assert.DoesNotContain("127.0.0.1", yours);
        }

        foreach (var one in Swarm(""))
        {
            var yours = Flat(Part(await Look(false, [], one), Yours));
            Assert.Contains("If Docker Swarm holds it, only the other servers of its swarm need it.", yours);
            Assert.DoesNotContain("127.0.0.1", yours);
        }
    }

    /// <summary>The kubeconfig speaks of another kind of cluster, the number alone makes no program Docker's, and Docker's API is no part of a swarm.</summary>
    [Fact]
    public async Task OnlyDockerSwarmsOwnPortsAreCalledThat()
    {
        foreach (var root in new[] { true, false })
        {
            using var server = new SeenServer();
            var visit = await server.Visit([
                .. Seen(root, [], Swarm("")),
                .. Build.Kube(Build.Workload(Build.Healthy)),
            ]);
            Assert.All(visit.Records, r => Assert.DoesNotContain("kubeconfig", r.FindingInfo.Desc));
            Assert.Equal(3, Open(visit, "2377").Count + Open(visit, "7946").Count);

            foreach (var other in new[] { Tcp("nc", 2377), Tcp("dockerd", 2375), Udp("dockerd", 2377) })
            {
                visit = await Look(root, [], other);
                var its = Assert.Single(visit.Records);
                Assert.DoesNotContain("swarm", its.FindingInfo.Title, StringComparison.OrdinalIgnoreCase);
                // The advice goes by the port: what a program that we do not know has there may be a swarm's all the same.
                Assert.Equal(
                    other.Process == "nc",
                    its.Remediation!.Desc.Contains("swarm", StringComparison.OrdinalIgnoreCase)
                );
            }
        }

        // Its number is no reason to think that a Kubernetes runs here that we could not read.
        Assert.Null(Checkup.Reach.NotRead.ClusterSign(SsAsRoot(Swarm("dockerd"))));
        // And the port of a WireGuard device is one of the others.
        var user = await Look(false, [Wg], Udp("", 7946), Udp("", 51820));
        Assert.DoesNotContain(OneOf, Flat(user.Note));
        Assert.DoesNotContain("wg0", Assert.Single(Open(user, "7946")).FindingInfo.Title);
    }

    // ---- WireGuard ----

    private static async Task<Listeners> Probe(TempTree tree) =>
        Assert.IsType<Listeners>(
            (
                await new HostListeners().RunAsync(
                    new ProbeEnv(
                        new FakeRunner([])
                            .With("ss.tcp", FakeRunner.Result(RunOutcome.Ok, "LISTEN 0 64 0.0.0.0:22 0.0.0.0:*\n"))
                            .With("ss.udp", FakeRunner.Result(RunOutcome.Ok, "")),
                        new FixedClock(),
                        tree.Root,
                        "/nonexistent.sock",
                        null
                    ),
                    TestContext.Current.CancellationToken
                )
            ).Data
        );

    /// <summary>A device that is down holds no port, so it is no reason for anything. The flags are as the kernel writes them.</summary>
    [Fact]
    public async Task ADeviceThatIsDownHoldsNoPort()
    {
        using var tree = new TempTree();
        foreach (
            var (name, kind, flags) in new[]
            {
                ("wg0", "wireguard", "0x90\n"),
                ("wg1", "wireguard", "0x91\n"),
                ("wg2", "wireguard", null),
                ("wg3", "wireguard", "nothing we know"),
                ("vx0", "vxlan", "0x1002\n"),
                ("vx1", "vxlan", "0x1043\n"),
                ("eth0", "", "0x1003\n"),
            }
        )
        {
            tree.Add($"sys/class/net/{name}/uevent", kind == "" ? "INTERFACE=x\n" : $"DEVTYPE={kind}\nINTERFACE=x\n");
            if (flags is not null)
            {
                tree.Add($"sys/class/net/{name}/flags", flags);
            }
        }

        Assert.Equal(["vx1", "wg1", "wg2", "wg3"], (await Probe(tree)).Devices!.Select(d => d.Name));
    }

    /// <summary>A user sees two ports without a name. One device has one of them, and nothing says which.</summary>
    [Fact]
    public async Task OneDeviceHasOnePort()
    {
        var visit = await Look(false, [Wg], Udp("", 51820), Udp("", 51999));
        Assert.DoesNotContain("probably", visit.Note);
        Assert.DoesNotContain("Perhaps it is the kernel", visit.Note);
        Assert.Contains(OneOf + "ports 51820 and 51999 (udp).", Flat(Part(visit, Yours)));
        Assert.Equal(2, Flat(visit.Note).Split(OneOf).Length);
        // It is known that a program has one of them. Then the other one is left.
        visit = await Look(false, [Wg], Udp("python3", 51820), Udp("", 51999));
        Assert.DoesNotContain("WireGuard device wg0 probably", visit.Note);
        Assert.DoesNotContain(OneOf, Flat(visit.Note));
        Assert.Contains(
            "Perhaps it is the kernel, for its WireGuard device wg0",
            Assert.Single(Open(visit, "51999")).FindingInfo.Title
        );
    }

    /// <summary>Of several ports beside one device nobody knows which one it has, whatever their numbers are. Also not that it has WireGuard's own.</summary>
    [Fact]
    public async Task OfSeveralPortsNoneIsProbablyTheDevices()
    {
        var nfs = new[] { Udp("", 34025), Udp("", 58529), Tcp("", 2049) };
        var visit = await Look(true, [Wg], [Udp("", 51820), .. nfs]);
        Assert.DoesNotContain("wg0 probably", visit.Note);
        Assert.DoesNotContain("perhaps", visit.Note, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(OneOf + "ports 51820, 34025 and 58529 (udp).", Flat(Part(visit, Yours)));
        // It is a question like the others, and not "leave it as it is".
        Assert.Equal(3, Assert.Single(Open(visit, "51820")).SeverityId);
        foreach (var other in new[] { 41158, 51999, 111 })
        {
            visit = await Look(true, [Wg], Udp("", other), Udp("", other == 111 ? 51999 : 45002));
            Assert.Equal(other == 111, visit.Note.Contains("probably"));
        }

        // Without that number nothing says which one it is.
        visit = await Look(true, [Wg], nfs);
        Assert.DoesNotContain("perhaps for", visit.Note);
        Assert.Contains(OneOf + "ports 34025 and 58529 (udp).", Flat(Part(visit, Yours)));
        Assert.DoesNotContain(
            "probably the kernel's",
            string.Join(
                ' ',
                visit.Records.Where(r => r.Resources[0].Uid.StartsWith("udp")).Select(r => r.FindingInfo.Title)
            )
        );
    }

    /// <summary>rpcbind has 111 and NFS has 2049. So these are never offered, and the other one is left for the device.</summary>
    [Fact]
    public async Task ANumberThatIsKnownForSomethingElseIsNotTheDevices()
    {
        var visit = await Look(true, [Wg], Udp("", 111), Udp("", 51999));
        Assert.EndsWith(
            ". A program that hides from us looks the same",
            Assert.Single(Open(visit, "111")).FindingInfo.Title
        );
        Assert.Contains(
            "probably the kernel's, perhaps for its WireGuard device wg0",
            Assert.Single(Open(visit, "51999")).FindingInfo.Title
        );
        Assert.DoesNotContain(OneOf, Flat(visit.Note));
        // Many ports beside an NFS server. The likeliest one stands first.
        visit = await Look(
            false,
            [Wg],
            [Udp("", 111), Udp("", 2049), .. Enumerable.Range(33790, 10).Select(p => Udp("", p)), Udp("", 51820)]
        );
        Assert.Contains(
            OneOf + "ports 51820, 33790, 33791, 33792, 33793, 33794, 33795 and 4 more (udp).",
            Flat(visit.Note)
        );
    }

    /// <summary>A device of a known network has the number of that network, and no other one.</summary>
    [Fact]
    public async Task ADeviceOfAClusterHasItsOwnNumberOnly()
    {
        var visit = await Look(true, [Flannel], Udp("", 4789), Udp("", 8472));
        Assert.Contains("(flannel.1) probably holds port 8472", Assert.Single(Open(visit, "8472")).FindingInfo.Title);
        var other = Assert.Single(Open(visit, "4789"));
        Assert.StartsWith("We found no program that holds port 4789 (udp)", other.FindingInfo.Title);
        Assert.DoesNotContain("cluster's", other.FindingInfo.Title + other.Remediation!.Desc);
        visit = await Look(false, [Flannel], Udp("", 4789));
        Assert.DoesNotContain("flannel.1", visit.Note);
        // With a swarm beside the cluster each has its own.
        visit = await Look(true, [Flannel], Tcp("dockerd", 2377), Udp("", 4789), Udp("", 8472));
        Assert.StartsWith("Docker Swarm's network", Assert.Single(Open(visit, "4789")).FindingInfo.Title);
        Assert.StartsWith("The cluster's network", Assert.Single(Open(visit, "8472")).FindingInfo.Title);
    }

    /// <summary>Any other vxlan device has one port that somebody chose, like WireGuard.</summary>
    [Fact]
    public async Task AVxlanDeviceThatNobodyKnowsHasOnePort()
    {
        Device[] vx = [new("vx0", "vxlan")];
        var visit = await Look(true, vx, Udp("", 4789), Udp("", 45002));
        Assert.DoesNotContain("probably", visit.Note);
        Assert.Contains(
            "One of these may be the port of the kernel's network device vx0: ports 4789 and 45002 (udp).",
            Flat(visit.Note)
        );
        visit = await Look(true, vx, Udp("", 4789));
        Assert.Contains("The kernel's network device vx0 probably holds port 4789", visit.Note);
        visit = await Look(true, [.. vx, Wg], Udp("", 45001), Udp("", 45002), Udp("", 45003));
        Assert.Contains(
            "Some of these may be the ports of the kernel's network device vx0 and WireGuard device wg0:",
            Flat(visit.Note)
        );
    }

    /// <summary>Where root finds no program and no device, none of the network's own numbers is that plumbing.</summary>
    [Theory]
    [InlineData(68)]
    [InlineData(546)]
    [InlineData(41641)]
    [InlineData(51820)]
    public async Task WithoutAProgramAndWithoutADeviceItIsAQuestion(int port)
    {
        var visit = await Look(true, [], Udp("", port));
        var record = Assert.Single(visit.Records);
        Assert.Equal(3, record.SeverityId);
        Assert.Contains("A program that hides from us looks the same", record.FindingInfo.Title);
        Assert.DoesNotContain("leave it as it is", record.FindingInfo.Title);
        Assert.StartsWith("If you use", record.Remediation!.Desc);
        // Who does not see every program says nothing of it.
        Assert.Equal(2, Assert.Single((await Look(false, [], Udp("", port))).Records).SeverityId);
        // The device is the reason, and only for its number.
        visit = await Look(true, [Wg], Udp("", port));
        Assert.Equal(port == 51820 ? 2 : 3, Assert.Single(visit.Records).SeverityId);
    }

    [Fact]
    public async Task SeveralDevicesHaveSomeOfThem()
    {
        var visit = await Look(true, [Wg, Wg1], Udp("", 45001), Udp("", 45002), Udp("", 45003));
        Assert.Contains(
            "Some of these may be the ports of the kernel's WireGuard devices wg0 and wg1: ports 45001, 45002 and 45003 (udp).",
            Flat(Part(visit, Yours))
        );
    }

    /// <summary>The port of a device is on every address. So one on a single address, one of Docker's and one with a name is not its port.</summary>
    [Fact]
    public async Task WhatCannotBeItsPortIsNotOffered()
    {
        using var server = new SeenServer();
        var visit = await server.Visit(
            Seen(
                false,
                [Wg, Flannel],
                Udp("", 45001),
                Udp("", 45002, "203.0.113.9"),
                Udp("avahi", 5353),
                Udp("", 8472),
                Udp("", 41641),
                Udp("", 6000)
            ),
            Build.Docker(Build.Container("game", published: [new("0.0.0.0", 6000, 6000, "udp")]))
        );
        Assert.Contains(
            "Perhaps it is the kernel, for its WireGuard device wg0",
            Assert.Single(Open(visit, "45001")).FindingInfo.Title
        );
        Assert.DoesNotContain("Perhaps", Assert.Single(Open(visit, "45002")).FindingInfo.Title);
        Assert.DoesNotContain(OneOf, Flat(visit.Note));
    }

    /// <summary>A network of a cluster has this number unless somebody changed it.</summary>
    [Fact]
    public async Task TheNameOfTheDeviceCanBeTheReason()
    {
        foreach (var root in new[] { true, false })
        {
            var visit = await Look(root, [new("flannel-wg", "wireguard")], Udp("", 51820), Udp("", 45001));
            Assert.StartsWith(
                root
                    ? "The kernel's WireGuard device flannel-wg probably holds port 51820"
                    : "We cannot see what holds port 51820 (udp, usually WireGuard) on every network of this server. On a server with the WireGuard device flannel-wg, that is usually the port of that device.",
                Assert.Single(Open(visit, "51820")).FindingInfo.Title
            );
            Assert.DoesNotContain("flannel-wg", Assert.Single(Open(visit, "45001")).FindingInfo.Title);
        }
    }

    /// <summary>Calico and Cilium have another device and number. python3 may hold it, and only root's visit would see that.</summary>
    [Theory]
    [InlineData("vxlan.calico", 4789)]
    [InlineData("cilium_vxlan", 8472)]
    [InlineData("flannel.1", 8472)]
    public async Task WhoCannotSeeTheHolderSaysWhatUsuallyHasIt(string device, int port)
    {
        Device[] devices = [new(device, "vxlan")];
        var user = await Look(false, devices, Udp("", port));
        Assert.EndsWith(
            $" On a server with the network device {device}, that is usually the cluster's network between its servers",
            Assert.Single(user.Records).FindingInfo.Title
        );
        Assert.DoesNotContain("probably", user.Note);
        // On another number the device is no more than a possibility.
        user = await Look(false, devices, Udp("", port == 4789 ? 8472 : 4789));
        Assert.DoesNotContain("usually the cluster's", user.Note);
        Assert.Contains(
            $"cluster's network between its servers ({device}) probably holds",
            (await Look(true, devices, Udp("", port))).Note
        );
        Assert.DoesNotContain("cluster", Part(await Look(true, devices, Udp("python3", port)), Yours));
    }

    /// <summary>A part of a cluster that listens on this server only is one that the apps do not get to.</summary>
    [Fact]
    public async Task APortOfAClusterIsNotSentTo127001()
    {
        var visit = await Look(false, [], Tcp("", 5432), Tcp("", 6443), Tcp("", 10250));
        Assert.DoesNotContain("127.0.0.1", Part(visit, Yours));
        visit = await Look(false, [], Tcp("", 5432));
        Assert.Contains(
            "If a program holds it that nobody outside needs, and it is not how you sign in, let it listen on 127.0.0.1 or on the private network only.",
            Flat(Part(visit, Yours))
        );
    }

    /// <summary>A program on a number of the network's own plumbing is judged like on any other number.</summary>
    [Theory]
    [InlineData(51820, "WireGuard", "wireguard-go")]
    [InlineData(41641, "Tailscale", "tailscaled")]
    [InlineData(68, "DHCP", "systemd-network")]
    [InlineData(546, "DHCP", "NetworkManager")]
    public async Task AnotherProgramOnThatNumberIsAsked(int port, string need, string its)
    {
        foreach (var root in new[] { true, false })
        {
            foreach (var devices in new Device[][] { [], [Wg] })
            {
                var visit = await Look(root, devices, Udp("python3", port));
                var other = await Look(root, devices, Udp("python3", 20999));
                var record = Assert.Single(visit.Records);
                Assert.Equal(3, record.SeverityId);
                Assert.Equal(
                    Assert
                        .Single(other.Records)
                        .FindingInfo.Title.Replace("20999 (udp)", $"{port} (udp, usually {need})"),
                    record.FindingInfo.Title
                );
                Assert.DoesNotContain("leave it as it is", record.FindingInfo.Title);

                visit = await Look(root, devices, Udp(its, port));
                Assert.Equal(2, Assert.Single(visit.Records).SeverityId);
                Assert.Contains(
                    $"If you use {need}, leave it as it is",
                    Assert.Single(visit.Records).FindingInfo.Title
                );
            }
        }
    }

    // ---- where the kernel is not the likely one ----

    /// <summary>Programs usually have these. When root finds none, one that hides is likelier than the kernel.</summary>
    [Theory]
    [InlineData("tcp", 5432, "postgres", 4)]
    [InlineData("tcp", 6443, "k3s-server", 4)]
    [InlineData("tcp", 10250, "kubelet", 4)]
    [InlineData("tcp", 9999, "nc", 3)]
    [InlineData("udp", 111, "rpcbind", 3)]
    [InlineData("udp", 41641, "nc", 3)]
    public async Task WhereProgramsUsuallyAreWeDoNotSayTheKernel(string proto, int port, string program, int severity)
    {
        Listener By(string name) => new(proto, "0.0.0.0", port, "", name, 0);
        using var server = new SeenServer();
        await server.Answer(Assert.Single((await server.Visit(SsAsRoot(By(program)))).Records), "intended");
        var visit = await server.Visit(SsAsRoot(By("")));
        var record = Assert.Single(visit.Records);
        Assert.StartsWith($"We found no program that holds port {port} ({proto}", record.FindingInfo.Title);
        Assert.Contains(". A program that hides from us looks the same", record.FindingInfo.Title);
        Assert.DoesNotContain("the kernel", record.FindingInfo.Title + record.FindingInfo.Desc);
        Assert.Equal(severity, record.SeverityId);
        Assert.Contains($"Then: {program}. Now: no program that we found.", Part(visit, Yours));
    }

    [Fact]
    public async Task SeveralOfThemSayItInTheSamePlace()
    {
        var visit = await Look(true, [], Tcp("", 5432), Tcp("", 6443), Tcp("", 10250), Tcp("", 8080), Tcp("", 8081));
        var yours = Flat(Part(visit, Yours));
        Assert.Contains("We found no program that holds 3 ports that databases and admin tools use", yours);
        Assert.Contains("We found no program that holds 2 ports, on addresses", yours);
        Assert.Equal(3, yours.Split("A program that hides from us looks the same.").Length);
        Assert.DoesNotContain("The kernel probably", yours);
        Assert.DoesNotContain("probably the kernel's", yours);
    }

    /// <summary>Its own numbers, and those that nobody chose.</summary>
    [Theory]
    [InlineData("udp", 40000, "so it is probably the kernel's")]
    [InlineData("tcp", 34025, "so it is probably the kernel's")]
    [InlineData("tcp", 2049, "The kernel's file server (NFS) probably holds")]
    public async Task WhereTheKernelIsLikelyWeSayProbably(string proto, int port, string words)
    {
        var visit = await Look(true, [], new Listener(proto, "0.0.0.0", port, "", "", 0));
        Assert.Contains(words, Assert.Single(visit.Records).FindingInfo.Title);
    }
}
