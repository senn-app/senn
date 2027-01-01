using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Checkup.Probes;

/// <summary>
/// Who owns a file, who may change it, and who we are. .NET cannot say it, and "who can read this credential" is what the reach
/// map is for.
/// </summary>
internal static class FileStat
{
    private const int CurrentFolder = -100; // AT_FDCWD
    private const int DoNotFollowLinks = 0x100; // AT_SYMLINK_NOFOLLOW
    private const int DoNotMount = 0x800; // AT_NO_AUTOMOUNT
    private const int TheFileItself = 0x1000; // AT_EMPTY_PATH
    private const uint BasicFacts = 0x7ff; // STATX_BASIC_STATS
    private const int StructSize = 256;

    // S_IFMT, S_IFREG, S_IFDIR, S_IFBLK, S_IFLNK
    private const int TypeBits = 0xF000,
        Regular = 0x8000,
        FolderType = 0x4000,
        DiskType = 0x6000,
        LinkType = 0xA000;

    // Offsets in struct statx, from linux/stat.h.
    private const int NamesAt = 16,
        UidAt = 20,
        GidAt = 24,
        ModeAt = 28,
        InodeAt = 32,
        DeviceAt = 136,
        ModSecondsAt = 112,
        ModNanosAt = 120;

    public static bool TryGet(
        string path,
        out uint uid,
        out uint gid,
        out UnixFileMode mode,
        out DateTimeOffset modTime
    )
    {
        (uid, gid, mode, modTime) = (0, 0, UnixFileMode.None, default);
        if (Ask(path, DoNotFollowLinks | DoNotMount) is not { } facts)
        {
            return false;
        }

        uid = Read32(facts, UidAt);
        gid = Read32(facts, GidAt);
        mode = (UnixFileMode)(MemoryMarshal.Read<ushort>(facts.AsSpan(ModeAt)) & 0xFFF);
        // Anybody can give a file a time that .NET has no date for.
        modTime = DateTimeOffset
            .FromUnixTimeSeconds(
                Math.Clamp(
                    MemoryMarshal.Read<long>(facts.AsSpan(ModSecondsAt)),
                    DateTimeOffset.MinValue.ToUnixTimeSeconds(),
                    DateTimeOffset.MaxValue.ToUnixTimeSeconds()
                )
            )
            .AddTicks(Read32(facts, ModNanosAt) / 100);
        return true;
    }

    /// <summary>Where a link really leads. null: nowhere, or nobody can say.</summary>
    public static string? EndOf(string link)
    {
        var end = new byte[4096]; // PATH_MAX, and realpath writes no more
        return Libc.realpath(link, end) == 0 ? null : Encoding.UTF8.GetString(end, 0, Array.IndexOf(end, (byte)0));
    }

    /// <summary>Follows links, like opening the file would. False when the system would not say.</summary>
    public static bool IsRegular(string path) => Ask(path, DoNotMount) is { } facts && TypeOf(facts) == Regular;

    /// <summary>Whether something has this name, a link that leads nowhere too. null when nobody can say, for example because a folder on the way is shut.</summary>
    public static bool? IsThere(string path)
    {
        Marshal.SetLastPInvokeError(0); // where the system has no statx, an older error would answer for it
        return Ask(path, DoNotFollowLinks | DoNotMount) is not null ? true
            : Marshal.GetLastPInvokeError() is Libc.NotThere or Libc.NoFolder ? false
            : null;
    }

    /// <summary>What a link leads to in the end. null when nobody can say: nothing is there, or we may not look.</summary>
    public static bool? IsFolder(string path) =>
        Ask(path, DoNotMount) is { } facts ? TypeOf(facts) == FolderType : null;

    private static int TypeOf(byte[] facts) => MemoryMarshal.Read<ushort>(facts.AsSpan(ModeAt)) & TypeBits;

    /// <summary>Whether we may use what is in a folder. To list the names is another right.</summary>
    public static bool CanEnter(string folder) => TryGet(folder + "/.", out _, out _, out _, out _);

