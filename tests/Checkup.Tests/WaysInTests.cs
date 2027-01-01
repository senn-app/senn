using System.Text.Json;
using System.Text.Json.Nodes;
using Checkup.Json;
using Checkup.Probes;
using Checkup.Reach;
using Checkup.Rules;
using Checkup.Tests.Support;

namespace Checkup.Tests;

/// <summary>From where, over which steps, and what each step rests on.</summary>
public class WaysInTests
{
    private static ReachMap Map(params IEnumerable<Observation>[] parts) =>
        ReachBuilder.Build([.. parts.SelectMany(p => p)]);

    private static Observation[] Sites(params Site[] sites) =>
        [Build.Seen("web", new WebState("www-data", sites, [], []))];

    private static Site Site(string name, string listen, params string[] upstreams) =>
        new([name], [listen], upstreams, false, "/etc/nginx/x");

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

    private const string App = "workload:shop/Deployment/web";

    private static Node Node(ReachMap map, string id) => map.Nodes.Single(n => n.Id == id);

    private static void AssertWay(ReachMap map, string id, Zone zone, params (string Node, RestsOn Why)[] path)
    {
        var way = WaysIn.Of(map, id);
        Assert.Equal(path, way.Path.Select(s => (s.Node.Id, s.Node.RestsOn!.Value)));
        Assert.Equal(zone, way.Seen);
        for (var i = 0; i < way.Path.Count; i++)
        {
            Assert.Equal(
                i + 1 < way.Path.Count ? $"{way.Path[i].Node.Id} > {way.Path[i + 1].Node.Id}" : "",
                way.Path[i].Next is { } e ? $"{e.From} > {e.To}" : ""
            );
        }
    }

    // ---- one per step of the rule ----

    [Theory]
    [InlineData("127.0.0.53", "lo", Zone.ThisServer, RestsOn.LoopbackInterface)]
    [InlineData("0.0.0.0", "tailscale0", Zone.PrivateNetwork, RestsOn.VpnInterface)]
    [InlineData("203.0.113.9", "wg0", Zone.Anywhere, RestsOn.PublicAddress)]
    [InlineData("172.17.0.1", "docker0", Zone.ContainersOnly, RestsOn.ContainerInterface)]
    [InlineData("0.0.0.0", "", Zone.Anywhere, RestsOn.EveryAddress)]
    [InlineData("what", "", Zone.Unknown, RestsOn.NotAnAddress)]
    [InlineData("127.0.0.1", "", Zone.ThisServer, RestsOn.LoopbackAddress)]
    [InlineData("::ffff:127.0.0.1", "", Zone.ThisServer, RestsOn.LoopbackAddress)]
    [InlineData("10.1.2.3", "eth1", Zone.PrivateNetwork, RestsOn.PrivateAddress)]
    [InlineData("203.0.113.9", "eth0", Zone.Anywhere, RestsOn.PublicAddress)]
    public void AListenerKeepsWhichStepGaveItsZone(string address, string iface, Zone zone, RestsOn why)
    {
        var map = Map(Build.ListenersOn(iface, ("tcp", address, 1000)));
        var listener = map.Nodes.Single(n => n.Kind == "listener");
        Assert.Equal((zone, why, iface == "" ? null : iface), (listener.Zone, listener.RestsOn, listener.Iface));
        AssertWay(map, listener.Id, zone, (listener.Id, why));
    }

    // ---- one per source ----

