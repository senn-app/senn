using System.Globalization;
using System.Net;
using Checkup.Probes;

namespace Checkup.Reach;

/// <summary>Joins what the probes saw. It says only what was seen from inside the server, with the probe on every edge.</summary>
public static class ReachBuilder
{
    public const string Firewall =
        "We read this from inside the server. We could not read the firewall, and we did not test from the internet, so 'anywhere' means 'not limited by the program itself'.";

    internal const string NoProgram = "We could not see which program holds ";

    /// <summary>How the caveat begins when ss told us nothing at all. The reason follows.</summary>
    internal const string NoListeners = "We could not see what listens on this server";

    /// <summary>For whoever reads the map as a file. The note says it in its own words.</summary>
    internal const string PassedOn =
        "here. The zone this_server only says where a port listens. We cannot see yet which ports are passed on from there.";

    public static ReachMap Build(IReadOnlyList<Observation> observations)
    {
        // Docker and the cluster can open a port that ss does not show.
        var map = new Draft { OthersSeen = !observations.Any(HidesPorts) && NotRead.ClusterSign(observations) is null };
        foreach (var o in observations)
        {
            if (o.Data is Listeners listeners)
            {
                AddListeners(map, o, listeners);
            }
        }

        foreach (var o in observations)
        {
            switch (o.Data)
            {
                case DockerState docker:
                    AddDocker(map, o, docker);
                    break;
                case KubeState kube:
                    AddKube(map, o, kube);
                    break;
                case Basics basics:
                    AddBasics(map, o, basics);
                    break;
            }
        }
        // Last, so that what a site leads to is already there.
        foreach (var o in observations)
        {
            if (o.Data is WebState web)
            {
                AddWeb(map, o, web);
            }
        }

        LinkSites(map);

        var caveats = new List<string> { Firewall };
        var tunnels = Tunnels.Seen(observations);
        if (tunnels.Count > 0)
        {
            caveats.Add($"We saw {string.Join(", ", Tunnels.Of(tunnels).Select(t => t.InFull))} {PassedOn}");
        }

        if (
            observations.FirstOrDefault(o =>
                o.Probe == "host.listeners" && o.Data is null && o.Sight != Sight.NotPresent
            ) is
            { } blind
        )
        {
            caveats.Add($"{NoListeners} ({blind.Why}), so this map has gaps.");
        }

        foreach (var gap in observations.Where(o => o.Data is Listeners).SelectMany(o => o.Gaps))
        {
            caveats.Add($"We did not see {gap.What} ({gap.Why}), so this map has gaps.");
        }
        // By their names, as the note counts them at the top. One that another part of the files, or the cluster, serves is not among them.
        var silent = map.Nodes.Count(n => n is { Kind: "site", RestsOn: RestsOn.NothingListens });
        if (silent > 0)
        {
            caveats.Add(
                $"{silent} {(silent == 1 ? "site is" : "sites are")} in the web server's files, but nothing listens where they say, or another web server does. {(silent == 1 ? "It is" : "They are")} not in the lists."
            );
        }

        if (map.Edges.Any(e => e.Kind == "held_by" && e.Probe == "web"))
        {
            caveats.Add(
                "Where the system does not tell which program holds a port, we say nginx when its files name that port."
            );
        }

        var unknown = map.FromSs.Count(id => !map.Has(id, "held_by") && !map.Has(id, "published_by"));
        // Where no program can hide from us, one that has none is no gap.
        if (unknown > 0 && !observations.Any(o => o.Data is Listeners { SeesEveryProgram: true }))
        {
            caveats.Add($"{NoProgram}{unknown} {(unknown == 1 ? "listener" : "listeners")}.");
        }

        var done = new ReachMap(map.Nodes, map.Edges, caveats) { Format = Brand.ReachFormat, Tunnels = tunnels };
        done = done with
        {
            Unread = NotRead.Of(
                done,
                map.NamedByFiles,
                observations
                    .Select(o => o.Data)
                    .OfType<WebState>()
                    .SelectMany(w => w.Sites)
                    .SelectMany(x => x.Listen)
                    .Count(l => Lines(l).Any(line => line.IsUnclear)),
                observations
            ),
        };
        var ways = new WaysIn(done);
        return done with
        {
            Nodes =
            [
                .. done.Nodes.Select(n =>
                    !WaysIn.HasZone(n) ? n
                    : ways.Of(n.Id) is var way ? n with { Seen = way.Seen, AtMost = way.AtMost }
                    : n
                ),
            ],
        };
    }

