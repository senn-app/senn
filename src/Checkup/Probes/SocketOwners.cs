using System.Globalization;
using System.Net;
using System.Runtime.InteropServices;

namespace Checkup.Probes;

/// <summary>
/// Which account opened each open port. The kernel tells it to everybody in /proc/net, for root's ports too, and also
/// where it keeps the name of the program from us.
/// </summary>
internal sealed class SocketOwners
{
    // The states of a socket, from net/tcp_states.h. Of UDP, "closed" is one that is bound and waits for anybody.
    private const string Listens = "0A",
        Waits = "07";

    private readonly ILookup<(string Proto, IPAddress Address, int Port), uint> _all;

    private SocketOwners(IEnumerable<((string, IPAddress, int) Port, uint Account)> all) =>
        _all = all.ToLookup(s => s.Port, s => s.Account);

    public static SocketOwners Read(string root) =>
        new(
            Sees.NumbersOfAccounts(root)
                ? [.. Of(root, "tcp"), .. Of(root, "tcp6"), .. Of(root, "udp"), .. Of(root, "udp6")]
                : []
        );

    /// <summary>More than one when accounts share a port, or have one that ss writes the same. None: we could not read it.</summary>
    public IReadOnlyList<uint> Of(string proto, string address, int port)
    {
        // A program that listens for both families stands under IPv6.
        IPAddress[] places =
            address == "*" ? [IPAddress.IPv6Any, IPAddress.Any]
            : IPAddress.TryParse(address, out var one) ? [one]
            : [];
        return [.. places.SelectMany(a => _all[(proto, a, port)]).Distinct().Order()];
    }

    private static List<((string, IPAddress, int), uint)> Of(string root, string file)
    {
        var (proto, found) = (file[..3], new List<((string, IPAddress, int), uint)>());
        var wanted = proto == "tcp" ? Listens : Waits;
        try
        {
            // number: local remote state queues timer resent account ...
            foreach (var line in File.ReadLines(Path.Combine(root, "proc/net", file)).Skip(1))
            {
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 8 || parts[3] != wanted)
                {
                    // The kernel names those that listen first. A busy server has very many others.
                    if (proto == "tcp" && parts.Length >= 8)
                    {
                        break;
                    }

                    continue;
                }

                if (
                    parts[1].Split(':') is [var address, var number]
                    && AddressOf(address) is { } local
                    && ushort.TryParse(
                        number,
                        NumberStyles.AllowHexSpecifier,
                        CultureInfo.InvariantCulture,
                        out var port
                    )
                    && uint.TryParse(parts[7], NumberStyles.None, CultureInfo.InvariantCulture, out var account)
                )
                {
                    found.Add(((proto, local, port), account));
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Of the ports in this file we say nothing. Half a list could hide that a port has two owners.
            return [];
        }

        return found;
    }

    /// <summary>The kernel writes an address in words of four bytes, each as the number that the processor reads there.</summary>
    private static IPAddress? AddressOf(string hex)
    {
        if (hex.Length is not (8 or 32))
        {
            return null;
        }

        Span<uint> words = stackalloc uint[hex.Length / 8];
        for (var i = 0; i < words.Length; i++)
        {
            if (
                !uint.TryParse(
                    hex.AsSpan(i * 8, 8),
                    NumberStyles.AllowHexSpecifier,
                    CultureInfo.InvariantCulture,
                    out words[i]
                )
            )
            {
                return null;
            }
        }

        return new IPAddress(MemoryMarshal.AsBytes(words));
    }
}
