using Checkup.Notes;
using Checkup.Probes;
using Checkup.Records;
using Checkup.Rules;
using Checkup.Tests.Support;

namespace Checkup.Tests;

public class RuleTests
{
    private const UnixFileMode M600 = (UnixFileMode)0b110_000_000,
        M640 = (UnixFileMode)0b110_100_000,
        M644 = (UnixFileMode)0b110_100_100;
    private static readonly Dictionary<string, int> Any = [];

    private static Dictionary<string, int> Sev(params (string Rule, int Severity)[] s) =>
        s.ToDictionary(x => x.Rule, x => x.Severity);

    private static TimeSpan Days(int d) => TimeSpan.FromDays(d);

    private static readonly Mount Socket = new("bind", "/var/run/docker.sock", "/var/run/docker.sock", false);
    private static Workload Stores => Build.Workload(Build.Healthy) with { Pvcs = ["data"] };

    // name, what was seen, the rules that fire (sorted), their severities
    internal static IReadOnlyList<(
        string Name,
        Observation[] Seen,
        string[] Rules,
        Dictionary<string, int> Severity
    )> All { get; } =
    [
        (
            "postgres on all interfaces",
            Build.Listeners(("tcp", "0.0.0.0", 5432)),
            ["R-REACH-01"],
            Sev(("R-REACH-01", 4))
        ),
        (
            "both families are one finding",
            Build.Listeners(("tcp", "0.0.0.0", 5432), ("tcp", "::", 5432)),
            ["R-REACH-01"],
            Any
        ),
        ("postgres on loopback", Build.Listeners(("tcp", "127.0.0.1", 5432), ("tcp", "::1", 5432)), [], Any),
        ("postgres on a public address", Build.Listeners(("tcp", "203.0.113.9", 5432)), ["R-REACH-01"], Any),
        (
            "private addresses",
            Build.Listeners(
                ("tcp", "10.1.2.3", 5432),
                ("tcp", "192.168.1.2", 5432),
                ("tcp", "172.17.0.1", 5432),
                ("tcp", "fd00::1", 5432),
                ("tcp", "fe80::1", 5432)
            ),
            [],
            Any
        ),
        ("other port on all interfaces", Build.Listeners(("tcp", "*", 9100)), ["R-REACH-02"], Sev(("R-REACH-02", 3))),
        (
            "https on all interfaces",
            Build.Listeners(("tcp", "0.0.0.0", 443), ("tcp", "0.0.0.0", 80), ("tcp", "0.0.0.0", 22)),
            [],
            Any
        ),
        ("tailscale address is not public", Build.ListenersOn("tailscale0", ("tcp", "100.64.0.7", 8443)), [], Any),
        (
            "a public address on a vpn interface is public",
            Build.ListenersOn("tailscale0", ("tcp", "2a00::1", 8443)),
            ["R-REACH-02"],
            Sev(("R-REACH-02", 3))
        ),
        (
            "docker publishes a database",
            Build.Docker(Build.Container(published: [new("0.0.0.0", 5432, 5432, "tcp"), new("::", 5432, 5432, "tcp")])),
            ["R-REACH-03"],
            Sev(("R-REACH-03", 4))
        ),
        (
            "docker publishes another port",
            Build.Docker(Build.Container(published: [new("", 3000, 3000, "tcp")])),
            ["R-REACH-03"],
            Sev(("R-REACH-03", 3))
        ),
        (
            "docker publishes on loopback, or the web ports",
            Build.Docker(
                Build.Container(published: [new("127.0.0.1", 5432, 5432, "tcp"), new("0.0.0.0", 443, 443, "tcp")])
            ),
            [],
            Any
        ),
        (
            "what docker publishes is said once",
            [
                .. Build.Listeners(("tcp", "0.0.0.0", 5432)),
                .. Build.Docker(Build.Container(published: [new("0.0.0.0", 5432, 5432, "tcp")])),
            ],
            ["R-REACH-03"],
            Any
        ),
        (
            "pod on the host network",
            Build.Kube(Build.Workload(Build.Healthy) with { HostNetwork = true }),
            ["R-REACH-04"],
            Sev(("R-REACH-04", 3))
        ),
        (
            "pod with a host port in the list",
            Build.Kube(Build.Workload(Build.KContainer(probes: true, hostPorts: [6379]))),
            ["R-REACH-04"],
            Sev(("R-REACH-04", 3))
        ),
        (
            "pod with a host port on loopback",
            Build.Kube(Build.Workload(Build.KContainer(probes: true, hostPorts: [6379], hostIp: "127.0.0.1"))),
            [],
            Any
        ),
        (
            "pod with another host port",
            Build.Kube(Build.Workload(Build.KContainer(probes: true, hostPorts: [8080]))),
            [],
            Any
        ),
        (
            "namespace without a policy",
            Build.Kube(s => s with { Policies = new Dictionary<string, int>() }, Build.Workload(Build.Healthy)),
            ["R-REACH-05"],
            Sev(("R-REACH-05", 2))
        ),
        (
            "system namespace without a policy",
            Build.Kube(Build.Workload(Build.Healthy) with { Namespace = "kube-system" }),
            [],
            Any
        ),
        (
            "policies we may not list",
            Build.Kube(
                s => s with { Policies = new Dictionary<string, int>(), Denied = ["networkpolicies"] },
                Build.Workload(Build.Healthy)
            ),
            [],
            Any
        ),
        ("privileged container", Build.Docker(Build.Container(privileged: true)), ["R-PRIV-01"], Sev(("R-PRIV-01", 4))),
        ("container with the docker socket", Build.Docker(Build.Container(mounts: [Socket])), ["R-PRIV-01"], Any),
        (
            "container that can write to /etc",
            Build.Docker(Build.Container(mounts: [new("bind", "/etc", "/host", true)])),
            ["R-PRIV-01"],
            Any
        ),
        (
            "container that reads /etc, or writes to its own folder",
            Build.Docker(
                Build.Container(mounts: [new("bind", "/etc", "/host", false), new("bind", "/etc/shop", "/x", true)])
            ),
            [],
            Any
        ),
        ("stopped privileged container", Build.Docker(Build.Container(privileged: true, state: "exited")), [], Any),
        (
            "privileged pod",
            Build.Kube(Build.Workload(Build.KContainer(probes: true, privileged: true))),
            ["R-PRIV-01"],
            Any
        ),
        (
            "pod with the docker socket",
            Build.Kube(Build.Workload(Build.KContainer(probes: true, mounts: [Socket]))),
            ["R-PRIV-01"],
            Any
        ),
        (
            "docker container as root",
            Build.Docker(Build.Container(user: "0:0"), Build.Container("b", user: "root")),
            ["R-PRIV-02", "R-PRIV-02"],
            Sev(("R-PRIV-02", 3))
        ),
        (
            "docker container and image without a user",
            Build.Docker(Build.Container(user: ""), Build.Container("b", user: "")),
            ["R-PRIV-06"],
            Sev(("R-PRIV-06", 2))
        ),
        (
            "one for each project",
            Build.Docker(Build.Container(user: ""), Build.Container("b", user: "", project: "")),
            ["R-PRIV-06", "R-PRIV-06"],
            Any
        ),
        ("docker image sets a user", Build.Docker(Build.Container(user: "") with { ImageUser = "app" }), [], Any),
        (
            "docker image sets root",
            Build.Docker(Build.Container(user: "") with { ImageUser = "0:0" }),
            ["R-PRIV-02"],
            Any
        ),
        ("docker image would not say", Build.Docker(Build.Container(user: "") with { ImageUser = null }), [], Any),
        ("stopped container without a user", Build.Docker(Build.Container(user: "", state: "exited")), [], Any),
        (
            "k8s container as root",
            Build.Kube(Build.Workload(Build.KContainer(runAsUser: 0, probes: true))),
            ["R-PRIV-02"],
            Any
        ),
        (
            "k8s no declared user",
            Build.Kube(Build.Workload(Build.KContainer(runAsUser: null))),
            ["R-BACK-02", "R-PRIV-03"],
            Sev(("R-PRIV-03", 2), ("R-BACK-02", 2))
        ),
        (
            "k8s declares non-root",
            Build.Kube(Build.Workload(Build.KContainer(runAsUser: null, nonRoot: true, probes: true))),
            [],
            Any
        ),
        (
            "account in group docker",
            Build.Basics(groups: [("docker", ["root", "deploy"]), ("sudo", ["anna"])]),
            ["R-PRIV-04"],
            Sev(("R-PRIV-04", 3))
        ),
        ("account in group lxd", Build.InLxd(true, "anna"), ["R-PRIV-04"], Sev(("R-PRIV-04", 3))),
        ("account in group lxd, LXD not seen", Build.InLxd(null, "anna"), ["R-PRIV-04"], Sev(("R-PRIV-04", 3))),
        ("account in group lxd without LXD", Build.InLxd(false, "anna"), [], Any),
        (
            "web server in group lxd, LXD not seen",
            [.. Build.WebUser("www-data"), .. Build.InLxd(null, "www-data")],
            ["R-PRIV-04", "R-PRIV-05"],
            Sev(("R-PRIV-04", 3), ("R-PRIV-05", 4))
        ),
        ("web server as root", Build.WebUser("root"), ["R-PRIV-05"], Sev(("R-PRIV-05", 4))),
        (
            "web server as an admin",
            [.. Build.WebUser("anna"), .. Build.Basics(groups: ("sudo", ["anna"]))],
            ["R-PRIV-05"],
            Any
        ),
        (
            "web server as nobody special",
            [.. Build.WebUser("www-data"), .. Build.Basics(groups: ("sudo", ["anna"]))],
            [],
            Any
        ),
        (
            "env file everyone can read",
            Build.Basics(files: [Build.File("/srv/.env", M644, group: true, everyone: true)]),
            ["R-SECRET-01"],
            Sev(("R-SECRET-01", 4))
        ),
        (
            "env file a group can read",
            Build.Basics(files: [Build.File("/srv/.env", M640, group: true)]),
            ["R-SECRET-01"],
            Sev(("R-SECRET-01", 3))
        ),
        (
            "env file in a closed folder, or closed itself",
            Build.Basics(files: [Build.File("/home/anna/.env", M644), Build.File("/srv/key.pem", M600)]),
            [],
            Any
        ),
        ("cert in 5 days", Build.Web(Build.Cert(endsIn: Days(5))), ["R-EXP-01"], Sev(("R-EXP-01", 5))),
        ("cert in 15 days", Build.Web(Build.Cert(endsIn: Days(15))), ["R-EXP-01"], Sev(("R-EXP-01", 3))),
        ("cert in 30 days", Build.Web(Build.Cert(endsIn: Days(30))), [], Any),
        (
            "k3s cert in 40 days",
            Build.Web(Build.CertOn(":6443", endsIn: Days(40), "O=k3s, CN=k3s")),
            ["R-EXP-02"],
            Sev(("R-EXP-02", 4))
        ),
        (
            "k3s cert in 10 days",
            Build.Web(Build.CertOn(":6443", endsIn: Days(10), "O=k3s, CN=k3s")),
            ["R-EXP-02"],
            Sev(("R-EXP-02", 5))
        ),
        ("k3s cert in 70 days", Build.Web(Build.CertOn(":6443", endsIn: Days(70))), [], Any),
        (
            "flux not ready",
            Build.Kube(s =>
                s with
                {
                    Flux = [new("flux-system", "kustomization", "shop", false, false, "BuildFailed")],
                }
            ),
            ["R-QUIET-01"],
            Sev(("R-QUIET-01", 3))
        ),
        (
            "flux suspended",
            Build.Kube(s => s with { Flux = [new("flux-system", "kustomization", "shop", true, true, "")] }),
            ["R-QUIET-01"],
            Any
        ),
        (
            "flux fine",
            Build.Kube(s => s with { Flux = [new("flux-system", "kustomization", "shop", true, false, "")] }),
            [],
            Any
        ),
        (
            "crash loop",
            Build.Kube(Build.Workload(Build.KContainer(probes: true, waiting: "CrashLoopBackOff"))),
            ["R-QUIET-02"],
            Sev(("R-QUIET-02", 3))
        ),
        (
            "many restarts",
            Build.Kube(Build.Workload(Build.KContainer(probes: true, restarts: 10))),
            ["R-QUIET-02"],
            Any
        ),
        ("many restarts in docker", Build.Docker(Build.Container(restarts: 12)), ["R-QUIET-02"], Any),
        (
            "starting, few restarts",
            Build.Kube(Build.Workload(Build.KContainer(probes: true, waiting: "ContainerCreating", restarts: 9))),
            [],
            Any
        ),
        ("failed unit", Build.Basics(units: ["nightly.service"]), ["R-QUIET-03"], Sev(("R-QUIET-03", 2))),
        ("no failed unit", Build.Basics(), [], Any),
        ("security updates", Build.Updates(total: 5, security: 2), ["R-UPD-01"], Sev(("R-UPD-01", 4))),
        ("20 other updates", Build.Updates(total: 20), ["R-UPD-02"], Sev(("R-UPD-02", 2))),
        ("19 other updates", Build.Updates(total: 21, security: 2), ["R-UPD-01"], Any),
        ("security count not known", Build.Updates(total: 3, security: -1), [], Any),
        (
            "security updates from extended support",
            Build.Updates(total: 25, esm: 25),
            ["R-UPD-05"],
            Sev(("R-UPD-05", 2))
        ),
        ("reboot required", Build.Updates(reboot: true), ["R-UPD-03"], Sev(("R-UPD-03", 3))),
        ("automatic updates off", Build.Updates(auto: false), ["R-UPD-04"], Sev(("R-UPD-04", 3))),
        ("automatic updates long ago", Build.Updates(lastRun: Days(8)), ["R-UPD-04"], Any),
        ("automatic updates not known", Build.Updates(auto: null), [], Any),
        (
            "holes with a fix",
            Build.Holes(
                Build.HolesIn(criticalFix: 1),
                Build.HolesIn("b", highFix: 1),
                Build.HolesIn("c", criticalNoFix: 5, highNoFix: 5, other: 900)
            ),
            ["R-HOLE-01", "R-HOLE-01"],
            Any
        ),
        ("critical holes with a fix", Build.Holes(Build.HolesIn(criticalFix: 1)), ["R-HOLE-01"], Sev(("R-HOLE-01", 3))),
        ("high holes with a fix", Build.Holes(Build.HolesIn(highFix: 200)), ["R-HOLE-01"], Sev(("R-HOLE-01", 2))),
        (
            "critical holes and an open port",
            [
                .. Build.Docker(Build.Container(published: [new("0.0.0.0", 443, 443, "tcp")])),
                .. Build.Holes(Build.HolesIn(criticalFix: 1)),
            ],
            ["R-HOLE-01"],
            Sev(("R-HOLE-01", 4))
        ),
        ("holes without a fix", Build.Holes(Build.HolesIn(criticalNoFix: 5)), [], Any),
        ("claim without a backup", Build.Kube(Stores), ["R-BACK-01"], Sev(("R-BACK-01", 3))),
        (
            "claim with a backup job",
            Build.Kube(s => s with { CronJobs = [new("shop", "nightly-pg-Dump", "17 22 * * 6", null, false)] }, Stores),
            [],
            Any
        ),
        (
            "backup job of somebody else",
            Build.Kube(s => s with { CronJobs = [new("other", "backup", "17 22 * * 6", null, false)] }, Stores),
            ["R-BACK-01"],
            Any
        ),
        ("cron jobs we may not list", Build.Kube(s => s with { Denied = ["cronjobs"] }, Stores), [], Any),
        (
            "no health check in docker",
            Build.Docker(Build.Container(health: false), Build.Container("b", health: false)),
            ["R-BACK-02"],
            Sev(("R-BACK-02", 2))
        ),
        (
            "a job needs no health check",
            Build.Kube(Build.Workload(Build.KContainer()) with { Kind = "CronJob" }),
            [],
            Any
        ),
        ("disk 83 % full", Build.Basics(disks: [new("/", "ext4", 1000, 830)]), ["R-HOUSE-01"], Sev(("R-HOUSE-01", 3))),
        ("disk 91 % full", Build.Basics(disks: [new("/", "ext4", 1000, 910)]), ["R-HOUSE-01"], Sev(("R-HOUSE-01", 4))),
        ("disk 80 % full", Build.Basics(disks: [new("/", "ext4", 1000, 800)]), [], Any),
        ("unused images", Build.Docker(1_500_000_000, 600_000_000, 0), ["R-HOUSE-02"], Sev(("R-HOUSE-02", 2))),
        ("few unused images", Build.Docker(1_500_000_000, 0, 0), [], Any),
        ("dangling volumes", Build.Docker(0, 0, 3), ["R-HOUSE-03"], Sev(("R-HOUSE-03", 2))),
        (
            "stopped container without a project",
            Build.Docker(Build.Container(state: "exited", project: "")),
            ["R-HOUSE-03"],
            Any
        ),
        ("stopped container of a project", Build.Docker(Build.Container(state: "exited")), [], Any),
        ("sizes not known", Build.Docker(-1, -1, -1), [], Any),
        (
            "blind listeners",
            [Build.Blind("host.listeners", Sight.ToolMissing, "ss is not installed")],
            ["R-BLIND-01"],
            Sev(("R-BLIND-01", 1))
        ),
        ("docker not present is not blind", [Build.Blind("docker", Sight.NotPresent, "")], [], Any),
    ];

