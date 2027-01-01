using System.Text.Json;
using Checkup.Json;
using Checkup.Probes;
using Checkup.Reach;
using Checkup.Tests.Support;

namespace Checkup.Tests;

public class ReachTests
{
    private static ReachMap Map(params IEnumerable<Observation>[] parts) =>
        ReachBuilder.Build([.. parts.SelectMany(p => p)]);

    private static Observation[] Sites(params Site[] sites) =>
        [Build.Seen("web", new WebState("www-data", sites, [], []))];

    private static Site Site(string name, string listen, params string[] upstreams) =>
        new([name], [listen], upstreams, false, "/etc/nginx/x");

    /// <summary>node, edge kind, node, edge kind, node ...</summary>
    private static void AssertPath(ReachMap map, params string[] path)
    {
        for (var i = 0; i + 2 < path.Length; i += 2)
        {
            Assert.Contains(map.Edges, e => e.From == path[i] && e.Kind == path[i + 1] && e.To == path[i + 2]);
        }

        Assert.All(path.Where((_, i) => i % 2 == 0), id => Assert.Contains(map.Nodes, n => n.Id == id));
    }

    private static readonly KService WebService = new(
        "shop",
        "web",
        "ClusterIP",
        "10.43.0.9",
        [80],
        [],
        new Dictionary<string, string> { ["app"] = "web" }
    );

    [Theory]
    [InlineData("0.0.0.0", "", Zone.Anywhere)]
    [InlineData("::", "", Zone.Anywhere)]
    [InlineData("*", "", Zone.Anywhere)]
    [InlineData("203.0.113.9", "eth0", Zone.Anywhere)]
    [InlineData("127.0.0.1", "", Zone.ThisServer)]
    [InlineData("127.0.0.53", "lo", Zone.ThisServer)]
    [InlineData("::1", "", Zone.ThisServer)]
    [InlineData("::ffff:127.0.0.1", "", Zone.ThisServer)]
    [InlineData("100.64.0.7", "tailscale0", Zone.PrivateNetwork)]
    [InlineData("10.1.2.3", "eth1", Zone.PrivateNetwork)]
    [InlineData("172.17.0.1", "docker0", Zone.ContainersOnly)]
    [InlineData("10.42.0.1", "cni0", Zone.ContainersOnly)]
    [InlineData("what", "", Zone.Unknown)]
    public void ZoneOfAddress(string addr, string iface, Zone want) =>
        Assert.Equal(
            want,
            Map(Build.ListenersOn(iface, ("tcp", addr, 1000))).Nodes.Single(n => n.Kind == "listener").Zone
        );

    [Fact]
    public void SiteToUpstream()
    {
        var m = Map(
            Sites(Site("shop.example.org", "443 ssl", "127.0.0.1:3000")),
            Build.Listeners(("tcp", "127.0.0.1", 3000), ("tcp", "0.0.0.0", 443)),
            Build.Docker(Build.Container("shop-web", published: [new("127.0.0.1", 3000, 8080, "tcp")]))
        );
        AssertPath(
            m,
            "site:shop.example.org",
            "fronted_by",
            "listener:tcp/127.0.0.1/3000",
            "published_by",
            "container:shop-web"
        );
        Assert.Equal(Zone.Anywhere, m.Nodes.Single(n => n.Id == "site:shop.example.org").Zone);
        Assert.DoesNotContain(m.Caveats, c => c.Contains("We could not see which program holds"));
    }

    [Fact]
    public void SiteToListenerOnAllAddresses() =>
        AssertPath(
            Map(
                Sites(Site("a.example.org", "127.0.0.1:81", "localhost:3000")),
                Build.Listeners(("tcp", "0.0.0.0", 3000))
            ),
            "site:a.example.org",
            "fronted_by",
            "listener:tcp/0.0.0.0/3000"
        );

    [Fact]
    public void SiteToWorkloadByClusterAddress() =>
        AssertPath(
            Map(
                Sites(Site("shop.example.org", "443 ssl", "10.43.0.9:80")),
                Build.Kube(s => s with { Services = [WebService] }, Build.Workload(Build.Healthy))
            ),
            "site:shop.example.org",
            "routes_to",
            "workload:shop/Deployment/web"
        );

    [Fact]
    public void AnotherMachineIsNotADoorOfThisServer()
    {
        var m = Map(
            Sites(Site("a.example.org", "443 ssl", "10.0.0.5:8080")),
            Build.Listeners(("tcp", "0.0.0.0", 8080))
        );
        AssertPath(m, "site:a.example.org", "fronted_by", "listener:tcp/10.0.0.5/8080");
        Assert.Equal(Zone.Unknown, m.Nodes.Single(n => n.Id == "listener:tcp/10.0.0.5/8080").Zone);
    }

    [Fact]
    public void IngressToWorkload()
    {
        var other = Build.Workload(Build.Healthy) with
        {
            Name = "other",
            Labels = new Dictionary<string, string> { ["app"] = "other" },
        };
        var m = Map(
            Build.Kube(
                s =>
                    s with
                    {
                        Services = [WebService],
                        Ingresses = [new("shop", "in", ["shop.example.org"], ["web"], true)],
                    },
                Build.Workload(Build.Healthy),
                other
            )
        );
        AssertPath(m, "site:shop.example.org", "routes_to", "workload:shop/Deployment/web");
        Assert.DoesNotContain(m.Edges, e => e.To == "workload:shop/Deployment/other");
    }

