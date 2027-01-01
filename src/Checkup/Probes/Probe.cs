using System.Text.Json.Serialization;
using Checkup.Plugins;
using Checkup.Plugins.KnownHoles;
using Checkup.Run;

namespace Checkup.Probes;

/// <summary>How well a probe saw. "No finding" from a probe that did not see is not "fine". Off: its plugin is off, so nobody asked it.</summary>
public enum Sight
{
    Seen,
    NotAllowed,
    ToolMissing,
    NotPresent,
    Stale,
    Failed,
    Off,
}

public sealed record Observation(
    string Probe,
    Sight Sight,
    string? Why, // for anything but Seen: plain reason
    string? Unlock, // what would let us see it, as one sentence
    DateTimeOffset SeenAt,
    ProbeData? Data
)
{
    /// <summary>What the probe could not see although it saw the rest.</summary>
    public IReadOnlyList<Gap> Gaps { get; init; } = [];

    /// <summary>
    /// What is not here by the probe's own answer, although other servers have it, such as the parts of Flux. It becomes a
    /// gap for one visit when there still are findings about it: then it was here, and may only have stopped.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<AwayPart>? Away { get; init; }

    /// <summary>The gaps that a note tells.</summary>
    [JsonIgnore]
    public IEnumerable<Gap> ToldGaps => Gaps.Where(g => !g.OnlyKeeps);

    /// <summary>What the probe itself answered, when the visit made something else of it. null: Sight is its own answer.</summary>
    public Sight? OwnSight { get; init; }

    /// <summary>The kind of error, when our program ran into one. For whoever repairs it; no sentence says it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Fault { get; init; }
}

/// <summary>One part that is not here. What and Why are so whatever we found before, and only they are saved.</summary>
public sealed record AwayPart(string What, string Why)
{
    /// <summary>
    /// The gap that it is while there still are findings about it. A probe knows none, so it cannot say whether that is so.
    /// </summary>
    [JsonIgnore]
    public Gap? WithFindings { get; init; }
}

/// <summary>
/// One thing a probe did not see, why, and which rules it leaves unchecked. A finding of such a rule that is not
/// found this time is not gone: nobody looked. No rules means that no finding rests on it.
/// </summary>
public sealed record Gap(string What, string Why, params IReadOnlyList<string> Rules)
{
    /// <summary>The subjects nobody looked at, where the probe knows them. A "*" stands for any text. null: every subject.</summary>
    public IReadOnlyList<string>? Subjects { get; init; }

    /// <summary>Subjects that were looked at in spite of the gap, letter by letter: a "*" is one, as in the name of a certificate. Without them one gap that stays would keep a finding open for ever.</summary>
    public IReadOnlyList<string> Except { get; init; } = [];

    /// <summary>
    /// Whether a subject is one of those that are meant, where the probe saw every one of them. A finding about any other is
    /// then as good as looked at, and one about these is still there. There can be thousands, so no record has them. null:
    /// every subject counts, and nobody looked at it.
    /// </summary>
    [JsonIgnore]
    internal Func<string, bool>? OnlyThese { get; init; }

    /// <summary>It hides details of something, or a corner of a search, and not whole things such as sites. Only for the order in the weekly note.</summary>
    [JsonIgnore]
    public bool OnlyPart { get; init; }

    /// <summary>It is there on every visit until somebody changes something. A weekly note says it once.</summary>
    [JsonIgnore]
    public bool Standing { get; init; }

    /// <summary>It only keeps a finding from counting as gone. There is nothing that a person misses, so no note says it.</summary>
    [JsonIgnore]
    public bool OnlyKeeps { get; init; }

    /// <summary>How many lines of an answer we could not read, where that is the gap.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Lines { get; init; }

    /// <summary>What would close the gap, as one sentence.</summary>
    public string? Unlock { get; init; }
}

/// <summary>The closed set of things a probe can report. Never a dictionary of whatever was there.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(Listeners), "host.listeners")]
[JsonDerivedType(typeof(Updates), "host.updates")]
[JsonDerivedType(typeof(Basics), "host.basics")]
[JsonDerivedType(typeof(DockerState), "docker")]
[JsonDerivedType(typeof(KubeState), "kube")]
[JsonDerivedType(typeof(WebState), "web")]
[JsonDerivedType(typeof(ImageHolesData), "image_holes")]
public abstract record ProbeData;

public sealed record ProbeEnv(IRunner Runner, TimeProvider Clock, string Root, string DockerSocket, string? Kubeconfig)
{
    /// <summary>Somebody named the socket. If nothing is there, that is a mistake and not a server without Docker.</summary>
    public bool DockerSocketNamed { get; init; }

    /// <summary>We are root ourselves, so "only root may" explains nothing.</summary>
    public bool AsRoot { get; init; }

    /// <summary>What the owner chose for the plugin that this probe belongs to. null for the others.</summary>
    public PluginChoice? Choice { get; init; }

    /// <summary>For the probe of a plugin: its own way to the hosts on its label. null for the others, which ask nobody outside.</summary>
    internal Outside.Door? Door { get; init; }

