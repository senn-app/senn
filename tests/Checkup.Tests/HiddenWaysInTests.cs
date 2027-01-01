using Checkup.Notes;
using Checkup.Probes;
using Checkup.Reach;
using Checkup.Records;
using Checkup.Rules;
using Checkup.Run;
using Checkup.Tests.Support;

namespace Checkup.Tests;

/// <summary>
/// Seeing less, or not understanding something, never puts a row into a narrower group. What goes in here is what ss,
/// nginx's files and kubectl really look like, and it goes through our readers.
/// </summary>
public partial class HiddenWaysInTests
{
    private const string Anywhere = "From anywhere",
        NotKnown = "Not known",
        Private = "From the private network",
        ThisServer = "Only from this server",
        Containers = "Only from this server and its containers";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---- a made-up server ----

    private static string Site(string name, string listen, string target) =>
        $"server {{ listen {listen}; server_name {name}; location / {{ proxy_pass {target}; }} }}\n";

    private static async Task<Observation> Nginx(string conf, params (string Path, string Text, bool Shut)[] more)
    {
        using var tree = new TempTree();
        if (conf != "")
        {
            tree.Add("etc/nginx/nginx.conf", conf);
        }

        foreach (var (path, text, shut) in more)
        {
            _ = shut ? tree.AddUnreadable(path) : tree.Add(path, text);
        }

        return await new Web(TestProbes.NoDial).RunAsync(
            new ProbeEnv(new FakeRunner([]), new FixedClock(), tree.Root, "/nonexistent.sock", null),
            Ct
        );
    }

    /// <summary>"0.0.0.0:443", "[::1]:3000 node", "udp 127.0.0.1:53", "203.0.113.9%lo:5432". On a server with a public address of its own.</summary>
    private static Task<Observation> Ss(params string[] listeners) =>
        SsOn(new() { ["203.0.113.250"] = "eth9" }, listeners);

    /// <param name="addresses">What the network cards have: address, then the name of the interface.</param>
    private static async Task<Observation> SsOn(Dictionary<string, string> addresses, params string[] listeners)
    {
        // An ss that names nothing at all is no answer, so there is always one program that nobody asks about.
        listeners = listeners is [] ? ["127.0.0.1:60000 other"] : listeners;
        string Lines(bool udp) =>
            string.Concat(
                listeners
                    .Where(l => l.StartsWith("udp ") == udp)
                    .Select(l => (udp ? l[4..] : l).Split(' '))
                    .Select(p =>
                        $"{(udp ? "UNCONN" : "LISTEN")} 0 511 {p[0]} 0.0.0.0:*{(p.Length > 1 ? $" users:((\"{p[1]}\",pid=7,fd=3))" : "")}\n"
                    )
            );
        return await new HostListeners(() => addresses).RunAsync(
            new ProbeEnv(
                new FakeRunner([])
                    .With("ss.tcp", FakeRunner.Result(RunOutcome.Ok, Lines(false)))
                    .With("ss.udp", FakeRunner.Result(RunOutcome.Ok, Lines(true))),
                new FixedClock(),
                "/nonexistent",
                "/nonexistent.sock",
                null
            ),
            Ct
        );
    }

    private static async Task<Observation> Cluster(string services, string ingresses)
    {
        const string pods =
            """{"items":[{"metadata":{"namespace":"shop","name":"web-1","labels":{"app":"web"},"ownerReferences":[{"kind":"StatefulSet","name":"web","controller":true}]},"spec":{"containers":[{"name":"web","image":"shop:1"}]},"status":{"phase":"Running","containerStatuses":[{"name":"web","restartCount":0,"state":{"running":{}}}]}}]}""";
        static RunResult List(string items) => FakeRunner.Result(RunOutcome.Ok, $$"""{"items":[{{items}}]}""");
        var runner = new FakeRunner([])
            .With("kubectl.pods", FakeRunner.Result(RunOutcome.Ok, pods))
            .With("kubectl.services", List(services))
            .With("kubectl.ingresses", List(ingresses));
        foreach (var kind in new[] { "networkpolicies", "cronjobs", "pvcs", "kustomizations", "helmreleases" })
        {
            runner.With("kubectl." + kind, List(""));
        }

        return await new Kube().RunAsync(
            new ProbeEnv(runner, new FixedClock(), "/nonexistent", "/nonexistent.sock", "/some/config"),
            Ct
        );
    }

    private const string App = "workload:shop/StatefulSet/web",
        ClusterIpService =
            """{"metadata":{"namespace":"shop","name":"web"},"spec":{"type":"ClusterIP","clusterIP":"10.43.0.9","selector":{"app":"web"},"ports":[{"port":80}]}}""";

