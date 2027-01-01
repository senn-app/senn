using Checkup.Plugins.KnownHoles;
using Checkup.Probes;

namespace Checkup.Tests.Support;

internal static partial class Build
{
    public static Observation Seen(string probe, ProbeData data) => new(probe, Sight.Seen, null, null, Now, data);

    public static Observation Blind(string probe, Sight sight, string why) =>
        new(probe, sight, why, "Let us in.", Now, null);

    public static Observation[] Listeners(params (string Proto, string Addr, int Port)[] items) =>
        ListenersOn("", items);

    public static Observation[] ListenersOn(string iface, params (string Proto, string Addr, int Port)[] items) =>
        [
            Seen(
                "host.listeners",
                new Listeners([.. items.Select(i => new Listener(i.Proto, i.Addr, i.Port, iface, "", 0))], false)
                {
                    Interfaces = Cards(iface),
                    HasPublicIPv4 = true,
                }
            ),
        ];

    /// <summary>What such an interface has on most servers.</summary>
    private static Dictionary<string, IReadOnlyList<string>> Cards(string iface) =>
        iface switch
        {
            "" => [],
            "docker0" => new() { [iface] = ["172.17.0.1"] },
            _ => new() { [iface] = ["100.64.0.7"] },
        };

    public static KContainer KContainer(
        string name = "web",
        long? runAsUser = 1000,
        bool? nonRoot = null,
        bool privileged = false,
        bool probes = false,
        int[]? hostPorts = null,
        string hostIp = "",
        Mount[]? mounts = null,
        int restarts = 0,
        string waiting = ""
    ) =>
        new(
            name,
            "web:1",
            "",
            runAsUser,
            nonRoot,
            privileged,
            probes,
            probes,
            [.. (hostPorts ?? []).Select(p => new HostPort(hostIp, p, "tcp"))],
            mounts ?? [],
            [],
            [],
            restarts,
            waiting
        )
        {
            Runs = true,
        };

    public static KContainer Healthy => KContainer(probes: true);

    public static Workload Workload(params KContainer[] containers) =>
        new(
            "shop",
            "Deployment",
            "web",
            containers,
            false,
            "default",
            [],
            new Dictionary<string, string> { ["app"] = "web" }
        );

    public static Observation[] Kube(params Workload[] workloads) => Kube(s => s, workloads);

    public static Observation[] Kube(Func<KubeState, KubeState> change, params Workload[] workloads) =>
        [
            Seen(
                "kube",
                change(new KubeState(workloads, [], [], [], [], new Dictionary<string, int> { ["shop"] = 1 }, []))
            ),
        ];

    public static Container Container(
        string name = "shop-app",
        string user = "1000",
        bool privileged = false,
        bool health = true,
        string state = "running",
        string project = "shop",
        PortBinding[]? published = null,
        Mount[]? mounts = null,
        int restarts = 0
    ) =>
        new(
            name,
            "shop:1",
            "sha256:00",
            state,
            project,
            user,
            privileged,
            "bridge",
            [],
            published ?? [],
            mounts ?? [],
            health,
            restarts,
            []
        );

    public static Observation[] Docker(params Container[] containers) => Docker(0, 0, 0, containers);

    public static Observation[] Docker(long reclaimable, long cache, int volumes, params Container[] containers) =>
        [
            Seen(
                "docker",
                new DockerState(
                    containers,
                    0,
                    reclaimable,
                    cache,
                    volumes,
                    containers.Count(c => c.State == "running"),
                    []
                )
            ),
        ];

    public static Observation[] Web(params Cert[] certs) => [Seen("web", new WebState("www-data", [], certs, []))];

    public static ContainerHoles HolesIn(
        string container = "shop-app",
        int criticalFix = 0,
        int criticalNoFix = 0,
        int highFix = 0,
        int highNoFix = 0,
        int other = 0
    ) =>
        new(
            container,
            "shop:1",
            criticalFix,
            criticalNoFix,
            highFix,
            highNoFix,
            other,
            criticalFix + highFix == 0 ? [] : [new Hole("CVE-2029-1111", "libexample", "1.0", "1.1")]
        );

    /// <summary>What the scanner found, with a list that is two days old.</summary>
    public static Observation[] Holes(params ContainerHoles[] containers) =>
        [
            Seen(
                "docker.holes",
                new ImageHolesData(
                    "trivy",
                    "0.77.0",
                    Now.AddDays(-2),
                    null,
                    containers.Length,
                    containers.Count(c => c.CriticalFix + c.HighFix > 0),
                    containers
                )
            ),
        ];

    /// <summary>The same observation with something it could not see.</summary>
    public static Observation[] With(this Observation[] seen, params Gap[] gaps) =>
        [seen[0] with { Gaps = gaps }, .. seen[1..]];

    public static Observation[] WebUser(string user) => [Seen("web", new WebState(user, [], [], []))];

    public static Cert Cert(TimeSpan endsIn) => CertOn("127.0.0.1:443", endsIn);

    public static Cert CertOn(string endpoint, TimeSpan endsIn, string subject = "CN=shop.example.org") =>
        new(
            endpoint.StartsWith(':') ? "127.0.0.1" + endpoint : endpoint,
            subject,
            ["shop.example.org"],
            Now + endsIn,
            false
        );

    public static Observation[] Basics(
        Disk[]? disks = null,
        string[]? units = null,
        FileFact[]? files = null,
        params (string Group, string[] Members)[] groups
    ) =>
        [
            Seen(
                "host.basics",
                new Basics(
                    disks ?? [new Disk("/", "ext4", 100, 10)],
                    units ?? [],
                    groups.ToDictionary(g => g.Group, IReadOnlyList<string> (g) => g.Members),
                    files ?? []
                )
            ),
        ];

    /// <param name="hasLxd">Whether LXD is there or comes on demand. null: we could not tell.</param>
    public static Observation[] InLxd(bool? hasLxd, params string[] members) => InLxd(hasLxd, [], members);

    public static Observation[] InLxd(
        bool? hasLxd,
        (string Group, string[] Members)[] others,
        params string[] members
    ) =>
        [
            .. Basics(groups: [.. others, ("lxd", members)])
                .Select(o => o with { Data = (Basics)o.Data! with { HasLxd = hasLxd } }),
        ];

    public static FileFact File(string path, UnixFileMode mode, bool group = false, bool everyone = false) =>
        new(path, "anna", "deploy", mode, Now, group, everyone);

    public static Observation[] Updates(
        int total = 0,
        int security = 0,
        bool reboot = false,
        bool? auto = true,
        TimeSpan? lastRun = null,
        int esm = 0
    ) =>
        [
            Seen(
                "host.updates",
                new Updates(
                    total,
                    security,
                    esm,
                    reboot,
                    auto,
                    Now - (lastRun ?? TimeSpan.FromHours(6)),
                    TimeSpan.FromHours(1)
                )
            ),
        ];
}
