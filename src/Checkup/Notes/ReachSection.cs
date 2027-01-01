using Checkup.Json;
using Checkup.Probes;
using Checkup.Reach;

namespace Checkup.Notes;

/// <summary>"What can reach what": every way in we saw, by from where, and what we go by. Each sentence is one of the wording file.</summary>
internal static class ReachSection
{
    private const int MaxRows = 20,
        MaxNames = 250;

    /// <summary>What we do not know stands beside what is open: it may be.</summary>
    private static readonly Zone[] Order =
    [
        Zone.Anywhere,
        Zone.Unknown,
        Zone.PrivateNetwork,
        Zone.ContainersOnly,
        Zone.ThisServer,
    ];

    /// <param name="Hidden">Why it leads nowhere, when it is us who could not see it: "port" or "site".</param>
    internal sealed record Row(string Text, string Rests, string? Hidden = null)
    {
        /// <summary>"container" or "workload": it stands there by itself, and no port leads to it.</summary>
        public string? Alone { get; init; }

        /// <summary>It names an app of a cluster, or listens on a network of one. Other servers of that cluster may get to it.</summary>
        public bool OfCluster { get; init; }

        /// <summary>What we did not read and what may make it wider. The row itself is not in it.</summary>
        public IReadOnlyList<Unread> Unread { get; init; } = [];

        /// <summary>The ids of what the row stands for.</summary>
        public IReadOnlyList<string> Own { get; init; } = [];

        /// <summary>The nodes that are this row, by their ids. A port on several addresses has several.</summary>
        public IReadOnlyList<Node> Nodes { get; init; } = [];

        /// <summary>Of a port: the addresses it has, in words.</summary>
        public string? Where { get; init; }

        /// <summary>What we go by, sentence by sentence. A row whose text says it already has it here and not in Rests.</summary>
        public IReadOnlyList<string> Basis { get; init; } = [];
    }

    /// <param name="asRoot">Root made the visit, so "only root" is no reason for anything.</param>
    /// <param name="ss">What listens, as this visit saw it. null: it could not.</param>
    public static void Write(NoteRenderer.Lines note, ReachMap map, bool asRoot, Observation? ss)
    {
        var seesEveryProgram = SeesEveryProgram(ss);
        note.Section("section.reach");
        var all = new Rows(map);
        var groups = all.Groups;
        var first = true;
        void Part(string line)
        {
            if (!first)
            {
                note.Add("");
            }

            first = false;
            note.Add(line);
        }

        foreach (var kind in new[] { "port", "site" })
        {
            if (groups.SelectMany(g => g.Rows).Count(r => r.Hidden == kind) is > 0 and var hidden)
            {
                var who =
                    kind != "port" ? ""
                    : seesEveryProgram ? ".all_seen"
                    : asRoot ? ".root"
                    : "";
                Part(Wording.Say("reach.hidden." + kind + who, ("count", NoteRenderer.Number(hidden))));
            }
        }
        // Once, because it is about rows that are not there.
        if (Rows.Refused(map.Unread) is { Count: > 0 } refused)
        {
            Part(Wording.Say("unread.cluster.rows.part"));
            note.Add(
                Wording.Say("reach.rests", ("text", Wording.Say("rests.cluster_here.part", ("name", Join(refused)))))
            );
        }
        else if (map.Unread.FirstOrDefault(u => u.What == UnreadPart.Cluster)?.Names is [var sign, ..])
        {
            Part(Wording.Say("unread.cluster.rows"));
            note.Add(
                Wording.Say(
                    "reach.rests",
                    (
                        "text",
                        Wording.Say(
                            "rests.cluster_here."
                                + (
                                    sign == NotRead.Kubeconfig ? "kubeconfig"
                                    : sign.All(char.IsAsciiDigit) ? "port"
                                    : "interface"
                                ),
                            ("name", NoteRenderer.Clean(sign))
                        )
                    )
                )
            );
        }
        foreach (var (zone, rows, about, unread) in groups)
        {
            Part("**" + Heading(zone, unread, all) + "**");
            note.Add("");
            foreach (
                var paragraph in new List<string>[]
                {
                    about == "" ? [] : [about],
                    [
                        .. all.WhatWeDidNotRead(unread),
                        .. zone == Zone.ThisServer ? [Wording.Say(TunnelKey(unread, ss))] : (string[])[],
                    ],
                }.Where(p => p.Count > 0)
            )
            {
                foreach (var line in paragraph)
                {
                    note.Add(line);
                }

                note.Add("");
            }
            foreach (var same in AfterEachOther([.. rows.Take(MaxRows)]))
            {
                if (same is [var row])
                {
                    note.Add("- " + row.Text);
                    if (row.Rests != "")
                    {
                        note.Add("  " + Wording.Say("reach.rests", ("text", row.Rests)));
                    }

                    continue;
                }
                note.Add(
                    "- "
                        + Wording.Say(
                            "reach.rests.each",
                            ("count", NoteRenderer.Number(same.Count)),
                            ("text", same[0].Rests)
                        )
                );
                foreach (var one in same)
                {
                    note.Add("  - " + one.Text);
                }
            }
            if (rows.Count > MaxRows)
            {
                Part(Wording.Say("reach.more", ("count", NoteRenderer.Number(rows.Count - MaxRows))));
            }
        }
        if (groups.Count == 0)
        {
            Part(Wording.Say(NothingKey(map)));
        }

        // Not as a list: it would run on from the one of the last group.
        foreach (var ended in all.NotSeenRunning.GroupBy(n => n.Done).OrderBy(g => g.Key))
        {
            Part(
                Wording.Say(
                    ended.Key ? "reach.done" : "reach.not_running",
                    ("names", NoteRenderer.Joined([.. ended.Select(n => NoteRenderer.Clean(n.Name)).Distinct()]))
                )
            );
        }

        var firewallIsSaid = groups.Any(g => g.Zone is Zone.Anywhere or Zone.PrivateNetwork);
        foreach (var caveat in CaveatsBelow(map, firewallIsSaid))
        {
            Part(NoteRenderer.Escape(caveat));
        }
    }

