namespace Checkup.Probes;

/// <summary>What apt keeps in its folder of lists: the lists, and beside those of an archive a file that says whose they are.</summary>
internal static class PackageLists
{
    public const string Origin = "Origin:";

    private static readonly string[] About = ["_InRelease", "_Release"];

    /// <summary>A list has this word in its name, packed or not.</summary>
    public static bool IsList(string file) => file.Contains("_Packages", StringComparison.Ordinal);

    public static bool IsAbout(string file) => Array.Exists(About, e => file.EndsWith(e, StringComparison.Ordinal));

    /// <summary>Whether the archive of this name holds what closes a hole, and nothing else.</summary>
    public static bool IsForSecurity(string suite) => suite.EndsWith("-security", StringComparison.Ordinal);

    /// <summary>What the name of this file and those of its lists begin with.</summary>
    public static string Start(string about) => about[..(about.LastIndexOf('_') + 1)];

    public static string? Field(IEnumerable<string> about, string name) =>
        about.FirstOrDefault(l => l.StartsWith(name, StringComparison.Ordinal))?[name.Length..].Trim();
}
