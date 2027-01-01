using Checkup.Reach;
using Checkup.Run;

namespace Checkup.Probes;

/// <summary>
/// Walks folders for files whose name says that they hold a secret, without opening one. It stops at a depth, a count
/// and a time, and says which folders it did not get to. On its way it passes the links by which systemd starts services,
/// and keeps the names of tunnel programs among them.
/// </summary>
internal sealed class SecretWalk
{
    internal const string Rule = "R-SECRET-01";

    /// <summary>
    /// How many we name of one kind in one place. One account can make as many files as it likes, and it must not decide
    /// how much a visit writes, or push the files of others out of the note.
    /// </summary>
    internal const int MostNamed = 50;

    /// <param name="List">Lists a folder, one name after the other. Tests put one here that never comes back, or never ends.</param>
    /// <param name="Asked">Called before we ask the system about an entry. For tests.</param>
    internal sealed record Limits(
        int Entries = 20_000,
        TimeSpan? Time = null,
        Func<string, IEnumerable<FolderNames.Entry>>? List = null,
        Action<string>? Asked = null
    )
    {
        public TimeSpan Walk => Time ?? TimeSpan.FromSeconds(30);
    }

    // Code is checked out under /home, and its .env files sit deeper than what an administrator puts under /srv.
    private static readonly (string Path, int Depth)[] Starts =
    [
        ("home", 8),
        ("srv", 5),
        ("opt", 5),
        ("etc", 5),
        ("var/www", 5),
    ];

    /// <summary>The folders that we look into on every server. Their names are ours.</summary>
    internal static IReadOnlyList<string> Folders { get; } = [.. Starts.Select(s => "/" + s.Path)];

    private static readonly string[] SkippedFolders = ["node_modules", ".git", "proc", "sys"];

    // Public keys and certificates only. Ubuntu's own images for the cloud bring the last three.
    private static readonly string[] PublicFolders =
    [
        "/etc/apt",
        "/etc/ssl/certs",
        "/etc/pki/tls/certs",
        "/etc/pki/fwupd",
        "/etc/pki/fwupd-metadata",
        "/etc/pollinate",
    ];

    // Names that match a pattern but are public by nature: templates, certificates without a key, source code.
    private static readonly string[] TemplateEndings = [".example", ".sample", ".template", ".dist"];
    private static readonly string[] PublicCertificates =
    [
        "cert.pem",
        "chain.pem",
        "fullchain.pem",
        "ca.pem",
        "cacert.pem",
    ];
    private static readonly string[] SourceEndings =
    [
        ".cs",
        ".css",
        ".go",
        ".html",
        ".java",
        ".js",
        ".jsx",
        ".map",
        ".md",
        ".mjs",
        ".php",
        ".py",
        ".rb",
        ".rs",
        ".ts",
        ".tsx",
    ];

    private sealed record Folder(string Path, int Depth, int MaxDepth, Folder? Above, uint Group, UnixFileMode Mode);

    private readonly string _root;
    private readonly Accounts _accounts;
    private readonly Limits _limits;
    private readonly CancellationToken _stop;

    // Everything below is changed and read under this lock only, because the walk can be left behind while it hangs.
    private readonly Lock _lock = new();
    private readonly LinkedList<Folder> _waiting = []; // the first one is the one we are in
    private readonly List<FileFact> _found = [];
    private readonly List<string> _shut = [],
        _deeper = [],
        _links = [],
        _inside = [],
        _odd = [],
        _unknown = [],
        _services = [];
    private readonly HashSet<string> _rootsAlone = [];
    private int _entries;
    private bool _outOfTime,
        _full;

    private SecretWalk(string root, Accounts accounts, Limits limits, CancellationToken stop) =>
        (_root, _accounts, _limits, _stop) = (root, accounts, limits, stop);

    /// <param name="Files">Those that we name.</param>
    /// <param name="Services">Tunnel programs and proxies that start with the server.</param>
    /// <param name="RootsAlone">The start folders in which only root can make a folder, see PlaceOf.</param>
    /// <param name="OnlyCounted">Those that others can read and that we do not name.</param>
    internal sealed record Seen(
        IReadOnlyList<FileFact> Files,
        IReadOnlyList<string> Services,
        IReadOnlySet<string> RootsAlone,
        IReadOnlyList<string> OnlyCounted
    );

