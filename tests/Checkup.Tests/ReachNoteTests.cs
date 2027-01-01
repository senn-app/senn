using Checkup.Notes;
using Checkup.Probes;
using Checkup.Reach;
using Checkup.Records;
using Checkup.Rules;
using Checkup.Tests.Support;

namespace Checkup.Tests;

/// <summary>What the note says about the ways in, row by row.</summary>
public class ReachNoteTests
{
    private const string Title = "What can reach what";

    /// <summary>With the line of its own under each row. The tests of single rows read it like that.</summary>
    private static string Reach(params IEnumerable<Observation>[] parts) =>
        ReachRows.WithoutTheUnseenTunnel(ReachRows.Apart(AsWritten(parts)));

    private static string AsWritten(params IEnumerable<Observation>[] parts)
    {
        Observation[] seen = [.. parts.SelectMany(p => p)];
        var (found, not) = Checker.Run(seen, Build.Now);
        return CheckupTests.Section(
            NoteRenderer.Render(
                new Visit("v", "testhost", Build.Now, true, seen, found, not, ReachBuilder.Build(seen), "", default)
            ),
            Title
        );
    }

    private static Observation[] Sites(params Site[] sites) =>
        [Build.Seen("web", new WebState("www-data", sites, [], []))];

    private static Site Site(string name, string listen, params string[] upstreams) =>
        new([name], [listen], upstreams, false, "/etc/nginx/x");

    private static readonly KService WebService = new(
        "shop",
        "web",
        "ClusterIP",
        "10.43.0.9",
        [80],
        [],
        new Dictionary<string, string> { ["app"] = "web" }
    );

    private static readonly KIngress Ingress = new("shop", "in", ["shop.example.org"], ["web"], true);

    // ---- three faults of the first table ----

    [Fact]
    public void ANameThatBothTheClusterAndTheWebServerServeIsInTheNote() =>
        Assert.Contains(
            "shop.example.org",
            Reach(
                Build.Listeners(("tcp", "0.0.0.0", 443)),
                Sites(Site("shop.example.org", "443 ssl", "127.0.0.1:3000")),
                Build.Kube(
                    s => s with { Services = [WebService], Ingresses = [Ingress] },
                    Build.Workload(Build.Healthy)
                )
            )
        );

    [Fact]
    public void APortOnWhichNothingListensIsSaidWithItsSiteAndHasNoRow()
    {
        var reach = Reach(
            Build.Listeners(("tcp", "0.0.0.0", 443)),
            Sites(Site("shop.example.org", "443 ssl", "127.0.0.1:3001"))
        );
        Assert.DoesNotContain("port 3001", reach);
        Assert.Contains("nothing listens there", Assert.Single(reach.Split('\n'), l => l.Contains("shop.example.org")));
        // The web server's own port is known. So nothing here is hidden from us, and nobody's rights are to blame.
        Assert.DoesNotContain("only to the account that runs", reach);
    }

    [Fact]
    public void AnOpenPortOfTheClusterWithoutAnAppIsInTheNote() =>
        Assert.Contains(
            "port 30090",
            Reach(
                Build.Kube(
                    s =>
                        s with
                        {
                            Services =
                            [
                                WebService with
                                {
                                    Type = "NodePort",
                                    Selector = new Dictionary<string, string>(),
                                    NodePorts = [new("", 30090, "tcp")],
                                },
                            ],
                        },
                    Build.Workload(Build.Healthy)
                )
            )
        );

    // ---- the groups ----

    private static Container Container(
        string name,
        string network = "shop_default",
        string address = "",
        string state = "running",
        params PortBinding[] published
    ) =>
        Build.Container(name, published: published, state: state) with
        {
            NetworkMode = network,
            Networks = [new(network, address == "" ? [] : [address])],
        };

    /// <summary>The lines of one group, without its heading.</summary>
    private static string Group(string reach, string heading)
    {
        var at = reach.IndexOf($"\n**{heading}**\n", StringComparison.Ordinal);
        Assert.True(at >= 0, $"no group {heading} in:\n{reach}");
        var from = at + heading.Length + 6;
        var end = reach.IndexOf("\n**", from, StringComparison.Ordinal);
        return reach[from..(end < 0 ? reach.Length : end)].Trim();
    }