    /// <summary>The heading above rows that all of these may pass on.</summary>
    internal static string Heading(Zone zone, List<Unread> unread, Rows all)
    {
        var key = "zone." + CheckupJson.ZoneText(zone);
        return unread.Count > 0 ? Wording.Say(key + ".unless", ("names", all.Who(unread))) : Wording.Say(key);
    }

    /// <summary>The doubt about a tunnel that nobody can see. Naming one does not answer the doubt about another.</summary>
    /// <param name="ss">What listens, as this visit saw it. null: it could not.</param>
    internal static string TunnelKey(List<Unread> unread, Observation? ss)
    {
        // Root in a container does not have that right. Root who has it and could not read a line or a name is not told
        // that it is missing. And a tunnel that listens on nothing can hide from everybody.
        var why =
            !SeesEveryProgram(ss) ? ""
            : ss is { Data: Listeners l } && l.Items.Any(i => i.Process == Listener.Unread) ? ".unread"
            : ss!.Gaps.Count > 0 ? ".partly"
            : ".root";
        return "zone.this_server.tunnel" + (unread.Any(u => u.What == UnreadPart.Tunnel) ? ".another" : "") + why;
    }

    internal const string NothingBlind = "reach.none.blind";

    /// <summary>What we say when there is no row. Nobody looked, or not everywhere: then that is no good news.</summary>
    internal static string NothingKey(ReachMap map) =>
        map.Unread.Any(u => u.What == UnreadPart.Listeners) ? NothingBlind
        : map.Unread.Any(u => u.What is UnreadPart.Docker or UnreadPart.Cluster or UnreadPart.WebServer)
            ? "reach.none.partly"
        : "reach.none";

    /// <summary>The caveats of the map that no other place of the note says.</summary>
    internal static IEnumerable<string> CaveatsBelow(ReachMap map, bool firewallIsSaid) =>
        map.Caveats.Where(c =>
            !(firewallIsSaid && c == ReachBuilder.Firewall)
            && !c.StartsWith(ReachBuilder.NoProgram, StringComparison.Ordinal) // said above the lists
            // and this in the next section
            && !c.EndsWith(ReachBuilder.PassedOn, StringComparison.Ordinal)
        );

    /// <summary>What listens, as this visit saw it. null: it could not.</summary>
    internal static Observation? WhatListens(IReadOnlyList<Observation> observations) =>
        observations.FirstOrDefault(o => o.Data is Listeners);

    /// <summary>No program that listens can hide from us. Root in a container does not have that.</summary>
    internal static bool SeesEveryProgram(Observation? ss) => ss?.Data is Listeners { SeesEveryProgram: true };

    /// <summary>Rows that follow each other and rest on the same are one part. One that rests on nothing we say stays by itself.</summary>
    private static List<List<Row>> AfterEachOther(List<Row> rows)
    {
        var parts = new List<List<Row>>();
        foreach (var row in rows)
        {
            if (row.Rests != "" && parts.Count > 0 && parts[^1][0].Rests == row.Rests)
            {
                parts[^1].Add(row);
            }
            else
            {
                parts.Add([row]);
            }
        }

        return parts;
    }

    internal sealed class Rows
    {
        private readonly ReachMap _map;
        private readonly Dictionary<string, Node> _nodes;
        private readonly Dictionary<string, Zone> _from;
        private readonly Dictionary<string, Zone> _row;
        private readonly ILookup<string, string> _to;
        private readonly ILookup<string, string> _before;
        private readonly HashSet<string> _fromSs;
        private readonly Dictionary<string, Node> _at = [];
        private readonly WaysIn _ways;
        private readonly Unread[] _order;
        private readonly Print _print;

