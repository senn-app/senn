using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Checkup.Reach;
using Checkup.Run;

namespace Checkup.Probes;

/// <summary>SizeBytes is what programs can use (used plus available), the same base df takes for its percentage.</summary>
public sealed record Disk(string Mount, string FsType, long SizeBytes, long UsedBytes);

/// <summary>
/// Never the content. Owner and Group are empty when the system would not say. OpenToGroup and OpenToEveryone say who
/// can really read it: the folders above have to let them in too, and a group with nobody else in it opens nothing.
/// </summary>
public sealed record FileFact(
    string Path,
    string Owner,
    string Group,
    UnixFileMode Mode,
    DateTimeOffset ModTime,
    bool OpenToGroup,
    bool OpenToEveryone
);

public sealed record Basics(
    IReadOnlyList<Disk> Disks,
    IReadOnlyList<string>? FailedUnits, // null: not known
    IReadOnlyDictionary<string, IReadOnlyList<string>> RootEquivalent, // group → members
    IReadOnlyList<FileFact> SecretLikeFiles
) : ProbeData
{
    /// <summary>Folders such as /srv in which only root can make a folder. It decides which files count together, and is not kept.</summary>
    [JsonIgnore]
    internal IReadOnlySet<string> RootsAlone { get; init; } = new HashSet<string>();

    /// <summary>Files like those above that others can read, beyond the ones that we name. The note counts them, and they are not kept.</summary>
    [JsonIgnore]
    internal IReadOnlyList<string> OnlyCounted { get; init; } = [];

    /// <summary>Tunnel programs that start with the server, by the names in Tunnels. Of other services we keep nothing.</summary>
    public IReadOnlyList<string> TunnelUnits { get; init; } = [];

    /// <summary>The same for web servers and proxies, by the names in Proxies.</summary>
    public IReadOnlyList<string> ProxyUnits { get; init; } = [];

    /// <summary>Whether LXD is there or the system brings it when a member of the group lxd asks. null: we could not tell, or nobody is in that group.</summary>
    public bool? HasLxd { get; init; }

    /// <summary>Of the members in RootEquivalent, those that have the group as their main group: group → accounts.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> ByMainGroup { get; init; } =
        new Dictionary<string, IReadOnlyList<string>>();
}

/// <summary>Disks, failed services, who is as powerful as root, and files that look like they hold a secret.</summary>
internal sealed partial class HostBasics(SecretWalk.Limits limits) : IProbe
{
    public HostBasics()
        : this(new SecretWalk.Limits()) { }

    private static readonly string[] PowerfulGroups = ["sudo", "docker", Lxd.Group, "root"];

    // Images are always full, by design. And efivarfs is the memory of the firmware: without what is in there a server may not start.
    private static readonly string[] NoDisks =
    [
        "squashfs",
        "fuse.squashfuse",
        "fuse.snapfuse",
        "iso9660",
        "erofs",
        "efivarfs",
    ];
    private static readonly string[] OfTheKernel = ["/sys/", "/proc/", "/dev/"]; // nobody makes room there
    private static readonly string[] UnitEndings =
    [
        ".service",
        ".socket",
        ".timer",
        ".mount",
        ".automount",
        ".swap",
        ".target",
        ".path",
        ".slice",
        ".scope",
        ".device",
    ];

    internal const string Name = "host.basics";
    public string Id => Name;
    public string Title => "Disks, failed services, powerful groups, and files with secret-like names (never opened)";

    public async Task<Observation> RunAsync(ProbeEnv env, CancellationToken ct)
    {
        var gaps = new List<Gap>();
        var disks = Disks(await env.Runner.RunAsync(new CommandId("df.all"), ct), gaps);
        var units = FailedUnits(await env.Runner.RunAsync(new CommandId("systemctl.failed"), ct), gaps);
        var accounts = Accounts.Read(env.Root, gaps);
        var powerful = Powerful(accounts);
        var (files, services, rootsAlone, onlyCounted) = await SecretWalk.RunAsync(
            env.Root,
            accounts,
            limits,
            gaps,
            ct
        );
        return new Observation(
            Id,
            Sight.Seen,
            null,
            null,
            env.Clock.GetUtcNow(),
            new Basics(disks, units, powerful, files)
            {
                RootsAlone = rootsAlone,
                OnlyCounted = onlyCounted,
                HasLxd = powerful.ContainsKey(Lxd.Group) ? Lxd.IsThere(env.Root) : null,
                ByMainGroup = powerful
                    .Select(g => (Group: g.Key, Accounts: accounts.WithMainGroup(g.Key).Intersect(g.Value).ToList()))
                    .Where(g => g.Accounts.Count > 0)
                    .ToDictionary(g => g.Group, IReadOnlyList<string> (g) => g.Accounts),
                TunnelUnits =
                [
                    .. services
                        .Except(units ?? [])
                        .Select(Tunnels.OfService)
                        .OfType<string>()
                        .Distinct()
                        .Order(StringComparer.Ordinal),
                ],
                ProxyUnits =
                [
                    .. services
                        .Except(units ?? [])
                        .Select(Proxies.OfService)
                        .OfType<string>()
                        .Distinct()
                        .Order(StringComparer.Ordinal),
                ],
            }
        )
        {
            Gaps = gaps,
        };
    }