    /// <summary>A row with the line under it, if there is one.</summary>
    private static string Row(string reach, string start)
    {
        var lines = reach.Split('\n');
        var at = Assert.Single(Enumerable.Range(0, lines.Length), i => lines[i].StartsWith("- " + start));
        return lines[at][2..]
            + (at + 1 < lines.Length && lines[at + 1].StartsWith("  ") ? " / " + lines[at + 1].Trim() : "");
    }

    [Fact]
    public void FiveGroupsAndTheirOrder()
    {
        var reach = Reach(
            Build.Listeners(("tcp", "0.0.0.0", 9100), ("tcp", "10.0.0.9", 9101), ("tcp", "127.0.0.1", 9102)),
            Build.Docker(Container("shop-db"), Container("node-agent", "host"))
        );
        string[] headings =
        [
            "From anywhere",
            "Not known",
            "From the private network",
            "Only from this server and its containers",
            "Only from this server",
        ];
        Assert.Equal(headings, reach.Split('\n').Where(l => l.StartsWith("**")).Select(l => l.Trim('*')));
        Assert.Equal(
            """
            Not read: the firewall of this server, which Senn does not read yet, and one of your provider or router. Not tried from outside.

            - port 9100 (tcp)
              We know this from: it listens on every IPv4 address.
            """,
            Group(reach, "From anywhere")
        );
        Assert.Equal(
            """
            We could not tell. These may be open to anywhere.

            - container node-agent
              We know this from: it uses the server's own network. We cannot tell which of the server's ports are its own.
            """,
            Group(reach, "Not known")
        );
        Assert.Equal(
            """
            We do not know who is in it. Not read: the firewall of this server. Not tried from there.

            - port 9101 (tcp)
              We know this from: it listens on the private address 10.0.0.9.
            """,
            Group(reach, "From the private network")
        );
        Assert.Equal("- port 9102 (tcp) on 127.0.0.1", Group(reach, "Only from this server"));
        Assert.Equal(
            """
            No way in from outside that we saw. Docker publishes no port for the containers listed without one. Not read: whether another container passes traffic on to those without a port, and the kind of network, if any.

            - container shop-db
            """,
            Group(reach, "Only from this server and its containers")
        );
    }

    [Fact]
    public void ThePortOfASiteIsWhereItsSiteIs()
    {
        var reach = Reach(
            Build.Listeners(("tcp", "0.0.0.0", 443), ("tcp", "::", 443), ("tcp", "127.0.0.1", 8080)),
            Sites(
                Site("shop.example.org", "443 ssl", "127.0.0.1:8080"),
                Site("www.example.org", "443 ssl", "127.0.0.1:8080")
            ),
            Build.Docker(
                Container("shop-web", published: new PortBinding("127.0.0.1", 8080, 80, "tcp")),
                Container("shop-db", published: new PortBinding("0.0.0.0", 5432, 5432, "tcp"))
            )
        );
        var open = Group(reach, "From anywhere");
        Assert.Equal(
            "site shop.example.org, passed on to 127.0.0.1:8080 / We know this from: the web server's files name it, and the web server listens on every IPv4 address.",
            Row(open, "site shop.example.org")
        );
        Assert.Equal(
            "port 8080 (tcp): container shop-web / We know this from: it listens on 127.0.0.1. Docker publishes it. These sites pass it on: shop.example.org, www.example.org.",
            Row(open, "port 8080")
        );
        Assert.Equal(
            "port 5432 (tcp): container shop-db / We know this from: Docker publishes it on every IPv4 address.",
            Row(open, "port 5432")
        );
        Assert.DoesNotContain("Only from this server", reach);
        Assert.DoesNotContain("- container", reach); // said in the rows that lead to them
    }

    /// <summary>The groups that are open say it above their rows. Without them it is still to be said.</summary>
    [Fact]
    public void TheFirewallIsSaidAlsoWhenNothingIsOpen() =>
        Assert.Contains("We could not read the firewall", Reach(Build.Listeners(("tcp", "127.0.0.1", 9102))));

    /// <summary>The sentences count all of them, also those that only reach.json has.</summary>
    [Fact]
    public void RowsThatAreNotShownCountAsHiddenToo()
    {
        var reach = Reach(Build.Listeners([.. Enumerable.Range(9100, 25).Select(p => ("tcp", "0.0.0.0", p))]));
        Assert.Equal(20, reach.Split('\n').Count(l => l.StartsWith("- port")));
        Assert.Contains("Ports whose program we could not see: 25.", reach);
        Assert.Contains("And 5 more in reach.json", reach);
        reach = Reach(
            Build.Listeners(("tcp", "0.0.0.0", 443)),
            Sites([.. Enumerable.Range(10, 22).Select(i => Site($"s{i}.example.org", "443 ssl"))])
        );
        Assert.Contains("Sites that we name no target for: 22.", reach);
        Assert.Contains("more in reach.json", reach);
    }