        public Rows(ReachMap map, Print? print = null)
        {
            _print = print ?? Print.Note;
            _map = map;
            _order = [.. map.Unread];
            _nodes = map.Nodes.ToDictionary(n => n.Id);
            _ways = new WaysIn(map);
            foreach (var n in map.Nodes.Where(n => n.Kind == "listener"))
            {
                _at.TryAdd(n.Name, n);
            }

            _from = map
                .Nodes.Where(n => WaysIn.HasZone(n) && !WaysIn.IsNoDoor(n) && n.RestsOn != RestsOn.NotRunning)
                .ToDictionary(n => n.Id, n => GroupOf(_ways.Of(n.Id)));
            var leads = map
                .Edges.Where(e => e.Kind is "held_by" or "published_by" or "fronted_by" or "routes_to")
                .ToList();
            _to = leads.ToLookup(e => e.From, e => e.To);
            // A site on a port of the web server gets what the sites before that port pass on.
            var over = leads.ToLookup(e => e.To, e => e.From);
            _before = leads
                .Select(e => (e.From, e.To))
                .Concat(
                    map.Edges.Where(e => e.Kind == "serves")
                        .SelectMany(e => over[e.From].Where(id => id != e.To).Select(id => (From: id, e.To)))
                )
                .Where(e => _from.ContainsKey(e.From))
                .Distinct()
                .ToLookup(e => e.To, e => e.From);
            _fromSs =
            [
                .. map
                    .Nodes.Where(n => n.Kind == "listener" && n.SeenBy?.Contains("host.listeners") == true)
                    .Select(n => Zones.IsEverywhere(Zones.AddressOf(n.Name)) ? $"{Port(n).Port}" : n.Name),
            ];
            // One program on two addresses is one row, where the wider of them is.
            _row = new(_from);
            foreach (
                var same in map
                    .Nodes.Where(n => n.Kind == "listener" && _from.ContainsKey(n.Id))
                    .GroupBy(n => (Port: Port(n), To: To(n)))
                    .Where(g => g.Key.To != "")
            )
            {
                var widest = same.Select(n => _from[n.Id]).MinBy(Width);
                foreach (var n in same)
                {
                    _row[n.Id] = widest;
                }
            }
        }

        /// <summary>What containers get to as well is not only for this server.</summary>
        private static Zone GroupOf(Way way) =>
            way is { Seen: Zone.ThisServer, FromContainers: true } ? Zone.ContainersOnly : way.Seen;

        /// <summary>This server gets to everything in the group of the containers. So here its own group is the narrowest, and not that one.</summary>
        private static int Width(Zone zone) => zone == Zone.ThisServer ? int.MaxValue : WaysIn.Width(zone);

        /// <summary>Rows of one group that something may pass on, and those that nothing gets to, are two parts. The first goes first.</summary>
        public List<(Zone Zone, List<Row> Rows, string About, List<Unread> Unread)> Groups =>
            [
                .. Order.SelectMany(zone =>
                    Parts(In(zone))
                        .Select(g =>
                            (zone, g, About(zone, g), g.SelectMany(r => r.Unread).Distinct().OrderBy(InOrder).ToList())
                        )
                ),
            ];

        private int InOrder(Unread u) =>
            Array.FindIndex(_order, o => (o.What, o.From, o.Reaches) == (u.What, u.From, u.Reaches));

        /// <summary>One heading stands above many rows. A row that it would name goes into a part of its own.</summary>
        private List<List<Row>> Parts(List<Row> rows)
        {
            var doubted = rows.Where(r => r.Unread.Count > 0).ToList();
            var named = NamedBy(doubted);
            var together = doubted.Where(r => !named.Contains(r)).ToList();
            if (together.Count > 0)
            {
                named.IntersectWith(NamedBy(together));
            }

            return
            [
                .. new[] { doubted.Where(r => !named.Contains(r)).ToList() }
                    .Concat(doubted.Where(named.Contains).GroupBy(r => Who([.. r.Unread])).Select(g => g.ToList()))
                    .Append([.. rows.Where(r => r.Unread.Count == 0)])
                    .Where(p => p.Count > 0),
            ];

            // Thousands of rows have the same few doubts, so not each row is held against each.
            HashSet<Row> NamedBy(List<Row> some)
            {
                var unread = some.SelectMany(r => r.Unread).Distinct().ToList();
                return [.. doubted.Where(r => unread.Any(u => u.IsOneOf(r.Own)))];
            }
        }