    private static bool HidesPorts(Observation o) =>
        o.Data switch
        {
            null => o.Probe is "docker" or "kube" && o.Sight != Sight.NotPresent,
            DockerState docker => docker.HiddenApps.Count > 0,
            KubeState kube => kube.Denied.Contains("services"),
            _ => false,
        };

    private sealed class Draft
    {
        private readonly Dictionary<string, Node> _nodes = [];
        private readonly Dictionary<(string, string, string), Edge> _edges = [];
        private readonly HashSet<(string, string)> _leads = [];
        private readonly Dictionary<string, string> _holders = [];

        /// <summary>By the place, however it is written: one place is one listener. A file can name thousands of them on one port.</summary>
        private readonly Dictionary<(string Proto, int Port, string Place), (string Address, string Id)> _at = [];

        /// <summary>Those on all addresses. They answer for a place that has none of its own.</summary>
        private readonly Dictionary<(string Proto, int Port), List<(string Address, string Id)>> _onAll = [];

        /// <summary>Listeners that ss showed. The others are doors that Docker or the cluster opens by firewall rules.</summary>
        public HashSet<string> FromSs { get; } = [];

        /// <summary>Whether ss answered. Without it nobody can say that nothing listens.</summary>
        public bool ListenersSeen { get; set; }

        /// <summary>Whether Docker and the cluster, where there are any, told us every port they open.</summary>
        public bool OthersSeen { get; init; }

        public List<(KService Service, List<string> Workloads)> Services { get; } = [];
        public List<(IPAddress Address, string Id)> ContainerAddresses { get; } = [];

        /// <summary>Containers that run a web server or proxy which is not nginx.</summary>
        public HashSet<string> OtherWebServers { get; } = [];

        /// <summary>Where each site is served, as far as something listens there.</summary>
        public List<(string Site, ListenLine Line, Observation Seen)> SiteLines { get; } = [];

        /// <summary>Where each site passes on to, and the listeners we found there.</summary>
        public List<Target> Targets { get; } = [];

        /// <summary>The addresses of VPN interfaces. Docker and the web server's files name an address and no interface.</summary>
        public Dictionary<IPAddress, string> OnVpn { get; } = [];

        /// <summary>The listeners that a listen line of the web server's files leads to.</summary>
        public HashSet<string> NamedByFiles { get; } = [];

        public IReadOnlyList<Node> Nodes => [.. _nodes.Values];
        public IReadOnlyList<Edge> Edges => [.. _edges.Values];
        public Node this[string id] => _nodes[id];

        public string Node(
            string kind,
            string name,
            Reached? own = null,
            string? key = null,
            string? app = null,
            bool done = false
        )
        {
            var id = $"{kind}:{key ?? name}";
            _nodes.TryAdd(
                id,
                new Node(id, kind, name, own?.Zone)
                {
                    RestsOn = own?.RestsOn,
                    App = app,
                    Done = done,
                }
            );
            return id;
        }

        public string VpnOf(string address) =>
            Zones.Place(address) is { } place ? OnVpn.GetValueOrDefault(place, "") : "";

        public string Listener(string proto, string address, int port, Observation seen) =>
            Listener(proto, address, port, seen, Zones.Of(address, VpnOf(address)), VpnOf(address));