    // ---- no row under a heading that is false for one of its addresses ----

    private const string Containers = "Only from this server and its containers";

    private static Observation[] Ss(params (string Addr, int Port, string Iface, string Process)[] items) =>
        [
            Build.Seen(
                "host.listeners",
                new Listeners([.. items.Select(i => new Listener("tcp", i.Addr, i.Port, i.Iface, i.Process, 0))], true)
                {
                    HasPublicIPv4 = true,
                }
            ),
        ];

    [Theory]
    [InlineData("127.0.0.1", "172.17.0.1")]
    [InlineData("172.17.0.1", "127.0.0.1")]
    public void APortOnLoopbackAndOnTheNetworkOfContainersIsNotOnlyFromThisServer(params string[] addresses)
    {
        var docker = Build.Docker(
            Container("courier", published: [.. addresses.Select(a => new PortBinding(a, 2650, 2650, "tcp"))])
        );
        var reach = Reach(
            Ss([.. addresses.Select(a => (a, 2650, a == "172.17.0.1" ? "docker0" : "lo", "docker-proxy"))]),
            docker
        );
        var row = Row(Group(reach, Containers), "port 2650");
        Assert.Contains("127.0.0.1", row);
        Assert.Contains("the container network docker0 (172.17.0.1)", row);
        Assert.DoesNotContain("**Only from this server**", reach);
    }

    /// <summary>It is no container, so no sentence about containers may speak of it.</summary>
    [Fact]
    public void AProgramOfTheServerOnTheNetworkOfContainers()
    {
        var ss = Ss(("172.17.0.1", 3128, "docker0", "squid"), ("127.0.0.1", 3129, "lo", "squid"));
        Assert.Equal(
            """
            No way in from outside that we saw.

            - port 3128 (tcp): squid
              We know this from: it listens on the container network docker0 (172.17.0.1).
            """,
            Group(Reach(ss), Containers)
        );
        Assert.Equal(
            "- port 3129 (tcp) on 127.0.0.1: squid",
            Group(Reach(ss), "Only from this server").Split("\n\nWe read")[0]
        );
        Assert.StartsWith(
            "No way in from outside that we saw. Docker publishes no port for the containers listed without one. Not read: ",
            Group(Reach(ss, Build.Docker(Container("shop-db"))), Containers)
        );
    }

    /// <summary>What passes on to it counts as well: here a site is all that containers get to, or all that the server itself gets to.</summary>
    [Fact]
    public void ASiteBetweenTheServerAndItsContainersCountsToo()
    {
        var ss = Ss(
            ("172.17.0.1", 81, "docker0", "nginx"),
            ("127.0.0.1", 82, "lo", "nginx"),
            ("127.0.0.1", 3000, "lo", "app"),
            ("172.17.0.1", 3001, "docker0", "app")
        );
        var reach = Reach(
            ss,
            Sites(
                Site("in.example.org", "172.17.0.1:81", "127.0.0.1:3000"),
                Site("local.example.org", "127.0.0.1:82", "172.17.0.1:3001")
            )
        );
        Assert.Equal(
            "port 3000 (tcp): app / We know this from: it listens on 127.0.0.1. The site in.example.org passes it on.",
            Row(Group(reach, Containers), "port 3000")
        );
        Assert.StartsWith("port 3001 (tcp): app", Row(Group(reach, Containers), "port 3001"));
        Assert.StartsWith("site in.example.org", Row(Group(reach, Containers), "site in"));
        Assert.StartsWith("site local.example.org", Row(Group(reach, "Only from this server"), "site local"));
    }