    private static Container Container(
        string name,
        string network = "shop_default",
        string address = "",
        params PortBinding[] published
    ) =>
        Build.Container(name, published: published) with
        {
            NetworkMode = network,
            Networks = [new(network, address == "" ? [] : [address])],
        };

    private static PortBinding Port(string ip, int port) => new(ip, port, 80, "tcp");

    private static string Reach(params Observation[] seen)
    {
        var (found, not) = Checker.Run(seen, Build.Now);
        return ReachRows.WithoutTheUnseenTunnel(
            ReachRows.Apart(
                CheckupTests.Section(
                    NoteRenderer.Render(
                        new Visit(
                            "v",
                            "testhost",
                            Build.Now,
                            true,
                            seen,
                            found,
                            not,
                            ReachBuilder.Build(seen),
                            "",
                            default
                        )
                    ),
                    "What can reach what"
                )
            )
        );
    }

    /// <summary>The headings this row stands under, without what comes after "unless".</summary>
    private static string[] Groups(string reach, string row)
    {
        var (at, found) = ("", new List<string>());
        foreach (var line in reach.Split('\n'))
        {
            if (line.StartsWith("**"))
            {
                at = line.Trim('*').Split(", unless")[0];
            }
            else if (line.StartsWith("- " + row))
            {
                found.Add(at);
            }
        }
        return [.. found];
    }

    private static void AssertGroup(string group, string reach, string row) =>
        Assert.True(
            Groups(reach, row) is [var only] && only == group,
            $"{row}: wanted once under {group}, is under [{string.Join(", ", Groups(reach, row))}] in:\n{reach}"
        );

    private static Zone From(string id, params Observation[] seen) => WaysIn.Of(ReachBuilder.Build(seen), id).Seen;

    private static Zone AtMost(string id, params Observation[] seen) => WaysIn.Of(ReachBuilder.Build(seen), id).AtMost;

    // ---- 1. addresses are places ----

    [Theory]
    [InlineData("443 ssl", "http://127.0.0.1:3000", "[::ffff:127.0.0.1]:3000")]
    [InlineData("443 ssl", "http://[::ffff:127.0.0.1]:3000", "127.0.0.1:3000")]
    [InlineData("443 ssl", "http://localhost:3000", "[::1]:3000")]
    [InlineData("443 ssl", "http://localhost:3000", "127.0.0.1:3000")]
    [InlineData("443 ssl", "http://0.0.0.0:3000", "127.0.0.1:3000")]
    [InlineData("443 ssl", "http://[::]:3000", "[::1]:3000")]
    [InlineData("443 udp", "127.0.0.1:3000", "udp 127.0.0.1:3000")]
    public async Task ATargetIsAPlaceAndNotAText(string listen, string target, string listener)
    {
        var web = await Nginx(Site("shop.example.org", listen, target));
        var ss = await Ss("0.0.0.0:443 nginx", "udp 0.0.0.0:443 nginx", listener + " node");
        // With Docker shut the note takes another branch: then we do not know who else could be there.
        foreach (
            var seen in new Observation[][] { [ss, web], [ss, web, Build.Blind("docker", Sight.NotAllowed, "no")] }
        )
        {
            var reach = Reach(seen);
            AssertGroup(Anywhere, reach, "port 3000");
            Assert.DoesNotContain("nothing listens there", reach);
            Assert.DoesNotContain("not seen on this server", reach);
        }
    }

    [Fact]
    public async Task NothingListensIsStillSaidWhenWeLookedEverywhere()
    {
        var web = await Nginx(Site("shop.example.org", "443 ssl", "http://localhost:3001"));
        Assert.Contains("(nothing listens there)", Reach(await Ss("0.0.0.0:443 nginx", "10.0.0.9:3001 node"), web));
        // A line of ss that we could not read may be the one.
        Assert.DoesNotContain("nothing listens there", Reach(await Ss("0.0.0.0:443 nginx", "what"), web));
    }

