using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Checkup.Run;

namespace Checkup.Probes;

/// <summary>A count of -1 and null mean: not known.</summary>
public sealed record Updates(
    int Total,
    int Security,
    int Esm,
    bool RebootRequired,
    bool? UnattendedEnabled,
    DateTimeOffset? UnattendedLastRun,
    // null: there are no lists that count
    TimeSpan? ListsAge
) : ProbeData;

/// <summary>Pending system updates on Ubuntu and Debian, from the Ubuntu Pro client or from apt.</summary>
internal sealed class HostUpdates : IProbe
{
    private static readonly TimeSpan TooOld = TimeSpan.FromDays(7);
    private const string LoadThem = "run apt update as root, or switch on the daily refresh of the package lists.";

    private const string ListFolder = "var/lib/apt/lists",
        ShutLists = "we could not read the package lists, so we cannot tell";

    private const string AskApt = "To find out why, run apt list --upgradable by hand and see what it answers.";

    public string Id => "host.updates";
    public string Title => "Pending system updates, restarts and automatic updates";

    public async Task<Observation> RunAsync(ProbeEnv env, CancellationToken ct)
    {
        var now = env.Clock.GetUtcNow();
        var noLists = NoLists(env.Root);
        TimeSpan? age = noLists is null ? ListsAge(env.Root, now) : null;
        var pro = await env.Runner.RunAsync(new CommandId("pro.updates"), ct);
        var (sight, why) = SightOf.Result(pro, "pro");
        Updates? data = null;
        IReadOnlyList<Gap> gaps = [];

        if (sight == Sight.Seen)
        {
            if (Parse(pro) is { Summary: { } counts } answer)
            {
                (data, gaps) = await FromPro(env, counts, answer.Waiting(counts), age, ct);
            }
            else
            {
                (sight, why) = (Sight.Failed, "pro gave an answer we could not read");
            }
        }

        if (data is null)
        {
            var apt = await env.Runner.RunAsync(new CommandId("apt.upgradable"), ct);
            if (apt.Outcome == RunOutcome.Missing && pro.Outcome == RunOutcome.Missing)
            {
                return new Observation(Id, Sight.NotPresent, "this system does not use apt", null, now, null);
            }

            if (SightOf.Result(apt, "apt") is var (aptSight, aptWhy) && aptSight != Sight.Seen)
            {
                // Without pro it was apt that had to answer, and nobody can run by hand what is not there.
                if (pro.Outcome == RunOutcome.Missing)
                {
                    return new Observation(Id, aptSight, aptWhy, apt.Way ?? AskApt, now, null);
                }

                return new Observation(
                    Id,
                    sight,
                    why,
                    pro.Way
                        ?? "To find out why, run pro api u.pro.packages.updates.v1 by hand and see what it answers.",
                    now,
                    null
                );
            }

            // Also when nothing waits, apt says that it looked.
            if (apt.Stdout.Span.Trim(" \n"u8).IsEmpty)
            {
                return new Observation(Id, Sight.Failed, "apt gave an empty answer", AskApt, now, null);
            }

            var list = AptList.Read(Encoding.UTF8.GetString(apt.Stdout.Span));
            if (list.Waiting.Count == 0 && list.Unread > 0)
            {
                return new Observation(Id, Sight.Failed, "apt gave an answer we could not read", AskApt, now, null);
            }

            data = new Updates(
                list.Waiting.Count,
                list.Waiting.Count(w => w.IsSecurity),
                0,
                RebootFile(env.Root),
                null,
                null,
                age
            );
            var isMissing = pro.Outcome == RunOutcome.Missing;
            gaps =
            [
                new Gap(
                    "whether automatic updates are on",
                    isMissing
                        ? "we only know how to ask Ubuntu's pro for that, and it is not installed"
                        : $"{why}, and apt does not tell",
                    "R-UPD-04"
                )
                {
                    Unlock = pro.Way,
                },
                // Without lists nobody can tell which updates wait, and that is said below.
                .. age is null
                    ? (Gap[])[]
                    :
                    [
                        new Gap(
                            "which updates come from Ubuntu's extended support (ESM)",
                            isMissing
                                ? "only Ubuntu's pro tells that, and it is not installed"
                                : $"{why}, and apt does not tell",
                            "R-UPD-05"
                        )
                        {
                            Unlock = pro.Way,
                            OnlyKeeps = !SystemNames(env.Root).Contains("ubuntu"), // Debian has no such support
                        },
                        // Both count each package once. But where a pin keeps one from every update, pro counts it, and apt
                        // does not list it. So what pro counted is not gone because pro is silent once.
                        .. isMissing || !HasPins(env.Root)
                            ? (Gap[])[]
                            :
                            [
                                new Gap(
                                    "whether updates wait for packages that are pinned to a version",
                                    $"{why}, and apt leaves them out",
                                    "R-UPD-01",
                                    "R-UPD-02"
                                )
                                {
                                    Unlock = pro.Way,
                                },
                            ],
                    ],
                .. list.Unread == 0
                    ? (Gap[])[]
                    : [new Gap("some updates", SightOf.UnreadLines(list.Unread, "apt"), "R-UPD-01", "R-UPD-02")],
                .. OtherArchives.Untold(
                    Others(env.Root) is var others
                        ? list
                            .Waiting.Where(w => !w.IsSecurity && w.Archives.All(others.HasSuite))
                            .Select(w => w.Package)
                        : []
                ),
            ];
        }

        // Without lists both programs answer that nothing waits, and they do not say that they had nothing to look in.
        if (noLists is not null)
        {
            data = data with { Total = -1, Security = -1, Esm = -1 };
            gaps =
            [
                new Gap("which updates wait", noLists, "R-UPD-01", "R-UPD-02", "R-UPD-05")
                {
                    Unlock =
                        noLists == ShutLists
                            ? $"To find out why, look who may read the folder /{ListFolder}."
                            : "To load them, " + LoadThem,
                },
                .. gaps,
            ];
        }

        if (age > TooOld)
        {
            return new Observation(
                Id,
                Sight.Stale,
                $"the package lists are {(int)age.Value.TotalDays} days old",
                "To see what waits today, " + LoadThem,
                now,
                data
            )
            {
                Gaps = gaps,
            };
        }

        return new Observation(Id, Sight.Seen, null, null, now, data) { Gaps = gaps };
    }