    [Fact]
    public void ASiteServedOnBothNamesBoth()
    {
        var ss = Ss(("172.17.0.1", 81, "docker0", "nginx"), ("127.0.0.1", 81, "lo", "nginx"));
        Site one = new(["in.example.org"], ["127.0.0.1:81", "172.17.0.1:81"], [], false, "x"),
            file = new(["file.example.org"], ["unix:/run/in.sock", "172.17.0.1:81"], [], false, "x");
        const string both = "the web server listens on 127.0.0.1 and the container network docker0 (172.17.0.1).",
            socket = "the web server's files put it on a socket file, which only programs on this server can open.";
        var reach = Reach(ss, Sites(one, file));
        Assert.EndsWith(both, Row(Group(reach, Containers), "site in"));
        Assert.EndsWith(
            socket
                + " The web server's files name it, and the web server listens on the container network docker0 (172.17.0.1).",
            Row(Group(reach, Containers), "site file")
        );
        // The same in two parts of the files, in both orders.
        Site[] parts = [Site("in.example.org", "127.0.0.1:81"), Site("in.example.org", "172.17.0.1:81")];
        Assert.All(new[] { parts, [parts[1], parts[0]] }, p =>
            Assert.EndsWith(both, Row(Group(Reach(ss, Sites(p)), Containers), "site in"))
        );
        // The file does not change: there the wider zone is still the one of the server itself.
        var node = Assert.Single(ReachBuilder.Build([.. ss, .. Sites(one)]).Nodes, n => n.Kind == "site");
        Assert.Equal(
            (Zone.ThisServer, Zone.ThisServer, "127.0.0.1:81"),
            (node.Zone, node.Seen, Assert.Single(node.Doors!))
        );
        Assert.DoesNotContain(
            "container_doors",
            System.Text.Json.JsonSerializer.Serialize(node, Checkup.Json.CheckupJson.Default.Node)
        );
    }

    /// <summary>A real server knows that 127.0.0.1 is on "lo". Nobody needs to be told.</summary>
    [Fact]
    public void ALoopbackAddressIsSaidWithoutItsInterface()
    {
        var reach = Reach(
            Ss(
                ("127.0.0.1", 2650, "lo", "app"),
                ("::1", 2650, "lo", "app"),
                ("172.17.0.1", 2650, "docker0", "app"),
                ("*", 81, "lo", "nginx"),
                ("172.17.0.1", 81, "docker0", "nginx"),
                ("127.0.0.1", 3000, "lo", "app")
            ),
            Sites(Site("in.example.org", "172.17.0.1:81", "127.0.0.1:3000"))
        );
        Assert.Equal(
            "port 2650 (tcp): app / We know this from: it listens on 127.0.0.1, ::1 and the container network docker0 (172.17.0.1).",
            Row(Group(reach, Containers), "port 2650")
        );
        Assert.Equal(
            "port 3000 (tcp): app / We know this from: it listens on 127.0.0.1. The site in.example.org passes it on.",
            Row(Group(reach, Containers), "port 3000")
        );
        // Bound to the interface and to no address: then the interface is all there is to say.
        Assert.Contains(
            "it listens on every address of the interface lo and the container network docker0 (172.17.0.1).",
            Row(Group(reach, Containers), "port 81")
        );
    }

    private const string Several = "In a cluster of several servers, the others get to its apps and its network too.";

    /// <summary>We often cannot know how many servers a cluster has. So it is said whenever something of a cluster is in the group.</summary>
    [Fact]
    public void AClusterMayHaveSeveralServers()
    {
        var app = Build.Kube(Build.Workload(Build.Healthy));
        var kube = Build.Kube(s => s with { Services = [WebService] }, Build.Workload(Build.Healthy));
        var onDocker = Ss(("172.17.0.1", 81, "docker0", "nginx"));
        Observation[][][] cluster =
        [
            [app],
            [app, Build.Docker(Container("shop-db"))],
            [Ss(("10.42.0.1", 3128, "cni0", "app"))],
            [Ss(("10.42.0.0", 3128, "flannel.1", "app")), Build.Docker(Container("shop-db"))],
            [Ss(("10.42.0.1", 81, "cni0", "nginx")), Sites(Site("in.example.org", "10.42.0.1:81"))],
            [onDocker, kube, Sites(Site("in.example.org", "172.17.0.1:81", "10.43.0.9:80"))], // the row of the site names the app
        ];
        Assert.All(cluster, seen => Assert.Contains(" " + Several, Group(Reach(seen), Containers).Split('\n')[0]));
        // All sentences at once, and the last one is not cut off.
        Assert.Contains(
            $"no ingress names them. {Several} Not read: whether another container passes traffic on to those without a port, and the kind of network, if any.\n",
            Group(Reach(cluster[1]), Containers)
        );
        Observation[][][] none =
        [
            [onDocker],
            [Build.Docker(Container("shop-db"))],
            [Ss(("127.0.0.1", 81, "lo", "nginx"), ("10.0.0.9", 82, "eth0", "app"))],
        ];
        Assert.All(none, seen => Assert.DoesNotContain("several servers", Reach(seen)));
    }