        /// <summary>
        /// What gets to a row and to more than the row does. A container has no other row than the one of its port, so what
        /// gets to the container counts there. A router gets there only over a port, and that one has a row.
        /// </summary>
        private IReadOnlyList<Unread> UnreadOf(List<Node> nodes, Zone zone)
        {
            var own = OwnOf(nodes);
            return
            [
                .. nodes
                    .SelectMany(n => _to[n.Id])
                    .Where(id => _nodes[id].Kind is "container" or "workload")
                    .Distinct()
                    .SelectMany(id => _ways.Of(id).Unread)
                    .Where(u => u.Reaches != Reaches.PrivateAddresses)
                    .Concat(nodes.SelectMany(n => _ways.Of(n.Id).Unread))
                    .Where(u => WaysIn.Widens(u, zone))
                    .Select(u => u.Without(own))
                    .OfType<Unread>()
                    .DistinctBy(u => (u.What, u.From, u.Reaches)),
            ];
        }

        /// <summary>A row stands for a port and for the container or the app behind it.</summary>
        private IReadOnlyList<string> OwnOf(List<Node> nodes) =>
            [
                .. nodes
                    .Select(n => n.Id)
                    .Concat(
                        nodes
                            .SelectMany(n => _to[n.Id])
                            .Where(id => _nodes[id].Kind is "container" or "workload" or "process")
                    )
                    .Distinct(),
            ];

        /// <summary>The lists that a cluster did not give us. It gave us the others.</summary>
        public static List<string> Refused(IEnumerable<Unread> unread) =>
            [.. NotRead.LeadIn.Intersect(unread.Where(u => u.What == UnreadPart.Cluster).SelectMany(u => u.Names))];

        /// <summary>"Caddy or the web server", for the heading. With very many the rest stands below it.</summary>
        public string Who(List<Unread> unread)
        {
            var all = unread
                .SelectMany(u =>
                    u.What switch
                    {
                        UnreadPart.Proxy => ProxiesOf(u),
                        UnreadPart.WebPort => u.Names.Select(NameOf),
                        UnreadPart.ProxyPort => u.Names.Select(p =>
                            Wording.Say("unread.who.port", ("port", NoteRenderer.Clean(p)))
                        ),
                        UnreadPart.Tunnel => Tunnels.Of(u.Names).Select(t => t.Name),
                        UnreadPart.Listeners => [Wording.Say("unread.who.program")],
                        UnreadPart.Docker => [Wording.Say("unread.who.container")],
                        UnreadPart.Cluster =>
                        [
                            Wording.Say(Refused([u]).Count > 0 ? "unread.who.cluster" : "unread.who.app"),
                        ],
                        UnreadPart.Router => [Wording.Say("unread.who.router")],
                        _ => [Wording.Say("unread.who.web")],
                    }
                )
                .Distinct()
                .ToList();

            var shown = all.TakeWhile(
                    (_, i) => i == 0 || all.Take(i + 1).Sum(n => NoteRenderer.Length(n) + 4) <= MaxNames
                )
                .ToList();
            if (shown.Count < all.Count)
            {
                shown.Add(Wording.Say("unread.who.more"));
            }

            return shown.Count < 3 ? Tunnels.Either(shown) : $"{string.Join(", ", shown.SkipLast(1))} or {shown[^1]}";
        }

        /// <summary>Exactly what we did not read. It goes on in a new line before one gets so long that it would be cut.</summary>
        public List<string> WhatWeDidNotRead(List<Unread> unread)
        {
            var parts = unread
                .GroupBy(u => u.What)
                .SelectMany(g =>
                {
                    List<string> names = [.. g.SelectMany(u => u.Names).Distinct()];
                    var key = "unread." + CheckupJson.WordOf(g.Key) + (Refused(g).Count > 0 ? ".part" : "");
                    if (g.Key == UnreadPart.Tunnel)
                    {
                        List<string> others =
                        [
                            .. Tunnels.Of([.. names.Where(n => n != Tunnels.Tailscale)]).Select(t => t.Name),
                        ];
                        return
                        [
                            .. others.Count == 0 ? (string[])[] : [Say(key, others)],
                            .. names.Contains(Tunnels.Tailscale) ? (string[])[Wording.Say("unread.tailscale")] : [],
                        ];
                    }
                    if (g.Key == UnreadPart.Proxy)
                    {
                        return [Say(key, [.. g.SelectMany(ProxiesOf).Distinct()])];
                    }

                    return (string[])
                        [
                            Say(
                                key,
                                [.. names.Select(n => g.Key == UnreadPart.WebPort ? NameOf(n) : _print.Name(n))],
                                g.Sum(u => u.Count)
                            ),
                        ];
                })
                .ToList();
            var lines = new List<string>();
            foreach (var (i, part) in parts.Index())
            {
                var text = part + (i == parts.Count - 1 ? "." : ";");
                if (i == 0)
                {
                    lines.Add(Wording.Say("unread", ("what", text)));
                }
                else if (lines[^1].Length + 1 + text.Length <= NoteRenderer.MaxLine)
                {
                    lines[^1] += " " + text;
                }
                else
                {
                    lines.Add(text);
                }
            }
            if (unread.Any(u => u.What == UnreadPart.Router))
            {
                lines.Add(
                    Wording.Say(
                        "reach.rests",
                        (
                            "text",
                            Wording.Say(
                                unread.Any(u => u.What == UnreadPart.Router && u.Names.Contains(NotRead.Interfaces))
                                    ? "rests.interfaces_not_read"
                                    : "rests.no_public_ipv4"
                            )
                        )
                    )
                );
            }

            return lines;

            // One of them "passes on", and several "pass on".
            static string Say(string key, List<string> names, int count = 0) =>
                names.Count > 1 && Wording.All.ContainsKey(key + ".many")
                    ? Wording.Say(key + ".many", ("names", NoteRenderer.Joined(names, and: true)))
                    : Wording.Say(key, ("names", NoteRenderer.Joined(names)), ("count", NoteRenderer.Number(count)));
        }

