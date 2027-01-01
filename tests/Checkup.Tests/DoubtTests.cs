using System.Text.Json;
using Checkup.Json;
using Checkup.Probes;
using Checkup.Reach;
using Checkup.Rules;
using Checkup.Tests.Support;

namespace Checkup.Tests;

/// <summary>What we did not read, from where somebody gets to it, and to what it gets. And that nobody is made to doubt without a reason.</summary>
public partial class HiddenWaysInTests
{
    private const string AppPort = "127.0.0.1:3000 app",
        AppNode = "listener:tcp/127.0.0.1/3000",
        Db = "container:shop-db";

    private static Observation Docker(params Container[] containers) => Build.Docker(containers)[0];

    private static Container HaProxy(string network = "shop_default", string ip = "0.0.0.0") =>
        Container("front", network, published: network == "host" ? [] : [Port(ip, 8443)]) with
        {
            Image = "docker.example.org/library/haproxy:3",
        };

    private static Observation Pod(string image, bool network = false) =>
        Build.Kube(
            Build.Workload(Build.KContainer(hostPorts: [8443]) with { Image = image }) with
            {
                HostNetwork = network,
            }
        )[0];

    /// <summary>One site, and one file more that we may not read.</summary>
    private static Task<Observation> Shut(string listen) =>
        Nginx(
            "include /etc/nginx/more.conf; " + Site("in.example.org", listen, "http://127.0.0.1:3009"),
            ("etc/nginx/more.conf", "", true)
        );

    /// <summary>What the probe says when kubectl is here and nobody gave us a kubeconfig.</summary>
    private static Observation NoKubeconfig =>
        Build.Blind("kube", Sight.NotAllowed, "kubectl is here, but we were given no kubeconfig");

    /// <summary>A server at home, or one to which its provider leads a public address.</summary>
    private static Dictionary<string, string> Lan =>
        new()
        {
            ["127.0.0.1"] = "lo",
            ["10.0.0.9"] = "eth0",
            ["fd00::9"] = "eth0",
            ["10.8.0.1"] = "wg0",
        };

    /// <summary>The same with a public address on another interface.</summary>
    private static Dictionary<string, string> Public => new(Lan) { ["203.0.113.9"] = "eth1" };

    /// <summary>An app called front behind a service, and an app called db that nothing leads to.</summary>
    private static Observation Front(
        string image,
        string type,
        int port,
        int nodePort = 0,
        bool outside = false,
        bool network = false,
        bool runs = true
    )
    {
        static Dictionary<string, string> Is(string app) => new() { ["app"] = app };
        return Build.Kube(
            s =>
                s with
                {
                    Services =
                    [
                        new(
                            "shop",
                            "front",
                            type,
                            "10.43.0.7",
                            [port],
                            nodePort == 0 ? [] : [new("", nodePort, "tcp")],
                            Is("front")
                        )
                        {
                            HasOutsideAddress = outside,
                        },
                    ],
                },
            Build.Workload(Build.KContainer() with { Image = image, Runs = runs }) with
            {
                Name = "front",
                Labels = Is("front"),
                HostNetwork = network,
            },
            Build.Workload(Build.Healthy) with
            {
                Name = "db",
                Labels = Is("db"),
            }
        )[0];
    }

    private const string Proxy = "istio/proxyv2:1",
        KubeDb = "workload:shop/Deployment/db";

    private static Observation Refused(params string[] kinds) =>
        Build.Kube(s => s with { Denied = kinds }, Build.Workload(Build.Healthy))[0];

    private static string[] Headings(string reach) =>
        [.. reach.Split('\n').Where(l => l.StartsWith("**")).Select(l => l.Trim('*'))];

    /// <summary>The lines under a heading, up to its first row.</summary>
    private static string Under(string reach, string heading) =>
        string.Join(
                "\n",
                reach
                    .Split('\n')
                    .SkipWhile(l => l != $"**{heading}**")
                    .Skip(1)
                    .TakeWhile(l => !l.StartsWith("- ") && !l.StartsWith("**"))
            )
            .Trim();

    // ---- how wide it can be at most ----