    /// <summary>Where somebody from further away gets to it, nothing changes.</summary>
    [Fact]
    public void APortThatIsOpenFurtherStaysThere()
    {
        var reach = Reach(
            Ss(("172.17.0.1", 3128, "docker0", "app"), ("127.0.0.1", 3128, "lo", "app"), ("10.0.0.9", 3128, "", "app"))
        );
        var row = Row(Group(reach, "From the private network"), "port 3128");
        Assert.All(new[] { "docker0 (172.17.0.1)", "127.0.0.1", "the private address 10.0.0.9" }, a =>
            Assert.Contains(a, row)
        );
        Assert.DoesNotContain("Only from", reach);
    }

    // ---- what rests on the same is said once ----

    [Fact]
    public void RowsAfterEachOtherThatRestOnTheSameSayItOnce()
    {
        Observation[][] seen =
        [
            Ss(
                ("0.0.0.0", 22, "", "sshd"),
                ("0.0.0.0", 25, "", "mail"),
                ("203.0.113.9", 30, "", "one"),
                ("0.0.0.0", 40, "", "two"),
                ("0.0.0.0", 443, "", "nginx"),
                ("0.0.0.0", 9100, "", "")
            ),
            Sites(Site("a.example.org", "443 ssl"), Site("b.example.org", "443 ssl"), Site("c.example.org", "443 ssl")),
        ];
        var reach = AsWritten(seen);
        Assert.EndsWith(
            """
            - For each of these 3 we know this from: the web server's files name it, and the web server listens on every IPv4 address.
              - site a.example.org
              - site b.example.org
              - site c.example.org
            - For each of these 2 we know this from: it listens on every IPv4 address.
              - port 22 (tcp): sshd
              - port 25 (tcp): mail
            - port 30 (tcp): one
              We know this from: it listens on the public address 203.0.113.9.
            - For each of these 3 we know this from: it listens on every IPv4 address.
              - port 40 (tcp): two
              - port 443 (tcp): nginx
              - port 9100 (tcp)
            """,
            Group(reach, "From anywhere")
        );
        // Nothing is lost: apart again it is every row with its line.
        Assert.Equal(9, ReachRows.Apart(reach).Split("\n  We know this from: ").Length - 1);
    }

    /// <summary>The number is the one of the rows below it, and a row without a reason joins none.</summary>
    [Fact]
    public void ALongListCountsWhatIsShown()
    {
        var reach = AsWritten(
            Build.Listeners([.. Enumerable.Range(9100, 25).Select(p => ("tcp", "0.0.0.0", p))]),
            Build.Docker(Container("one"), Container("two"))
        );
        Assert.Contains(
            "- For each of these 20 we know this from: it listens on every IPv4 address.\n  - port 9100 (tcp)\n",
            reach
        );
        Assert.Contains("  - port 9119 (tcp)\n\nAnd 5 more in reach.json", reach);
        Assert.Contains("\n- container one\n- container two\n", reach);
    }

    /// <summary>A server with a lot on it. The reach part of its note is an example to read.</summary>
    [Fact]
    public async Task TheReachPartOfAFullServer()
    {
        var reach = AsWritten(FullServer.Seen());
        const string name = "note/reach-full.golden.md";
        if (Environment.GetEnvironmentVariable("UPDATE_GOLDEN") == "1")
        {
            await File.WriteAllTextAsync(
                Path.Combine(SourceFolder(), "Fixtures", name),
                reach,
                TestContext.Current.CancellationToken
            );
        }
        else
        {
            Assert.Equal(
                await File.ReadAllTextAsync(Fixture.PathOf(name), TestContext.Current.CancellationToken),
                reach
            );
        }
    }

    private static string SourceFolder([System.Runtime.CompilerServices.CallerFilePath] string path = "") =>
        Path.GetDirectoryName(path)!;

    // ---- three inputs that bite ----