    public static TheoryData<string> Names => [.. All.Select(c => c.Name)];

    [Theory, MemberData(nameof(Names))]
    public void Rules(string name)
    {
        var (_, seen, wantRules, wantSeverity) = All.Single(c => c.Name == name);
        var found = Checker.Run(seen, Build.Now).Found;
        Assert.Equal(wantRules, found.Select(f => f.FindingInfo.Analytic.Uid).Order(StringComparer.Ordinal));
        Assert.All(wantSeverity, w =>
            Assert.All(found.Where(f => f.FindingInfo.Analytic.Uid == w.Key), f => Assert.Equal(w.Value, f.SeverityId))
        );
    }

    /// <summary>The table of the rules: rule, kind, proposal, undo, who decides.</summary>
    private static readonly Dictionary<string, (Kind Kind, string? Action, string Undo, string Owner)> Table = new()
    {
        ["R-REACH-01"] = (Kind.TooMuchReachable, "bind_to_loopback", "yes", "you"),
        ["R-REACH-02"] = (Kind.TooMuchReachable, "bind_to_loopback", "yes", "you"),
        ["R-REACH-03"] = (Kind.TooMuchReachable, "publish_on_loopback", "yes", "you"),
        ["R-REACH-04"] = (Kind.TooMuchReachable, null, "n/a", "you"),
        ["R-REACH-05"] = (Kind.TooMuchReachable, "add_default_deny_policy", "yes", "crew"),
        ["R-PRIV-01"] = (Kind.TooMuchPrivilege, "drop_privilege", "yes", "you"),
        ["R-PRIV-02"] = (Kind.TooMuchPrivilege, "run_as_non_root", "yes", "you"),
        ["R-PRIV-03"] = (Kind.TooMuchPrivilege, "declare_non_root", "yes", "crew"),
        ["R-PRIV-04"] = (Kind.TooMuchPrivilege, "remove_from_group", "yes", "you"),
        ["R-PRIV-05"] = (Kind.TooMuchPrivilege, "set_worker_user", "yes", "you"),
        ["R-PRIV-06"] = (Kind.TooMuchPrivilege, "run_as_non_root", "yes", "you"),
        ["R-SECRET-01"] = (Kind.SecretsInWrongPlace, "tighten_file_mode", "yes", "crew"),
        ["R-EXP-01"] = (Kind.SilentExpiry, "renew_certificate", "n/a", "you"),
        ["R-EXP-02"] = (Kind.SilentExpiry, "restart_k3s_in_quiet_hour", "no", "you"),
        ["R-QUIET-01"] = (Kind.QuietFailure, null, "n/a", "you"),
        ["R-QUIET-02"] = (Kind.QuietFailure, null, "n/a", "you"),
        ["R-QUIET-03"] = (Kind.QuietFailure, null, "n/a", "you"),
        ["R-UPD-01"] = (Kind.OutOfDate, "apply_security_updates", "partly", "crew"),
        ["R-UPD-02"] = (Kind.OutOfDate, "apply_updates", "partly", "crew"),
        ["R-UPD-03"] = (Kind.OutOfDate, "reboot_in_quiet_hour", "no", "you"),
        ["R-UPD-04"] = (Kind.OutOfDate, "enable_unattended_upgrades", "yes", "you"),
        ["R-UPD-05"] = (Kind.OutOfDate, null, "n/a", "you"),
        ["R-HOLE-01"] = (Kind.OutOfDate, null, "n/a", "you"),
        ["R-BACK-01"] = (Kind.NoWayBack, null, "n/a", "you"),
        ["R-BACK-02"] = (Kind.NoWayBack, "add_health_check", "yes", "crew"),
        ["R-HOUSE-01"] = (Kind.Housekeeping, null, "n/a", "you"),
        ["R-HOUSE-02"] = (Kind.Housekeeping, "clear_unused_images", "no", "crew"),
        ["R-HOUSE-03"] = (Kind.Housekeeping, null, "n/a", "you"),
        ["R-BLIND-01"] = (Kind.CouldNotSee, "grant_read_access", "yes", "you"),
    };