        /// <summary>"Caddy", and "Apache in container shop-admin". A map of an older version does not say where one runs.</summary>
        private IEnumerable<string> ProxiesOf(Unread u) =>
            (u.By ?? [.. u.Names.Select(n => new ProxyAt(n, null))]).Select(b =>
                b.In is { } id
                    ? Wording.Say("unread.who.in", ("name", _print.Name(b.Name)), ("in", NameOf(id)))
                    : _print.Name(b.Name)
            );

        /// <summary>A file from somewhere else may name one that is not in it.</summary>
        private string NameOf(string id) => _nodes.TryGetValue(id, out var node) ? Name(node) : _print.Name(id);

        /// <summary>One that a site or a port leads to is named there all the same.</summary>
        public IEnumerable<Node> NotSeenRunning =>
            _map
                .Nodes.Where(n => n.RestsOn == RestsOn.NotRunning && !_before[n.Id].Any())
                .OrderBy(n => n.Name, StringComparer.Ordinal);

        private IEnumerable<Node> Of(Zone zone, string kind) =>
            _map.Nodes.Where(n => n.Kind == kind && _row.TryGetValue(n.Id, out var row) && row == zone);

        /// <summary>A container that a row above leads to is said there. The others have a row of their own.</summary>
        private IEnumerable<Node> Alone(Zone zone, string kind) =>
            Of(zone, kind).Where(n => !_before[n.Id].Any()).OrderBy(n => n.Name, StringComparer.Ordinal);

        /// <summary>
        /// Sites first: they are what people come for. Then what is open by itself, and only then what a site passes on,
        /// so that a long list cuts those off first. Two ports of the same number are one row when all we know is the same.
        /// </summary>
        private List<Row> In(Zone zone) =>
            [
                .. Of(zone, "site").Select(n => SiteRow(n, zone)),
                .. Of(zone, "listener")
                    .GroupBy(n => (Port: Port(n), To: To(n)))
                    .SelectMany(g =>
                        g.Key.To == ""
                            ? g.GroupBy(n => PassedOnBy([n], zone)).Select(same => (g.Key, Nodes: same.ToList()))
                            : [(g.Key, g.ToList())]
                    )
                    .OrderBy(g => g.Nodes.All(n => n.Zone != zone))
                    .ThenBy(g => g.Key.Port.Port)
                    .ThenBy(g => g.Key.Port.Proto, StringComparer.Ordinal)
                    .Select(g => PortRow(zone, g.Key.Port, g.Key.To, PassedOnBy(g.Nodes, zone), g.Nodes)),
                .. Alone(zone, "container")
                    .Concat(Alone(zone, "workload"))
                    .Select(n => new Row(Name(n), Own(n))
                    {
                        Nodes = [n],
                        Basis = Own(n) is var own and not "" ? [own] : [],
                        Alone = n.Kind,
                        OfCluster = OfCluster([n]),
                        Unread = UnreadOf([n], zone),
                        Own = OwnOf([n]),
                    }),
                // One without pods has a row when the cluster gives it an address outside. Else only a site that leads to it names it.
                .. Of(zone, "service")
                    .Select(n => new Row(Name(n), Wording.Say("rests.outside_address.service"))
                    {
                        Nodes = [n],
                        Basis = [Wording.Say("rests.outside_address.service")],
                        Unread = UnreadOf([n], zone),
                        Own = OwnOf([n]),
                    }),
            ];