    /// <summary>What Docker or the cluster could not tell us may be the port a site leads to.</summary>
    [Fact]
    public async Task NothingListensIsNotSaidWhileAPortMayBeHidden()
    {
        var (web, ss) = (
            await Nginx(Site("shop.example.org", "443 ssl", "http://127.0.0.1:3001")),
            await Ss("0.0.0.0:443 nginx")
        );
        Assert.Contains("nothing listens there", Reach(ss, web));
        Assert.Contains("nothing listens there", Reach(ss, web, Build.Blind("docker", Sight.NotPresent, "none")));
        foreach (
            var hides in new[]
            {
                Build.Blind("docker", Sight.NotAllowed, "no"),
                Build.Blind("kube", Sight.Failed, "no"),
                NoKubeconfig,
                Build.Kube(s => s with { Denied = ["services"] }, Build.Workload(Build.Healthy))[0],
                Build.Seen("docker", new DockerState([], 0, 0, 0, 0, 1, ["hidden"])),
            }
        )
        {
            Assert.DoesNotContain("nothing listens there", Reach(ss, web, hides));
        }
    }

    /// <summary>ss writes the address in one way and Docker in the other. It is one port, and it stands in one group.</summary>
    [Fact]
    public async Task OnePlaceWrittenInTwoWaysIsOneListener()
    {
        Observation[] seen =
        [
            await Ss("[::ffff:127.0.0.1]:3000"),
            Build.Docker(Container("shop-web", published: Port("127.0.0.1", 3000)))[0],
        ];
        Assert.Equal(
            ["host.listeners", "docker"],
            Assert.Single(ReachBuilder.Build(seen).Nodes, n => n.Kind == "listener").SeenBy
        );
        AssertGroup(ThisServer, Reach(seen), "port 3000 (tcp) on ::ffff:127.0.0.1: container shop-web");
    }

    [Fact]
    public async Task OneProgramOnTwoAddressesIsOneRow()
    {
        var reach = Reach(await Ss("10.0.0.9:5432 postgres", "127.0.0.1:5432 postgres"));
        AssertGroup(Private, reach, "port 5432");
        Assert.Contains(
            "the private address 10.0.0.9 and 127.0.0.1",
            reach.Replace("127.0.0.1 and the private address 10.0.0.9", "the private address 10.0.0.9 and 127.0.0.1")
        );
    }

    // ---- 2. a site behind a site ----

    [Theory]
    [InlineData("127.0.0.1:8081", "http://127.0.0.1:8081", "127.0.0.1:8081 nginx")]
    [InlineData("127.0.0.1:8081", "http://localhost:8081", "127.0.0.1:8081 nginx")]
    [InlineData("127.0.0.1:443", "http://127.0.0.1:443", "")] // nginx opens only the wider one of the two
    [InlineData("unix:/run/in.sock", "http://unix:/run/in.sock", "")]
    public async Task ASiteThatPassesOnToASiteIsFollowedToTheEnd(string inner, string target, string listener)
    {
        var web = await Nginx(
            Site("shop.example.org", "443 ssl", target)
                + Site("in.example.org", inner, "http://127.0.0.1:3000")
                + Site("alone.example.org", "127.0.0.1:8099", "http://127.0.0.1:3009")
        );
        Observation[] seen =
        [
            await Ss([
                "0.0.0.0:443 nginx",
                "127.0.0.1:3000",
                "127.0.0.1:3009 x",
                "127.0.0.1:8099 nginx",
                .. listener == "" ? (string[])[] : [listener],
            ]),
            web,
            Build.Docker(Container("shop-web", published: Port("127.0.0.1", 3000)))[0],
        ];
        var reach = Reach(seen);
        AssertGroup(Anywhere, reach, "site in.example.org");
        AssertGroup(Anywhere, reach, "port 3000 (tcp): container shop-web");
        AssertGroup(ThisServer, reach, "site alone.example.org");
        AssertGroup(ThisServer, reach, "port 3009");
        Assert.Contains(
            "The site shop.example.org passes it on.",
            reach.Split('\n').SkipWhile(l => !l.StartsWith("- site in.")).ElementAt(1)
        );
        Assert.Equal(Zone.Anywhere, From("container:shop-web", seen));
        Assert.Equal(
            "site:shop.example.org",
            WaysIn.Of(ReachBuilder.Build(seen), "container:shop-web").Path[0].Node.Id
        );
        // Without ss the files say the same.
        Assert.Equal(Zone.Anywhere, From("container:shop-web", web, seen[2]));
    }

    // ---- 3. an ingress for every name ----

