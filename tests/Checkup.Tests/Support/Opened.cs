using System.Runtime.InteropServices;

namespace Checkup.Tests.Support;

/// <summary>Asks the kernel whether somebody opened a file. A look at what came out of it would not tell.</summary>
internal sealed class Opened : IDisposable
{
    private const int DoNotHang = 0x800,
        AnOpening = 0x20;

    private readonly int _watch = inotify_init1(DoNotHang);

    /// <param name="path">For a link, what it leads to is watched.</param>
    public Opened(string path) =>
        Assert.True(inotify_add_watch(_watch, path, AnOpening) > 0, "the file cannot be watched");

    /// <summary>Whether it was opened since the last time that we asked.</summary>
    public bool Was() => read(_watch, new byte[4096], 4096) > 0;

    public void Dispose() => _ = close(_watch);

    [DllImport("libc")]
    private static extern int inotify_init1(int flags);

    [DllImport("libc")]
    private static extern int inotify_add_watch(int watch, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, uint what);

    [DllImport("libc")]
    private static extern nint read(int file, byte[] into, nint most);

    [DllImport("libc")]
    private static extern int close(int file);
}