    internal static IReadOnlyList<FindingRecord> EveryRecord =>
        [.. All.SelectMany(c => Checker.Run(c.Seen, Build.Now).Found)];

    [Fact]
    public void FindingsAreValidRecords() => Assert.All(EveryRecord, r =>
        {
            Schema.AssertValid(r);
            var ours = r.Unmapped.Ours;
            var want = Table[r.FindingInfo.Analytic.Uid];
            // Nobody can change the settings of a program that may not be there.
            if (RuleTable.IsProgramUnseen(r.FindingInfo.Analytic.Uid, ReachFacts.Of(r)))
            {
                want = want with { Item2 = null, Item3 = "n/a" };
            }

            Assert.Equal(want, (ours.Kind, ours.Proposal?.Action, ours.Undo.Possible, ours.Decision.Owner));
            Assert.True(ours.Decision.NeedsApproval);
            Assert.NotEmpty(ours.Undo.How);
        });

    [Fact]
    public void TableOrder() => Assert.Equal(Table.Keys, RuleTable.All.Select(r => r.Id));

    /// <summary>
    /// The first finding of each rule by name and id. A change here makes every open finding of that rule "gone" and
    /// "new" on the next visit, so it must never happen by accident.
    /// </summary>
    private static readonly Dictionary<string, string> Pinned = new()
    {
        ["R-BACK-01"] = "shop/Deployment/web bca28d8246575afb",
        ["R-BACK-02"] = "kube-app/shop 5315897f05d761d0",
        ["R-BLIND-01"] = "probe/host.listeners 14d0df2c2dda8645",
        ["R-EXP-01"] = "certificate/127.0.0.1:443/CN=shop.example.org b59ce479a7c01563",
        ["R-EXP-02"] = "certificate/127.0.0.1:6443/O=k3s, CN=k3s 359d1f8001f96c3f",
        ["R-HOLE-01"] = "docker/shop-app 00341054fbd59057",
        ["R-HOUSE-01"] = "disk/ 7ae901bbac3461ba",
        ["R-HOUSE-02"] = "docker/unused-images 83683070d5600c4e",
        ["R-HOUSE-03"] = "docker/dangling-volumes 55baa9124f0518f6",
        ["R-PRIV-01"] = "docker/shop-app bdabbb71388f9558",
        ["R-PRIV-02"] = "docker/shop-app 247299f2e44014e6",
        ["R-PRIV-03"] = "shop/Deployment/web/web c4f35cd80c6344a7",
        ["R-PRIV-04"] = "group/docker/deploy 0751e1c79498767c",
        ["R-PRIV-05"] = "nginx/worker-user c88c1f5da39fc6d4",
        ["R-PRIV-06"] = "docker-app/shop 01b1273684b487c6",
        ["R-QUIET-01"] = "flux/flux-system/kustomization/shop 386b415a1cfd8752",
        ["R-QUIET-02"] = "shop/Deployment/web/web 23c4b3d4b4c6fc11",
        ["R-QUIET-03"] = "unit/nightly.service 304884ab5c6d7dd7",
        ["R-REACH-01"] = "tcp/0.0.0.0/5432 93780e1568b77837",
        ["R-REACH-02"] = "tcp/0.0.0.0/9100 8b17492e006d7944",
        ["R-REACH-03"] = "docker/shop-app/tcp/5432 68519f8ee943d361",
        ["R-REACH-04"] = "shop/Deployment/web 67c345d7668aca71",
        ["R-REACH-05"] = "namespace/shop adc5cbbef6af29fd",
        ["R-SECRET-01"] = "file/srv/.env aa728f8cb87c81e8",
        ["R-UPD-01"] = "system/security-updates 2d232a13a0c7365c",
        ["R-UPD-02"] = "system/updates 165d98fc623249e0",
        ["R-UPD-03"] = "system/reboot 7ae963e7b0202c7a",
        ["R-UPD-04"] = "system/unattended-upgrades 59f0af476a9e6628",
        ["R-UPD-05"] = "system/esm-updates e7c9ec9d4c4a22d2",
    };

