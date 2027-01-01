using System.Net;
using System.Net.NetworkInformation;

namespace Checkup.Outside;

/// <summary>Which addresses are this server's own. Asking one of them does not leave the server, and asking any other does.</summary>
/// <param name="OnCards">What stands on its network cards. null: the system did not tell.</param>
internal sealed record ThisServer(IReadOnlySet<string>? OnCards)
{
    /// <summary>As it is now. .NET reads the list of network cards for it, and with that /etc/resolv.conf and the routes.</summary>
    public static ThisServer Now()
    {
        try
        {
            return new(
                NetworkInterface
                    .GetAllNetworkInterfaces()
                    .SelectMany(card => card.GetIPProperties().UnicastAddresses)
                    .Select(a => Plain(a.Address))
                    .ToHashSet()
            );
        }
        catch (Exception e) when (e is NetworkInformationException or IOException or UnauthorizedAccessException)
        {
            return new((IReadOnlySet<string>?)null);
        }
    }

    /// <summary>False is no proof that it is another server: an address can lead here and stand on no card.</summary>
    public bool Has(IPAddress address) => IPAddress.IsLoopback(address) || OnCards?.Contains(Plain(address)) == true;

    /// <summary>Without the card it is on, and an IPv4 address in IPv6 clothes as the IPv4 one.</summary>
    private static string Plain(IPAddress address) =>
        new IPAddress((address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).GetAddressBytes()).ToString();
}