        /// <summary>
        /// ss goes first, and it knows the interface. The others are kept beside it, and of two answers the wider one counts.
        /// That Docker does not know the interface of one address is no other answer.
        /// </summary>
        public string Listener(string proto, string address, int port, Observation seen, Reached own, string iface = "")
        {
            // One place can be written in two ways, and is one listener.
            var place = (proto, port, Zones.Place(address)?.ToString() ?? address);
            var id = _at.GetValueOrDefault(place).Id;
            var fresh = new Node(id ?? $"listener:{proto}/{address}/{port}", "listener", At(address, port), own.Zone)
            {
                RestsOn = own.RestsOn,
                Iface = iface == "" ? null : iface,
                SeenBy = [seen.Probe],
            };
            if (id is null)
            {
                _at[place] = (address, id = fresh.Id);
                if (Zones.IsEverywhere(address))
                {
                    if (!_onAll.TryGetValue((proto, port), out var onAll))
                    {
                        _onAll[(proto, port)] = onAll = [];
                    }

                    onAll.Add((address, id));
                }
            }
            else
            {
                var known = _nodes[id];
                var by = Also(known.SeenBy, [seen.Probe]);
                var other = known.SeenBy![0] == seen.Probe || Zones.IsEverywhere(address);
                fresh =
                    other && WaysIn.Width(own.Zone) < WaysIn.Width(known.Zone!.Value)
                        ? fresh with
                        {
                            Name = known.Name,
                            SeenBy = by,
                        }
                        : known with
                        {
                            SeenBy = by,
                        };
            }
            _nodes[id] = fresh;
            return id;
        }

        /// <summary>A name can be served in more than one place. The widest counts, and of a VPN and another private address the other one: more can lead there.</summary>
        public string Site(
            string name,
            Reached own,
            IReadOnlyList<string> doors,
            Observation seen,
            params IReadOnlyList<string> containerDoors
        )
        {
            var id = "site:" + name;
            var fresh = new Node(id, "site", name, own.Zone)
            {
                RestsOn = own.RestsOn,
                SeenBy = [seen.Probe],
                Doors = doors.Count == 0 ? null : doors,
            };
            if (_nodes.TryGetValue(id, out var known))
            {
                static int Width(Node n) =>
                    n.RestsOn == RestsOn.NothingListens ? int.MaxValue : WaysIn.Width(n.Zone!.Value);
                var by = Also(known.SeenBy, fresh.SeenBy!);
                fresh =
                    Width(fresh) < Width(known) ? fresh with { SeenBy = by }
                    : Width(fresh) == Width(known) && known.Doors is not null
                        ? known with
                        {
                            SeenBy = by,
                            Doors = Also(known.Doors, doors),
                            RestsOn = known.RestsOn == RestsOn.VpnInterface ? fresh.RestsOn : known.RestsOn,
                        }
                    : known with { SeenBy = by };
            }
            _nodes[id] = fresh with { ContainerDoors = Also(known?.ContainerDoors, containerDoors) };
            return id;
        }

        private static IReadOnlyList<string> Also(IReadOnlyList<string>? known, IReadOnlyList<string> more) =>
            [.. (known ?? []).Union(more)];

        public void LeadsToSocket(string site, string file) =>
            _nodes[site] = _nodes[site] with { Sockets = Also(_nodes[site].Sockets, [file]) };

        public void Edge(string from, string kind, string to, Observation seen)
        {
            _edges.TryAdd((from, kind, to), new Edge(from, to, kind, seen.Probe, seen.SeenAt));
            _leads.Add((from, kind));
            if (kind == "held_by")
            {
                _holders.TryAdd(from, _nodes[to].Name);
            }
        }

        public bool Has(string from, string kind) => _leads.Contains((from, kind));

        public string? HolderOf(string listener) => _holders.GetValueOrDefault(listener);

        /// <summary>
        /// The listeners a caller of this place gets: the exact one, else one on all addresses. The second only for a place
        /// that is surely on this server.
        /// </summary>
        public IEnumerable<string> Answering(string proto, IPAddress place, int port, bool sameServer = false)
        {
            return _at.TryGetValue((proto, port, place.ToString()), out var exact) && !Zones.IsEverywhere(exact.Address)
                    ? [exact.Id]
                : sameServer || IPAddress.IsLoopback(place) ? OnAll(proto, port, place.ToString().Contains(':')).Take(1)
                : [];
        }