    [Fact]
    public void AContainerOnTheServersNetworkIsNotSaidToHaveNoPort()
    {
        var reach = Reach(Build.Docker(Container("node-agent", "host")));
        Assert.StartsWith(
            "container node-agent / We know this from: it uses the server's own network",
            Row(Group(reach, "Not known"), "container node-agent")
        );
        Assert.DoesNotContain("publishes no port", reach);
        Assert.DoesNotContain("Only from", reach);
    }

    [Fact]
    public void NoRowBlamesRightsForWhereASiteLeads()
    {
        var reach = Reach(
            Build.Listeners(("tcp", "0.0.0.0", 443)),
            Sites(
                Site("shop.example.org", "443 ssl", "127.0.0.1:3001"),
                Site("far.example.org", "443 ssl", "10.0.0.5:8080"),
                Site("web.example.org", "443 ssl", "172.18.0.3:80")
            ),
            Build.Docker(Container("shop-web", address: "172.18.0.3"))
        );
        Assert.StartsWith(
            "site shop.example.org, passed on to 127.0.0.1:3001 (nothing listens there) /",
            Row(reach, "site shop")
        );
        Assert.StartsWith(
            "site far.example.org, passed on to 10.0.0.5:8080 (not seen on this server) /",
            Row(reach, "site far")
        );
        Assert.StartsWith("site web.example.org, passed on to container shop-web /", Row(reach, "site web"));
        Assert.Equal(
            ["port 443 (tcp): nginx"],
            reach.Split('\n').Where(l => l.StartsWith("- port")).Select(l => l[2..])
        );
        Assert.DoesNotContain("root.", reach);
        Assert.DoesNotContain("could not see", reach);
        Assert.DoesNotContain("name no target", reach);
    }

    [Theory]
    [InlineData("every IPv4 address", "0.0.0.0")]
    [InlineData("every IPv6 address", "::")]
    [InlineData("every address", "*")]
    [InlineData("every address", "0.0.0.0", "::")]
    [InlineData("every IPv6 address and the public address 203.0.113.9", "::", "203.0.113.9")]
    public void BothFamiliesOnlyWhenBothWereSeen(string where, params string[] addresses)
    {
        var reach = Reach(Build.Listeners([.. addresses.Select(a => ("tcp", a, 9100))]));
        Assert.Equal($"port 9100 (tcp) / We know this from: it listens on {where}.", Row(reach, "port 9100"));
        if (!where.StartsWith("every address"))
        {
            Assert.DoesNotContain("every address", reach);
        }

        Assert.DoesNotContain("all addresses", reach);
    }

    [Fact]
    public void ASiteOnOneFamilySaysSoToo() =>
        Assert.EndsWith(
            "the web server listens on every IPv6 address.",
            Row(
                Reach(
                    Build.Listeners(("tcp", "::", 443)),
                    Sites(new Site(["shop.example.org"], ["443 ssl", "[::]:443 ssl"], [], true, "x"))
                ),
                "site shop.example.org"
            )
        );

    [Fact]
    public void TwoProgramsOnOnePortAreTwoRows()
    {
        var reach = Reach([
            Build.Seen(
                "host.listeners",
                new Listeners([new("tcp", "0.0.0.0", 9100, "", "one", 1), new("tcp", "::", 9100, "", "other", 2)], true)
            ),
        ]);
        Assert.Contains(
            "- port 9100 (tcp): one\n  We know this from: it listens on every IPv4 address.\n- port 9100 (tcp): other\n  We know this from: it listens on every IPv6 address.\n",
            reach
        );
    }

    /// <summary>The cluster and the web server serve the same name, and only one of them decides the group. The row names both.</summary>
    [Fact]
    public void ANameThatTwoServeNamesBoth()
    {
        var kube = Build.Kube(
            s => s with { Services = [WebService], Ingresses = [Ingress] },
            Build.Workload(Build.Healthy)
        );
        Assert.EndsWith(
            "the web server listens on every IPv4 address. The cluster serves it too.",
            Row(
                Reach(kube, Build.Listeners(("tcp", "0.0.0.0", 443)), Sites(Site("shop.example.org", "443 ssl"))),
                "site shop"
            )
        );
        Assert.EndsWith(
            "on which address. The web server's files name it too.",
            Row(
                Reach(kube, Build.Listeners(("tcp", "127.0.0.1", 81)), Sites(Site("shop.example.org", "127.0.0.1:81"))),
                "site shop"
            )
        );
    }

    // ---- who saw it ----

