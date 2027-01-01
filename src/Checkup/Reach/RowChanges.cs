namespace Checkup.Reach;

/// <summary>A port or a site that is new since the last visit, or a port with another program behind it.</summary>
/// <param name="Nodes">One port can be on several addresses.</param>
/// <param name="Then">What was behind it. null: the row is new.</param>
public sealed record RowChange(
    IReadOnlyList<Node> Nodes,
    Zone Seen,
    IReadOnlyList<string>? Then,
    IReadOnlyList<string> Now
);

/// <summary>What is not the same as before, for the rows that raise no finding: nobody answers those, so the note has to tell.</summary>
/// <param name="NotRead">The probes that could not look at a row before, so nobody can say whether it is new.</param>
/// <param name="IsOlder">The same, because the list of then does not say what was not read.</param>
/// <param name="Compared">How many rows without a finding had a visit to compare with.</param>
internal sealed record RowsSince(
    IReadOnlyList<RowChange> Changes,
    IReadOnlyList<string> NotRead,
    bool IsOlder,
    int Compared
);

/// <summary>
/// Compares each row with the last visit that could see it, and each name with the last visit that saw one there. A visit
/// that could not look is passed over: it says nothing about what was there.
/// </summary>
internal static class RowChanges
{
    private const string HeldBy = "held_by";

    /// <summary>What leads from a port to who answers there, and who sees it. A program without a name is one that we could not see.</summary>
    private static readonly (string Kind, string Probe)[] Behind =
    [
        (HeldBy, "host.listeners"),
        ("published_by", "docker"),
        ("routes_to", "kube"),
    ];

    /// <param name="earlier">The last one first.</param>
    /// <param name="isAsked">Whether a finding of this visit is about the node. That one is told as a finding.</param>
    public static RowsSince Between(
        IReadOnlyList<EarlierVisit> earlier,
        ReachMap map,
        Hidden hidden,
        Func<Node, bool> isAsked
    )
    {
        var now = new Side(map, hidden);
        // Only as far back as somebody has to look.
        var then = earlier.Select(e => new Lazy<Side?>(() => e.Map is { } m ? new Side(m, e.Hidden) : null)).ToList();
        IEnumerable<Side> Then() => then.Select(e => e.Value).OfType<Side>();
        var ways = new WaysIn(map);
        var (changes, notRead, isOlder, compared) = (new List<RowChange>(), new HashSet<string>(), false, 0);
        foreach (var row in now.Rows.Values.Where(r => !isAsked(r)))
        {
            var programs = now.ShownOf(row.Id);
            var looked = Then().FirstOrDefault(t => t.Rows.ContainsKey(row.Id) || t.IsOlder || t.CouldSee(row, now));
            if (looked?.Rows.ContainsKey(row.Id) == true)
            {
                compared++;
                if (OtherThen(row, Then(), now) is { } old)
                {
                    changes.Add(new([row], ways.Of(row.Id).Seen, old, programs));
                }
            }
            else if (looked is null)
            {
                notRead.UnionWith(Side.LooksAt(row));
            }
            else if (looked.IsOlder)
            {
                isOlder = true;
            }
            else
            {
                compared++;
                changes.Add(new([row], ways.Of(row.Id).Seen, null, programs));
            }
        }

        return new(
            [
                .. changes
                    .GroupBy(c =>
                        (
                            Port: WaysIn.PortOf(c.Nodes[0])?.ToString() ?? c.Nodes[0].Id,
                            c.Seen,
                            Then: c.Then is null ? null : string.Join('\n', c.Then),
                            Now: string.Join('\n', c.Now)
                        )
                    )
                    .Select(g => g.First() with { Nodes = [.. g.SelectMany(c => c.Nodes)] })
                    .OrderBy(c => WaysIn.Width(c.Seen))
                    .ThenBy(c => WaysIn.PortOf(c.Nodes[0])?.Port ?? 0)
                    .ThenBy(c => c.Nodes[0].Id, StringComparer.Ordinal),
            ],
            [.. notRead.Order(StringComparer.Ordinal)],
            isOlder,
            compared
        );
    }

