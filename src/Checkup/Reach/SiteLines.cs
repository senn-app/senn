using Checkup.Probes;

namespace Checkup.Reach;

/// <summary>
/// How much the map would make of the sites, before it is made. It joins each name of a site with each place where the site
/// listens and with each target, and the names on a socket file or an address with all that lead there.
/// </summary>
internal sealed class SiteLines
{
    private readonly Dictionary<string, long> _served = [];
    private readonly Dictionary<string, long> _asked = [];

    /// <summary>What this site would add to those that were taken.</summary>
    public long Of(Site site)
    {
        var (names, served, asked) = (Names(site), Served(site), Asked(site));
        return names * (Math.Max(1, site.Listen.Count) + site.Upstreams.Count)
            + served.Sum(at => names * (_asked.GetValueOrDefault(at) + (asked.Contains(at) ? names : 0)))
            + asked.Sum(at => names * _served.GetValueOrDefault(at));
    }

    public void Take(Site site)
    {
        foreach (var at in Served(site))
        {
            _served[at] = _served.GetValueOrDefault(at) + Names(site);
        }

        foreach (var at in Asked(site))
        {
            _asked[at] = _asked.GetValueOrDefault(at) + Names(site);
        }
    }

    private static long Names(Site site) => Math.Max(1, site.ServerNames.Count);

    private static HashSet<string> Served(Site site) => [.. site.Listen.SelectMany(ReachBuilder.ServedAt)];

    private static HashSet<string> Asked(Site site) => [.. site.Upstreams.SelectMany(ReachBuilder.AskedAt)];
}