    [Fact]
    public void NodePortIsOpenOnTheServer()
    {
        // The cluster opens these with firewall rules, so ss does not show them.
        var m = Map(
            Build.Kube(
                s => s with { Services = [WebService with { Type = "NodePort", NodePorts = [new("", 30080, "tcp")] }] },
                Build.Workload(Build.Healthy)
            )
        );
        AssertPath(m, "listener:tcp/0.0.0.0/30080", "published_by", "workload:shop/Deployment/web");
        Assert.Equal(Zone.Anywhere, m.Nodes.Single(n => n.Kind == "listener").Zone);
    }

    [Fact]
    public void WebServerHoldsThePortsItsFilesName()
    {
        // Without root ss does not name the web server, but its own files say where it listens.
        var m = Map(
            Sites(Site("shop.example.org", "443 ssl")),
            Build.Listeners(("tcp", "0.0.0.0", 443), ("tcp", "0.0.0.0", 9100))
        );
        AssertPath(m, "listener:tcp/0.0.0.0/443", "held_by", "process:nginx");
        Assert.Equal("web", m.Edges.Single(e => e.Kind == "held_by").Probe);
        Assert.Contains("We could not see which program holds 1 listener.", m.Caveats);
    }

    [Fact]
    public void ListenerWithoutOwner()
    {
        var m = Map(Build.Listeners(("tcp", "0.0.0.0", 9100)));
        Assert.Contains(m.Nodes, n => n.Id == "listener:tcp/0.0.0.0/9100");
        Assert.DoesNotContain(m.Edges, e => e.Kind == "held_by");
        Assert.Contains("We could not see which program holds 1 listener.", m.Caveats);
    }

    [Fact]
    public void ListenerWithOwner()
    {
        var m = Map([Build.Seen("host.listeners", new Listeners([new("tcp", "0.0.0.0", 22, "", "sshd", 1)], true))]);
        AssertPath(m, "listener:tcp/0.0.0.0/22", "held_by", "process:sshd");
        Assert.DoesNotContain(m.Caveats, c => c.Contains("which program holds"));
    }

    [Fact]
    public void CredentialFileReaders()
    {
        var m = Map(
            Build.Basics(
                files: [Build.File("/srv/.env", (UnixFileMode)0b110_100_000, group: true)],
                groups: ("docker", ["anna"])
            )
        );
        AssertPath(m, "account:anna", "can_read", "credential_file:/srv/.env");
        AssertPath(m, "group:deploy", "can_read", "credential_file:/srv/.env");
        AssertPath(m, "account:anna", "member_of", "group:docker");
        Assert.DoesNotContain(m.Nodes, n => n.Name == "everyone");
    }

    [Fact]
    public void EveryoneReadsOnlyWhatIsReallyOpen()
    {
        var mode = (UnixFileMode)0b110_100_100;
        var m = Map(
            Build.Basics(
                files: [Build.File("/srv/.env", mode, group: true, everyone: true), Build.File("/home/anna/.env", mode)]
            )
        );
        AssertPath(m, "account:everyone", "can_read", "credential_file:/srv/.env");
        Assert.Single(m.Edges, e => e.To == "credential_file:/home/anna/.env");
    }

    [Fact]
    public void EveryEdgeHasEvidence()
    {
        var m = ReachBuilder.Build([
            .. RuleTests.All.SelectMany(c => c.Seen).GroupBy(o => o.Probe).SelectMany(g => g),
            .. Sites(Site("shop.example.org", "443 ssl", "127.0.0.1:3000")),
        ]);
        Assert.NotEmpty(m.Edges);
        Assert.All(m.Edges, e =>
        {
            Assert.NotEmpty(e.Probe);
            Assert.NotEqual(default, e.SeenAt);
            Assert.Contains(m.Nodes, n => n.Id == e.From);
            Assert.Contains(m.Nodes, n => n.Id == e.To);
        });
        Assert.Distinct(m.Nodes.Select(n => n.Id));
        Assert.Distinct(m.Edges.Select(e => (e.From, e.To, e.Kind)));
    }

    [Fact]
    public void WrittenMapKeepsItsLinks()
    {
        // The scrubber sees every text we write. It must not take "credential_file:/srv/.env" for a secret.
        var m = Map(
            Build.Basics(
                files:
                [
                    Build.File("/srv/.env", (UnixFileMode)0b110_000_000),
                    Build.File("/srv/a.key", (UnixFileMode)0b110_000_000),
                ]
            )
        );
        var back = JsonSerializer.Deserialize(
            JsonSerializer.Serialize(m, CheckupJson.Default.ReachMap),
            CheckupJson.Default.ReachMap
        )!;
        Assert.Equal(m.Nodes, back.Nodes);
        Assert.Equal(m.Edges, back.Edges);
    }

    [Fact]
    public void FirewallCaveat()
    {
        const string sentence =
            "We read this from inside the server. We could not read the firewall, and we did not test from the internet, so 'anywhere' means 'not limited by the program itself'.";
        Assert.Contains(sentence, Map([]).Caveats);
        Assert.Contains(sentence, Map(Build.Listeners(("tcp", "0.0.0.0", 1))).Caveats);
    }

    [Fact]
    public void BlindListenersAreSaid() =>
        Assert.Contains(Map([Build.Blind("host.listeners", Sight.ToolMissing, "ss is not installed")]).Caveats, c =>
            c.Contains("ss is not installed")
        );
}
