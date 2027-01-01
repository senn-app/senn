namespace Checkup.Reach;

/// <param name="Node">Its RestsOn says why it can be reached from where it can.</param>
/// <param name="Next">What leads on to the next step, and who saw that. null on the last one.</param>
public sealed record Step(Node Node, Edge? Next);

/// <summary>The widest way to something. Path begins outside and ends at what was asked about.</summary>
/// <param name="Seen">
/// From where it can be reached by what we saw. Of a row that joins several ports this is the group of that way, and not
/// always the one of the row: that is where the widest of its ports is.
/// </param>
/// <param name="AtMost">
/// It is not open to more than this, also when what we did not read passes it on. The same as Seen when nothing like that
/// gets to it, and when we could not tell where it is.
/// </param>
public sealed record Way(Zone Seen, Zone AtMost, IReadOnlyList<Step> Path)
{
    /// <summary>What we did not read and what gets to it, also when that makes it no wider.</summary>
    public IReadOnlyList<Unread> Unread { get; init; } = [];

    /// <summary>Containers get to it over an address on their network. When this server gets to it too, Seen is this_server and does not say so.</summary>
    public bool FromContainers { get; init; }
}

/// <summary>From where something can be reached, over everything the map joins. Whoever wants to know it asks here.</summary>
public sealed class WaysIn
{
    /// <summary>A proxy in a container and what a tunnel passes on are not in it: nobody told us where those lead.</summary>
    private static readonly string[] LeadsIn = ["fronted_by", "serves", "routes_to", "published_by", "held_by"];

    private readonly Dictionary<string, Node> _nodes;
    private readonly ILookup<string, Edge> _into;
    private readonly IReadOnlyList<Unread> _unread;

    /// <summary>For many questions about one map: the edges are put in order once.</summary>
    public WaysIn(ReachMap map)
    {
        // One id twice is possible in a file from somewhere else. The wider one counts.
        _nodes = map.Nodes.GroupBy(n => n.Id).ToDictionary(g => g.Key, g => g.MinBy(n => Width(Own(n)))!);
        _into = map
            .Edges.Where(e => LeadsIn.Contains(e.Kind))
            .OrderBy(e => e.From, StringComparer.Ordinal)
            .ToLookup(e => e.To);
        // A map from before there was a format does not say what was not read.
        _unread = map.Format is null ? [new(UnreadPart.Listeners, 1, [])] : [.. map.Unread.Where(u => IsOpen(u.From))];
    }

    /// <summary>One question about a map.</summary>
    public static Way Of(ReachMap map, string nodeId) => new WaysIn(map).Of(nodeId);

    /// <summary>Of the widest ways the shortest.</summary>
    public Way Of(string nodeId) => Every(nodeId).First();

    /// <summary>All of the widest ways, one for each place where somebody comes in. The shortest first.</summary>
    internal IEnumerable<Way> Every(string nodeId)
    {
        if (!_nodes.TryGetValue(nodeId, out var asked))
        {
            yield return new(Zone.Unknown, Zone.Unknown, []);
            yield break;
        }

        var next = new Dictionary<string, Edge?> { [nodeId] = null };
        var order = new List<Node> { asked };
        for (var i = 0; i < order.Count && !IsNoDoor(asked); i++)
        {
            foreach (var e in _into[order[i].Id])
            {
                if (_nodes.TryGetValue(e.From, out var before) && !IsNoDoor(before) && next.TryAdd(before.Id, e))
                {
                    order.Add(before);
                }
            }
        }

        // A program has no address of its own. It is where its ports are.
        var doors = order.Where(HasZone).DefaultIfEmpty(asked).ToList();
        var seen = doors.Select(Own).MinBy(Width);
        // Who gets to something before it on any way gets to it too. To a container without a network nobody gets.
        var near = order.Any(n => HasZone(n) && n.Zone != Zone.ThisServer);
        var alone = order.All(n => n.RestsOn == RestsOn.NoNetwork);
        var unread = _unread
            .Where(u =>
                !alone
                && u.Reaches switch
                {
                    Reaches.NotLoopback => near,
                    Reaches.PrivateAddresses => order.Any(IsOnPrivateIPv4),
                    _ => true,
                }
            )
            .ToList();
        var atMost = unread.Where(u => Widens(u, seen)).Select(From).Append(seen).MinBy(Width);
        // A proxy that passes something on to itself is no news. Whoever gets to it by that way gets to it already.
        IReadOnlyList<Unread> others = [.. unread.Select(u => u.Without([nodeId])).OfType<Unread>()];
        var fromContainers = order.Any(n =>
            n.Kind is "listener" or "site" && (n.Zone == Zone.ContainersOnly || n.ContainerDoors.Count > 0)
        );
        foreach (var from in doors.Where(n => Own(n) == seen))
        {
            var path = new List<Step>();
            for (var at = from; ; at = _nodes[next[at.Id]!.To])
            {
                path.Add(new(at, next[at.Id]));
                if (at.Id == nodeId)
                {
                    break;
                }
            }

            yield return new(seen, atMost, path) { Unread = others, FromContainers = fromContainers };
        }
    }

