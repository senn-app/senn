using System.Collections.Frozen;

namespace Checkup.Run;

/// <summary>
/// Every command this program can run. There is no flag, config key or environment variable that adds one.
/// The only variable part is the placeholder {kubeconfig}, filled by the runner. A kubeconfig that would make kubectl
/// start a program of its own is refused, see KubeconfigCheck.
/// </summary>
public static class CommandTable
{
    public const string KubeconfigPlaceholder = "{kubeconfig}";

    public static FrozenDictionary<CommandId, string[]> All { get; } =
        new Dictionary<string, string[]>
        {
            ["ss.tcp"] = ["ss", "-Htlnp"],
            ["ss.udp"] = ["ss", "-Hulnp"],
            ["pro.updates"] = ["pro", "api", "u.pro.packages.updates.v1"],
            ["pro.reboot"] = ["pro", "api", "u.pro.security.status.reboot_required.v1"],
            ["pro.unattended"] = ["pro", "api", "u.unattended_upgrades.status.v1"],
            ["apt.upgradable"] =
            [
                "apt",
                // Without these it writes its two caches anew when root asks. The answer is the same.
                "-o",
                "Dir::Cache::pkgcache=",
                "-o",
                "Dir::Cache::srcpkgcache=",
                "list",
                // Every version, and not only the newest: a fix can be in one between it and what is installed.
                "-a",
                "--upgradable",
            ],
            ["df.all"] = ["df", "-PT", "-x", "tmpfs", "-x", "devtmpfs", "-x", "overlay"],
            ["systemctl.failed"] = ["systemctl", "list-units", "--failed", "--no-legend", "--plain", "--no-pager"],
            ["kubectl.pods"] = List("pods"),
            ["kubectl.services"] = List("services"),
            ["kubectl.ingresses"] = List("ingresses.networking.k8s.io"),
            ["kubectl.networkpolicies"] = List("networkpolicies.networking.k8s.io"),
            ["kubectl.cronjobs"] = List("cronjobs.batch"),
            ["kubectl.pvcs"] = List("persistentvolumeclaims"),
            ["kubectl.kustomizations"] = List("kustomizations.kustomize.toolkit.fluxcd.io"),
            ["kubectl.helmreleases"] = List("helmreleases.helm.toolkit.fluxcd.io"),
        }.ToFrozenDictionary(p => new CommandId(p.Key), p => p.Value);

    // Without --cache-dir kubectl would keep a cache on disk. We leave nothing behind.
    private static string[] List(string kind) =>
        [
            "kubectl",
            "--kubeconfig",
            KubeconfigPlaceholder,
            "--cache-dir=/dev/null",
            "--request-timeout=15s",
            "get",
            kind,
            "-A",
            "-o",
            "json",
        ];
}
