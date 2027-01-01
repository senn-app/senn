using System.Diagnostics;
using Checkup.Probes;
using Checkup.Tests.Support;

namespace Checkup.Tests;

/// <summary>The layout of what the system hands over is written out by hand, so this has to run on each architecture.</summary>
public class FolderNamesTests
{
    private static List<FolderNames.Entry> Names(string folder) =>
        [.. FolderNames.In(folder).OrderBy(e => e.Name, StringComparer.Ordinal)];

    [Fact]
    public void TheyAreThoseThatDotNetSees()
    {
        using var tree = new TempTree();
        foreach (var name in new[] { "file", ".hidden", "b\u00fccher/x", "\ufffd", new string('n', 255) })
        {
            tree.Add("a/" + name);
        }

        for (var i = 0; i < 2_000; i++) // more than the system hands over at once
        {
            tree.Add($"a/z{i}{new string('z', i % 200)}");
        }

        tree.Link("a/link", "/nonexistent");
        var a = Path.Combine(tree.Root, "a");
        var found = Names(a);
        Assert.Equal(2_006, found.Count);
        Assert.Equal(
            new DirectoryInfo(a).GetFileSystemInfos().Select(e => e.Name).Order(StringComparer.Ordinal),
            found.Select(e => e.Name)
        );
        Assert.DoesNotContain(found, e => e.IsOdd); // U+FFFD is a name like others, when somebody wrote it
        // A disk may tell no kinds at all. Then everything may hold something.
        Assert.All(["b\u00fccher", "link"], name => Assert.True(found.Single(e => e.Name == name).MayHold));
        Assert.Single(found.Select(e => e.MayHold && e.Name is not ("b\u00fccher" or "link")).Distinct());
    }

    [Fact]
    public void ANameThatIsNotUtf8IsOdd()
    {
        using var tree = new TempTree();
        var a = Path.GetDirectoryName(tree.Add("a/plain"))!;
        void Shell(string script)
        {
            using var sh = Process.Start(new ProcessStartInfo("sh", ["-c", script]) { WorkingDirectory = a })!;
            sh.WaitForExit();
            Assert.Equal(0, sh.ExitCode);
        }
        Shell("mkdir $(printf 'M\\374ller'); ln -s / $(printf 'N\\374ller')");
        var found = Names(a);
        Shell("rm -r M* N*"); // .NET could not delete them
        Assert.Equal([new("M\ufffdller", true), new("N\ufffdller", true)], found.Where(e => e.IsOdd));
        Assert.Equal(["M\ufffdller", "N\ufffdller", "plain"], found.Select(e => e.Name));
    }

    /// <summary>What is no folder any more is not empty, and not gone. Only what is not there is.</summary>
    [Fact]
    public void WhatCannotBeReadIsAnError()
    {
        using var tree = new TempTree();
        var file = tree.Add("a/file");
        tree.Link("link", "a");
        var link = Path.Combine(tree.Root, "link");
        Assert.Throws<DirectoryNotFoundException>(() => Names(Path.Combine(tree.Root, "none")));
        Assert.Throws<IOException>(() => Names(file));
        Assert.Throws<IOException>(() => Names(link)); // and we do not follow it
    }

    [Fact]
    public void AFolderThatNobodyMayReadIsAnErrorToo()
    {
        TempTree.NotAsRoot();
        using var tree = new TempTree();
        var a = Path.GetDirectoryName(tree.Add("a/file"))!;
        File.SetUnixFileMode(a, UnixFileMode.None);
        var error = Record.Exception(() => Names(a));
        File.SetUnixFileMode(a, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Assert.IsType<UnauthorizedAccessException>(error);
    }

    /// <summary>A visit that stops in the middle leaves no folder open.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    public void ItIsClosedAlsoWhenNobodyReadsToTheEnd(int read)
    {
        using var tree = new TempTree();
        for (var i = 0; i < 10; i++)
        {
            tree.Add($"a/{i}");
        }

        var a = Path.Combine(tree.Root, "a");
        bool IsOpen() => new DirectoryInfo("/proc/self/fd").GetFileSystemInfos().Any(f => f.LinkTarget == a);
        using (var names = FolderNames.In(a).GetEnumerator())
        {
            Assert.True(names.MoveNext());
            Assert.True(IsOpen());
        }

        Assert.False(IsOpen());
        Assert.Equal(Math.Min(read, 10), FolderNames.In(a).Take(read).Count());
        Assert.False(IsOpen());
    }
}