        /// <summary>Those on all addresses, first the ones of this family. Of the same the widest first: one can be bound to an interface.</summary>
        public IEnumerable<string> OnAll(string proto, int port, bool ipv6) =>
            _onAll
                .GetValueOrDefault((proto, port), [])
                .OrderBy(l =>
                    l.Address == "*" ? 1
                    : l.Address == "::" == ipv6 ? 0
                    : 2
                )
                .ThenBy(l => WaysIn.Width(_nodes[l.Id].Zone!.Value))
                .Select(l => l.Id);
    }

    /// <summary>One place where a site is served. Without an address and a file: a line we did not understand.</summary>
    /// <param name="Protos">A line for HTTP/3 opens UDP and does not say so here. So without "udp" it can be both.</param>
    private sealed record ListenLine(string? Address, int Port, string? File, string[] Protos)
    {
        public bool IsUnclear => Address is null && File is null;
    }

    private sealed record Target(
        string Site,
        string? File,
        string Proto,
        IPAddress[] Places,
        int Port,
        string[] Listeners
    );

    private static string At(string address, int port) =>
        address.Contains(':') ? $"[{address}]:{port}" : $"{address}:{port}";

    private static void AddListeners(Draft map, Observation seen, Listeners listeners)
    {
        map.ListenersSeen = seen.Gaps.Count == 0;
        foreach (var (iface, addresses) in listeners.Interfaces.Where(i => Zones.IsOfVpn(i.Key)))
        {
            foreach (var place in addresses.Select(Zones.Place).OfType<IPAddress>())
            {
                map.OnVpn.TryAdd(place, iface);
            }
        }

        foreach (var l in listeners.Items)
        {
            var id = map.Listener(
                l.Proto,
                l.Addr,
                l.Port,
                seen,
                Zones.Of(l.Addr, l.Iface, listeners.AddressesOf(l.Iface)),
                l.Iface
            );
            map.FromSs.Add(id);
            if (l.Process != "")
            {
                map.Edge(id, "held_by", map.Node("process", l.Process), seen);
            }
        }
    }

    private static void AddDocker(Draft map, Observation seen, DockerState docker)
    {
        foreach (var c in docker.Containers)
        {
            var id = map.Node("container", c.Name, Own(c), app: c.App);
            if (c.State is "running" or "restarting" && Proxies.IsAnother(Proxies.OfImage(c.Image)))
            {
                map.OtherWebServers.Add(id);
            }

            foreach (var p in c.Published)
            {
                map.Edge(
                    map.Listener(p.Proto, p.HostIp == "" ? "*" : p.HostIp, p.HostPort, seen),
                    "published_by",
                    id,
                    seen
                );
            }

            foreach (var address in c.Networks.SelectMany(n => n.Addresses))
            {
                if (Zones.Place(address) is { } ip)
                {
                    map.ContainerAddresses.Add((ip, id));
                }
            }
        }
    }

    /// <summary>What a container is by itself, without the ports that lead to it. No port in Docker's answer can mean several things.</summary>
    private static Reached Own(Container c) =>
        c switch
        {
            { State: not ("running" or "paused") } => new(Zone.Unknown, RestsOn.NotRunning),
            { NetworkMode: "host" } => new(Zone.Unknown, RestsOn.ServerNetwork),
            { NetworkMode: "none" } => new(Zone.ContainersOnly, RestsOn.NoNetwork),
            _ when c.Networks.Any(n => n.Name == "ingress") => new(Zone.Unknown, RestsOn.SwarmNetwork),
            _ when c.NetworkMode.StartsWith("container:", StringComparison.Ordinal) => new(
                Zone.Unknown,
                RestsOn.OtherContainersNetwork
            ),
            _ => new(Zone.ContainersOnly, RestsOn.NoOpenPort),
        };

    internal static string Key(Workload w) => $"{w.Namespace}/{w.Kind}/{w.Name}";

    internal static bool Selects(KService s, Workload w) =>
        w.Namespace == s.Namespace
        && s.Selector.Count > 0
        && (w.OtherLabels ?? [])
            .Prepend(w.Labels)
            .Any(labels => s.Selector.All(l => labels.GetValueOrDefault(l.Key) == l.Value));

