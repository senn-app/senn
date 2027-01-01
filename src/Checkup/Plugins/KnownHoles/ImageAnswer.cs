using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Checkup.Redact;

namespace Checkup.Plugins.KnownHoles;

/// <summary>What is left of Trivy's answer about one image.</summary>
/// <param name="OddWord">It rated some with a word that we do not know. They are among the others.</param>
/// <param name="NoUpdates">The system in the image gets no more updates.</param>
/// <param name="NothingToSearch">It found nothing in the image that it knows how to search. That is not the same as no holes.</param>
internal sealed partial record ImageAnswer(
    int CriticalFix,
    int CriticalNoFix,
    int HighFix,
    int HighNoFix,
    int Other,
    IReadOnlyList<Hole> Worst,
    bool OddWord,
    bool NoUpdates,
    bool NothingToSearch
)
{
    private const int OurForm = 2,
        Shown = 3,
        LongestVersion = 80;
    private const int Critical = 2,
        High = 1,
        Milder = 0,
        Odd = -1;

    /// <summary>null: this is no answer about this image, and it says nothing about its holes.</summary>
    public static ImageAnswer? Read(ReadOnlySpan<byte> json, string imageId)
    {
        WireAnswer? answer;
        try
        {
            answer = JsonSerializer.Deserialize(json, TrivyJson.Default.WireAnswer);
        }
        catch (JsonException)
        {
            return null;
        }
        if (answer is not { SchemaVersion: OurForm, Metadata: { } about } || about.ImageID != imageId)
        {
            return null;
        }

        // One hole can be in many packages. It is one hole, as severe as the worst of its lines.
        var searched = (answer.Results ?? []).OfType<WireResult>().ToList();
        var holes = searched
            .SelectMany(r => r.Vulnerabilities ?? [])
            .OfType<WireHole>()
            .GroupBy(h => h.VulnerabilityID ?? "", StringComparer.Ordinal)
            .Select(g => (Id: g.Key, Severity: g.Max(Severity), HasFix: g.Any(HasFix), Lines: g))
            .ToList();
        int Count(int severity, bool hasFix) => holes.Count(h => h.Severity == severity && h.HasFix == hasFix);
        var worst = holes
            .Where(h => h.Severity >= High)
            .OrderByDescending(h => h.HasFix)
            .ThenByDescending(h => h.Severity)
            .ThenByDescending(h => Number(h.Id))
            .ThenBy(h => h.Id, StringComparer.Ordinal)
            .Take(Shown);
        return new ImageAnswer(
            Count(Critical, true),
            Count(Critical, false),
            Count(High, true),
            Count(High, false),
            holes.Count(h => h.Severity < High),
            [.. worst.Select(h => Named(h.Id, h.Lines.Where(l => HasFix(l) == h.HasFix)))],
            holes.Any(h => h.Lines.Any(l => Severity(l) == Odd)),
            about.OS?.EOSL == true,
            searched.Count == 0
        );
    }

    private static int Severity(WireHole hole) =>
        hole.Severity switch
        {
            "CRITICAL" => Critical,
            "HIGH" => High,
            "MEDIUM" or "LOW" or "UNKNOWN" => Milder,
            _ => Odd,
        };

    private static bool HasFix(WireHole hole) => !string.IsNullOrWhiteSpace(hole.FixedVersion);

    private static Hole Named(string id, IEnumerable<WireHole> lines)
    {
        var line = lines
            .OrderBy(l => l.PkgName, StringComparer.Ordinal)
            .ThenBy(l => l.InstalledVersion, StringComparer.Ordinal)
            .ThenBy(l => l.FixedVersion, StringComparer.Ordinal)
            .First();
        return new Hole(
            LooksLikeAnId().IsMatch(id) ? id : "other",
            PlainText.Name(line.PkgName ?? ""),
            Whole(line.InstalledVersion),
            HasFix(line) ? Whole(line.FixedVersion) : null
        );
    }

    /// <summary>A version that we would have to change is left out. In another form it would be a wrong one.</summary>
    private static string Whole(string? version) =>
        version is { Length: <= LongestVersion }
        && PlainText.OneLine(version) == version
        && Scrubber.Scrub(version).Text == version
            ? version
            : "";

    /// <summary>Only so that the same list gives the same three: the newest number first, and an id of another kind after those.</summary>
    private static (int Year, long Number) Number(string id) =>
        Cve().Match(id) is { Success: true } m
            ? (
                int.Parse(m.Groups[1].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture),
                long.Parse(m.Groups[2].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture)
            )
            : (-1, -1);

    [GeneratedRegex(@"\ACVE-([0-9]{4})-([0-9]{1,15})\z", RegexOptions.CultureInvariant, 250)]
    private static partial Regex Cve();

    [GeneratedRegex(@"\A(?=[A-Za-z-]*[0-9])[A-Za-z][A-Za-z0-9-]{0,39}\z", RegexOptions.CultureInvariant, 250)]
    private static partial Regex LooksLikeAnId();
}