    public static async Task<Seen> RunAsync(
        string root,
        Accounts accounts,
        Limits limits,
        List<Gap> gaps,
        CancellationToken ct
    )
    {
        var stop = CancellationTokenSource.CreateLinkedTokenSource(ct); // not disposed: the walk may outlive us
        stop.CancelAfter(limits.Walk);
        var walk = new SecretWalk(root, accounts, limits, stop.Token);
        foreach (var start in Starts)
        {
            walk._waiting.AddLast(new Folder(walk.OnDisk(start.Path), 0, start.Depth, null, 0, UnixFileMode.None));
        }
        // Looking at a folder of a dead network mount never comes back and cannot be stopped. We go on without it.
        await Task.WhenAny(
            Task.Run(walk.Walk, CancellationToken.None),
            Task.Delay(limits.Walk + TimeSpan.FromMilliseconds(200), ct)
        );
        ct.ThrowIfCancellationRequested();
        lock (walk._lock)
        {
            walk._outOfTime |= walk._waiting.Count > 0 && !walk._full;
            var (named, onlyCounted) = walk.Report(gaps);
            return new(named, [.. walk._services], walk._rootsAlone.ToHashSet(), onlyCounted);
        }
    }

    /// <summary>
    /// What counts together. A folder directly under /home, /srv, /opt or /var/www has an owner of its own, so it is a place of
    /// its own. In the last three only while root alone can make folders there: anybody else could make a thousand of them.
    /// What lies directly in one of these belongs to that one, and /etc is one place.
    /// </summary>
    /// <param name="rootsAlone">The start folders in which only root can make a folder.</param>
    internal static string PlaceOf(string path, IReadOnlySet<string> rootsAlone)
    {
        var start = Starts
            .Select(s => "/" + s.Path)
            .FirstOrDefault(s => path.StartsWith(s + "/", StringComparison.Ordinal));
        var end = start is null ? -1 : path.IndexOf('/', start.Length + 1);
        return start is null ? path
            : start == Homes ? (end < 0 ? path : path[..end])
            : end >= 0 && rootsAlone.Contains(start) ? path[..end]
            : start;
    }

    private const string Homes = "/home",
        OfTheSystem = "/etc";

    private string PlaceOf(string path) => PlaceOf(path, _rootsAlone);

    private string PlaceOfFolder(string folder) =>
        Starts.Any(s => "/" + s.Path == folder) ? folder : PlaceOf(folder + "/");

    private string OnDisk(string path) => Path.Combine(_root, path);

    /// <summary>On a real server it is the same path, and not a second one in memory.</summary>
    private string OnServer(string path) => _root == "/" ? path : "/" + Path.GetRelativePath(_root, path);

    /// <summary>Breadth first and in name order, so that a server with many files gives the same answer each time.</summary>
    private void Walk()
    {
        foreach (var (start, depth) in Starts)
        {
            var entered = EnterStart(start, depth);
            var isRootsAlone =
                entered is not null
                && "/" + start is not (Homes or OfTheSystem)
                && OnlyOurs.Walk(entered.Path, _accounts, account: 0) is OnlyOurs.Way.Ours;
            lock (_lock)
            {
                if (_outOfTime)
                {
                    return;
                }

                if (isRootsAlone)
                {
                    _rootsAlone.Add("/" + start);
                }

                _waiting.RemoveFirst();
                if (entered is not null)
                {
                    _waiting.AddLast(entered);
                }
            }
        }
        while (!_stop.IsCancellationRequested)
        {
            Folder folder;
            lock (_lock)
            {
                if (_outOfTime || _full || _waiting.First is not { } first)
                {
                    return;
                }

                folder = first.Value;
            }
            if (!Look(folder))
            {
                return;
            }
        }
    }

    private Folder? EnterStart(string start, int depth)
    {
        var folder = Enter(_root, 0, depth, null);
        foreach (var step in start.Split('/'))
        {
            var next = new DirectoryInfo(Path.Combine(folder.Path, step));
            if (next.LinkTarget is not null)
            {
                lock (_lock)
                {
                    _links.Add(OnServer(next.FullName));
                }

                return null;
            }
            if (!next.Exists)
            {
                return null;
            }

            folder = Enter(next.FullName, 1, depth, folder);
        }
        return folder;
    }

    private static Folder Enter(string path, int depth, int maxDepth, Folder? above) =>
        FileStat.TryGet(path, out _, out var gid, out var mode, out _)
            ? new Folder(path, depth, maxDepth, above, gid, mode)
            : new Folder(path, depth, maxDepth, above, uint.MaxValue, UnixFileMode.None);