    private static void AddKube(Draft map, Observation seen, KubeState kube)
    {
        var half = kube.Denied.Contains("services") || kube.Denied.Contains("ingresses");
        // The network first: a cluster does not always say what runs, and this one could hold any port of the server.
        Reached Own(Workload w) =>
            w.HostNetwork ? new(Zone.Unknown, RestsOn.ServerNetwork)
            : !w.Containers.Any(c => c.Runs) ? new(Zone.Unknown, RestsOn.NotRunning)
            : half ? new(Zone.Unknown, RestsOn.ClusterNotSeen)
            : kube.Services.Any(s => s.HasOutsideAddress && Selects(s, w)) ? new(Zone.Unknown, RestsOn.OutsideAddress)
            : new(Zone.ContainersOnly, RestsOn.NoOpenPort);
        foreach (var w in kube.Workloads)
        {
            var id = map.Node("workload", $"{w.Namespace}/{w.Name}", Own(w), Key(w), done: w.Done);
            foreach (var port in w.Containers.SelectMany(c => c.HostPorts).Distinct())
            {
                map.Edge(
                    map.Listener(port.Proto, port.Ip == "" ? "0.0.0.0" : port.Ip, port.Port, seen),
                    "published_by",
                    id,
                    seen
                );
            }
        }
        foreach (var s in kube.Services)
        {
            var behind = kube.Workloads.Where(w => Selects(s, w)).Select(w => "workload:" + Key(w)).ToList();
            map.Services.Add((s, behind));
            if (s.HasOutsideAddress && behind.Count == 0)
            {
                map.Node("service", $"{s.Namespace}/{s.Name}", new(Zone.Unknown, RestsOn.OutsideAddress));
            }

            foreach (var port in s.NodePorts)
            {
                // The cluster opens it also when we find nothing behind it.
                var door = map.Listener(port.Proto, "0.0.0.0", port.Port, seen);
                foreach (var w in behind)
                {
                    map.Edge(door, "published_by", w, seen);
                }
            }
        }
        foreach (var ingress in kube.Ingresses)
        {
            foreach (
                var host in ingress.AnyHost
                    ? ingress.Hosts.Append($"without a name in the ingress {ingress.Namespace}/{ingress.Name}")
                    : ingress.Hosts
            )
            {
                var site = map.Site(host, new(Zone.Unknown, RestsOn.Ingress), [], seen);
                foreach (var (service, behind) in map.Services)
                {
                    if (service.Namespace == ingress.Namespace && ingress.Backends.Contains(service.Name))
                    {
                        foreach (var w in behind)
                        {
                            map.Edge(site, "routes_to", w, seen);
                        }
                    }
                }
            }
        }
    }

    private static void AddBasics(Draft map, Observation seen, Basics basics)
    {
        foreach (var (group, members) in basics.RootEquivalent)
        {
            foreach (var member in members)
            {
                map.Edge(map.Node("account", member), "member_of", map.Node("group", group), seen);
            }
        }

        foreach (var f in basics.SecretLikeFiles)
        {
            var file = map.Node("credential_file", f.Path);
            if (f.Owner != "" && f.Mode.HasFlag(UnixFileMode.UserRead))
            {
                map.Edge(map.Node("account", f.Owner), "can_read", file, seen);
            }

            if (f.OpenToGroup)
            {
                map.Edge(map.Node("group", f.Group), "can_read", file, seen);
            }

            if (f.OpenToEveryone)
            {
                map.Edge(map.Node("account", "everyone"), "can_read", file, seen);
            }
        }
    }