    [Fact]
    public async Task WhereItWasSeenAndHowWideItCanBeAtMost()
    {
        const Zone any = Zone.Anywhere,
            net = Zone.PrivateNetwork,
            here = Zone.ThisServer,
            inside = Zone.ContainersOnly,
            no = Zone.Unknown;
        const string caddy = "0.0.0.0:8443 caddy",
            caddyOnVpn = "100.64.0.7%wg0:8443 caddy",
            inNet = "10.0.0.9:5432 db",
            inNetNode = "listener:tcp/10.0.0.9/5432";
        var shop = Docker(Container("shop-db"), Container("shop-web", published: Port("127.0.0.1", 3000)));
        var cloudflared = Container("tunnel") with { Image = "cloudflare/cloudflared:1" };
        (string Name, Observation[] Server, string Id, Zone Seen, Zone AtMost)[] cases =
        [
            ("nothing unread, this server", [await Ss(AppPort, "0.0.0.0:22 sshd")], AppNode, here, here),
            ("nothing unread, a container", [shop], Db, inside, inside),
            ("an unread proxy open to anywhere", [await Ss(caddy, AppPort)], AppNode, here, any),
            ("the same one only on the VPN", [await Ss(caddyOnVpn, AppPort)], AppNode, here, net),
            ("the same one only on this server", [await Ss("127.0.0.1:2019 caddy", AppPort)], AppNode, here, here),
            ("the private network behind the open one", [await Ss(caddy, inNet)], inNetNode, net, any),
            ("the private network behind the one on the VPN", [await Ss(caddyOnVpn, inNet)], inNetNode, net, net),
            ("a container behind the one on the VPN", [await Ss(caddyOnVpn), shop], Db, inside, net),
            ("what is open already", [await Ss(caddy, "0.0.0.0:3000 app")], "listener:tcp/0.0.0.0/3000", any, any),
            (
                "what we could not tell stays not known",
                [await Ss(caddy), Docker(Container("agent", "host"))],
                "container:agent",
                no,
                no
            ),
            (
                "Tailscale and nothing else, this server",
                [await Ss("100.64.0.7%tailscale0:41641", AppPort)],
                AppNode,
                here,
                any
            ),
            (
                "Tailscale and nothing else, the private network",
                [await Ss("100.64.0.7%tailscale0:41641", inNet)],
                inNetNode,
                net,
                any
            ),
            (
                "a proxy in a container, a port on 127.0.0.1",
                [await Ss(AppPort), Docker(HaProxy())],
                AppNode,
                here,
                here
            ),
            ("a proxy in a container, another container", [Docker(HaProxy(), Container("shop-db"))], Db, inside, any),
            (
                "a proxy in a container that only the private network reaches",
                [Docker(HaProxy(ip: "10.0.0.9"), Container("shop-db"))],
                Db,
                inside,
                net
            ),
            (
                "a proxy in a container, a container behind a port on 127.0.0.1",
                [Docker(HaProxy(), Container("shop-web", published: Port("127.0.0.1", 3000)))],
                "container:shop-web",
                here,
                any
            ),
            (
                "a port on a private address beside an open proxy in a container",
                [await Ss(inNet), Docker(HaProxy())],
                inNetNode,
                net,
                any
            ),
            (
                "the same port beside one that only the private network reaches",
                [await Ss(inNet), Docker(HaProxy(ip: "10.0.0.8"))],
                inNetNode,
                net,
                net
            ),
            (
                "a proxy in a container, the other addresses of loopback",
                [await Ss("127.0.0.53%lo:53 resolver"), Docker(HaProxy())],
                "listener:tcp/127.0.0.53/53",
                here,
                here
            ),
            (
                "a proxy in a container, loopback of IPv6",
                [await Ss("[::1]:3000 app"), Docker(HaProxy())],
                "listener:tcp/::1/3000",
                here,
                here
            ),
            (
                "a proxy in a container, a program bound to lo",
                [await SsOn(new() { ["127.0.0.1"] = "lo" }, "0.0.0.0%lo:3000 app"), Docker(HaProxy())],
                "listener:tcp/0.0.0.0/3000",
                here,
                here
            ),
            ("a proxy on the server's own network", [await Ss(AppPort), Docker(HaProxy("host"))], AppNode, here, any),
            (
                "a proxy with the network of another container",
                [await Ss(AppPort), Docker(HaProxy("container:0123456789ab") with { Published = [] })],
                AppNode,
                here,
                any
            ),
            (
                "a proxy in a container that gets to one on the server",
                [await Ss("172.17.0.1%docker0:8080 caddy", AppPort), Docker(HaProxy())],
                AppNode,
                here,
                any
            ),
            (
                "a proxy in a container that gets to a site before it",
                [
                    await Ss("172.17.0.1%docker0:8080 nginx", AppPort),
                    await Nginx(Site("in.example.org", "172.17.0.1:8080", "http://127.0.0.1:3000")),
                    Docker(HaProxy()),
                ],
                AppNode,
                here,
                any
            ),
            ("a proxy of the cluster", [await Ss(AppPort), Pod("haproxy:3")], AppNode, here, here),
            (
                "a proxy of the cluster on the server's own network",
                [await Ss(AppPort), Pod("haproxy:3", network: true)],
                AppNode,
                here,
                any
            ),
            ("a tunnel of the cluster", [await Ss(AppPort), Pod("cloudflare/cloudflared:1")], AppNode, here, here),
            (
                "a tunnel in a container, and the same one on the server",
                [await Ss(AppPort, "127.0.0.1:20241 cloudflared"), Docker(cloudflared)],
                AppNode,
                here,
                any
            ),
            (
                "a tunnel in a container, a port on 127.0.0.1",
                [await Ss(AppPort), Docker(cloudflared)],
                AppNode,
                here,
                here
            ),
            (
                "a tunnel in a container, another container",
                [Docker(cloudflared, Container("shop-db"))],
                Db,
                inside,
                any
            ),
            (
                "a web server on the VPN with a target we did not understand",
                [
                    await Ss("100.64.0.7%wg0:443 nginx", AppPort),
                    await Nginx(Site("in.example.org", "100.64.0.7:443 ssl", "http://$up")),
                ],
                AppNode,
                here,
                net
            ),
            (
                "a web server on the VPN with a file we could not read",
                [await Ss("100.64.0.7%wg0:443 nginx", "0.0.0.0:8081 other", AppPort), await Shut("100.64.0.7:443 ssl")],
                AppNode,
                here,
                net
            ),
            (
                "the same, and nobody says who holds the ports",
                [await Ss("100.64.0.7%wg0:443", "0.0.0.0:8081", AppPort), await Shut("100.64.0.7:443 ssl")],
                AppNode,
                here,
                any
            ),
            (
                "a site on the VPN that passes on to a name, beside an open one",
                [
                    await Ss("100.64.0.7%wg0:444 nginx", "0.0.0.0:443 nginx", AppPort),
                    await Nginx(
                        Site("in.example.org", "100.64.0.7:444 ssl", "http://app.example.org")
                            + Site("shop.example.org", "443 ssl", "http://127.0.0.1:3009")
                    ),
                ],
                AppNode,
                here,
                net
            ),
            (
                "Docker did not let us in",
                [await Ss("0.0.0.0:8443", AppPort), Build.Blind("docker", Sight.NotAllowed, "no")],
                AppNode,
                here,
                any
            ),
            (
                "Docker hides a part",
                [
                    await Ss("0.0.0.0:8443", AppPort),
                    Build.Seen("docker", new DockerState([], 0, 0, 0, 0, 1, ["hidden"])),
                ],
                AppNode,
                here,
                any
            ),
            (
                "a cluster we could not read, by its port",
                [await Ss("127.0.0.1:6443 api", AppPort), NoKubeconfig],
                AppNode,
                here,
                any
            ),
            (
                "a cluster we could not read, by its network",
                [await SsOn(new() { ["10.42.0.1"] = "cni0" }, AppPort), NoKubeconfig],
                AppNode,
                here,
                any
            ),
            (
                "a cluster we could not read, by a kubeconfig",
                [await Ss(AppPort), Build.Blind("kube", Sight.NotAllowed, "this kubeconfig may not list pods")],
                AppNode,
                here,
                any
            ),
            ("only the program kubectl", [await Ss(AppPort), NoKubeconfig], AppNode, here, here),
            (
                "no Docker here",
                [await Ss("0.0.0.0:8443", AppPort), Build.Blind("docker", Sight.NotPresent, "none")],
                AppNode,
                here,
                here
            ),
            ("no public address, a port on a private one", [await SsOn(Lan, inNet)], inNetNode, net, any),
            ("a public address on another interface, the same port", [await SsOn(Public, inNet)], inNetNode, net, net),
            (
                "a public address on lo, the same port",
                [await SsOn(new(Lan) { ["203.0.113.9"] = "lo" }, inNet)],
                inNetNode,
                net,
                net
            ),
            (
                "a public address of IPv6 only, the same port",
                [await SsOn(new(Lan) { ["2001:db8::9"] = "eth0" }, inNet)],
                inNetNode,
                net,
                any
            ),
            ("we could not read the interfaces, the same port", [await SsOn([], inNet)], inNetNode, net, any),
            (
                "we read only loopback, the same port",
                [await SsOn(new() { ["127.0.0.1"] = "lo", ["::1"] = "lo" }, inNet)],
                inNetNode,
                net,
                any
            ),
            (
                "we could not read the interfaces, a port on the VPN",
                [await SsOn([], "10.8.0.1%wg0:5432 db")],
                "listener:tcp/10.8.0.1/5432",
                net,
                net
            ),
            ("we could not read the interfaces, this server", [await SsOn([], AppPort)], AppNode, here, here),
            (
                "a public address on the network of containers only",
                [await SsOn(new(Lan) { ["203.0.113.65"] = "br-0123456789ab" }, inNet)],
                inNetNode,
                net,
                any
            ),
            (
                "a public address on a bridge that is not one of Docker",
                [await SsOn(new(Lan) { ["203.0.113.65"] = "br-lan" }, inNet)],
                inNetNode,
                net,
                net
            ),
            (
                "the address of a server with only IPv6",
                [await SsOn(new(Lan) { ["192.0.0.4"] = "clat" }, inNet)],
                inNetNode,
                net,
                any
            ),
            (
                "an address for tests on a tunnel",
                [await SsOn(new(Lan) { ["198.18.0.1"] = "tun0" }, inNet)],
                inNetNode,
                net,
                any
            ),
            (
                "the last address for tests",
                [await SsOn(new(Lan) { ["198.19.255.254"] = "tun0" }, inNet)],
                inNetNode,
                net,
                any
            ),
            (
                "an address without a server that gives one",
                [await SsOn(new(Lan) { ["169.254.7.7"] = "eth1" }, inNet)],
                inNetNode,
                net,
                any
            ),
            (
                "one address after those for tests",
                [await SsOn(new(Lan) { ["198.20.0.1"] = "eth1" }, inNet)],
                inNetNode,
                net,
                net
            ),
            (
                "one address after those of IPv6 only",
                [await SsOn(new(Lan) { ["192.0.1.1"] = "eth1" }, inNet)],
                inNetNode,
                net,
                net
            ),
            (
                "a container that Docker gives no network",
                [await Ss(caddy), Docker(Container("alone", "none"))],
                "container:alone",
                inside,
                inside
            ),
            (
                "the container beside it",
                [await Ss(caddy), Docker(Container("alone", "none"), Container("shop-db"))],
                Db,
                inside,
                any
            ),
            ("a load balancer on 443, an app", [Front(Proxy, "LoadBalancer", 443, outside: true)], KubeDb, inside, any),
            ("a load balancer on 80, an app", [Front(Proxy, "LoadBalancer", 80, outside: true)], KubeDb, inside, any),
            (
                "a load balancer on 443, a port on a private address",
                [await Ss(inNet), Front(Proxy, "LoadBalancer", 443, outside: true)],
                inNetNode,
                net,
                any
            ),
            (
                "a load balancer on 443, this server",
                [await Ss(AppPort), Front(Proxy, "LoadBalancer", 443, outside: true)],
                AppNode,
                here,
                here
            ),
            (
                "the same, and the app uses the server's network",
                [await Ss(AppPort), Front(Proxy, "LoadBalancer", 443, outside: true, network: true)],
                AppNode,
                here,
                any
            ),
            ("a node port in front of 443, an app", [Front(Proxy, "NodePort", 443, 30443)], KubeDb, inside, any),
            (
                "a node port in front of 443, a port on a private address",
                [await Ss(inNet), Front(Proxy, "NodePort", 443, 30443)],
                inNetNode,
                net,
                any
            ),
            ("an external IP on 443, an app", [Front(Proxy, "ClusterIP", 443, outside: true)], KubeDb, inside, any),
            (
                "a load balancer on another port",
                [Front(Proxy, "LoadBalancer", 8443, outside: true)],
                KubeDb,
                inside,
                inside
            ),
            ("a service inside the cluster on 443", [Front(Proxy, "ClusterIP", 443)], KubeDb, inside, inside),
            (
                "a load balancer on 443, and the app behind it does not run",
                [Front(Proxy, "LoadBalancer", 443, outside: true, runs: false)],
                KubeDb,
                inside,
                inside
            ),
            (
                "no public address, IPv4 written as IPv6",
                [await SsOn(Lan, "[::ffff:10.0.0.9]:5432 db")],
                "listener:tcp/::ffff:10.0.0.9/5432",
                net,
                any
            ),
            (
                "no public address, one behind the provider's own NAT",
                [await SsOn(new() { ["100.64.0.7"] = "eth0" }, "100.64.0.7:5432 db")],
                "listener:tcp/100.64.0.7/5432",
                net,
                any
            ),
            (
                "no public address, a program bound to one interface",
                [await SsOn(Lan, "0.0.0.0%eth0:5432 db")],
                "listener:tcp/0.0.0.0/5432",
                net,
                any
            ),
            (
                "a public address on another interface, a program bound to the private one",
                [await SsOn(Public, "0.0.0.0%eth0:5432 db")],
                "listener:tcp/0.0.0.0/5432",
                net,
                net
            ),
            (
                "no public address, a program bound to one interface for both families",
                [await SsOn(Lan, "*%eth0:5432 db")],
                "listener:tcp/*/5432",
                net,
                any
            ),
            (
                "no public address, a program bound to one interface for IPv6",
                [await SsOn(Lan, "[::]%eth0:5432 db")],
                "listener:tcp/::/5432",
                net,
                net
            ),
            (
                "no public address, a port of IPv6",
                [await SsOn(Lan, "[fd00::9]:5432 db")],
                "listener:tcp/fd00::9/5432",
                net,
                net
            ),
            (
                "no public address, a port on the VPN",
                [await SsOn(Lan, "10.8.0.1:5432 db")],
                "listener:tcp/10.8.0.1/5432",
                net,
                net
            ),
            (
                "no public address, a program bound to the VPN",
                [await SsOn(Lan, "0.0.0.0%wg0:5432 db")],
                "listener:tcp/0.0.0.0/5432",
                net,
                net
            ),
            ("no public address, this server", [await SsOn(Lan, AppPort)], AppNode, here, here),
            (
                "no public address, every address",
                [await SsOn(Lan, "0.0.0.0:3000 app")],
                "listener:tcp/0.0.0.0/3000",
                any,
                any
            ),
            (
                "no public address, a container on a private address",
                [
                    await SsOn(Lan, "10.0.0.9:5432 docker-proxy"),
                    Docker(Container("shop-db", published: Port("10.0.0.9", 5432))),
                ],
                Db,
                net,
                any
            ),
            (
                "the same, and only Docker names the port",
                [await SsOn(Lan), Docker(Container("shop-db", published: Port("10.0.0.9", 5432)))],
                Db,
                net,
                any
            ),
            (
                "a public address on another interface, a container on a private address",
                [await SsOn(Public), Docker(Container("shop-db", published: Port("10.0.0.9", 5432)))],
                Db,
                net,
                net
            ),
            (
                "no public address, a container on the VPN",
                [
                    await SsOn(Lan, "10.8.0.1:5432 docker-proxy"),
                    Docker(Container("shop-db", published: Port("10.8.0.1", 5432))),
                ],
                Db,
                net,
                net
            ),
            (
                "no public address, a container without a port",
                [await SsOn(Lan, inNet), Docker(Container("shop-db"))],
                Db,
                inside,
                inside
            ),
            (
                "no public address, a site on a private one",
                [
                    await SsOn(Lan, "10.0.0.9:443 nginx", AppPort),
                    await Nginx(Site("in.example.org", "10.0.0.9:443 ssl", "http://127.0.0.1:3000")),
                ],
                "site:in.example.org",
                net,
                any
            ),
            (
                "the same, what the site passes on to",
                [
                    await SsOn(Lan, "10.0.0.9:443 nginx", AppPort),
                    await Nginx(Site("in.example.org", "10.0.0.9:443 ssl", "http://127.0.0.1:3000")),
                ],
                AppNode,
                net,
                any
            ),
            (
                "no public address, a site of a web server bound to one interface",
                [
                    await SsOn(Lan, "0.0.0.0%eth0:443 nginx"),
                    await Nginx(Site("in.example.org", "443 ssl", "http://127.0.0.1:3000")),
                ],
                "site:in.example.org",
                net,
                any
            ),
            (
                "no public address, a site on the VPN",
                [
                    await SsOn(Lan, "10.8.0.1:443 nginx"),
                    await Nginx(Site("in.example.org", "10.8.0.1:443 ssl", "http://127.0.0.1:3000")),
                ],
                "site:in.example.org",
                net,
                net
            ),
            (
                "no public address, a site on the VPN and on a private one",
                [
                    await SsOn(Lan, "10.8.0.1:443 nginx", "10.0.0.9:444 nginx"),
                    await Nginx(
                        Site("in.example.org", "10.8.0.1:443 ssl", "http://127.0.0.1:3000")
                            + Site("in.example.org", "10.0.0.9:444 ssl", "http://127.0.0.1:3000")
                    ),
                ],
                "site:in.example.org",
                net,
                any
            ),
            (
                "no public address, a site on a private one of IPv6",
                [
                    await SsOn(Lan, "[fd00::9]:443 nginx"),
                    await Nginx(Site("in.example.org", "[fd00::9]:443 ssl", "http://127.0.0.1:3000")),
                ],
                "site:in.example.org",
                net,
                net
            ),
            (
                "the same, the private one first",
                [
                    await SsOn(Lan, "10.8.0.1:443 nginx", "10.0.0.9:444 nginx"),
                    await Nginx(
                        Site("in.example.org", "10.0.0.9:444 ssl", "http://127.0.0.1:3000")
                            + Site("in.example.org", "10.8.0.1:443 ssl", "http://127.0.0.1:3000")
                    ),
                ],
                "site:in.example.org",
                net,
                any
            ),
            (
                "the same in one part of the files, the VPN first",
                [
                    await SsOn(Lan, "0.0.0.0:443 nginx"),
                    await Nginx(
                        Site("in.example.org", "10.8.0.1:443 ssl; listen 10.0.0.9:443 ssl", "http://127.0.0.1:3000")
                    ),
                ],
                "site:in.example.org",
                net,
                any
            ),
            (
                "no public address, a site on both families, IPv6 first",
                [
                    await SsOn(Lan, "[fd00::9]:443 nginx", "10.0.0.9:443 nginx"),
                    await Nginx(
                        Site("in.example.org", "[fd00::9]:443 ssl; listen 10.0.0.9:443 ssl", "http://127.0.0.1:3000")
                    ),
                ],
                "site:in.example.org",
                net,
                any
            ),
            (
                "no public address, a site on the VPN, the web server on every address",
                [
                    await SsOn(Lan, "0.0.0.0:443 nginx"),
                    await Nginx(Site("in.example.org", "10.8.0.1:443 ssl", "http://127.0.0.1:3000")),
                ],
                "site:in.example.org",
                net,
                net
            ),
            (
                "no public address, a site on a private one, the web server on every address",
                [
                    await SsOn(Lan, "0.0.0.0:443 nginx"),
                    await Nginx(Site("in.example.org", "10.0.0.9:443 ssl", "http://127.0.0.1:3000")),
                ],
                "site:in.example.org",
                net,
                any
            ),
            (
                "no public address, a site on a private one of IPv6, the web server on every address",
                [
                    await SsOn(Lan, "[::]:443 nginx"),
                    await Nginx(Site("in.example.org", "[fd00::9]:443 ssl", "http://127.0.0.1:3000")),
                ],
                "site:in.example.org",
                net,
                net
            ),
            (
                "no public address, a container on the VPN, and only Docker names the port",
                [await SsOn(Lan), Docker(Container("shop-db", published: Port("10.8.0.1", 5432)))],
                Db,
                net,
                net
            ),
            (
                "no public address, this server behind an unread proxy on a private one",
                [await SsOn(Lan, "10.0.0.9:8443 caddy", AppPort)],
                AppNode,
                here,
                any
            ),
            (
                "no public address, this server behind an unread proxy on the VPN",
                [await SsOn(Lan, "10.8.0.1:8443 caddy", AppPort)],
                AppNode,
                here,
                net
            ),
            (
                "no public address, a container behind a proxy in one on a private address",
                [await SsOn(Lan), Docker(HaProxy(ip: "10.0.0.9"), Container("shop-db"))],
                Db,
                inside,
                any
            ),
            (
                "a public address, the same",
                [await SsOn(Public), Docker(HaProxy(ip: "10.0.0.9"), Container("shop-db"))],
                Db,
                inside,
                net
            ),
            (
                "a cluster that refused its services, this server",
                [await Ss(AppPort), Refused("services")],
                AppNode,
                here,
                here
            ),
            (
                "a cluster that refused its services, a port on a private address",
                [await Ss(inNet), Refused("services")],
                inNetNode,
                net,
                any
            ),
            (
                "a cluster that refused its services, and one app uses the server's network",
                [
                    await Ss(AppPort),
                    Build.Kube(
                        s => s with { Denied = ["services"] },
                        Build.Workload(Build.Healthy),
                        Build.Workload(Build.Healthy) with
                        {
                            Name = "agent",
                            HostNetwork = true,
                        }
                    )[0],
                ],
                AppNode,
                here,
                any
            ),
            (
                "a cluster that refused its services, and an unread proxy that its apps get to",
                [await Ss("172.17.0.1%docker0:8080 caddy", AppPort), Refused("services")],
                AppNode,
                here,
                any
            ),
            ("a cluster that refused its ingresses", [await Ss(inNet), Refused("ingresses")], inNetNode, net, any),
            (
                "a cluster that refused other lists",
                [await Ss(inNet), Refused("networkpolicies", "cronjobs", "pvcs", "kustomizations", "helmreleases")],
                inNetNode,
                net,
                net
            ),
        ];
        var wrong = new List<string>();
        foreach (var (name, server, id, seen, atMost) in cases)
        {
            var map = ReachBuilder.Build(server);
            var way = WaysIn.Of(map, id);
            if ((way.Seen, way.AtMost) != (seen, atMost))
            {
                wrong.Add($"{name}: wanted {seen}, at most {atMost}; got {way.Seen}, at most {way.AtMost}");
            }
            // The heading says it when, and only when, there is something to doubt about a row. A container that a row names counts for it.
            var doubt = map.Nodes.Where(WaysIn.HasZone).Select(n => WaysIn.Of(map, n.Id)).Any(w => w.AtMost != w.Seen);
            if (doubt != Reach(server).Contains(", unless "))
            {
                wrong.Add($"{name}: the note says {(doubt ? "nothing of" : "")} a doubt");
            }
        }
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    [Fact]
    public async Task TheFileSaysBothForEveryNode()
    {
        var map = ReachBuilder.Build([
            await Ss("0.0.0.0:8443 caddy", "100.64.0.7%wg0:9000 socat", AppPort, "10.0.0.9:5432 db"),
            Docker(Container("shop-db"), HaProxy()),
            await Nginx(Site("a.example.org", "443", "http://$x")),
        ]);
        var json = JsonSerializer.Serialize(map, CheckupJson.Default.ReachMap);
        Assert.Null(Schema.CheckReach(json));
        using var file = JsonDocument.Parse(json);
        foreach (var node in file.RootElement.GetProperty("nodes").EnumerateArray())
        {
            var id = node.GetProperty("id").GetString()!;
            var has = WaysIn.HasZone(map.Nodes.Single(n => n.Id == id));
            Assert.Equal(has, node.TryGetProperty("seen", out var seen));
            Assert.Equal(has, node.TryGetProperty("at_most", out var atMost));
            if (has)
            {
                Assert.Equal(
                    (CheckupJson.ZoneText(WaysIn.Of(map, id).Seen), CheckupJson.ZoneText(WaysIn.Of(map, id).AtMost)),
                    (seen.GetString(), atMost.GetString())
                );
            }
        }
        // Read again, it says the same.
        var back = JsonSerializer.Deserialize(json, CheckupJson.Default.ReachMap)!.Mended();
        Assert.All(map.Nodes, n =>
            Assert.Equal(
                (WaysIn.Of(map, n.Id).Seen, WaysIn.Of(map, n.Id).AtMost),
                (WaysIn.Of(back, n.Id).Seen, WaysIn.Of(back, n.Id).AtMost)
            )
        );
    }

    [Fact]
    public async Task TheHeadingNamesOnlyWhatMakesARowWider()
    {
        var reach = Reach(await Ss("0.0.0.0:8443 caddy", "100.64.0.7%wg0:9000 haproxy", "10.0.0.9:5432 db", AppPort));
        Assert.Equal(
            [
                "From anywhere",
                "From the private network, unless Caddy passes it on",
                "Only from this server, unless Caddy or HAProxy passes it on",
            ],
            Headings(reach)
        );
        Assert.Contains(
            "Not read: what Caddy passes on.",
            Under(reach, "From the private network, unless Caddy passes it on")
        );
        Assert.Contains(
            "Not read: what Caddy and HAProxy pass on.",
            Under(reach, "Only from this server, unless Caddy or HAProxy passes it on")
        );
        Assert.Equal(
            ["From the private network", "Only from this server, unless Caddy passes it on"],
            Headings(Reach(await Ss("100.64.0.7%wg0:8443 caddy", "10.0.0.9:5432 db", AppPort)))
        );
    }

    /// <summary>A proxy in a container gets to the container behind a port, and not to the program on the next one.</summary>
    [Fact]
    public async Task OneGroupCanHaveRowsWithAndWithoutDoubt()
    {
        var reach = Reach(
            await Ss(AppPort, "127.0.0.1:3001 docker-proxy"),
            Docker(HaProxy(), Container("shop-web", published: Port("127.0.0.1", 3001)))
        );
        Assert.Equal(
            [
                "From anywhere",
                "Only from this server, unless HAProxy in container front passes it on",
                "Only from this server",
            ],
            Headings(reach)
        );
        Assert.Contains(
            "- port 3001 (tcp) on 127.0.0.1: docker-proxy, container shop-web",
            reach.Split("**Only from this server**")[0]
        );
        Assert.Contains("- port 3000 (tcp) on 127.0.0.1: app", reach.Split("**Only from this server**")[1]);
    }

    /// <summary>Which of the two it is, we do not read. So it can be the wider one, and the note says exactly that.</summary>
    [Fact]
    public async Task TailscaleCanPassOnToAnywhere()
    {
        var reach = Reach(await Ss("100.64.0.7%tailscale0:41641", "10.0.0.9:5432 db", AppPort));
        Assert.Equal(
            [
                "From the private network, unless Tailscale passes it on",
                "Only from this server, unless Tailscale passes it on",
            ],
            Headings(reach)
        );
        foreach (var heading in Headings(reach))
        {
            // That it is Tailscale says nothing about another tunnel on this server.
            var another = heading.StartsWith("Only from this server", StringComparison.Ordinal)
                ? "\nAnother tunnel that somebody started could pass these on too. We run here without the right to see every program."
                : "";
            Assert.EndsWith(
                "Not read: whether Tailscale passes a port on to your private network only (Serve) or to anywhere (Funnel)."
                    + another,
                Under(reach, heading)
            );
        }
    }

    // ---- too much doubt is a fault too ----

    [Fact]
    public async Task WhereEverythingWasReadNobodyIsMadeToDoubt()
    {
        var files = await Nginx(
            Site("shop.example.org", "443 ssl", "http://127.0.0.1:3000")
                + Site("in.example.org", "80", "http://unix:/run/app.sock")
        );
        Observation[][] servers =
        [
            [await SsOn(Public, "0.0.0.0:22 sshd", "[::]:22 sshd", AppPort)],
            [await SsOn(Public, "0.0.0.0:22", "127.0.0.1:3000")],
            [
                await SsOn(
                    Public,
                    "0.0.0.0:22 sshd",
                    "0.0.0.0:80 nginx",
                    "0.0.0.0:443 nginx",
                    "udp 0.0.0.0:443 nginx",
                    AppPort,
                    "127.0.0.1:3009 other",
                    "10.0.0.9:5432 db"
                ),
                files,
                Docker(Container("shop-db")),
            ],
            [
                await SsOn(Public, "0.0.0.0:22", "0.0.0.0:80", "0.0.0.0:443", "127.0.0.1:3000", "127.0.0.1:3009"),
                files,
                Docker(Container("shop-db")),
            ],
            // Old files of a web server that does not run any more.
            [
                await SsOn(Public, "0.0.0.0:22 sshd", AppPort),
                await Nginx(
                    Site("shop.example.org", "443 ssl", "http://$up")
                        + Site("in.example.org", "443 ssl", "http://app.example.org")
                ),
            ],
            [await SsOn(Public, "0.0.0.0:22 sshd", AppPort), NoKubeconfig],
            [
                await SsOn(Public, "0.0.0.0:22 sshd", AppPort),
                Build.Blind("kube", Sight.NotPresent, "there is no Kubernetes here"),
                Build.Blind("docker", Sight.NotPresent, "there is no Docker here"),
            ],
            [
                await SsOn(Public, "0.0.0.0:8080 app", "127.0.0.1:3009 other"),
                Docker(Container("shop-db"), Container("shop-web", published: Port("0.0.0.0", 8080))),
            ],
        ];
        Assert.All(servers, s => Assert.DoesNotContain("unless", Reach(s)));
        Assert.All(servers, s => Assert.Empty(ReachBuilder.Build(s).Unread));
        // One of them without its public address.
        Observation[] atHome =
        [
            await SsOn(
                Lan,
                "0.0.0.0:22 sshd",
                "0.0.0.0:80 nginx",
                "0.0.0.0:443 nginx",
                "udp 0.0.0.0:443 nginx",
                AppPort,
                "127.0.0.1:3009 other",
                "10.0.0.9:5432 db"
            ),
            files,
            Docker(Container("shop-db")),
        ];
        Assert.Equal(
            [Anywhere, Private + ", unless your router or provider passes it on", Containers, ThisServer],
            Headings(Reach(atHome))
        );
        Assert.Equal(UnreadPart.Router, Assert.Single(ReachBuilder.Build(atHome).Unread).What);
    }

    // ---- a server without a public address ----

    [Fact]
    public async Task WhatARouterPassesOnIsSaidWithItsSign()
    {
        Observation[] seen = [await SsOn(Lan, "10.0.0.9:5432 db", "10.8.0.1:9000 app", "[fd00::9]:9001 app", AppPort)];
        var reach = Reach(seen);
        const string doubted = Private + ", unless your router or provider passes it on";
        Assert.Equal([doubted, Private, ThisServer], Headings(reach));
        Assert.EndsWith(
            "\n\nNot read: whether your router or provider passes ports on from outside.\nWe know this from: no network interface of this server has a public IPv4 address.",
            Under(reach, doubted)
        );
        Assert.Contains("- port 5432 (tcp): db", reach.Split($"**{Private}**")[0]);
        Assert.Contains("- port 9000 (tcp): app", reach.Split($"**{Private}**")[1]);
        Assert.Contains("- port 9001 (tcp): app", reach.Split($"**{Private}**")[1]);
        Assert.Single(reach.Split('\n'), l => l.Contains("no network interface of this server"));
        Assert.Null(
            Schema.CheckReach(JsonSerializer.Serialize(ReachBuilder.Build(seen), CheckupJson.Default.ReachMap))
        );
    }

    /// <summary>It stands beside the others, and what it says of itself is not said of them.</summary>
    [Fact]
    public async Task ARouterIsOneOfSeveral()
    {
        var reach = Reach(await SsOn(Lan, "10.0.0.9:5432 db", "0.0.0.0:8443 caddy", AppPort));
        Assert.Equal(
            [
                Anywhere,
                Private + ", unless Caddy or your router or provider passes it on",
                ThisServer + ", unless Caddy passes it on",
            ],
            Headings(reach)
        );
        Assert.EndsWith(
            "Not read: what Caddy passes on; whether your router or provider passes ports on from outside.\nWe know this from: no network interface of this server has a public IPv4 address.",
            Under(reach, Headings(reach)[1])
        );
        Assert.EndsWith("Not read: what Caddy passes on.", Under(reach, Headings(reach)[2]));
    }

    /// <summary>A container that is published twice: a router gets to it, and not over the port on 127.0.0.1.</summary>
    [Fact]
    public async Task ARouterDoesNotGetToThePortOnLoopbackOfTheSameContainer()
    {
        var reach = Reach(
            await SsOn(Lan),
            Docker(Container("shop-web", published: [Port("127.0.0.1", 3000), Port("10.0.0.9", 8000)]))
        );
        Assert.Equal([Private + ", unless your router or provider passes it on", ThisServer], Headings(reach));
    }

    /// <summary>In a file from somewhere else. What it does not say makes nothing narrower.</summary>
    [Fact]
    public void ASiteWithoutDoorsCanBeOnAPrivateAddress()
    {
        Node Site(RestsOn why) =>
            new("site:in.example.org", "site", "in.example.org", Zone.PrivateNetwork) { RestsOn = why };
        ReachMap Map(Node site) =>
            new([site], [], [])
            {
                Format = "senn.reach/v0",
                Unread = [new(UnreadPart.Router, 1, [], Zone.Anywhere, Reaches.PrivateAddresses)],
            };
        Assert.Equal(Zone.Anywhere, WaysIn.Of(Map(Site(RestsOn.PrivateAddress)), "site:in.example.org").AtMost);
        Assert.Equal(Zone.PrivateNetwork, WaysIn.Of(Map(Site(RestsOn.VpnInterface)), "site:in.example.org").AtMost);
    }

    [Fact]
    public async Task ARouterMakesNoFindingAndTakesNone()
    {
        string[] ports = ["10.0.0.9:5432 db", "0.0.0.0%eth0:9100 app", "0.0.0.0:9101 app"];
        string[] Found(Observation ss) =>
            [
                .. Checker
                    .Run([ss], Build.Now)
                    .Found.Select(f => $"{f.FindingInfo.Uid} {f.SeverityId} {f.FindingInfo.Title}"),
            ];
        Assert.Single(Found(await SsOn(Lan, ports)));
        Assert.Equal(Found(await SsOn(Public, ports)), Found(await SsOn(Lan, ports)));
    }

    // ---- a cluster we could not read ----

    /// <summary>Its ports are not in ss. So the table is not whole, and it says that once and says why we think so.</summary>
    [Theory]
    [InlineData("port", "We know this from: a program listens on port 10250, which clusters usually use.")]
    [InlineData(
        "cni0",
        "We know this from: the network interface cni0 is here, and such a one belongs to the network of a cluster."
    )]
    [InlineData(
        "flannel.1",
        "We know this from: the network interface flannel.1 is here, and such a one belongs to the network of a cluster."
    )]
    [InlineData(
        "kubeconfig",
        "We know this from: you gave us a kubeconfig. The cluster in it may also run on another server."
    )]
    public async Task AClusterWeCouldNotReadIsSaidWithItsSign(string sign, string rests)
    {
        Dictionary<string, string> cards = sign is "port" or "kubeconfig"
            ? Public
            : new(Public) { ["10.42.0.1"] = sign };
        Observation[] seen =
        [
            await SsOn(
                cards,
                [AppPort, "10.0.0.9:5432 db", .. sign == "port" ? (string[])["127.0.0.1:10250 kubelet"] : []]
            ),
            Docker(Container("shop-db")),
            sign == "kubeconfig"
                ? Build.Blind("kube", Sight.Failed, "kubectl gave an answer we could not read")
                : NoKubeconfig,
        ];
        var reach = Reach(seen);
        Assert.Contains(
            $"\nNot read: the cluster. One that runs on this server opens ports by firewall rules, and the system does not list those as listening. So rows may be missing here.\n{rests}\n",
            reach
        );
        Assert.Single(reach.Split('\n'), l => l.Contains("rows may be missing"));
        Assert.Equal(
            new[] { Private, Containers, ThisServer }.Select(h =>
                h + ", unless an app of the cluster that we did not see passes it on"
            ),
            Headings(reach)
        );
        Assert.All(Headings(reach), h => Assert.EndsWith("Not read: what runs in the cluster.", Under(reach, h)));
        Assert.Null(
            Schema.CheckReach(JsonSerializer.Serialize(ReachBuilder.Build(seen), CheckupJson.Default.ReachMap))
        );
    }

    /// <summary>It let us see its apps, and not what leads to them.</summary>
    [Theory]
    [InlineData("services", "services")]
    [InlineData("ingresses", "ingresses")]
    [InlineData("services ingresses", "services, ingresses")]
    [InlineData("cronjobs ingresses pvcs", "ingresses")]
    public async Task APartOfTheClusterThatWasRefusedIsSaid(string refused, string said)
    {
        Observation[] seen =
        [
            await SsOn(Public, AppPort, "10.0.0.9:5432 db"),
            Docker(Container("shop-db")),
            Refused(refused.Split(' ')),
        ];
        var reach = Reach(seen);
        Assert.Contains(
            $"\nNot read: a part of the cluster. So rows may be missing here.\nWe know this from: we could not list this in the cluster: {said}.\n",
            reach
        );
        Assert.DoesNotContain("Not read: the cluster.", reach);
        Assert.Equal(
            [
                NotKnown,
                Private + ", unless the cluster passes it on",
                Containers + ", unless the cluster passes it on",
                ThisServer,
            ],
            Headings(reach)
        );
        Assert.All(Headings(reach).Where(h => h.Contains("unless")), h =>
            Assert.EndsWith($"Not read: a part of the cluster ({said}).", Under(reach, h))
        );
        Assert.Null(
            Schema.CheckReach(JsonSerializer.Serialize(ReachBuilder.Build(seen), CheckupJson.Default.ReachMap))
        );
    }

    /// <summary>An ingress opens no port. So a refused list of them hides none.</summary>
    [Fact]
    public async Task RefusedIngressesHideNoPort()
    {
        var web = await Nginx(Site("shop.example.org", "443 ssl", "http://127.0.0.1:3001"));
        Assert.Contains("nothing listens there", Reach(await Ss("0.0.0.0:443 nginx"), web, Refused("ingresses")));
    }

    /// <summary>With kubectl missing the probe says that there is no cluster. The port says something else.</summary>
    [Fact]
    public async Task ASignCountsMoreThanAMissingKubectl()
    {
        var none = Build.Blind("kube", Sight.NotPresent, "there is no Kubernetes here");
        Assert.Contains("rows may be missing", Reach(await Ss("*:6443 k3s-server", AppPort), none));
        Assert.DoesNotContain(
            "rows may be missing",
            Reach(await Ss("*:6444 k3s-server", "udp 0.0.0.0:6443 app", AppPort), none)
        );
        // It may hold the port that a site leads to.
        var web = await Nginx(Site("shop.example.org", "443 ssl", "http://127.0.0.1:30080"));
        Assert.DoesNotContain(
            "nothing listens there",
            Reach(await Ss("*:6443 k3s-server", "0.0.0.0:443 nginx"), web, none)
        );
        Assert.Contains("nothing listens there", Reach(await Ss("0.0.0.0:443 nginx"), web, none));
        // One we did read is no reason to doubt.
        Assert.DoesNotContain(
            "unless",
            Reach(await Ss("127.0.0.1:6443 k3s-server", AppPort), await Cluster(ClusterIpService, ""))
        );
    }

    /// <summary>k3s brings Traefik, and a small app for each service that opens its ports on the server. That one passes on only to its service.</summary>
    [Fact]
    public async Task OnK3sTheAppsAreDoubtedAndTheNoteSaysWhy()
    {
        static Dictionary<string, string> Is(string app) => new() { ["app"] = app };
        Workload[] apps =
        [
            Build.Workload(Build.KContainer() with { Image = "rancher/mirrored-library-traefik:3.3" }) with
            {
                Namespace = "kube-system",
                Name = "traefik",
                Labels = Is("traefik"),
            },
            Build.Workload(Build.KContainer(hostPorts: [80, 443]) with { Image = "rancher/klipper-lb:v0.4.9" }) with
            {
                Namespace = "kube-system",
                Kind = "DaemonSet",
                Name = "svclb-traefik-0a1b2c3d",
                Labels = Is("svclb"),
            },
            Build.Workload(Build.Healthy),
        ];
        KService service = new("kube-system", "traefik", "LoadBalancer", "10.43.0.7", [80, 443], [], Is("traefik"))
        {
            HasOutsideAddress = true,
        };
        var ss = await Ss("*:6443 k3s-server", "*:10250 k3s-server", "0.0.0.0:22 sshd", AppPort, "10.0.0.9:5432 db");
        var reach = Reach(ss, Build.Kube(s => s with { Services = [service] }, apps)[0]);
        Assert.Equal(
            [
                Anywhere,
                NotKnown,
                Private + ", unless Traefik in app kube-system/traefik passes it on",
                Containers + ", unless Traefik in app kube-system/traefik passes it on",
                ThisServer,
            ],
            Headings(reach)
        );
        Assert.Contains("Not read: what Traefik in app kube-system/traefik passes on.", reach);
        Assert.DoesNotContain("rows may be missing", reach);
        // Without the services the cluster is what we did not read.
        Assert.Contains(
            Private + ", unless Traefik in app kube-system/traefik or the cluster passes it on",
            Headings(Reach(ss, Build.Kube(s => s with { Denied = ["services"] }, apps)[0]))
        );
        // One in front of an app on another port is no reason to doubt.
        Assert.DoesNotContain(
            "unless",
            Reach(
                ss,
                Build.Kube(
                    s => s with { Services = [service with { Ports = [5432] }] },
                    apps[1] with
                    {
                        Containers = [Build.KContainer(hostPorts: [80]) with { Image = "rancher/klipper-lb:v0.4.9" }],
                    },
                    apps[2]
                )[0]
            )
        );
    }

    [Fact]
    public async Task AnAppBehindALoadBalancerIsNamed()
    {
        var reach = Reach(await Ss("10.0.0.9:5432 db"), Front(Proxy, "LoadBalancer", 443, outside: true));
        Assert.Equal(
            [
                NotKnown,
                Private + ", unless app shop/front passes it on",
                Containers + ", unless app shop/front passes it on",
            ],
            Headings(reach)
        );
        Assert.EndsWith(
            "Not read: whether app shop/front passes on what comes in on its port for web pages.",
            Under(reach, Headings(reach)[1])
        );
        // One we know by name has its own sentence.
        Assert.Contains(
            "Not read: what Envoy in app shop/front passes on.",
            Reach(await Ss("10.0.0.9:5432 db"), Front("envoyproxy/envoy:1", "LoadBalancer", 443, outside: true))
        );
        Assert.DoesNotContain(
            "for web pages",
            Reach(await Ss("10.0.0.9:5432 db"), Front("envoyproxy/envoy:1", "LoadBalancer", 443, outside: true))
        );
        // A node port is on every address of the server. So the file says from where.
        Assert.Equal(
            Zone.Anywhere,
            Assert.Single(ReachBuilder.Build([Front(Proxy, "NodePort", 443, 30443)]).Unread).From
        );
    }

    /// <summary>443 is the port of the service there, and what comes in from outside comes in on 30443.</summary>
    [Fact]
    public void BesideANodePortWeDoNotSay80Or443()
    {
        var reach = Reach(Front(Proxy, "NodePort", 443, 30443));
        Assert.Contains("Not read: whether app shop/front passes on what comes in on its port for web pages.", reach);
        Assert.DoesNotContain("80 or 443", reach);
    }

    /// <summary>An app that people get to in another way is an app like any other: over an ingress, or on a port that is not for web pages.</summary>
    [Fact]
    public void OnlyTheAppBehindThatServiceIsNamed()
    {
        static KubeState Of(Observation o) => (KubeState)o.Data!;
        var ingress = Of(Front(Proxy, "ClusterIP", 80)) with
        {
            Ingresses = [new("shop", "in", ["shop.example.org"], ["front"], true)],
        };
        Assert.DoesNotContain("unless", Reach(Build.Seen("kube", ingress)));
        var two = Of(Front(Proxy, "LoadBalancer", 443, outside: true));
        two = two with
        {
            Workloads =
            [
                .. two.Workloads,
                Build.Workload(Build.KContainer(hostPorts: [8443])) with
                {
                    Name = "other",
                    Labels = new Dictionary<string, string> { ["app"] = "other" },
                },
            ],
        };
        Assert.Contains(Containers + ", unless app shop/front passes it on", Headings(Reach(Build.Seen("kube", two))));
    }

    [Fact]
    public async Task InterfacesWeCouldNotReadAreSaid()
    {
        Observation[] seen = [await SsOn([], "10.0.0.9:5432 db", AppPort)];
        const string sign =
            "We know this from: we could not read the network interfaces, so we do not know whether this server has a public address of its own.";
        Assert.Equal([Private + ", unless your router or provider passes it on", ThisServer], Headings(Reach(seen)));
        Assert.EndsWith(
            "Not read: whether your router or provider passes ports on from outside.\n" + sign,
            Under(Reach(seen), Headings(Reach(seen))[0])
        );
        Assert.DoesNotContain("no network interface of this server", Reach(seen));
        Assert.Null(
            Schema.CheckReach(JsonSerializer.Serialize(ReachBuilder.Build(seen), CheckupJson.Default.ReachMap))
        );
        Assert.Contains(sign, Reach(await SsOn(new() { ["127.0.0.1"] = "lo" }, "10.0.0.9:5432 db")));
        // A server with only IPv6 has interfaces, and we did read them.
        Assert.DoesNotContain(sign, Reach(await SsOn(new() { ["2001:db8::9"] = "eth0" }, "10.0.0.9:5432 db")));
    }

    /// <summary>nginx may hold the port in a line of ss that we could not read. So its files count for more than its place on the VPN.</summary>
    [Fact]
    public async Task HalfAnSsDoesNotTellUsEveryHolder()
    {
        var files = await Shut("100.64.0.7:443 ssl");
        string[] ports = ["100.64.0.7%wg0:443 nginx", "10.0.0.9:5432 db"];
        Assert.Contains(Private, Headings(Reach(await Ss(ports), files)));
        Assert.Contains(
            Private + ", unless the web server or a program that we did not see passes it on",
            Headings(Reach(await Ss([.. ports, "what"]), files))
        );
    }

    /// <summary>Two names are joined by "and", and more as in the heading.</summary>
    [Fact]
    public async Task NamesInASentenceAreJoinedAsPeopleDo()
    {
        Assert.Contains(
            "Not read: what Caddy and HAProxy pass on.",
            Reach(await Ss("0.0.0.0:8443 caddy", "0.0.0.0:9443 haproxy", AppPort))
        );
        Assert.Contains(
            "Not read: what Caddy, HAProxy and Envoy pass on.",
            Reach(await Ss("0.0.0.0:8443 caddy", "0.0.0.0:9443 haproxy", "0.0.0.0:10443 envoy", AppPort))
        );
        Assert.Contains(
            "Not read: whether kamal-proxy and node pass on what comes in on their ports for web pages.",
            Reach(await Ss("0.0.0.0:80 kamal-proxy", "0.0.0.0:443 node", AppPort))
        );
        Assert.Contains(
            "Not read: which ports ngrok and bore pass on.",
            Reach(await Ss("127.0.0.1:4040 ngrok", "127.0.0.1:4041 bore", AppPort))
        );
    }

    [Fact]
    public async Task AProgramBoundToTheNetworkOfContainersHasNoStar()
    {
        foreach (var every in new[] { "*", "0.0.0.0" })
        {
            var reach = Reach(await SsOn(new(Public) { ["172.17.0.1"] = "docker0" }, every + "%docker0:9000 app"));
            Assert.Contains(
                "- port 9000 (tcp): app\n  We know this from: it listens on every address of the interface docker0.",
                reach
            );
        }
        Assert.Contains(
            "We know this from: it listens on the container network docker0 (172.17.0.1).",
            Reach(await SsOn(new(Public) { ["172.17.0.1"] = "docker0" }, "172.17.0.1:9000 app"))
        );
    }

    [Fact]
    public async Task ASiteOnAVpnSaysWhatItsPortSays()
    {
        var files = await Nginx(Site("in.example.org", "10.8.0.1:443 ssl", "http://127.0.0.1:3000"));
        var own = Reach(await SsOn(Lan, "10.8.0.1:443 nginx"), files);
        Assert.Contains(
            "We know this from: the web server's files name it, and the web server listens on the VPN interface wg0 (10.8.0.1).",
            own
        );
        Assert.Contains("We know this from: it listens on the VPN interface wg0 (10.8.0.1).", own);
        // Then no port has that address, and the site says it alone.
        var wide = Reach(await SsOn(Lan, "0.0.0.0:443 nginx"), files);
        Assert.Contains("the web server listens on an address of a VPN (10.8.0.1).", wide);
        Assert.DoesNotContain("private address", own + wide);
    }

    [Fact]
    public async Task WhatDockerDidNotTellUsIsSaid()
    {
        var reach = Reach(await Ss("0.0.0.0:8443", AppPort), Build.Blind("docker", Sight.NotAllowed, "no"));
        Assert.Contains($"{ThisServer}, unless a container that we did not see passes it on", Headings(reach));
        Assert.Contains("Not read: what runs in Docker, or a part of it.", reach);
    }

    // ---- port 80 and 443 ----

    [Theory]
    [InlineData("kamal-proxy")]
    [InlineData("frps")]
    [InlineData("traefik-v3")]
    [InlineData("node")]
    public async Task AnyProgramOnAPortForWebPagesCanPassOn(string program)
    {
        foreach (var port in new[] { 80, 443 })
        {
            var reach = Reach(await Ss($"0.0.0.0:{port} {program}", AppPort));
            Assert.Equal(["From anywhere", $"Only from this server, unless {program} passes it on"], Headings(reach));
            Assert.Contains($"Not read: whether {program} passes on what comes in on its port for web pages.", reach);
            Assert.DoesNotContain("could not see which program", reach);
        }
        // On another port the name is all we go by, and on this server only nobody comes to it.
        Assert.DoesNotContain("unless", Reach(await Ss($"0.0.0.0:8080 {program}", AppPort)));
        Assert.DoesNotContain("unless", Reach(await Ss($"127.0.0.1:443 {program}", AppPort)));
    }

    [Theory]
    [InlineData("basecamp/kamal-proxy")]
    [InlineData("shop-nginx")]
    [InlineData("apache/apisix")]
    public void AnyContainerOnAPortForWebPagesCanPassOn(string image)
    {
        var docker = Docker(
            Container("front", published: Port("0.0.0.0", 443)) with
            {
                Image = image,
            },
            Container("shop-db")
        );
        Assert.Equal(["From anywhere", $"{Containers}, unless container front passes it on"], Headings(Reach(docker)));
        Assert.Contains(
            "Not read: whether container front passes on what comes in on its port for web pages.",
            Reach(docker)
        );
        Assert.Equal(
            ["From anywhere", $"{Containers}, unless container front passes it on"],
            Headings(
                Reach(
                    docker,
                    Build.Seen(
                        "host.listeners",
                        new Listeners([new("tcp", "0.0.0.0", 443, "", "docker-proxy", 1)], true)
                    )
                )
            )
        );
    }

    [Fact]
    public void AnyAppOfTheClusterOnAPortForWebPagesCanPassOn()
    {
        var front = Build.Workload(
            Build.KContainer(hostPorts: [443]) with
            {
                Image = "registry.example.org/ingress-nginx/controller:1",
            }
        ) with
        {
            Name = "front",
        };
        Assert.Contains(
            $"{Containers}, unless app shop/front passes it on",
            Headings(Reach(Build.Kube(front, Build.Workload(Build.Healthy) with { Name = "web" })[0]))
        );
    }

    [Fact]
    public async Task AProgramWeCannotSeeOnPort80Counts()
    {
        Assert.Contains(
            $"{ThisServer}, unless the program on port 80 passes it on",
            Headings(Reach(await Ss("0.0.0.0:80", AppPort)))
        );
        var both = Reach(await Ss("0.0.0.0:80", "0.0.0.0:443", AppPort));
        Assert.Contains(
            $"{ThisServer}, unless the program on port 80 or the program on port 443 passes it on",
            Headings(both)
        );
        Assert.Contains(
            "Not read: what the programs on the ports 80 and 443 pass on, because we could not see which programs those are.",
            both
        );
    }

    [Fact]
    public async Task WhatHoldsThePortIsNamedOnce()
    {
        // Its own sentence says it already.
        Assert.Equal(
            ["From anywhere", $"{ThisServer}, unless ngrok passes it on"],
            Headings(Reach(await Ss("0.0.0.0:443 ngrok", AppPort)))
        );
        Assert.DoesNotContain("for web pages", Reach(await Ss("0.0.0.0:443 ngrok", AppPort)));
        // One that does not run passes nothing on.
        Assert.DoesNotContain(
            "unless",
            Reach(
                Build.Kube(
                    Build.Workload(Build.KContainer(hostPorts: [443]) with { Runs = false }) with
                    {
                        Name = "front",
                    },
                    Build.Workload(Build.Healthy)
                )[0]
            )
        );
    }

    [Fact]
    public void AHeadingWithVeryManyNamesIsStillWhole()
    {
        var docker = Docker([
            .. Enumerable
                .Range(1, 40)
                .Select(i => Container($"a-container-with-a-name-{i}", published: Port($"203.0.113.{i}", 443))),
            Container("shop-db"),
        ]);
        var heading = Assert.Single(Headings(Reach(docker)), h => h.StartsWith(Containers));
        Assert.EndsWith(" or something else that is named below passes it on", heading);
        Assert.InRange(heading.Length, 100, 390);
        Assert.Matches(
            @"Not read: whether container a-container-with-a-name-1, .* and \d+ more pass on what comes in on their ports for web pages\.",
            Reach(docker)
        );
    }

    // ---- which nginx we read ----

    [Fact]
    public async Task AnNginxIsReadOnlyForWhatItsFilesName()
    {
        var old = await Nginx(Site("shop.example.org", "80", "http://127.0.0.1:3009"));
        var more = Reach(await Ss("0.0.0.0:80 nginx", "0.0.0.0:443 nginx", AppPort), old);
        Assert.Contains($"{ThisServer}, unless nginx passes it on", Headings(more));
        Assert.Contains("Not read: what nginx passes on.", more);
        // Also on a port that is not for web pages.
        Assert.Contains("unless nginx", Reach(await Ss("0.0.0.0:80 nginx", "0.0.0.0:8443 nginx", AppPort), old));
        Assert.DoesNotContain("unless", Reach(await Ss("0.0.0.0:80 nginx", "127.0.0.1:8443 nginx", AppPort), old)); // nobody from outside gets there
        // An own image on the server's network, and old files of an nginx that is gone.
        Assert.Contains(
            "unless nginx",
            Reach(
                await Ss("0.0.0.0:8443 nginx", AppPort),
                old,
                Docker(Container("front", "host") with { Image = "shop-front:7" })
            )
        );
    }

    /// <summary>A line for HTTP/3 opens UDP, and does not say so.</summary>
    [Fact]
    public async Task ALineForHttp3NamesItsUdpPortToo()
    {
        Observation[] seen =
        [
            await Ss("udp 0.0.0.0:443", "udp 0.0.0.0:444 nginx", "0.0.0.0:444 nginx", AppPort),
            await Nginx(
                "server { listen 443 quic reuseport; listen 444 quic; listen 444 ssl; server_name shop.example.org; location / { proxy_pass http://127.0.0.1:3000; } }"
            ),
        ];
        AssertGroup(Anywhere, Reach(seen), "site shop.example.org");
        AssertGroup(Anywhere, Reach(seen), "port 3000");
        Assert.DoesNotContain("unless", Reach(seen));
    }

    /// <summary>It is one web server, and it is named once.</summary>
    [Fact]
    public async Task FilesWeCouldNotReadAreTheOnesOfThisNginx()
    {
        var reach = Reach(await Ss("0.0.0.0:443 nginx", AppPort), await Nginx("", ("etc/nginx/nginx.conf", "", true)));
        Assert.Equal(["From anywhere", $"{ThisServer}, unless the web server passes it on"], Headings(reach));
        Assert.DoesNotContain("what nginx passes on", reach);
    }

    // ---- who gets to a proxy ----

    [Fact]
    public async Task AProxyThatOnlyThePrivateNetworkReachesCounts() =>
        Assert.Contains(
            $"{ThisServer}, unless Caddy passes it on",
            Headings(Reach(await Ss("10.0.0.9:8443 caddy", AppPort)))
        );

    /// <summary>Between two starts Docker shows no port of it. The doubt does not come and go with that.</summary>
    [Fact]
    public void AProxyThatIsBeingRestartedCounts() =>
        Assert.Contains(
            $"{Containers}, unless HAProxy in container front passes it on",
            Headings(Reach(Docker(HaProxy() with { State = "restarting", Published = [] }, Container("shop-db"))))
        );

    // ---- socket files ----

    [Theory]
    [InlineData("unix:/run/in.sock", "unix:/var/run/in.sock")]
    [InlineData("unix:/var/run/in.sock", "unix:/run/in.sock")]
    [InlineData("unix:/var/run/in.sock", "unix:/var/run/in.sock")]
    public async Task OneSocketFileHasTwoNames(string target, string listen)
    {
        Observation[] seen =
        [
            await Ss("0.0.0.0:443 nginx", AppPort),
            await Nginx(
                Site("shop.example.org", "443 ssl", "http://" + target)
                    + Site("in.example.org", listen, "http://127.0.0.1:3000")
            ),
        ];
        AssertGroup(Anywhere, Reach(seen), "site in.example.org");
        AssertGroup(Anywhere, Reach(seen), "port 3000");
        Assert.DoesNotContain("socket file /", Reach(seen));
    }

    [Fact]
    public async Task ASocketFileThatNobodyAnswersIsSaid()
    {
        Observation[] seen =
        [
            await Ss("0.0.0.0:443 nginx"),
            await Nginx(Site("shop.example.org", "443 ssl", "http://unix:/var/run/app.sock")),
        ];
        Assert.Contains(
            "- site shop.example.org, passed on to the socket file /run/app.sock (we do not see who answers)\n",
            Reach(seen)
        );
        Assert.DoesNotContain("Sites without a target", Reach(seen));
        Assert.Null(
            Schema.CheckReach(JsonSerializer.Serialize(ReachBuilder.Build(seen), CheckupJson.Default.ReachMap))
        );
    }

    // ---- a program bound to one interface ----

    [Theory]
    [InlineData("0.0.0.0%eth0", "203.0.113.9", Zone.Anywhere)]
    [InlineData("0.0.0.0%eth0", "10.0.0.9", Zone.PrivateNetwork)]
    [InlineData("0.0.0.0%eth0", "10.0.0.9 203.0.113.9", Zone.Anywhere)]
    [InlineData("0.0.0.0%eth0", "10.0.0.9 2001:db8::9", Zone.PrivateNetwork)] // it waits for IPv4 only
    [InlineData("*%eth0", "10.0.0.9 2001:db8::9", Zone.Anywhere)]
    [InlineData("0.0.0.0%eth0", "", Zone.Unknown)]
    [InlineData("0.0.0.0%br-lan", "192.168.1.1", Zone.PrivateNetwork)]
    [InlineData("0.0.0.0%cni0", "10.42.0.1", Zone.ContainersOnly)]
    [InlineData("0.0.0.0%cni0", "203.0.113.9", Zone.Anywhere)]
    [InlineData("0.0.0.0%cni0", "", Zone.Unknown)]
    [InlineData("0.0.0.0%docker0", "172.17.0.1", Zone.ContainersOnly)]
    [InlineData("0.0.0.0%docker0", "", Zone.Unknown)]
    [InlineData("0.0.0.0%wg0", "10.8.0.1", Zone.PrivateNetwork)]
    [InlineData("0.0.0.0%wg0", "203.0.113.9", Zone.Anywhere)]
    [InlineData("0.0.0.0%lo", "127.0.0.1", Zone.ThisServer)]
    [InlineData("0.0.0.0%lo", "127.0.0.1 203.0.113.9", Zone.Anywhere)]
    [InlineData("10.42.0.1%cni0", "10.42.0.1", Zone.ContainersOnly)]
    [InlineData("10.42.0.0%flannel.1", "10.42.0.0", Zone.ContainersOnly)]
    [InlineData("10.42.0.7%veth12ab", "10.42.0.7", Zone.ContainersOnly)]
    [InlineData("203.0.113.9%cni0", "203.0.113.9", Zone.Anywhere)]
    [InlineData("10.42.0.7%cni-own", "10.42.0.7", Zone.PrivateNetwork)]
    public async Task AProgramOnOneInterfaceIsAsWideAsItsWidestAddress(string at, string addresses, Zone zone) =>
        Assert.Equal(
            zone,
            ReachBuilder
                .Build([
                    await SsOn(
                        addresses
                            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                            .ToDictionary(a => a, _ => at.Split('%')[1]),
                        at + ":5432"
                    ),
                ])
                .Nodes.Single(n => n.Kind == "listener")
                .Zone
        );

    [Fact]
    public async Task ASentenceAboutOneInterfaceNamesIt()
    {
        Dictionary<string, string> cards = new() { ["203.0.113.9"] = "eth0", ["10.0.0.9"] = "eth1" };
        Assert.Contains(
            "We know this from: it listens on every address of the interface eth0.",
            Reach(await SsOn(cards, "0.0.0.0%eth0:9100 app"))
        );
        Assert.Contains(
            "We know this from: it listens on every address of the interface eth1.",
            Reach(await SsOn(cards, "0.0.0.0%eth1:9100 app"))
        );
        Assert.Contains(
            "We know this from: it listens on the interface eth2, whose addresses we do not know.",
            Reach(await SsOn(cards, "0.0.0.0%eth2:9100 app"))
        );
        // The web server too.
        var site = Reach(
            await SsOn(cards, "0.0.0.0%eth0:443 nginx"),
            await Nginx(Site("shop.example.org", "443 ssl", "http://127.0.0.1:3000"))
        );
        Assert.Contains("the web server listens on every address of the interface eth0.", site);
        Assert.DoesNotContain("every IPv4 address", site);
        var vpn = Reach(
            await SsOn(
                new() { ["100.64.0.7"] = "wg0", ["127.0.0.1"] = "lo" },
                "0.0.0.0%wg0:443 nginx",
                "0.0.0.0%lo:3000 app"
            ),
            await Nginx(Site("shop.example.org", "443 ssl", "http://127.0.0.1:3009"))
        );
        Assert.Contains("the web server listens on the VPN interface wg0 (0.0.0.0).", vpn);
        Assert.Contains("- port 3000 (tcp) on every address of the interface lo: app\n", vpn);

        string Title(Observation ss) => Assert.Single(Checker.Run([ss], Build.Now).Found).FindingInfo.Title;
        Assert.EndsWith("on every address of the interface eth0", Title(await SsOn(cards, "0.0.0.0%eth0:9100 app")));
        Assert.EndsWith(
            "on every network of this server",
            Title(await SsOn(cards, "0.0.0.0%eth0:9100 app", "0.0.0.0:9100 app"))
        );
        // We do not know who gets there. So the finding stays.
        Assert.EndsWith("on every address of the interface eth2", Title(await SsOn(cards, "0.0.0.0%eth2:9100 app")));
        Assert.Empty(Checker.Run([await SsOn(cards, "0.0.0.0%eth1:9100 app")], Build.Now).Found);
    }

    // ---- the id of a finding stays ----

    [Theory]
    [InlineData(9100, "R-REACH-02")]
    [InlineData(5432, "R-REACH-01")]
    public async Task OnlyTheWordsOfAFindingChanged(int port, string rule)
    {
        Observation[] seen = [await Ss($"[::ffff:0.0.0.0]:{port} app")];
        var found = Assert.Single(Checker.Run(seen, Build.Now).Found);
        Assert.Equal((rule, $"tcp/::ffff:0.0.0.0/{port}"), (found.FindingInfo.Analytic.Uid, found.Resources[0].Uid));
        Assert.EndsWith("on every network of this server", found.FindingInfo.Title);
        Assert.Single(WaysIn.NodesOf(ReachBuilder.Build(seen), "listener", found.Resources[0].Uid));
    }

    // ---- services of the cluster ----

    private const string NoPods =
        """{"metadata":{"namespace":"shop","name":"gone"},"spec":{"type":"ClusterIP","clusterIP":"10.43.0.7","selector":{"app":"gone"},"ports":[{"port":80}]}}""";

    [Fact]
    public async Task AServiceWithoutPodsIsNamed()
    {
        var reach = Reach(
            await Ss("0.0.0.0:443 nginx"),
            await Nginx(Site("shop.example.org", "443 ssl", "http://10.43.0.7:80")),
            await Cluster(NoPods, "")
        );
        Assert.Contains("- site shop.example.org, passed on to service shop/gone (we found no pods for it)\n", reach);
        Assert.DoesNotContain("not seen on this server", reach);
        Assert.Equal(1, reach.Split("shop/gone").Length - 1);
    }

    [Fact]
    public async Task ALoadBalancerWithoutAnAppHasARow()
    {
        var kube = await Cluster(NoPods.Replace("ClusterIP\"", "LoadBalancer\""), "");
        AssertGroup(NotKnown, Reach(kube), "service shop/gone (we found no pods for it)");
        Assert.Contains(
            "We know this from: it has an address outside the cluster, and we do not see from where that one can be reached.",
            Reach(kube)
        );
        Assert.Null(
            Schema.CheckReach(JsonSerializer.Serialize(ReachBuilder.Build([kube]), CheckupJson.Default.ReachMap))
        );
        Assert.DoesNotContain("service", Reach(await Cluster(NoPods, "")));
    }

    // ---- the line that says what we did not read ----

    [Fact]
    public async Task WhatWeDidNotReadIsNeverCutOff()
    {
        var sites = string.Concat(
            Enumerable
                .Range(0, 60)
                .Select(i =>
                    Site($"s{i}.example.org", "443 ssl", $"http://a-rather-long-name-of-an-app-{i}.example.org:3000")
                )
        );
        var reach = Reach(
            await Ss(
                "0.0.0.0:443 nginx",
                "0.0.0.0:80",
                "0.0.0.0:8080 caddy",
                "0.0.0.0:8081 haproxy",
                "100.64.0.7%tailscale0:41641",
                AppPort,
                "what"
            ),
            await Nginx(
                "include /etc/nginx/sites/*.conf; "
                    + sites
                    + Site("v.example.org", "443 ssl", "http://$up")
                    + Site("l.example.org", "8000-8001", "http://127.0.0.1:3009"),
                [
                    .. Enumerable
                        .Range(0, 30)
                        .Select(i => ($"etc/nginx/sites/a-rather-long-name-of-a-file-{i}.conf", "", true)),
                ]
            ),
            Docker(Container("shop-db"))
        );
        Assert.DoesNotContain(reach.Split('\n'), l => l.EndsWith('…'));
        foreach (var heading in Headings(reach).Where(h => h.Contains("unless")))
        {
            foreach (
                var part in new[]
                {
                    "files of the web server (",
                    "did not understand (1)",
                    "we look up none (",
                    "what Caddy and HAProxy pass on",
                    "the program on port 80",
                    "Tailscale",
                    "what listens on this server",
                }
            )
            {
                Assert.Contains(part, Under(reach, heading));
            }
        }

        Assert.Matches(@"-0\.conf.* and \d+ more\)", reach);
        Assert.Contains(Headings(reach), h =>
            h
            == "Only from this server, unless the web server, Caddy, HAProxy, the program on port 80, Tailscale or a program that we did not see passes it on"
        );
        // In a paragraph of its own.
        Assert.All(reach.Split("\n\n"), p => Assert.InRange(p.Split("Not read:").Length, 1, 2));
    }
}