    [Fact]
    public void AListenerKeepsWhoSawIt()
    {
        var docker = Build.Docker(Container("a", published: new PortBinding("0.0.0.0", 3000, 80, "tcp")));
        var cluster = Build.Kube(
            s => s with { Services = [WebService with { NodePorts = [new("", 30080, "tcp")] }] },
            Build.Workload(Build.KContainer(hostPorts: [9000]))
        );
        string[] By(ReachMap map, string port) => [.. map.Nodes.Single(n => n.Id.EndsWith("/" + port)).SeenBy ?? []];
        Assert.Equal(["host.listeners"], By(Map(Build.Listeners(("tcp", "0.0.0.0", 3000))), "3000"));
        Assert.Equal(["docker"], By(Map(docker), "3000"));
        Assert.Equal(["host.listeners", "docker"], By(Map(docker, Build.Listeners(("tcp", "0.0.0.0", 3000))), "3000"));
        Assert.Equal(["kube"], By(Map(cluster), "30080"));
        Assert.Equal(["kube"], By(Map(cluster), "9000"));
        // Nobody could tell us what listens here, so the web server's files are all we have.
        var blind = Map(Sites(Site("shop.example.org", "443 ssl", "127.0.0.1:3000")));
        Assert.Equal(["web"], By(blind, "3000"));
        Assert.Equal(
            (Zone.ThisServer, RestsOn.LoopbackAddress),
            (
                Node(blind, "listener:tcp/127.0.0.1/3000").Zone!.Value,
                Node(blind, "listener:tcp/127.0.0.1/3000").RestsOn!.Value
            )
        );
        // One that the files only lead to is not "seen" by them when somebody saw it.
        Assert.Equal(
            ["host.listeners"],
            By(
                Map(
                    Sites(Site("shop.example.org", "443 ssl", "127.0.0.1:3000")),
                    Build.Listeners(("tcp", "127.0.0.1", 3000))
                ),
                "3000"
            )
        );
    }

    // ---- the walk ----

    private const string Shop = "site:shop.example.org",
        Port = "listener:tcp/127.0.0.1/3000",
        ShopWeb = "container:shop-web";

    [Fact]
    public void FromASiteOverAPortToAContainer()
    {
        var map = Map(
            Build.Listeners(("tcp", "0.0.0.0", 443), ("tcp", "127.0.0.1", 3000)),
            Sites(Site("shop.example.org", "443 ssl", "127.0.0.1:3000")),
            Build.Docker(Container("shop-web", published: new PortBinding("127.0.0.1", 3000, 8080, "tcp")))
        );
        AssertWay(
            map,
            ShopWeb,
            Zone.Anywhere,
            (Shop, RestsOn.EveryAddress),
            (Port, RestsOn.LoopbackAddress),
            (ShopWeb, RestsOn.NoOpenPort)
        );
        Assert.Equal(["web", "docker"], WaysIn.Of(map, ShopWeb).Path.Select(s => s.Next?.Probe).OfType<string>());
        AssertWay(map, Port, Zone.Anywhere, (Shop, RestsOn.EveryAddress), (Port, RestsOn.LoopbackAddress));
        Assert.Equal(["0.0.0.0:443"], Node(map, Shop).Doors);
    }

    [Fact]
    public void AContainerWithoutAPublishedPort() =>
        AssertWay(
            Map(Build.Docker(Container("shop-db"))),
            "container:shop-db",
            Zone.ContainersOnly,
            ("container:shop-db", RestsOn.NoOpenPort)
        );

    [Fact]
    public void APortThatIsPublishedForThisServerOnlyIsNoWayInFromOutside() =>
        AssertWay(
            Map(Build.Docker(Container("shop-web", published: new PortBinding("127.0.0.1", 3000, 80, "tcp")))),
            ShopWeb,
            Zone.ThisServer,
            (Port, RestsOn.LoopbackAddress),
            (ShopWeb, RestsOn.NoOpenPort)
        );

    /// <summary>Its ports are among the server's, and we cannot tell which. So we do not know, and it stands with the first.</summary>
    [Fact]
    public void AContainerOnTheServersOwnNetworkIsNotKnownAndStandsWithTheFirst()
    {
        var map = Map(
            Build.Listeners(("tcp", "0.0.0.0", 9100)),
            Build.Docker(Container("node-agent", "host"), Container("shop-db")),
            Build.Kube(Build.Workload(Build.Healthy) with { HostNetwork = true })
        );
        AssertWay(map, "container:node-agent", Zone.Unknown, ("container:node-agent", RestsOn.ServerNetwork));
        AssertWay(map, App, Zone.Unknown, (App, RestsOn.ServerNetwork));
        Assert.Equal(WaysIn.Order(Zone.Anywhere), WaysIn.Order(WaysIn.Of(map, "container:node-agent").Seen));
        Assert.True(WaysIn.Order(Zone.Unknown) < WaysIn.Order(WaysIn.Of(map, "container:shop-db").Seen));
        Assert.Equal([0, 1, 2, 2, 0], Enum.GetValues<Zone>().Select(WaysIn.Order));
    }