    private static void AddWeb(Draft map, Observation seen, WebState web)
    {
        if (web.WorkerUser != "" && web.Sites.Count > 0)
        {
            map.Edge(map.Node("process", "nginx"), "runs_as", map.Node("account", web.WorkerUser), seen);
        }

        var holders = map.Edges.Where(e => e.Kind is "held_by" or "published_by").ToLookup(e => e.From, e => map[e.To]);
        foreach (var site in web.Sites)
        {
            // Without a listen line nginx takes port 80 on all addresses.
            var lines = (site.Listen.Count == 0 ? ["80"] : site.Listen).SelectMany(Lines).ToList();
            map.NamedByFiles.UnionWith(lines.SelectMany(l => Holding(map, l)));
            // Without root ss does not name the web server. Its own files say where it listens.
            foreach (var l in lines.SelectMany(line => Holding(map, line with { Protos = line.Protos[..1] })))
            {
                if (!map.Has(l, "held_by") && !map.Has(l, "published_by"))
                {
                    map.Edge(l, "held_by", map.Node("process", "nginx"), seen);
                }
            }
            // The files say what the web server would do. Whether it runs, the listeners say. A socket file is not among them.
            var open = lines
                .Where(l =>
                    !map.ListenersSeen
                    || l.Address is null
                    || Holding(map, l).Any() && !IsHeldByAnother(map, holders, l)
                )
                .ToList();
            var doors = open.Select(l => Served(map, l)).ToList();
            var own =
                doors.Count == 0
                    ? new(Zone.Unknown, RestsOn.NothingListens)
                    : doors
                        .OrderBy(d => WaysIn.Width(d.Own.Zone))
                        .ThenBy(d => d.Own.RestsOn == RestsOn.VpnInterface)
                        .First()
                        .Own;
            string[] rests =
            [
                .. doors
                    .Where(d =>
                        d.At != ""
                        && d.Own.Zone == own.Zone
                        && (d.Own.RestsOn == RestsOn.SocketFile) == (own.RestsOn == RestsOn.SocketFile)
                    )
                    .Select(d => d.At)
                    .Distinct(),
            ];
            string[] inside = [.. doors.Where(d => d.Own.Zone == Zone.ContainersOnly).Select(d => d.At).Distinct()];
            var ids = site
                .ServerNames.Where(n => n is not ("" or "_"))
                .DefaultIfEmpty($"without a name in {Path.GetFileName(site.File)}")
                .Select(name => map.Site(name, own, rests, seen, inside))
                .ToList();
            string[] protos = [.. lines.Select(l => l.Protos[0]).Distinct()];
            foreach (var id in ids)
            {
                map.SiteLines.AddRange(open.Where(l => !l.IsUnclear).Select(l => (id, l, seen)));
                foreach (var upstream in site.Upstreams)
                {
                    foreach (var proto in protos)
                    {
                        Lead(map, seen, id, upstream, proto);
                    }
                }
            }
        }
    }

    private static void Lead(Draft map, Observation seen, string site, string upstream, string proto)
    {
        if (upstream.StartsWith("unix:", StringComparison.Ordinal))
        {
            map.Targets.Add(new(site, SocketFile(upstream) ?? upstream, proto, [], 0, []));
            return;
        }

        if (HostAndPort(upstream) is not var (host, port))
        {
            return;
        }

        var places = PlacesOf(host);
        if (places.Length == 0)
        {
            map.Edge(
                site,
                "fronted_by",
                map.Listener(proto, host, port, seen, new Reached(Zone.Unknown, RestsOn.NotLookedUp)),
                seen
            );
            return;
        }

        var inCluster = map
            .Services.Where(s => places.Contains(Zones.Place(s.Service.ClusterIp)))
            .SelectMany(s =>
                s.Workloads.DefaultIfEmpty(null)
                    .Select(w =>
                        w
                        ?? map.Node(
                            "service",
                            $"{s.Service.Namespace}/{s.Service.Name}",
                            new(Zone.Unknown, RestsOn.NoPods)
                        )
                    )
            )
            .ToList();
        var containers = map.ContainerAddresses.Where(c => places.Contains(c.Address)).Select(c => c.Id).ToList();
        foreach (var id in inCluster.Concat(containers))
        {
            map.Edge(site, "routes_to", id, seen);
        }

        if (inCluster.Count + containers.Count > 0)
        {
            return;
        }

        string[] there = [.. places.SelectMany(p => map.Answering(proto, p, port)).Distinct()];
        foreach (var l in there.DefaultIfEmpty(null))
        {
            map.Edge(
                site,
                "fronted_by",
                l ?? map.Listener(proto, places[0].ToString(), port, seen, NobodyThere(map, places[0])),
                seen
            );
        }

        map.Targets.Add(new(site, null, proto, places, port, there));
    }

