using Checkup.Json;
using Checkup.Probes;
using Checkup.Reach;
using Checkup.Records;
using Checkup.Redact;
using Checkup.Rules;

namespace Checkup.Notes;

/// <summary>
/// "What can reach what" for the view: the groups, the headings and the sentences of the note, and every row. The note says
/// for all rows of a part what we did not read. Here each row has its own, and the group has what holds for all of them.
/// </summary>
internal sealed class ViewReach
{
    private static readonly (Zone Zone, string Key)[] Order =
    [
        (Zone.Anywhere, "anywhere"),
        (Zone.Unknown, "unknown"),
        (Zone.PrivateNetwork, "private"),
        (Zone.ContainersOnly, "containers"),
        (Zone.ThisServer, "server"),
    ];

    private static readonly Sentence[] OfSites = [.. Wording.Pieces("zone.anywhere.sites").Select(Sentence.Read)];

    private static readonly string[] Protocols = ["tcp", "udp", "sctp"];

    private readonly ReachMap _map;
    private readonly ReachSection.Rows _rows;
    private readonly ThingIds _ids;
    private readonly NamedTwice _twice;
    private readonly Print _print;
    private readonly Observation? _ss;
    private readonly bool _dockerIsHidden;
    private readonly HashSet<string> _onlyDockersHelper;
    private readonly HashSet<string> _publishedByDocker;
    private readonly HashSet<string> _heldByDockersHelper;
    private readonly ViewImages _images;
    private readonly NodesBySubject _bySubject;
    private readonly List<(string Id, HashSet<string> Nodes, HashSet<string> Behind, bool IsSite)> _written = [];

    public ViewReach(ReachMap map, IReadOnlyList<Observation> observations)
        : this(map, observations, new(map)) { }

    public ViewReach(ReachMap map, IReadOnlyList<Observation> observations, NamedTwice twice)
    {
        _map = map;
        _twice = twice;
        _print = Print.WithMarks with { Twice = twice };
        _rows = new(map, _print);
        _ids = new(map.Nodes.Select(n => n.Id).Concat(map.Nodes.SelectMany(n => n.Sockets ?? []).Select(IdOfSocket)));
        _ss = ReachSection.WhatListens(observations);
        _dockerIsHidden = map.Unread.Any(u => u.What == UnreadPart.Docker);
        _onlyDockersHelper =
        [
            .. ((_ss?.Data as Listeners)?.Items ?? [])
                .Where(l => l.Process == RuleTable.DockersHelper)
                .GroupBy(l => $"listener:{l.Proto}/{l.Addr}/{l.Port}")
                .Where(lines => lines.All(l => l.IsDockersHelper))
                .Select(lines => lines.Key),
        ];
        _publishedByDocker =
        [
            .. map
                .Edges.Where(e => e.Kind == "published_by" && e.To.StartsWith("container:", StringComparison.Ordinal))
                .Select(e => e.From),
        ];
        _heldByDockersHelper = [.. map.Edges.Where(e => e.Kind == "held_by" && e.To == Helper).Select(e => e.From)];
        _images = new(observations);
        _bySubject = new(map);
        Part = Build();
    }

    public ViewReachPart Part { get; }

    private const string Helper = "process:" + RuleTable.DockersHelper;

    private static string IdOfSocket(string path) => "socket:" + path;

    /// <summary>The id of a thing as the file has it, also of one that is not on the map any more.</summary>
    public string IdOf(string id) => _ids.Of(id);

    /// <summary>The rows that a finding is about: those of the port, or every row that is the container or leads to it.</summary>
    public IReadOnlyList<string> RowsOf(FindingRecord r)
    {
        var (type, subject) = (r.Resources[0].Type, r.Resources[0].Uid);
        var isPort = type == "listener";
        var nodes = (isPort ? Picked.SubjectsOf(subject, ReachFacts.Of(r)) : new HashSet<string> { subject })
            .SelectMany(s => _bySubject.Of(type, s))
            .Select(n => n.Id)
            .ToHashSet();
        return
        [
            .. _written.Where(w => w.Nodes.Overlaps(nodes) || !isPort && w.Behind.Overlaps(nodes)).Select(w => w.Id),
        ];
    }

    /// <summary>The rows that these ports and sites are.</summary>
    public IReadOnlyList<string> RowsOf(IReadOnlyList<Node> nodes) =>
        [.. _written.Where(w => nodes.Any(n => w.Nodes.Contains(n.Id))).Select(w => w.Id)];

