using System.Text.RegularExpressions;
using Checkup.Notes;
using Checkup.Probes;
using Checkup.Reach;
using Checkup.Records;
using Checkup.Redact;

namespace Checkup.Rules;

/// <summary>One finding of a rule. Subject is made of names that survive a restart, never of generated ids.</summary>
/// <param name="Marked">The title, with a mark around each name from the server. The record keeps it without them.</param>
public sealed record Hit(
    string Subject,
    string ResourceType,
    string Name,
    string? Namespace,
    string Marked,
    int Severity,
    IReadOnlyList<Observation> From,
    (string Name, string Value)[] Facts
)
{
    public string Title => Marks.Plain(Marked);

    public string? Target { get; init; }
    public string? Remedy { get; init; }

    /// <summary>What it means, when that is not what the rule says for the others.</summary>
    public string? Means { get; init; }

    /// <summary>For the one thing a rule finds that is better left alone.</summary>
    public bool NothingToDo { get; init; }
}

public sealed record Rule(
    string Id,
    Kind Kind,
    string? Action,
    string Undo,
    string UndoHow,
    string Owner,
    string Means,
    string Remedy,
    string Effect,
    Counting Counts,
    Func<IReadOnlyList<Observation>, IEnumerable<Hit>> Find
)
{
    /// <summary>What we propose is to listen on this server only. Beside a program that passes ports on, that may not be the end of it.</summary>
    public bool EndsAtThisServer => Action is "bind_to_loopback" or "publish_on_loopback";

    /// <summary>The remedy for a line that is about several things. null: it reads right for them too.</summary>
    public string? ForSeveral { get; init; }
}

/// <summary>Every rule, in the order of the documentation. A rule is data plus one small function.</summary>
public static partial class RuleTable
{
    private const string You = "you",
        Crew = "crew";
    internal const int Low = 2;
    private const int Medium = 3,
        High = 4,
        Critical = 5;

    /// <summary>Containers that are set to run as root.</summary>
    internal const string AsRoot = "R-PRIV-02";

    internal const string NothingToUndo = "There is nothing to take back: we would not change anything here.";

    /// <summary>Ports that data stores and admin interfaces use.</summary>
    private static readonly int[] DataAndAdminPorts =
    [
        2375,
        2376,
        3306,
        5432,
        5984,
        6379,
        6443,
        8086,
        9000,
        9042,
        9090,
        9200,
        9300,
        10250,
        11211,
        15672,
        27017,
    ];
    private static readonly int[] MeantToBeOpen = [22, 80, 443];

    /// <summary>
    /// The ports whose job we know, and who needs them. How bad an open one is goes by the program that has it. What to do
    /// about it goes by the port: a program that we do not know by its name can be doing that job all the same.
    /// The network's own plumbing we write down and ask nothing, because closing it could lock the owner out. Keep that
    /// part short: a port in it no longer stands out when something else uses it.
    /// </summary>
    private static readonly Dictionary<(string Proto, int Port), PortJob> Jobs = new()
    {
        [("udp", 68)] = Dhcp,
        [("udp", 546)] = Dhcp,
        [("udp", 41641)] = new(Needs.TheNetwork, "Tailscale", "Tailscale", ["tailscaled"]),
        [("udp", KernelPorts.WireGuardPort)] = new(
            Needs.TheNetwork,
            "WireGuard",
            "WireGuard",
            ["wireguard-go", "boringtun", "boringtun-cli"]
        ),
        [("tcp", 6443)] = new(
            Needs.TheCluster,
            "the cluster's own API",
            "a cluster's own API",
            ["k3s", "k3s-server", "rke2", "rke2-server", "k0s", "kubelite", "kube-apiserver"]
        ),
        [("tcp", 16443)] = new(
            Needs.TheCluster,
            "the cluster's own API",
            "a cluster's own API in MicroK8s",
            ["kubelite", "kube-apiserver"]
        ),
        [("tcp", 10250)] = new(
            Needs.TheCluster,
            "the part of a cluster that runs on each server",
            "the part of a cluster that runs on each server",
            ["k3s", "k3s-server", "k3s-agent", "rke2", "rke2-server", "rke2-agent", "k0s", "kubelite", "kubelet"]
        ),
        [("tcp", 10256)] = new(
            Needs.ALoadBalancer,
            "the cluster's proxy",
            "the proxy of a cluster",
            ["kube-proxy", "k3s", "k3s-server", "k3s-agent", "kubelite"]
        ),
        [("tcp", 9345)] = new(
            Needs.ItsServers,
            "the port where servers join the cluster",
            "the port where servers join a cluster of RKE2",
            ["rke2", "rke2-server"]
        ),
        [("tcp", 2379)] = ClusterData,
        [("tcp", 2380)] = ClusterData,
        [("tcp", 2377)] = DockerSwarm,
        [("tcp", 7946)] = DockerSwarm,
        [("udp", 7946)] = DockerSwarm,
    };

    /// <summary>Another program that is known for one of these ports, by the name it has there.</summary>
    private static readonly Dictionary<(string Proto, int Port), PortJob> AlsoUsedFor = new()
    {
        [("tcp", 7946)] = MetalLb,
        [("udp", 7946)] = MetalLb,
    };

    /// <summary>Its parts on the servers of a cluster find each other on the number that Docker Swarm has too.</summary>
    private static PortJob MetalLb =>
        new(Needs.ItsServers, "the cluster's load balancer MetalLB", "the load balancer MetalLB", ["speaker"]);

    // Linux keeps 15 signs of the name of a program.
    private static PortJob Dhcp =>
        new(
            Needs.TheNetwork,
            "DHCP",
            "DHCP",
            [
                "systemd-network",
                "NetworkManager",
                "dhclient",
                "dhcpcd",
                "dhcp6c",
                "odhcp6c",
                "udhcpc",
                "udhcpc6",
                "connmand",
            ]
        );

    /// <summary>etcd is also used without a cluster of Kubernetes, so its name alone does not say whose it is.</summary>
    private static PortJob ClusterData =>
        new(
            Needs.ItsServers,
            "the store of the cluster's settings",
            "etcd, where a cluster keeps its settings",
            ["k3s", "k3s-server", "rke2", "rke2-server", "k0s"]
        );

    /// <summary>A server alone can be a swarm too: some tools that install apps set one up. Then nobody else uses its ports.</summary>
    private static PortJob DockerSwarm => new(Needs.TheSwarm, "Docker Swarm", "Docker Swarm", [Dockerd]);

    /// <summary>Who does not get along without such a port.</summary>
    private enum Needs
    {
        /// <summary>The server itself, to be on its network at all.</summary>
        TheNetwork,

        /// <summary>The apps of a cluster too, through the server's own address.</summary>
        TheCluster,

        /// <summary>Only the other servers of a cluster.</summary>
        ItsServers,

        /// <summary>Only what stands in front of a cluster and passes visitors on to its servers.</summary>
        ALoadBalancer,

        /// <summary>Only the other servers of a swarm, Docker's own kind of cluster. No kubeconfig names it.</summary>
        TheSwarm,
    }

    /// <param name="Name">What it is when one of the programs holds it.</param>
    /// <param name="Usually">What it is on most servers, for who does not see the program, or sees another one.</param>
    /// <param name="Programs">Whole names. Another program on this number is judged like on any other. A client such as kubectl can hold the port of a cluster too, to forward it, and is not the cluster.</param>
    private sealed record PortJob(Needs Who, string Name, string Usually, string[] Programs);

    /// <summary>Docker itself. It holds the ports of a swarm, and those that a service publishes.</summary>
    internal const string Dockerd = "dockerd";
    private const string Sshd = "sshd",
        Systemd = "systemd";

    /// <summary>The program that Docker starts for a port. ss names it to root.</summary>
    internal const string DockersHelper = "docker-proxy";

    /// <summary>Where Docker takes orders. Whoever sees dockerd there has opened that, and no service.</summary>
    private static readonly int[] DockersOwnApi = [2375, 2376];

    /// <summary>A number that data stores, admin tools or the network itself use. Whoever has it did not get it by chance.</summary>
    internal static bool IsKnownFor(int port) =>
        DataAndAdminPorts.Contains(port) || Jobs.Keys.Any(job => job.Port == port);

    /// <summary>A port by which we know a cluster that kubectl can read. Docker Swarm is none.</summary>
    internal static bool IsPortOfCluster(string proto, int port) =>
        Jobs.GetValueOrDefault((proto, port)) is { Who: Needs.TheCluster };

    /// <summary>A port by which the servers of a swarm find each other.</summary>
    internal static bool IsPortOfSwarm(string proto, int port) =>
        Jobs.GetValueOrDefault((proto, port)) is { Who: Needs.TheSwarm };

    private static readonly string[] BackupWords = ["backup", "dump", "restic", "kopia", "snapshot", "velero"];
    private static readonly string[] JobKinds = ["Job", "CronJob"];

    // ---- what counts for an answer ----

    /// <summary>What a fact says when nobody could tell.</summary>
    internal const string NotKnown = "not known";
    private const string None = "none",
        Restarted = "has restarted often",
        Crashing = "keeps crashing",
        NoImage = "cannot get its image";

    private const string InstallThem =
            "If you have no reason to hold them back, install them. A service may restart on the way.",
        InstallIt = "If you have no reason to hold it back, install it. A service may restart on the way.";

    // Few and wide: a note that asks again every week is a note nobody reads. They stand above All, which uses them.
    private static readonly int[] Many = [3, 10, 30],
        Waiting = [10, 50, 200];

    private const string OrNone = "another program listens there, or none";

    private static readonly Counted Program = new("process", OrNone)
    {
        Several = true,
        NotKnown = ("a program we could not see", "we see which program listens there"),
        Nobody = (NoProgram, "no program that we found"),
        // Another program with numbers that the system picks is another finding, and so is a port that no program holds.
        Ahead = now =>
            now.ContainsKey(NameUnread) ? "a program listens there whose name we can read, or none"
            : now.ContainsKey(NumberFrom) ? "another program listens there"
            : OrNone,
    };

    /// <summary>The system picked the numbers, so they say nothing. That there are more of them does: somebody opened one since.</summary>
    private static readonly Counted MorePorts = new("port", "it holds more such ports than now")
    {
        OnlyMore = true,
        Say = v => PortList.Of(v).Name,
        Ahead = now => now.ContainsKey(NumberFrom) ? "it holds more such ports than now" : null,
    };

    /// <summary>The devices of the kernel that stand in the sentence about a port without a program.</summary>
    internal const string Devices = "devices";

    /// <summary>All such devices of this server that are up. Not there when we could not read them.</summary>
    internal const string DevicesUp = "devices_up";

    /// <summary>He said yes to a port of a device. Without the device it is something else, whatever our sentence says now.</summary>
    private static readonly Counted ItsDevice = new(Devices, "the device it may belong to is not up any more")
    {
        OverWhenNoneIsIn = DevicesUp,
        Say = v =>
            v.Contains(Counted.Between)
                ? $"the devices {v} were up, and one of them may have had this port"
                : $"the device {v} was up, and it may have had this port",
    };

    /// <summary>
    /// The same name under another account is somebody else's program, and a port without a name can go from one to the
    /// other as well. With a number that the system picks, another account is another finding.
    /// </summary>
    private static readonly Counted ItsAccount = new(SocketUid, "another account opens it")
    {
        NotWith = Program.Fact,
        Several = true,
        Say = v =>
            string.Join(
                " and ",
                v.Split(Counted.Between).Select(a => a == "0" ? "root" : $"the account with the number {a}")
            ) + " opened it",
        Ahead = now => now.ContainsKey(NumberFrom) ? null : "another account opens it",
    };

    /// <summary>Whose choice the number of a port is: "system" when it is one that the system hands out.</summary>
    internal const string NumberFrom = "number_from";

    /// <summary>What a finding is about when its title has our words and numbers alone: there is one of each on a server.</summary>
    internal static readonly string[] TypesWithoutNames = ["system", "images", "volumes", "containers"];

    /// <summary>The findings about a port, whoever opens it: a program or Docker.</summary>
    internal static readonly string[] AboutPorts = ["R-REACH-01", "R-REACH-02", "R-REACH-03"];

    /// <summary>An app of the cluster opens it on the server. That finding is about the ports, and not about the network.</summary>
    internal static bool IsAHostPort(string rule, IReadOnlyDictionary<string, string> facts) =>
        rule == "R-REACH-04" && facts.GetValueOrDefault(Case) == "host_port";

