namespace Checkup.Tests.Support;

/// <summary>The sources of the program, for what only they can show: that nobody else does a thing.</summary>
internal static class Sources
{
    /// <param name="Name">Its place under src/Checkup.</param>
    /// <param name="Text">Without what stands in comments of a whole line.</param>
    public sealed record Source(string Name, string Text);

    public static IReadOnlyList<Source> All()
    {
        var root = Path.GetFullPath(Path.Combine(ChangesTests.Repo(), "src/Checkup"));
        Source[] all =
        [
            .. Directory
                .EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
                .Select(f => (File: f, Name: Path.GetRelativePath(root, f)))
                .Where(f => !f.Name.StartsWith("bin/") && !f.Name.StartsWith("obj/"))
                .Select(f => new Source(
                    f.Name,
                    string.Join('\n', File.ReadLines(f.File).Where(l => !l.TrimStart().StartsWith("//")))
                )),
        ];
        Assert.True(all.Length > 40, $"only {all.Length} files in {root}");
        return all;
    }
}
