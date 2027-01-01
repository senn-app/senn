using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;
using Checkup.Json;
using Checkup.Redact;
using Checkup.Run;

namespace Checkup.Probes;

/// <summary>A port of the server itself. Ip is empty for all addresses, Proto is "tcp", "udp" or "sctp".</summary>
public sealed record HostPort(string Ip, int Port, string Proto);

public sealed record KContainer(
    string Name,
    string Image,
    string ImageDigest,
    long? RunAsUser,
    bool? RunAsNonRoot,
    bool Privileged,
    bool HasLiveness,
    bool HasReadiness,
    IReadOnlyList<HostPort> HostPorts,
    IReadOnlyList<Mount> HostMounts,
    IReadOnlyList<string> EnvNames,
    IReadOnlyList<string> SecretRefs,
    int Restarts,
    string Waiting
)
{
    /// <summary>A check that runs until the container has started, and never again.</summary>
    public bool HasStartCheck { get; init; }

    /// <summary>It runs, or it ended and is started again. Not one that is done, and not one that never started.</summary>
    public bool Runs { get; init; }

    /// <summary>
    /// A step before the start, or a container that somebody attached by hand, that is not over. It has all the rights of its
    /// setup, and nobody writes a health check for one.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsStep { get; init; }

    /// <summary>
    /// The different ways in which its copies are set up, in an order that stays. null: they are all alike. The container
    /// itself has what any of them has, so nothing that one copy may do is hidden by another one.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<KContainer>? Setups { get; init; }

    /// <summary>For what is true of one copy and not of another, as the image and the user.</summary>
    internal IReadOnlyList<KContainer> EachSetup() => Setups ?? [this];
}

/// <summary>Labels holds only the ones a service of the same namespace selects by.</summary>
public sealed record Workload(
    string Namespace,
    string Kind,
    string Name,
    IReadOnlyList<KContainer> Containers,
    bool HostNetwork,
    string ServiceAccount,
    IReadOnlyList<string> Pvcs,
    IReadOnlyDictionary<string, string> Labels
)
{
    /// <summary>All its pods ended, and well: a job that is done, and nothing that is down.</summary>
    public bool Done { get; init; }

    /// <summary>Those of the pods that have other labels than Labels says. null: all have the same.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<IReadOnlyDictionary<string, string>>? OtherLabels { get; init; }
}

public sealed record KService(
    string Namespace,
    string Name,
    string Type,
    string ClusterIp,
    IReadOnlyList<int> Ports,
    IReadOnlyList<HostPort> NodePorts,
    IReadOnlyDictionary<string, string> Selector
)
{
    /// <summary>It is of the type LoadBalancer, or names external IPs. Which addresses those are, we do not keep.</summary>
    public bool HasOutsideAddress { get; init; }
}

public sealed record KIngress(
    string Namespace,
    string Name,
    IReadOnlyList<string> Hosts,
    IReadOnlyList<string> Backends,
    bool Tls
)
{
    /// <summary>A rule without a host, or a default backend: it answers for every name.</summary>
    public bool AnyHost { get; init; }
}

public sealed record KCronJob(
    string Namespace,
    string Name,
    string Schedule,
    DateTimeOffset? LastSuccess,
    bool Suspended
);

public sealed record KFlux(
    string Namespace,
    string Kind,
    string Name,
    bool Ready,
    bool Suspended,
    string Reason // the fixed word, never the message
)
{
    /// <summary>Longer than a round of Flux usually takes, also when it waits for an app that starts slowly.</summary>
    private static readonly TimeSpan Usual = TimeSpan.FromMinutes(15);

    /// <summary>Whatever limit Flux was given. Past a day the likely reason is that its controller hangs or is gone.</summary>
    private static readonly TimeSpan Longest = TimeSpan.FromDays(1);

    /// <summary>So far one clock may be ahead of another. Beyond that, one of the two is wrong.</summary>
    internal static readonly TimeSpan ClockSkew = TimeSpan.FromMinutes(5);

    /// <summary>Since when Flux says what it says. Only while the part is not ready, and null when it does not say since when.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? Since { get; init; }

    /// <summary>
    /// What Flux is busy with. Only when its rounds end well as far as we can tell. null: it is not busy, or it only tries
    /// again what does not work.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), JsonConverter(typeof(KnownWordOrNull<FluxTask>))]
    public FluxTask? BusyWith { get; init; }

    /// <summary>How long Flux was told to try before it gives up. Only kept while it is at work: the limit is not for waiting.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TimeSpan? Timeout { get; init; }

    /// <summary>When the last good round ended, while it is busy with the next one. For a finding from before; see FluxBefore.</summary>
    [JsonIgnore]
    public DateTimeOffset? EndedWell { get; init; }

    /// <summary>What a finding about it is about.</summary>
    [JsonIgnore]
    public string Subject => $"flux/{Namespace}/{Kind}/{Name}";

    /// <summary>A time that we cannot use counts as "not busy", so it never hides something that hangs.</summary>
    public FluxWork WorkAt(DateTimeOffset now) =>
        BusyWith is null || Since is not { } since || since - now > ClockSkew ? FluxWork.None
        : now - since < Limit ? FluxWork.Going
        : FluxWork.TooLong;

    private TimeSpan Limit =>
        Timeout is not { } own || own < Usual ? Usual
        : own > Longest ? Longest
        : own;
}