    /// <summary>
    /// Who was behind a row, when it is somebody else now. null: it is the same one, or nobody can say. Each look is
    /// compared with itself: that ss names the helper of Docker this time, and did not last time, is no change.
    /// </summary>
    private static IReadOnlyList<string>? OtherThen(Node row, IEnumerable<Side> earlier, Side now)
    {
        if (now.BehindOf(row.Id).Count == 0)
        {
            return null;
        }

        var looks = Behind
            .Select(b => (b.Kind, b.Probe, Now: now.BehindOf(row.Id, b.Kind), Then: Last(b.Kind, b.Probe)))
            .ToList();
        List<string> then = [.. looks.SelectMany(l => l.Then ?? []).Distinct().Order(StringComparer.Ordinal)];
        bool IsOther((string Kind, string Probe, IReadOnlyList<string> Now, IReadOnlyList<string>? Then) l) =>
            l.Then is not null && l.Now.Except(then).Any()
            // Docker or the cluster let go of the port, and somebody else has it.
            || l is { Kind: not HeldBy, Then.Count: > 0, Now.Count: 0 }
                && !now.Hidden.Misses(l.Probe, Hidden.Nothing)
                && now.BehindOf(row.Id).Except(then).Any();
        return then.Count > 0 && looks.Any(IsOther) ? then : null;

        // Back to where this look had a name, or could have had one, and no further than the row was there.
        IReadOnlyList<string>? Last(string kind, string probe)
        {
            foreach (var side in earlier)
            {
                if (!side.Rows.ContainsKey(row.Id))
                {
                    if (side.IsOlder || side.CouldSee(row, now))
                    {
                        return null;
                    }

                    continue;
                }

                if (
                    side.BehindOf(row.Id, kind) is var names
                    && (names.Count > 0 || kind != HeldBy && !side.IsOlder && !side.Hidden.Misses(probe, now.Hidden))
                )
                {
                    return names;
                }
            }

            return null;
        }
    }

    private sealed class Side(ReachMap map, Hidden hidden)
    {
        private readonly Dictionary<string, string> _names = map
            .Nodes.DistinctBy(n => n.Id)
            .ToDictionary(n => n.Id, n => n.Name);

        private readonly ILookup<(string, string), Edge> _behind = map.Edges.ToLookup(e => (e.From, e.Kind));

        public Hidden Hidden => hidden;

        /// <summary>From before a map said what was not read.</summary>
        public bool IsOlder => map.Format is null;

        /// <summary>A port that only the web server's files name is no port we saw.</summary>
        public Dictionary<string, Node> Rows { get; } =
            map
                .Nodes.Where(n =>
                    n.Kind is "listener" or "site"
                    && !WaysIn.IsNoDoor(n)
                    && !(n.Kind == "listener" && n.SeenBy is ["web"])
                )
                .DistinctBy(n => n.Id)
                .ToDictionary(n => n.Id);

        /// <summary>
        /// Those that a probe saw there. When no program is named we say nginx if its files name the port, and nobody saw
        /// it: that is not held against a name.
        /// </summary>
        public IReadOnlyList<string> BehindOf(string row, string kind) =>
            Named(_behind[(row, kind)].Where(e => kind != HeldBy || e.Probe != "web"));

        public IReadOnlyList<string> BehindOf(string row) =>
            [.. Behind.SelectMany(b => BehindOf(row, b.Kind)).Distinct().Order(StringComparer.Ordinal)];

        /// <summary>Also the one that only the files name, for a row that is new.</summary>
        public IReadOnlyList<string> ShownOf(string row) => Named(Behind.SelectMany(b => _behind[(row, b.Kind)]));

        private IReadOnlyList<string> Named(IEnumerable<Edge> edges) =>
            [.. edges.Select(e => _names.GetValueOrDefault(e.To, e.To)).Distinct().Order(StringComparer.Ordinal)];

        /// <summary>For a port never "web": what only the files name is no row.</summary>
        public static IEnumerable<string> LooksAt(Node row) => row.SeenBy ?? [];

        /// <summary>Whether this visit would have the row, had it been there. If not, it may only be new to us.</summary>
        public bool CouldSee(Node row, Side now) => LooksAt(row).Any(probe => !hidden.Misses(probe, now.Hidden));
    }
}