    private static (string Host, int Port)? HostAndPort(string upstream) =>
        upstream.LastIndexOf(':') is >= 0 and var colon && int.TryParse(upstream.AsSpan(colon + 1), out var port)
            ? (upstream[..colon].Trim('[', ']'), port)
            : null;

    /// <summary>
    /// Where <see cref="LinkSites"/> looks for those that lead to this listen line. One on all addresses is open by itself.
    /// </summary>
    internal static IEnumerable<string> ServedAt(string listen) =>
        Lines(listen)
            .Where(l => !l.IsUnclear && (l.File is not null || !Zones.IsEverywhere(l.Address!)))
            .Select(l => l.File ?? $"{Zones.Place(l.Address!)} {l.Port}");

    /// <summary>The same for a target of a site.</summary>
    internal static IEnumerable<string> AskedAt(string upstream) =>
        upstream.StartsWith("unix:", StringComparison.Ordinal) ? [SocketFile(upstream) ?? upstream]
        : HostAndPort(upstream) is var (host, port) ? PlacesOf(host).Select(place => $"{place} {port}")
        : [];

    /// <summary>
    /// The places a target can mean. "localhost" is both families, and whoever calls "all addresses" gets this server.
    /// Another name has none: we do not look it up.
    /// </summary>
    private static IPAddress[] PlacesOf(string host) =>
        host == "localhost" ? [IPAddress.Loopback, IPAddress.IPv6Loopback]
        : Zones.Place(host) is not { } place ? []
        : place.Equals(IPAddress.Any) ? [IPAddress.Loopback]
        : place.Equals(IPAddress.IPv6Any) ? [IPAddress.IPv6Loopback]
        : [place];

    /// <summary>A target no probe showed us a listener for. It is no door of this server, unless somebody could not tell us.</summary>
    private static Reached NobodyThere(Draft map, IPAddress place) =>
        !IPAddress.IsLoopback(place) ? new(Zone.Unknown, RestsOn.NotSeenHere)
        : map.ListenersSeen && map.OthersSeen ? new(Zone.Unknown, RestsOn.NothingListens)
        : new(Zone.ThisServer, RestsOn.LoopbackAddress);

    /// <summary>
    /// A site can pass on to another site of this web server. Which of them answers depends on the name that is asked for, so
    /// all that are served there count.
    /// </summary>
    private static void LinkSites(Draft map)
    {
        var byPlace = map
            .Targets.SelectMany(t => t.Places.Select(place => (Place: place, Target: t)))
            .ToLookup(t => (t.Target.Proto, t.Place, t.Target.Port), t => t.Target);
        var byFile = map.Targets.Where(t => t.File is not null).ToLookup(t => t.File!);
        var answered = map.SiteLines.Select(l => l.Line.File).OfType<string>().ToHashSet();
        foreach (var file in byFile.Where(f => !answered.Contains(f.Key)))
        {
            foreach (var target in file)
            {
                map.LeadsToSocket(target.Site, file.Key["unix:".Length..]);
            }
        }

        foreach (var (site, line, seen) in map.SiteLines)
        {
            if (line.File is not null)
            {
                foreach (var target in byFile[line.File].Where(t => t.Site != site))
                {
                    map.Edge(target.Site, "routes_to", site, seen);
                }

                continue;
            }
            // One on all addresses is open by itself.
            if (Zones.IsEverywhere(line.Address!))
            {
                continue;
            }

            var own = Zones.Place(line.Address!)!;
            foreach (var target in line.Protos.SelectMany(p => byPlace[(p, own, line.Port)]))
            {
                // Over the listener, so that many sites on one port are not each joined with each.
                var over = target.Listeners.Where(l => own.Equals(Zones.Place(Zones.AddressOf(map[l].Name)))).ToList();
                foreach (var l in over)
                {
                    map.Edge(l, "serves", site, seen);
                }
                // nginx opens only the wider of "all addresses" and one of them. That listener is not where this site is.
                if (over.Count == 0 && target.Site != site)
                {
                    map.Edge(target.Site, "routes_to", site, seen);
                }
            }
        }
    }