    /// <summary>We found no program that holds the port, and take it for the kernel's. The value is the device of the kernel that does, "perhaps wg0", or "yes".</summary>
    internal const string ByKernel = "held_by_kernel";

    /// <summary>
    /// The number of the account that opened the port, or all ports of the finding. The kernel tells it to everybody, so
    /// also who does not see the program knows whether it can still be the one of before. Under IPv4 and IPv6 these can be
    /// two accounts, and then it is a list.
    /// </summary>
    internal const string SocketUid = "socket_uid";

    /// <summary>
    /// A program holds the port, and we could not read its name. Then "process" says so in its place, so that a yes for a
    /// program with a name does not count for this one.
    /// </summary>
    internal const string NameUnread = "name_not_read";

    /// <summary>We could look into every program, and none holds the port.</summary>
    internal const string NoProgram = "no_program";

    /// <summary>We saw no program on the port, and could not look into every one. Docker's own ports name their container.</summary>
    internal static bool IsProgramUnseen(string rule, IReadOnlyDictionary<string, string> facts) =>
        rule is "R-REACH-01" or "R-REACH-02"
        && facts.GetValueOrDefault(Program.Fact) == ""
        && !facts.ContainsKey(NoProgram);

    /// <summary>ss saw the port itself, so the kernel can tell who opened it. What Docker or the cluster publish is another matter.</summary>
    internal static bool HasAnAccount(string rule) => rule is "R-REACH-01" or "R-REACH-02";

    /// <summary>
    /// What an image is called, without its version: "postgres" of "docker.io/library/postgres:16@sha256:01". null when
    /// Docker names only an id, as it does when a newer image took the name.
    /// </summary>
    internal static string? NameOfImage(string image)
    {
        var name = image.Split('@')[0];
        var colon = name.LastIndexOf(':');
        name = colon > name.LastIndexOf('/') ? name[..colon] : name;
        foreach (var usual in new[] { "index.docker.io/", "docker.io/", "library/" })
        {
            name = name.StartsWith(usual, StringComparison.Ordinal) ? name[usual.Length..] : name;
        }

        return name == "" || name == "sha256" || name.Length >= 12 && name.All(char.IsAsciiHexDigitLower) ? null : name;
    }

    private static Counted Ended(string when) =>
        new("days_left", when)
        {
            Steps = [-1],
            Down = true,
            Say = v => v.StartsWith('-') ? "ended" : "days left: " + v,
        };

    /// <summary>"the updates reach 10, 50 or 200", and in the note "updates: 12".</summary>
    private static Counted Number(string fact, string what, string subject, int[] steps) =>
        new(fact, $"{subject} reach {Counted.Or(steps)}")
        {
            Steps = steps,
            Reaches = left => $"{subject} reach {left}",
            Say = v => $"{what}: {v}",
        };

    public static IReadOnlyList<Rule> All { get; } =
    [
        new(
            "R-REACH-01",
            Kind.TooMuchReachable,
            "bind_to_loopback",
            "yes",
            "Put the old address back in the program's settings and restart it.",
            You,
            "A program listens on a port that data stores and admin interfaces use, on an address that is not limited to this server or its private network. We cannot see whether a firewall or a login stops strangers.",
            CloseData,
            "Only programs on this server, or on the private network, can reach it.",
            Counting.On(Program, ItsAccount),
            o => OpenListeners(o, inList: true)
        )
        {
            ForSeveral =
                "If one should not be open to everybody, let its program listen on 127.0.0.1 or on the private network only.",
        },
        new(
            "R-REACH-02",
            Kind.TooMuchReachable,
            "bind_to_loopback",
            "yes",
            "Put the old address back in the program's settings and restart it.",
            You,
            "A program listens on an address that is not limited to this server or its private network. We cannot see whether a firewall or a login stops strangers.",
            CloseOther,
            "Only programs on this server, or on the private network, can reach it.",
            Counting.On(Program, ItsAccount, MorePorts, ItsDevice),
            o => OpenListeners(o, inList: false)
        )
        {
            ForSeveral =
                "If nobody outside needs one, let its program listen on 127.0.0.1 or on the private network only.",
        },
        new(
            "R-REACH-03",
            Kind.TooMuchReachable,
            "publish_on_loopback",
            "yes",
            "Publish the port on its old address again and recreate the container.",
            You,
            "Docker publishes this port on an address that is not limited to this server or its private network. Docker sets its own firewall rules, so a firewall on the server may not stop it.",
            "If it should not be open to everybody: publish the port on 127.0.0.1 if only this server needs it, or let the web server pass it on if it is a website.",
            "Only programs on this server can reach the container through this port.",
            Counting.On(
                new Counted("addresses", "it is published on another address too") { Addresses = true },
                new Counted("image_name", "its container runs another image")
            ) with
            {
                Worst = High,
            },
            PublishedPorts
        )
        {
            ForSeveral =
                "If one should not be open to everybody: publish it on 127.0.0.1 if only this server needs it, or let the web server pass it on if it is a website.",
        },
        new(
            "R-REACH-04",
            Kind.TooMuchReachable,
            null,
            "n/a",
            NothingToUndo,
            You,
            "It shares the server's own network, so the rules between apps in the cluster do not hold for it.",
            "If it does not need the server's own network, take that out of its setup. Monitoring and network tools often need it.",
            "",
            Counting.On(
                new Counted("host_network", "it starts or stops using the server's own network")
                {
                    Mildest = "no",
                    Say = v => v == "yes" ? "on the server's own network" : "not on the server's own network",
                    // Without a host port it is gone when it stops.
                    Ahead = now =>
                        now["host_network"] == "no" ? "it starts using the server's own network"
                        : now.GetValueOrDefault("host_ports") is null or None ? null
                        : "it stops using the server's own network",
                },
                new Counted("host_ports", "it opens another host port")
                {
                    Several = true,
                    Mildest = None,
                    Say = v => "host ports: " + v,
                },
                new Counted("host_addresses", "its host ports open on another address too") { Addresses = true }
            ),
            HostNetworkPods
        )
        {
            ForSeveral =
                "If one does not need the server's own network, take that out of its setup. Monitoring and network tools often need it.",
        },
        new(
            "R-REACH-05",
            Kind.TooMuchReachable,
            "add_default_deny_policy",
            "yes",
            "Delete the policy again.",
            Crew,
            "No network policy limits who can talk to the apps in this namespace, so every other app in the cluster can try.",
            "If not every app in the cluster should reach it, add a network policy that allows only what its apps need. What the policy forgets stops working.",
            "Only traffic the app needs gets through.",
            Counting.On(Number("workloads", "apps", "the apps in it", Many)),
            NamespacesWithoutPolicy
        )
        {
            ForSeveral =
                "If not every app in the cluster should reach them, add a network policy that allows only what their apps need. What the policy forgets stops working.",
        },
        new(
            "R-PRIV-01",
            Kind.TooMuchPrivilege,
            "drop_privilege",
            "yes",
            "Put the old setting back and recreate the container.",
            You,
            "Whoever takes over this container has a short way to the whole server.",
            "If the container can work without the privilege or the mount, take it away or give it a narrower one. If it needs it, answer \"intended\" and say why.",
            "A break-in into this container stays in this container.",
            Counting.On(
                new Counted("powers", "it may do something on the server that it could not do before")
                {
                    Several = true,
                }
            ),
            PowerfulContainers
        )
        {
            ForSeveral =
                "If a container can work without the privilege or the mount, take it away or give it a narrower one. If it needs it, answer \"intended\" and say why.",
        },
        new(
            AsRoot,
            Kind.TooMuchPrivilege,
            "run_as_non_root",
            "yes",
            "Put the old user back and recreate the container.",
            You,
            "The container is set to run as root. Some programs switch to another user by themselves: we only read the setup. If this one keeps root, a flaw in the app has more to work with.",
            "If the app can work without root, give the container a user of its own. Its files may need a new owner first.",
            "The app runs without root rights inside its container.",
            Counting.Nothing("Which name or number the setup gives root does not count."),
            RootContainers
        )
        {
            ForSeveral =
                "If an app can work without root, give its container a user of its own. Its files may need a new owner first.",
        },
        new(
            "R-PRIV-03",
            Kind.TooMuchPrivilege,
            "declare_non_root",
            "yes",
            "Take the setting out again.",
            Crew,
            "The setup does not say that this container must not run as root. It may already run as another user: we only read the setup.",
            "If the image can run as another user, set runAsNonRoot, so that the cluster refuses to start it as root. An image that needs root will not start with it.",
            "The cluster checks at every start that it does not run as root.",
            Counting.Nothing("No detail of this finding counts."),
            UndeclaredContainers
        )
        {
            ForSeveral =
                "If an image can run as another user, set runAsNonRoot, so that the cluster refuses to start it as root. Try it on one app first: an image that needs root will not start with it.",
        },
        new(
            "R-PRIV-04",
            Kind.TooMuchPrivilege,
            "remove_from_group",
            "yes",
            "Add the account to the group again.",
            You,
            "Members of this group can start a container that has the whole disk, so they are as powerful as root.",
            Joined(LeaveGroup, ThenSudo),
            "The account can no longer become root by way of a container.",
            Counting.Nothing("The group and the account are what the finding is. Another one is another finding."),
            GroupMembers
        ),
        new(
            "R-PRIV-05",
            Kind.TooMuchPrivilege,
            "set_worker_user",
            "yes",
            "Put the old user back and reload the web server.",
            You,
            "The part of the web server that talks to the internet has the rights of an admin.",
            "If that is not what you want, let it work as an account of its own that can do nothing else. That account must be able to read the files of the sites.",
            "A flaw in the web server no longer hands over the server.",
            Counting.On(
                new Counted("user", "it works as another account") { Say = v => "it works as " + v },
                new Counted("group", "its account is in another admin group") { Say = v => "in the group " + v }
            ),
            WebServerUser
        ),
        new(
            "R-PRIV-06",
            Kind.TooMuchPrivilege,
            "run_as_non_root",
            "yes",
            "Take the user out of the setup again and recreate the container.",
            You,
            "Neither the container nor its image sets a user, so the program inside starts as the container's root. Some programs switch to another user by themselves. A flaw in one that does not has more to work with.",
            "If its programs can work without root, set a user for each container that has none. The files may need a new owner first.",
            "The app runs without root rights inside its container.",
            Counting.On(Number("without", "containers without a user", "the containers without a user", Many)),
            ContainersWithoutUser
        )
        {
            ForSeveral =
                "If the programs in one can work without root, set a user for each of its containers that has none. The files may need a new owner first.",
        },
        new(
            "R-SECRET-01",
            Kind.SecretsInWrongPlace,
            "tighten_file_mode",
            "yes",
            "Give the file its old permissions back.",
            Crew,
            "By its name the file holds a secret, and more accounts than its owner can read it. We did not open it.",
            "If the others do not need to read it, let only its owner read it. A program that reads it as another account stops working then.",
            "Only the owner can read the file.",
            Counting.On(
                new Counted("readers", "other accounts than before can read it") { Say = v => "readable by " + v },
                new Counted("owner", "it has another owner") { Say = v => "owned by " + v }
            ) with
            {
                Worst = High,
            },
            OpenSecretFiles
        )
        {
            ForSeveral =
                "If the others do not need to read one, let only its owner read it. A program that reads it as another account stops working then.",
        },
        new(
            "R-EXP-01",
            Kind.SilentExpiry,
            "renew_certificate",
            "n/a",
            "A new certificate replaces the old one. There is nothing to take back.",
            You,
            "When the certificate ends, browsers and apps refuse to connect.",
            "If it is still needed, renew it, and look why that did not happen on its own.",
            "Visitors keep getting through.",
            Counting.On(Ended("it has ended")) with
            {
                Worst = Critical,
            },
            o => Certificates(o, clusterPort: false)
        )
        {
            ForSeveral = "If one is still needed, renew it, and look why that did not happen on its own.",
        },
        new(
            "R-EXP-02",
            Kind.SilentExpiry,
            "restart_k3s_in_quiet_hour",
            "no",
            "A restart cannot be taken back. Apps keep running, but the cluster does not answer for a moment.",
            You,
            "This is the door of a k3s cluster. k3s renews this certificate by itself, long before it ends. That has not happened. After it ends, nobody can manage the cluster.",
            "Look why k3s did not renew it. A restart makes it try again: do that in a quiet hour. Apps keep running, but the cluster does not answer for a moment.",
            "The cluster gets a new certificate.",
            Counting.On(Ended("it has ended")) with
            {
                Worst = Critical,
            },
            o => Certificates(o, clusterPort: true)
        ),
        new(
            "R-QUIET-01",
            Kind.QuietFailure,
            null,
            "n/a",
            NothingToUndo,
            You,
            "Flux is not done bringing changes from the deploy repository to the server here, or it was paused. Until it is, new versions may not arrive.",
            "If it was paused on purpose, remember to switch it on again. If not, look at the reason that Flux gives, and fix the cause in the deploy repository.",
            "",
            Counting.On(
                // Who knows that it is not ready is told nothing new by "too long". The other way round it is news: it failed.
                new Counted(
                    "state",
                    "it goes from paused to not ready or to taking too long, or back, or it took too long before and now it fails"
                )
                {
                    Flickers = NotReady,
                    Mildest = TooLong,
                    Apart = Paused,
                    Ahead = now =>
                        now["state"] switch
                        {
                            Paused => "it is no longer paused, and still not ready",
                            TooLong => "it fails, or it is paused",
                            _ => "it is paused",
                        },
                }
            ),
            FluxTrouble
        )
        {
            ForSeveral =
                "If one was paused on purpose, remember to switch it on again. If not, look at the reason that Flux gives, and fix the cause in the deploy repository.",
        },
        new(
            "R-QUIET-02",
            Kind.QuietFailure,
            null,
            "n/a",
            NothingToUndo,
            You,
            "The container keeps crashing, cannot get its image, or has restarted 10 times or more since it was made.",
            "If you do not know why, look at its last log lines. Low memory and a missing setting are the usual reasons.",
            "",
            Counting.On(
                // A container that keeps crashing runs for a moment in between, so "has restarted" may be the same trouble.
                new Counted(
                    "trouble",
                    "it starts to crash all the time, cannot get its image, or gets it and then restarts often"
                )
                {
                    Flickers = Crashing,
                    Mildest = Restarted,
                    Ahead = NextTrouble,
                },
                Number("restarts", "restarts", "its restarts", [100, 1000])
            ),
            RestartingContainers
        )
        {
            ForSeveral =
                "If you do not know why, look at the last log lines of each. Low memory and a missing setting are the usual reasons.",
        },
        new(
            "R-QUIET-03",
            Kind.QuietFailure,
            null,
            "n/a",
            NothingToUndo,
            You,
            "A service of the system ended with an error and stayed down.",
            "If you need it, look at what it logged last. If nobody needs it, switch it off.",
            "",
            Counting.Nothing("No detail of this finding counts."),
            FailedUnits
        )
        {
            ForSeveral = "If you need one, look at what it logged last. If nobody needs it, switch it off.",
        },
        new(
            "R-UPD-01",
            Kind.OutOfDate,
            "apply_security_updates",
            "partly",
            "The previous package version can be installed again. A change a package makes to its data cannot be taken back.",
            Crew,
            "Fixes for known holes are ready and not installed.",
            InstallThem,
            "The known holes in these packages are closed.",
            Counting.On(Number("security", "security updates", "the security updates", Waiting)),
            SecurityUpdates
        ),
        new(
            "R-UPD-02",
            Kind.OutOfDate,
            "apply_updates",
            "partly",
            "The previous package version can be installed again. A change a package makes to its data cannot be taken back.",
            Crew,
            "Many small updates at once are harder to check than a few.",
            "If you want to catch up, do it in a quiet hour: with so many at once, several services may restart on the way. Installed every week, it is only a few each time.",
            "The system is up to date, and the next update is a small one.",
            Counting.On(Number("other", "updates", "the updates", [100, 300])),
            OtherUpdates
        ),
        new(
            "R-UPD-03",
            Kind.OutOfDate,
            "reboot_in_quiet_hour",
            "no",
            "A restart cannot be taken back. Everything on the server is away for a few minutes.",
            You,
            "An installed update only works after a restart.",
            "If you want the update to take effect, restart the server in a quiet hour. Everything on it is away for a few minutes.",
            "The installed update takes effect.",
            Counting.Nothing("No detail of this finding counts."),
            Reboot
        ),
        new(
            "R-UPD-04",
            Kind.OutOfDate,
            "enable_unattended_upgrades",
            "yes",
            "Switch the automatic updates off again.",
            You,
            "Security updates do not install themselves here.",
            "If nobody installs them by hand, switch on the automatic security updates (the package unattended-upgrades). If they are on, look why they do not run.",
            "Security updates install themselves within a day or so.",
            Counting.On(
                new Counted("enabled", "they are switched off or on")
                {
                    Mildest = "yes",
                    Say = v => v == "yes" ? "switched on" : "switched off",
                    Ahead = now =>
                        now["enabled"] == "yes" ? "they are switched off" : "they are switched on and still do not run",
                }
            ),
            AutomaticUpdates
        ),
        new(
            "R-UPD-05",
            Kind.OutOfDate,
            null,
            "n/a",
            NothingToUndo,
            You,
            "These security fixes come from Ubuntu's extended support (ESM). A server gets them only when it is attached to Ubuntu Pro.",
            "If the server is attached to Ubuntu Pro, install what waits. If not, it is your choice whether to attach it.",
            "",
            Counting.On(Number("esm", "security updates", "the security updates", Waiting)),
            ExtendedUpdates
        ),
        Plugins.KnownHoles.HolesRule.Rule(),
        new(
            "R-BACK-01",
            Kind.NoWayBack,
            null,
            "n/a",
            NothingToUndo,
            You,
            "It keeps data, and we saw no scheduled job in its namespace with a name that sounds like a backup. There may be a backup somewhere we do not look.",
            "If there is a backup, it helps to know that it was once restored. If there is none and you need the data, add one first of all.",
            "",
            Counting.On(Number("count", "volumes with data", "its volumes", Many)),
            DataWithoutBackup
        ),
        new(
            "R-BACK-02",
            Kind.NoWayBack,
            "add_health_check",
            "yes",
            "Take the health check out again.",
            Crew,
            "Without a health check while it runs, the server sees an app that stops, but not one that hangs or answers with errors. With no check at all, an update does not see it either.",
            "If you want to notice when a container hangs, add a small check that asks the app in it whether it works.",
            "A broken app is noticed, and an update that breaks it can be taken back.",
            Counting.On(
                Number(
                    "without",
                    "containers without a health check while they run",
                    "the containers without a health check while they run",
                    Many
                )
            ),
            NoHealthCheck
        ),
        new(
            "R-HOUSE-01",
            Kind.Housekeeping,
            null,
            "n/a",
            NothingToUndo,
            You,
            "When a disk is full, databases stop writing and apps fail in odd ways.",
            "If it goes on filling up, look what grew, and make room or get a larger disk.",
            "",
            Counting.On(
                new Counted("used_percent", "it is 91, 95 or 100 % full")
                {
                    Steps = [91, 95, 100],
                    Reaches = left => $"it is {left} % full",
                    Say = v => v + " % full",
                }
            ) with
            {
                Worst = High,
            },
            FullDisks
        )
        {
            ForSeveral = "If one goes on filling up, look what grew, and make room or get a larger disk.",
        },
        new(
            "R-HOUSE-02",
            Kind.Housekeeping,
            "clear_unused_images",
            "no",
            "Images that were removed have to be downloaded or built again.",
            Crew,
            "Images and build leftovers that no container uses take up space.",
            "If you do not need them, remove the images that no container uses, and the build cache. What you still want has to be downloaded or built again.",
            "The space is free again.",
            Counting.On(
                new Counted("total_gb", "it takes up 20, 50 or 100 GB")
                {
                    Steps = [20, 50, 100],
                    Reaches = left => $"it takes up {left} GB",
                    Say = v => v + " GB",
                }
            ),
            UnusedImages
        ),
        new(
            "R-HOUSE-03",
            Kind.Housekeeping,
            null,
            "n/a",
            NothingToUndo,
            You,
            "Nothing uses them any more, but they may hold data that somebody wants.",
            "If you want the space back, look at what is in there before you remove anything.",
            "",
            Counting.On(
                Number("volumes", "volumes", "the volumes", Many),
                Number("count", "stopped containers", "the stopped containers", Many)
            ),
            Leftovers
        ),
        new(
            "R-BLIND-01",
            Kind.CouldNotSee,
            "grant_read_access",
            "yes",
            "Take the access away again.",
            You,
            "We could not look at this, so we cannot say that it is fine.",
            "If you want it checked too, let us see it.",
            "The next check-up covers this too.",
            Counting.Nothing(
                "Why we could not look changes from visit to visit, and it stays a place we could not see."
            ),
            BlindProbes
        ),
    ];

