namespace Checkup.Probes;

/// <summary>Who is in which group, from /etc/passwd and /etc/group: by the group's own list and by the account's first group.</summary>
internal sealed class Accounts
{
    private readonly Dictionary<string, string> _users = [];
    private readonly Dictionary<string, string> _groups = [];
    private readonly ILookup<string, string> _members;
    private readonly List<string[]> _lines;
    private Lazy<bool> _hasAll = new(true);

    private Accounts(List<string[]> users, List<string[]> groups)
    {
        _lines = users;
        foreach (var u in users)
        {
            _users.TryAdd(u[2], u[0]);
        }

        foreach (var g in groups)
        {
            _groups.TryAdd(g[2], g[0]);
        }
        // Root is left out: it can do everything anyway.
        _members = groups
            .SelectMany(g => g[3].Split(',', StringSplitOptions.RemoveEmptyEntries).Select(m => (Gid: g[2], Name: m)))
            .Concat(users.Select(u => (Gid: u[3], Name: u[0])))
            .Where(m => m.Name != "root")
            .Distinct()
            .ToLookup(m => m.Gid, m => m.Name);
    }

    public static Accounts Read(string root, List<Gap> gaps) =>
        new(Table(root, "passwd", gaps), Table(root, "group", gaps)) { _hasAll = new(() => HasAll(root)) };

    /// <summary>What the system shows for an account that has no number here: "nobody", or its number.</summary>
    private const uint NoNumberHere = 65534;

    /// <summary>
    /// In a container with accounts of its own the files of all others show the same owner, whoever that is outside. It may
    /// also really be nobody's. We cannot tell the two apart, so this is a "maybe".
    /// </summary>
    public bool IsOfNobodyHere(uint uid) => uid == NoNumberHere && !_hasAll.Value;

    /// <summary>Whether every account of the server has its own number here. It is one line then: 0 0 4294967295.</summary>
    private static bool HasAll(string root)
    {
        try
        {
            var map = RegularFile.ReadText(Path.Combine(root, "proc/self/uid_map"));
            return map.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) is ["0", "0", "4294967295"];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return true; // a system without /proc, or one that has no such thing
        }
    }

    /// <summary>The list of accounts had a line that we could read.</summary>
    public bool KnowsUsers => _users.Count > 0;

    public string User(uint uid) => _users.GetValueOrDefault(uid.ToString(), uid.ToString());

    public string Group(uint gid) => _groups.GetValueOrDefault(gid.ToString(), gid.ToString());

    public IEnumerable<string> Members(uint gid) => _members[gid.ToString()];

    /// <summary>Whether nobody but this account (and root) is in the group. False when we do not know the group or the account.</summary>
    public bool IsAlone(uint uid, uint gid) =>
        _groups.ContainsKey(gid.ToString())
        && _users.TryGetValue(uid.ToString(), out var name)
        && Members(gid).All(m => m == name);

    public IReadOnlyList<string> MembersOf(string group) =>
        [.. _groups.Where(g => g.Value == group).SelectMany(g => _members[g.Key]).Distinct()];

    /// <summary>The accounts that have this as their main group. Nobody can be taken out of that.</summary>
    public IReadOnlyList<string> WithMainGroup(string group) =>
        [.. _lines.Where(u => u[0] != "root" && IsMain(u, group)).Select(u => u[0]).Distinct()];

    /// <summary>The group is the account's main group, and nobody can sign in with it. An account can have several lines: then all of them say so. Of one without a line we do not know it.</summary>
    public bool IsOnlyForAProgram(string account, string group) =>
        _lines.Where(u => u[0] == account).ToList() is { Count: > 0 } lines
        && lines.All(u =>
            IsMain(u, group) && u.Length > 6 && Path.GetFileName(u[6].AsSpan().TrimEnd()) is "nologin" or "false"
        );

    private bool IsMain(string[] line, string group) => _groups.GetValueOrDefault(line[3]) == group;

    private static List<string[]> Table(string root, string name, List<Gap> gaps)
    {
        void Miss(string why) =>
            gaps.Add(new Gap("who is in which group", why, "R-PRIV-04", "R-PRIV-05", "R-SECRET-01"));
        try
        {
            // Lines with + or - point to a directory service, which we do not ask.
            var lines = RegularFile
                .ReadLines(Path.Combine(root, "etc", name))
                .Where(l => !string.IsNullOrWhiteSpace(l) && l[0] is not ('#' or '+' or '-'))
                .Select(l => l.Split(':'))
                .ToList();
            var whole = lines.Where(l => l.Length >= 4 && uint.TryParse(l[2], out _)).ToList();
            if (whole.Count < lines.Count)
            {
                Miss(
                    $"we could not read {lines.Count - whole.Count} {(lines.Count - whole.Count == 1 ? "line" : "lines")} of /etc/{name}"
                );
            }

            // Every system has accounts and groups, so an empty file is one that somebody broke.
            if (lines.Count == 0)
            {
                Miss($"/etc/{name} names nobody");
            }

            return whole;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Miss($"we could not read /etc/{name}");
            return [];
        }
    }
}
