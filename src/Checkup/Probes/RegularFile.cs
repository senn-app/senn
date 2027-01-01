using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Checkup.Probes;

/// <summary>
/// The way to read a file of the server. A pipe would hold us up for ever and a device never ends, so both are
/// refused, as is a file that is larger than what it should be.
/// </summary>
internal static class RegularFile
{
    public const long Usual = 4 << 20;

    /// <summary>
    /// Opened once, and looked at as it is open. So what we read is what we checked, even when the name leads elsewhere by
    /// now. Throws an IOException or an UnauthorizedAccessException when it cannot be read.
    /// </summary>
    /// <param name="beforeOpen">For a test: called between the look at the name and the opening.</param>
    public static FileStream Open(string path, long max = Usual, Action? beforeOpen = null)
    {
        path = Path.GetFullPath(path); // as .NET takes it everywhere else
        if (!Path.Exists(path))
        {
            throw new FileNotFoundException();
        }

        if (!FileStat.IsRegular(path)) // before it is opened, because opening a device can already do something
        {
            throw new IOException("not a regular file");
        }

        beforeOpen?.Invoke();
        var held = Libc.open(path, Libc.ReadOnly | Libc.NotInChildren | Libc.DoNotHang);
        if (held < 0)
        {
            throw new UnauthorizedAccessException();
        }

        var file = new SafeFileHandle(held, ownsHandle: true);
        if (FileStat.Behind(file) is not { IsRegular: true })
        {
            file.Dispose();
            throw new IOException("not a regular file");
        }

        var stream = new FileStream(file, FileAccess.Read, bufferSize: 0);
        if (stream.Length <= max)
        {
            return stream;
        }

        stream.Dispose();
        throw new IOException("larger than we read");
    }

    /// <summary>All of it, or what Open throws. A file that grows while we read it is refused too.</summary>
    public static byte[] ReadBytes(string path, long max = Usual)
    {
        using var file = Open(path, max);
        var all = new MemoryStream((int)Math.Min(file.Length, Array.MaxLength));
        var part = new byte[Math.Clamp(file.Length + 1, 4096, 64 * 1024)];
        while (file.Read(part) is > 0 and var n)
        {
            if (all.Length + n > max)
            {
                throw new IOException("larger than we read");
            }

            all.Write(part, 0, n);
        }
        return all.ToArray();
    }

    public static string ReadText(string path, long max = Usual)
    {
        using var reader = new StreamReader(new MemoryStream(ReadBytes(path, max)), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    public static string[] ReadLines(string path) => ReadText(path).Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
}
