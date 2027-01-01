using System.Text.Json.Serialization;
using Checkup.Json;

namespace Checkup.Reach;

public enum Zone
{
    Anywhere,
    PrivateNetwork,
    ThisServer,
    ContainersOnly,
    Unknown,
}

/// <summary>Why a node has its zone. A fixed list: the note has one sentence for each.</summary>
public enum RestsOn
{
    // The steps of Zones.Of, in their order. The last step has two ends.
    LoopbackInterface,
    VpnInterface,
    ContainerInterface,
    EveryAddress,
    NotAnAddress,
    LoopbackAddress,
    PrivateAddress,
    PublicAddress,

    /// <summary>A program bound to one interface and to no address: as wide as the widest address of that one.</summary>
    OneInterface,

    /// <summary>The same, and nobody told us the addresses.</summary>
    InterfaceNotRead,

    /// <summary>A site on a socket file. Only programs on this server can open one.</summary>
    SocketFile,

    /// <summary>A site the cluster serves. We do not see on which address.</summary>
    Ingress,

    /// <summary>The web server's files name it, and nothing listens there, or another web server does. Nobody comes in this way.</summary>
    NothingListens,

    /// <summary>A target in the web server's files that we did not see on this server: it may be another machine.</summary>
    NotSeenHere,

    /// <summary>A target that is a name. We look up none, so we do not know where it leads.</summary>
    NotLookedUp,

    /// <summary>A site whose listen line we did not understand.</summary>
    ListenNotRead,

    /// <summary>A container or an app that no port of the server leads to.</summary>
    NoOpenPort,

    /// <summary>A container that Docker gives no network.</summary>
    NoNetwork,

    /// <summary>It uses the server's own network, so we cannot tell which ports are its own.</summary>
    ServerNetwork,

    /// <summary>It uses the network of another container, and that one's ports.</summary>
    OtherContainersNetwork,

    /// <summary>We did not see it running. Docker shows no ports then, also not for one that starts again and again.</summary>
    NotRunning,

    /// <summary>The cluster did not let us list its services or its ingresses.</summary>
    ClusterNotSeen,

    /// <summary>A service gives it an address outside the cluster, and no port of this server that we saw.</summary>
    OutsideAddress,

    /// <summary>It is in the network through which Docker Swarm opens ports, and Docker does not say which.</summary>
    SwarmNetwork,

    /// <summary>A service of the cluster that a site passes on to, and we found no pods for it.</summary>
    NoPods,
}

/// <summary>What we did not read, and what may pass on to a port or a container that looks closed.</summary>
public enum UnreadPart
{
    /// <summary>All files of the web server.</summary>
    WebServer,

    /// <summary>Some of its files, by their names.</summary>
    WebFiles,

    /// <summary>Targets in them that are made of variables, or no plain address.</summary>
    WebTargets,

    /// <summary>Targets that are names. We look up none.</summary>
    WebNames,

    /// <summary>Lines that say where it listens.</summary>
    WebListen,

    /// <summary>Another web server or proxy, by the name in Proxies.</summary>
    Proxy,

    /// <summary>What holds a port for web pages, open to others. We see its name and do not know it as a proxy. Names are the ids of nodes.</summary>
    WebPort,

    /// <summary>The same kind of port, and we could not see which program holds it. Names are ports.</summary>
    ProxyPort,

    /// <summary>A tunnel, by its name in Tunnels. Which ports it passes on, and to whom, we do not read.</summary>
    Tunnel,

    /// <summary>What listens on this server, or some of it.</summary>
    Listeners,

    /// <summary>What runs in Docker, or some of it.</summary>
    Docker,

    /// <summary>What runs in a cluster on this server. The name is the sign of it: a port, an interface, or "kubeconfig". Of
    /// one that answered, and did not let us list its services or its ingresses, the names are those.</summary>
    Cluster,

    /// <summary>A router or the provider, on a server without a public IPv4 address: it can lead one from outside to a private one.</summary>
    Router,
}

/// <summary>To what somebody gets who passes on. What we do not know can get to everything.</summary>
public enum Reaches
{
    Everything,

    /// <summary>All but what is on loopback or on a socket file. So it is in a container with a network of its own.</summary>
    NotLoopback,

    /// <summary>Only what is in the private network by its IPv4 address, and not by a VPN. So it is with a router before the server.</summary>
    PrivateAddresses,
}

/// <param name="From">The widest place from where somebody gets to it.</param>
public sealed record Unread(
    UnreadPart What,
    int Count,
    IReadOnlyList<string> Names,
    Zone From = Zone.Anywhere,
    Reaches Reaches = Reaches.Everything
)
{
    /// <summary>Of a proxy: each one, with the container or the app it runs in. null for the others, and in older maps.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ProxyAt>? By { get; init; }

    /// <summary>Whether one of these nodes is what may pass on.</summary>
    internal bool IsOneOf(IReadOnlyCollection<string> nodes) =>
        By?.Any(b => b.In is { } id && nodes.Contains(id)) == true
        || What == UnreadPart.WebPort && Names.Any(nodes.Contains);

    /// <summary>What is left for something that is itself one of those who may pass on. null: nothing.</summary>
    internal Unread? Without(IReadOnlyCollection<string> nodes)
    {
        if (!IsOneOf(nodes))
        {
            return this;
        }

        var by = By?.Where(b => b.In is not { } id || !nodes.Contains(id)).ToList();
        List<string> names = [.. Names.Where(n => by is null ? !nodes.Contains(n) : by.Any(b => b.Name == n))];
        return names.Count == 0 ? null : this with { Names = names, Count = names.Count, By = by };
    }
}

