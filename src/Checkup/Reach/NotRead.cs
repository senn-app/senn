using System.Globalization;
using Checkup.Probes;
using Checkup.Rules;

namespace Checkup.Reach;

/// <summary>What we did not read and what may pass on to something: from where somebody gets to it, and to what it gets itself.</summary>
internal static class NotRead
{
    /// <param name="At">The nodes over which somebody gets to it.</param>
    /// <param name="Else">From where somebody gets to it when there is no such node: we could not tell, or it is a tunnel.</param>
    private sealed record Passer(
        UnreadPart What,
        IReadOnlyList<string> Names,
        int Count,
        Reaches Reaches,
        IReadOnlyList<string> At,
        Zone Else = Zone.Unknown
    );

    /// <param name="named">The listeners that the web server's files name.</param>
    /// <param name="unclear">How many of its listen lines we did not understand.</param>
    public static IReadOnlyList<Unread> Of(
        ReachMap map,
        IReadOnlySet<string> named,
        int unclear,
        IReadOnlyList<Observation> observations
    )
    {
        var nodes = map.Nodes.ToDictionary(n => n.Id);
        Passer[] all =
        [
            .. WebServer(map, unclear, observations),
            .. Programs(map, nodes, named, unclear, observations),
            .. Others(observations),
        ];

        // First what is before the server: a proxy on a private address is as open as the router makes it.
        Unread[] router =
        [
            .. observations
                .Select(o => o.Data)
                .OfType<Listeners>()
                .Where(l => l.HasPublicIPv4 != true)
                .Take(1)
                .Select(l => new Unread(
                    UnreadPart.Router,
                    1,
                    l.HasPublicIPv4 is null ? [Interfaces] : [],
                    Zone.Anywhere,
                    Reaches.PrivateAddresses
                )),
        ];

        // Where each of them was seen. One in a container can also get to one on the server, and that one gets to more.
        var seen = new WaysIn(map with { Unread = router });
        var close = all.Where(p => p.Reaches == Reaches.NotLoopback).Select(p => Said(p, seen)).ToList();
        var over = new WaysIn(map with { Unread = [.. router, .. close] });
        var found = all.Select(p => Said(p, p.Reaches == Reaches.NotLoopback ? seen : over))
            .Where(u => WaysIn.IsOpen(u.From))
            .GroupBy(u => (u.What, u.From, u.Reaches))
            .Select(g =>
                (
                    g.Key,
                    Names: InOrder(g.Key.What, g.SelectMany(u => u.Names).Distinct()),
                    Count: g.Sum(u => u.Count),
                    By: g.SelectMany(u => u.By ?? []).Distinct().ToLookup(b => b.Name)
                )
            )
            .Select(g => new Unread(
                g.Key.What,
                g.Names.Count > 0 ? g.Names.Count : g.Count,
                g.Names,
                g.Key.From,
                g.Key.Reaches
            )
            {
                By =
                    g.Key.What == UnreadPart.Proxy
                        ? [.. g.Names.SelectMany(n => g.By[n].OrderBy(b => b.In ?? "", StringComparer.Ordinal))]
                        : null,
            });
        return [.. found.Concat(router).OrderBy(u => u.What).ThenBy(u => WaysIn.Width(u.From)).ThenBy(u => u.Reaches)];
    }

    private static Unread Said(Passer p, WaysIn ways) =>
        new(
            p.What,
            p.Count,
            p.Names,
            p.At.Select(id => ways.Of(id).AtMost).DefaultIfEmpty(p.Else).MinBy(WaysIn.Width),
            p.Reaches
        )
        {
            By =
                p.What == UnreadPart.Proxy
                    ?
                    [
                        .. p.Names.Select(n => new ProxyAt(
                            n,
                            p.At.FirstOrDefault(id =>
                                id.StartsWith("container:", StringComparison.Ordinal)
                                || id.StartsWith("workload:", StringComparison.Ordinal)
                            )
                        )),
                    ]
                    : null,
        };