    /// <summary>The fact that picks another sentence of the same rule: "rule.R-X-01.host_port" instead of "rule.R-X-01".</summary>
    internal const string Case = "case";

    /// <summary>The fact of a finding that is worse because the map shows a way in from anywhere to the container. A note about several names those that have it.</summary>
    internal const string OpenPort = "open_port";

    /// <summary>Picks another sentence like Case does, and is no change for an answer: whether we know it depends on what we could see.</summary>
    internal const string Words = "words";

    // ---- what to do, where it depends on more than the rule ----

    private const int MaxNamesInTitle = 80;

    private const string LeaveGroup = "If this account should not be as powerful as root, take it out of the group.",
        LeaveMainGroup =
            "This group is the main group of the account. If the account should not be as powerful as root, give it another main group, and see that it is no longer in this one.",
        ThenSudo = "What it does with Docker or LXD then needs sudo.";

    private const string CloseData =
            "If it should not be open to everybody, let the program listen on 127.0.0.1 or on the private network only.",
        CloseOther = "If nobody outside needs it, let the program listen on 127.0.0.1 or on the private network only.",
        // Of SSH. On 127.0.0.1 it would shut out whoever does as we say, and nobody could take that back from outside.
        IfYouSignIn =
            "If this is how you sign in, leave it open, or let a firewall let in only the addresses you sign in from. If it is not, find out who started it.",
        IfByDocker = "If Docker published this port, publish it on 127.0.0.1 instead.",
        CloseHostPort =
            "If nobody outside needs the port, take it out of the setup of the app, or limit it to 127.0.0.1.",
        // Every one that names a firewall gets AllowFirst before it, by Careful.
        AtTheFirewall =
            "If not everybody should reach it, let a firewall allow only you, and let that be one at your provider. One on the server itself can cut the cluster off: its apps use this port too, through the server's own address. If the cluster has more servers, they need it too.",
        // The apps of the cluster do not use this one, so a firewall on the server cuts nothing off.
        BetweenServers =
            "Only other servers of the cluster use this port. If there are none, let a firewall close it. If there are some, let it allow only them.",
        // They name the port, because in a line about several it is true of that one only.
        ForLoadBalancer =
            "Only a load balancer in front of the cluster asks on port 10256 whether this server can take visitors. If there is none, let a firewall close that port. If there is one, let it allow only that one.",
        IfOfLoadBalancer =
            "On port 10256 a load balancer in front of a cluster usually asks whether a server can take visitors. If one does so here, let a firewall allow only that one.",
        // The same for Docker Swarm. A server that is a swarm alone has no others.
        BetweenServersOfSwarm =
            "Only other servers of the swarm use this port. If there are none, let a firewall close it. If there are some, let it allow only them.",
        // Of a number that has such a job, for who does not know the program.
        IfOfServers =
            "The servers of a cluster usually talk to each other on this port. If they do so here, let a firewall allow only them.",
        IfOfSwarm = "If Docker Swarm holds it, only the other servers of its swarm need it.",
        // Everybody gets the warning: who does not see the cluster, the containers or the VPN cuts them off as well.
        CloseInFirewall =
            "If nobody outside needs it, close it in a firewall at your provider. One on the server itself can also cut off what runs on it: a cluster, containers or a VPN.",
        // Of a number that a cluster usually has, for who does not see whether there is one.
        IfOfCluster =
            "If not everybody should reach it, let a firewall allow only you, and let that be one at your provider. If a cluster runs on this server, a firewall on the server itself can cut it off: its apps use this port too, through the server's own address. If the cluster has more servers, they need it too.",
        // Whoever makes a first rule for one port would else close all the others with it.
        AllowFirst = "Many firewalls close everything that no rule allows, so allow SSH and your websites first.",
        // Of a program that we do not know, on a port with a job. It stands behind what that job is.
        // Not for a port of the network itself: a client of DHCP on 127.0.0.1 gets no address, and the server is gone.
        ElseMoveIt =
            "If this is not what you want, let the program listen on 127.0.0.1 or on the private network only.",
        TakeOutOfService =
            "Docker Swarm cannot publish a port on 127.0.0.1 alone. If nobody outside needs this one, take it out of the service: other services in the same Docker network reach it without that.",
        IfByService =
            "If a service of Docker Swarm did, take it out of the service if nobody outside needs it: a swarm cannot publish on 127.0.0.1 alone.",
        // Of a port whose holder we could not see. Root in a container sees no more, so it says where.
        LookAsRoot =
            "To see what holds it, run the check-up as root on the server itself, without --data: each account keeps its own records.",
        // Of a TCP port whose holder we could not see. It is mostly a program's.
        IfAProgram =
            "If a program holds it that nobody outside needs, and it is not how you sign in, let it listen on 127.0.0.1 or on the private network only.",
        RenewOther = "If it does not renew itself, renew it. For that, find out which program answers there.";