public enum FluxTask
{
    AtWork,

    /// <summary>For another part, that this one depends on.</summary>
    Waits,
}

public enum FluxWork
{
    None,
    Going,
    TooLong,
}

public sealed record KubeState(
    IReadOnlyList<Workload> Workloads,
    IReadOnlyList<KService> Services,
    IReadOnlyList<KIngress> Ingresses,
    IReadOnlyList<KCronJob> CronJobs,
    IReadOnlyList<KFlux> Flux,
    IReadOnlyDictionary<string, int> Policies, // namespace → number of NetworkPolicies
    // resource kinds we could not list
    IReadOnlyList<string> Denied
) : ProbeData;

/// <summary>What runs in the cluster, from kubectl. Never secrets, config maps or logs.</summary>
internal sealed partial class Kube : IProbe
{
    /// <summary>Of a server that has kubectl. It does not say that a cluster runs here.</summary>
    internal const string NoKubeconfig = "kubectl is here, but we were given no kubeconfig";

    private const string NotSignedIn = "the cluster did not accept the sign-in in this kubeconfig",
        NewToken =
            "If you made it with the page docs/kubeconfig.md of Senn, its token has probably ended, or its account is gone. Step 2 of that page makes a new token, and when it says \"Nothing was written\", begin with step 1.";

    public string Id => "kube";
    public string Title => "Kubernetes workloads, services, policies, scheduled jobs and Flux";