    [Theory]
    [InlineData("""{"rules":[{"http":{"paths":[{"backend":{"service":{"name":"web"}}}]}}]}""")]
    [InlineData("""{"defaultBackend":{"service":{"name":"web"}}}""")]
    [InlineData("""{"defaultBackend":{"service":{"name":"web"}},"rules":[{"host":"other.example.org"}]}""")]
    public async Task AnIngressWithoutAHostLeadsToItsApp(string spec)
    {
        var kube = await Cluster(
            ClusterIpService,
            $$"""{"metadata":{"namespace":"shop","name":"in"},"spec":{{spec}}}"""
        );
        var reach = Reach(kube);
        Assert.Equal(Zone.Unknown, From(App, kube));
        AssertGroup(NotKnown, reach, "site without a name in the ingress shop/in, passed on to app shop/web");
        Assert.DoesNotContain("no ingress names them", reach);
        Assert.DoesNotContain(Containers, reach);
    }

    // ---- 4. what we did not read at the web server ----

    /// <summary>The same server each time: port 3000 is behind a site, and we cannot tell.</summary>
    [Theory]
    [InlineData("file", "the web server", "/etc/nginx/sites/shop.conf")]
    [InlineData("variable", "the web server", "targets in the web server's files that we did not understand (1)")]
    [InlineData("name", "the web server", "app.example.org")]
    [InlineData("failed", "the web server", "the files of the web server")]
    [InlineData("listen", "the web server", "lines that say where the web server listens")]
    [InlineData("caddy", "Caddy", "what Caddy passes on")]
    [InlineData("haproxy in a container", "HAProxy in container front", "what HAProxy in container front passes on")]
    [InlineData("nobody knows who", "the program on port 443", "what the program on port 443 passes on")]
    [InlineData("ss", "a program that we did not see", "what listens on this server")]
    public async Task WhatWeDidNotReadIsSaidAndMayBeOpenToAnywhere(string what, string who, string notRead)
    {
        var web = what switch
        {
            "file" => await Nginx(
                "include /etc/nginx/sites/*.conf; " + Site("other.example.org", "443 ssl", "http://127.0.0.1:3009"),
                ("etc/nginx/sites/shop.conf", "", true)
            ),
            "variable" => await Nginx(Site("shop.example.org", "443 ssl", "http://$up")),
            "name" => await Nginx(Site("shop.example.org", "443 ssl", "http://app.example.org:3000")),
            "listen" => await Nginx(Site("shop.example.org", "8000-8001", "http://127.0.0.1:3009")),
            "failed" => Build.Blind("web", Sight.Failed, "it broke"),
            _ => await Nginx(""),
        };
        var ss =
            what == "ss"
                ? Build.Blind("host.listeners", Sight.ToolMissing, "ss is not installed")
                : await Ss(
                    what switch
                    {
                        "caddy" => "*:443 caddy",
                        "haproxy in a container" => "0.0.0.0:443 docker-proxy",
                        "nobody knows who" => "0.0.0.0:443",
                        _ => "0.0.0.0:443 nginx",
                    },
                    "127.0.0.1:3000",
                    "127.0.0.1:3009 x"
                );
        var docker = Build.Docker([
            Container("shop-web", published: Port("127.0.0.1", 3000)),
            Container("shop-db"),
            .. what == "haproxy in a container"
                ? (Container[])
                    [
                        Container("front", published: Port("0.0.0.0", 443)) with
                        {
                            Image = "docker.example.org/library/haproxy:3",
                        },
                    ]
                : [],
        ])[0];

        var reach = Reach(ss, web, docker);
        // Where it listens is still true. So the rows stay, and the heading and the line below say what may be wrong.
        AssertGroup(ThisServer, reach, "port 3000");
        AssertGroup(Containers, reach, "container shop-db");
        Assert.Contains($"**{ThisServer}, unless {who} passes it on**", reach);
        Assert.Contains($"**{Containers}, unless {who} passes it on**", reach);
        Assert.Equal(2, reach.Split('\n').Count(l => l.Contains("Not read: ") && l.Contains(notRead)));
        foreach (var id in new[] { "container:shop-web", "container:shop-db" })
        {
            Assert.Equal(Zone.Anywhere, AtMost(id, ss, web, docker));
        }
        // From a container nobody gets to the port itself, only to the container behind it.
        Assert.Equal(
            what == "haproxy in a container" ? Zone.ThisServer : Zone.Anywhere,
            AtMost("listener:tcp/127.0.0.1/3000", ss, web, docker)
        );
    }

    [Fact]
    public async Task WhatWeDidReadIsNotDoubted()
    {
        Observation[] seen =
        [
            await Ss("0.0.0.0:443 nginx", "0.0.0.0:22", "127.0.0.1:3000 x", "127.0.0.1:2019 caddy"),
            await Nginx(Site("shop.example.org", "443 ssl", "http://localhost:3009")),
            Build.Docker(Container("shop-db"))[0],
        ];
        Assert.DoesNotContain("unless", Reach(seen)); // caddy is here, and nothing from outside comes to it
        Assert.Equal(Zone.ThisServer, AtMost("listener:tcp/127.0.0.1/3000", seen));
        Assert.Equal(Zone.ContainersOnly, AtMost("container:shop-db", seen));
    }