    /// <summary>
    /// All that was not read for these rows of a group, also what is said once for the whole group. What it says of sites is
    /// left out when none of the rows is one.
    /// </summary>
    public IReadOnlyList<Sentence> NotReadOf(Zone zone, IReadOnlyList<string> rows)
    {
        var group = Part.Groups.Single(g => g.Key == KeyOf(zone));
        var hasSite = _written.Any(w => w.IsSite && rows.Contains(w.Id));
        return
        [
            .. group
                .NotRead.Where(s => hasSite || !OfSites.Contains(s))
                .Concat(group.Rows.Where(r => rows.Contains(r.Id)).SelectMany(r => r.NotRead))
                .Distinct(),
        ];
    }

    /// <summary>
    /// The group that a finding stands in. A finding goes by one way to it. When containers get to the same port on another
    /// address, the map has it in their group, and so has the finding. This goes when the rule itself goes by both.
    /// </summary>
    public Zone GroupOf(Zone zone, IReadOnlyList<string> rows) =>
        zone == Zone.ThisServer
        && Part.Groups.Single(g => g.Key == KeyOf(Zone.ContainersOnly)).Rows.Any(r => rows.Contains(r.Id))
            ? Zone.ContainersOnly
            : zone;

    /// <summary>The word of the view for a group of the map.</summary>
    public static string KeyOf(Zone zone) => Order.Single(o => o.Zone == zone).Key;

    private ViewReachPart Build()
    {
        var parts = _rows.Groups;
        var missing = Missing();
        return new(
            [.. Order.Select(o => Group(o.Zone, o.Key, [.. parts.Where(p => p.Zone == o.Zone)], missing))],
            Below(parts)
        );
    }

    private ViewGroup Group(
        Zone zone,
        string key,
        List<(Zone Zone, List<ReachSection.Row> Rows, string About, List<Unread> Unread)> parts,
        Sentence? missing
    )
    {
        var titles = new List<Sentence>();
        var rows = new List<(ReachSection.Row Row, int Title, List<Sentence> NotRead)>();
        foreach (var part in parts)
        {
            var title = Sentence.Read(ReachSection.Heading(zone, part.Unread, _rows));
            // With very many names two headings can be cut to the same words. Then they are one here.
            if (titles.IndexOf(title) is not (>= 0 and var at))
            {
                at = titles.Count;
                titles.Add(title);
            }

            rows.AddRange(part.Rows.Select(r => (r, at, NotRead(zone, r, part.Unread))));
        }

        if (rows.Count == 0)
        {
            return new(key, [Sentence.Read(ReachSection.Heading(zone, [], _rows))], missing, [], []);
        }

        var ofAll = rows[0].NotRead.Where(s => rows.All(r => r.NotRead.Contains(s))).ToList();
        return new(
            key,
            titles,
            missing,
            [.. About(zone), .. ofAll],
            [.. rows.OrderBy(r => r.Title).Select(r => Row(r.Row, r.Title, [.. r.NotRead.Except(ofAll)]))]
        );
    }

    /// <summary>What we did not read for any row of this group.</summary>
    private IEnumerable<Sentence> About(Zone zone) =>
        _rows.AboutKeys(zone).SelectMany(key => Wording.Pieces(key)).Select(Sentence.Read);

    /// <summary>What we did not read for this row, each thing in a sentence of its own.</summary>
    private List<Sentence> NotRead(Zone zone, ReachSection.Row row, List<Unread> ofPart)
    {
        var said = row.Unread.SelectMany(u => _rows.WhatWeDidNotRead([u])).ToList();
        if (row.Hidden is { } hidden)
        {
            said.Add(
                Wording.Say(
                    $"view.not_read.{hidden}{(hidden == "port" && ReachSection.SeesEveryProgram(_ss) ? ".all_seen" : "")}"
                )
            );
        }

        if (zone == Zone.ContainersOnly && row.Alone is not null)
        {
            said.Add(Wording.Say("zone.containers_only.not_read"));
        }

        if (zone == Zone.ContainersOnly && row.OfCluster)
        {
            said.Add(Wording.Say("zone.containers_only.cluster"));
        }

        if (zone == Zone.ThisServer)
        {
            said.AddRange(Wording.Pieces(ReachSection.TunnelKey(ofPart, _ss)));
        }

        return [.. said.Select(Sentence.Read).Distinct()];
    }

