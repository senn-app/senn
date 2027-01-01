using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Checkup.Crypto;
using Checkup.Probes;
using Checkup.Run;
using Microsoft.Win32.SafeHandles;

namespace Checkup.Records;

/// <summary>Why the note did not go where --out says.</summary>
/// <param name="why">The key of the sentence, behind "plugin.file.no.".</param>
internal sealed class NotWrittenException(string why, params (string Slot, string Value)[] slots) : IOException
{
    public string Why => why;
    public IReadOnlyList<(string Slot, string Value)> Slots => slots;
}

/// <summary>
/// The file that --out names, the one thing we write outside the data folder. It can lie in a folder where another account
/// may exchange every name while we look. So nothing here goes by a whole path: we walk down from / through folders that we
/// hold open, one name at a time, and make the file in the folder that we hold in the end.
/// <para>
/// A link is followed only when nobody but root and us could have put it there: neither the link itself nor any folder on the
/// way to it, because whoever can change one of these can move another folder there, with a link of root's in it. A file that is there is never written into:
/// a new one is made beside it, filled, and put in its place. So there is never half a note, and no old right to read it.
/// </para>
/// </summary>
internal static partial class NamedFile
{
    /// <summary>As many as the system follows itself.</summary>
    private const int MostLinks = 40;

    /// <summary>What the name leads to.</summary>
    private abstract record Target
    {
        /// <summary>A name in the folder that we hold.</summary>
        /// <param name="It">null: nothing has it yet.</param>
        internal sealed record InFolder(string Name, FileStat.Facts? It) : Target;

        /// <summary>One of the numbers that a program gets when it is started, such as our own output.</summary>
        internal sealed record Output(int Number) : Target;
    }

    /// <summary>The folders from / down to where we are, each one open.</summary>
    private sealed class Descent : IDisposable
    {
        private readonly Stack<(SafeFileHandle Folder, string Path)> _all = new();

        public Descent()
        {
            var top = Libc.open("/", Libc.OnlyThePlace | Libc.NotInChildren);
            _all.Push((Handle(top) ?? throw new NotWrittenException("failed"), "/"));
        }

        public SafeFileHandle Folder => _all.Peek().Folder;
        public string Path => _all.Peek().Path;

        public string PathOf(string name) => System.IO.Path.Combine(Path, name);

        public bool All(Func<SafeFileHandle, string, bool> isSo) => _all.All(f => isSo(f.Folder, f.Path));

        public void Down(SafeFileHandle folder, string name) => _all.Push((folder, PathOf(name)));

        /// <summary>To the folder that we came from, which can be another one than what lies above it by now.</summary>
        public void Up()
        {
            if (_all.Count > 1)
            {
                _all.Pop().Folder.Dispose();
            }
        }

        public void ToTheTop()
        {
            while (_all.Count > 1)
            {
                Up();
            }
        }

        public void Dispose()
        {
            while (_all.TryPop(out var one))
            {
                one.Folder.Dispose();
            }
        }
    }

    /// <summary>Nothing in here waits for somebody else but the writing itself, and that ends with ct.</summary>
    /// <returns>Whether the file is root's in a folder of another account. When nothing was written, a NotWrittenException.</returns>
    public static bool Write(string path, string text, CancellationToken ct)
    {
        var content = Encoding.UTF8.GetBytes(text);
        using var at = new Descent();
        switch (Find(path, at, throughAnyLink: false))
        {
            case Target.Output(var number):
                using (var copy = CopyOf(number))
                {
                    PassOn(copy, content, ct);
                }

                return false;
            case Target.InFolder(var name, { IsRegular: false } it):
                using (var open = OpenWhatKeepsNothing(at, name, it))
                {
                    PassOn(open, content, ct);
                }

                return false;
            case Target.InFolder(var name, _):
                return PutInPlace(at, name, content);
            default:
                throw new NotWrittenException("failed");
        }
    }

    // The walk down