    [Theory]
    [InlineData("container:0123456789ab", "running", Zone.Unknown, RestsOn.OtherContainersNetwork)]
    [InlineData("none", "running", Zone.ContainersOnly, RestsOn.NoNetwork)]
    [InlineData("shop_default", "exited", Zone.Unknown, RestsOn.NotRunning)]
    [InlineData("shop_default", "restarting", Zone.Unknown, RestsOn.NotRunning)] // between two starts Docker shows no ports
    [InlineData("shop_default", "paused", Zone.ContainersOnly, RestsOn.NoOpenPort)]
    [InlineData("host", "exited", Zone.Unknown, RestsOn.NotRunning)]
    public void WhatNoPublishedPortCanMean(string network, string state, Zone zone, RestsOn why) =>
        AssertWay(Map(Build.Docker(Container("a", network, state: state))), "container:a", zone, ("container:a", why));

    [Theory]
    [InlineData("172.18.0.3", "172.18.0.3:8080")]
    [InlineData("fd00:0:0::3", "[fd00::3]:8080")]
    public void ATargetThatIsAContainersOwnAddressIsThatContainer(string address, string upstream)
    {
        var map = Map(
            Build.Listeners(("tcp", "0.0.0.0", 443)),
            Sites(Site("shop.example.org", "443 ssl", upstream)),
            Build.Docker(Container("shop-web", address: address), Container("other", address: "172.18.0.4"))
        );
        AssertWay(map, ShopWeb, Zone.Anywhere, (Shop, RestsOn.EveryAddress), (ShopWeb, RestsOn.NoOpenPort));
        Assert.Equal("routes_to", WaysIn.Of(map, ShopWeb).Path[0].Next!.Kind);
        Assert.DoesNotContain(map.Nodes, n => n.Id.EndsWith("/8080"));
        Assert.Equal(Zone.ContainersOnly, WaysIn.Of(map, "container:other").Seen);
    }

    [Fact]
    public void AnAppInTheCluster()
    {
        Assert.Equal(
            (Zone.ContainersOnly, RestsOn.NoOpenPort),
            Own(Map(Build.Kube(s => s with { Services = [WebService] }, Build.Workload(Build.Healthy))))
        );
        AssertWay(
            Map(
                Build.Kube(
                    s => s with { Services = [WebService with { NodePorts = [new("", 30080, "tcp")] }] },
                    Build.Workload(Build.Healthy)
                )
            ),
            App,
            Zone.Anywhere,
            ("listener:tcp/0.0.0.0/30080", RestsOn.EveryAddress),
            (App, RestsOn.NoOpenPort)
        );
        AssertWay(
            Map(
                Build.Kube(
                    s => s with { Services = [WebService], Ingresses = [Ingress] },
                    Build.Workload(Build.Healthy)
                )
            ),
            App,
            Zone.Unknown,
            (Shop, RestsOn.Ingress),
            (App, RestsOn.NoOpenPort)
        );
        // A cluster that shows us only half does not let us say "only".
        foreach (var list in new[] { "services", "ingresses" })
        {
            Assert.Equal(
                (Zone.Unknown, RestsOn.ClusterNotSeen),
                Own(Map(Build.Kube(s => s with { Denied = [list] }, Build.Workload(Build.Healthy))))
            );
        }

        Assert.Equal(
            (Zone.ContainersOnly, RestsOn.NoOpenPort),
            Own(Map(Build.Kube(s => s with { Denied = ["pvcs"] }, Build.Workload(Build.Healthy))))
        );
        Assert.Equal(
            (Zone.Unknown, RestsOn.NotRunning),
            Own(Map(Build.Kube(Build.Workload(Build.Healthy with { Runs = false }))))
        );
        Assert.Equal(
            (Zone.Unknown, RestsOn.ServerNetwork),
            Own(Map(Build.Kube(Build.Workload(Build.Healthy with { Runs = false }) with { HostNetwork = true })))
        );

        static (Zone, RestsOn) Own(ReachMap map) =>
            WaysIn.Of(map, App) is var way ? (way.Seen, Assert.Single(way.Path).Node.RestsOn!.Value) : default;
    }