    private static readonly Dictionary<string, string> Several = new()
    {
        [LeaveGroup] = "If one of these accounts should not be as powerful as root, take it out of the group.",
        [LeaveMainGroup] =
            "If this group is the main group of an account that should not be as powerful as root, give it another main group, and see that it is no longer in this one.",
        [IfYouSignIn] =
            "If one of these ports is how you sign in, leave that one open, or let a firewall let in only the addresses you sign in from. If sshd or systemd holds one and you do not sign in there, find out who started it.",
        [IfByDocker] = "If Docker published one of these ports, publish that one on 127.0.0.1 instead.",
        [CloseHostPort] =
            "If nobody outside needs one of the ports, take it out of the setup of the app, or limit it to 127.0.0.1.",
        [AtTheFirewall] =
            "If not everybody should reach them, let a firewall allow only you, and let that be one at your provider. One on the server itself can cut the cluster off: its apps use these ports too, through the server's own address. If the cluster has more servers, they need them too.",
        // Beside a port that the apps use too, this is not about all of them.
        [BetweenServers] =
            "Ports on which the servers of the cluster talk to each other are for those servers only. If there are no others, let a firewall close these ports. If there are some, let it allow only those servers.",
        [BetweenServersOfSwarm] =
            "Only other servers of the swarm use these ports. If there are none, let a firewall close them. If there are some, let it allow only those servers.",
        [IfOfServers] =
            "The servers of a cluster usually talk to each other on one of these ports or more. If they do so here, let a firewall allow only them there.",
        [IfOfSwarm] = "If Docker Swarm holds one, only the other servers of its swarm need that one.",
        [CloseInFirewall] =
            "If nobody outside needs one of these ports, close it in a firewall at your provider. One on the server itself can also cut off what runs on it: a cluster, containers or a VPN.",
        [IfOfCluster] =
            "If not everybody should reach them, let a firewall allow only you, and let that be one at your provider. If a cluster runs on this server, a firewall on the server itself can cut it off: its apps use the cluster's ports too, through the server's own address. If the cluster has more servers, they need them too.",
        [ElseMoveIt] =
            "If one is not what you want, let its program listen on 127.0.0.1 or on the private network only.",
        [TakeOutOfService] =
            "Docker Swarm cannot publish a port on 127.0.0.1 alone. If nobody outside needs one of a service, take it out of the service: other services in the same Docker network reach it without that.",
        [IfByService] =
            "If a service of Docker Swarm published one, take it out of the service if nobody outside needs it: a swarm cannot publish on 127.0.0.1 alone.",
        [LookAsRoot] =
            "To see what holds them, run the check-up as root on the server itself, without --data: each account keeps its own records.",
        [IfAProgram] =
            "If a program holds one that nobody outside needs, and that one is not how you sign in, let it listen on 127.0.0.1 or on the private network only.",
        [RenewOther] = "If one does not renew itself, renew it. For that, find out which program answers there.",
    };

    /// <summary>What can stand beside another one in the advice for one port.</summary>
    private static readonly string[] Parts =
    [
        IfYouSignIn,
        CloseData,
        CloseOther,
        LookAsRoot,
        IfAProgram,
        IfOfCluster,
        IfOfServers,
        IfOfLoadBalancer,
        IfOfSwarm,
        CloseInFirewall,
        ElseMoveIt,
        TakeOutOfService,
        AllowFirst,
        IfByDocker,
        IfByService,
        LeaveGroup,
        LeaveMainGroup,
        ThenSudo,
    ];

    /// <summary>Whatever does one of these jobs must not be told to listen on this server only.</summary>
    private static readonly string[] OfNoProgramToMove = [IfOfCluster, IfOfServers, IfOfLoadBalancer, IfOfSwarm];

    private static string Joined(params IEnumerable<string?> parts) => string.Join(" ", parts.OfType<string>());

    /// <summary>The parts of an advice. What stands before the first one that we know, or alone, is one too.</summary>
    private static IEnumerable<string> PartsOf(string remedy)
    {
        while (remedy != "")
        {
            var next = Parts
                .Select(p => (Text: p, At: remedy.IndexOf(p, StringComparison.Ordinal)))
                .Where(p => p.At >= 0)
                .OrderBy(p => p.At)
                .FirstOrDefault();
            if (next.Text is null)
            {
                yield return remedy;
                yield break;
            }

            if (next.At > 0)
            {
                yield return remedy[..next.At].TrimEnd();
            }

            yield return next.Text;
            remedy = remedy[(next.At + next.Text.Length)..].TrimStart();
        }
    }

    /// <summary>
    /// The one place that warns of a firewall. A first rule for one port closes all the others in many of them, SSH too.
    /// So it says what to allow first, and says it before the first part that names one: whoever acts while he reads has
    /// it done by then. The way in goes before what else can be moved. What Docker published goes last: with several ports it
    /// may be about some of them only.
    /// </summary>
    private static List<string> InOrder(IEnumerable<string> parts)
    {
        var all = parts
            .Where(p => p != AllowFirst)
            .Distinct()
            .OrderBy(p =>
                p switch
                {
                    IfYouSignIn => 0,
                    IfByDocker or IfByService => 2,
                    _ => 1,
                }
            )
            .ToList();
        var first = all.FindIndex(p => p.Contains("firewall", StringComparison.Ordinal));
        if (first >= 0)
        {
            all.Insert(first, AllowFirst);
        }

        return all;
    }

    /// <summary>What every record says of what to do, whichever rule it is from.</summary>
    internal static string Careful(string remedy) => Joined(InOrder(PartsOf(remedy)));

    /// <summary>What to do about the things of one line, each sentence once.</summary>
    internal static IReadOnlyList<string> Advices(IReadOnlyList<string?> remedies)
    {
        var parts = InOrder(remedies.OfType<string>().Distinct().SelectMany(PartsOf));
        return
        [
            .. parts
                // What a cluster needs is said with more care, and holds for the other ports of the line too. And a part of a
                // cluster that listens on this server only is one that its apps or its other servers do not get to.
                .Where(p => p != CloseInFirewall || !parts.Contains(IfOfCluster))
                // The same move, once. The one for the other ports says it already.
                .Where(p => p != ElseMoveIt || !parts.Contains(CloseOther))
                .Where(p => p != IfAProgram || !parts.Any(OfNoProgramToMove.Contains))
                .Select(p =>
                    remedies.Count == 1
                        ? p
                        : Several.GetValueOrDefault(p) ?? All.FirstOrDefault(r => r.Remedy == p)?.ForSeveral ?? p
                )
                .Distinct(),
        ];
    }

    // ---- helpers ----

    internal static bool IsJob(Workload w) => JobKinds.Contains(w.Kind);

    internal static bool SoundsLikeBackup(KCronJob j) =>
        BackupWords.Any(b => j.Name.Contains(b, StringComparison.OrdinalIgnoreCase));

    internal static (Observation From, T Data)? Get<T>(IReadOnlyList<Observation> all)
        where T : ProbeData
    {
        foreach (var o in all)
        {
            if (o.Data is T data)
            {
                return (o, data);
            }
        }

        return null;
    }

    private static string Text(int n) => n.ToString();

    private static string Size(long bytes) => $"{bytes / 1_000_000_000.0:0.0} GB";

    private static string Count(int n, string one, string many) => $"{n} {(n == 1 ? one : many)}";

    internal static bool Runs(Container c) => c.State is not ("exited" or "dead" or "created");

    internal static IEnumerable<(PortBinding Port, Container Container)> OpenPublished(
        IReadOnlyList<Observation> all
    ) =>
        Get<DockerState>(all) is var (_, docker)
            ? docker
                .Containers.Where(Runs)
                .SelectMany(c =>
                    c.Published.Where(p => Zones.Of(p.HostIp, "").Zone == Zone.Anywhere).Select(p => (p, c))
                )
            : [];

    // ---- too much reachable ----

    private static Func<Listener, bool> WhatDockerPublishes(IReadOnlyList<Observation> all)
    {
        var byDocker = OpenPublished(all).ToLookup(p => (p.Port.Proto, p.Port.HostPort), p => p.Port.HostIp);
        // On another address the same number can be somebody else's, and under the other family too. An older Docker names
        // 0.0.0.0 and listens on both. Then the line is root's, and has the name of Docker's helper or none that we see.
        return l =>
            byDocker[(l.Proto, l.Port)]
                .Any(ip =>
                    l.IsDockersHelper
                    || l.CanBeRoots && Zones.IsEverywhere(ip) && l.Process is "" or Dockerd
                    || Zones.IsEverywhere(ip) && IsOfItsFamily(ip, l.Addr)
                    || Zones.Place(ip) is { } place && place.Equals(Zones.Place(l.Addr))
                );
        // "*" is one socket for both.
        static bool IsOfItsFamily(string everywhere, string address) =>
            everywhere is "" or "*"
            || (address == "*" ? everywhere == "::" : Zones.IsIPv4(everywhere) == Zones.IsIPv4(address));
    }

    /// <summary>The ports of which one is that of a device of the kernel, and nothing tells which.</summary>
    internal static (PortList Ports, string Devices, bool AreSeveral)? SomeOfDevices(IReadOnlyList<Observation> all) =>
        Get<Listeners>(all) is var (_, listeners) ? new KernelPorts(listeners, WhatDockerPublishes(all)).SomeOf : null;