    private ViewRow Row(ReachSection.Row row, int title, IReadOnlyList<Sentence> notRead)
    {
        var first = row.Nodes[0];
        var behind = _rows.Behind(row);
        var port = WaysIn.PortOf(first);
        // A node that stands there by itself is the container. Behind a port or a site there can be several.
        var containers = _rows.ContainersOf(row);
        var (holes, notChecked) =
            containers.Count > 0 ? _images.Of(containers)
            : row.Hidden == "port" && _dockerIsHidden ? (null, Sentence.Plain(Wording.Say("view.holes.no_docker")))
            : (null, null);
        Sentence[] aboutTargets = [.. _rows.AboutTargets(row).Select(Sentence.Read).Distinct()];
        _written.Add((_ids.Of(first.Id), [.. row.Nodes.Select(n => n.Id)], _rows.AllBehind(row), first.Kind == "site"));
        return new(
            _ids.Of(first.Id),
            title,
            port is { } p
                ? Marks.Plain(Wording.Say("reach.port", ("port", NoteRenderer.Number(p.Port)), ("proto", p.Proto)))
                : PlainText.EverySign(_twice.InOneText(first)),
            port is { Port: > 0 } known && Protocols.Contains(known.Proto) ? new(known.Port, known.Proto) : null,
            row.Where is { } where ? Sentence.Read(where) : null,
            [
                .. behind
                    .Select(n => n.Id)
                    .Where(id => id != Helper || !IsOnlyDockersHelper(row))
                    .Concat(row.Nodes.SelectMany(n => n.Sockets ?? []).Select(IdOfSocket))
                    .Distinct()
                    .Select(_ids.Of),
            ],
            [.. RestsOn(row).Select(s => Sentence.Read(NoteRenderer.Begin(s)))],
            notRead,
            holes,
            notChecked
        )
        {
            AboutTargets = aboutTargets.Length == 0 ? null : aboutTargets,
        };
    }

    /// <summary>
    /// The row leads to a container that Docker publishes there, and "docker-proxy" is Docker's on every address of the row.
    /// Then the container says all of it. A program of somebody else with that name stays.
    /// </summary>
    private bool IsOnlyDockersHelper(ReachSection.Row row) =>
        row.Nodes.Any(n => _publishedByDocker.Contains(n.Id))
        && row.Nodes.Where(n => _heldByDockersHelper.Contains(n.Id)).All(n => _onlyDockersHelper.Contains(n.Id));

    /// <summary>The note says of a container without a port only why it is in this group. That is what we go by, so here it stands.</summary>
    private static IEnumerable<string> RestsOn(ReachSection.Row row) =>
        row.Basis.Count == 0 && row is { Alone: { } kind, Nodes: [{ RestsOn: Reach.RestsOn.NoOpenPort }] }
            ? [Wording.Say("why.rests.no_open_port." + kind) + "."]
            : row.Basis;

    /// <summary>Why rows may be missing. That can be so in every group.</summary>
    private Sentence? Missing()
    {
        string[] what =
        [
            .. new[] { UnreadPart.Listeners, UnreadPart.Docker, UnreadPart.Cluster, UnreadPart.WebServer }
                .Where(p => _map.Unread.Any(u => u.What == p))
                .Select(p => Wording.Say("view.unread." + CheckupJson.WordOf(p))),
        ];
        return what.Length == 0
            ? null
            : Sentence.Plain(Wording.Say("view.reach.missing", ("what", string.Join(", ", what))));
    }

    /// <summary>What the note says below its lists, and what it says when there are none.</summary>
    private List<Sentence> Below(
        IReadOnlyList<(Zone Zone, List<ReachSection.Row> Rows, string About, List<Unread> Unread)> parts
    )
    {
        var caveats = ReachSection
            .CaveatsBelow(_map, firewallIsSaid: parts.Any(g => g.Zone is Zone.Anywhere or Zone.PrivateNetwork))
            .ToList();
        // The note says both. The caveat has the reason too, so here it is enough.
        var isSaid = caveats.Any(c => c.StartsWith(ReachBuilder.NoListeners, StringComparison.Ordinal));
        var nothing = ReachSection.NothingKey(_map);
        return
        [
            .. parts.Count == 0 && !(isSaid && nothing == ReachSection.NothingBlind)
                ? Wording.Pieces(nothing).Select(Sentence.Read)
                : [],
            .. _rows
                .NotSeenRunning.GroupBy(n => n.Done)
                .OrderBy(g => g.Key)
                .SelectMany(ended =>
                    Wording.Pieces(
                        ended.Key ? "reach.done" : "reach.not_running",
                        ("names", NoteRenderer.Joined([.. ended.Select(_print.Thing).Distinct()]))
                    )
                )
                .Select(Sentence.Read),
            .. caveats.Select(c => Sentence.Read(ProbeWords.Marked(c))),
        ];
    }
}
