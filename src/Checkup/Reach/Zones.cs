using System.Net;
using System.Text.RegularExpressions;

namespace Checkup.Reach;

/// <summary>From where, and which step of the rule said so.</summary>
internal readonly record struct Reached(Zone Zone, RestsOn RestsOn);

/// <summary>From where an address can be reached, as far as the address itself says.</summary>
internal static partial class Zones
{
    private static readonly IPNetwork[] Private =
    [
        IPNetwork.Parse("10.0.0.0/8"),
        IPNetwork.Parse("172.16.0.0/12"),
        IPNetwork.Parse("192.168.0.0/16"),
        IPNetwork.Parse("100.64.0.0/10"),
        IPNetwork.Parse("169.254.0.0/16"),
        IPNetwork.Parse("fc00::/7"),
        IPNetwork.Parse("fe80::/10"),
    ];

    /// <summary>Not private, and nobody gets there from the internet either: what a server with only IPv6 gives itself, and a range for tests that some VPNs use.</summary>
    private static readonly IPNetwork[] NobodysOwn =
    [
        IPNetwork.Parse("192.0.0.0/24"),
        IPNetwork.Parse("198.18.0.0/15"),
    ];
    private static readonly string[] VpnInterfaces = ["tailscale", "wg"];
    private const string MappedEverywhere = "::ffff:0.0.0.0";

    /// <summary>Docker writes an empty address for "all".</summary>
    public static bool IsEverywhere(string address) => address is "" or "*" or "0.0.0.0" or "::" or MappedEverywhere;

    /// <summary>What a finding about a port on every address calls that address. One way to write it is newer than the ids we promised to keep.</summary>
    public static string InAnId(string address) =>
        IsEverywhere(address) && address != MappedEverywhere ? "0.0.0.0" : address;

    /// <summary>The place an address means. IPv4 inside IPv6 is the same place as the IPv4 address. null for what is no address.</summary>
    public static IPAddress? Place(string address) =>
        !IPAddress.TryParse(address, out var ip) ? null
        : ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4()
        : ip;

    /// <summary>Somebody can call it over IPv4. "*" is both families, and "::" is the other one alone.</summary>
    public static bool IsIPv4(string address) =>
        address != "::" && IsEverywhere(address) || Place(address) is { } place && !place.ToString().Contains(':');

    /// <summary>A public IPv4 address by which this server itself can be reached. A network between containers can have public ones that are not its own.</summary>
    public static bool IsPublicIPv4(string address, string iface) =>
        IsIPv4(address)
        && Of(address, "").Zone == Zone.Anywhere
        && !DockersOwn().IsMatch(iface)
        && !NobodysOwn.Any(n => n.Contains(Place(address)!));

    /// <summary>Of "10.0.0.9:80" and "[::]:80".</summary>
    public static string AddressOf(string at) =>
        (at.LastIndexOf(':') is >= 0 and var colon ? at[..colon] : at).Trim('[', ']');

    /// <summary>For an order that a person expects: IPv4 first, and 203.0.113.9 before 203.0.113.10.</summary>
    internal static string SortKey(string address) =>
        Place(address)?.GetAddressBytes() is { } bytes
            ? $"{bytes.Length:00} {Convert.ToHexString(bytes)} {address}"
            : address;

    /// <summary>
    /// Seven steps, and the first that fits decides. The last one has two ends: a private address or a public one. The name of
    /// an interface says something only about an address that is not public: a public one can be on any of them.
    /// </summary>
    /// <param name="ofIface">The addresses of that interface. Only what is bound to an interface and to no address asks for them.</param>
    public static Reached Of(string address, string iface, IReadOnlyList<string>? ofIface = null)
    {
        if (iface != "" && IsEverywhere(address))
        {
            return OfInterface(address, iface, ofIface ?? []);
        }

        var everywhere = IsEverywhere(address);
        var place = Place(address);
        var loopback = place is not null && IPAddress.IsLoopback(place);
        var isPrivate = place is not null && Private.Any(n => n.Contains(place));
        if (iface == "lo" && loopback)
        {
            return new(Zone.ThisServer, RestsOn.LoopbackInterface);
        }

        if (isPrivate)
        {
            if (IsOfVpn(iface))
            {
                return new(Zone.PrivateNetwork, RestsOn.VpnInterface);
            }

            if (DockersOwn().IsMatch(iface))
            {
                return new(Zone.ContainersOnly, RestsOn.ContainerInterface);
            }
        }
        if (everywhere)
        {
            return new(Zone.Anywhere, RestsOn.EveryAddress);
        }

        if (place is null)
        {
            return new(Zone.Unknown, RestsOn.NotAnAddress);
        }

        if (loopback)
        {
            return new(Zone.ThisServer, RestsOn.LoopbackAddress);
        }

        return isPrivate ? new(Zone.PrivateNetwork, RestsOn.PrivateAddress) : new(Zone.Anywhere, RestsOn.PublicAddress);
    }

    /// <summary>
    /// Bound to one interface: as wide as the widest address of that one. We say what we do not know of an interface whose
    /// addresses nobody told us, except of "lo": that one has loopback in any case.
    /// </summary>
    private static Reached OfInterface(string address, string iface, IReadOnlyList<string> its)
    {
        // Who waits for IPv4 only does not answer on the other ones.
        var family = address is "0.0.0.0" or MappedEverywhere ? its.Where(a => !a.Contains(':')).ToList() : [];
        var widest = (family.Count > 0 ? family : its)
            .Select(a => Of(a, iface))
            .DefaultIfEmpty(
                iface == "lo"
                    ? new(Zone.ThisServer, RestsOn.LoopbackInterface)
                    : new(Zone.Unknown, RestsOn.InterfaceNotRead)
            )
            .MinBy(r => WaysIn.Width(r.Zone));
        return
            widest.RestsOn
                is RestsOn.LoopbackInterface
                    or RestsOn.VpnInterface
                    or RestsOn.ContainerInterface
                    or RestsOn.InterfaceNotRead
            ? widest
            : new(widest.Zone, RestsOn.OneInterface);
    }

    public static bool IsOfVpn(string iface) => VpnInterfaces.Any(iface.StartsWith);

    /// <summary>k3s and other clusters with flannel make these.</summary>
    public static bool IsOfCluster(string iface) => ClustersOwn().IsMatch(iface);

    [GeneratedRegex(@"^(?:cni0|flannel\.[0-9]+)$", RegexOptions.CultureInvariant, 250)]
    private static partial Regex ClustersOwn();

    /// <summary>Only these names prove a network between containers. Anybody can call a bridge "br-lan".</summary>
    [GeneratedRegex(
        @"^(?:docker0|docker_gwbridge|br-[0-9a-f]{12}|cni0|flannel\.[0-9]+|veth.+)$",
        RegexOptions.CultureInvariant,
        250
    )]
    private static partial Regex DockersOwn();
}