    [Fact]
    public void SubjectsAreStable()
    {
        var first = EveryRecord
            .GroupBy(r => r.FindingInfo.Analytic.Uid)
            .ToDictionary(g => g.Key, g => $"{g.First().Resources[0].Uid} {g.First().FindingInfo.Uid}");
        Assert.Equal(
            Pinned.OrderBy(p => p.Key, StringComparer.Ordinal),
            first.OrderBy(p => p.Key, StringComparer.Ordinal)
        );

        static IEnumerable<string> Ids(Observation[] o) =>
            Checker.Run(o, Build.Now).Found.Select(f => f.FindingInfo.Uid);
        Assert.All(All, c => Assert.Distinct(Ids(c.Seen)));
        // Restarted: the image and the count differ, the name does not.
        var before = Build.Container(privileged: true);
        Assert.Equal(
            Ids(Build.Docker(before)),
            Ids(Build.Docker(before with { ImageDigest = "sha256:11", RestartCount = 3 }))
        );
    }

    [Fact]
    public void TitlesSayOnlyWhatWasSeen()
    {
        static string Title(string rule) =>
            EveryRecord.First(r => r.FindingInfo.Analytic.Uid == rule).FindingInfo.Title;
        Assert.Contains("does not declare", Title("R-PRIV-03"));
        Assert.DoesNotContain("runs as root", Title("R-PRIV-03"));
        Assert.Contains("no sign of a backup", Title("R-BACK-01"));
        Assert.DoesNotContain("no backup", Title("R-BACK-01"));
    }