    /// <param name="throughAnyLink">Only to say where it would have led.</param>
    private static Target Find(string path, Descent at, bool throughAnyLink)
    {
        var (left, links) = (new Stack<string>(), 0);
        void Go(string there)
        {
            if (there.StartsWith('/'))
            {
                at.ToTheTop();
            }

            if (there.EndsWith('/'))
            {
                left.Push("."); // it says that it is a folder
            }

            foreach (var part in there.Split('/', StringSplitOptions.RemoveEmptyEntries).Reverse())
            {
                left.Push(part);
            }
        }

        Go(path.StartsWith('/') ? path : Path.Combine(Environment.CurrentDirectory, path));
        while (true)
        {
            // Asked by its name before we walk there: there the system shows a link with the name of a file, and that is not it.
            if (NumberIn(at.PathOf(string.Join('/', left))) is { } number)
            {
                return new Target.Output(number);
            }

            if (Next() is { } target)
            {
                return target;
            }
        }

        // One name further, until a link puts other names in front, or until the end.
        Target? Next()
        {
            while (left.TryPop(out var name))
            {
                if (name is "." or "..")
                {
                    if (name == "..")
                    {
                        at.Up();
                    }

                    continue;
                }

                var isLast = left.Count == 0;
                if (!isLast && OpenFolder(at, name) is { } folder)
                {
                    at.Down(folder, name);
                    continue;
                }

                using var place = Open(at.Folder, name, Libc.OnlyThePlace);
                if (place is null)
                {
                    var why = Marshal.GetLastPInvokeError();
                    return why == Libc.NotThere && isLast
                        ? new Target.InFolder(name, null)
                        : throw NoWay(why, at, name);
                }

                var it = Seen(at.PathOf(name), FactsOf(place));
                if (!it.IsLink)
                {
                    return isLast ? new Target.InFolder(name, it)
                        : it.IsFolder ? throw new NotWrittenException("changed")
                        : throw new NotWrittenException("not_a_folder", ("path", at.PathOf(name)));
                }

                if (++links > MostLinks)
                {
                    throw new NotWrittenException("links");
                }

                if (OpenFilesOfAProcess().IsMatch(at.Path))
                {
                    throw new NotWrittenException("process");
                }

                if (IsOfOtherFiles(at.Folder))
                {
                    throw new NotWrittenException("other_files", ("link", at.PathOf(name)));
                }

                var to = TargetOf(place);
                if (!throughAnyLink && !IsOurs(it, at))
                {
                    var link = at.PathOf(name);
                    throw new NotWrittenException("link", ("link", link), ("real", WhereItLeads(path, link, to, left)));
                }

                Go(to);
                return null;
            }

            throw new NotWrittenException("folder");
        }
    }

    /// <summary>null: it is no folder. Asked for a folder the system also mounts what is only mounted when somebody comes.</summary>
    private static SafeFileHandle? OpenFolder(Descent at, string name)
    {
        var folder = Open(at.Folder, name, Libc.OnlyThePlace | Libc.OnlyAFolder);
        if (folder is null)
        {
            return Marshal.GetLastPInvokeError() is var why && why is Libc.NoFolder or Libc.TooManyLinks
                ? null
                : throw NoWay(why, at, name);
        }

        if (Seen(at.PathOf(name), FactsOf(folder)).IsFolder)
        {
            return folder;
        }

        folder.Dispose();
        return null;
    }

    private static NotWrittenException NoWay(int why, Descent at, string name) =>
        why switch
        {
            Libc.NotThere => new("no_folder", ("path", at.PathOf(name))),
            Libc.NotAllowed => new("closed", ("path", at.Path)),
            Libc.NameTooLong => new("long"),
            _ => new("failed"),
        };

    /// <summary>
    /// Whether nobody but root and us could have made this link, or put it there: a link can be moved by whoever may write in
    /// the folder, also one of root's. And so can the folder with the link in it, by whoever may write in the one above. So
    /// every folder that we hold is asked, from / down to here.
    /// </summary>
    private static bool IsOurs(FileStat.Facts link, Descent at)
    {
        var (we, accounts) = (We, AccountsHere);
        return (link.Uid == 0 || link.Uid == we)
            && at.All(
                (open, path) =>
                {
                    var folder = Seen(path, FactsOf(open));
                    if (we == 0 && OnlyOurs.ForATest.Value?.Look is null)
                    {
                        folder = folder with { HasList = FileStat.HasList(open) };
                    }

                    return (we != 0 || folder.HasList is not null) && IsOursAlone(folder, accounts);
                }
            );
    }

