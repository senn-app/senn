using Checkup.Probes;

namespace Checkup.Records;

/// <summary>
/// Findings about files that stay open because nobody could look again, or because we saw the file and only count it. One
/// place can have any number of them, so a visit carries only the first ones. The record of each other one stays open in
/// its file, and a later visit that can look there again finds it.
/// </summary>
internal static class KeptOpen
{
    public static (IReadOnlyList<FindingRecord> Records, IReadOnlyList<Gap> Gaps) Limit(
        IReadOnlyList<FindingRecord> merged,
        Basics? files
    )
    {
        var rootsAlone = files?.RootsAlone ?? new HashSet<string>();
        var onlyCounted = files?.OnlyCounted.ToHashSet() ?? [];
        var tooMany = merged
            .Where(r =>
                r.FindingInfo.Analytic.Uid == SecretWalk.Rule
                && (r.StatusDetail is not null || onlyCounted.Contains(r.Resources[0].Name))
            )
            .GroupBy(r => SecretWalk.PlaceOf(r.Resources[0].Name, rootsAlone))
            .Select(g =>
                (
                    Place: g.Key,
                    Left: g.OrderBy(r => r.FindingInfo.FirstSeenTime) // whoever makes more of them later pushes none out
                        .ThenBy(r => r.Resources[0].Name, StringComparer.Ordinal)
                        .Skip(SecretWalk.MostNamed)
                        .ToList()
                )
            )
            .Where(p => p.Left.Count > 0)
            .OrderBy(p => p.Place, StringComparer.Ordinal)
            .ToList();
        var left = tooMany.SelectMany(p => p.Left).Select(r => r.FindingInfo.Uid).ToHashSet();
        return (
            left.Count == 0 ? merged : [.. merged.Where(r => !left.Contains(r.FindingInfo.Uid))],
            [
                // Of those that we saw another gap says how many there are.
                .. from p in tooMany
                let unseen = p.Left.Count(r => r.StatusDetail is not null)
                where unseen > 0
                select new Gap(
                    $"{unseen} more secret-like files in {p.Place} that others could read on an earlier visit",
                    $"we could not look at them again, and we name only the first {SecretWalk.MostNamed}"
                )
                {
                    OnlyPart = true,
                },
            ]
        );
    }
}
