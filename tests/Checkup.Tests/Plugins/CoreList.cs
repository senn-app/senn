using Checkup.Tests.Support;

namespace Checkup.Tests.Plugins;

/// <summary>
/// What belongs to the core and to no plugin, by name. It is written by hand on purpose: what you add to one of our lists
/// goes on the label of your plugin, and a line here is for a part that every Senn has.
/// </summary>
internal sealed record CoreList(IReadOnlySet<string> All)
{
    public bool Has(string it) => All.Contains(it);

    private static IEnumerable<string> Of(string what, string names) =>
        names.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(n => $"{what} {n}");

    public static CoreList Ours { get; } =
        new(
            new HashSet<string>([
                .. Of("probe", "host.listeners host.updates host.basics docker kube web"),
                .. Of(
                    "rule",
                    """
                    R-BACK-01 R-BACK-02 R-BLIND-01 R-EXP-01 R-EXP-02 R-HOUSE-01 R-HOUSE-02 R-HOUSE-03
                    R-PRIV-01 R-PRIV-02 R-PRIV-03 R-PRIV-04 R-PRIV-05 R-PRIV-06 R-QUIET-01 R-QUIET-02 R-QUIET-03
                    R-REACH-01 R-REACH-02 R-REACH-03 R-REACH-04 R-REACH-05 R-SECRET-01 R-UPD-01 R-UPD-02 R-UPD-03 R-UPD-04 R-UPD-05
                    """
                ),
                .. Of("type", "Listeners Updates Basics DockerState KubeState WebState"),
                .. Of(
                    "file",
                    "visits records answers weekly tmp judge.json judge-try.jsonl plugins.json plugins.doubt plugin-try.jsonl"
                ),
                .. Of(
                    "command",
                    """
                    ss.tcp ss.udp pro.updates pro.reboot pro.unattended apt.upgradable df.all systemctl.failed
                    kubectl.pods kubectl.services kubectl.ingresses kubectl.networkpolicies kubectl.cronjobs kubectl.pvcs
                    kubectl.kustomizations kubectl.helmreleases judge.claude
                    """
                ),
            ])
        );

    /// <summary>For the made-up look: it takes over a small part of the core.</summary>
    public static CoreList WithoutLook { get; } =
        new(
            Ours.All.Except([
                    .. Of("probe", MadeUpPlugins.Probe),
                    .. MadeUpPlugins.Rules.Select(r => "rule " + r),
                    "type Updates",
                    .. MadeUpPlugins.Look.Label.Starts.SelectMany(s => s.Rows).Select(r => "command " + r),
                ])
                .ToHashSet()
        );
}
