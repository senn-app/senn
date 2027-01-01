using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Checkup.Probes;

/// <summary>
/// On which socket files somebody listens. The file of a socket can stay when its program is gone. The kernel tells every
/// account who listens, in /proc/net/unix. The names in there are from whoever opened the socket, and can hold anything, a
/// line break too. So a name counts only when all of it is the one we ask for. With a line break somebody can still write a
/// line of the list and make a dead socket look alive. A line break takes no line out. But the kernel gives the list in
/// parts, and when sockets close in between, a line can be missing.
/// </summary>
internal sealed partial class UnixSockets
{
    /// <summary>
    /// We go by systemd, the first process of most servers, which listens here. A container with a network of its own has a
    /// list of its own, and most run no systemd. In one that does, we take its list for that of the server. Without this
    /// line we cannot tell whose list it is.
    /// </summary>
    private const string OfTheServer = "/run/systemd/private";

    /// <summary>__SO_ACCEPTCON, from linux/net.h: the socket listens.</summary>
    private const int Accepts = 0x10000;

    private readonly HashSet<string> _listening = new(StringComparer.Ordinal);
    private bool _isWhole;

    private UnixSockets() { }

    public static UnixSockets Read(string root)
    {
        try
        {
            using var list = RegularFile.Open(Path.Combine(root, "proc/net/unix"));
            return From(list);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new UnixSockets();
        }
    }

    /// <param name="most">Any account can open very many sockets. After so many bytes we stop.</param>
    internal static UnixSockets From(Stream list, int most = (int)RegularFile.Usual)
    {
        var bytes = new byte[most];
        var length = list.ReadAtLeast(bytes, most, throwOnEndOfStream: false);
        var sockets = new UnixSockets { _isWhole = length < most };

        // One sign for each byte, so that no name turns into another one.
        var lines = Encoding.Latin1.GetString(bytes, 0, length).Split('\n');
        foreach (var line in lines[..^1]) // the last one has no end: it is empty, or cut off
        {
            if (
                Entry().Match(line) is { Success: true } entry
                && (
                    int.Parse(
                        entry.Groups["flags"].ValueSpan,
                        NumberStyles.AllowHexSpecifier,
                        CultureInfo.InvariantCulture
                    ) & Accepts
                ) != 0
            )
            {
                sockets._listening.Add(entry.Groups["path"].Value);
            }
        }

        return sockets;
    }

    /// <summary>null: we have not seen it, and the list is not whole or may not be that of this server.</summary>
    public bool? Listens(string path) =>
        _listening.Contains(path) ? true
        : _isWhole && _listening.Contains(OfTheServer) ? false
        : null;

    // Num RefCount Protocol Flags Type St Inode Path. One without a name ends after the inode.
    [GeneratedRegex(
        @"^[0-9A-Fa-f]+: [0-9A-F]{8} [0-9A-F]{8} (?<flags>[0-9A-F]{8}) [0-9A-F]{4} [0-9A-F]{2} +[0-9]+ (?<path>.+)\z",
        RegexOptions.Singleline | RegexOptions.CultureInvariant,
        250
    )]
    private static partial Regex Entry();
}