    private static IEnumerable<Hit> OpenListeners(IReadOnlyList<Observation> all, bool inList)
    {
        if (Get<Listeners>(all) is not var (seen, listeners))
        {
            yield break;
        }
        // What Docker publishes is said by R-REACH-03, which knows the container.
        var isDockers = WhatDockerPublishes(all);
        var kernelPorts = new KernelPorts(listeners, isDockers);
        // Then a port without a name may be one of Docker's, and no program's settings would close it.
        var mayBeDockers = all.Any(o =>
            o.Probe == "docker" && Checker.CouldNotSee(o) || o.Data is DockerState { HiddenApps.Count: > 0 }
        );
        var seesAllContainers = !mayBeDockers && Get<DockerState>(all) is not null;
        // Of an interface whose addresses nobody told us we do not know who gets there. That is no reason to say nothing.
        bool IsOpen(Listener l) =>
            Zones.Of(l.Addr, l.Iface, listeners.AddressesOf(l.Iface))
                is { Zone: Zone.Anywhere }
                    or { RestsOn: RestsOn.InterfaceNotRead };
        var open = listeners.Items.Where(l =>
            IsOpen(l)
            && !MeantToBeOpen.Contains(l.Port)
            && DataAndAdminPorts.Contains(l.Port) == inList
            && !isDockers(l)
        );
        var seesCluster = Get<KubeState>(all) is not null;
        // A swarm holds these ports as long as it is one. Who sees no names cannot tell whether that is Docker.
        var maySwarmBeHere = kernelPorts.HasSwarm;
        // A program that listens for both families has two lines and is one finding.
        var byNumber = open.GroupBy(l => (l.Proto, l.Port, Address: Zones.InAnId(l.Addr)))
            .Select(group =>
            {
                // Under IPv4 and IPv6 it is mostly the same program. If not, both are named, in an order that stays.
                var programs = group
                    .Select(l => l.Process)
                    .Where(p => p != "")
                    .Distinct()
                    .Order(StringComparer.Ordinal)
                    .ToList();
                var isPicked = Picked.Is(group.Key.Proto, group.Key.Port, listeners.HandedOut);
                var holder =
                    // Two programs whose names we cannot read are not one. So each goes by its number.
                    !isPicked || programs.Count > 1 || programs.Contains(Listener.Unread)
                        ? null
                    : programs is [var program] ? Picked.HolderOf(program)
                    : kernelPorts.Of(group.Key.Proto, group.Key.Port)?.Perhaps is { } device ? Picked.KernelFor(device)
                    : null;
                // Of the kernel's we go by the device, whoever set it up.
                var account = programs.Count > 0 && AccountOf(group) is { } its && !HasSeveral(its) ? its : null;
                return (group.Key, Lines: group.ToList(), Programs: programs, Holder: holder, Account: account);
            });
        foreach (
            var same in byNumber.GroupBy(g =>
                g.Holder is { } holder
                    ? Picked.Subject(g.Key.Proto, g.Key.Address, holder, g.Account)
                    : $"{g.Key.Proto}/{g.Key.Address}/{g.Key.Port}"
            )
        )
        {
            var ((proto, port, address), _, programs, holder, _) = same.First();
            var isPicked = holder is not null;
            var group = same.SelectMany(g => g.Lines).ToList();
            var ports = new PortList([.. same.Select(g => g.Key.Port).Order().Select(Text)], IsCut: false);
            var bound =
                Zones.IsEverywhere(address) && group.All(l => l.Iface != "")
                    ? group.Select(l => l.Iface).Distinct().Order(StringComparer.Ordinal).ToList()
                    : [];
            var job =
                AlsoUsedFor.GetValueOrDefault((proto, port)) is { } other
                && programs.Count > 0
                && programs.All(other.Programs.Contains)
                    ? other
                    : Jobs.GetValueOrDefault((proto, port));
            var isUnread = programs.Contains(Listener.Unread);
            var need = job is { Who: Needs.TheNetwork } ? job : null;
            // The name of the program is enough. Without one there is only the kubeconfig, and the cluster in it may be on another machine.
            var named = programs.Count > 0;
            // We could look into every program and found none, and it was not root who opened the port. So a program hides,
            // or did, and the number says nothing for a cluster or the kernel.
            var openedBy = !named && listeners.SeesEveryProgram ? OpenedBy(group) : null;
            var clusterHas =
                need is null && job is not null ? job
                : !named && kernelPorts.IsOfSwarm(proto, port) ? DockerSwarm
                : null;
            var ofCluster =
                clusterHas is not null
                && (
                    named
                        ? programs.All(clusterHas.Programs.Contains)
                        : seesCluster && clusterHas.Who == Needs.TheCluster && openedBy is null
                )
                    ? clusterHas
                    : null;
            var kernel = !named && ofCluster is null ? kernelPorts.Of(proto, port) : null;
            // The number alone does not make it that plumbing. Where root finds no program and no device, it is none.
            var isPlumbing =
                need is not null
                && (named ? programs.All(need.Programs.Contains) : kernel is not null || !listeners.SeesEveryProgram);
            var clustersNumber = !named ? clusterHas : null;
            // Nobody comes in there. It is written down all the same, because we know the program by its name alone.
            var tunnel = group.All(l => Tunnels.IsOwnWayOut(l.Proto, l.Port, l.Process, listeners.HandedOut))
                ? Tunnels.Of([Tunnels.OfProgram(programs[0])!]).Single().Name
                : null;
            // Beside another program the port is not called the cluster's, but the cluster's part of it still cannot move.
            var heldByCluster =
                ofCluster is not null
                || kernel is { IsOfCluster: true } or { IsOfSwarm: true }
                || clusterHas is not null && programs.Any(clusterHas.Programs.Contains);
            var usually = need?.Name ?? clustersNumber?.Usually;
            // Docker stands for the ports that the services of a swarm publish, by itself or by its helper. That one has the
            // ports of containers too, and those we know when Docker told us of all of them.
            var isOfService =
                maySwarmBeHere
                && !heldByCluster
                && (
                    programs is [Dockerd] && !DockersOwnApi.Contains(port)
                    || programs is [DockersHelper] && seesAllContainers
                );
            // Beside another program too: whoever moves the port moves it for both. After a restart systemd holds the port of
            // SSH alone, until somebody signs in. On a port with a usual job of its own it waits for that one.
            var isWayIn =
                proto == "tcp"
                && (programs.Contains(Sshd) || programs is [Systemd] && job is null && need is null && !inList);
            // Neither a program nor the kernel. We know only that the port is open.
            var isUnseen = !named && kernel is null && !listeners.SeesEveryProgram;
            // The same, and we could look into every program. Then one hides, or the kernel has a port that we would not expect.
            var isNobodys = !named && kernel is null && listeners.SeesEveryProgram;
            var what = Picked.Name(ports, usually is null ? proto : $"{proto}, usually {usually}");
            var where =
                bound.Count == 0
                    ? Where([address])
                    : $"every address of the {(bound.Count == 1 ? "interface" : "interfaces")} {string.Join(", ", bound.Select(Marks.Of))}";
            // The names as they are: another visit looks for them again. Those of a finding with several ports are the same.
            IEnumerable<(string, string)> DeviceFacts(int of)
            {
                if (kernelPorts.NamedFor(proto, of) is { Count: > 0 } devices)
                {
                    yield return (Devices, string.Join(Counted.Between, devices));
                }

                if (listeners.Devices is { } up)
                {
                    yield return (DevicesUp, string.Join(Counted.Between, up.Select(d => d.Name)));
                }
            }

            string Named()
            {
                var names = programs.OrderBy(p => p == Listener.Unread).Select(Marks.Program).ToList();
                if (isUnread)
                {
                    var all = string.Join(" and ", names);
                    var by = OpenedBy(group) is { } opened ? $" {opened}." : "";
                    return $"{(names.Count > 1 ? all : char.ToUpperInvariant(all[0]) + all[1..])} {(names.Count > 1 ? "listen" : "listens")} on {what} on {where}.{by} Programs rarely have such a name, so find out what it is";
                }

                return ofCluster is not null
                    ? $"{char.ToUpperInvariant(ofCluster.Name[0])}{ofCluster.Name[1..]} ({string.Join(", ", names)}) listens on {what} on {where}"
                    : $"{string.Join(" and ", names)} {(names.Count > 1 ? "listen" : "listens")} on {what} on {where}";
            }

            // That it is the kernel's is what we conclude. No port tells us its device, and a program can hide.
            string Nameless() =>
                kernel switch
                {
                    { Who: { } part } => $"{part} probably holds {what} on {where}",
                    { Perhaps: not null } when kernelPorts.CouldBe(proto, port) is { } device =>
                        $"We found no program that holds {what} on {where}, so it is probably the kernel's, perhaps for its {device}",
                    not null => $"We found no program that holds {what} on {where}, so it is probably the kernel's",
                    null when isNobodys =>
                        $"We found no program that holds {what} on {where}. A program that hides from us looks the same{(openedBy is null ? "" : $". {openedBy}")}",
                    null => $"We cannot see what holds {what} on {where}"
                        + (
                            ofCluster is not null ? ""
                            : kernelPorts.Usually(proto, port) is { } usual
                                ? $". On a server with the {usual.Device}, that is usually {usual.What}"
                            : kernelPorts.CouldBe(proto, port) is { } its ? $". Perhaps it is the kernel, for its {its}"
                            : ""
                        ),
                };
            yield return new Hit(
                same.Key,
                "listener",
                (usually, ofCluster) switch
                {
                    (not null, _) => $"port {port} ({proto}, usually {usually})",
                    (_, not null) => $"port {port} ({proto}, {ofCluster.Name})",
                    _ when kernel is { IsOfCluster: true } => $"port {port} ({proto}, {KernelPorts.OfCluster})",
                    _ when isUnseen && kernelPorts.Usually(proto, port) is { IsOfCluster: true } =>
                        $"port {port} ({proto}, usually {KernelPorts.OfCluster})",
                    _ => Picked.Name(ports, proto),
                },
                null,
                (named ? Named() : Nameless())
                    + (
                        !isUnread && openedBy is null && AccountOf(group) is { } accounts && HasSeveral(accounts)
                            ? $". {OpenedBy(group)}"
                            : ""
                    )
                    + (
                        isPlumbing ? $". If you use {need!.Name}, leave it as it is"
                        : tunnel is not null ? $". If you use {tunnel}, this is its own connection out"
                        : !isPicked ? ""
                        : ports.Numbers.Count == 1
                            ? ". The number is one of those that the system hands out, so it can change"
                        : ". The numbers are among those that the system hands out, so they can change"
                    ),
                isPlumbing || tunnel is not null ? Low
                    : inList ? High
                    : Medium,
                [seen],
                [
                    ("proto", proto),
                    (PortList.Fact, string.Join(Counted.Between, ports.Numbers)),
                    (
                        "addresses",
                        string.Join(", ", isPicked ? group.Select(l => l.Addr).Distinct() : group.Select(l => l.Addr))
                    ),
                    ("process", string.Join(Counted.Between, programs)),
                    .. isUnread ? new[] { (NameUnread, "yes"), (Words, "unread") } : [],
                    .. kernel is null
                        ? []
                        : new[]
                        {
                            (ByKernel, kernel.Fact),
                            (
                                Words,
                                kernel.IsOfCluster ? "cluster"
                                : kernel.IsOfSwarm ? "swarm"
                                : "kernel"
                            ),
                        },
                    .. ofCluster is not null
                        ? new[]
                        {
                            (
                                Words,
                                ofCluster.Who == Needs.TheSwarm ? "swarm"
                                : named ? "cluster"
                                : "cluster_port"
                            ),
                        }
                    : isUnseen ? [(Words, "unseen")]
                    : isNobodys ? [(Words, openedBy is null ? "none" : "opened")]
                    : [],
                    .. !named && listeners.SeesEveryProgram ? new[] { (NoProgram, "yes") } : [],
                    .. AccountOf(group) is { } account ? new[] { (SocketUid, account) } : [],
                    .. isPicked ? new[] { (NumberFrom, "system") } : [],
                    .. !named && proto == "udp" ? DeviceFacts(port) : [],
                ]
            )
            {
                // Without a program there is none whose address we could change, whoever opened the port. A name that we cannot
                // read is still a program, and its number does not make it harmless. The way in stays open whoever else is
                // there: nobody could take it back from outside.
                NothingToDo =
                    heldByCluster
                    || isWayIn
                    || !isUnread && (need is not null || tunnel is not null || isOfService || !named),
                Means =
                    tunnel is not null
                        ? $"{tunnel} only calls out, and holds a port like this one for that. We know the program by its name alone, and another one can have the same name."
                    : isUnread
                        ? "A program holds this port, and we cannot read its name. It is empty, or it holds signs that make it look like something else in the list of ports. A program can choose its name itself. The port is open on an address that is not limited to this server or its private network. We cannot see whether a firewall or a login stops strangers."
                    : ofCluster is null
                        ? kernel switch
                        {
                            null when isUnseen =>
                                "We cannot see what holds this port. It can be a program, or the kernel itself. The port is open on an address that is not limited to this server or its private network. We cannot see whether a firewall or a login stops strangers.",
                            null when openedBy is not null =>
                                "We found no program that holds this port, and it was not root who opened it. So it is probably not the kernel's. A program can hide from us, and from ss too. The port is open on an address that is not limited to this server or its private network. We cannot see whether a firewall or a login stops strangers.",
                            null when isNobodys =>
                                "We found no program that holds this port. A program can hide from us, and from ss too. The port is open on an address that is not limited to this server or its private network. We cannot see whether a firewall or a login stops strangers.",
                            null => null,
                            { IsOfSwarm: true } =>
                                "Docker Swarm uses this port for the network between the servers of a swarm, and dockerd holds the other ports of one here. We found no program that holds this one: the kernel does that for Docker. The port is open on an address that is not limited to this server or its private network. We cannot see the firewall, so we cannot tell who can reach it.",
                            { IsOfCluster: true } =>
                                "A cluster uses this port for the network between its servers, and this server has a device for that. The port is open on an address that is not limited to this server or its private network. We cannot see the firewall, so we cannot tell who can reach it.",
                            { Who: null } =>
                                "We found no program that holds this port, so we take it for the kernel's. A program can hide from us, and from ss too. The port is open on an address that is not limited to this server or its private network. We cannot see whether a firewall stops strangers.",
                            _ =>
                                "The kernel of this server has a part that usually uses this port, and we found no program that holds it. The port is open on an address that is not limited to this server or its private network. We cannot see whether a firewall stops strangers.",
                        }
                    : !named
                        ? $"This port is one that clusters usually use, and the kubeconfig you gave us names a cluster, which may be on this server or on another. {(listeners.SeesEveryProgram ? "We found no program that holds it" : "We cannot see what holds it")}. We cannot see the firewall either, so we cannot tell who can reach it."
                    : ofCluster.Who == Needs.TheSwarm ? SwarmsPort
                    : ClustersPort,
                Remedy =
                    isPlumbing ? LeaveIt(need!, port)
                    : tunnel is not null ? $"If you do not use {tunnel}, find out what this program is."
                    : kernel is { IsOfCluster: true } ? BetweenServers
                    : kernel is { IsOfSwarm: true } ? BetweenServersOfSwarm
                    : heldByCluster ? OfItsHolder(clusterHas!)
                    : isOfService ? TakeOutOfService
                    // A port of the kernel is never one of Docker's, and root has found Docker's own program.
                    : kernel is not null || isNobodys
                        ? Joined(
                            job is null || need is not null && openedBy is not null ? null : OfItsJob(job, port),
                            job is { Who: Needs.TheCluster } ? null : CloseInFirewall
                        )
                    : isUnseen
                        ? clusterHas is not null
                                ? Joined(
                                    LookAsRoot,
                                    OfItsJob(clusterHas, port),
                                    clusterHas.Who == Needs.TheCluster ? null : CloseInFirewall
                                )
                            : Joined(
                                LookAsRoot,
                                proto == "tcp" ? IfAProgram : null,
                                CloseInFirewall,
                                mayBeDockers ? IfByDocker : null,
                                mayBeDockers && maySwarmBeHere ? IfByService : null
                            )
                    : Joined(
                        isWayIn ? IfYouSignIn
                            : need is not null ? Joined(LeaveIt(need, port), IfNotOfTheNetwork(need, port))
                            : job is not null ? Joined(OfItsJob(job, port), ElseMoveIt)
                            : inList ? CloseData
                            : CloseOther,
                        programs.Contains(DockersHelper) || programs.Contains(Dockerd) ? IfByDocker : null,
                        programs.Contains(DockersHelper) && maySwarmBeHere ? IfByService : null
                    ),
            };
        }
    }