    public async Task<Observation> RunAsync(ProbeEnv env, CancellationToken ct)
    {
        var now = env.Clock.GetUtcNow();
        Observation Blind(Sight sight, string why, string? unlock) => new(Id, sight, why, unlock, now, null);

        var first = await env.Runner.RunAsync(new CommandId("kubectl.pods"), ct);
        if (first.Outcome == RunOutcome.Missing && env.Kubeconfig is null)
        {
            return Blind(Sight.NotPresent, "there is no Kubernetes here", null);
        }

        if (first.Way is { } wayOut) // before the kubeconfig: with a kubectl that we do not start, none would help
        {
            return Blind(Sight.NotAllowed, first.StderrHead, wayOut);
        }

        if (first.Outcome == RunOutcome.NotAllowed)
        {
            return Blind(
                Sight.NotAllowed,
                env.Kubeconfig is null ? NoKubeconfig : first.StderrHead,
                "To see it, make a kubeconfig that can only read, and name it with --kubeconfig. The page docs/kubeconfig.md of Senn shows how."
            );
        }

        if (IsNotSignedIn(first))
        {
            return Blind(Sight.NotAllowed, NotSignedIn, NewToken);
        }

        if (IsRefusal(first))
        {
            return Blind(
                Sight.NotAllowed,
                "this kubeconfig may not list pods",
                "To see it, let the account in the kubeconfig list what Senn asks for. The page docs/kubeconfig.md of Senn shows how."
            );
        }

        if (SightOf.Result(first, "kubectl") is var (sight, why) && sight != Sight.Seen)
        {
            return Blind(
                sight,
                why,
                sight == Sight.ToolMissing
                    ? "To see it, install kubectl."
                    : "To find out why, run kubectl get pods -A with this kubeconfig and see what it answers."
            );
        }

        try
        {
            var denied = new List<string>();
            var gaps = new List<Gap>();
            var away = new List<AwayPart>();
            async Task<List<T>?> List<T>(
                string kind,
                JsonTypeInfo<WireList<T>> type,
                string? rule = null,
                string? subject = null,
                bool notInAll = false
            )
            {
                var result = await env.Runner.RunAsync(new CommandId("kubectl." + kind), ct);
                if (result.Truncated)
                {
                    throw new ListTooLongException();
                }

                if (result.Outcome == RunOutcome.Ok && result.ExitCode == 0)
                {
                    return Items(result, type);
                }
                var isUnknown = result.StderrHead.Contains("doesn't have a resource type", StringComparison.Ordinal);
                if (isUnknown && notInAll)
                {
                    // No Flux here, for example. That is an empty list and no refusal.
                    const string why = "the cluster does not know them";
                    away.Add(
                        new AwayPart(kind, why)
                        {
                            WithFindings = new Gap(
                                kind + " of Flux",
                                "we saw them before, and now " + why,
                                rule is null ? [] : [rule]
                            )
                            {
                                Subjects = subject is null ? null : [subject],
                                Unlock =
                                    "If you removed Flux, there is nothing to do: if the next visit can read the cluster, it takes these findings as gone. If you did not remove it, look why the cluster no longer knows it.",
                            },
                        }
                    );
                }
                else
                {
                    denied.Add(kind);
                    gaps.Add(
                        new Gap(
                            kind,
                            isUnknown ? "kubectl says that the cluster does not know them, and every cluster does"
                                : IsNotSignedIn(result) ? NotSignedIn
                                : IsRefusal(result) ? "we asked for them, and this kubeconfig may not list them"
                                : SightOf.Result(result, "kubectl").Why,
                            rule is null ? [] : [rule]
                        )
                        {
                            Subjects = subject is null ? null : [subject],
                            Unlock =
                                result.Way is not null ? result.Way
                                : isUnknown
                                    ? $"To find out why, run kubectl get {(kind == "pvcs" ? "pvc" : kind)} -A with this kubeconfig and see what it answers."
                                : IsNotSignedIn(result) ? NewToken
                                : IsRefusal(result)
                                    ? $"To see them, let the account in the kubeconfig list {kind}. The page docs/kubeconfig.md of Senn shows how."
                                : null,
                        }
                    );
                }
                return null;
            }

            var pods = Items(first, KubeJson.Default.WireListWirePod);
            var services = await List("services", KubeJson.Default.WireListWireService) ?? [];
            var ingresses = await List("ingresses", KubeJson.Default.WireListWireIngress) ?? [];
            var policies = await List("networkpolicies", KubeJson.Default.WireListWireNamed, "R-REACH-05") ?? [];
            var cronJobs = await List("cronjobs", KubeJson.Default.WireListWireCronJob, "R-BACK-01") ?? [];
            var claims = await List("pvcs", KubeJson.Default.WireListWireNamed);
            var kustomizations = await List(
                "kustomizations",
                KubeJson.Default.WireListWireFlux,
                "R-QUIET-01",
                "flux/*/kustomization/*",
                notInAll: true
            ) ?? [];
            var releases = await List(
                "helmreleases",
                KubeJson.Default.WireListWireFlux,
                "R-QUIET-01",
                "flux/*/helmrelease/*",
                notInAll: true
            ) ?? [];

            List<KFlux> flux =
            [
                .. kustomizations.Select(f => FluxStatus.Read(f, FluxStatus.Kustomization)),
                .. releases.Select(f => FluxStatus.Read(f, FluxStatus.Release)),
            ];
            gaps.AddRange(flux.Where(f => !f.Suspended && f.WorkAt(now) == FluxWork.Going).Select(Busy));

            var kServices = services.Select(Map).ToList();
            var state = new KubeState(
                Workloads(pods, kServices, claims?.Select(c => (c.Metadata.Namespace, c.Metadata.Name)).ToHashSet()),
                kServices,
                [.. ingresses.Select(Map)],
                [
                    .. cronJobs.Select(c => new KCronJob(
                        c.Metadata.Namespace,
                        c.Metadata.Name,
                        c.Spec?.Schedule ?? "",
                        c.Status?.LastSuccessfulTime,
                        c.Spec?.Suspend ?? false
                    )),
                ],
                flux,
                policies.CountBy(p => p.Metadata.Namespace).ToDictionary(),
                denied
            );
            return new Observation(Id, Sight.Seen, null, null, now, state)
            {
                Gaps = gaps,
                Away = away.Count == 0 ? null : away,
            };
        }
        catch (ListTooLongException)
        {
            return Blind(
                Sight.Failed,
                "a list from kubectl was longer than we read",
                "This cluster is larger than this version is made for."
            );
        }
        catch (JsonException)
        {
            return Blind(
                Sight.Failed,
                "kubectl gave an answer we could not read",
                "To find out why, run kubectl get pods -A -o json with this kubeconfig and see what it answers."
            );
        }
    }