    private static async Task<(Updates, IReadOnlyList<Gap>)> FromPro(
        ProbeEnv env,
        ProSummary counts,
        IReadOnlyList<IGrouping<string, ProUpdate>>? ordinary,
        TimeSpan? age,
        CancellationToken ct
    )
    {
        var reboot = Parse(await env.Runner.RunAsync(new CommandId("pro.reboot"), ct));
        var auto = Parse(await env.Runner.RunAsync(new CommandId("pro.unattended"), ct));
        // The time comes without a zone and is the server's local time.
        DateTimeOffset? lastRun = DateTimeOffset.TryParse(
            auto?.LastRun,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeLocal | DateTimeStyles.AdjustToUniversal,
            out var at
        )
            ? at
            : null;
        var data = new Updates(
            ordinary is null ? counts.Total : counts.Security + counts.EsmApps + counts.EsmInfra + ordinary.Count,
            counts.Security,
            counts.EsmApps + counts.EsmInfra,
            reboot?.RebootRequired is { } said
                ? said.StartsWith("yes", StringComparison.Ordinal)
                : RebootFile(env.Root),
            auto?.Running,
            lastRun,
            age
        );
        var others = Others(env.Root);
        IReadOnlyList<Gap> automatic =
            auto?.Running is null
                ? [new Gap("whether automatic updates are on", "we asked pro, and it did not say", "R-UPD-04")]
            : lastRun is null && !string.IsNullOrEmpty(auto.LastRun)
                ?
                [
                    new Gap(
                        "when automatic updates last ran",
                        "we asked pro, and could not read the time it gave",
                        "R-UPD-04"
                    ),
                ]
            : [];
        return (
            data,
            [
                .. automatic,
                .. OtherArchives.Untold(
                    (ordinary ?? []).Where(p => p.All(u => others.HasHost(u.Origin))).Select(p => p.Key)
                ),
            ]
        );
    }

