using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Checkup;

/// <summary>
/// Every call into the system's library, each with the reason why .NET is not enough. The numbers here are the same on every
/// architecture, but for the two that say so. OpenSSL is another library, see Crypto/OpenSsl.cs.
/// </summary>
internal static partial class Libc
{
    // errno, from asm-generic/errno.h.
    public const int NotPermitted = 1,
        NotThere = 2,
        Interrupted = 4,
        NobodyThere = 6, // ENXIO: a pipe that nobody reads
        WouldBlock = 11,
        NotAllowed = 13,
        InUse = 16, // EBUSY: also a file that is a mount
        IsThere = 17,
        NoFolder = 20,
        ItIsAFolder = 21,
        DiskFull = 28,
        DiskOnlyForReading = 30,
        ReaderLeft = 32, // EPIPE
        NameTooLong = 36,
        TooManyLinks = 40, // ELOOP: also a link where none may be
        NoSuchAttribute = 61,
        NotSupported = 95,
        ShareFull = 122; // EDQUOT

    // fcntl.h
    public const int ReadOnly = 0,
        WriteOnly = 1,
        New = 0x40 | 0x80, // O_CREAT and O_EXCL: it is made, or the call fails
        NotOurTerminal = 0x100, // O_NOCTTY
        DoNotHang = 0x800, // O_NONBLOCK
        NotInChildren = 0x80000, // O_CLOEXEC
        OnlyThePlace = 0x200000; // O_PATH: it can be looked at and walked on from, and nothing happens to it

    /// <summary>O_NOFOLLOW, and O_DIRECTORY. With the number of another architecture the system says nothing and follows the link.</summary>
    public static readonly int NotThroughALink = HasNumbersOfItsOwn ? 0x8000 : 0x20000,
        OnlyAFolder = HasNumbersOfItsOwn ? 0x4000 : 0x10000;

    private static bool HasNumbersOfItsOwn =>
        RuntimeInformation.ProcessArchitecture is Architecture.Arm64 or Architecture.Arm or Architecture.Ppc64le;

    // For fcntl.
    public const int WhetherInChildren = 1, // F_GETFD, and 1 in its answer says no
        HowItIsOpen = 3, // F_GETFL
        ACopy = 1030; // F_DUPFD_CLOEXEC

    /// <summary>.NET says who we are only by name.</summary>
    [LibraryImport("libc")]
    public static partial uint geteuid();

    /// <summary>.NET does not say who owns a file. statx has one layout on every architecture, unlike stat, and does not open the file.</summary>
    [LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int statx(int folder, string path, int flags, uint mask, [Out] byte[] facts);

    /// <summary>The same for a file that is open already: what we check is then what we read.</summary>
    [LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int statx(SafeFileHandle file, string path, int flags, uint mask, [Out] byte[] facts);

    /// <summary>.NET does not know access lists. They are attributes of a file. Without room for the content it only tells the length.</summary>
    [LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint getxattr(string path, string name, nint content, nint room);

    /// <summary>.NET opens no folder, which a lock needs, and it hangs on a pipe that nobody writes to.</summary>
    [LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int open(string path, int flags);

    /// <summary>The same for a folder that is open.</summary>
    [LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint fgetxattr(SafeFileHandle file, string name, nint content, nint room);

    /// <summary>.NET asks about what it lists, see Probes/FolderNames.cs. This one, and the next two, give the names alone.</summary>
    [LibraryImport("libc", SetLastError = true)]
    public static partial nint fdopendir(int folder);

    /// <summary>0 at the end, and also when it fails. Then there is an error too: SetLastError takes away an older one before each call.</summary>
    [LibraryImport("libc", SetLastError = true)]
    public static partial nint readdir(nint folder);

    [LibraryImport("libc")]
    public static partial int closedir(nint folder);

    /// <summary>
    /// .NET knows files only by their whole path, and another account can lead a part of that elsewhere between two calls.
    /// This one, and the next three, start in a folder that is open already.
    /// </summary>
    [LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int openat(SafeFileHandle folder, string name, int flags, uint mode);

    [LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int renameat(SafeFileHandle from, string name, SafeFileHandle to, string newName);

    [LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int unlinkat(SafeFileHandle folder, string name, int flags);

    /// <summary>Without a name: of the link that is open itself.</summary>
    [LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint readlinkat(SafeFileHandle link, string name, [Out] byte[] target, nint room);

    /// <summary>Where a path really ends, with every link on the way resolved. Nothing is opened for it. 0: the system would not say.</summary>
    [LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint realpath(string path, [Out] byte[] end);

    /// <summary>.NET cannot say whether a number was handed to us when we started, and gives no copy of it.</summary>
    [LibraryImport("libc", SetLastError = true)]
    public static partial int fcntl(int file, int what, int value);

    /// <summary>.NET writes into a file at a place that it counts itself. What others write there next would go over it.</summary>
    [LibraryImport("libc", SetLastError = true)]
    public static partial nint write(SafeFileHandle file, ReadOnlySpan<byte> content, nint length);

    /// <summary>For poll.</summary>
    public const short CanWrite = 4;

    /// <summary>pollfd. Its last two bytes are the answer, and we need only whether there is one.</summary>
    [StructLayout(LayoutKind.Sequential, Size = 8)]
    public struct Wait
    {
        public int File;
        public short For;
    }

    /// <summary>.NET waits for ever until a pipe that is full takes more, and a stop would wait with it.</summary>
    [LibraryImport("libc", SetLastError = true)]
    public static partial int poll(ref Wait files, nuint count, int milliseconds);

    /// <summary>.NET does not say whether it made a folder or found one.</summary>
    [LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int mkdir(string path, uint mode);

    /// <summary>.NET tells only by trying whether we may write in a folder, and a mode does not say that a disk is read-only.</summary>
    [LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int access(string path, int how);

    /// <summary>.NET locks files and no folders.</summary>
    [LibraryImport("libc", SetLastError = true)]
    public static partial int flock(SafeFileHandle file, int how);

    /// <summary>.NET would lower only the first thread of a process.</summary>
    [LibraryImport("libc")]
    public static partial int setpriority(int which, uint who, int priority);

    /// <summary>For pidfd_open and pidfd_send_signal: .NET sends signals by number, and an older libc has no functions of their own for them.</summary>
    [LibraryImport("libc")]
    public static partial nint syscall(nint number, nint a, nint b, nint c, nint d);
}
