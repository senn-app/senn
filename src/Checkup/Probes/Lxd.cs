namespace Checkup.Probes;

/// <summary>
/// Whether the group lxd gives anybody anything. Ubuntu makes the group on every server, and it opens nothing where no LXD
/// answers. We look for names of files, and for who listens. We start nothing and connect to nothing.
/// </summary>
internal static class Lxd
{
    public const string Group = "lxd";

    /// <summary>Each of these is LXD itself: the snap, where snapd has its other folder too, and one that somebody built.</summary>
    private static readonly string[] Itself = ["snap/bin/lxd", "var/lib/snapd/snap/bin/lxd", "usr/local/bin/lxd"];

    /// <summary>Where one that is no snap answers.</summary>
    private const string Answers = "var/lib/lxd/unix.socket";

    /// <summary>LXD where it is a package of the system. With Ubuntu's installer there, it only asks for the real one.</summary>
    private static readonly string[] OfTheSystem = ["usr/bin/lxd", "usr/sbin/lxd"];

    /// <summary>Ubuntu's package lxd-installer: a member of the group asks at the socket, and root installs LXD.</summary>
    private const string Installer = "usr/share/lxd-installer/lxd-installer-service",
        InstallerAnswers = "run/lxd-installer.socket";

    /// <summary>The account that LXD makes for itself: Ubuntu's snap and Debian's package. The group is its main group, so nobody can take it out.</summary>
    public static bool IsItsOwn(string account, Accounts accounts) =>
        account is "lxd" or "_lxd" && accounts.IsOnlyForAProgram(account, Group);

    /// <summary>True when it is there or comes on demand. null when we cannot tell.</summary>
    public static bool? IsThere(string root)
    {
        var sockets = new Lazy<UnixSockets>(() => UnixSockets.Read(root));
        bool? See(string path) => FileStat.IsThere(Path.Combine(root, path));
        // Its file can stay when the program is gone. And without a file here, who listens is in a container.
        bool? Listens(string path) => See(path) == false ? false : sockets.Value.Listens("/" + path);

        var (installer, answers) = (See(Installer), Listens(InstallerAnswers));
        bool?[] itself =
        [
            .. Itself.Select(See),
            Listens(Answers),
            .. installer == false ? OfTheSystem.Select(See) : [],
        ];
        if (itself.Contains(true) || (installer, answers) == (true, true))
        {
            return true;
        }

        // One half of the installer alone may be one that somebody switched off, or one that we see only in part.
        return itself.Contains(null) || (installer, answers) != (false, false) ? null : false;
    }
}
