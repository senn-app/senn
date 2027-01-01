using Checkup.Notes;
using Checkup.Probes;
using Checkup.Reach;

namespace Checkup.Rules;

/// <summary>
/// Which ports the kernel of this server may hold itself. This is the one place that says so. Nobody tells us which part
/// of the kernel holds a port, so each answer needs a reason that this visit has: a device that can have it, a number of
/// the kernel's own, or a number that nobody chose. Where programs usually are, that we found none is no reason: one
/// that hides from us is likelier than the kernel.
/// </summary>
/// <remarks>
/// A device of a known network has the number of that network. Any other device has one port, and nothing says which. So
/// the ports without a program are its as long as there are no more of them than devices. If there are more, none is
/// called the port of a device, whatever its number is, and one sentence names all of them.
/// </remarks>
internal sealed class KernelPorts
{
    private const string Vxlan = "vxlan",
        WireGuard = "wireguard";

    /// <summary>The port of vxlan as its standard has it, which Calico and Docker Swarm take, and the one that Linux takes, and flannel and Cilium.</summary>
    private const int StandardVxlan = 4789,
        LinuxVxlan = 8472;

    /// <summary>Where the kernel answers for folders that other computers use, NFS.</summary>
    private const int FileServerPort = 2049;

    /// <summary>rpcbind, which says where the parts of NFS are.</summary>
    private const int RpcbindPort = 111;

    /// <summary>WireGuard's own number. Any other one is chosen by a person or by the system.</summary>
    internal const int WireGuardPort = 51820;

    internal const string OfCluster = "the cluster's network between its servers";

    private readonly Listeners _listeners;

    /// <summary>The devices of known networks. They have their own numbers.</summary>
    private readonly List<Device> _known;

    /// <summary>The others, and the ports that may be theirs. The likeliest numbers stand first.</summary>
    private readonly List<Device> _others;
    private readonly List<int> _mayBeTheirs;

    /// <summary>
    /// The ports without a program that somebody else than root opened, and among them those that a device cannot have
    /// either. What the kernel opens for itself belongs to the account that made it do so. For its file server and a swarm
    /// that is root. For a device it is whoever brought it up, and systemd does that under an account of its own.
    /// </summary>
    private readonly HashSet<(string Proto, int Port)> _notRoots,
        _ofNoDevice;

    /// <summary>The account under which systemd-networkd works.</summary>
    private const string BringsDevicesUp = "systemd-network";

    /// <summary>A swarm is on this server, or this visit cannot rule it out.</summary>
    public bool HasSwarm => _isSwarm;

    private readonly bool _isSwarm;

    /// <param name="Who">With marks. null when nothing says which part of the kernel it is.</param>
    /// <param name="Fact">What the record says of it.</param>
    internal sealed record Holder(string? Who, string Fact)
    {
        public bool IsOfCluster { get; init; }

        public bool IsOfSwarm { get; init; }

        /// <summary>The devices that may have it. Without a number of its own WireGuard gets one from the system.</summary>
        public string? Perhaps { get; init; }
    }

    /// <summary>The devices that are a reason to think of the kernel for a port.</summary>
    /// <param name="IsTheirNumber">It is the usual number of such a device, so more than the count speaks for it.</param>
    private sealed record Claim(IReadOnlyList<Device> Devices, bool IsTheirNumber, bool IsOfCluster = false);