    [Fact]
    public void TheWidestWayWinsAndOfTheSameTheShortest()
    {
        var map = Map(
            Build.Listeners(("tcp", "0.0.0.0", 443), ("tcp", "0.0.0.0", 3000), ("tcp", "127.0.0.1", 81)),
            Sites(
                Site("shop.example.org", "443 ssl", "127.0.0.1:3000"),
                Site("in.example.org", "127.0.0.1:81", "127.0.0.1:3000")
            ),
            Build.Docker(Container("shop-web", published: new PortBinding("0.0.0.0", 3000, 80, "tcp")))
        );
        AssertWay(
            map,
            ShopWeb,
            Zone.Anywhere,
            ("listener:tcp/0.0.0.0/3000", RestsOn.EveryAddress),
            (ShopWeb, RestsOn.NoOpenPort)
        );
        // Not known is wider than a private network, and less than what we know to be open.
        var kube = Build.Kube(
            s => s with { Services = [WebService with { NodePorts = [] }], Ingresses = [Ingress] },
            Build.Workload(Build.KContainer(hostPorts: [9000], hostIp: "10.0.0.9"))
        );
        Assert.Equal(Zone.Unknown, WaysIn.Of(Map(kube), App).Seen);
        var open = Build.Kube(
            s => s with { Services = [WebService], Ingresses = [Ingress] },
            Build.Workload(Build.KContainer(hostPorts: [9000]))
        );
        Assert.Equal(Zone.Anywhere, WaysIn.Of(Map(open), App).Seen);
    }

    /// <summary>The web server's files name the site, and the web server does not listen there. So nobody comes in that way.</summary>
    [Fact]
    public void ASiteThatNobodyServesIsNoWayIn()
    {
        var map = Map(
            Build.Listeners(("tcp", "127.0.0.1", 3000)),
            Sites(Site("shop.example.org", "443 ssl", "127.0.0.1:3000"))
        );
        AssertWay(map, Port, Zone.ThisServer, (Port, RestsOn.LoopbackAddress));
        AssertWay(map, Shop, Zone.Unknown, (Shop, RestsOn.NothingListens));
    }

    [Fact]
    public void ATargetOnWhichNothingListens()
    {
        var map = Map(
            Build.Listeners(("tcp", "0.0.0.0", 443)),
            Sites(Site("shop.example.org", "443 ssl", "127.0.0.1:3001", "10.0.0.5:8080"))
        );
        AssertWay(
            map,
            "listener:tcp/127.0.0.1/3001",
            Zone.Unknown,
            ("listener:tcp/127.0.0.1/3001", RestsOn.NothingListens)
        );
        AssertWay(map, "listener:tcp/10.0.0.5/8080", Zone.Unknown, ("listener:tcp/10.0.0.5/8080", RestsOn.NotSeenHere));
        // Docker may open a port that ss does not show. When it did not tell us, we do not say that nothing is there.
        var blind = Map(
            Build.Listeners(("tcp", "0.0.0.0", 443)),
            Sites(Site("shop.example.org", "443 ssl", "127.0.0.1:3001")),
            [Build.Blind("docker", Sight.NotAllowed, "no")]
        );
        Assert.Equal(
            (RestsOn.LoopbackAddress, "web"),
            (
                Node(blind, "listener:tcp/127.0.0.1/3001").RestsOn!.Value,
                Assert.Single(Node(blind, "listener:tcp/127.0.0.1/3001").SeenBy!)
            )
        );
    }

    /// <summary>ss names the interface a port is bound to. The same port without one is open to more.</summary>
    [Fact]
    public void OnePortOnTwoInterfacesKeepsTheWider()
    {
        Listener narrow = new("udp", "0.0.0.0", 67, "docker0", "", 0),
            wide = narrow with { Iface = "" };
        foreach (var items in new[] { new[] { narrow, wide }, [wide, narrow] })
        {
            AssertWay(
                Map([Build.Seen("host.listeners", new Listeners([.. items], false))]),
                "listener:udp/0.0.0.0/67",
                Zone.Anywhere,
                ("listener:udp/0.0.0.0/67", RestsOn.EveryAddress)
            );
        }
        // Docker does not know the interface. What ss said stays.
        var docker = Build.Docker(Container("dns", published: new PortBinding("172.17.0.1", 53, 53, "udp")));
        Assert.Equal(
            Zone.ContainersOnly,
            Node(
                Map(
                    [
                        Build.Seen(
                            "host.listeners",
                            new Listeners([new("udp", "172.17.0.1", 53, "docker0", "", 0)], false)
                        ),
                    ],
                    docker
                ),
                "listener:udp/172.17.0.1/53"
            ).Zone
        );
    }