    private static bool IsOursAlone(FileStat.Facts folder, Accounts accounts) =>
        OnlyOurs.By(folder, accounts, We) == OnlyOurs.Changer.Nobody;

    /// <summary>
    /// Whether this is the folder of a process, as /proc shows it, that has other disks mounted than we do, like one in a
    /// container. Its links "root" and "cwd" say where something lies among its files, and by that name we would find ours.
    /// </summary>
    private static bool IsOfOtherFiles(SafeFileHandle folder)
    {
        const string mounts = "ns/mnt";
        if (LinkIn(folder, mounts) is not { } its)
        {
            return false;
        }

        using var we = Handle(Libc.open("/proc/self", Libc.OnlyThePlace | Libc.NotInChildren));
        return we is null || LinkIn(we, mounts) != its;
    }

    private static string TargetOf(SafeFileHandle link) => LinkIn(link, "") ?? throw new NotWrittenException("failed");

    /// <summary>What a link says. Without a name the one that is open itself. null: there is none, or we may not read it.</summary>
    private static string? LinkIn(SafeFileHandle folder, string name)
    {
        var target = new byte[4096]; // PATH_MAX, and the system keeps no longer one
        var length = Libc.readlinkat(folder, name, target, target.Length);
        return length > 0 ? Encoding.UTF8.GetString(target, 0, (int)length) : null;
    }

    /// <summary>For the sentence only: so that somebody can look whether it is right, and name that place.</summary>
    private static string WhereItLeads(string path, string link, string to, IEnumerable<string> left)
    {
        string? found = null;
        try
        {
            using var at = new Descent();
            if (Find(path, at, throughAnyLink: true) is Target.InFolder(var name, _))
            {
                found = at.PathOf(name);
            }
        }
        catch (NotWrittenException)
        {
            // It leads nowhere, or we may not look. Then it is what the link says.
        }

        if (found == Path.GetFullPath(path))
        {
            throw new NotWrittenException("changed"); // the link is gone again, and there is no other place to name
        }

        return found ?? Path.GetFullPath(Path.Combine([Path.GetDirectoryName(link)!, to, .. left]));
    }

    // A new file in the place of the old one

    private static bool PutInPlace(Descent at, string name, byte[] content)
    {
        var folder = FolderOf(at);
        var temp = $".{Brand.Name}-{RandomCode.Next()}.tmp"; // its own short name: one made of the other could be too long
        MayTakeThePlace(at, name, folder, made: null);
        var file = Handle(
            Libc.openat(
                at.Folder,
                temp,
                Libc.WriteOnly | Libc.New | Libc.NotThroughALink | Libc.NotInChildren,
                (uint)OwnFiles.OwnerFile
            )
        ) ?? throw NotMade(Marshal.GetLastPInvokeError(), at);
        using var stream = new FileStream(file, FileAccess.Write, bufferSize: 0);
        try
        {
            var made = Seen(at.PathOf(temp), FactsOf(file));
            MayTakeThePlace(at, name, folder, made); // before the note is in it, and as late as we can
            Fill(stream, content);
            MayTakeThePlace(at, name, folder, made);
            if (Libc.renameat(at.Folder, temp, at.Folder, name) != 0)
            {
                throw Marshal.GetLastPInvokeError() switch
                {
                    Libc.InUse => new NotWrittenException("mount"),
                    Libc.ItIsAFolder => new NotWrittenException("folder"),
                    var why => NotMade(why, at),
                };
            }

            if (!IsOursAlone(folder, AccountsHere) && LookAt(at, name)?.Same != made.Same)
            {
                throw new NotWrittenException("changed"); // whoever may write in the folder put something else there meanwhile
            }

            return We == 0 && made.Uid == 0 && folder.Uid != 0;
        }
        catch
        {
            // Under its new name it is not found here any more. We never look for others with such a name: it is not our folder.
            _ = Libc.unlinkat(at.Folder, temp, 0);
            throw;
        }
    }