        private string About(Zone zone, List<Row> rows)
        {
            if (zone == Zone.ThisServer)
            {
                return "";
            }

            if (zone != Zone.ContainersOnly)
            {
                return string.Join(" ", AboutKeys(zone).Select(key => Wording.Say(key)));
            }

            string[] kinds = [.. new[] { "container", "workload" }.Where(k => rows.Any(r => r.Alone == k))];
            return string.Join(
                " ",
                new[] { "about" }
                    .Concat(kinds)
                    .Concat(rows.Any(r => r.OfCluster) ? ["cluster"] : [])
                    .Concat(kinds.Length == 0 ? [] : ["not_read"])
                    .Select(k => Wording.Say("zone.containers_only." + k))
            );
        }

        /// <summary>The keys of what we did not read for a whole group, and none for one that says it of some rows only.</summary>
        public IReadOnlyList<string> AboutKeys(Zone zone) =>
            zone is Zone.ThisServer or Zone.ContainersOnly
                ? []
                :
                [
                    $"zone.{CheckupJson.ZoneText(zone)}.about",
                    .. zone == Zone.Anywhere && Of(zone, "site").Any() ? ["zone.anywhere.sites"] : (string[])[],
                ];

        private bool OfCluster(IEnumerable<Node> nodes) =>
            nodes.Any(n =>
                n.Kind == "workload"
                || _to[n.Id].Any(id => _nodes[id].Kind == "workload")
                || n.ContainerDoors.Select(d => _at.GetValueOrDefault(d))
                    .Append(n)
                    .Any(l => l?.Iface is { } iface && Zones.IsOfCluster(iface))
            );

        private Row SiteRow(Node n, Zone zone)
        {
            var (name, to) = (
                _print.Name(n.Name),
                Join([
                    .. LeadsTo(n),
                    .. (n.Sockets ?? []).Select(s => Wording.Say("reach.socket", ("path", _print.Name(s)))),
                ])
            );
            List<string> basis = [.. SiteRests(n), .. PassedOnBy([n], zone) is var by and not "" ? [by] : (string[])[]];
            return new(
                Wording.Say(to == "" ? "reach.site" : "reach.site.leads", ("name", name), ("to", to)),
                string.Join(" ", basis),
                to == "" ? "site" : null
            )
            {
                Nodes = [n],
                Basis = basis,
                OfCluster = OfCluster([n]),
                Unread = UnreadOf([n], zone),
                Own = OwnOf([n]),
            };
        }

        private List<string> SiteRests(Node n)
        {
            // The web server and the cluster can both serve a name. The first sentence is about the one that decided.
            string[] other =
                n.SeenBy?.Count > 1
                    ? [Wording.Say(n.RestsOn == RestsOn.Ingress ? "rests.site.too" : "rests.ingress.too")]
                    : [];
            var inside = _from[n.Id] == Zone.ContainersOnly ? n.ContainerDoors : [];
            if (n.RestsOn is RestsOn.Ingress or RestsOn.SocketFile or RestsOn.ListenNotRead)
            {
                return
                [
                    Wording.Say("rests." + CheckupJson.WordOf(n.RestsOn.Value)),
                    .. inside.Count > 0 ? [NoteRenderer.Begin(ServedOn(n, inside))] : (string[])[],
                    .. other,
                ];
            }

            var doors = (n.Doors ?? []).Union(inside).Where(d => d.Contains(':')).ToList();
            return [doors.Count == 0 ? Wording.Say("rests.site.unknown") : ServedOn(n, doors), .. other];
        }

        private string ServedOn(Node n, IReadOnlyList<string> doors)
        {
            // What listens there knows its interface. When nginx listens on more than the address of the site, the site itself knows of a VPN.
            var where = Where(
                doors.Select(d =>
                    _at.TryGetValue(d, out var l)
                    && l.Iface is not null
                    && (
                        Zones.IsEverywhere(Zones.AddressOf(d))
                        || l.RestsOn is RestsOn.VpnInterface or RestsOn.ContainerInterface
                    )
                        ? (Zones.AddressOf(d), l.RestsOn ?? RestsOn.NotAnAddress, l.Iface)
                        : (
                            Zones.AddressOf(d),
                            n.RestsOn == RestsOn.VpnInterface
                                ? RestsOn.VpnInterface
                                : Zones.Of(Zones.AddressOf(d), "").RestsOn,
                            (string?)null
                        )
                ),
                _print
            );
            var there = doors.Any(d => _fromSs.Contains(d) || _fromSs.Contains(d[(d.LastIndexOf(':') + 1)..]));
            return Wording.Say(there ? "rests.site" : "rests.site.files", ("where", where));
        }