    [Fact]
    public void ASiteOnAPortAndOnASocketFile()
    {
        var map = Map(
            Build.Listeners(("tcp", "127.0.0.1", 81)),
            Sites(new Site(["in.example.org"], ["127.0.0.1:81", "unix:/run/in.sock"], [], false, "x"))
        );
        Assert.Equal(
            (Zone.ThisServer, RestsOn.LoopbackAddress),
            (Node(map, "site:in.example.org").Zone, Node(map, "site:in.example.org").RestsOn)
        );
        Assert.Equal(["127.0.0.1:81"], Node(map, "site:in.example.org").Doors);
    }

    /// <summary>The row says where a site listens. The narrower doors beside the widest one would say less than is true.</summary>
    [Fact]
    public void ASiteKeepsOnlyTheDoorsOfItsZone()
    {
        var map = Map(
            Build.Listeners(("tcp", "0.0.0.0", 443), ("tcp", "127.0.0.1", 81)),
            Sites(new Site(["shop.example.org"], ["127.0.0.1:81", "443 ssl"], [], true, "x"))
        );
        Assert.Equal(["0.0.0.0:443"], Node(map, Shop).Doors);
    }

    /// <summary>For Docker "no address" is every address of both families. For nginx a star is IPv4 only.</summary>
    [Fact]
    public void WhatAStarMeans()
    {
        Assert.Contains(Map(Build.Docker(Container("a", published: new PortBinding("", 3000, 80, "tcp")))).Nodes, n =>
            n.Id == "listener:tcp/*/3000"
        );
        Assert.Equal(["0.0.0.0:80"], Node(Map(Sites(Site("shop.example.org", "*:80"))), Shop).Doors);
    }

    // ---- one name, several who serve it ----

    [Fact]
    public void ANameKeepsItsWidestDoor()
    {
        Site inside = Site("shop.example.org", "127.0.0.1:81"),
            outside = Site("shop.example.org", "443 ssl"),
            silent = Site("shop.example.org", "80");
        var ss = Build.Listeners(("tcp", "0.0.0.0", 443), ("tcp", "127.0.0.1", 81));
        foreach (var sites in new[] { Sites(inside, outside, silent), Sites(silent, outside, inside) })
        {
            var map = Map(ss, sites);
            Assert.Equal((Zone.Anywhere, RestsOn.EveryAddress), (Node(map, Shop).Zone, Node(map, Shop).RestsOn));
            Assert.Equal(["0.0.0.0:443"], Node(map, Shop).Doors);
            Assert.DoesNotContain(map.Caveats, c => c.Contains("nothing listens"));
        }
    }

    [Fact]
    public void ANameOfTheClusterAndOfTheWebServer()
    {
        var kube = Build.Kube(
            s => s with { Services = [WebService], Ingresses = [Ingress] },
            Build.Workload(Build.Healthy)
        );
        (Zone?, RestsOn?) Both(string listen, params (string, string, int)[] ss) =>
            Node(Map(Build.Listeners(ss), Sites(Site("shop.example.org", listen)), kube), Shop) is var n
                ? (n.Zone, n.RestsOn)
                : default;
        Assert.Equal((Zone.Anywhere, RestsOn.EveryAddress), Both("443 ssl", ("tcp", "0.0.0.0", 443)));
        // On this server only, says the web server. The cluster serves it too, we do not see where: so not "only".
        Assert.Equal((Zone.Unknown, RestsOn.Ingress), Both("127.0.0.1:81", ("tcp", "127.0.0.1", 81)));
        Assert.Equal((Zone.Unknown, RestsOn.Ingress), Both("443 ssl", ("tcp", "0.0.0.0", 22)));
        Assert.Equal(
            ["kube", "web"],
            Node(
                Map(Build.Listeners(("tcp", "0.0.0.0", 443)), Sites(Site("shop.example.org", "443 ssl")), kube),
                Shop
            ).SeenBy
        );
    }

    // ---- findings and nodes ----