    private static NotWrittenException NotMade(int why, Descent at) =>
        why switch
        {
            Libc.NotAllowed or Libc.NotPermitted => new("shut", ("path", at.Path)),
            Libc.DiskOnlyForReading => new("read_only_disk"),
            Libc.DiskFull or Libc.ShareFull => new("full"),
            Libc.NotThere => new("changed"),
            _ => new("failed"),
        };

    private static void Fill(FileStream stream, byte[] content)
    {
        try
        {
            OwnFiles.Fill(stream, content);
        }
        catch (IOException e)
        {
            throw e.HResult is Libc.DiskFull or Libc.ShareFull
                ? new NotWrittenException("full")
                : new NotWrittenException("failed");
        }
    }

    /// <summary>
    /// Whether the new file may take the place of what has the name. To take it from another account is refused, but for two:
    /// whoever owns the folder can do that to us as well, and on some disks every file has an owner that nobody chose, also
    /// the one that we just made. In a folder for everybody, like /tmp, its owner says nothing about the file.
    /// </summary>
    /// <param name="made">The new file. null: it is not made yet, so its owner is not asked.</param>
    private static void MayTakeThePlace(Descent at, string name, FileStat.Facts folder, FileStat.Facts? made)
    {
        if (LookAt(at, name) is not { } it)
        {
            return;
        }

        if (it.IsFolder)
        {
            throw new NotWrittenException("folder");
        }

        if (!it.IsRegular)
        {
            throw new NotWrittenException("changed");
        }

        if (it.Names != 1)
        {
            throw new NotWrittenException("second_name");
        }

        var isForAll = folder.Mode.HasFlag(UnixFileMode.StickyBit);
        if (made is { } ours && it.Uid != We && (isForAll || it.Uid != folder.Uid && it.Uid != ours.Uid))
        {
            throw new NotWrittenException("whose", ("who", NameOf(it.Uid)));
        }
    }

    // What keeps nothing

    /// <summary>
    /// Whether what we write there is kept by nobody, and goes to nobody that we were not told to give it to. Root and we may
    /// own it. With sudo our own output is a terminal or a pipe of the account that typed the command.
    /// </summary>
    internal static bool IsPassedOn(FileStat.Facts it) =>
        !it.IsFolder && !it.IsDisk && !it.IsRegular && !it.IsLink && (it.Uid == 0 || it.Uid == We || IsOurOutput(it));

    private static bool IsOurOutput(FileStat.Facts it) =>
        new[] { 1, 2 }.Any(number =>
        {
            using var output = new SafeFileHandle(number, ownsHandle: false);
            return FileStat.Behind(output)?.Same == it.Same;
        });

    /// <summary>Asked by its name, because to open a device can already do something, and again as it is open.</summary>
    private static SafeFileHandle OpenWhatKeepsNothing(Descent at, string name, FileStat.Facts it)
    {
        static void MustPassItOn(FileStat.Facts it)
        {
            if (it.IsFolder)
            {
                throw new NotWrittenException("folder");
            }

            if (it.IsDisk)
            {
                throw new NotWrittenException("disk");
            }

            if (!IsPassedOn(it))
            {
                throw new NotWrittenException("theirs", ("who", NameOf(it.Uid)));
            }
        }

        MustPassItOn(it);
        var open = Open(at.Folder, name, Libc.WriteOnly | Libc.DoNotHang | Libc.NotOurTerminal);
        if (open is null)
        {
            throw Marshal.GetLastPInvokeError() == Libc.NobodyThere
                ? new NotWrittenException("no_reader")
                : new NotWrittenException("failed");
        }

        try
        {
            var now = Seen(at.PathOf(name), FactsOf(open));
            if (now.Same != it.Same)
            {
                throw new NotWrittenException("changed");
            }

            MustPassItOn(now);
            return open;
        }
        catch
        {
            open.Dispose();
            throw;
        }
    }

    [GeneratedRegex(@"\A(?:/dev/|/proc/self/)fd/([0-9]{1,9})\z", RegexOptions.CultureInvariant, 250)]
    private static partial Regex AnOpenNumber();