    /// <summary>
    /// Whether somebody told apt which versions to prefer. The names of the files are enough. Ubuntu's own two are on every
    /// server with pro, and hold nothing back. Where we may not look there can be one.
    /// </summary>
    private static bool HasPins(string root)
    {
        try
        {
            return File.Exists(Path.Combine(root, "etc/apt/preferences"))
                || Directory
                    .EnumerateFiles(Path.Combine(root, "etc/apt/preferences.d"))
                    .Any(f => Path.GetFileName(f) is not ("ubuntu-pro-esm-apps" or "ubuntu-pro-esm-infra"));
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static bool RebootFile(string root) => File.Exists(Path.Combine(root, "var/run/reboot-required"));

    /// <summary>
    /// Why nobody can tell from the package lists what waits. null: those of the system itself are there. The folder can
    /// be there and empty, with a date of its own: a fresh image, or somebody cleaned up. And the list of another archive,
    /// Docker's for example, says nothing about the updates of the system.
    /// </summary>
    private static string? NoLists(string root)
    {
        try
        {
            var files = Directory
                .EnumerateFiles(Path.Combine(root, ListFolder))
                .Select(f => Path.GetFileName(f))
                .ToList();
            var lists = files.Where(PackageLists.IsList).ToList();
            var system = SystemNames(root);
            return lists.Count == 0 ? "the package lists are missing, so nobody can tell"
                : files.Any(f => IsOf(system, root, f, lists)) ? null
                : "we found no package list of the system's own archive, so nobody can tell";
        }
        catch (DirectoryNotFoundException)
        {
            return "the package lists are missing, so nobody can tell";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return ShutLists;
        }
    }

    /// <summary>
    /// Beside its lists each archive has a file that says whose they are, with a name that begins as theirs do. A copy of
    /// the archive at another address says the same, so the address does not matter.
    /// </summary>
    private static bool IsOf(HashSet<string> system, string root, string file, List<string> lists)
    {
        if (
            !PackageLists.IsAbout(file)
            || !lists.Any(l => l.StartsWith(PackageLists.Start(file), StringComparison.Ordinal))
        )
        {
            return false;
        }

        var about = RegularFile.ReadLines(Path.Combine(root, ListFolder, file));
        return PackageLists.Field(about, PackageLists.Origin) is { } origin && system.Contains(origin);
    }

    /// <summary>What the system calls itself, and what it is made from: Linux Mint takes most of its packages from Ubuntu.</summary>
    private static HashSet<string> SystemNames(string root) => Names(root, "ID", "ID_LIKE");

    private static OtherArchives Others(string root) =>
        OtherArchives.In(Path.Combine(root, ListFolder), Names(root, "ID").FirstOrDefault(), SystemNames(root));

    private static HashSet<string> Names(string root, params string[] keys)
    {
        try
        {
            return RegularFile
                .ReadLines(Path.Combine(root, "etc/os-release"))
                .Select(l => l.Split('=', 2))
                .Where(l => l is [var key, _] && keys.Contains(key))
                .SelectMany(l => l[1].Trim('"', '\'').Split(' ', StringSplitOptions.RemoveEmptyEntries))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>
    /// A refresh that brings nothing new leaves the folder's own time alone, so the stamp counts too.
    /// Without either we cannot say how old the lists are, and treat them as old.
    /// </summary>
    private static TimeSpan ListsAge(string root, DateTimeOffset now)
    {
        var newest = new[] { "var/lib/apt/lists", "var/lib/apt/periodic/update-success-stamp" }
            .Select(p => Path.Combine(root, p))
            .Where(Path.Exists)
            .Select(p => new DateTimeOffset(File.GetLastWriteTimeUtc(p)))
            .DefaultIfEmpty(now - TimeSpan.FromDays(3650))
            .Max();
        return newest > now ? TimeSpan.Zero : now - newest;
    }

    private static ProAttributes? Parse(RunResult result)
    {
        if (SightOf.Result(result, "pro").Sight != Sight.Seen)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize(result.Stdout.Span, ProJson.Default.ProAnswer)?.Data?.Attributes;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

internal sealed record ProAnswer([property: JsonPropertyName("data")] ProData? Data);

internal sealed record ProData([property: JsonPropertyName("attributes")] ProAttributes? Attributes);

internal sealed record ProAttributes(
    [property: JsonPropertyName("summary")] ProSummary? Summary,
    [property: JsonPropertyName("updates")] IReadOnlyList<ProUpdate?>? Updates,
    [property: JsonPropertyName("reboot_required")] string? RebootRequired,
    [property: JsonPropertyName("unattended_upgrades_running")] bool? Running,
    [property: JsonPropertyName("unattended_upgrades_last_run")] string? LastRun
)
{
    /// <summary>
    /// The packages for which only ordinary updates wait. pro has an entry for each version that is newer than the installed
    /// one, so a package can be there often. null: the list does not fit its own summary.
    /// </summary>
    public IReadOnlyList<IGrouping<string, ProUpdate>>? Waiting(ProSummary counts) =>
        Updates is { } all && all.Count == counts.Total && all.All(u => u is { Package: not null, From: not null })
            ? [.. all.OfType<ProUpdate>().GroupBy(u => u.Package!).Where(p => p.All(u => u.From == ProUpdate.Ordinary))]
            : null;
}

/// <summary>One version that is newer than the installed one. Origin is the host it comes from.</summary>
internal sealed record ProUpdate(
    [property: JsonPropertyName("package")] string? Package,
    [property: JsonPropertyName("origin")] string? Origin,
    [property: JsonPropertyName("provided_by")] string? From
)
{
    public const string Ordinary = "standard-updates";
}

internal sealed record ProSummary(
    [property: JsonPropertyName("num_updates"), JsonRequired] int Total,
    [property: JsonPropertyName("num_standard_security_updates"), JsonRequired] int Security,
    [property: JsonPropertyName("num_esm_apps_updates"), JsonRequired] int EsmApps,
    [property: JsonPropertyName("num_esm_infra_updates"), JsonRequired] int EsmInfra
);

[JsonSerializable(typeof(ProAnswer))]
internal sealed partial class ProJson : JsonSerializerContext;