    [Fact]
    public void EveryFindingAboutAContainerAnAppOrAPortHasItsNodesAndBack()
    {
        var kinds = new HashSet<string>();
        // What the scanner found stands beside Docker's own answer in every real visit.
        foreach (
            var seen in RuleTests
                .All.Select(c => c.Seen.ToArray())
                .Where(s => s.Any(o => o.Data is DockerState or KubeState or Listeners))
        )
        {
            var map = ReachBuilder.Build(seen);
            foreach (
                var r in Checker
                    .Run(seen, Build.Now)
                    .Found.Select(f => f.Resources[0])
                    .Where(r => r.Type is "container" or "workload" or "app" or "listener")
            )
            {
                kinds.Add(r.Type + " " + r.Uid.Split('/')[0].Split('-')[0]);
                var nodes = WaysIn.NodesOf(map, r.Type, r.Uid);
                Assert.True(nodes.Count > 0, $"{r.Type} {r.Uid} has no node");
                Assert.All(nodes, id =>
                    Assert.Contains(WaysIn.SubjectsOf(Node(map, id)), s => r.Uid == s || r.Uid.StartsWith(s + "/"))
                );
            }
        }
        Assert.Superset(
            new HashSet<string> { "container docker", "app docker", "app kube", "workload shop", "listener tcp" },
            kinds
        );
    }

    [Fact]
    public void AWholeProjectAndAPortOnEveryAddress()
    {
        var map = Map(
            Build.Docker(
                Build.Container("a", project: "shop"),
                Build.Container("b", project: "shop"),
                Build.Container("c", project: "")
            ),
            Build.Listeners(("tcp", "0.0.0.0", 9100), ("tcp", "*", 9100), ("tcp", "10.0.0.9", 9100)),
            Build.Kube(Build.Workload(Build.Healthy))
        );
        Assert.Equal(["container:a", "container:b"], WaysIn.NodesOf(map, "app", "docker-app/shop"));
        Assert.Equal(["container:c"], WaysIn.NodesOf(map, "app", "docker-app/c"));
        Assert.Equal(["container:a"], WaysIn.NodesOf(map, "container", "docker/a"));
        Assert.Equal(["container:a"], WaysIn.NodesOf(map, "container", "docker/a/tcp/5432"));
        Assert.Equal([App], WaysIn.NodesOf(map, "app", "kube-app/shop"));
        Assert.Equal([App], WaysIn.NodesOf(map, "workload", "shop/Deployment/web/side"));
        Assert.Equal(
            ["listener:tcp/0.0.0.0/9100", "listener:tcp/*/9100"],
            WaysIn.NodesOf(map, "listener", "tcp/0.0.0.0/9100")
        );
        Assert.Equal(["listener:tcp/10.0.0.9/9100"], WaysIn.NodesOf(map, "listener", "tcp/10.0.0.9/9100"));
        Assert.Empty(WaysIn.NodesOf(map, "containers", "docker/stopped-containers"));
        Assert.Empty(WaysIn.NodesOf(map, "container", "docker/gone"));
        Assert.Empty(WaysIn.NodesOf(map, "container", "docker/ab")); // a longer name is another container
        Assert.Equal(["docker/a", "docker-app/shop"], WaysIn.SubjectsOf(Node(map, "container:a")));
    }

    [Fact]
    public void AProgramIsWhereItsPortsAre()
    {
        var map = Map(
            [
                Build.Seen(
                    "host.listeners",
                    new Listeners(
                        [new("tcp", "127.0.0.1", 81, "", "one", 1), new("tcp", "10.0.0.9", 81, "", "one", 1)],
                        true
                    )
                ),
            ],
            Build.Basics(groups: ("docker", ["anna"]))
        );
        Assert.Equal(
            (Zone.PrivateNetwork, "listener:tcp/10.0.0.9/81"),
            WaysIn.Of(map, "process:one") is var way ? (way.Seen, way.Path[0].Node.Id) : default
        );
        Assert.Equal(Zone.Unknown, WaysIn.Of(map, "account:anna").Seen);
    }

    [Fact]
    public void WhatIsNotInTheMapIsNotKnown() =>
        Assert.Equal(
            (Zone.Unknown, 0),
            WaysIn.Of(Map([]), "container:gone") is var way ? (way.Seen, way.Path.Count) : default
        );

    // ---- the file ----

    private static ReachMap Full() =>
        ReachBuilder.Build([
            .. RuleTests.All.SelectMany(c => c.Seen).GroupBy(o => o.Probe).SelectMany(g => g),
            .. Sites(Site("shop.example.org", "443 ssl", "127.0.0.1:3000"), Site("in.example.org", "unix:/run/x.sock")),
        ]);

    private static string Json(ReachMap map) => JsonSerializer.Serialize(map, CheckupJson.Default.ReachMap);