    /// <summary>What was wrong before may still be, and only the end of the round tells. So nothing counts as gone until then.</summary>
    private static Gap Busy(KFlux f) =>
        new(
            $"the Flux {f.Kind} {PlainText.Name(f.Name)}",
            f.BusyWith == FluxTask.Waits
                ? "it waits for another part of Flux right now"
                : "Flux is at work on it right now",
            "R-QUIET-01"
        )
        {
            Subjects = [f.Subject],
            OnlyKeeps = true,
        };

    /// <summary>An answer without a list is not an empty cluster.</summary>
    private static List<T> Items<T>(RunResult result, JsonTypeInfo<WireList<T>> type) =>
        JsonSerializer.Deserialize(result.Stdout.Span, type)?.Items ?? throw new JsonException();

    private sealed class ListTooLongException : Exception;

    /// <summary>Signed in, and not allowed.</summary>
    private static bool IsRefusal(RunResult r) =>
        r is { Outcome: RunOutcome.Ok, ExitCode: not 0 }
        && r.StderrHead.Contains("forbidden", StringComparison.OrdinalIgnoreCase);

    /// <summary>The cluster does not know who asks. So it is with a token that has ended.</summary>
    private static bool IsNotSignedIn(RunResult r) =>
        r is { Outcome: RunOutcome.Ok, ExitCode: not 0 }
        && (
            r.StderrHead.Contains("You must be logged in to the server", StringComparison.Ordinal)
            || r.StderrHead.Contains("asked for the client to provide credentials", StringComparison.Ordinal)
            || r.StderrHead.Contains("Unauthorized", StringComparison.Ordinal)
        );

    private static List<Workload> Workloads(
        List<WirePod> pods,
        List<KService> services,
        HashSet<(string, string)>? claims
    )
    {
        var selectedBy = services.SelectMany(s => s.Selector.Keys.Select(k => (s.Namespace, k))).ToHashSet();
        // Pods that ended stay in the list for a while. They speak for a workload only when nothing of it runs.
        var current = pods.GroupBy(Owner)
            .SelectMany(g => g.Where(p => !p.HasEnded).ToList() is { Count: > 0 } live ? live : [.. g]);
        return
        [
            .. current
                .GroupBy(Owner)
                .Select(g => (g.Key, Pods: g, Labels: LabelsOf(g, selectedBy)))
                .Select(g => new Workload(
                    g.Key.Namespace,
                    g.Key.Kind,
                    g.Key.Name,
                    [
                        .. g
                            .Pods.SelectMany(p => Containers(p).Select((c, at) => (Container: c, At: at)))
                            .GroupBy(c => c.Container.Name)
                            .OrderBy(c => c.Min(x => x.At))
                            .ThenBy(c => c.Key, StringComparer.Ordinal)
                            .Select(c => Together(c.Select(x => x.Container))),
                    ],
                    g.Pods.Any(p => p.Spec.HostNetwork),
                    // Two versions can have an account each while one takes the place of the other.
                    string.Join(
                        ", ",
                        g.Pods.Select(p => p.Spec.ServiceAccountName ?? "")
                            .Where(a => a != "")
                            .Distinct()
                            .Order(StringComparer.Ordinal)
                    ),
                    [
                        .. g
                            .Pods.SelectMany(p => p.Spec.Volumes ?? [])
                            .Select(v => v.PersistentVolumeClaim?.ClaimName)
                            .OfType<string>()
                            .Distinct()
                            .Where(c => claims is null || claims.Contains((g.Key.Namespace, c)))
                            .Order(StringComparer.Ordinal),
                    ],
                    g.Labels[0]
                )
                {
                    Done = g.Pods.All(p => p.Status?.Phase == "Succeeded"),
                    OtherLabels = g.Labels.Count == 1 ? null : g.Labels[1..],
                })
                .OrderBy(
                    w => (w.Namespace, w.Kind, w.Name),
                    Comparer<(string, string, string)>.Create(
                        (a, b) =>
                            string.CompareOrdinal($"{a.Item1}/{a.Item2}/{a.Item3}", $"{b.Item1}/{b.Item2}/{b.Item3}")
                    )
                ),
        ];
    }