    /// <summary>The accounts that opened these, each once and in one order. null: one of them we could not read.</summary>
    private static string? AccountOf(IEnumerable<Listener> lines) =>
        OpenersOf(lines) is var all && all.All(o => o.Uid is not null)
            ? string.Join(Counted.Between, all.Select(o => o.Uid))
            : null;

    private static List<Opener> OpenersOf(IEnumerable<Listener> lines) =>
        [.. lines.SelectMany(l => l.Openers).DistinctBy(o => o.Uid).OrderBy(o => o.Uid)];

    private static bool HasSeveral(string accounts) => accounts.Contains(Counted.Between);

    /// <summary>Who opened these, in a sentence. null: it is root alone, or we do not know it.</summary>
    private static string? OpenedBy(IReadOnlyList<Listener> lines)
    {
        if (AccountOf(lines) is not { } accounts || accounts == "0")
        {
            return null;
        }

        var all = OpenersOf(lines);
        if (all is [var one])
        {
            return $"The account {(one.Account is { } its ? Marks.Of(its) : $"with the number {accounts}")} opened it";
        }

        var names = all.Select(o =>
            o.Uid == 0 ? "root"
            : o.Account is { } name ? Marks.Of(name)
            : $"number {o.Uid}"
        );
        return $"{(all.Count == 2 ? "Two" : Text(all.Count))} accounts opened it: {string.Join(" and ", names)}";
    }

    /// <summary>We know the program by its name alone, and there are more that do this job than we know.</summary>
    private static string IfNotOfTheNetwork(PortJob need, int port) =>
        $"If you do not use {need.Name}, find out what the program on port {port} is.";

    private static string LeaveIt(PortJob need, int port) => $"If you use {need.Name}, leave port {port} as it is.";

    /// <summary>For the program that we know to be the one with this job.</summary>
    private static string OfItsHolder(PortJob job) =>
        job.Who switch
        {
            Needs.TheSwarm => BetweenServersOfSwarm,
            Needs.ItsServers => BetweenServers,
            Needs.ALoadBalancer => ForLoadBalancer,
            _ => AtTheFirewall,
        };

    /// <summary>What the port usually is and who needs it, when we do not know that its holder is the one.</summary>
    private static string OfItsJob(PortJob job, int port) =>
        job.Who switch
        {
            Needs.TheNetwork => LeaveIt(job, port),
            Needs.TheSwarm => IfOfSwarm,
            Needs.ItsServers => IfOfServers,
            Needs.ALoadBalancer => IfOfLoadBalancer,
            _ => IfOfCluster,
        };

    private const string SwarmsPort =
        "Docker Swarm uses this port between the servers of a swarm, and holds it on an address that is not limited to this server or its private network. We cannot see the firewall, so we cannot tell who can reach it.";

    private const string ClustersPort =
        "The cluster on this server needs this port, and holds it on an address that is not limited to this server or its private network. We cannot see the firewall, so we cannot tell who can reach it.";

    private static string Where(IReadOnlyList<string> addresses) =>
        addresses.Any(Zones.IsEverywhere)
            ? "every network of this server"
            : $"the public {(addresses.Count == 1 ? "address" : "addresses")} {string.Join(", ", addresses.Select(Marks.Address))}";

    private static IEnumerable<Hit> PublishedPorts(IReadOnlyList<Observation> all) =>
        from p in OpenPublished(all)
        where !MeantToBeOpen.Contains(p.Port.HostPort)
        group p.Port by (p.Container, p.Port.Proto, p.Port.HostPort) into port
        let c = port.Key.Container
        let addresses = port.Select(p => p.HostIp).Distinct().ToList()
        select new Hit(
            $"docker/{c.Name}/{port.Key.Proto}/{port.Key.HostPort}",
            "container",
            c.Name,
            null,
            $"Docker publishes port {port.Key.HostPort} of {Marks.Of(c.Name)} on {Where(addresses)}",
            DataAndAdminPorts.Contains(port.Key.HostPort) || port.Any(p => DataAndAdminPorts.Contains(p.ContainerPort))
                ? High
                : Medium,
            [Get<DockerState>(all)!.Value.From],
            [
                ("port", Text(port.Key.HostPort)),
                ("container_port", Text(port.First().ContainerPort)),
                ("proto", port.Key.Proto),
                ("addresses", string.Join(", ", addresses)),
                ("image", c.Image),
                .. NameOfImage(c.Image) is { } name ? [("image_name", name)] : Array.Empty<(string, string)>(),
            ]
        )
        {
            Remedy = OfAService().IsMatch(c.Name) ? TakeOutOfService : null,
            NothingToDo = OfAService().IsMatch(c.Name),
        };

    /// <summary>How Docker Swarm calls the container of a service: the service, its number or the id of the server, and the id of the task.</summary>
    [GeneratedRegex(@"^.+\.(?:[0-9]+|[a-z0-9]{25})\.[a-z0-9]{25}$", RegexOptions.CultureInvariant, 250)]
    private static partial Regex OfAService();

    private static Hit PodHit(
        Observation seen,
        Workload w,
        string suffix,
        string title,
        int severity,
        params (string, string)[] facts
    ) =>
        new(
            $"{w.Namespace}/{w.Kind}/{w.Name}{suffix}",
            "workload",
            $"{w.Namespace}/{w.Name}",
            w.Namespace,
            title,
            severity,
            [seen],
            facts
        );

    private static string Full(Workload w, KContainer? c = null) =>
        Marks.Of(c is null || c.Name == w.Name ? $"{w.Namespace}/{w.Name}" : $"{w.Namespace}/{w.Name} ({c.Name})");

    private static IEnumerable<Hit> HostNetworkPods(IReadOnlyList<Observation> all)
    {
        if (Get<KubeState>(all) is not var (seen, kube))
        {
            yield break;
        }

        foreach (var w in kube.Workloads)
        {
            var ports = w
                .Containers.SelectMany(c => c.HostPorts)
                .Where(p => Zones.Of(p.Ip, "").Zone == Zone.Anywhere && DataAndAdminPorts.Contains(p.Port))
                .ToList();
            var said = string.Join(", ", ports.Select(p => $"{p.Port} ({p.Proto})").Distinct());
            (string, string)[] facts =
                ports.Count == 0
                    ? [("host_ports", None)]
                    : [("host_ports", said), ("host_addresses", string.Join(", ", ports.Select(p => p.Ip).Distinct()))];
            if (w.HostNetwork)
            {
                yield return PodHit(
                    seen,
                    w,
                    "",
                    $"{Full(w)} uses the server's own network",
                    Medium,
                    [("host_network", "yes"), .. facts]
                );
            }
            else if (ports.Count > 0)
            {
                yield return PodHit(
                    seen,
                    w,
                    "",
                    $"{Full(w)} opens port {said} on the server itself, on {Where([.. ports.Select(p => p.Ip).Distinct()])}",
                    Medium,
                    [(Case, "host_port"), ("host_network", "no"), .. facts]
                ) with
                {
                    Means =
                        "The port is open on the server itself and not only inside the cluster. We cannot see whether a firewall or a login stops strangers.",
                    Remedy = CloseHostPort,
                };
            }
        }
    }

    private static IEnumerable<Hit> NamespacesWithoutPolicy(IReadOnlyList<Observation> all) =>
        Get<KubeState>(all) is var (seen, kube) && !kube.Denied.Contains("networkpolicies")
            ? from g in kube.Workloads.GroupBy(w => w.Namespace)
            where g.Key is not ("kube-system" or "flux-system") && kube.Policies.GetValueOrDefault(g.Key) == 0
            select new Hit(
                $"namespace/{g.Key}",
                "namespace",
                g.Key,
                g.Key,
                $"The namespace {Marks.Of(g.Key)} has no network policy",
                Low,
                [seen],
                [("workloads", Text(g.Count()))]
            )
            : [];

    // ---- too much privilege ----

    private static string? PowerfulBecause(bool privileged, IReadOnlyList<Mount> mounts)
    {
        if (privileged)
        {
            return Privileged;
        }

        if (mounts.Any(IsDockerSocket))
        {
            return UsesDocker;
        }

        return mounts.FirstOrDefault(IsWide) is { } wide ? $"can write to {wide.Source} of the server" : null;
    }

    private const string Privileged = "runs as privileged",
        UsesDocker = "can use the Docker socket";

    private static bool IsDockerSocket(Mount m) => m.Source.EndsWith("/docker.sock");

    private static bool IsWide(Mount m) => m.Rw && m.Source is ("/" or "/etc" or "/var/run" or "/run");

    /// <summary>All of it. The title names only the first one.</summary>
    private static string Powers(bool privileged, IReadOnlyList<Mount> mounts) =>
        string.Join(
            ", ",
            (IEnumerable<string>)
                [
                    .. privileged ? [Privileged] : Array.Empty<string>(),
                    .. mounts.Any(IsDockerSocket) ? [UsesDocker] : Array.Empty<string>(),
                    .. mounts
                        .Where(IsWide)
                        .Select(m => "can write to " + m.Source)
                        .Distinct()
                        .Order(StringComparer.Ordinal),
                ]
        );

    private static IEnumerable<Hit> PowerfulContainers(IReadOnlyList<Observation> all)
    {
        if (Get<DockerState>(all) is var (fromDocker, docker))
        {
            foreach (var c in docker.Containers.Where(Runs))
            {
                if (PowerfulBecause(c.Privileged, c.Mounts) is { } why)
                {
                    yield return DockerHit(
                        fromDocker,
                        c,
                        $"The container {Marks.Of(c.Name)} {why}",
                        High,
                        ("why", why),
                        ("powers", Powers(c.Privileged, c.Mounts)),
                        ("image", c.Image)
                    );
                }
            }
        }

        if (Get<KubeState>(all) is var (fromKube, kube))
        {
            foreach (var (w, c) in Each(kube))
            {
                if (PowerfulBecause(c.Privileged, c.HostMounts) is { } why)
                {
                    yield return PodHit(
                        fromKube,
                        w,
                        "/" + c.Name,
                        $"The container {Full(w, c)} {why}",
                        High,
                        ("why", why),
                        ("powers", Powers(c.Privileged, c.HostMounts)),
                        ("image", c.EachSetup().First(s => PowerfulBecause(s.Privileged, s.HostMounts) == why).Image)
                    );
                }
            }
        }
    }

    private static Hit DockerHit(
        Observation seen,
        Container c,
        string title,
        int severity,
        params (string, string)[] facts
    ) => new($"docker/{c.Name}", "container", c.Name, null, title, severity, [seen], facts);

    private static IEnumerable<(Workload Workload, KContainer Container)> Each(KubeState kube) =>
        kube.Workloads.SelectMany(w => w.Containers.Select(c => (w, c)));