    [Theory]
    [InlineData(41641, "Tailscale")]
    [InlineData(51820, "WireGuard")]
    [InlineData(68, "DHCP")]
    [InlineData(546, "DHCP")]
    public void PortsTheNetworkItselfNeedsAreNotToBeClosed(int port, string user)
    {
        // Closing the VPN's own port could lock the owner out, so there is no proposal to do it.
        var r = Assert.Single(Checker.Run(Build.Listeners(("udp", "0.0.0.0", port)), Build.Now).Found);
        Assert.Equal("R-REACH-02", r.FindingInfo.Analytic.Uid);
        Assert.Null(r.Unmapped.Ours.Proposal);
        Assert.Equal("n/a", r.Unmapped.Ours.Undo.Possible);
        Assert.Contains(user, r.FindingInfo.Title);
        Assert.Contains("leave", r.Remediation!.Desc);
        Assert.Equal(2, r.SeverityId);
        Schema.AssertValid(r);
        var program = Build.Seen("host.listeners", new Listeners([new("tcp", "0.0.0.0", port, "", "app", 0)], true));
        Assert.NotNull(Assert.Single(Checker.Run([program], Build.Now).Found).Unmapped.Ours.Proposal);
        Assert.Equal(
            3,
            Assert.Single(Checker.Run(Build.Listeners(("tcp", "0.0.0.0", port)), Build.Now).Found).SeverityId
        );
    }