    /// <summary>What the probes before this one saw in the same visit, in their order. The list is a copy that nobody can
    /// change. What stands in it is what the visit saves, so a probe of ours leaves the lists in there alone. The probe
    /// of a plugin gets a copy of everything.</summary>
    public IReadOnlyList<Observation> Earlier { get; init; } = [];
}

public interface IProbe
{
    string Id { get; }
    string Title { get; }

    /// <summary>For a probe that needs more time than the others. null, or less than they have: the same as they.</summary>
    TimeSpan? Limit => null;

    Task<Observation> RunAsync(ProbeEnv env, CancellationToken ct);
}

public static class ProbeList
{
    /// <summary>In the order of a visit. Each probe can see what the ones before it saw.</summary>
    public static IReadOnlyList<IProbe> All { get; } =
    [new HostListeners(), new HostUpdates(), new HostBasics(), new Docker(), new Kube(), new ImageHoles(), new Web()];

    /// <summary>More than a probe needs that asks for nothing else. A probe has shorter limits of its own for each step.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(3);

    /// <param name="usual">What a probe has that asks for nothing.</param>
    internal static TimeSpan LimitOf(IProbe probe, TimeSpan? usual = null) =>
        (usual ?? Limit) is var least && probe.Limit is { } more && more > least ? more : least;

    /// <summary>
    /// An exception inside a probe stops here and becomes something we could not see. So does a probe that hangs: a
    /// read from a dead network folder cannot be stopped, so we leave it behind and go on.
    /// </summary>
    public static async Task<Observation> RunGuarded(
        IProbe probe,
        ProbeEnv env,
        CancellationToken ct,
        TimeSpan? limit = null
    )
    {
        Observation Failed(string why, string unlock) =>
            new(probe.Id, Sight.Failed, why, unlock, env.Clock.GetUtcNow(), null);
        var time = limit ?? Limit;
        // Not disposed: a probe we left behind still looks at it, and has to see that it was stopped.
        var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stop.CancelAfter(time);
        var running = Task.Run(() => probe.RunAsync(env, stop.Token), CancellationToken.None);
        try
        {
            return await running.WaitAsync(time + TimeSpan.FromSeconds(1), ct);
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            // The program is about to end. The probe gets a moment to stop the command it started.
            await Task.WhenAny(running, Task.Delay(TimeSpan.FromSeconds(1), CancellationToken.None));
            ct.ThrowIfCancellationRequested();
            throw;
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            return e is TimeoutException or OperationCanceledException && stop.IsCancellationRequested
                ? Failed(
                    $"this was not finished after {(int)time.TotalSeconds} seconds, so we stopped waiting",
                    "If that happens again, look for a network folder that no longer answers."
                )
                : Failed(
                    "our program ran into something it did not expect"
                        + (Notes.Fault.InWords(e) is { } words ? ": " + words : ""),
                    "This is a fault in our program. A report with this line, and with what \"fault\" says in observations.json, helps us fix it. That file is in the data folder, under visits and the time of this visit."
                ) with
                {
                    Fault = e.GetType().Name,
                };
        }
    }
}

public static class SightOf
{
    /// <summary>For output that is a list with one thing per line. A line we cannot read is never dropped in silence.</summary>
    internal static string UnreadLines(int count, string tool) =>
        $"we asked {tool}, and could not read {count} {(count == 1 ? "line" : "lines")} of its answer";

    /// <summary>The first three, and how many more there are.</summary>
    internal static string Some(IReadOnlyList<string> names) =>
        names.Count > 3 ? $"{string.Join(", ", names.Take(3))} and {names.Count - 3} more"
        : names.Count > 1 ? $"{string.Join(", ", names.SkipLast(1))} and {names[^1]}"
        : string.Concat(names);

    /// <summary>Also looks at how the program ended. Cut-off output is never read in part.</summary>
    /// <param name="done">The exit codes that mean it ran to its end. null: only 0.</param>
    public static (Sight Sight, string Why) Result(RunResult result, string tool, IReadOnlyList<int>? done = null) =>
        result.Way is not null ? (Sight.NotAllowed, result.StderrHead) // another account could change the program
        : result.Outcome != RunOutcome.Ok ? Outcome(result.Outcome, tool)
        : result.Truncated ? (Sight.Failed, $"the list from {tool} was longer than we read")
        : !(done ?? [0]).Contains(result.ExitCode) ? (Sight.Failed, $"{tool} ended with an error")
        : (Sight.Seen, "");

    public static (Sight Sight, string Why) Outcome(RunOutcome outcome, string tool) =>
        outcome switch
        {
            RunOutcome.Ok => (Sight.Seen, ""),
            RunOutcome.NotAllowed => (Sight.NotAllowed, $"we may not run {tool}"),
            RunOutcome.Missing => (Sight.ToolMissing, $"{tool} is not installed"),
            RunOutcome.Timeout => (Sight.Failed, $"{tool} did not answer in time"),
            _ => (Sight.Failed, $"{tool} could not be started"),
        };
}