    /// <summary>A site that nginx passes on to another proxy: that one listens here only, and still gets what comes from outside.</summary>
    [Fact]
    public async Task AProxyBehindASiteCountsToo() =>
        Assert.Contains(
            $"**{ThisServer}, unless HAProxy passes it on**",
            Reach(
                await Ss("0.0.0.0:443 nginx", "127.0.0.1:8080 haproxy", "127.0.0.1:3000 x"),
                await Nginx(Site("shop.example.org", "443 ssl", "http://127.0.0.1:8080"))
            )
        );

    /// <summary>Without root ss names no program. That a service starts with the server, everybody sees.</summary>
    [Fact]
    public async Task AServiceTellsOfAWebServerWhenSsDoesNot()
    {
        Observation Basics(params string[] units) =>
            Build.Seen(
                "host.basics",
                new Basics([], [], new Dictionary<string, IReadOnlyList<string>>(), []) { ProxyUnits = units }
            );
        Assert.Contains(
            $"**{ThisServer}, unless Caddy passes it on**",
            Reach(await Ss("0.0.0.0:8080", "127.0.0.1:3000"), Basics("Caddy"))
        );
        Assert.DoesNotContain("unless", Reach(await Ss("0.0.0.0:8080 x", "127.0.0.1:3000 y"), Basics("Caddy"))); // here ss names them all
        // The files of this nginx we did read. Of the other one, there is none where we look.
        Assert.DoesNotContain(
            "unless",
            Reach(
                await Ss("0.0.0.0:443", "127.0.0.1:3000"),
                Basics("nginx"),
                await Nginx(Site("shop.example.org", "443 ssl", "http://127.0.0.1:3009"))
            )
        );
        Assert.Contains(
            $"**{ThisServer}, unless nginx passes it on**",
            Reach(await Ss("0.0.0.0:8080", "127.0.0.1:3000"), Basics("nginx"), await Nginx(""))
        );
    }

    [Fact]
    public void AnAppOfTheClusterCanBeAProxy()
    {
        var front = Build.Workload(
            Build.KContainer(hostPorts: [80]) with
            {
                Image = "docker.example.org/rancher/mirrored-library-traefik:3.3@sha256:01",
            }
        ) with
        {
            Name = "front",
        };
        Assert.Contains(
            $"**{Containers}, unless Traefik in app shop/front passes it on**",
            Reach(Build.Kube(front, Build.Workload(Build.Healthy) with { Name = "web" })[0])
        );
    }

    [Fact]
    public void AProxyThatDoesNotRunPassesNothingOn()
    {
        var docker = Build.Docker(
            Container("shop-db"),
            Container("front") with
            {
                Image = "haproxy:3",
                State = "exited",
            }
        )[0];
        var kube = Build.Kube(
            Build.Workload(Build.Healthy with { Image = "traefik:3", Runs = false }) with
            {
                Name = "front",
            }
        )[0];
        Assert.DoesNotContain("unless", Reach(docker, kube));
    }

    /// <summary>ss names the helper of Docker, and Docker did not tell us what is behind it.</summary>
    [Fact]
    public async Task ThePortOfAContainerWeCouldNotSeeIsAProgramWeCouldNotSee() =>
        Assert.Contains(
            $"**{ThisServer}, unless the program on port 443 or a container that we did not see passes it on**",
            Reach(
                await Ss("0.0.0.0:443 docker-proxy", "127.0.0.1:3000 x"),
                Build.Blind("docker", Sight.NotAllowed, "no")
            )
        );

    [Fact]
    public void TailscaleIsNamedOnce() =>
        Assert.Contains(
            $"**{ThisServer}, unless Tailscale passes it on**",
            Reach(
                Build.Seen(
                    "host.listeners",
                    new Listeners(
                        [new("tcp", "100.64.0.7", 443, "tailscale0", "", 0), new("tcp", "127.0.0.1", 3000, "", "", 0)],
                        false
                    )
                )
            )
        );

    [Fact]
    public async Task ALineOfSsThatWeCouldNotReadIsDoubtToo() =>
        Assert.Contains(
            $"**{ThisServer}, unless a program that we did not see passes it on**",
            Reach(await Ss("127.0.0.1:3000 x", "what"))
        );