        /// <summary>One that only this server can call is one line. Its address is all there is to say.</summary>
        private Row PortRow(Zone zone, (string Proto, int Port) port, string to, string by, List<Node> nodes)
        {
            bool Saw(string probe) => nodes.Any(n => n.SeenBy?.Contains(probe) == true);
            var (ss, docker, kube) = (Saw("host.listeners"), Saw("docker"), Saw("kube"));
            var filesOnly = !ss && !docker && !kube;
            var name = Wording.Say("reach.port", ("port", NoteRenderer.Number(port.Port)), ("proto", port.Proto));
            var local = zone == Zone.ThisServer && !filesOnly;
            if (local)
            {
                name = Wording.Say(
                    "reach.port.on",
                    ("name", name),
                    (
                        "where",
                        Join(
                            nodes
                                .Select(n =>
                                    n.Iface is { } i && Zones.IsEverywhere(Zones.AddressOf(n.Name))
                                        ? Wording.Say("where.one_interface", ("iface", _print.Name(i)))
                                        : _print.Address(Zones.AddressOf(n.Name))
                                )
                                .Distinct()
                        )
                    )
                );
            }

            var text = to == "" ? name : Wording.Say("reach.leads", ("name", name), ("to", to));
            var hidden = to == "" && !docker && !kube && !filesOnly ? "port" : null;
            var unread = UnreadOf(nodes, zone);
            var where = Where(
                nodes.Select(n => (Zones.AddressOf(n.Name), n.RestsOn ?? RestsOn.NotAnAddress, n.Iface)),
                _print,
                byCluster: kube && !ss
            );
            var rests = new List<string>();
            if (filesOnly)
            {
                rests.Add(Wording.Say("rests.files", ("where", where)));
            }

            if (ss)
            {
                rests.Add(Wording.Say("rests.listens", ("where", where)));
            }

            foreach (var (saw, key) in new[] { (docker, "rests.docker"), (kube, "rests.cluster") })
            {
                if (saw)
                {
                    rests.Add(ss ? Wording.Say(key) : Wording.Say(key + ".where", ("where", where)));
                }
            }

            if (kube && to == "")
            {
                rests.Add(Wording.Say("rests.cluster.no_app"));
            }

            if (by != "")
            {
                rests.Add(by);
            }

            // One that only this server can call says its address already, and that is all there is to say.
            return new(text, local ? "" : string.Join(" ", rests), hidden)
            {
                Nodes = [.. nodes.OrderBy(n => n.Id, StringComparer.Ordinal)],
                Where = where,
                Basis = rests,
                OfCluster = !local && OfCluster(nodes),
                Unread = unread,
                Own = OwnOf(nodes),
            };
        }

        private static string Own(Node n) =>
            n.RestsOn is null or RestsOn.NoOpenPort ? "" : Wording.Say("rests." + CheckupJson.WordOf(n.RestsOn.Value));

        /// <summary>The sites that make a port or a site reachable from further away than its own address is. Empty when it is there by itself.</summary>
        private string PassedOnBy(IEnumerable<Node> nodes, Zone zone)
        {
            var sites = nodes
                .Where(n => n.Zone != zone && _from[n.Id] == zone)
                .SelectMany(n => _before[n.Id])
                .Where(id => _from[id] == zone && _nodes[id].Kind == "site")
                .Distinct()
                .Select(id => _print.Name(_nodes[id].Name))
                .Order(StringComparer.Ordinal)
                .ToList();
            return sites.Count == 0
                ? ""
                : Wording.Say(sites.Count == 1 ? "rests.passed_on" : "rests.passed_on.many", ("names", Join(sites)));
        }

        /// <summary>The nodes behind a row, as they are in the map.</summary>
        public IReadOnlyList<Node> Behind(Row row) =>
            [.. row.Nodes.SelectMany(n => _to[n.Id]).Distinct().Select(id => _nodes[id])];

        /// <summary>The ids of all that a row leads to in the end: a site can lead to a port, and that one to a container.</summary>
        public HashSet<string> AllBehind(Row row)
        {
            var found = new HashSet<string>();
            var next = new Queue<string>(row.Nodes.Select(n => n.Id));
            while (next.TryDequeue(out var id))
            {
                foreach (var to in _to[id].Where(found.Add))
                {
                    next.Enqueue(to);
                }
            }

            return found;
        }

        /// <summary>
        /// The containers that a row is or leads to in the end, each once. Beside it the port that leads to it, when the row
        /// itself is not that port.
        /// </summary>
        public IReadOnlyList<(Node Container, Node? Port)> ContainersOf(Row row)
        {
            var found = new List<(Node, Node?)>();
            var seen = row.Nodes.Select(n => n.Id).ToHashSet();
            var next = new Queue<(Node Node, Node? Port)>(row.Nodes.Select(n => (n, (Node?)null)));
            while (next.TryDequeue(out var at))
            {
                if (at.Node.Kind == "container")
                {
                    found.Add(at);
                }

                foreach (var to in _to[at.Node.Id].Where(seen.Add).Select(id => _nodes[id]))
                {
                    next.Enqueue((to, to.Kind == "listener" ? to : at.Port));
                }
            }

            return found;
        }

        private string To(Node n) => Join(LeadsTo(n));