    private static IReadOnlyList<string> InOrder(UnreadPart what, IEnumerable<string> names) =>
        what switch
        {
            UnreadPart.Proxy => [.. Proxies.InOrder(names.ToHashSet())],
            UnreadPart.ProxyPort => [.. names.OrderBy(int.Parse)],
            UnreadPart.Tunnel => [.. Tunnels.Of([.. names]).Select(t => t.Id)],
            UnreadPart.WebPort => [.. names.Order(StringComparer.Ordinal)],
            _ => [.. names],
        };

    private static bool IsBlind(Observation o) => o.Data is null && o.Sight != Sight.NotPresent;

    private static bool SeesEveryHolder(IReadOnlyList<Observation> observations) =>
        observations.Any(o => o.Data is Listeners { OwnersVisible: true } && o.Gaps.Count == 0);

    /// <summary>The web server whose files we look for. It is reached where it listens, and where its sites are.</summary>
    private static IEnumerable<Passer> WebServer(ReachMap map, int unclear, IReadOnlyList<Observation> observations)
    {
        var files = observations.Where(o => o.Probe == "web").Select(o => o.Data).OfType<WebState>().ToList();
        HashSet<string> sites =
        [
            .. map
                .Nodes.Where(n => n.Kind == "site" && n.SeenBy?.Contains("web") == true && !WaysIn.IsNoDoor(n))
                .Select(n => n.Id),
        ];
        string[] known =
        [
            .. sites,
            .. map.Edges.Where(e => e.Kind == "held_by" && e.To == "process:nginx").Select(e => e.From),
        ];
        // What stands in a file we did not read may open another port, unless the system tells us of every port who holds it.
        var maybeMore = SeesEveryHolder(observations) ? known : [];
        if (observations.Any(o => o.Probe == "web" && IsBlind(o)))
        {
            yield return new(UnreadPart.WebServer, [], 1, Reaches.Everything, maybeMore);
        }

        if (files.SelectMany(w => w.Unreadable).Distinct().ToList() is { Count: > 0 } shut)
        {
            yield return new(UnreadPart.WebFiles, shut, shut.Count, Reaches.Everything, maybeMore);
        }
        // A site that nobody serves passes nothing on.
        if (files.Sum(w => w.UnknownTargets) is > 0 and var targets && known.Length > 0)
        {
            yield return new(UnreadPart.WebTargets, [], targets, Reaches.Everything, known);
        }

        var names = map
            .Nodes.Where(n => n.RestsOn == RestsOn.NotLookedUp)
            .ToDictionary(n => n.Id, n => n.Name[..n.Name.LastIndexOf(':')]);
        var toNames = map.Edges.Where(e => names.ContainsKey(e.To) && sites.Contains(e.From)).ToList();
        if (toNames.Count > 0)
        {
            string[] hosts = [.. toNames.Select(e => names[e.To]).Distinct().Order(StringComparer.Ordinal)];
            yield return new(
                UnreadPart.WebNames,
                hosts,
                hosts.Length,
                Reaches.Everything,
                [.. toNames.Select(e => e.From).Distinct()]
            );
        }
        if (unclear > 0)
        {
            yield return new(UnreadPart.WebListen, [], unclear, Reaches.Everything, maybeMore);
        }
    }

