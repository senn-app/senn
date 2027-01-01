using Checkup.Probes;

namespace Checkup.Tests.Support;

/// <summary>A throw-away folder that stands in for a server's file system.</summary>
internal sealed class TempTree : IDisposable
{
    public string Root { get; }

    /// <summary>Root's Senn uses no data folder below /tmp, so for root it is a tree like OnlyOurs.</summary>
    public TempTree()
        : this(Environment.IsPrivilegedProcess ? Beside() : InTmp()) { }

    private TempTree(string root) => Root = Directory.CreateDirectory(root, (UnixFileMode)0b111_000_000).FullName;

    /// <summary>A tree in /tmp, where everybody may write.</summary>
    public static TempTree Open() => new(InTmp());

    /// <summary>A name for a data folder that is not there yet, where whoever runs the tests may have one.</summary>
    public static string NewData() =>
        Environment.IsPrivilegedProcess
            ? Beside()
            : Path.Combine(Path.GetTempPath(), "checkup-data-" + Guid.NewGuid().ToString("D"));

    private static string InTmp() => Directory.CreateTempSubdirectory("checkup-test-").FullName;

    private static string Beside() =>
        Path.Combine(AppContext.BaseDirectory, "checkup-test-" + Path.GetRandomFileName());

    /// <summary>
    /// A tree beside the tests, for a kubeconfig that is to be used: everybody may write in /tmp, so nothing below it will do.
    /// It needs a working copy that only root and we can change.
    /// </summary>
    public static TempTree OnlyOurs() => new(Beside());

    public string Add(
        string path,
        string content = "",
        UnixFileMode mode = UnixFileMode.UserRead | UnixFileMode.UserWrite
    )
    {
        var full = Path.Combine(Root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        File.SetUnixFileMode(full, mode);
        return full;
    }

    /// <summary>A link to something that need not be there, as those of /proc are.</summary>
    public void Link(string path, string to)
    {
        var full = Path.Combine(Root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.CreateSymbolicLink(full, to);
    }

    /// <summary>The files by which we know that no program can hide from us: root looks, on the server itself.</summary>
    public TempTree AddServersRoot(
        string pid = "pid:[4026531836]",
        string user = "user:[4026531837]",
        string rights = "000001ffffffffff",
        string? first = "pid:[4026531836]"
    )
    {
        const string all = "000001ffffffffff";
        Add("proc/self/status", $"Name:\tsenn\nCapPrm:\t{all}\nCapEff:\t{rights}\nCapBnd:\t{all}\n");
        Link("proc/self/ns/pid", pid);
        Link("proc/self/ns/user", user);
        if (first is not null)
        {
            Link("proc/1/ns/pid", first);
        }

        return this;
    }

    /// <summary>A file that Senn does not read, whoever runs it: larger than what it should be. Root may read every file that is only shut.</summary>
    public string AddUnreadable(string path)
    {
        var full = Add(path);
        using var file = File.OpenWrite(full);
        file.SetLength(RegularFile.Usual + 1); // takes no room on the disk
        return full;
    }

    /// <summary>For a test that shuts a folder or a socket and expects that it stays shut.</summary>
    public static void NotAsRoot() => Assert.SkipWhen(Environment.IsPrivilegedProcess, "nothing is shut for root");

    /// <summary>For a test about a data folder that others can change. For root there is none: see WhatRootUsesTests.</summary>
    public static void OnlyAsANormalUser() =>
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "root's Senn does not use such a data folder at all");

    /// <summary>
    /// A package list of apt, and the file beside it that says whose it is. The names are those that apt gives them.
    /// </summary>
    /// <param name="origin">What that file says. The system in the tree is Ubuntu, so "Ubuntu" is its own archive.</param>
    public TempTree AddPackageList(string archive, string origin = "Ubuntu", TimeSpan age = default)
    {
        const string lists = "var/lib/apt/lists";
        Add("etc/os-release", "NAME=\"Ubuntu\"\nID=ubuntu\nID_LIKE=debian\n");
        Add(
            $"{lists}/{archive}_dists_stable_InRelease",
            $"-----BEGIN PGP SIGNED MESSAGE-----\nHash: SHA512\n\nOrigin: {origin}\nLabel: {origin}\nSuite: stable\n"
        );
        Add($"{lists}/{archive}_dists_stable_main_binary-amd64_Packages.lz4");
        Directory.SetLastWriteTimeUtc(Path.Combine(Root, lists), (FixedClock.Now - age).UtcDateTime);
        return this;
    }

    public TempTree AddFixtures(string from, string to = "")
    {
        var source = Fixture.PathOf(from);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            Add(Path.Combine(to, Path.GetRelativePath(source, file)), Fixture.Text(file));
        }

        return this;
    }

    public void Dispose()
    {
        Directory.Delete(Root, recursive: true);
    }
}