        private IEnumerable<string> LeadsTo(Node n) => _to[n.Id].Select(id => _nodes[id]).Select(Name).Distinct();

        /// <summary>
        /// What we have to say about a target beside its name. The note has it in brackets ("reach."), and the view in a
        /// sentence of its own ("view.target.").
        /// </summary>
        private static string? DoubtAbout(Node n) =>
            n switch
            {
                { Kind: "container" or "workload" } => null,
                { Kind: "service" } => "service",
                { RestsOn: RestsOn.NothingListens } => "nothing_there",
                { RestsOn: RestsOn.NotSeenHere } => "not_here",
                { RestsOn: RestsOn.NotLookedUp } => "a_name",
                _ => null,
            };

        /// <summary>
        /// For the view: what the note has in brackets behind the targets of a row, in its order. A service with a row of its
        /// own has it behind its own name there.
        /// </summary>
        public IEnumerable<string> AboutTargets(Row row) =>
            [
                .. row
                    .Nodes.Where(n => n.Kind == "service")
                    .Concat(Behind(row))
                    .Select(n => (Node: n, Doubt: DoubtAbout(n)))
                    .Where(t => t.Doubt is not null)
                    .Select(t => Wording.Say("view.target." + t.Doubt, ("name", _print.Thing(t.Node)))),
                .. row
                    .Nodes.SelectMany(n => n.Sockets ?? [])
                    .Select(s => Wording.Say("view.target.socket", ("path", _print.Name(s)))),
            ];

        private string Name(Node n)
        {
            var name = _print.Thing(n);
            return n switch
            {
                { Kind: "container" } => Wording.Say("reach.container", ("name", name)),
                { Kind: "workload" } => Wording.Say("reach.workload", ("name", name)),
                _ when DoubtAbout(n) is { } doubt => Wording.Say("reach." + doubt, ("name", name)),
                { Kind: "site" } => Wording.Say("reach.site", ("name", name)),
                { Kind: "listener" } when Zones.IsEverywhere(Zones.AddressOf(n.Name)) => Wording.Say(
                    "reach.port.short",
                    ("port", NoteRenderer.Number(Port(n).Port))
                ),
                _ => name,
            };
        }

        /// <summary>Of one port, on all the addresses it has.</summary>
        internal static string Where(IReadOnlyList<Node> port, Print? print = null) =>
            Where(
                port.Select(n => (Zones.AddressOf(n.Name), n.RestsOn ?? RestsOn.NotAnAddress, n.Iface)),
                print ?? Print.Note,
                byCluster: port.All(n => n.SeenBy is ["kube"])
            );

        /// <summary>The addresses in words. "Every address" is both families: with only one of them the word says which. Of the cluster we do not see which.</summary>
        private static string Where(
            IEnumerable<(string Address, RestsOn Why, string? Iface)> at,
            Print print,
            bool byCluster = false
        )
        {
            // Bound to an interface and to no address: "*" is no address either.
            var all = at.Select(a =>
                    a.Why is RestsOn.ContainerInterface or RestsOn.LoopbackInterface && Zones.IsEverywhere(a.Address)
                        ? a with
                        {
                            Why = RestsOn.OneInterface,
                        }
                        : a
                )
                .Distinct()
                // In whatever order the system named them, the note is the same.
                .OrderBy(a => Zones.SortKey(a.Address), StringComparer.Ordinal)
                .ToList();
            var open = all.Where(a => a.Why == RestsOn.EveryAddress).Select(a => a.Address).ToHashSet();
            var words = new List<string>();
            if (open.Count > 0)
            {
                words.Add(
                    Wording.Say(
                        byCluster ? "where.cluster"
                        : open.Contains("*") || open.Count > 1 ? "where.every"
                        : open.Contains("::") ? "where.every_ipv6"
                        : "where.every_ipv4"
                    )
                );
            }

            foreach (var group in all.Where(a => a.Why != RestsOn.EveryAddress).GroupBy(a => (a.Why, a.Iface)))
            {
                var addresses = Join(group.Select(a => print.Address(a.Address)));
                var key =
                    "where."
                    + (group.Key is (RestsOn.VpnInterface, null) ? "vpn_address" : CheckupJson.WordOf(group.Key.Why));
                // An address without a sentence of its own is enough by itself. Nobody needs to be told that 127.0.0.1 is on "lo".
                words.Add(
                    Wording.All.ContainsKey(key)
                        ? Wording.Say(key, ("addresses", addresses), ("iface", print.Name(group.Key.Iface ?? "")))
                        : addresses
                );
            }
            return words.Aggregate((first, second) => Wording.Say("where.more", ("first", first), ("second", second)));
        }
    }

    private static string Join(IEnumerable<string> clean) => NoteRenderer.Joined([.. clean]);

    private static (string Proto, int Port) Port(Node n) => WaysIn.PortOf(n) ?? ("", 0);
}