    /// <summary>The labels that a service selects by. Pods of one workload can differ in them, so it is a list, and never empty.</summary>
    private static List<Dictionary<string, string>> LabelsOf(
        IEnumerable<WirePod> pods,
        HashSet<(string, string)> selectedBy
    ) =>
        [
            .. pods.Select(p =>
                    (p.Metadata.Labels ?? [])
                        .Where(l => selectedBy.Contains((p.Metadata.Namespace, l.Key)))
                        .OrderBy(l => l.Key, StringComparer.Ordinal)
                        .ToDictionary()
                )
                .Select(l => (Labels: l, Text: string.Join('\n', l.Select(x => $"{x.Key}={x.Value}"))))
                .DistinctBy(l => l.Text)
                .OrderBy(l => l.Text, StringComparer.Ordinal)
                .Select(l => l.Labels),
        ];

    /// <summary>
    /// The thing that made the pod, by a name that survives a restart. Several can be named, and one of them controls it.
    /// The kubelet puts the name of its server behind that of a pod from a file there. We take it off again: it says who
    /// the server is, and the same pod on another one is the same thing.
    /// </summary>
    private static (string Namespace, string Kind, string Name) Owner(WirePod pod)
    {
        var ns = pod.Metadata.Namespace;
        var owners = pod.Metadata.OwnerReferences ?? [];
        return (owners.Find(o => o.Controller == true) ?? owners.FirstOrDefault()) switch
        {
            // These always say that they control their pods. A pod that only claims it would get under the answer for the others.
            {
                Kind: "ReplicaSet" or "StatefulSet" or "DaemonSet" or "Job" or "ReplicationController",
                Controller: not true
            } => (ns, "Pod", pod.Metadata.Name),
            // No real pod names one of the first two: between them and a pod is a ReplicaSet or a Job. And a pod of that name
            // may be somebody else's, with an answer of its own.
            { Kind: "Deployment" or "CronJob" or "Pod" } => (ns, "Pod", pod.Metadata.Name),
            { Kind: "ReplicaSet" } o => (
                ns,
                "Deployment",
                o.Name.LastIndexOf('-') is > 0 and var cut ? o.Name[..cut] : o.Name
            ),
            { Kind: "Job" } o when CronJobRun().Match(o.Name) is { Success: true } m => (
                ns,
                "CronJob",
                o.Name[..m.Index]
            ),
            { Kind: not "Node" } o => (ns, o.Kind, o.Name),
            { }
                when pod.Spec.NodeName is { Length: > 0 } node
                    && pod.Metadata.Name.Length > node.Length + 1
                    && pod.Metadata.Name.EndsWith("-" + node, StringComparison.OrdinalIgnoreCase) => (
                ns,
                "Pod",
                pod.Metadata.Name[..^(node.Length + 1)]
            ),
            _ => (ns, "Pod", pod.Metadata.Name),
        };
    }

    [GeneratedRegex(@"-\d{8,10}$", RegexOptions.None, 250)]
    private static partial Regex CronJobRun();