    /// <summary>
    /// The system shows what a process has open as links to where it lies. They are no names for it: what is a pipe lies
    /// nowhere, and a file would be replaced under the hands of whoever writes in it. Our own numbers are taken before this.
    /// </summary>
    [GeneratedRegex(@"\A/proc/(?:[^/]+/)+fd\z", RegexOptions.CultureInvariant, 250)]
    private static partial Regex OpenFilesOfAProcess();

    private static int? NumberIn(string path) =>
        path switch
        {
            "/dev/stdout" => 1,
            "/dev/stderr" => 2,
            _ => AnOpenNumber().Match(path) is { Success: true } match ? int.Parse(match.Groups[1].ValueSpan) : null,
        };

    /// <summary>
    /// Never opened anew: that would empty a file that somebody only wanted us to write on, and it can wait. What we opened
    /// ourselves is closed for the programs that we start, and what we were handed is not. So we can tell the two apart.
    /// </summary>
    internal static SafeFileHandle CopyOf(int number)
    {
        const int notInChildren = 1,
            whichWay = 3;
        if (Libc.fcntl(number, Libc.WhetherInChildren, 0) is var flags && (flags < 0 || (flags & notInChildren) != 0))
        {
            throw new NotWrittenException("not_open");
        }

        return (Libc.fcntl(number, Libc.HowItIsOpen, 0) & whichWay) == Libc.ReadOnly
            ? throw new NotWrittenException("only_read")
            : Handle(Libc.fcntl(number, Libc.ACopy, 0)) ?? throw new NotWrittenException("failed");
    }

    private static void PassOn(SafeFileHandle to, ReadOnlySpan<byte> content, CancellationToken ct)
    {
        while (!content.IsEmpty)
        {
            ct.ThrowIfCancellationRequested();
            var written = Libc.write(to, content, content.Length);
            if (written >= 0)
            {
                content = content[(int)written..];
                continue;
            }

            switch (Marshal.GetLastPInvokeError())
            {
                case Libc.Interrupted:
                    break;
                case Libc.WouldBlock:
                    ct.WaitHandle.WaitOne(TimeSpan.FromMilliseconds(20)); // whoever reads is slower than we are
                    break;
                case Libc.ReaderLeft:
                    throw new NotWrittenException("no_reader");
                case Libc.DiskFull or Libc.ShareFull:
                    throw new NotWrittenException("full");
                default:
                    throw new NotWrittenException("failed");
            }
        }
    }

    // Small things

    private static uint We => OnlyOurs.ForATest.Value?.Account ?? FileStat.OwnUser();

    private static Accounts AccountsHere => OnlyOurs.ForATest.Value?.Accounts ?? Accounts.Read("/", []);

    private static string NameOf(uint account) => AccountsHere.User(account);

    private static FileStat.Facts FolderOf(Descent at) => Seen(at.Path, FactsOf(at.Folder));

    /// <summary>What has this name now. null: nothing.</summary>
    private static FileStat.Facts? LookAt(Descent at, string name)
    {
        using var place = Open(at.Folder, name, Libc.OnlyThePlace);
        return place is not null ? Seen(at.PathOf(name), FactsOf(place))
            : Marshal.GetLastPInvokeError() == Libc.NotThere ? null
            : throw new NotWrittenException("failed");
    }

    private static FileStat.Facts FactsOf(SafeFileHandle open) =>
        FileStat.Behind(open) ?? throw new NotWrittenException("failed");

    /// <summary>As a test wants us to see it: whose it is and who may change it. What it is stays as it is.</summary>
    private static FileStat.Facts Seen(string path, FileStat.Facts it) =>
        OnlyOurs.ForATest.Value?.Look?.Invoke(path) is { } made
            ? it with
            {
                Uid = made.Uid,
                Gid = made.Gid,
                Mode = made.Mode,
                HasList = made.HasList,
            }
            : it;

    /// <summary>Through no link, whatever else is asked for. null: the reason is in errno.</summary>
    private static SafeFileHandle? Open(SafeFileHandle folder, string name, int how) =>
        Handle(Libc.openat(folder, name, how | Libc.NotThroughALink | Libc.NotInChildren, 0));

    private static SafeFileHandle? Handle(int number) =>
        number < 0 ? null : new SafeFileHandle(number, ownsHandle: true);
}