    public KernelPorts(Listeners listeners, Func<Listener, bool> isDockers)
    {
        _listeners = listeners;
        var devices = listeners.Devices ?? [];
        _known = [.. devices.Where(d => OwnPortOf(d) is not null)];
        _others = [.. devices.Where(d => OwnPortOf(d) is null)];
        // Docker keeps the device of a swarm in a network of its own, where we do not see it. Who holds the ports by which
        // the servers of a swarm find each other is the sign. A visit that sees no name there cannot rule it out.
        _isSwarm = listeners.Items.Any(l =>
            RuleTable.IsPortOfSwarm(l.Proto, l.Port)
            && (l.Process == RuleTable.Dockerd || l.Process == "" && !listeners.SeesEveryProgram)
        );
        // Of a port whose account we could not read, we know nothing that speaks against the kernel.
        var others = listeners
            .Items.Where(l => l.Process == "" && l.Openers.All(o => o.Uid is not (null or 0)))
            .ToList();
        _notRoots = [.. others.Select(l => (l.Proto, l.Port))];
        // Where an account has a number alone, it can be the one that brings devices up.
        _ofNoDevice =
        [
            .. others
                .Where(l => listeners.NamesAccounts && l.SocketAccount != BringsDevicesUp)
                .Select(l => (l.Proto, l.Port)),
        ];
        // A device listens on every address, and nobody else can have its number.
        _mayBeTheirs =
        [
            .. listeners
                .Items.Where(l => l.Proto == "udp")
                .GroupBy(l => l.Port)
                .Where(g =>
                    g.All(l => l.Process == "" && !isDockers(l))
                    && g.Any(l => Zones.IsEverywhere(l.Addr))
                    && !IsKnownForAnother(g.Key)
                    && !_ofNoDevice.Contains(("udp", g.Key))
                )
                .Select(g => g.Key)
                .OrderByDescending(p => _others.Any(d => IsUsualOf(d, p)))
                .ThenBy(p => p),
        ];
    }

    private bool IsKnownForAnother(int port) =>
        port is RpcbindPort or FileServerPort
        || port != WireGuardPort && RuleTable.IsKnownFor(port)
        || _known.Any(d => OwnPortOf(d) == port)
        || port == StandardVxlan && _isSwarm;

    /// <summary>There are more such ports than devices.</summary>
    private bool AreTooMany => _mayBeTheirs.Count > _others.Count;

    /// <summary>The ports of which some are those of the devices, and nothing tells which. The devices with their marks. null: there is nothing to say.</summary>
    public (PortList Ports, string Devices, bool AreSeveral)? SomeOf =>
        _others.Count > 0 && AreTooMany
            ? (
                new PortList([.. _mayBeTheirs.Select(p => $"{p}")], IsCut: false),
                Described(_others, " and "),
                _others.Count > 1
            )
            : null;

    private Claim? ClaimOn(string proto, int port)
    {
        if (proto != "udp" || _ofNoDevice.Contains((proto, port)))
        {
            return null;
        }

        var known = _known.Where(d => OwnPortOf(d) == port).ToList();
        if (known.Count > 0)
        {
            return new(known, IsTheirNumber: true, IsOfCluster: known.All(d => d.Kind == Vxlan));
        }

        if (_others.Count == 0 || AreTooMany || !_mayBeTheirs.Contains(port))
        {
            return null;
        }

        var usual = _others.Where(d => IsUsualOf(d, port)).ToList();
        return usual.Count > 0 ? new(usual, IsTheirNumber: usual.Count == 1) : new(_others, IsTheirNumber: false);
    }

    /// <summary>
    /// The kernel, when it is the likely holder of a port on which we found no program. null: it is not, or this visit
    /// could not look into every program. Then a program is as likely, whatever devices there are. Nor is it when another
    /// account opened the port.
    /// </summary>
    public Holder? Of(string proto, int port)
    {
        if (!_listeners.SeesEveryProgram)
        {
            return null;
        }

        if (ClaimOn(proto, port) is { } claim)
        {
            var marked = Names(claim.Devices);
            var names = Marks.Plain(marked);
            return claim switch
            {
                { IsOfCluster: true } => new($"The cluster's network between its servers ({marked})", names)
                {
                    IsOfCluster = true,
                },
                { IsTheirNumber: true } => new($"The kernel's {Described(claim.Devices, " or ")}", names),
                _ => new(null, $"perhaps {names}") { Perhaps = names },
            };
        }

        if (_notRoots.Contains((proto, port)))
        {
            return null;
        }

        return IsOfSwarm(proto, port) ? new("Docker Swarm's network between its servers", "swarm") { IsOfSwarm = true }
            : port == FileServerPort ? new("The kernel's file server (NFS)", "nfs")
            // One of these is the port of a device, and each of the others may be a program's.
            : _others.Count > 0 && proto == "udp" && _mayBeTheirs.Contains(port) ? null
            : Picked.IsNobodysChoice(port, _listeners.HandedOut) ? new(null, "yes")
            : null;
    }