    [Fact]
    public async Task ANameIsNotSaidToBeMissing()
    {
        var reach = Reach(
            await Ss("0.0.0.0:443 nginx"),
            await Nginx(
                Site("shop.example.org", "443 ssl", "http://app.example.org:3000")
                    + Site("far.example.org", "443 ssl", "http://10.0.0.5:8080")
            )
        );
        Assert.Contains("passed on to app.example.org:3000 (a name, and we look up none)", reach);
        Assert.Contains("passed on to 10.0.0.5:8080 (not seen on this server)", reach);
    }

    /// <summary>It is written after the site that uses it, in another file, and one of its members is a name.</summary>
    [Fact]
    public async Task AnUpstreamBlockIsResolved()
    {
        Observation[] seen =
        [
            await Ss("0.0.0.0:443 nginx", "127.0.0.1:3000 x", "127.0.0.1:3001 y"),
            await Nginx(
                Site("shop.example.org", "443 ssl", "http://shop") + "include /etc/nginx/up.conf;",
                ("etc/nginx/up.conf", "upstream shop { server 127.0.0.1:3000; server localhost:3001 backup; }", false)
            ),
        ];
        var reach = Reach(seen);
        AssertGroup(Anywhere, reach, "port 3000");
        AssertGroup(Anywhere, reach, "port 3001");
        Assert.DoesNotContain("unless", reach);
    }

    [Theory]
    [InlineData("scgi_pass")]
    [InlineData("memcached_pass")]
    [InlineData("tunnel_pass")]
    public async Task EveryWayToPassOnIsRead(string word) =>
        AssertGroup(
            Anywhere,
            Reach(
                await Ss("0.0.0.0:443 nginx", "127.0.0.1:3000 x"),
                await Nginx(
                    $"server {{ listen 443 ssl; server_name shop.example.org; location / {{ {word} 127.0.0.1:3000; }} }}"
                )
            ),
            "port 3000"
        );

    /// <summary>The example of nginx's own page: the stream part takes the encryption off, and hands over to a site.</summary>
    [Fact]
    public async Task APortThatAStreamPassesOnIsNotOnlyForThisServer()
    {
        var reach = Reach(
            await Ss("0.0.0.0:12345 nginx", "127.0.0.1:8000 nginx", "127.0.0.1:5000 x"),
            await Nginx(
                """
                http { server { listen 127.0.0.1:8000; location / { proxy_pass http://127.0.0.1:5000; } } }
                stream {
                    server {
                        listen 12345 ssl;
                        ssl_certificate domain.crt;
                        pass 127.0.0.1:8000;
                    }
                }
                """
            )
        );
        AssertGroup(Anywhere, reach, "port 8000");
        AssertGroup(Anywhere, reach, "port 5000");
    }

    /// <summary>Without an address nginx goes wherever the one who asks wants to.</summary>
    [Fact]
    public async Task ATunnelWithoutAnAddressCanLeadAnywhere() =>
        Assert.Contains(
            "unless the web server passes it on",
            Reach(
                await Ss("0.0.0.0:443 nginx", "127.0.0.1:3000 x"),
                await Nginx("server { listen 443 ssl; server_name out.example.org; tunnel_pass; }")
            )
        );

    // ---- 5. the address decides ----

    [Theory]
    [InlineData("203.0.113.9%lo", Zone.Anywhere)]
    [InlineData("203.0.113.10%br-ex", Zone.Anywhere)]
    [InlineData("203.0.113.11%wg0", Zone.Anywhere)]
    [InlineData("203.0.113.12%docker0", Zone.Anywhere)]
    [InlineData("192.168.1.10%br-lan", Zone.PrivateNetwork)]
    [InlineData("10.42.0.1%cni0", Zone.ContainersOnly)]
    [InlineData("10.0.0.9%lo", Zone.PrivateNetwork)]
    [InlineData("0.0.0.0%lo", Zone.ThisServer)]
    [InlineData("172.18.0.1%br-0123456789ab", Zone.ContainersOnly)]
    [InlineData("172.18.0.1%br-0123456789abc", Zone.PrivateNetwork)]
    [InlineData("172.19.0.1%docker_gwbridge", Zone.ContainersOnly)]
    [InlineData("100.64.0.7%wg0", Zone.PrivateNetwork)]
    [InlineData("172.15.0.1", Zone.Anywhere)]
    [InlineData("172.31.255.1", Zone.PrivateNetwork)]
    [InlineData("172.32.0.1", Zone.Anywhere)]
    [InlineData("100.63.0.1", Zone.Anywhere)]
    [InlineData("100.127.0.1", Zone.PrivateNetwork)]
    [InlineData("100.128.0.1", Zone.Anywhere)]
    public async Task TheAddressDecidesBeforeTheInterface(string at, Zone zone) =>
        Assert.Equal(zone, ReachBuilder.Build([await Ss(at + ":5432")]).Nodes.Single(n => n.Kind == "listener").Zone);

