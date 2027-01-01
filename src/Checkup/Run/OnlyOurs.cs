using Checkup.Probes;

namespace Checkup.Run;

/// <summary>
/// Whether anybody but root and us could put something else in the place of a file or folder that we are about to use.
/// <para>
/// We go from / down to it by its name, through every link, and look at each folder before we look at what is in it. To give a
/// name to something else, an account has to be able to write in the folder that holds it. So once we were through, the name leads
/// to the same thing for as long as only root and we change something: there is no gap between this check and the use. It
/// needs no /proc, and it holds for what we do not open ourselves too, such as a program with its folder of lists.
/// </para>
/// </summary>
internal static class OnlyOurs
{
    /// <summary>Who else could change one file or folder.</summary>
    internal enum Changer
    {
        Nobody,
        Owner,
        Everybody,

        /// <summary>Whoever its access list lets in. Only root is told, see By.</summary>
        List,
        Group,
    }

    /// <summary>Where the way ended.</summary>
    internal abstract record Way
    {
        private Way() { }

        /// <summary>Nobody else can change it, or lead its name elsewhere.</summary>
        /// <param name="End">Where the path leads through all its links.</param>
        internal sealed record Ours(string End, FileStat.Facts It) : Way;

        /// <summary>It is not there, and nobody else could put it there. That is never a yes.</summary>
        /// <param name="Above">The nearest folder that is there.</param>
        internal sealed record NotThere(string Above) : Way;

        /// <param name="At">The first place on the way that somebody else could change.</param>
        internal sealed record Open(string At, string What, Changer By) : Way;

        /// <param name="At">What we could not look at. A link, when they lead in circles. null: there is no such place.</param>
        internal sealed record Unclear(string? At) : Way;
    }

    /// <summary>The system as a test wants us to see it. The program never sets it.</summary>
    /// <param name="Account">The account we run as.</param>
    /// <param name="Look">Asked for each place on the way, in its order. So a test can also change something just then.</param>
    internal sealed record View(
        uint? Account = null,
        Accounts? Accounts = null,
        Func<string, FileStat.Facts?>? Look = null
    )
    {
        /// <summary>Called after the checks, right before a program starts.</summary>
        public Action? BeforeStart { get; init; }

        /// <summary>Called before a first line is refused and the run is ended, with the other tasks of the run.</summary>
        public Action<Task>? BeforeStop { get; init; }

        /// <summary>Called with the four tasks of a start, before we wait for them.</summary>
        public Func<Task, Task>? BeforeAwait { get; init; }

        public string RootsHome { get; init; } = "/root";
    }

    internal static readonly AsyncLocal<View?> ForATest = new();

    /// <summary>Whether we count as root here. It decides what we may use, and not what the note says.</summary>
    internal static bool AsRoot => (ForATest.Value?.Account ?? FileStat.OwnUser()) == 0;

    /// <summary>Written out, because HOME can still be that of the account which became root.</summary>
    internal static string RootsHome => (ForATest.Value ?? new()).RootsHome;

    /// <summary>
    /// Root does not use what carries an access list: we do not read who is on it. For everybody else that is a limit we name
    /// in docs/what-it-cannot-see.md. Asked before the group, because with a list the rights of the group say something else.
    /// </summary>
    internal static Changer By(FileStat.Facts it, Accounts accounts, uint we) =>
        it.Uid != 0 && it.Uid != we ? Changer.Owner
        : it.Mode.HasFlag(UnixFileMode.OtherWrite) ? Changer.Everybody
        : we == 0 && it.HasList == true ? Changer.List
        : it.Mode.HasFlag(UnixFileMode.GroupWrite) && !accounts.IsAlone(we, it.Gid) ? Changer.Group
        : Changer.Nobody;

    /// <summary>
    /// Only root and the account we run as may own a place on the way or be able to write in it. A folder for everybody, like
    /// /tmp, is no exception.
    /// </summary>
    /// <param name="account">The account we run as, unless a test brings another.</param>
    public static Way Walk(
        string path,
        Accounts? accounts = null,
        Func<string, FileStat.Facts?>? look = null,
        uint? account = null
    )
    {
        var view = ForATest.Value;
        look ??= view?.Look ?? FileStat.Behind;
        accounts ??= view?.Accounts ?? Accounts.Read("/", []);
        var we = account ?? view?.Account ?? FileStat.OwnUser();

        Way? Refuse(FileStat.Facts it, string at, string what) =>
            By(it, accounts, we) is var by && by != Changer.Nobody ? new Way.Open(at, what, by)
            : we == 0 && it.HasList is null ? new Way.Unclear(at)
            : null;

        if (look("/") is not { } last)
        {
            return new Way.Unclear(null);
        }

        if (Refuse(last, "/", "a folder above it") is { } atTop)
        {
            return atTop;
        }
        // A link puts its target in front of what is left to go, as the system does it. So "../" leads where it really leads.
        var (at, left, links, linked) = ("/", new Stack<string>(), 0, false);
        void Go(string there)
        {
            foreach (var part in there.Split('/', StringSplitOptions.RemoveEmptyEntries).Reverse())
            {
                left.Push(part);
            }
        }
        Go(path);
        while (left.TryPop(out var part))
        {
            if (part is "." or "..")
            {
                at = part == "." ? at : Path.GetDirectoryName(at) ?? "/"; // looked at on the way down
                continue;
            }
            var next = Path.Combine(at, part);
            if (new FileInfo(next).LinkTarget is { } target)
            {
                if (++links > 40)
                {
                    return new Way.Unclear(next);
                }
                linked |= left.Count == 0;
                at = target.StartsWith('/') ? "/" : at;
                Go(target);
                continue;
            }
            if (look(next) is not { } facts)
            {
                return IsMissing(next) ? new Way.NotThere(at) : new Way.Unclear(next);
            }

            var what = (left.Count, linked) switch
            {
                (0, false) => "the file",
                (0, true) => "the file it links to",
                (1, false) => "its folder",
                (1, true) => "the folder of the file it links to",
                (_, false) => "a folder above it",
                (_, true) => "a folder above the file it links to",
            };
            if (Refuse(facts, next, what) is { } refusal)
            {
                return refusal;
            }

            at = next;
        }
        // Did we end where opening the file ends?
        return look(at) is { } there && look(path) is { } file && there.Same == file.Same
            ? new Way.Ours(at, there)
            : new Way.Unclear(null);
    }

    /// <summary>Only when the system says so. That we may not look, or that it is there again by now, is something else.</summary>
    internal static bool IsMissing(string path)
    {
        try
        {
            File.GetAttributes(path);
            return false;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>For a sentence of the runner. What is empty when we cannot tell.</summary>
    /// <returns>null: nobody else can change it, or it is not there.</returns>
    public static (string What, string Why)? InWords(Way way) =>
        way switch
        {
            Way.Open(_, var what, var by) => (
                what,
                by switch
                {
                    Changer.Owner => "belongs to another account",
                    Changer.List => "carries an access list (setfacl)",
                    _ => "is open to them",
                }
            ),
            Way.Unclear => ("", ""),
            _ => null,
        };

    /// <summary>What was checked, held against what is there when a program is about to start.</summary>
    /// <param name="Path">What the program is given.</param>
    internal sealed record Held(string Path, FileStat.Facts It)
    {
        public bool IsStill => Walk(Path) is Way.Ours(_, var now) && now.Same == It.Same;
    }
}