    /// <summary>Who may change a thing. Same tells whether two paths lead to one thing.</summary>
    public readonly record struct Facts(uint Uid, uint Gid, UnixFileMode Mode, (ulong Device, ulong Inode) Same)
    {
        /// <summary>How many names it has, in all folders together. A folder has more than one.</summary>
        public uint Names { get; init; } = 1;

        /// <summary>Whether it carries an access list, which can let accounts in that the mode does not show. null: nobody can say.</summary>
        public bool? HasList { get; init; } = false;

        public bool IsFolder { get; init; }
        public bool IsRegular { get; init; }

        /// <summary>A disk or a part of one, as a device.</summary>
        public bool IsDisk { get; init; }

        /// <summary>Only where a link was not followed.</summary>
        public bool IsLink { get; init; }
    }

    /// <summary>Who may change what this path leads to.</summary>
    public static Facts? Behind(string path) =>
        Ask(path, DoNotMount) is { } facts ? From(facts) with { HasList = HasList(path) } : null;

    /// <summary>The same for a file that is open, so it is about what we use and not about a name. Without its access list.</summary>
    public static Facts? Behind(SafeFileHandle file)
    {
        var facts = new byte[StructSize];
        return Libc.statx(file, "", TheFileItself, BasicFacts, facts) == 0 ? From(facts) : null;
    }

    /// <summary>What has this name itself, also when it is a link. Without its access list.</summary>
    public static Facts? Of(string path) => Ask(path, DoNotFollowLinks | DoNotMount) is { } facts ? From(facts) : null;

    private static Facts From(byte[] facts) =>
        new(
            Read32(facts, UidAt),
            Read32(facts, GidAt),
            (UnixFileMode)(MemoryMarshal.Read<ushort>(facts.AsSpan(ModeAt)) & 0xFFF),
            (MemoryMarshal.Read<ulong>(facts.AsSpan(DeviceAt)), MemoryMarshal.Read<ulong>(facts.AsSpan(InodeAt)))
        )
        {
            Names = Read32(facts, NamesAt),
            IsFolder = TypeOf(facts) == FolderType,
            IsRegular = TypeOf(facts) == Regular,
            IsDisk = TypeOf(facts) == DiskType,
            IsLink = TypeOf(facts) == LinkType,
        };

    /// <summary>The second list is one that a folder hands on to what is made in it.</summary>
    private static readonly string[] Lists = ["system.posix_acl_access", "system.posix_acl_default"];

    private static bool? HasList(string path) => HasList(list => Libc.getxattr(path, list, 0, 0));

    /// <summary>Whether a folder that is open carries an access list. null: nobody can say.</summary>
    /// <param name="folder">Open for its place only is enough. It is opened again, because the system tells it only then.</param>
    public static bool? HasList(SafeFileHandle folder)
    {
        var again = Libc.openat(folder, ".", Libc.ReadOnly | Libc.NotInChildren | Libc.DoNotHang, 0);
        if (again < 0)
        {
            return null;
        }

        using var open = new SafeFileHandle(again, ownsHandle: true);
        return HasList(list => Libc.fgetxattr(open, list, 0, 0));
    }

    /// <param name="ask">The length of this list, or less than 0 and then the reason is in errno.</param>
    internal static bool? HasList(Func<string, nint> ask)
    {
        foreach (var list in Lists)
        {
            if (ask(list) >= 0)
            {
                return true;
            }

            // Any other reason tells us nothing about the list. That is no no.
            if (Marshal.GetLastPInvokeError() is not (Libc.NoSuchAttribute or Libc.NotSupported))
            {
                return null;
            }
        }
        return false;
    }

    private static byte[]? Ask(string path, int flags)
    {
        var facts = new byte[StructSize];
        try
        {
            return Libc.statx(CurrentFolder, path, flags, BasicFacts, facts) == 0 ? facts : null;
        }
        catch (Exception e) when (e is EntryPointNotFoundException or DllNotFoundException)
        {
            return null;
        }
    }

    private static uint Read32(byte[] from, int at) => MemoryMarshal.Read<uint>(from.AsSpan(at));

    /// <summary>The account we run as.</summary>
    public static uint OwnUser() => Libc.geteuid();
}