    // ---- 6. two more ways in ----

    [Theory]
    [InlineData(
        """{"type":"LoadBalancer","allocateLoadBalancerNodePorts":false,"clusterIP":"10.43.0.9","selector":{"app":"web"},"ports":[{"port":80}]}"""
    )]
    [InlineData(
        """{"type":"LoadBalancer","externalIPs":["203.0.113.9"],"clusterIP":"10.43.0.9","selector":{"app":"web"},"ports":[{"port":80}]}"""
    )]
    [InlineData(
        """{"type":"ClusterIP","externalIPs":["203.0.113.9"],"clusterIP":"10.43.0.9","selector":{"app":"web"},"ports":[{"port":80}]}"""
    )]
    public async Task AServiceWithAnAddressOutsideTheClusterIsNotKnown(string spec)
    {
        var kube = await Cluster($$"""{"metadata":{"namespace":"shop","name":"web"},"spec":{{spec}}}""", "");
        AssertGroup(NotKnown, Reach(kube), "app shop/web");
        Assert.Equal(Zone.Unknown, From(App, kube));
        Assert.Contains("a service of the cluster gives it an address outside the cluster", Reach(kube));
        Assert.DoesNotContain("service shop/web", Reach(kube)); // the row of the app says it
    }

    [Fact]
    public void ThatServiceSpeaksOnlyForItsOwnApp()
    {
        KService open = new(
            "shop",
            "web",
            "LoadBalancer",
            "10.43.0.9",
            [80],
            [],
            new Dictionary<string, string> { ["app"] = "web" }
        )
        {
            HasOutsideAddress = true,
        };
        var kube = Build.Kube(
            s => s with { Services = [open] },
            Build.Workload(Build.Healthy),
            Build.Workload(Build.Healthy) with
            {
                Name = "db",
                Labels = new Dictionary<string, string> { ["app"] = "db" },
            }
        )[0];
        AssertGroup(NotKnown, Reach(kube), "app shop/web");
        AssertGroup(Containers, Reach(kube), "app shop/db");
    }

    [Fact]
    public void AContainerInTheNetworkOfASwarmIsNotKnown()
    {
        var docker = Build.Docker(
            Container("shop-web.1") with
            {
                Networks = [new("shop_default", ["10.0.1.3"]), new("ingress", ["10.0.0.7"])],
            },
            Container("shop-db", "shop_ingress")
        )[0];
        AssertGroup(NotKnown, Reach(docker), "container shop-web.1");
        AssertGroup(Containers, Reach(docker), "container shop-db");
        Assert.Equal(Zone.Unknown, From("container:shop-web.1", docker));
    }

    // ---- 7. a listen line we do not understand ----

    [Theory]
    [InlineData("8000-8001")]
    [InlineData("www.example.org:443 ssl")]
    public async Task ASiteWhoseListenLineWeDoNotUnderstandIsNotDropped(string listen)
    {
        Observation[] seen =
        [
            await Ss("0.0.0.0:8000 nginx", "0.0.0.0:8001 nginx", "0.0.0.0:443 nginx", "127.0.0.1:3000 x"),
            await Nginx(Site("shop.example.org", listen, "http://127.0.0.1:3000")),
        ];
        var reach = Reach(seen);
        AssertGroup(NotKnown, reach, "site shop.example.org, passed on to 127.0.0.1:3000");
        AssertGroup(NotKnown, reach, "port 3000");
        Assert.DoesNotContain("nothing listens where", reach);
        Assert.Equal(Zone.Unknown, From("listener:tcp/127.0.0.1/3000", seen));
    }

    /// <summary>The files name the port for TCP. What holds the same number for UDP, they do not say.</summary>
    [Fact]
    public async Task TheWebServerHoldsOnlyWhatItsLineSays()
    {
        Observation[] seen =
        [
            await Ss("0.0.0.0:53", "udp 0.0.0.0:53"),
            await Nginx(Site("dns.example.org", "53", "http://127.0.0.1:3009")),
        ];
        Assert.Contains("- port 53 (tcp): nginx\n", Reach(seen));
        Assert.Contains("- port 53 (udp)\n", Reach(seen));
    }

    // ---- 8. two who disagree ----