    private static IEnumerable<Hit> RootContainers(IReadOnlyList<Observation> all)
    {
        if (Get<DockerState>(all) is var (fromDocker, docker))
        {
            foreach (
                var c in docker.Containers.Where(c =>
                    Runs(c) && (c.User == "" ? c.ImageUser ?? "" : c.User).Split(':')[0] is ("0" or "root")
                )
            )
            {
                yield return DockerHit(
                    fromDocker,
                    c,
                    $"The container {Marks.Of(c.Name)} is set to run as root",
                    Medium,
                    ("user", c.User == "" ? c.ImageUser! : c.User),
                    ("set_by", c.User == "" ? "image" : "container"),
                    ("image", c.Image)
                );
            }
        }

        if (Get<KubeState>(all) is var (fromKube, kube))
        {
            foreach (var (w, c) in Each(kube))
            {
                if (c.EachSetup().FirstOrDefault(s => s.RunAsUser == 0) is not { } root)
                {
                    continue;
                }

                yield return PodHit(
                    fromKube,
                    w,
                    "/" + c.Name,
                    $"The container {Full(w, c)} is set to run as root",
                    Medium,
                    ("user", "0"),
                    ("image", root.Image)
                );
            }
        }
    }

    /// <summary>
    /// Running containers by the project they belong to. A project with a container we got no details of is left out:
    /// a count over a part of it would be wrong.
    /// </summary>
    private static IEnumerable<IGrouping<string, Container>> Apps(DockerState docker) =>
        docker.Containers.Where(Runs).GroupBy(c => c.App).Where(a => !docker.HiddenApps.Contains(a.Key));

    /// <summary>"2 of 3 containers of the Compose project shop (api, db)", or "the container db" when it belongs to none.</summary>
    private static string Some(IReadOnlyList<Container> app, IReadOnlyList<string> without) =>
        app is [{ ComposeProject: "" } alone]
            ? $"the container {Marks.Of(alone.Name)}"
            : $"{without.Count} of {Count(app.Count, "container", "containers")} of the Compose project {Marks.Of(app[0].App)} ({Named(without)})";

    private static string Named(IReadOnlyList<string> names) =>
        NoteRenderer.Joined(
            [.. names.Select(PlainText.Name)],
            most: MaxNamesInTitle,
            shown: [.. names.Select(Marks.Of)]
        );

    private static IEnumerable<Hit> ContainersWithoutUser(IReadOnlyList<Observation> all) =>
        Get<DockerState>(all) is var (seen, docker)
            ? from app in Apps(docker)
            let without = app.Where(c => c is { User: "", ImageUser: "" }).Select(c => c.Name).ToList()
            where without.Count > 0
            select new Hit(
                $"docker-app/{app.Key}",
                "app",
                app.Key,
                null,
                $"No user is set for {Some(app.ToList(), without)}, so {(without.Count == 1 ? "it starts" : "they start")} as the container's root",
                Low,
                [seen],
                [
                    ("without", Text(without.Count)),
                    ("of", Text(app.Count())),
                    ("containers", string.Join(", ", without)),
                ]
            )
            : [];

    private static IEnumerable<Hit> UndeclaredContainers(IReadOnlyList<Observation> all) =>
        Get<KubeState>(all) is var (seen, kube)
            ? from x in Each(kube)
            let undeclared = x.Container.EachSetup().FirstOrDefault(s => s.RunAsUser is null && s.RunAsNonRoot != true)
            where undeclared is not null
            select PodHit(
                seen,
                x.Workload,
                "/" + x.Container.Name,
                $"The container {Full(x.Workload, x.Container)} does not declare a non-root user",
                Low,
                ("image", undeclared.Image)
            )
            : [];

    private static IEnumerable<Hit> GroupMembers(IReadOnlyList<Observation> all) =>
        Get<Basics>(all) is var (seen, basics)
            ? from g in basics.RootEquivalent
            where g.Key == "docker" || (g.Key == Lxd.Group && basics.HasLxd != false)
            let isUnseen = g.Key == Lxd.Group && basics.HasLxd is null
            from account in g.Value
            where account != "root"
            select new Hit(
                $"group/{g.Key}/{account}",
                "account",
                account,
                null,
                $"The account {Marks.Of(account)} is in the group {g.Key}, which is as good as root{(isUnseen ? " if LXD is there" : "")}",
                Medium,
                [seen],
                [("group", g.Key), ("account", account), .. isUnseen ? LxdUnseen : []]
            )
            {
                Remedy =
                    basics.ByMainGroup.GetValueOrDefault(g.Key)?.Contains(account) == true
                        ? Joined(LeaveMainGroup, ThenSudo)
                        : null,
                Means = isUnseen
                    ? "Where LXD is there, members of this group can start a container that has the whole disk, so they are as powerful as root. We could not see whether it is there."
                    : null,
            }
            : [];

    /// <summary>The group counts, and we do not know whether LXD is there.</summary>
    private static readonly (string, string)[] LxdUnseen = [(Words, "lxd_unseen")];

    private static IEnumerable<Hit> WebServerUser(IReadOnlyList<Observation> all)
    {
        if (Get<WebState>(all) is not var (seen, web) || web.WorkerUser == "")
        {
            yield break;
        }

        var basics = Get<Basics>(all);
        var hasLxd = basics?.Data.HasLxd;
        var group = basics
            ?.Data.RootEquivalent.Where(g => g.Key is "sudo" or "docker" || (g.Key == Lxd.Group && hasLxd != false))
            .FirstOrDefault(g => g.Value.Contains(web.WorkerUser))
            .Key;
        if (web.WorkerUser == "root" || group is not null)
        {
            var isUnseen = web.WorkerUser != "root" && group == Lxd.Group && hasLxd is null;
            yield return new Hit(
                "nginx/worker-user",
                "account",
                web.WorkerUser,
                null,
                $"The web server works as {Marks.Of(web.WorkerUser)}"
                    + (group is null ? "" : $", an account in the group {group}"),
                High,
                group is null ? [seen] : [seen, basics!.Value.From],
                [("user", web.WorkerUser), ("group", group ?? ""), .. isUnseen ? LxdUnseen : []]
            )
            {
                Means = isUnseen
                    ? "Where LXD is there, the part of the web server that talks to the internet has the rights of an admin. We could not see whether it is there."
                    : null,
            };
        }
    }

    // ---- secrets in the wrong place ----

    private static IEnumerable<Hit> OpenSecretFiles(IReadOnlyList<Observation> all) =>
        Get<Basics>(all) is var (seen, basics)
            ? from f in basics.SecretLikeFiles
            where f.OpenToEveryone || f.OpenToGroup
            select new Hit(
                $"file{f.Path}",
                "file",
                f.Path,
                null,
                $"{Marks.Of(f.Path)} can be read by {(f.OpenToEveryone ? "every account on this server" : "the group " + Marks.Of(f.Group))}",
                f.OpenToEveryone ? High : Medium,
                [seen],
                [
                    ("owner", f.Owner),
                    ("group", f.Group),
                    (
                        "readers",
                        f.OpenToEveryone ? "every account"
                        : f.Group == "" ? ""
                        : "the group " + f.Group
                    ),
                    ("mode", Json.FileModeText.Text(f.Mode)),
                    ("changed", f.ModTime.ToString("yyyy-MM-dd")),
                ]
            )
            : [];

    // ---- silent expiry ----

    private static IEnumerable<Hit> Certificates(IReadOnlyList<Observation> all, bool clusterPort)
    {
        if (Get<WebState>(all) is not var (seen, web))
        {
            yield break;
        }

        foreach (var c in web.Certs.Where(c => c.Endpoint.EndsWith(":6443") == clusterPort))
        {
            var left = c.NotAfter - seen.SeenAt;
            var (soon, now) = clusterPort ? (60, 14) : (21, 7);
            if (left >= TimeSpan.FromDays(soon))
            {
                continue;
            }

            var name = c.DnsNames.FirstOrDefault() ?? c.Subject;
            var when =
                left <= TimeSpan.Zero
                    ? $"ended on {c.NotAfter:yyyy-MM-dd}"
                    : $"ends on {c.NotAfter:yyyy-MM-dd}, in {Count((int)left.TotalDays, "day", "days")}";
            // Other clusters and programs use this port too, and restarting k3s is no help for them.
            var other = clusterPort && !c.Subject.Contains("CN=k3s", StringComparison.Ordinal);
            yield return new Hit(
                Web.Subject(c),
                "certificate",
                name,
                null,
                other ? $"The certificate on port 6443 {when}"
                    : clusterPort ? $"The certificate of the cluster's own door (port 6443) {when}"
                    : $"The certificate for {Marks.Of(name)} {when}",
                left < TimeSpan.FromDays(now) ? Critical
                    : clusterPort ? High
                    : Medium,
                [seen],
                [
                    (Case, other ? "other" : ""),
                    ("endpoint", c.Endpoint),
                    ("ends", c.NotAfter.ToString("yyyy-MM-dd")),
                    ("days_left", Text((int)Math.Floor(left.TotalDays))),
                ]
            )
            {
                NothingToDo = other,
                Means = other
                    ? "Port 6443 is usually the door of a cluster. We do not know which program answers there. When its certificate ends, others refuse to connect to it."
                    : null,
                Remedy = other ? RenewOther : null,
            };
        }
    }

    // ---- quiet failure ----

    /// <summary>What an answer is given to. The sentence can say more, see FluxTrouble.</summary>
    internal const string Paused = "is paused",
        NotReady = "is not ready",
        TooLong = "takes too long";

    /// <summary>While Flux is busy with a part that is no trouble, unless it takes too long.</summary>
    private static IEnumerable<Hit> FluxTrouble(IReadOnlyList<Observation> all) =>
        Get<KubeState>(all) is var (seen, kube)
            ? from f in kube.Flux
            let work = f.WorkAt(seen.SeenAt)
            where f.Suspended || !f.Ready && work != FluxWork.Going
            let state = f.Suspended ? Paused
            : work == FluxWork.TooLong ? TooLong
            : NotReady
            let since = f.Suspended ? null : f.Since?.UtcDateTime
            select new Hit(
                f.Subject,
                "flux",
                f.Name,
                f.Namespace,
                FluxTitle(
                    f.Kind,
                    f.Name,
                    state != TooLong ? state
                        : f.BusyWith == FluxTask.Waits
                            ? $"has been waiting for another part of Flux since {since:yyyy-MM-dd HH:mm} UTC"
                        : $"has been at work since {since:yyyy-MM-dd HH:mm} UTC and is not done"
                ),
                Medium,
                [seen],
                [
                    ("state", state),
                    ("reason", f.Reason),
                    .. since is null ? [] : new[] { (FluxBefore.Since, $"{since:yyyy-MM-dd'T'HH:mm:ss'Z'}") },
                ]
            )
            {
                Remedy = state == TooLong ? FluxRemedy(f) : null,
            }
            : [];

    /// <summary>What to do about a part that takes too long, by what Flux does with it now.</summary>
    internal static string FluxRemedy(KFlux flux) =>
        flux.BusyWith == FluxTask.Waits
            ? "Look at the part that it waits for, and at the reason that Flux gives there. If that part is fine, look whether Flux's own controllers run."
            : "Look at what Flux waits for. Often it is an app that does not start: fix that in the deploy repository. If every app runs, look whether Flux's own controllers do.";

    internal static string FluxTitle(string kind, string name, string says) =>
        $"The Flux {kind} {Marks.Of(name)} {says}";

    private static string TroubleKind(string waiting) =>
        waiting switch
        {
            "CrashLoopBackOff" => Crashing,
            "ImagePullBackOff" => NoImage,
            _ => Restarted,
        };

    /// <summary>Docker tells how often a container has restarted and nothing else, so there is nothing else to come.</summary>
    private static string? NextTrouble(IReadOnlyDictionary<string, string> now) =>
        !now.ContainsKey("waiting")
            ? null
            : now["trouble"] switch
            {
                Crashing => "it cannot get its image",
                NoImage => "it gets its image and then crashes or restarts often",
                _ => "it starts to crash all the time or cannot get its image",
            };

    private static string? Trouble(string waiting, int restarts) =>
        TroubleKind(waiting) is var kind && kind != Restarted ? kind
        : restarts >= 10 ? $"has restarted {restarts} times"
        : null;

