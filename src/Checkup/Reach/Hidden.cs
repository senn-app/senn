using Checkup.Probes;
using Checkup.Redact;

namespace Checkup.Reach;

/// <summary>What a visit could not read, by the probe that would have read it. So two visits can be compared by what both of them read.</summary>
internal sealed class Hidden
{
    /// <summary>The probe saw nothing at all.</summary>
    private const string All = "*";

    private const string Line = "line ";

    /// <summary>From here on one more or less says nothing.</summary>
    private const int MostLines = 1000;

    /// <summary>A visit that could read everything.</summary>
    public static readonly Hidden Nothing = new();

    private readonly Dictionary<string, HashSet<string>> _parts = [];

    private Hidden() { }

    /// <summary>As a finding keeps it, by probe. It comes from a file, so any part of it may be missing.</summary>
    public Hidden(IReadOnlyDictionary<string, IReadOnlyList<string>> kept)
    {
        foreach (var (probe, parts) in kept)
        {
            Add(probe, parts ?? []);
        }
    }

    /// <param name="observations">null: nobody can read them any more. Then the map says it, and it leaves out a web server that nobody outside gets to.</param>
    public Hidden(IReadOnlyList<Observation>? observations, ReachMap map)
    {
        var unread = map.Unread.ToLookup(u => u.What);
        if (observations is null)
        {
            foreach (var u in unread[UnreadPart.WebServer].Concat(unread[UnreadPart.WebFiles]))
            {
                Add("web", u.What == UnreadPart.WebServer ? [All] : u.Names);
            }

            Add("host.listeners", unread[UnreadPart.Listeners].Any() ? [All] : []);
            Add("docker", unread[UnreadPart.Docker].Any() ? [All] : []);
        }

        // It comes from a file, so any part of it may be missing.
        foreach (var o in (observations ?? []).Where(o => o?.Probe is not null))
        {
            IEnumerable<string?>? parts = o.Data switch
            {
                null => o.Sight == Sight.NotPresent ? [] : [All],
                WebState web => web.Unreadable,
                Listeners => o.Gaps?.SelectMany(LinesOf),
                DockerState docker => docker.HiddenApps,
                KubeState kube => kube.Denied?.Intersect(NotRead.LeadIn),
                _ => [],
            };
            Add(o.Probe, parts ?? [All]);
        }

        // That a cluster is there and gave no answer, ports and interfaces say too.
        if (observations?.Any(o => o?.Data is KubeState) != true && unread[UnreadPart.Cluster].Any())
        {
            Add("kube", [All]);
        }
    }

    private void Add(string probe, IEnumerable<string?> parts)
    {
        if (!_parts.TryGetValue(probe, out var known))
        {
            _parts[probe] = known = [];
        }

        // A file has everything without its secrets, so one that looks like a secret is the same on both sides only like this.
        known.UnionWith(parts.OfType<string>().Select(p => Scrubber.Scrub(p).Text));
    }

    /// <summary>
    /// Which line it is, nobody can say. So they are counted, and fewer than then hide nothing new. A gap that names
    /// subjects is no line: all of them may be missing.
    /// </summary>
    private static IEnumerable<string> LinesOf(Gap? gap) =>
        gap?.Subjects is not null
            ? [All]
            : Enumerable.Range(1, Math.Clamp(gap?.Lines ?? 1, 1, MostLines)).Select(n => $"{Line}{n}");

    /// <summary>Only what neither of the two could read.</summary>
    public Hidden And(Hidden other) =>
        new(_parts.Keys.ToDictionary(p => p, p => (IReadOnlyList<string>)[.. Of(p).Intersect(other.Of(p))]));

    /// <summary>What this visit could not read of the probe, in an order that stays.</summary>
    public IReadOnlyList<string> Of(string probe) =>
        [.. _parts.GetValueOrDefault(probe, []).Order(StringComparer.Ordinal)];

    /// <summary>What this visit could not read of the probe, and the other one read.</summary>
    public IReadOnlyList<string> Missing(string probe, Hidden other) =>
        Of(probe) is var mine && mine.Contains(All) ? [All] : [.. mine.Except(other.Of(probe))];

    /// <summary>
    /// The same for a way that must not be taken for closed. Without its secret one name can stand for two files, so nobody
    /// can say that the other visit could not read this one either.
    /// </summary>
    public IReadOnlyList<string> MayMiss(string probe, Hidden other) =>
        [.. Missing(probe, other).Union(Of(probe).Where(p => p.Contains(Scrubber.Mark)))];

    /// <summary>Whether this visit could not read something of the probe that the other one read.</summary>
    public bool Misses(string probe, Hidden other) => Missing(probe, other).Count > 0;

    /// <summary>A file, by its path. The other parts have no name that says anything to a person.</summary>
    public static bool IsFile(string probe, string part) => probe == "web" && part != All;

    public static bool IsLine(string part) => part.StartsWith(Line, StringComparison.Ordinal);
}
