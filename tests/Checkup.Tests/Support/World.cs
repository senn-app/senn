using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Checkup.Probes;
using Checkup.Run;

namespace Checkup.Tests.Support;

/// <summary>
/// A made-up system in which we are root, and in which one place belongs to somebody else or is open to them. So what holds
/// for root is tried on every computer. It is over with the test.
/// </summary>
internal static class World
{
    /// <summary>An account that has no name here.</summary>
    public const uint Bob = 4242;

    /// <summary>All the ways a place can be somebody else's, and what root is told about it.</summary>
    public static readonly (string How, string Says)[] Ways =
    [
        ("bob's", "belongs to the account 4242, and not to root"),
        ("open to all", "can be changed by everybody"),
        ("open to a group", "can be changed by everybody in the group 4242"),
        ("with an access list", "carries an access list (setfacl), which can let other accounts change it"),
    ];

    private const string Changed = "Somebody else could have changed it until now. ",
        Rule = "As root, Senn uses only what root alone can change, with every folder above it. ",
        Anew = Changed + "Get it anew, into a folder that only you can change.";

    /// <summary>What helps with a file in a folder that others can change. It is for whoever runs the tests.</summary>
    public static string WayOut =>
        Environment.IsPrivilegedProcess
            ? Changed + "Put it anew into root's home folder, from where you got it."
            : Anew;

    /// <summary>The same when others can change the file itself.</summary>
    public static string WayOutForItself =>
        Environment.IsPrivilegedProcess
            ? Changed
                + "Put it there anew as root, from where you got it. Do not copy it over the old file: then others could still change it."
            : Anew;

    /// <summary>The same for a folder of lists.</summary>
    public static string WayOutForLists =>
        Environment.IsPrivilegedProcess
            ? Rule + "So load it as root, into a folder of root's. The page of the plugin shows how."
            : Anew;

    /// <param name="at">The place. null: everything is root's alone.</param>
    public static OnlyOurs.View AsRoot(string? at = null, string how = "bob's", Action<string>? onTheWay = null) =>
        new(0, null, path =>
        {
            onTheWay?.Invoke(path);
            // Whoever runs the tests may not look into the real home of root. So all that is in there looks like the top.
            var there = FileStat.Behind(path)
                ?? FileStat.Of(path) // a link that leads nowhere
                ?? (path.StartsWith("/root/") ? FileStat.Behind("/") : null);
            return there is not { } it ? null : Seen(it, path == at ? how : "root's");
        });

    private static FileStat.Facts Seen(FileStat.Facts it, string how)
    {
        it = it with { Uid = 0, Gid = 0, Mode = it.Mode & (UnixFileMode)0b111_101_101, HasList = false };
        return how switch
        {
            "bob's" => it with { Uid = Bob, Gid = Bob },
            "open to all" => it with { Mode = it.Mode | UnixFileMode.OtherWrite },
            "open to a group" => it with { Gid = Bob, Mode = it.Mode | UnixFileMode.GroupWrite },
            "with an access list" => it with { HasList = true, Mode = it.Mode | UnixFileMode.GroupWrite },
            "with who knows what" => it with { HasList = null },
            _ => it,
        };
    }

    /// <summary>Only until the test is over: what a test sets in here does not leave it.</summary>
    public static void Is(OnlyOurs.View view) => OnlyOurs.ForATest.Value = view;

    /// <summary>For what needs a second account for real. It is only one of numbers, and touches nothing but the made-up tree.</summary>
    public static void OnlyAsRoot() => Assert.SkipUnless(Environment.IsPrivilegedProcess, "needs root");

    public static void Gives(string path, uint to) => Runs("chown", "-h", $"{to}:{to}", path);

    public static int Runs(string program, params string[] args)
    {
        using var process = Process.Start(new ProcessStartInfo(program, args) { RedirectStandardError = true })!;
        process.StandardError.ReadToEnd();
        process.WaitForExit();
        return process.ExitCode;
    }

    /// <summary>What this other account gets when it types this in a shell.</summary>
    public static int AsBob(string shell) =>
        Runs("setpriv", $"--reuid={Bob}", $"--regid={Bob}", "--clear-groups", "sh", "-c", shell);

    /// <summary>An access list as setfacl writes it: bob may read and write, or do so with what is made in this folder.</summary>
    /// <returns>False where the disk keeps no lists.</returns>
    public static bool LetsBobIn(string path, bool handedOn = false)
    {
        (ushort Who, ushort May, uint Id)[] lines =
        [
            (1, 7, uint.MaxValue), // the owner
            (2, 6, Bob), // one more account
            (4, 0, uint.MaxValue), // the group
            (16, 6, uint.MaxValue), // the most that a list may give
            (32, 0, uint.MaxValue), // everybody else
        ];
        var list = new byte[4 + 8 * lines.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(list, 2);
        foreach (var (i, (who, may, id)) in lines.Index())
        {
            BinaryPrimitives.WriteUInt16LittleEndian(list.AsSpan(4 + 8 * i), who);
            BinaryPrimitives.WriteUInt16LittleEndian(list.AsSpan(6 + 8 * i), may);
            BinaryPrimitives.WriteUInt32LittleEndian(list.AsSpan(8 + 8 * i), id);
        }
        return setxattr(path, $"system.posix_acl_{(handedOn ? "default" : "access")}", list, list.Length, 0) == 0;
    }

    [DllImport("libc")]
    private static extern int setxattr(string path, string name, byte[] value, nint size, int flags);

    /// <summary>All that is in a folder, with everything that a command could have changed about it.</summary>
    public static string[] Picture(string folder) =>
        [
            .. new DirectoryInfo(folder)
                .EnumerateFileSystemInfos("*", SearchOption.AllDirectories)
                .Prepend(new DirectoryInfo(folder))
                .Select(f =>
                    $"{f.FullName} {f.LinkTarget} {f.LastWriteTimeUtc:O} {FileStat.Of(f.FullName)?.Mode} {(f is FileInfo { LinkTarget: null } ? Convert.ToHexString(File.ReadAllBytes(f.FullName)) : "")}"
                )
                .Order(StringComparer.Ordinal),
        ];
}