    [Fact]
    public void WhoOpensAPort()
    {
        KService open = WebService with { Type = "NodePort", NodePorts = [new("", 30080, "tcp")] },
            nobody =
                open with
                {
                    Name = "old",
                    Selector = new Dictionary<string, string>(),
                    NodePorts = [new("", 30090, "tcp")],
                };
        var kube = Build.Kube(
            s => s with { Services = [open, nobody], Ingresses = [Ingress] },
            Build.Workload(Build.Healthy)
        );
        var reach = Reach(kube);
        Assert.Equal(
            "port 30080 (tcp): app shop/web / We know this from: the cluster opens it on the server's own addresses.",
            Row(reach, "port 30080")
        );
        Assert.Equal(
            "port 30090 (tcp) / We know this from: the cluster opens it on the server's own addresses. We found no app behind it.",
            Row(reach, "port 30090")
        );
        Assert.Equal(
            "site shop.example.org, passed on to app shop/web / We know this from: the cluster serves it, and we do not see on which address.",
            Row(Group(reach, "Not known"), "site shop.example.org")
        );
        Assert.DoesNotContain("could not see", reach);
        Assert.DoesNotContain("name no target", reach);
        Assert.Contains(
            "it listens on every IPv4 address. The cluster opens it.",
            Reach(kube, Build.Listeners(("tcp", "0.0.0.0", 30080)))
        );
        Assert.Contains(
            "it listens on the VPN interface wg0 (100.64.0.7).",
            Reach(Build.ListenersOn("wg0", ("tcp", "100.64.0.7", 8443)))
        );
        Assert.Contains(
            "it listens on the container network docker0 (172.17.0.1).",
            Reach(Build.ListenersOn("docker0", ("tcp", "172.17.0.1", 53)))
        );
    }

    /// <summary>ss did not answer. So the files of the web server are all we have, and the row says it.</summary>
    [Fact]
    public void WhatOnlyTheFilesOfTheWebServerName()
    {
        var reach = Reach(
            Sites(
                Site("shop.example.org", "443 ssl", "127.0.0.1:3000"),
                Site("in.example.org", "unix:/run/in.sock", "127.0.0.1:3000"),
                Site("local.example.org", "127.0.0.1:81", "127.0.0.1:3002")
            )
        );
        Assert.EndsWith(
            "We know this from: only the web server's files name it, on every IPv4 address.",
            Row(reach, "site shop.example.org")
        );
        Assert.EndsWith(
            "We know this from: only the web server's files name it, on 127.0.0.1. The site shop.example.org passes it on.",
            Row(reach, "port 3000")
        );
        Assert.EndsWith(
            "We know this from: the web server's files put it on a socket file, which only programs on this server can open.",
            Row(reach, "site in.example.org")
        );
        Assert.EndsWith(
            "We know this from: only the web server's files name it, on 127.0.0.1.",
            Row(Group(reach, "Only from this server"), "port 3002")
        );
        Assert.DoesNotContain("could not see", reach);
    }

    [Fact]
    public void WhatWeCannotTellOfAContainer()
    {
        var reach = Reach(
            Build.Docker(
                Container("side", "container:0123456789ab"),
                Container("alone", "none"),
                Container("old", state: "exited"),
                Container("again", state: "restarting")
            ),
            Build.Kube(s => s with { Denied = ["services"] }, Build.Workload(Build.Healthy))
        );
        Assert.EndsWith(
            "it uses the network of another container, and the ports of that one lead to it too. We do not see which one it is.",
            Row(Group(reach, "Not known"), "container side")
        );
        Assert.EndsWith(
            "the cluster did not let us list all its services and ingresses.",
            Row(Group(reach, "Not known"), "app shop/web")
        );
        Assert.EndsWith(
            "Docker gives it no network.",
            Row(Group(reach, "Only from this server and its containers"), "container alone")
        );
        Assert.Contains(
            "\n\nContainers and apps that we did not see running: again, old. We cannot tell from where they could be reached, and they are not in the lists.",
            reach
        );
        Assert.DoesNotContain("container old", reach);
        Assert.DoesNotContain("container again", reach);
    }

    [Fact]
    public void AnAppWeDidNotSeeRunningThatASiteLeadsToIsNamedThereAndNotCounted()
    {
        var reach = Reach(
            Build.Kube(
                s => s with { Services = [WebService], Ingresses = [Ingress] },
                Build.Workload(Build.Healthy with { Runs = false })
            )
        );
        Assert.StartsWith("site shop.example.org, passed on to app shop/web", Row(reach, "site shop"));
        Assert.DoesNotContain("not see running", reach);
    }

