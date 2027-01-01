using Checkup.Plugins.KnownHoles;
using Checkup.Probes;

namespace Checkup.Tests.Support;

/// <summary>
/// Made up: a cluster that opens its ports by itself, a web server of which we could not read
/// one file, containers in every group, and known holes in more images than have a line of their own.
/// </summary>
internal static class FullServer
{
    /// <param name="player">The program on port 8096. "": we cannot see it.</param>
    /// <param name="web">The program on port 443.</param>
    /// <param name="cacheRuns">Without it the container shop-cache stands still, and nobody looks into its image.</param>
    /// <param name="dbHoles">The critical holes with a fix in the image of shop-db.</param>
    /// <param name="chat">The address of the port 5222.</param>
    /// <param name="unasked">What no question is about: a site in front of two containers, of which nobody looked into one, and another program on port 4108.</param>
    public static Observation[] Seen(
        string player = "player",
        string web = "nginx",
        bool cacheRuns = true,
        int dbHoles = 9,
        string chat = "203.0.113.9",
        bool newRow = false,
        bool unasked = false
    )
    {
        static Dictionary<string, string> Is(string app) => new() { ["app"] = app };
        Listener At(string address, int port, string process = "", string iface = "", string proto = "tcp") =>
            new(proto, address, port, iface, process, 0);
        string[] behind = ["shop", "blog", "wiki", "photos", "notes", "forms", "status", "search", "mail", "files"];
        Listener[] ports =
        [
            At("0.0.0.0", 22, "sshd"),
            At("::", 22, "sshd"),
            At("*", 80, "nginx"),
            At("*", 443, web),
            At("*", 6443, "k3s-server"),
            At("*", 10250, "k3s-server"),
            At("203.0.113.9", 41641, "relay", proto: "udp"),
            At("*", 51820, proto: "udp"),
            .. new[] { 443, 5252, 7010, 7020, 7030 }.Select(p => At("100.64.0.7", p, iface: "tailscale0")),
            At("fd00::7", 12001, iface: "tailscale0"),
            At("fd00::7", 12002, iface: "tailscale0"),
            .. Enumerable
                .Range(4101, 8)
                .Select(p => At("127.0.0.1", p, unasked && p == 4108 ? "python3" : "puma", "lo")),
            .. new[] { 53, 5432, 5501, 5502, 5503, 6444, 7501, 7502, 7503, 7504, 7505, 10248, 10249, 10256 }.Select(p =>
                At("127.0.0.1", p, iface: "lo")
            ),
            At("172.17.0.1", 3128, "squid", "docker0"),
            // One that a person was asked about before its program had a name.
            At("0.0.0.0", 8096, player),
            At("127.0.0.1", 2650, iface: "lo"),
            At("172.17.0.1", 2650, iface: "docker0"),
            At(chat, 5222, "chatd"),
            .. newRow ? [At("100.64.0.7", 7040, iface: "tailscale0")] : (Listener[])[],
        ];
        var kube = Build.Kube(
            s =>
                s with
                {
                    Services =
                    [
                        .. behind.Select(
                            (a, i) => new KService("web", a, "ClusterIP", $"10.43.0.{i + 10}", [80], [], Is(a))
                        ),
                    ],
                },
            [
                .. behind.Select(a =>
                    Build.Workload(Build.Healthy) with
                    {
                        Namespace = "web",
                        Name = a,
                        Labels = Is(a),
                    }
                ),
                .. Enumerable
                    .Range(1, 25)
                    .Select(i =>
                        Build.Workload(Build.Healthy) with
                        {
                            Namespace = i < 9 ? "kube-system" : "tools",
                            Name = $"app-{i:00}",
                            Labels = Is($"app-{i:00}"),
                        }
                    ),
            ]
        );
        Container Container(string name, string image, params PortBinding[] published) =>
            Build.Container(name, project: "", published: published) with
            {
                Image = image,
                ImageDigest = "sha256:" + image,
            };
        Container[] containers =
        [
            Container(
                "courier",
                "courier:2",
                new("127.0.0.1", 2650, 2650, "tcp"),
                new("172.17.0.1", 2650, 2650, "tcp")
            ),
            Container("agent", "agent:3") with
            {
                NetworkMode = "host",
                Privileged = true,
            },
            Container("shop-db", "db:17") with
            {
                User = "root",
            },
            Container("blog-db", "db:17") with
            {
                User = "root",
            },
            Container("shop-cache", "cache:7") with
            {
                State = cacheRuns ? "running" : "exited",
            },
            Container("mail", "mail:2", new PortBinding("0.0.0.0", 2525, 25, "tcp")) with
            {
                User = "root",
            },
            Container("admin", "admin:1", new PortBinding("100.64.0.7", 9443, 9443, "tcp")) with
            {
                User = "root",
            },
            .. unasked
                ? [Container("pages", "pages:4", new PortBinding("127.0.0.1", 3100, 80, "tcp"))]
                : (Container[])[],
        ];
        ContainerHoles Holes(string name, string image, int critical, int high) =>
            Build.HolesIn(name, criticalFix: critical, highFix: high) with
            {
                Image = image,
            };
        ContainerHoles[] holes =
        [
            Holes("courier", "courier:2", 2, 30),
            Holes("agent", "agent:3", 1, 4),
            Holes("shop-db", "db:17", dbHoles, 40),
            Holes("blog-db", "db:17", dbHoles, 40),
            .. cacheRuns ? [Holes("shop-cache", "cache:7", 3, 0)] : (ContainerHoles[])[],
            Holes("mail", "mail:2", 0, 12),
            Holes("admin", "admin:1", 1, 8),
        ];
        Site Site(string name, string listen, params string[] upstreams) =>
            new([name], [listen], upstreams, false, "/etc/nginx/x");
        return
        [
            Build.Seen("host.listeners", new Listeners(ports, true) { HasPublicIPv4 = true }),
            .. Build.Basics(units: ["backup.service"], groups: ("docker", ["anna"])),
            .. Build.Docker(containers),
            .. kube,
            .. Build
                .Holes(holes)
                .Select(o =>
                    // Two containers can use one image, and the scanner looks into it once.
                    o with
                    {
                        Data = (ImageHolesData)o.Data! with
                        {
                            Images = holes.Select(h => h.Image).Distinct().Count(),
                            ImagesWithFix = holes.Select(h => h.Image).Distinct().Count(),
                        },
                    }
                )
                .ToArray()
                .With([
                    .. cacheRuns
                        ? (Gap[])[]
                        :
                        [
                            new Gap("the image of shop-cache", "we skip containers that are not running", "R-HOLE-01")
                            {
                                Subjects = ["docker/shop-cache"],
                            },
                        ],
                    .. unasked
                        ?
                        [
                            new Gap(
                                KnownHoles.Say("image", ("name", "pages")),
                                KnownHoles.Say("not_into_it", ("why", KnownHoles.Say("no_time"))),
                                KnownHoles.Rule
                            )
                            {
                                Subjects = ["docker/pages"],
                            },
                        ]
                        : (Gap[])[],
                ]),
            Build.Seen(
                "web",
                new WebState(
                    "www-data",
                    [
                        .. behind.Select((a, i) => Site($"{a}.example.org", "443 ssl", $"10.43.0.{i + 10}:80")),
                        Site("www.example.org", "80"),
                        Site("old.example.org", "443 ssl"),
                        .. Enumerable
                            .Range(1, 4)
                            .Select(i => Site($"in-{i}.example.org", "127.0.0.1:4101", $"10.43.0.{i + 10}:80")),
                        .. unasked
                            ? [Site("office.example.org", "443 ssl", "127.0.0.1:2525", "127.0.0.1:3100")]
                            : (Site[])[],
                    ],
                    [],
                    ["sites-enabled/private"]
                )
            ),
        ];
    }
}