    private static IEnumerable<KContainer> Containers(WirePod pod)
    {
        var hostPaths = (pod.Spec.Volumes ?? [])
            .Where(v => v.HostPath?.Path is not null)
            .ToDictionary(v => v.Name, v => Tidy(v.HostPath!.Path!));
        var states = (pod.Status?.ContainerStatuses ?? [])
            .Concat(pod.Status?.InitContainerStatuses ?? [])
            .Concat(pod.Status?.EphemeralContainerStatuses ?? [])
            .ToDictionary(s => s.Name);
        // A step that ended well is over, however much it was allowed to do. One that failed is tried again until it works.
        bool GoesOn(WireKContainer step) =>
            !pod.HasEnded
            && states.GetValueOrDefault(step.Name)?.State
                is { Running: not null }
                    or { Waiting.Reason: "CrashLoopBackOff" }
                    or { Terminated.ExitCode: not 0 };
        // Nobody starts this one again.
        bool IsAttached(WireKContainer byHand) =>
            !pod.HasEnded && states.GetValueOrDefault(byHand.Name)?.State?.Running is not null;
        // An init container that restarts always is a sidecar and stays. The others are one-time steps.
        var steps = (pod.Spec.InitContainers ?? []).ToLookup(i => i.RestartPolicy != "Always");
        foreach (
            var (c, isStep) in (pod.Spec.Containers ?? [])
                .Concat(steps[false])
                .Select(c => (c, false))
                .Concat(steps[true].Where(GoesOn).Select(c => (c, true)))
                .Concat((pod.Spec.EphemeralContainers ?? []).Where(IsAttached).Select(c => (c, true)))
        )
        {
            var status = states.GetValueOrDefault(c.Name);
            yield return new KContainer(
                c.Name,
                c.Image ?? "",
                status?.ImageId?.Split('@').ElementAtOrDefault(1) ?? "",
                c.SecurityContext?.RunAsUser ?? pod.Spec.SecurityContext?.RunAsUser,
                c.SecurityContext?.RunAsNonRoot ?? pod.Spec.SecurityContext?.RunAsNonRoot,
                c.SecurityContext?.Privileged ?? false,
                c.LivenessProbe is not null,
                c.ReadinessProbe is not null,
                [
                    .. (c.Ports ?? [])
                        .Where(p => p.HostPort > 0)
                        .Select(p => new HostPort(p.HostIp ?? "", p.HostPort, Proto(p.Protocol))),
                ],
                [
                    .. (c.VolumeMounts ?? [])
                        .Where(m => hostPaths.ContainsKey(m.Name))
                        .Select(m => new Mount("hostPath", hostPaths[m.Name], m.MountPath ?? "", !m.ReadOnly)),
                ],
                [.. (c.Env ?? []).Select(e => e.Name)],
                [
                    .. (c.Env ?? [])
                        .Select(e => e.ValueFrom?.SecretKeyRef?.Name)
                        .Concat((c.EnvFrom ?? []).Select(e => e.SecretRef?.Name))
                        .OfType<string>()
                        .Distinct(),
                ],
                status?.RestartCount ?? 0,
                FixedWord.Of(status?.State?.Waiting?.Reason)
            )
            {
                HasStartCheck = c.StartupProbe is not null,
                IsStep = isStep,
                Runs =
                    !pod.HasEnded
                    && (
                        isStep
                        || status?.State?.Running is not null
                        || status?.State?.Waiting?.Reason == "CrashLoopBackOff"
                        || status?.RestartCount > 0
                    ),
            };
        }
    }

    /// <summary>
    /// The system takes "//etc", "/./etc" and "/etc/" for one folder, and Kubernetes keeps what was written. It allows no ".."
    /// there. Docker tidies its own.
    /// </summary>
    private static string Tidy(string folder) =>
        folder.StartsWith('/')
            ? "/" + string.Join('/', folder.Split('/', StringSplitOptions.RemoveEmptyEntries).Where(p => p != "."))
            : folder;

    private static string Proto(string? said) =>
        said switch
        {
            null or "" => "tcp",
            _ => FixedWord.Of(said).ToLowerInvariant(),
        };