    // ---- what is not said twice, and what is never said ----

    [Fact]
    public void ATunnelCanPassOnWhatOnlyOtherContainersReach()
    {
        var reach = Reach(
            Build.Docker(Container("shop-db"), Container("way-out") with { Image = "cloudflare/cloudflared:1" }),
            Build.Listeners(("tcp", "127.0.0.1", 81))
        );
        Assert.Contains("**Only from this server**", reach); // from a network of its own it does not get to 127.0.0.1
        Assert.Contains("**Only from this server and its containers, unless Cloudflare Tunnel passes it on**", reach);
    }

    [Fact]
    public void WhyWeNameNothingIsSaidOnceForEachReason()
    {
        var reach = Reach(
            Build.Listeners(("tcp", "0.0.0.0", 443), ("tcp", "0.0.0.0", 9100), ("tcp", "127.0.0.1", 9101)),
            Sites(Site("shop.example.org", "443 ssl"), Site("in.example.org", "443 ssl", "unix:/run/in.sock"))
        );
        Assert.Contains(
            "\nPorts whose program we could not see: 2. The system names the program behind a port only to the account that runs it, and to root. Ports that the system itself holds have no program.\n",
            reach
        );
        Assert.Contains(
            "\nSites that we name no target for: 1. We name one only when the web server's files or the cluster give an address and a port.\n",
            reach
        );
    }

    [Fact]
    public void WhatIsOpenByItselfIsNotCutOffForWhatASitePassesOn()
    {
        var ports = Enumerable.Range(3000, 18).ToArray();
        var reach = Reach(
            Build.Listeners([
                ("tcp", "0.0.0.0", 443),
                ("tcp", "0.0.0.0", 9100),
                .. ports.Select(p => ("tcp", "127.0.0.1", p)),
            ]),
            Sites(Site("shop.example.org", "443 ssl", [.. ports.Select(p => $"127.0.0.1:{p}")]))
        );
        Assert.Contains("- port 9100 (tcp)\n", reach);
        Assert.DoesNotContain("port 3017", reach);
        Assert.Contains("\nAnd 1 more in reach.json", reach);
    }

    /// <summary>One empty line between two parts, and none at the end. A part with nothing to say leaves no hole.</summary>
    [Fact]
    public void NoTwoEmptyLines()
    {
        Observation[][] all =
        [
            [],
            Build.Listeners(("tcp", "0.0.0.0", 22)),
            Build.Docker(Container("shop-db")),
            Build.Docker(Container("old", state: "exited")),
            Build.Listeners([.. Enumerable.Range(3000, 25).Select(p => ("tcp", "127.0.0.1", p))]),
            Sites(Site("_", "80")),
        ];
        Assert.All(all, seen =>
            Assert.DoesNotContain(
                "\n\n\n",
                NoteRenderer.Render(
                    new Visit("v", "testhost", Build.Now, true, seen, [], [], ReachBuilder.Build(seen), "", default)
                )
            )
        );
        Assert.Contains("- site without a name in x\n", Reach(all[^1]));
    }

    [Fact]
    public void NoLineSaysMoreThanWeKnow()
    {
        var lines = Wording
            .All.Where(w => w.Key.Split('.')[0] is "reach" or "rests" or "where" or "zone" or "unread")
            .Select(w => w.Value)
            .ToList();
        Assert.InRange(lines.Count, 30, 130);
        Assert.All(lines, l =>
            Assert.All(new[] { "not reachable", "safe", "can wait", "cannot be reached", "all addresses" }, w =>
                Assert.DoesNotContain(w, l, StringComparison.OrdinalIgnoreCase)
            )
        );
        // Every reason a row can have has its sentence. The others are said in another way.
        RestsOn[] elsewhere =
        [
            RestsOn.NothingListens,
            RestsOn.NotSeenHere,
            RestsOn.NotLookedUp,
            RestsOn.NoOpenPort,
            RestsOn.NotRunning,
            RestsOn.NoPods,
        ];
        Assert.All(Enum.GetValues<RestsOn>().Except(elsewhere).SkipWhile(r => r != RestsOn.SocketFile), r =>
            Assert.Contains("rests." + Checkup.Json.CheckupJson.WordOf(r), Wording.All.Keys)
        );
    }
}