    /// <summary>Every other web server and proxy, and whatever holds a port for web pages.</summary>
    private static IEnumerable<Passer> Programs(
        ReachMap map,
        Dictionary<string, Node> nodes,
        IReadOnlySet<string> named,
        int unclear,
        IReadOnlyList<Observation> observations
    )
    {
        static string[] KnownOf(IEnumerable<string> images) =>
            [.. images.Select(Proxies.OfImage).OfType<string>().Distinct()];
        static Passer Proxy(string name, Reaches reaches, params string[] at) =>
            new(UnreadPart.Proxy, [name], 1, reaches, at);
        var files = observations.Where(o => o.Probe == "web").Select(o => o.Data).OfType<WebState>().ToList();
        // Then we have said that we did not read it, or a part of it, and which port is whose we do not know.
        var said =
            observations.Any(o => o.Probe == "web" && IsBlind(o))
            || unclear > 0
            || files.Any(w => w.Unreadable.Count > 0);
        var kinds = new Dictionary<string, (string[] Proxies, Reaches Reaches)>();
        var served = new HashSet<string>();
        foreach (var o in observations)
        {
            switch (o.Data)
            {
                case DockerState docker:
                    foreach (var c in docker.Containers.Where(c => c.State is "running" or "restarting"))
                    {
                        kinds.TryAdd("container:" + c.Name, (KnownOf([c.Image]), OfContainer(c)));
                    }

                    break;
                case KubeState kube:
                    // ServiceLB of k3s passes on only to its own service, and that one is in the map.
                    foreach (
                        var w in kube.Workloads.Where(w =>
                            w.Containers.SelectMany(c => c.EachSetup())
                                .Any(c => c.Runs && !Proxies.IsServiceLb(c.Image))
                        )
                    )
                    {
                        kinds.TryAdd(
                            "workload:" + ReachBuilder.Key(w),
                            (
                                KnownOf(
                                    w.Containers.SelectMany(c => c.EachSetup()).Where(c => c.Runs).Select(c => c.Image)
                                ),
                                OfWorkload(w)
                            )
                        );
                    }
                    // On a load balancer or a node port no listener of the server says 80 or 443. The service does.
                    foreach (
                        var s in kube.Services.Where(s =>
                            (s.HasOutsideAddress || s.NodePorts.Count > 0) && s.Ports.Any(p => p is 80 or 443)
                        )
                    )
                    {
                        served.UnionWith(
                            kube.Workloads.Where(w => ReachBuilder.Selects(s, w))
                                .Select(w => "workload:" + ReachBuilder.Key(w))
                        );
                    }

                    break;
                // Without root ss does not say who holds a port. That a service starts with the server, everybody sees. Who gets to it, nobody.
                case Basics basics when !observations.Any(l => l.Data is Listeners { OwnersVisible: true }):
                    foreach (
                        var unit in basics.ProxyUnits.Where(u =>
                            u != Proxies.Nginx || !said && files.All(w => w.Sites.Count == 0)
                        )
                    )
                    {
                        yield return Proxy(unit, Reaches.Everything);
                    }

                    break;
            }
        }
        foreach (var (id, (proxies, reaches)) in kinds)
        {
            foreach (var name in proxies)
            {
                yield return Proxy(name, reaches, id);
            }
        }

        foreach (var id in served.Where(id => kinds.TryGetValue(id, out var kind) && kind.Proxies.Length == 0))
        {
            yield return new(UnreadPart.WebPort, [id], 1, kinds[id].Reaches, [id]);
        }

        var holders = map.Edges.Where(e => e.Kind == "held_by").ToLookup(e => e.From, e => nodes[e.To].Name);
        var behind = map.Edges.Where(e => e.Kind == "published_by").ToLookup(e => e.From, e => e.To);
        foreach (var n in map.Nodes.Where(n => n.Kind == "listener" && !WaysIn.IsNoDoor(n)))
        {
            // "docker-proxy" is only the helper of Docker. Under IPv4 and IPv6 two programs can hold one port.
            var programs = holders[n.Id].Where(h => h != "docker-proxy").ToList();
            foreach (
                var proxy in programs
                    .Where(p => p != Proxies.Nginx || !said && !named.Contains(n.Id))
                    .Select(Proxies.OfProgram)
                    .OfType<string>()
            )
            {
                yield return Proxy(proxy, Reaches.Everything, n.Id);
            }

            if (WaysIn.PortOf(n) is not ("tcp", 80 or 443 and var _))
            {
                continue;
            }

            foreach (var program in programs.Where(p => Proxies.OfProgram(p) is null && Tunnels.OfProgram(p) is null))
            {
                yield return new(UnreadPart.WebPort, ["process:" + program], 1, Reaches.Everything, [n.Id]);
            }

            if (programs.Count > 0)
            {
                continue;
            }

            foreach (
                var id in behind[n.Id].Where(id => kinds.TryGetValue(id, out var kind) && kind.Proxies.Length == 0)
            )
            {
                yield return new(UnreadPart.WebPort, [id], 1, kinds[id].Reaches, [n.Id]);
            }
            // Tailscale has its own sentence, and it is the only one on its interface.
            if (!behind[n.Id].Any() && n.Iface?.StartsWith("tailscale", StringComparison.Ordinal) != true)
            {
                yield return new(
                    UnreadPart.ProxyPort,
                    [WaysIn.PortOf(n)!.Value.Port.ToString(CultureInfo.InvariantCulture)],
                    1,
                    Reaches.Everything,
                    [n.Id]
                );
            }
        }
    }