    /// <summary>/var/run is another name for /run. null: it names no file, or one that depends on where nginx was started.</summary>
    private static string? SocketFile(string text)
    {
        var path = text["unix:".Length..];
        if (!path.StartsWith('/') || path.Contains('\0'))
        {
            return null;
        }

        path = Path.GetFullPath(path);
        return "unix:" + (path.StartsWith("/var/run/", StringComparison.Ordinal) ? path["/var".Length..] : path);
    }

    /// <summary>The listeners ss showed for a listen line of the web server.</summary>
    private static IEnumerable<string> Holding(Draft map, ListenLine line) =>
        line.Address is not { } address
            ? []
            : line
                .Protos.SelectMany(p =>
                    Zones.IsEverywhere(address)
                        ? map.OnAll(p, line.Port, address == "::").Take(1)
                        : map.Answering(p, Zones.Place(address)!, line.Port, sameServer: true)
                )
                .Where(map.FromSs.Contains);

    /// <summary>
    /// The files of nginx stay when somebody moves to Caddy. So when we know everybody who holds the port of a line, under
    /// IPv4 and IPv6, and each is another web server, the line is an old one.
    /// </summary>
    private static bool IsHeldByAnother(Draft map, ILookup<string, Node> holders, ListenLine line) =>
        line
            .Protos.SelectMany(p => map.OnAll(p, line.Port, ipv6: false))
            .Concat(Holding(map, line))
            .Where(map.FromSs.Contains)
            .All(l =>
                // "docker-proxy" is only the helper of Docker.
                holders[l].Where(h => h.Id != "process:docker-proxy").ToList()
                    is { Count: > 0 } by
                && by.All(h =>
                    h.Kind == "process"
                        ? Proxies.IsAnother(Proxies.OfProgram(h.Name))
                        : map.OtherWebServers.Contains(h.Id)
                )
            );

    /// <summary>From where a listen line can be reached. For "all addresses" ss knows better than the file which family that is.</summary>
    private static (Reached Own, string At) Served(Draft map, ListenLine line)
    {
        if (line.File is not null)
        {
            return (new(Zone.ThisServer, RestsOn.SocketFile), line.File);
        }

        if (line.Address is not { } address)
        {
            return (new(Zone.Unknown, RestsOn.ListenNotRead), "");
        }

        var holding = Holding(map, line).Select(id => map[id]).FirstOrDefault();
        return
            holding is not null
            && (Zones.IsEverywhere(address) || Zones.Place(address)!.Equals(Zones.Place(Zones.AddressOf(holding.Name))))
            ? (new(holding.Zone!.Value, holding.RestsOn!.Value), holding.Name)
            : (Zones.Of(address, map.VpnOf(address)), At(address, line.Port));
    }

    /// <summary>
    /// Listen is "443 ssl", "127.0.0.1:81", "[::]:443", "*:80", "53 udp" or "unix:...". For nginx a star is IPv4 only, and
    /// "localhost" can be two addresses. A range of ports and any other name we do not understand.
    /// </summary>
    private static IEnumerable<ListenLine> Lines(string listen)
    {
        string[] both = ["tcp", "udp"];
        if (listen.Split(' ') is not [var text, .. var options])
        {
            return [];
        }

        var protos = options.Contains("udp") ? ["udp"] : both;
        if (text.StartsWith("unix:", StringComparison.Ordinal))
        {
            return [new(null, 0, SocketFile(text), protos)];
        }

        if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var only))
        {
            return [new("0.0.0.0", only, null, protos)];
        }

        var colon = text.LastIndexOf(':');
        var (address, port) =
            colon > text.LastIndexOf(']')
            && int.TryParse(text.AsSpan(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var named)
                ? (text[..colon].Trim('[', ']'), named)
                : (text.Trim('[', ']'), 80);
        return address switch
        {
            "*" => [new("0.0.0.0", port, null, protos)],
            "localhost" => [new("127.0.0.1", port, null, protos), new("::1", port, null, protos)],
            _ when Zones.Place(address) is { } place && (address.Contains('.') || address.Contains(':')) =>
            [
                new(place.ToString(), port, null, protos),
            ],
            _ => [new(null, 0, null, protos)],
        };
    }
}