    /// <summary>One folder. What it held is added at the end and at once, so nobody sees half of it.</summary>
    private bool Look(Folder folder)
    {
        List<FileFact> found = [];
        List<Folder> inside = [];
        List<string> deeper = [],
            unknown = [],
            links = [],
            odd = [],
            services = [];
        FolderNames.Entry[] entries = [];
        var shut = false;
        var left = Math.Max(0, _limits.Entries - _entries); // only this thread changes the count
        try
        {
            if (FirstOf(folder.Path, left) is not { } first)
            {
                return false;
            }

            entries = first;
        }
        catch (DirectoryNotFoundException)
        {
            // Gone while we looked.
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            shut = true;
        }

        foreach (var (name, isOdd, mayHold) in entries.Take(left))
        {
            if (_stop.IsCancellationRequested)
            {
                return false;
            }

            var entry = new FileInfo(Path.Combine(folder.Path, name));
            var path = OnServer(entry.FullName);
            if (isOdd) // nobody can ask about it by this name
            {
                if (mayHold || LooksLikeSecret(name))
                {
                    odd.Add(path);
                }

                continue;
            }

            FileAttributes attributes;
            try
            {
                _limits.Asked?.Invoke(entry.FullName);
                attributes = entry.Attributes;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                shut = true; // it tells the names, and nothing about them
                continue;
            }
            if (attributes == NotThere)
            {
                continue; // gone while we looked
            }

            if (attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                // Said when it could hide something we look for: a folder, a file with such a name, or nobody knows what.
                if (
                    !SkippedFolders.Contains(name)
                    && !PublicFolders.Contains(path)
                    && (FileStat.IsFolder(entry.FullName) != false || LooksLikeSecret(name))
                    && !EndsWhereWeLook(entry.FullName)
                )
                {
                    links.Add(path);
                }

                if (
                    StartsServices(OnServer(folder.Path))
                    && (Tunnels.OfService(name) ?? Proxies.OfService(name)) is not null
                    && FileStat.IsFolder(entry.FullName) == false
                )
                {
                    services.Add(name);
                }

                continue;
            }
            if (attributes.HasFlag(FileAttributes.Directory))
            {
                if (SkippedFolders.Contains(name) || PublicFolders.Contains(path))
                {
                    continue;
                }

                if (folder.Depth < folder.MaxDepth)
                {
                    inside.Add(Enter(entry.FullName, folder.Depth + 1, folder.MaxDepth, folder));
                }
                else
                {
                    deeper.Add(path);
                }
            }
            else if (LooksLikeSecret(name))
            {
                if (FileStat.TryGet(entry.FullName, out var uid, out var gid, out var mode, out var time))
                {
                    var owner = _accounts.User(uid);
                    found.Add(
                        new FileFact(
                            path,
                            owner,
                            _accounts.Group(gid),
                            mode,
                            time,
                            mode.HasFlag(UnixFileMode.GroupRead)
                                && _accounts.Members(gid).Any(m => m != owner)
                                && LetsIn(folder, gid),
                            mode.HasFlag(UnixFileMode.OtherRead) && LetsIn(folder, null)
                        )
                    );
                }
                else if (entry.Exists)
                {
                    unknown.Add(path);
                    found.Add(new FileFact(path, "", "", entry.UnixFileMode, entry.LastWriteTimeUtc, false, false));
                }
            }
        }

        lock (_lock)
        {
            if (_outOfTime)
            {
                return false;
            }

            _found.AddRange(found);
            _deeper.AddRange(deeper);
            _unknown.AddRange(unknown);
            _inside.AddRange(links);
            _odd.AddRange(odd);
            _services.AddRange(services);
            _entries += Math.Min(entries.Length, left);
            if (shut)
            {
                _shut.Add(OnServer(folder.Path));
            }

            _full = entries.Length > left;
            if (!_full)
            {
                _waiting.RemoveFirst(); // else a part of it was not looked at, so it stays
            }

            foreach (var next in inside)
            {
                _waiting.AddLast(next);
            }

            return true;
        }
    }

    /// <summary>
    /// What a folder holds, in name order: the first of it, as many as are left to look at, and one more when there is more.
    /// A folder can have millions of names. We go through all of them, whatever their order on the disk, never hold more than
    /// these, and ask about none of the others. null: we were stopped on the way.
    /// </summary>
    private FolderNames.Entry[]? FirstOf(string folder, int left)
    {
        var first = new PriorityQueue<FolderNames.Entry, string>(LastNameFirst);
        foreach (var entry in (_limits.List ?? FolderNames.In)(folder))
        {
            if (_stop.IsCancellationRequested)
            {
                return null;
            }

            if (first.Count <= left)
            {
                first.Enqueue(entry, entry.Name);
            }
            else
            {
                first.EnqueueDequeue(entry, entry.Name);
            }
        }

        return [.. first.UnorderedItems.Select(i => i.Element).OrderBy(e => e.Name, StringComparer.Ordinal)];
    }