    /// <summary>A tunnel starts from inside, so everybody can be at its other end. And what a probe could not look at can be anything.</summary>
    private static IEnumerable<Passer> Others(IReadOnlyList<Observation> observations)
    {
        foreach (var (id, reaches) in Tunnels.Places(observations))
        {
            yield return new(UnreadPart.Tunnel, [id], 1, reaches, [], Zone.Anywhere);
        }

        if (observations.Any(o => o.Probe == "host.listeners" && (IsBlind(o) || o.Gaps.Count > 0)))
        {
            yield return new(UnreadPart.Listeners, [], 1, Reaches.Everything, []);
        }

        if (observations.Any(o => o.Probe == "docker" && IsBlind(o) || o.Data is DockerState { HiddenApps.Count: > 0 }))
        {
            yield return new(UnreadPart.Docker, [], 1, Reaches.Everything, []);
        }

        if (ClusterSign(observations) is { } sign)
        {
            yield return new(UnreadPart.Cluster, [sign], 1, Reaches.Everything, []);
        }
        // We saw its apps, and not which of them is open. They get to loopback only from the server's own network.
        foreach (var kube in observations.Select(o => o.Data).OfType<KubeState>())
        {
            foreach (var kind in LeadIn.Where(kube.Denied.Contains))
            {
                yield return new(
                    UnreadPart.Cluster,
                    [kind],
                    1,
                    kube.Workloads.Select(OfWorkload).Append(Reaches.NotLoopback).Min(),
                    []
                );
            }
        }
    }

    /// <summary>The lists of a cluster that say what leads to its apps.</summary>
    internal static readonly string[] LeadIn = ["services", "ingresses"];

    /// <summary>
    /// Why we think that a cluster runs here that we could not read: a port, an interface, or "kubeconfig". That kubectl is
    /// installed is no sign.
    /// </summary>
    internal static string? ClusterSign(IReadOnlyList<Observation> observations)
    {
        if (observations.Any(o => o.Data is KubeState))
        {
            return null;
        }

        var listeners = observations.Select(o => o.Data).OfType<Listeners>().ToList();
        return listeners
            .SelectMany(l => l.Items)
            .Where(l => RuleTable.IsPortOfCluster(l.Proto, l.Port))
            .Select(l => l.Port.ToString(CultureInfo.InvariantCulture))
            .FirstOrDefault()
            ?? listeners
                .SelectMany(l => l.Interfaces.Keys)
                .Where(Zones.IsOfCluster)
                .Order(StringComparer.Ordinal)
                .FirstOrDefault()
            ?? (
                observations.Any(o => o.Probe == "kube" && IsBlind(o) && o.Why != Kube.NoKubeconfig) ? Kubeconfig : null
            );
    }

    internal const string Kubeconfig = "kubeconfig";

    /// <summary>Why a router counts, when it is not for the lack of a public address: we could not read the interfaces.</summary>
    internal const string Interfaces = "interfaces";

    /// <summary>From a network of its own a container gets to every address of the server but loopback. With the network of another one we do not know which that is.</summary>
    internal static Reaches OfContainer(Container c) =>
        c.NetworkMode == "host" || c.NetworkMode.StartsWith("container:", StringComparison.Ordinal)
            ? Reaches.Everything
            : Reaches.NotLoopback;

    internal static Reaches OfWorkload(Workload w) => w.HostNetwork ? Reaches.Everything : Reaches.NotLoopback;
}