    /// <summary>In the private network because of an IPv4 address. A router can lead there from outside. To a VPN it does not.</summary>
    private static bool IsOnPrivateIPv4(Node n) =>
        Own(n) == Zone.PrivateNetwork
        && n.RestsOn != RestsOn.VpnInterface
        && (n.Kind == "listener" ? [n.Name] : n.Doors ?? []) is var doors
        && (doors.Count == 0 || doors.Any(d => Zones.IsIPv4(Zones.AddressOf(d))));

    /// <summary>Not known is what we could not tell. That stays, whoever else may pass it on.</summary>
    internal static bool Widens(Unread u, Zone seen) => seen != Zone.Unknown && Width(From(u)) < Width(seen);

    /// <summary>One of which we do not know who gets to it can be open to anywhere.</summary>
    private static Zone From(Unread u) => u.From == Zone.Unknown ? Zone.Anywhere : u.From;

    /// <summary>For an order of findings: from anywhere or not known, then the private network, then everything inside the server.</summary>
    public static int Order(Zone zone) =>
        zone switch
        {
            Zone.Anywhere or Zone.Unknown => 0,
            Zone.PrivateNetwork => 1,
            _ => 2,
        };

    /// <summary>The widest first. What we do not know may be open to anywhere, so only what we know to be open is before it.</summary>
    internal static int Width(Zone zone) =>
        zone switch
        {
            Zone.Anywhere => 0,
            Zone.Unknown => 1,
            Zone.PrivateNetwork => 2,
            Zone.ThisServer => 3,
            _ => 4,
        };

    /// <summary>Somebody outside the server gets there, or may.</summary>
    internal static bool IsOpen(Zone zone) => zone is Zone.Anywhere or Zone.Unknown or Zone.PrivateNetwork;

    internal static bool HasZone(Node n) => n.Kind is "listener" or "site" or "container" or "workload" or "service";

    /// <summary>A map from before the reasons does not say it of a container.</summary>
    private static Zone Own(Node n) => n.Zone ?? Zone.Unknown;

    internal static bool IsNoDoor(Node n) =>
        n.RestsOn is RestsOn.NothingListens or RestsOn.NotSeenHere or RestsOn.NotLookedUp or RestsOn.NoPods;

    /// <summary>A listener's id is "listener:proto/address/port".</summary>
    internal static (string Proto, int Port)? PortOf(Node n) =>
        n.Id.Split(':', 2) is ["listener", var key]
        && key.Split('/') is [var proto, _, var port]
        && int.TryParse(port, out var number)
            ? (proto, number)
            : null;

    /// <summary>Whether a finding about such a thing is about something that somebody can reach.</summary>
    public static bool CanBeReached(string resourceType) =>
        resourceType is "container" or "workload" or "app" or "listener";

    /// <summary>The nodes a finding is about: one for a container, a port or an app, and all of them for a project or a namespace.</summary>
    public static IReadOnlyList<string> NodesOf(ReachMap map, string resourceType, string subject) =>
        [.. new NodesBySubject(map).Of(resourceType, subject).Select(n => n.Id)];

    /// <summary>What findings about this node are called, the node itself first. What a rule adds to say which port or which part comes after a slash.</summary>
    public static IReadOnlyList<string> SubjectsOf(Node node) =>
        node.Kind switch
        {
            "container" => [$"docker/{node.Name}", $"docker-app/{node.App ?? node.Name}"],
            "workload" => [Key(node), $"kube-app/{Key(node).Split('/')[0]}"],
            // A port on every address is one finding, by one of the ways to write that. Two of them are one node here, and not one finding.
            "listener" when Key(node).Split('/') is [var proto, var address, var port] => Zones.IsEverywhere(address)
                ?
                [
                    .. new[] { Zones.InAnId(address), "0.0.0.0", "::ffff:0.0.0.0" }
                        .Distinct()
                        .Select(a => $"{proto}/{a}/{port}"),
                ]
                : [$"{proto}/{address}/{port}"],
            _ => [],
        };

    private static string Key(Node node) => node.Id[(node.Kind.Length + 1)..];
}

/// <summary>
/// The nodes of a map by what the findings about them are called. One finding can have thousands of ports, so nobody
/// goes through the whole map for each of them.
/// </summary>
internal sealed class NodesBySubject(ReachMap map)
{
    private readonly ILookup<string, Node> _nodes = map
        .Nodes.DistinctBy(n => n.Id)
        .SelectMany(n => WaysIn.SubjectsOf(n).Distinct().Select(s => (Subject: s, Node: n)))
        .ToLookup(n => n.Subject, n => n.Node);

    public IEnumerable<Node> Of(string resourceType, string subject) =>
        WaysIn.CanBeReached(resourceType) ? WithWhatItIsPartOf(subject).SelectMany(s => _nodes[s]).Distinct() : [];

    /// <summary>What a rule adds to say which port or which part comes after a slash: "docker/shop/tcp/5432" is about "docker/shop".</summary>
    private static IEnumerable<string> WithWhatItIsPartOf(string subject)
    {
        yield return subject;
        for (var at = subject.LastIndexOf('/'); at > 0; at = subject.LastIndexOf('/', at - 1))
        {
            yield return subject[..at];
        }
    }
}