    private static readonly Comparer<string> LastNameFirst = Comparer<string>.Create(
        (a, b) => string.CompareOrdinal(b, a)
    );

    private const char NotUtf8 = '\uFFFD';
    private const FileAttributes NotThere = (FileAttributes)(-1);

    /// <summary>
    /// A link into one of the folders where the walk starts hides nothing: what it leads to is looked at there, or another
    /// gap says that it was not. A file has to have a name there that we look for, and no name on the way may be one that we skip.
    /// </summary>
    private bool EndsWhereWeLook(string link) =>
        FileStat.EndOf(link) is { } end
        && !end.Contains(NotUtf8)
        && Starts.Any(s => (end + "/").StartsWith(OnDisk(s.Path) + "/", StringComparison.Ordinal))
        && OnServer(end) is var there
        && !there.Split('/').Any(SkippedFolders.Contains)
        && !PublicFolders.Any(f => (there + "/").StartsWith(f + "/", StringComparison.Ordinal))
        && (FileStat.IsFolder(end) == true || LooksLikeSecret(Path.GetFileName(end)));

    /// <param name="group">null asks about everyone.</param>
    private static bool LetsIn(Folder? folder, uint? group)
    {
        for (; folder is not null; folder = folder.Above)
        {
            if (!folder.Mode.HasFlag(folder.Group == group ? UnixFileMode.GroupExecute : UnixFileMode.OtherExecute))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The files that we name, in name order. What we leave out and what we did not see is a gap.</summary>
    private (List<FileFact> Named, List<string> OnlyCounted) Report(List<Gap> gaps)
    {
        var unknown = _unknown.ToHashSet();
        var ranked = _found
            .OrderBy(f => f.Path, StringComparer.Ordinal)
            .GroupBy(f => (Place: PlaceOf(f.Path), Open: IsOpen(f), Unknown: unknown.Contains(f.Path)))
            .ToList();
        var named = ranked.SelectMany(g => g.Take(MostNamed)).OrderBy(f => f.Path, StringComparer.Ordinal).ToList();
        List<string> onlyCounted =
        [
            .. ranked.Where(g => g.Key.Open).SelectMany(g => g.Skip(MostNamed)).Select(f => f.Path),
        ];
        string[] looked = [.. named.Where(f => !unknown.Contains(f.Path)).Select(f => "file" + f.Path)];

        // We saw all of these files. Only one that is still open keeps its finding, else whoever closes the ones that we name
        // would never see it done.
        var stillOpen = onlyCounted.ToHashSet(); // the paths that we have already: there is no room for each one twice
        foreach (var rest in ranked.Where(g => !g.Key.Unknown && g.Count() > MostNamed).ToLookup(g => g.Key.Place))
        {
            var open = rest.Where(g => g.Key.Open).Sum(g => g.Count() - MostNamed);
            gaps.Add(
                new Gap(
                    $"{rest.Sum(g => g.Count() - MostNamed)} more secret-like files in {rest.Key}",
                    $"others can read {(open == 0 ? "none" : open)} of them, and we name only the first {MostNamed} that others can read and the first {MostNamed} that only their owner can",
                    Rule
                )
                {
                    OnlyPart = true,
                    Subjects = [$"file{rest.Key}/*"],
                    Except = [.. looked.Where(f => f.StartsWith($"file{rest.Key}/", StringComparison.Ordinal))],
                    OnlyThese = subject => stillOpen.Contains(subject["file".Length..]),
                }
            );
        }

        // Every path by its own name. A shorter pattern would cover folders we did look at, and then a finding that was
        // fixed there would stay open. Only where one place has too many of them, a pattern takes their place, for all that
        // is as deep as the least deep of them. We go breadth first, so most of what we looked at lies above that.
        void Add(string what, string why, IEnumerable<string> paths, Func<string, string[]> subjectsOf)
        {
            string[] subjects =
            [
                .. paths
                    .Distinct()
                    .Order(StringComparer.Ordinal)
                    .Select(subjectsOf)
                    .GroupBy(subjects => PlaceOf(subjects[0]["file".Length..]))
                    .SelectMany(g =>
                        g.Count() <= MostNamed
                            ? g.SelectMany(subjects => subjects)
                            : [AllFrom(g.Key, g.SelectMany(subjects => subjects).Min(Steps))]
                    ),
            ];
            if (subjects.Length > 0)
            {
                gaps.Add(
                    new Gap(what, why, Rule)
                    {
                        OnlyPart = true,
                        Subjects = subjects,
                        Except = looked,
                    }
                );
            }
        }

        static string[] Inside(string folder) => [$"file{folder}/*"];
        static string[] Itself(string path) => ["file" + path];
        static string[] Both(string path) => [.. Itself(path), .. Inside(path)];

        foreach (var link in _links)
        {
            Add("secret-like files under " + link, $"{link} is a link, and we follow no links", [link], Inside);
        }

        Add(
            $"secret-like files behind {_inside.Count} {(_inside.Count == 1 ? "link" : "links")}",
            "we follow no links",
            _inside,
            Both
        );
        var above = _odd.Select(p => Path.GetDirectoryName(p)!).Distinct().Order(StringComparer.Ordinal).ToList();
        Add(
            $"secret-like files in {_odd.Count} {(_odd.Count == 1 ? "folder or file" : "folders or files")} whose name we cannot read",
            (
                _odd.Count == 1
                    ? "its name is not valid UTF-8, and it is in "
                    : "their names are not valid UTF-8, and they are in "
            ) + SightOf.Some(above),
            _odd,
            path => Both(path.Replace(NotUtf8, '*'))
        );
        Add(
            $"secret-like files in {Counted(_shut.Count)}",
            _shut.Count == 1
                ? "we tried to look into it, and it did not let us in"
                : "we tried to look into them, and they did not let us in",
            _shut,
            Inside
        );
        Add(
            $"secret-like files in {Counted(_deeper.Count)} further down",
            "we go eight folders deep in /home, with /home itself as the first, and five elsewhere",
            _deeper,
            Inside
        );
        var stopped = _waiting.First is { } at ? $"we stopped in {OnServer(at.Value.Path)} after" : "";
        Add(
            "secret-like files in some folders of "
                + SightOf.Some([
                    .. _waiting.Select(f => PlaceOfFolder(OnServer(f.Path))).Distinct().Order(StringComparer.Ordinal),
                ]),
            _full
                ? $"{stopped} {_limits.Entries} files and folders, which is the most that one visit looks at"
                : $"{stopped} {_limits.Walk.TotalSeconds:0} seconds",
            _waiting.Select(f => OnServer(f.Path)),
            Inside
        );
        Add(
            "who can read some secret-like files",
            "we asked this system who owns them, and it would not say",
            _unknown,
            Itself
        );
        return (named, onlyCounted);
    }

    private static bool IsOpen(FileFact file) => file.OpenToEveryone || file.OpenToGroup;

    private static string AllFrom(string place, int steps) =>
        $"file{place}{string.Concat(Enumerable.Repeat("/*", steps - Steps(place)))}";

    private static int Steps(string path) => path.Count(c => c == '/');

    /// <summary>In "multi-user.target.wants" is a link for each service that starts with the server.</summary>
    private static bool StartsServices(string folder) =>
        folder.EndsWith(".wants", StringComparison.Ordinal) && folder.Contains("/systemd/", StringComparison.Ordinal);

    private static string Counted(int count) => $"{count} {(count == 1 ? "folder" : "folders")}";

    /// <summary>Let's Encrypt numbers what it keeps: "fullchain3.pem" is as public as "fullchain.pem".</summary>
    private static string WithoutNumber(string name) =>
        Path.GetFileNameWithoutExtension(name).TrimEnd([.. "0123456789"]) + Path.GetExtension(name);

    internal static bool LooksLikeSecret(string name)
    {
        var n = name.ToLowerInvariant();
        if (
            n.Contains("dhparam")
            || TemplateEndings.Any(n.EndsWith)
            || PublicCertificates.Contains(WithoutNumber(n))
            || SourceEndings.Any(n.EndsWith)
        )
        {
            return false;
        }

        return n is ".env" or "id_rsa" or "id_ed25519" or "id_ecdsa" or ".netrc" or ".pgpass"
            || n.StartsWith(".env.")
            || n.StartsWith("credentials")
            || n.Contains("kubeconfig")
            || n.EndsWith(".pem")
            || n.EndsWith(".key")
            || n.EndsWith(".pfx");
    }
}
