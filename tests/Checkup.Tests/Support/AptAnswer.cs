namespace Checkup.Tests.Support;

/// <summary>What "apt list -a --upgradable" prints: a block for each package that waits, and in it all versions, the newest first.</summary>
internal static class AptAnswer
{
    public const string Head = "Listing...\n";

    /// <summary>One package that waits.</summary>
    /// <param name="archives">Those that have the newest version.</param>
    /// <param name="between">Those that have a version between the newest and what is installed.</param>
    /// <param name="older">Those that have a version older than what is installed.</param>
    public static string Waits(
        string package,
        string archives = "stable",
        string? between = null,
        string? older = null,
        string arch = "amd64"
    ) =>
        $"{package}/{archives} 1.9 {arch} [upgradable from: 1.5]\n"
        + (between is null ? "" : $"{package}/{between} 1.7 {arch}\n")
        + $"{package}/now 1.5 {arch} [installed,upgradable to: 1.9]\n"
        + (older is null ? "" : $"{package}/{older} 1.2 {arch}\n")
        + "\n";

    /// <summary>So many that have nothing to do with security.</summary>
    public static string Many(int count) => string.Concat(Enumerable.Range(0, count).Select(i => Waits($"lib{i}")));
}
