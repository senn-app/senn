using System.Diagnostics;
using Checkup.Probes;
using Checkup.Tests.Support;

namespace Checkup.Tests;

public class FileStatTests
{
    [Fact]
    public void MatchesCoreutils()
    {
        using var tree = new TempTree();
        var path = tree.Add("a.txt", "x", (UnixFileMode)0b110_100_000);
        Assert.True(FileStat.TryGet(path, out var uid, out var gid, out var mode, out var time));

        using var stat = Process.Start(
            new ProcessStartInfo("stat", ["-c", "%u %g %a %Y", path]) { RedirectStandardOutput = true }
        )!;
        var said = stat.StandardOutput.ReadToEnd().Trim();
        Assert.Equal(said, $"{uid} {gid} {Convert.ToString((int)mode, 8)} {time.ToUnixTimeSeconds()}");
        Assert.EndsWith($" 640 {time.ToUnixTimeSeconds()}", said);
    }

    [Fact]
    public void DoesNotFollowLinks()
    {
        using var tree = new TempTree();
        var target = tree.Add("secret", "x");
        var link = Path.Combine(tree.Root, "link");
        File.CreateSymbolicLink(link, target);
        Assert.True(FileStat.TryGet(link, out _, out _, out var mode, out _));
        Assert.Equal("777", Convert.ToString((int)mode, 8)); // a link's own mode on Linux
    }

    [Fact]
    public void MissingFileIsFalse() => Assert.False(FileStat.TryGet("/nonexistent/x", out _, out _, out _, out _));
}