    /// <summary>
    /// Copies of one container as one. The cluster gives its pods in any order, so the order decides nothing here: what could
    /// hide something never wins, and the same pods always give the same answer.
    /// </summary>
    private static KContainer Together(IEnumerable<KContainer> copies)
    {
        // The setup as text is the whole of it, so a new field cannot be forgotten here.
        static string Setup(KContainer c) =>
            JsonSerializer.Serialize(
                c with
                {
                    ImageDigest = "",
                    Restarts = 0,
                    Waiting = "",
                    Runs = false,
                },
                CheckupJson.Default.KContainer
            );
        var setups = copies
            .GroupBy(Setup)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => Strongest([.. g]))
            .ToList();
        return setups is [var alone] ? alone : Strongest(setups) with { Setups = setups };
    }

    /// <param name="copies">All of one setup, or one for each setup in an order that stays.</param>
    private static KContainer Strongest(IReadOnlyList<KContainer> copies)
    {
        // What was a step in one version can be a container that stays in the next one. Only that one needs a check.
        var staying = copies.Where(c => !c.IsStep).ToList() is { Count: > 0 } some ? some : copies;
        // These belong together. Two copies that each have another check do both have one.
        var check = staying.MinBy(c => (c.HasLiveness || c.HasReadiness ? 2 : 0) + (c.HasStartCheck ? 1 : 0))!;
        var user = copies.MinBy(c =>
            c.RunAsUser == 0 ? 0
            : c.RunAsUser is null && c.RunAsNonRoot != true ? 1
            : 2
        )!;
        return copies[0] with
        {
            ImageDigest = copies.Select(c => c.ImageDigest).Where(d => d != "").Min(StringComparer.Ordinal) ?? "",
            RunAsUser = user.RunAsUser,
            RunAsNonRoot = user.RunAsNonRoot,
            Privileged = copies.Any(c => c.Privileged),
            HasLiveness = check.HasLiveness,
            HasReadiness = check.HasReadiness,
            HasStartCheck = check.HasStartCheck,
            HostPorts = [.. copies.SelectMany(c => c.HostPorts).Distinct()],
            HostMounts = [.. copies.SelectMany(c => c.HostMounts).Distinct()],
            EnvNames = [.. copies.SelectMany(c => c.EnvNames).Distinct()],
            SecretRefs = [.. copies.SelectMany(c => c.SecretRefs).Distinct()],
            IsStep = copies.All(c => c.IsStep),
            Restarts = staying.Max(c => c.Restarts),
            Runs = copies.Any(c => c.Runs),
            Waiting = staying
                .Select(c => c.Waiting)
                .Order(StringComparer.Ordinal)
                .MinBy(w =>
                    w switch
                    {
                        "CrashLoopBackOff" => 0,
                        "ImagePullBackOff" => 1,
                        "" => 3,
                        _ => 2,
                    }
                )!,
        };
    }

    private static KService Map(WireService s) =>
        new(
            s.Metadata.Namespace,
            s.Metadata.Name,
            FixedWord.Of(s.Spec?.Type),
            s.Spec?.ClusterIp ?? "",
            [.. (s.Spec?.Ports ?? []).Select(p => p.Port)],
            [
                .. (s.Spec?.Ports ?? [])
                    .Where(p => p.NodePort > 0)
                    .Select(p => new HostPort("", p.NodePort, Proto(p.Protocol))),
            ],
            s.Spec?.Selector ?? []
        )
        {
            HasOutsideAddress = s.Spec is { Type: "LoadBalancer" } or { ExternalIps.Count: > 0 },
        };

    private static KIngress Map(WireIngress i) =>
        new(
            i.Metadata.Namespace,
            i.Metadata.Name,
            [.. (i.Spec?.Rules ?? []).Select(r => r.Host).OfType<string>().Where(h => h != "").Distinct()],
            [
                .. (i.Spec?.Rules ?? [])
                    .SelectMany(r => r.Http?.Paths ?? [])
                    .Select(p => p.Backend)
                    .Append(i.Spec?.DefaultBackend)
                    .Select(b => b?.Service?.Name)
                    .OfType<string>()
                    .Distinct(),
            ],
            i.Spec?.Tls is { Count: > 0 }
        )
        {
            AnyHost =
                i.Spec?.DefaultBackend is not null || (i.Spec?.Rules ?? []).Any(r => string.IsNullOrEmpty(r.Host)),
        };
}

// What we read from kubectl. An env entry has a name and a reference and no value; a container has no command and
// no arguments; metadata has no annotations; a health check has no headers; a state has its reason and no message.

internal sealed record WireList<T>([property: JsonRequired] List<T>? Items);

internal sealed record WireMeta(
    [property: JsonRequired] string Name,
    List<WireOwner>? OwnerReferences,
    Dictionary<string, string>? Labels,
    JsonElement? CreationTimestamp,
    string Namespace = ""
);

internal sealed record WireOwner(
    [property: JsonRequired] string Kind,
    [property: JsonRequired] string Name,
    bool? Controller
);

internal sealed record WireNamed([property: JsonRequired] WireMeta Metadata);

internal sealed record WirePod(
    [property: JsonRequired] WireMeta Metadata,
    [property: JsonRequired] WirePodSpec Spec,
    WirePodStatus? Status
)
{
    [JsonIgnore]
    public bool HasEnded => Status?.Phase is "Succeeded" or "Failed";
}

internal sealed record WirePodSpec(
    string? NodeName,
    bool HostNetwork,
    string? ServiceAccountName,
    WireSecurity? SecurityContext,
    List<WireKContainer>? Containers,
    List<WireKContainer>? InitContainers,
    List<WireKContainer>? EphemeralContainers,
    List<WireKVolume>? Volumes
);

