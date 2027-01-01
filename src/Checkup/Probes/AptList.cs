using System.Text.RegularExpressions;

namespace Checkup.Probes;

/// <summary>
/// The answer of "apt list -a --upgradable": the updates that wait, and how many lines we could not read. A package has
/// one block, with an empty line behind it, and in it every version that apt knows, the newest first:
/// <code>
/// tool/stable 1.2 amd64 [upgradable from: 1.0]
/// tool/stable-security 1.1 amd64
/// tool/now 1.0 amd64 [installed,upgradable to: 1.2]
/// </code>
/// A fix waits when any version that is newer than the installed one is from an archive for security. Not only the one
/// with the mark counts, which is what apt would take: that one holds the fixes of those below it, and a fix above it,
/// where somebody made apt prefer an older version, waits all the same. What stands below the installed one says nothing.
/// </summary>
internal sealed partial record AptList(IReadOnlyList<Waits> Waiting, int Unread)
{
    public static AptList Read(string answer)
    {
        var waiting = new List<Waits>();
        var unread = 0;
        var block = new List<Version?>();
        foreach (var line in answer.Split('\n').Append(""))
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                var (waits, others) = Update(block);
                waiting.AddRange(waits is null ? [] : [waits]);
                unread += others;
                block.Clear();
            }
            else if (
                !line.StartsWith("Listing...", StringComparison.Ordinal)
                && !line.StartsWith("N: ", StringComparison.Ordinal)
            )
            {
                block.Add(Version.Read(line));
            }
        }

        return new AptList(waiting, unread);
    }

    /// <summary>A block without the installed version, or without a newer one that apt would take, is one we cannot read.</summary>
    private static (Waits? Waits, int Unread) Update(List<Version?> block)
    {
        var at = block.FindIndex(v => v is { IsInstalled: true });
        if (at < 0)
        {
            return (null, block.Count);
        }

        var installed = block[at]!;
        var above = block[..at].OfType<Version>().Where(v => v.Package == installed.Package).ToList();
        // A package that was built again can be there twice with one number. Then the installed one is no older than the other.
        var newer = above.Where(v => v.Number != installed.Number).ToList();
        if (!newer.Any(v => v.IsNext))
        {
            return (null, block.Count);
        }

        // Another package in the same block, or a second start of one, is no older version of this one.
        var below = block[(at + 1)..]
            .Count(v => v is { IsInstalled: false, IsNext: false } && v.Package == installed.Package);
        return (
            new Waits(installed.Package, [.. newer.SelectMany(v => v.Archives.Split(',')).Distinct()]),
            block.Count - above.Count - 1 - below
        );
    }

    /// <summary>One line, and the only place that knows what one looks like.</summary>
    private sealed partial record Version(string Package, string Archives, string Number, string Mark)
    {
        /// <summary>
        /// The package, a "/", the archives that have this version, its number, the kind of processor, and sometimes a mark.
        /// The name of an archive comes from its owner: it can be empty, and nothing forbids a space in it.
        /// </summary>
        [GeneratedRegex(
            @"\A(?<package>[^/\s]+)/(?<archives>[^\[]*) (?<number>[^\s\[\]]+) [^\s\[\]]+( \[(?<mark>[^\]]+)\])?\z",
            RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture
        )]
        private static partial Regex Shape { get; }

        public static Version? Read(string line) =>
            Shape.Match(line) is { Success: true, Groups: var its }
                ? new Version(its["package"].Value, its["archives"].Value, its["number"].Value, its["mark"].Value)
                : null;

        public bool IsInstalled => Mark == "installed" || Mark.StartsWith("installed,", StringComparison.Ordinal);

        /// <summary>The version that an update would bring.</summary>
        public bool IsNext => Mark.StartsWith("upgradable from: ", StringComparison.Ordinal);
    }
}

/// <summary>A package that waits, and the archives that have a version newer than the installed one.</summary>
internal sealed record Waits(string Package, IReadOnlyList<string> Archives)
{
    public bool IsSecurity => Archives.Any(PackageLists.IsForSecurity);
}