/// <param name="In">The id of a container or a workload. null: it runs on the server itself.</param>
public sealed record ProxyAt(
    string Name,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? In
);

/// <summary>
/// Kind: "listener" | "site" | "container" | "workload" | "service" | "process" | "account" | "group" | "credential_file".
/// Zone is what the node says about itself. Who comes in through something before it, WaysIn says.
/// </summary>
public sealed record Node(string Id, string Kind, string Name, Zone? Zone)
{
    /// <summary>null for what has no zone, and in maps from before there was a format.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), JsonConverter(typeof(KnownWordOrNull<RestsOn>))]
    public RestsOn? RestsOn { get; init; }

    /// <summary>From where it can be reached, over everything the map joins: what WaysIn says. null for what has no zone.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Zone? Seen { get; init; }

    /// <summary>The same with what we did not read: it is not open to more than this.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Zone? AtMost { get; init; }

    /// <summary>The network interface of a listener, when the system told us.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Iface { get; init; }

    /// <summary>The probes that saw a listener or a site. "web" alone: only the web server's files name it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? SeenBy { get; init; }

    /// <summary>Of a site: where it is served, as "address:port", and only what its zone rests on.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Doors { get; init; }

    /// <summary>
    /// Of a site: where it is served on a network between containers. Its zone and its doors do not say it when it is served on
    /// this server too. Only the note asks for it, and it is not in the file.
    /// </summary>
    [JsonIgnore]
    public IReadOnlyList<string> ContainerDoors { get; init; } = [];

    /// <summary>Of a site: the socket files it passes on to where no other site answers.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Sockets { get; init; }

    /// <summary>Of an app of the cluster: a job that did its work and ended. Only the note asks for it, and it is not in the file.</summary>
    [JsonIgnore]
    public bool Done { get; init; }

    /// <summary>Of a Docker container: its Compose project, or itself.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? App { get; init; }
}

/// <summary>Kind: "held_by" | "fronted_by" | "serves" | "published_by" | "routes_to" | "runs_as" | "member_of" | "can_read"</summary>
public sealed record Edge(string From, string To, string Kind, string Probe, DateTimeOffset SeenAt);

public sealed record ReachMap(IReadOnlyList<Node> Nodes, IReadOnlyList<Edge> Edges, IReadOnlyList<string> Caveats)
{
    /// <summary>null in a map from before there was a format. Such a map has no reasons.</summary>
    [JsonPropertyOrder(-1)]
    public string? Format { get; init; }

    /// <summary>The programs we saw that can pass a port on to somewhere else, by the names in Tunnels. Which port, we cannot see yet.</summary>
    public IReadOnlyList<string> Tunnels { get; init; } = [];

    /// <summary>Who may pass on to something, so that it is open to more than we saw. WaysIn says to what.</summary>
    public IReadOnlyList<Unread> Unread { get; init; } = [];

    /// <summary>
    /// For a map from a file, which an older version or a person may have written. What is missing or makes no sense counts
    /// as not known, of two nodes with one id the wider one stays, and an edge that leads to no node is dropped.
    /// </summary>
    internal ReachMap Mended()
    {
        Node Mend(Node n) =>
            n with
            {
                Name = n.Name ?? n.Id,
                Zone =
                    !WaysIn.HasZone(n) ? n.Zone
                    : n.Zone is null || Format is not null && n.RestsOn is null ? Reach.Zone.Unknown
                    : n.Zone,
            };
        var nodes = (Nodes ?? [])
            .Where(n => n is { Id: not null, Kind: not null } && (n.Kind != "listener" || WaysIn.PortOf(n) is not null))
            .Select(Mend)
            .GroupBy(n => n.Id)
            .ToDictionary(same => same.Key, same => same.MinBy(n => WaysIn.Width(n.Zone ?? Reach.Zone.Unknown))!);
        return this with
        {
            Nodes = [.. nodes.Values],
            Edges =
            [
                .. (Edges ?? []).Where(e =>
                    e is { From: not null, To: not null, Kind: not null }
                    && nodes.ContainsKey(e.From)
                    && nodes.ContainsKey(e.To)
                ),
            ],
            Caveats = [.. (Caveats ?? []).OfType<string>()],
            Tunnels = [.. (Tunnels ?? []).OfType<string>()],
            Unread =
            [
                .. (Unread ?? [])
                    .OfType<Unread>()
                    .Select(u =>
                        u with
                        {
                            Names = [.. (u.Names ?? []).OfType<string>()],
                            By = u.By is null ? null : [.. u.By.Where(b => b is { Name: not null })],
                        }
                    ),
            ],
        };
    }
}