    [Fact]
    public void TheFileSaysItsFormatFirstAndKeepsToIt()
    {
        Assert.StartsWith("{\"format\":\"senn.reach/v0\",", Json(Full()).Replace("\n", "").Replace(" ", ""));
        foreach (var map in RuleTests.All.Select(c => ReachBuilder.Build([.. c.Seen])).Append(Full()))
        {
            Assert.Null(Schema.CheckReach(Json(map)));
        }

        Assert.NotNull(Schema.CheckReach(Json(Full()).Replace("senn.reach/v0", "senn.reach/v1")));
        Assert.NotNull(Schema.CheckReach(Json(Full()).Replace("\"every_address\"", "\"some_address\"")));
    }

    [Fact]
    public void EveryReasonAndZoneIsInTheSchema()
    {
        var defs = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "reach.v0.schema.json")))![
            "$defs"
        ]!;
        string[] Words(string of) => [.. defs[of]!["enum"]!.AsArray().Select(w => w!.GetValue<string>())];
        Assert.Equal(Enum.GetValues<RestsOn>().Select(CheckupJson.WordOf), Words("rests_on"));
        Assert.Equal(Enum.GetValues<Zone>().Select(CheckupJson.ZoneText), Words("zone"));
        Assert.Equal(Enum.GetValues<UnreadPart>().Select(CheckupJson.WordOf), Words("unread_part"));
        Assert.Equal(
            Enum.GetValues<Reaches>().Select(CheckupJson.WordOf),
            JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "reach.v0.schema.json")))![
                "properties"
            ]!["unread"]!["items"]!["properties"]!["reaches"]!["enum"]!
                .AsArray()
                .Select(w => w!.GetValue<string>())
        );
        Assert.All(Enum.GetValues<UnreadPart>(), p =>
            Assert.Contains("unread." + CheckupJson.WordOf(p), Checkup.Notes.Wording.All.Keys)
        );
    }

    [Fact]
    public void AMapFromBeforeTheFormatIsStillRead()
    {
        const string old = """
            { "nodes": [ { "id": "listener:tcp/10.0.0.9/3000", "kind": "listener", "name": "10.0.0.9:3000", "zone": "private_network" },
                         { "id": "container:shop-web", "kind": "container", "name": "shop-web", "zone": null } ],
              "edges": [ { "from": "listener:tcp/10.0.0.9/3000", "to": "container:shop-web", "kind": "published_by", "probe": "docker", "seen_at": "2030-03-05T06:00:00+00:00" } ],
              "caveats": [], "tunnels": [] }
            """;
        var map = JsonSerializer.Deserialize(old, CheckupJson.Default.ReachMap)!;
        Assert.Null(map.Format);
        Assert.Equal(2, map.Nodes.Count);
        Assert.All(map.Nodes, n => Assert.Null(n.RestsOn));
        // It does not say on which network the container is. So the private address is not all there may be.
        Assert.Equal(Zone.Unknown, WaysIn.Of(map, ShopWeb).Seen);
        Assert.Equal("senn.reach/v0", JsonSerializer.Deserialize(Json(Full()), CheckupJson.Default.ReachMap)!.Format);
    }

    /// <summary>By hand, by an older version or by a newer one. What cannot be read counts as not known, and nothing stops.</summary>
    [Fact]
    public void AMapFromSomewhereElseNeverStopsUs()
    {
        const string odd = """
            { "format": "senn.reach/v0", "tunnels": null, "extra": 1,
              "unread": [ null, { "what": "a_new_word", "count": 1, "names": null } ],
              "nodes": [ null, { "id": "site:old.example.org", "kind": "site", "name": "old.example.org", "zone": "anywhere", "rests_on": "every_address" },
                         { "id": "site:half.example.org", "kind": "site", "name": "half.example.org", "zone": "anywhere", "rests_on": "every_address", "doors": [ "nothing" ] },
                         { "id": "listener:tcp/127.0.0.1/1", "kind": "listener", "name": "127.0.0.1:1", "zone": "this_server", "rests_on": "a_new_word" },
                         { "id": "listener:tcp/127.0.0.1/2", "kind": "listener", "name": "127.0.0.1:2", "zone": "a_new_word", "rests_on": 5 },
                         { "id": "listener:tcp/127.0.0.1/3", "kind": "listener", "name": "127.0.0.1:3", "zone": "this_server", "rests_on": "loopback_address" },
                         { "id": "listener:tcp/127.0.0.1/3", "kind": "listener", "name": "127.0.0.1:3", "zone": "private_network", "rests_on": "private_address" },
                         { "id": "listener:what", "kind": "listener", "name": "what", "zone": "this_server" },
                         { "id": "container:x", "kind": "container" }, { "kind": "container" } ],
              "edges": [ null, { "from": "site:gone", "to": "container:x", "kind": "routes_to" }, { "from": "container:x" } ] }
            """;
        var map = JsonSerializer.Deserialize(odd, CheckupJson.Default.ReachMap)!.Mended();
        Assert.All(
            new[] { "listener:tcp/127.0.0.1/1", "listener:tcp/127.0.0.1/2", "container:x", "listener:what" },
            id => Assert.Equal(Zone.Unknown, WaysIn.Of(map, id).Seen)
        );
        Assert.Equal(Zone.PrivateNetwork, WaysIn.Of(map, "listener:tcp/127.0.0.1/3").Seen);
        Assert.Equal(6, map.Nodes.Count);
        Assert.Single(map.Unread);
        // The note is made from it too. An old site does not say on which address it is served.
        var note = Checkup.Notes.NoteRenderer.Render(Build.Visit("v") with { Reach = map });
        Assert.Contains(
            "- site old.example.org\n  We know this from: we cannot tell where the web server listens for it.",
            ReachRows.Apart(note)
        );
        Assert.Contains(
            "- site half.example.org\n  We know this from: we cannot tell where the web server listens for it.",
            ReachRows.Apart(note)
        );
        var empty = JsonSerializer.Deserialize("{}", CheckupJson.Default.ReachMap)!.Mended();
        Assert.Empty(empty.Nodes);
        Assert.Equal(Zone.Unknown, WaysIn.Of(empty, "x").Seen);
    }

    [Fact]
    public void OfTwoNodesWithOneIdTheWiderCounts()
    {
        Node narrow =
                new("listener:tcp/10.0.0.9/1", "listener", "10.0.0.9:1", Zone.PrivateNetwork)
                {
                    RestsOn = RestsOn.PrivateAddress,
                },
            wide = narrow with { Zone = Zone.Anywhere, RestsOn = RestsOn.PublicAddress };
        foreach (var nodes in new[] { new[] { narrow, wide }, [wide, narrow] })
        {
            var map = new ReachMap(nodes, [], []) { Format = "senn.reach/v0" };
            Assert.Equal(Zone.Anywhere, WaysIn.Of(map, narrow.Id).Seen);
            Assert.Equal(wide, Assert.Single(map.Mended().Nodes));
        }
    }

    /// <summary>Without a format nobody says what was not read. So "only from this server" is no more than what was seen.</summary>
    [Fact]
    public void AnOldMapIsNotSureOfWhatIsInside()
    {
        ReachMap Of(string? format) =>
            new([new("listener:tcp/127.0.0.1/1", "listener", "127.0.0.1:1", Zone.ThisServer)], [], [])
            {
                Format = format,
            };
        Assert.Equal(
            (Zone.ThisServer, Zone.Anywhere),
            WaysIn.Of(Of(null), "listener:tcp/127.0.0.1/1") is var old ? (old.Seen, old.AtMost) : default
        );
        Assert.Equal(Zone.ThisServer, WaysIn.Of(Of("senn.reach/v0"), "listener:tcp/127.0.0.1/1").AtMost);
    }

    /// <summary>One look at the edges for the whole note. With one for each row 3000 sites took many seconds.</summary>
    [Fact]
    public void ManySitesTakeNoTime()
    {
        var map = Map(
            Build.Listeners([
                ("tcp", "0.0.0.0", 443),
                .. Enumerable.Range(10000, 3000).Select(p => ("tcp", "127.0.0.1", p)),
            ]),
            Sites([
                .. Enumerable
                    .Range(0, 3000)
                    .Select(i => Site($"s{i}.example.org", "443 ssl", $"127.0.0.1:{10000 + i}")),
            ])
        );
        var started = System.Diagnostics.Stopwatch.StartNew();
        Checkup.Notes.NoteRenderer.Render(Build.Visit("v") with { Reach = map });
        Assert.InRange(started.Elapsed.TotalSeconds, 0, 4);
    }
}
