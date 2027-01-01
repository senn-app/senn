using Checkup.Redact;

namespace Checkup.Probes;

/// <summary>
/// The archives beside the system's own that do not say which of their updates close a hole, such as Docker's. Beside its
/// lists each archive has a file that says whose it is. An archive counts as one of these only when that file is there and
/// names somebody else, and when no other archive goes by the same name: neither the system's own, nor one that has a part
/// for security. In doubt it is none of these.
/// </summary>
internal sealed class OtherArchives
{
    private const string Suite = "Suite:",
        Unnamed = "unknown"; // what apt calls an archive that gives itself no name

    private readonly HashSet<string> _hosts = [],
        _suites = [];

    private sealed record Archive(string Host, string? Origin, string Suite);

    /// <param name="folder">Where apt keeps the lists.</param>
    /// <param name="system">What the system calls itself. An archive of that name has to be there, or we do not know which is the system's.</param>
    /// <param name="family">The same, and the systems it is made from.</param>
    public static OtherArchives In(string folder, string? system, HashSet<string> family)
    {
        var all = new List<Archive>();
        try
        {
            foreach (var path in Directory.EnumerateFiles(folder).Where(PackageLists.IsAbout))
            {
                var about = RegularFile.ReadLines(path);
                all.Add(
                    new Archive(
                        HostOf(Path.GetFileName(path)),
                        PackageLists.Field(about, PackageLists.Origin),
                        PackageLists.Field(about, Suite) ?? Unnamed
                    )
                );
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new OtherArchives();
        }

        if (system is null || !all.Exists(a => string.Equals(a.Origin, system, StringComparison.OrdinalIgnoreCase)))
        {
            return new OtherArchives();
        }

        // Ubuntu's extended support calls itself UbuntuESM.
        bool IsOwn(Archive a) =>
            a.Origin is { } origin && family.Any(f => origin.StartsWith(f, StringComparison.OrdinalIgnoreCase));
        var telling = all.Where(a => PackageLists.IsForSecurity(a.Suite)).ToList();
        bool Tells(Archive a) => telling.Exists(t => t.Host == a.Host || t.Origin is not null && t.Origin == a.Origin);

        var silent = all.ToLookup(a => !IsOwn(a) && !Tells(a));
        var others = new OtherArchives();
        others._hosts.UnionWith(silent[true].Select(a => a.Host));
        others._hosts.ExceptWith(silent[false].Select(a => a.Host));
        others._hosts.Remove(""); // a folder of the server itself
        others._suites.UnionWith(silent[true].Select(a => a.Suite));
        others._suites.ExceptWith(silent[false].Select(a => a.Suite));
        return others;
    }

    /// <summary>As pro names an archive. Two behind one address, on a mirror for example, cannot be told apart.</summary>
    public bool HasHost(string? host) => host is not null && _hosts.Contains(host);

    /// <summary>As apt names an archive. Docker's for Ubuntu goes by the name of Ubuntu's own, and Docker's for Debian does not.</summary>
    public bool HasSuite(string suite) => _suites.Contains(suite);

    /// <summary>"download.docker.com_linux_debian_dists_trixie_InRelease": the address, with "_" for each "/".</summary>
    private static string HostOf(string file) => file.Split('_', 2)[0].Split(':', 2)[0];

    /// <summary>What a gap about packages has before the name of each.</summary>
    internal const string Package = "package/";

    /// <summary>What nobody told us about the updates of these packages. There is no rule for it, so no finding rests on it.</summary>
    public static IReadOnlyList<Gap> Untold(IEnumerable<string> packages) =>
        packages.Distinct().Order(StringComparer.Ordinal).Select(PlainText.Name).ToList() is { Count: > 0 } names
            ?
            [
                new Gap(
                    WhatIsUntold(names),
                    "it comes from another archive than the system's own, and that one does not say"
                )
                {
                    Subjects = [.. names.Select(n => Package + n)],
                    Standing = true,
                },
            ]
            : [];

    /// <summary>The view writes it once more, with marks around the names: a package can be called like one of our words.</summary>
    internal static string WhatIsUntold(IEnumerable<string> names) =>
        $"whether an update for {SightOf.Some([.. names])} closes a known hole";
}
