using System.Runtime.InteropServices;
using System.Text;
using System.Text.Unicode;
using Microsoft.Win32.SafeHandles;

namespace Checkup.Probes;

/// <summary>
/// The names in a folder, one after the other. .NET asks the system about each link while it lists a folder, and about every
/// entry whose kind we want to know. A folder can have millions of them, and we look at only a few. It also does not say
/// which names are not valid UTF-8.
/// </summary>
internal static class FolderNames
{
    /// <param name="IsOdd">It is not valid UTF-8. Then Name has U+FFFD in it, and leads to nothing or to something else.</param>
    /// <param name="MayHold">A folder or a link, or the disk does not say what it is. Otherwise nothing can be in it.</param>
    internal readonly record struct Entry(string Name, bool IsOdd = false, bool MayHold = true);

    // struct dirent of glibc on 64 bits, from bits/dirent.h. It is the same on x64 and on ARM.
    private const int KindAt = 18,
        NameAt = 19;

    // d_type, from dirent.h.
    private const byte Unknown = 0,
        Folder = 4,
        Link = 10;

    /// <summary>
    /// In the order of the disk. Whoever stops in between closes the folder. Where a link has taken the place of the folder
    /// since somebody looked at it, that is an error, and we do not follow it. A link further up we would follow.
    /// </summary>
    public static IEnumerable<Entry> In(string folder)
    {
        var file = Libc.open(folder, Libc.ReadOnly | Libc.OnlyAFolder | Libc.NotThroughALink | Libc.NotInChildren);
        if (file < 0)
        {
            throw Failed(folder);
        }

        var open = Libc.fdopendir(file); // from here on closedir closes both
        if (open == 0)
        {
            var failed = Failed(folder);
            new SafeFileHandle(file, ownsHandle: true).Dispose();
            throw failed;
        }

        try
        {
            while (Next(open, folder) is { } entry)
            {
                if (entry.Name is not ("." or ".."))
                {
                    yield return entry;
                }
            }
        }
        finally
        {
            Libc.closedir(open);
        }
    }

    private static unsafe Entry? Next(nint open, string folder)
    {
        var entry = (byte*)Libc.readdir(open);
        if (entry is null)
        {
            return Marshal.GetLastPInvokeError() == 0 ? null : throw Failed(folder);
        }

        var name = MemoryMarshal.CreateReadOnlySpanFromNullTerminated(entry + NameAt);
        return new(Encoding.UTF8.GetString(name), !Utf8.IsValid(name), entry[KindAt] is Unknown or Folder or Link);
    }

    private static Exception Failed(string folder) =>
        Marshal.GetLastPInvokeError() switch
        {
            Libc.NotThere => new DirectoryNotFoundException(folder),
            Libc.NotAllowed or Libc.NotPermitted => new UnauthorizedAccessException(folder),
            var error => new IOException($"{folder}: error {error}"),
        };
}