    /// <summary>The lines, and null with a gap when there are none to read.</summary>
    private static string[]? Lines(RunResult result, string tool, string what, string rule, List<Gap> gaps)
    {
        var (sight, why) = SightOf.Result(result, tool);
        // df ends with an error when one of many disks refuses, and still lists the others.
        var some = result is { Outcome: RunOutcome.Ok, Truncated: false, Stdout.Length: > 0 };
        if (sight != Sight.Seen && !some)
        {
            gaps.Add(new Gap(what, why, rule) { Unlock = result.Way });
        }

        return sight == Sight.Seen || some
            ? [.. Encoding.UTF8.GetString(result.Stdout.Span).Split('\n').Where(l => !string.IsNullOrWhiteSpace(l))]
            : null;
    }

    private static List<Disk> Disks(RunResult result, List<Gap> gaps)
    {
        const string what = "how full the disks are",
            rule = "R-HOUSE-01";
        if (Lines(result, "df", what, rule, gaps) is not { } lines)
        {
            return [];
        }

        if (lines.Length == 0 || !lines[0].StartsWith("Filesystem") || !lines[0].TrimEnd().EndsWith("Mounted on"))
        {
            gaps.Add(new Gap(what, "we asked df, and could not read its answer", rule));
            return [];
        }
        if (lines.Length == 1 && result.ExitCode == 0)
        {
            gaps.Add(new Gap(what, "we asked df, and it named no disk", rule));
        }

        var disks = new List<Disk>();
        var unread = 0;
        foreach (var line in lines.Skip(1))
        {
            if (DiskLine().Match(line) is not { Success: true } m)
            {
                unread++;
                continue;
            }
            // Some file systems have no size ("-" or 0). They cannot fill up.
            if (
                !NoDisks.Contains(m.Groups["type"].Value)
                && !OfTheKernel.Any(f => (m.Groups["mount"].Value + "/").StartsWith(f, StringComparison.Ordinal))
                && long.TryParse(m.Groups["used"].Value, out var used)
                && long.TryParse(m.Groups["free"].Value, out var free)
                && used + free > 0
            )
            {
                disks.Add(new Disk(m.Groups["mount"].Value, m.Groups["type"].Value, (used + free) * 1024, used * 1024));
            }
        }
        string[] seen = [.. disks.Select(d => "disk" + d.Mount)];
        if (result.ExitCode != 0)
        {
            gaps.Add(
                new Gap("some disks", "we asked df, and it ended with an error and did not list all of them", rule)
                {
                    Except = seen,
                }
            );
        }

        if (unread > 0)
        {
            gaps.Add(new Gap("some disks", SightOf.UnreadLines(unread, "df"), rule) { Except = seen });
        }

        return disks;
    }

    // Filesystem Type 1024-blocks Used Available Capacity Mounted on. The first and the last may hold spaces.
    [GeneratedRegex(
        @"^\S.*?\s+(?<type>\S+)\s+(?:\d+|-)\s+(?<used>\d{1,15}|-)\s+(?<free>\d{1,15}|-)\s+(?:\d+%|-)\s+(?<mount>/.*)$",
        RegexOptions.None,
        250
    )]
    private static partial Regex DiskLine();

    private static List<string>? FailedUnits(RunResult result, List<Gap> gaps)
    {
        const string what = "which services have failed",
            rule = "R-QUIET-03";
        if (Lines(result, "systemctl", what, rule, gaps) is not { } lines)
        {
            return null;
        }
        // UNIT LOAD ACTIVE SUB DESCRIPTION, after a dot on some systems. ACTIVE is "failed" for all we asked for.
        var units = lines
            .Select(l => l.TrimStart('●', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Select(p => p is [var unit, _, "failed", ..] && UnitEndings.Any(unit.EndsWith) ? unit : null)
            .ToList();
        var unread = units.Count(u => u is null);
        if (unread == 0 && result.ExitCode == 0)
        {
            return units!;
        }

        gaps.Add(
            new Gap(
                what,
                unread > 0
                    ? SightOf.UnreadLines(unread, "systemctl")
                    : "we asked systemctl, and it ended with an error",
                rule
            )
        );
        return units.Count == unread ? null : [.. units.OfType<string>()];
    }

    private static Dictionary<string, IReadOnlyList<string>> Powerful(Accounts accounts) =>
        PowerfulGroups
            .Select(g => (Group: g, Members: accounts.MembersOf(g)))
            .Select(g =>
                g.Group == Lxd.Group ? g with { Members = [.. g.Members.Where(m => !Lxd.IsItsOwn(m, accounts))] } : g
            )
            .Where(g => g.Members.Count > 0)
            .ToDictionary(g => g.Group, g => g.Members);
}