    [Fact]
    public void EveryRuleInTheTableHasCases() => Assert.All(RuleTable.All, rule =>
        {
            Assert.Contains(All, c => c.Rules.Contains(rule.Id));
            Assert.Contains(All, c => !c.Rules.Contains(rule.Id));
        });

    [Fact]
    public void BlindnessIsHandedOn()
    {
        var notChecked = Checker
            .Run(
                [
                    Build.Blind("host.listeners", Sight.ToolMissing, "ss is not installed"),
                    Build.Blind("docker", Sight.NotPresent, "there is no Docker here"),
                    .. Build
                        .Kube()
                        .With(
                            new Gap("networkpolicies", "we may not list them", "R-REACH-05")
                            {
                                Subjects = ["namespace/*"],
                                Except = ["namespace/x"],
                            },
                            new Gap("services", "we may not list them")
                        ), // no finding rests on it
                ],
                Build.Now
            )
            .NotChecked;
        Assert.Collection(
            notChecked,
            n => Assert.Equal(("host.listeners", null, "ss is not installed"), (n.Probe, n.Rules, n.Why)),
            n =>
            {
                Assert.Equal(("kube", "networkpolicies: we may not list them"), (n.Probe, n.Why));
                Assert.Equal(["R-REACH-05"], n.Rules!);
                Assert.Equal(["namespace/*"], n.Subjects!);
                Assert.Equal(["namespace/x"], n.Except);
            }
        );
    }