    /// <summary>The network between the servers of a swarm, where there is a sign of one and no device of ours has the port.</summary>
    public bool IsOfSwarm(string proto, int port) =>
        _isSwarm
        && (proto, port) == ("udp", StandardVxlan)
        && !_notRoots.Contains((proto, port))
        && _known.All(d => OwnPortOf(d) != port);

    /// <param name="Device">The devices of this server that are the reason, with their kind, and with marks.</param>
    /// <param name="What">What has the port on a server with such a device.</param>
    internal sealed record Use(string Device, string What, bool IsOfCluster = false);

    /// <summary>
    /// What usually has this port on a server with a device like one of ours, for a visit that cannot see the holder. It
    /// is about such servers, and not about who holds the port here. null: the number is not the usual one of a device.
    /// </summary>
    public Use? Usually(string proto, int port) =>
        ClaimOn(proto, port) is { IsTheirNumber: true } claim
            ? claim.IsOfCluster
                ? new(Described(claim.Devices, " or "), OfCluster, IsOfCluster: true)
                : new(Described(claim.Devices, " or "), "the port of that device")
            : null;

    /// <summary>
    /// The devices of the kernel that can have this port, for a sentence with "perhaps" about it alone. null: we know of
    /// none, which does not say that there is none, or it is one of several. With marks.
    /// </summary>
    public string? CouldBe(string proto, int port) =>
        ClaimOn(proto, port) is { } claim ? Described(claim.Devices, " or ") : null;

    /// <summary>
    /// The names of the devices that stand in the sentence about this port. A yes to it is over when none of them is up
    /// any more. Of a port that is one of several, the sentence names none.
    /// </summary>
    public IReadOnlyList<string> NamedFor(string proto, int port) =>
        ClaimOn(proto, port) is { } claim ? [.. claim.Devices.Select(d => d.Name)] : [];

    /// <summary>The port that a device of a known network has when its setup names none: flannel in k3s, Calico, Cilium. null: it is no such device.</summary>
    private static int? OwnPortOf(Device d) =>
        (d.Kind, d.Name) switch
        {
            (Vxlan, "vxlan.calico") => StandardVxlan,
            (Vxlan, "cilium_vxlan") => LinuxVxlan,
            (Vxlan, var name) when Zones.IsOfCluster(name) => LinuxVxlan,
            // Through WireGuard flannel and Calico take its own number.
            (WireGuard, "flannel-wg" or "wireguard.cali") => WireGuardPort,
            _ => null,
        };

    private static bool IsUsualOf(Device d, int port) =>
        d.Kind == WireGuard ? port == WireGuardPort : port is StandardVxlan or LinuxVxlan;

    /// <summary>With marks around them, for a sentence.</summary>
    private static string Names(IEnumerable<Device> all) => string.Join(" or ", all.Select(d => Marks.Of(d.Name)));

    /// <summary>"WireGuard device wg0", "network device vx0 or WireGuard device wg0".</summary>
    private static string Described(IReadOnlyList<Device> all, string between)
    {
        var isSum = between == " and ";
        return string.Join(
            between,
            all.GroupBy(d => d.Kind)
                .Select(g =>
                {
                    var kind = g.Key == WireGuard ? "WireGuard device" : "network device";
                    return $"{kind}{(isSum && g.Count() > 1 ? "s" : "")} {string.Join(between, g.Select(d => Marks.Of(d.Name)))}";
                })
        );
    }
}
