using Checkup.Plugins.KnownHoles;

namespace Checkup.Run;

/// <summary>A program that looks for known holes in one image.</summary>
/// <param name="Program">The file name its path must end in.</param>
/// <param name="VersionArgv">Asks which version it is, and how old its lists are.</param>
/// <param name="ScanArgv">Looks at one image. "{image}" is the last argument.</param>
/// <param name="Extras">More arguments for a scan, by a fixed word. They have no placeholder.</param>
/// <param name="DoneCodes">The exit codes that mean it ran to its end.</param>
/// <param name="OldestWeRead">We do not know the answers of a version before this one.</param>
/// <param name="ListFiles">Every file it reads in the folder of the lists, also the small ones about a list. Nobody else may be able to change one, and a scan needs them all.</param>
public sealed record ScanProgram(
    string Id,
    string Program,
    string[] VersionArgv,
    string[] ScanArgv,
    IReadOnlyDictionary<string, string[]> Extras,
    IReadOnlyDictionary<string, string> FixedEnv,
    IReadOnlyList<int> DoneCodes,
    Version OldestWeRead,
    IReadOnlyList<string> ListFiles
)
{
    /// <summary>Files that a scan can do without, each with the extra it needs for that.</summary>
    public IReadOnlyDictionary<string, string> DoesWithout { get; init; } = new Dictionary<string, string>();
}

/// <summary>
/// Every program that can be started on an image. As in CommandTable, no flag, setting or environment variable adds one.
/// A row with a mistake is refused when the table is built.
/// </summary>
public static class ScanTable
{
    /// <summary>The id of one image. Always a whole argument, and the last one.</summary>
    public const string ImagePlaceholder = "{image}";

    /// <summary>The folder with the lists of known holes. Always a whole argument, after --cache-dir.</summary>
    public const string ListPlaceholder = "{list}";

    public static IReadOnlyList<ScanProgram> All { get; } = Of(TrivyRow.Row());

    /// <summary>The rows as they are. Throws when one is wrong: that is a mistake of ours, and no server can cause it.</summary>
    internal static IReadOnlyList<ScanProgram> Of(params IReadOnlyList<ScanProgram> rows) =>
        rows.Select(r => (r.Id, Why: Mistake(r))).FirstOrDefault(r => r.Why is not null) is { Why: { } why } wrong
            ? throw new ArgumentException($"{wrong.Id}: {why}")
            : rows;

    private static string? Mistake(ScanProgram row)
    {
        if (row.ScanArgv is not [.. var before, ImagePlaceholder] || before.Any(a => a.Contains(ImagePlaceholder)))
        {
            return "the image must be the last argument of a scan, and only there";
        }

        if (!NamesTheLists(before) || !NamesTheLists(row.VersionArgv))
        {
            return "the lists must be named once in each command, after --cache-dir";
        }

        if (
            before.Concat(row.VersionArgv).Any(a => a != ListPlaceholder && a.Contains('{'))
            || row.Extras.Values.Any(e => e.Any(a => a.Contains('{')))
        )
        {
            return "there is a placeholder where none may be";
        }

        if (row.Extras.Values.Any(e => e.Length == 0))
        {
            return "an extra is empty";
        }

        if (row.Extras.Values.Append(before).Any(a => TakesTheNext(a[^1])))
        {
            return "a switch before the image could take the image for its value. Write it with =, or not at the end";
        }

        if (row.DoesWithout.Any(d => !row.ListFiles.Contains(d.Key) || !row.Extras.ContainsKey(d.Value)))
        {
            return "it does without a file or with an extra that the row does not name";
        }

        return row.ListFiles.Count > 0 && row.ListFiles.All(IsInside)
            ? null
            : "the files of the lists must be named, each by its place in the folder";
    }

    private static bool NamesTheLists(string[] argv) =>
        argv.Count(a => a.Contains(ListPlaceholder)) == 1
        && Array.IndexOf(argv, ListPlaceholder) is > 0 and var at
        && argv[at - 1] == "--cache-dir";

    private static bool TakesTheNext(string argument) => argument.StartsWith('-') && !argument.Contains('=');

    private static bool IsInside(string file) => file.Split('/').All(part => part is not ("" or "." or ".."));
}