    /// <summary>A check at the start is not none. It does not see a container that hangs later, so it is still a finding.</summary>
    [Fact]
    public void AContainerWithOnlyAStartCheckIsNamedAsThat()
    {
        static FindingRecord Found(params KContainer[] containers) =>
            Assert.Single(Checker.Run(Build.Kube(Build.Workload(containers)), Build.Now).Found, f =>
                f.FindingInfo.Analytic.Uid == "R-BACK-02"
            );
        static KContainer Named(string name, bool start = false) =>
            Build.KContainer(name) with
            {
                HasStartCheck = start,
            };
        static string[] Facts(FindingRecord r) =>
            [
                .. r
                    .Unmapped.Ours.Evidence[0]
                    .Facts.Where(f => !f.Key.StartsWith("reach_"))
                    .Select(f => $"{f.Key}={f.Value}"),
            ];

        var one = Found(Build.Healthy, Named("join", start: true));
        Assert.Equal(
            "1 of 2 containers in the namespace shop has a health check only for its start (web (join))",
            one.FindingInfo.Title
        );
        Assert.Equal(
            ["without=1", "of=2", "containers=web (join)", "only_at_start=1", "only_at_start_containers=web (join)"],
            Facts(one)
        );
        Assert.Equal(
            "2 of 2 containers in the namespace shop have a health check only for their start (web (a), web (b))",
            Found(Named("a", true), Named("b", true)).FindingInfo.Title
        );

        var both = Found(Build.Healthy, Named("join", start: true), Named("plain"));
        Assert.Equal(
            "1 of 3 containers in the namespace shop has no health check (web (plain)), and 1 has one only for its start (web (join))",
            both.FindingInfo.Title
        );
        Assert.Equal(
            [
                "without=2",
                "of=3",
                "containers=web (join), web (plain)",
                "only_at_start=1",
                "only_at_start_containers=web (join)",
            ],
            Facts(both)
        );
        Assert.Equal(
            "1 of 3 containers in the namespace shop has no health check (web (c)), and 2 have one only for their start (web (a), web (b))",
            Found(Named("a", true), Named("b", true), Named("c")).FindingInfo.Title
        );

        Assert.Equal(["without=1", "of=1", "containers=web (plain)"], Facts(Found(Named("plain")))); // as before
        Assert.DoesNotContain(
            Checker.Run(Build.Kube(Build.Workload(Build.Healthy with { HasStartCheck = true })), Build.Now).Found,
            f => f.FindingInfo.Analytic.Uid == "R-BACK-02"
        );
        // A check at the start does stop an update that does not start.
        Assert.DoesNotContain("An update does not see it", one.FindingInfo.Desc);
        Assert.Contains("With no check at all, an update does not see it either.", one.FindingInfo.Desc);
        // The sentence for several apps is about both kinds.
        Assert.Contains("while they run", NoteRenderer.Sentence([one, both]));
    }
}
