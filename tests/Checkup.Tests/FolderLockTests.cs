using System.Runtime.InteropServices;
using Checkup.Records;
using Checkup.Tests.Support;
using Microsoft.Win32.SafeHandles;

namespace Checkup.Tests;

/// <summary>
/// A program that another thread starts has a copy of every open file between fork and exec. The copy is of the same open
/// file, so it keeps a lock that only closing the file would let go of.
/// </summary>
public sealed class FolderLockTests
{
    [Fact]
    public void TakeNowGetsTheFolderWhileACopyOfTheLetGoTakeHandleIsOpen() =>
        TakeNowGetsTheFolderAgain(folder => FolderLock.Take(folder));

    [Fact]
    public void TakeNowGetsTheFolderWhileACopyOfTheLetGoTakeNowHandleIsOpen() =>
        TakeNowGetsTheFolderAgain(folder => Assert.IsAssignableFrom<IDisposable>(FolderLock.TakeNow(folder)));

    [Fact]
    public void WorksLeavesTheFolderFreeWhileACopyOfItsOwnHandleIsOpen()
    {
        using var tree = TempTree.OnlyOurs();
        SafeFileHandle? copy = null;
        try
        {
            FolderLock.Holding.Value = () => copy = CopyOf(tree.Root);
            Assert.True(FolderLock.Works(tree.Root));
        }
        finally
        {
            FolderLock.Holding.Value = null;
        }

        using var open = Assert.IsType<SafeFileHandle>(copy);
        using var again = FolderLock.TakeNow(tree.Root);
        Assert.NotNull(again);
    }

    [Fact]
    public void LettingGoTwiceDoesNoHarm()
    {
        using var tree = TempTree.OnlyOurs();
        var taken = FolderLock.Take(tree.Root);
        taken.Dispose();
        taken.Dispose();

        using var again = FolderLock.TakeNow(tree.Root);
        Assert.NotNull(again);
    }

    [Fact]
    public async Task LettingGoFromTwoThreadsAtOnceDoesNoHarm()
    {
        using var tree = TempTree.OnlyOurs();
        for (var round = 0; round < 200; round++)
        {
            var taken = FolderLock.Take(tree.Root);
            var ct = TestContext.Current.CancellationToken;
            await Task.WhenAll(Task.Run(taken.Dispose, ct), Task.Run(taken.Dispose, ct));

            using var again = FolderLock.TakeNow(tree.Root);
            Assert.NotNull(again);
        }
    }

    private static void TakeNowGetsTheFolderAgain(Func<string, IDisposable> take)
    {
        using var tree = TempTree.OnlyOurs();
        var taken = take(tree.Root);
        using var copy = CopyOf(tree.Root);
        taken.Dispose();

        using var again = FolderLock.TakeNow(tree.Root);
        Assert.NotNull(again);
    }

    /// <summary>A copy of the one file that the folder lock holds, like the one a child has.</summary>
    private static SafeFileHandle CopyOf(string folder)
    {
        var copy = Native.dup(NumberOf(folder));
        Assert.True(copy >= 0);
        return new SafeFileHandle(copy, ownsHandle: true);
    }

    private static int NumberOf(string folder)
    {
        var wanted = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        foreach (var entry in Directory.EnumerateFileSystemEntries("/proc/self/fd"))
        {
            if (
                new FileInfo(entry).LinkTarget is { } target
                && Path.TrimEndingDirectorySeparator(target) == wanted
                && int.TryParse(Path.GetFileName(entry), out var number)
            )
            {
                return number;
            }
        }

        throw new Xunit.Sdk.XunitException($"no open descriptor for {folder}");
    }

    private static class Native
    {
        [DllImport("libc", SetLastError = true)]
        internal static extern int dup(int file);
    }
}