internal sealed record WireSecurity(long? RunAsUser, bool? RunAsNonRoot, bool? Privileged);

internal sealed record WireKContainer(
    [property: JsonRequired] string Name,
    string? Image,
    string? RestartPolicy,
    WireSecurity? SecurityContext,
    WirePresent? LivenessProbe,
    WirePresent? ReadinessProbe,
    WirePresent? StartupProbe,
    List<WireKPort>? Ports,
    List<WireKMount>? VolumeMounts,
    List<WireEnv>? Env,
    List<WireEnvFrom>? EnvFrom
);

internal sealed record WirePresent;

internal sealed record WireKPort(int HostPort, [property: JsonPropertyName("hostIP")] string? HostIp, string? Protocol);

internal sealed record WireKMount([property: JsonRequired] string Name, string? MountPath, bool ReadOnly);

internal sealed record WireEnv([property: JsonRequired] string Name, WireValueFrom? ValueFrom);

internal sealed record WireValueFrom(WireRef? SecretKeyRef);

internal sealed record WireEnvFrom(WireRef? SecretRef);

internal sealed record WireRef(string? Name);

internal sealed record WireKVolume(
    [property: JsonRequired] string Name,
    WireClaim? PersistentVolumeClaim,
    WireHostPath? HostPath
);

internal sealed record WireClaim(string? ClaimName);

internal sealed record WireHostPath(string? Path);

internal sealed record WirePodStatus(
    string? Phase,
    List<WireKStatus>? ContainerStatuses,
    List<WireKStatus>? InitContainerStatuses,
    List<WireKStatus>? EphemeralContainerStatuses
);

internal sealed record WireKStatus(
    [property: JsonRequired] string Name,
    int RestartCount,
    [property: JsonPropertyName("imageID")] string? ImageId,
    WireKState? State
);

internal sealed record WireKState(WireWaiting? Waiting, WirePresent? Running, WireEnded? Terminated);

internal sealed record WireEnded(int ExitCode);

internal sealed record WireWaiting(string? Reason);

internal sealed record WireService([property: JsonRequired] WireMeta Metadata, WireServiceSpec? Spec);

internal sealed record WireServiceSpec(
    string? Type,
    [property: JsonPropertyName("clusterIP")] string? ClusterIp,
    Dictionary<string, string>? Selector,
    List<WireServicePort>? Ports,
    [property: JsonPropertyName("externalIPs")] List<string>? ExternalIps
);

internal sealed record WireServicePort(int Port, int NodePort, string? Protocol);

internal sealed record WireIngress([property: JsonRequired] WireMeta Metadata, WireIngressSpec? Spec);

internal sealed record WireIngressSpec(List<WireRule>? Rules, List<WirePresent>? Tls, WireBackend? DefaultBackend);

internal sealed record WireRule(string? Host, WireHttp? Http);

internal sealed record WireHttp(List<WirePath>? Paths);

internal sealed record WirePath(WireBackend? Backend);

internal sealed record WireBackend(WireRef? Service);

internal sealed record WireCronJob(
    [property: JsonRequired] WireMeta Metadata,
    WireCronSpec? Spec,
    WireCronStatus? Status
);

internal sealed record WireCronSpec(string? Schedule, bool Suspend);

internal sealed record WireCronStatus(DateTimeOffset? LastSuccessfulTime);

internal sealed record WireFlux([property: JsonRequired] WireMeta Metadata, WireFluxSpec? Spec, WireFluxStatus? Status);

internal sealed record WireFluxSpec(bool Suspend, JsonElement? Timeout, JsonElement? Interval);

internal sealed record WireFluxStatus(List<WireCondition>? Conditions, JsonElement? History, JsonElement? Failures);

internal sealed record WireCondition(string? Type, string? Status, string? Reason, JsonElement? LastTransitionTime);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(WireList<WirePod>))]
[JsonSerializable(typeof(WireList<WireService>))]
[JsonSerializable(typeof(WireList<WireIngress>))]
[JsonSerializable(typeof(WireList<WireNamed>))]
[JsonSerializable(typeof(WireList<WireCronJob>))]
[JsonSerializable(typeof(WireList<WireFlux>))]
internal sealed partial class KubeJson : JsonSerializerContext;