    [Theory]
    [InlineData("0.0.0.0%docker0", "0.0.0.0", Zone.Anywhere)]
    [InlineData("0.0.0.0%lo", "0.0.0.0", Zone.Anywhere)]
    [InlineData("172.17.0.1%docker0", "172.17.0.1", Zone.ContainersOnly)] // Docker does not know the interface. That is no other opinion
    public async Task WhenSsAndDockerDisagreeTheWiderCounts(string ss, string published, Zone zone)
    {
        var node = ReachBuilder
            .Build([await Ss(ss + ":5432"), Build.Docker(Container("db", published: Port(published, 5432)))[0]])
            .Nodes.Single(n => n.Kind == "listener");
        Assert.Equal(zone, node.Zone);
        Assert.Equal(["host.listeners", "docker"], node.SeenBy);
    }

    // ---- what no test noticed ----

    [Fact]
    public void TheFirewallIsSaidWhenOnlyNotKnownHasRows() =>
        Assert.Contains("We could not read the firewall", Reach(Build.Docker(Container("node-agent", "host"))[0]));

    [Fact]
    public async Task ARefusedListOfIngressesCountsAlsoWhenWeKnowTheService()
    {
        var kube = Build.Kube(
            s =>
                s with
                {
                    Services =
                    [
                        new(
                            "shop",
                            "web",
                            "ClusterIP",
                            "10.43.0.9",
                            [80],
                            [],
                            new Dictionary<string, string> { ["app"] = "web" }
                        ),
                    ],
                    Denied = ["ingresses"],
                },
            Build.Workload(Build.Healthy)
        )[0];
        Assert.Equal(Zone.Unknown, From("workload:shop/Deployment/web", kube));
        await Task.CompletedTask;
    }

    [Fact]
    public void AServiceAndAnIngressStayInTheirNamespace()
    {
        var other = Build.Workload(Build.Healthy) with { Namespace = "blog" };
        KService Service(string ns) =>
            new(
                ns,
                "web",
                "NodePort",
                "10.43.0.9",
                [80],
                ns == "shop" ? [new("", 30080, "tcp")] : [],
                new Dictionary<string, string> { ["app"] = "web" }
            );
        var map = ReachBuilder.Build(
            Build.Kube(
                s =>
                    s with
                    {
                        Services = [Service("shop"), Service("blog") with { ClusterIp = "10.43.0.10" }],
                        Ingresses = [new("shop", "in", ["shop.example.org"], ["web"], true)],
                    },
                Build.Workload(Build.Healthy),
                other
            )
        );
        Assert.Equal(Zone.Anywhere, WaysIn.Of(map, "workload:shop/Deployment/web").Seen);
        Assert.Equal(Zone.ContainersOnly, WaysIn.Of(map, "workload:blog/Deployment/web").Seen);
        Assert.DoesNotContain(map.Edges, e => e.To.Contains("blog"));
    }

    [Fact]
    public async Task ASiteWithoutAListenLineIsOnPort80()
    {
        Observation[] seen =
        [
            await Ss("0.0.0.0:80 nginx", "127.0.0.1:3000 x"),
            await Nginx("server { server_name shop.example.org; location / { proxy_pass http://127.0.0.1:3000; } }"),
        ];
        AssertGroup(Anywhere, Reach(seen), "site shop.example.org");
        AssertGroup(Anywhere, Reach(seen), "port 3000");
    }

    [Fact]
    public async Task EveryNetworkOfAContainerCounts() =>
        Assert.Equal(
            Zone.Anywhere,
            From(
                "container:shop-web",
                await Ss("0.0.0.0:443 nginx"),
                await Nginx(Site("shop.example.org", "443 ssl", "http://172.19.0.3:80")),
                Build.Docker(
                    Container("shop-web") with
                    {
                        Networks = [new("one", ["172.18.0.3"]), new("two", ["172.19.0.3"])],
                    }
                )[0]
            )
        );

    [Fact]
    public async Task AnIPv6ListenerAnswersForATargetOnLoopback() =>
        AssertGroup(
            Anywhere,
            Reach(
                await Ss("0.0.0.0:443 nginx", "[::]:3000%lo x", "[::]:3000 x"),
                await Nginx(Site("shop.example.org", "443 ssl", "http://127.0.0.1:3000"))
            ),
            "port 3000"
        );

    [Fact]
    public void TheNameOfAnInterfaceIsCleaned() =>
        Assert.Contains(@"wg\*0", Reach(Build.ListenersOn("wg*0", ("tcp", "100.64.0.7", 8443))[0]));
}