    private static IEnumerable<Hit> RestartingContainers(IReadOnlyList<Observation> all)
    {
        if (Get<DockerState>(all) is var (fromDocker, docker))
        {
            foreach (var c in docker.Containers)
            {
                if (Trouble("", c.RestartCount) is { } trouble)
                {
                    yield return DockerHit(
                        fromDocker,
                        c,
                        $"The container {Marks.Of(c.Name)} {trouble}",
                        Medium,
                        ("trouble", TroubleKind("")),
                        ("restarts", Text(c.RestartCount))
                    );
                }
            }
        }

        if (Get<KubeState>(all) is var (fromKube, kube))
        {
            foreach (var (w, c) in Each(kube).Where(x => !x.Container.IsStep))
            {
                if (Trouble(c.Waiting, c.Restarts) is { } trouble)
                {
                    yield return PodHit(
                        fromKube,
                        w,
                        "/" + c.Name,
                        $"The container {Full(w, c)} {trouble}",
                        Medium,
                        ("trouble", TroubleKind(c.Waiting)),
                        ("restarts", Text(c.Restarts)),
                        ("waiting", c.Waiting)
                    );
                }
            }
        }
    }

    private static IEnumerable<Hit> FailedUnits(IReadOnlyList<Observation> all) =>
        Get<Basics>(all) is var (seen, basics)
            ? (basics.FailedUnits ?? []).Select(u => new Hit(
                $"unit/{u}",
                "service",
                u,
                null,
                $"The service {Marks.Of(u)} has failed",
                Low,
                [seen],
                [("unit", u)]
            ))
            : [];

    // ---- out of date ----

    private static IEnumerable<Hit> SecurityUpdates(IReadOnlyList<Observation> all) =>
        Get<Updates>(all) is var (seen, u) && u.Security > 0
            ?
            [
                new Hit(
                    "system/security-updates",
                    "system",
                    "system packages",
                    null,
                    $"{Count(u.Security, "security update waits", "security updates wait")} to be installed",
                    High,
                    [seen],
                    [
                        ("security", Text(u.Security)),
                        ("total", Text(u.Total)),
                        .. u.Security == 1 ? [(Words, "one")] : (IEnumerable<(string, string)>)[],
                    ]
                )
                {
                    Remedy = u.Security == 1 ? InstallIt : null,
                },
            ]
            : [];

    private static IEnumerable<Hit> OtherUpdates(IReadOnlyList<Observation> all) =>
        Get<Updates>(all) is var (seen, u) && u.Total - Math.Max(0, u.Security) - u.Esm is >= 20 and var others
            ?
            [
                new Hit(
                    "system/updates",
                    "system",
                    "system packages",
                    null,
                    // Not "that are not about security": an archive such as Docker's does not say what a version repairs.
                    $"{others}{(u.Security > 0 || u.Esm > 0 ? " other" : "")} updates wait to be installed",
                    Low,
                    [seen],
                    [("other", Text(others)), ("total", Text(u.Total))]
                ),
            ]
            : [];

    private static IEnumerable<Hit> ExtendedUpdates(IReadOnlyList<Observation> all) =>
        Get<Updates>(all) is var (seen, u) && u.Esm > 0
            ?
            [
                new Hit(
                    "system/esm-updates",
                    "system",
                    "system packages",
                    null,
                    $"{Count(u.Esm, "security update", "security updates")} from Ubuntu's extended support (ESM) {(u.Esm == 1 ? "is" : "are")} not installed",
                    Low,
                    [seen],
                    [("esm", Text(u.Esm)), ("total", Text(u.Total))]
                ),
            ]
            : [];

    private static IEnumerable<Hit> Reboot(IReadOnlyList<Observation> all) =>
        Get<Updates>(all) is var (seen, u) && u.RebootRequired
            ?
            [
                new Hit(
                    "system/reboot",
                    "system",
                    "the server",
                    null,
                    "The server needs a restart to finish an update",
                    Medium,
                    [seen],
                    [("reboot_required", "yes")]
                ),
            ]
            : [];

    private static IEnumerable<Hit> AutomaticUpdates(IReadOnlyList<Observation> all)
    {
        if (Get<Updates>(all) is not var (seen, u))
        {
            yield break;
        }

        var late = u.UnattendedLastRun is { } last && seen.SeenAt - last > TimeSpan.FromDays(7);
        if (u.UnattendedEnabled == false || late)
        {
            yield return new Hit(
                "system/unattended-upgrades",
                "system",
                "automatic updates",
                null,
                u.UnattendedEnabled == false
                    ? "Automatic security updates are off"
                    : $"Automatic security updates last ran on {u.UnattendedLastRun:yyyy-MM-dd}",
                Medium,
                [seen],
                [
                    (
                        "enabled",
                        u.UnattendedEnabled switch
                        {
                            true => "yes",
                            false => "no",
                            null => NotKnown,
                        }
                    ),
                    ("last_run", u.UnattendedLastRun?.ToString("yyyy-MM-dd") ?? NotKnown),
                ]
            );
        }
    }

    // ---- no way back ----

    private static IEnumerable<Hit> DataWithoutBackup(IReadOnlyList<Observation> all)
    {
        if (Get<KubeState>(all) is not var (seen, kube) || kube.Denied.Contains("cronjobs"))
        {
            yield break;
        }

        var covered = kube.CronJobs.Where(SoundsLikeBackup).Select(j => j.Namespace).ToHashSet();
        foreach (var w in kube.Workloads.Where(w => w.Pvcs.Count > 0 && !IsJob(w) && !covered.Contains(w.Namespace)))
        {
            yield return PodHit(
                seen,
                w,
                "",
                $"{Full(w)} keeps data, and we saw no sign of a backup in its namespace",
                Medium,
                ("count", Text(w.Pvcs.Count)),
                ("claims", string.Join(", ", w.Pvcs))
            );
        }
    }

    private static IEnumerable<Hit> NoHealthCheck(IReadOnlyList<Observation> all)
    {
        if (Get<DockerState>(all) is var (fromDocker, docker))
        {
            foreach (var app in Apps(docker))
            {
                if (app.Where(c => !c.HasHealthcheck).Select(c => c.Name).ToList() is { Count: > 0 } without)
                {
                    yield return Unchecked(
                        $"docker-app/{app.Key}",
                        app.Key,
                        null,
                        fromDocker,
                        without,
                        [],
                        app.Count(),
                        $"of the Compose project {Marks.Of(app.Key)}",
                        alone: app.ToList() is [{ ComposeProject: "" }]
                    );
                }
            }
        }

        if (Get<KubeState>(all) is var (fromKube, kube))
        {
            foreach (
                var app in Each(kube)
                    .Where(x => !IsJob(x.Workload) && !x.Container.IsStep)
                    .GroupBy(x => x.Workload.Namespace)
            )
            {
                // A check at the start is over when the container runs. It does not see one that hangs later.
                var without = app.Where(x => !x.Container.HasLiveness && !x.Container.HasReadiness).ToList();
                static string Name((Workload Workload, KContainer Container) x) =>
                    x.Workload.Name == x.Container.Name ? x.Workload.Name : $"{x.Workload.Name} ({x.Container.Name})";
                if (without.Count > 0)
                {
                    yield return Unchecked(
                        $"kube-app/{app.Key}",
                        app.Key,
                        app.Key,
                        fromKube,
                        [.. without.Select(Name)],
                        [.. without.Where(x => x.Container.HasStartCheck).Select(Name)],
                        app.Count(),
                        $"in the namespace {Marks.Of(app.Key)}"
                    );
                }
            }
        }
    }

    /// <param name="without">Those without a check while they run. The rule counts these, so an answer does not depend on which kind they are.</param>
    /// <param name="place">What the containers have in common, in words.</param>
    /// <param name="alone">It is one container of Docker that belongs to no project.</param>
    /// <param name="atStart">Those among them with a check for their start.</param>
    private static Hit Unchecked(
        string subject,
        string app,
        string? ns,
        Observation seen,
        List<string> without,
        List<string> atStart,
        int of,
        string place,
        bool alone = false
    )
    {
        static string Has(int n) => n == 1 ? "has" : "have";
        static string Their(int n) => n == 1 ? "its" : "their";
        var none = without.Except(atStart).ToList();
        var title =
            alone ? $"The container {Marks.Of(app)} has no health check"
            : none.Count == 0
                ? $"{atStart.Count} of {Count(of, "container", "containers")} {place} {Has(atStart.Count)} a health check only for {Their(atStart.Count)} start ({Named(atStart)})"
            : $"{none.Count} of {Count(of, "container", "containers")} {place} {Has(none.Count)} no health check ({Named(none)})"
                + (
                    atStart.Count == 0
                        ? ""
                        : $", and {atStart.Count} {Has(atStart.Count)} one only for {Their(atStart.Count)} start ({Named(atStart)})"
                );
        return new Hit(
            subject,
            "app",
            app,
            ns,
            title,
            Low,
            [seen],
            [
                ("without", Text(without.Count)),
                ("of", Text(of)),
                ("containers", string.Join(", ", without)),
                .. atStart.Count == 0
                    ? []
                    : new[]
                    {
                        ("only_at_start", Text(atStart.Count)),
                        ("only_at_start_containers", string.Join(", ", atStart)),
                    },
            ]
        );
    }

    // ---- housekeeping ----

    private static IEnumerable<Hit> FullDisks(IReadOnlyList<Observation> all) =>
        Get<Basics>(all) is var (seen, basics)
            ? from d in basics.Disks
            let used = 100.0 * d.UsedBytes / d.SizeBytes
            where used > 80
            select new Hit(
                $"disk{d.Mount}",
                "disk",
                d.Mount,
                null,
                // Rounded up, as df does, so that both show the same number.
                $"The disk at {Marks.Of(d.Mount)} is {Math.Ceiling(used)} % full",
                used > 90 ? High : Medium,
                [seen],
                [("used_percent", $"{Math.Ceiling(used)}"), ("free", Size(d.SizeBytes - d.UsedBytes))]
            )
            : [];

    private static IEnumerable<Hit> UnusedImages(IReadOnlyList<Observation> all) =>
        Get<DockerState>(all) is var (seen, d)
        && d.ReclaimableBytes >= 0
        && d.ReclaimableBytes + Math.Max(0, d.BuildCacheBytes) is > 2_000_000_000 and var sum
            ?
            [
                new Hit(
                    "docker/unused-images",
                    "images",
                    "Docker images",
                    null,
                    $"Unused Docker images and build leftovers take up about {Size(sum)}",
                    Low,
                    [seen],
                    [
                        ("images", Size(d.ReclaimableBytes)),
                        ("build_cache", Size(Math.Max(0, d.BuildCacheBytes))),
                        ("total_gb", Text((int)(sum / 1_000_000_000))),
                    ]
                ),
            ]
            : [];

    private static IEnumerable<Hit> Leftovers(IReadOnlyList<Observation> all)
    {
        if (Get<DockerState>(all) is not var (seen, d))
        {
            yield break;
        }

        if (d.DanglingVolumes > 0)
        {
            yield return new Hit(
                "docker/dangling-volumes",
                "volumes",
                "Docker volumes",
                null,
                $"{Count(d.DanglingVolumes, "Docker volume belongs", "Docker volumes belong")} to no container",
                Low,
                [seen],
                [("volumes", Text(d.DanglingVolumes))]
            );
        }

        if (
            d.Containers.Where(c => c.State == "exited" && c.ComposeProject == "").Select(c => c.Name).ToList() is
            { Count: > 0 } stopped
        )
        {
            yield return new Hit(
                "docker/stopped-containers",
                "containers",
                "stopped containers",
                null,
                $"{Count(stopped.Count, "stopped container belongs", "stopped containers belong")} to no project",
                Low,
                [seen],
                [("count", Text(stopped.Count)), ("containers", string.Join(", ", stopped))]
            );
        }
    }

    // ---- could not see ----

    private static IEnumerable<Hit> BlindProbes(IReadOnlyList<Observation> all) =>
        all.Where(Checker.CouldNotSee)
            .Select(o => new Hit(
                $"probe/{o.Probe}",
                "probe",
                o.Probe,
                null,
                BlindTitle(o.Probe, o.Why ?? ""),
                1,
                [o],
                [("why", o.Why ?? "")]
            )
            {
                Target = o.Probe,
                Remedy = o.Unlock,
            });

    /// <summary>With marks.</summary>
    internal static string BlindTitle(string probe, string why) =>
        $"We could not see everything: {ProbeTitle(probe)} ({ProbeWords.Marked(Scrubber.Short(why))})";

    internal static string ProbeTitle(string id) => ProbeList.All.FirstOrDefault(p => p.Id == id)?.Title ?? id;
}
