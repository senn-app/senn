using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Checkup.Reach;
using Checkup.Redact;
using Checkup.Rules;
using Checkup.Run;

namespace Checkup.Probes;

public sealed record Listener(string Proto, string Addr, int Port, string Iface, string Process, int Pid) // Process "" when not visible
{
    /// <summary>The account that opened the port, as the kernel tells everybody. A program can work as another one since. null: we could not read it, or several did.</summary>
    public uint? SocketUid { get; init; }

    /// <summary>The name of that account. null: it is root, it has none here, or we could not read whose the number is.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SocketAccount { get; init; }

    /// <summary>All accounts that opened the port, when there are several. null: there are not.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<Opener>? SharedBy { get; init; }

    /// <summary>Whoever opened the port, as far as we know it. Never empty.</summary>
    [JsonIgnore]
    public IReadOnlyList<Opener> Openers => SharedBy ?? [new(SocketUid, SocketAccount)];

    /// <summary>Root alone opened the port, as Docker does, or we could not read who did.</summary>
    [JsonIgnore]
    public bool CanBeRoots => Openers is [{ Uid: null or 0 }];

    /// <summary>
    /// Only the helper of Docker, by its name and by who opened the port. Anybody can call a program like that, but not open
    /// the port as root.
    /// </summary>
    [JsonIgnore]
    public bool IsDockersHelper => Process == RuleTable.DockersHelper && CanBeRoots;

    /// <summary>
    /// What we call a program that is there and whose name we cannot read. It stands where the name would, so nobody takes
    /// the port for one without a program. No program has such a name: Linux cuts them at 15 signs.
    /// </summary>
    internal const string Unread = "a program with a name that we cannot read";
}

/// <param name="Uid">null: we could not read it.</param>
/// <param name="Account">Its name, as in <see cref="Listener.SocketAccount"/>.</param>
public sealed record Opener(uint? Uid, string? Account);

/// <param name="OwnersVisible">Of every port we know which program holds it, or that none does.</param>
public sealed record Listeners(IReadOnlyList<Listener> Items, bool OwnersVisible) : ProbeData
{
    /// <summary>The network interfaces that a program is bound to, and those of a cluster or a VPN, with the addresses they have.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Interfaces { get; init; } =
        new Dictionary<string, IReadOnlyList<string>>();

    /// <summary>Whether any network interface has a public IPv4 address of this server. null when we saw no address but loopback: then we did not read them.</summary>
    public bool? HasPublicIPv4 { get; init; }

    /// <summary>The numbers that the system hands out to whoever asks for no number of its own. null: we could not read them.</summary>
    public PortRange? HandedOut { get; init; }

    /// <summary>Nothing keeps the programs of others from us. So a port without one is probably the kernel's own. A program that wants to hide still can.</summary>
    public bool SeesEveryProgram { get; init; }

    /// <summary>We read what the accounts of the server are called. In a container we cannot tell whose list we read, and an account has a number alone.</summary>
    [JsonIgnore]
    public bool NamesAccounts { get; init; }

    /// <summary>The network devices of the kernel that hold a port by themselves. One that is down holds none, and is not here. null: we could not read them, which is not the same as none.</summary>
    public IReadOnlyList<Device>? Devices { get; init; }

    internal IReadOnlyList<string> AddressesOf(string iface) => Interfaces.GetValueOrDefault(iface, []);
}

public sealed record PortRange(int First, int Last)
{
    internal bool Has(int port) => port >= First && port <= Last;
}

/// <param name="Kind">"vxlan" or "wireguard", as the kernel calls it.</param>
public sealed record Device(string Name, string Kind);

/// <summary>What listens on the network, from ss.</summary>
internal sealed partial class HostListeners(Func<IReadOnlyDictionary<string, string>> localAddresses) : IProbe
{
    /// <summary>The kernel hands out no port below this one, whatever stands in its file.</summary>
    private const int FirstForEverybody = 1024;

    public HostListeners()
        : this(LocalAddresses) { }

    private const string FindOut = "To find out why, run ss -Htlnp by hand and see what it answers.",
        // A server where nothing listens gets the same sentence: from here the two look alike.
        NamedNothing = "ss named nothing that listens, and we cannot tell whether that is so";

    public string Id => "host.listeners";
    public string Title => "What listens on the network, and which program holds it";

    public async Task<Observation> RunAsync(ProbeEnv env, CancellationToken ct)
    {
        var interfaces = localAddresses();
        var items = new List<Listener>();
        var gaps = new List<Gap>();
        var unread = 0;
        Observation Failed(string why) => new(Id, Sight.Failed, why, FindOut, env.Clock.GetUtcNow(), null);
        foreach (var (command, proto) in new[] { ("ss.tcp", "tcp"), ("ss.udp", "udp") })
        {
            var result = await env.Runner.RunAsync(new CommandId(command), ct);
            var (sight, why) = SightOf.Result(result, "ss");
            if (sight != Sight.Seen)
            {
                var unlock = result.Way
                    ?? (
                        sight == Sight.ToolMissing
                            ? "To see it, install the package iproute2, which brings ss."
                            : FindOut
                    );
                return new Observation(Id, sight, why, unlock, env.Clock.GetUtcNow(), null);
            }
            var (found, dropped) = ParseAll(result, proto, interfaces);
            items.AddRange(found);
            unread += dropped;
            // Whoever reads the note came in over a tcp port, so that none is there is hard to believe. For udp it is not.
            if (result.StderrHead.Trim() != "" || proto == "tcp" && found.Count + dropped == 0)
            {
                gaps.Add(
                    new Gap(
                        $"what listens with {proto}",
                        found.Count + dropped == 0
                            ? NamedNothing
                            : "ss complained while it answered, so something may be missing",
                        "R-REACH-01",
                        "R-REACH-02"
                    )
                    {
                        Subjects = [proto + "/*"],
                        Unlock = FindOut,
                    }
                );
            }
        }
        if (items.Count == 0)
        {
            return Failed(unread > 0 ? "ss gave an answer we could not read" : NamedNothing);
        }

        if (unread > 0)
        {
            gaps.Add(
                new Gap("some listeners", SightOf.UnreadLines(unread, "ss"), "R-REACH-01", "R-REACH-02")
                {
                    Lines = unread,
                }
            );
        }

        var owners = SocketOwners.Read(env.Root);
        // One line per worker process is still one listener.
        var nameOf = Sees.NamesOfAccounts(env.Root);
        items =
        [
            .. items
                .Distinct()
                .Select(i =>
                    owners
                        .Of(i.Proto, i.Addr, i.Port)
                        .Select(uid => new Opener(uid, uid == 0 ? null : nameOf?.Invoke(uid)))
                        .ToList() switch
                    {
                        [] => i,
                        [var one] => i with { SocketUid = one.Uid, SocketAccount = one.Account },
                        var all => i with { SharedBy = all },
                    }
                ),
        ];
        var seesEveryProgram = Sees.EveryProgram(env.Root);
        return new Observation(
            Id,
            Sight.Seen,
            null,
            null,
            env.Clock.GetUtcNow(),
            new Listeners(
                items,
                items.All(i => i.Process != Listener.Unread) && (seesEveryProgram || items.All(i => i.Process != ""))
            )
            {
                Interfaces = interfaces
                    .GroupBy(i => i.Value, i => i.Key)
                    .Where(g =>
                        Zones.IsOfCluster(g.Key)
                        || Zones.IsOfVpn(g.Key)
                        || items.Any(i => i.Iface == g.Key && Zones.IsEverywhere(i.Addr))
                    )
                    .OrderBy(g => g.Key, StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, IReadOnlyList<string> (g) => [.. g]),
                HasPublicIPv4 = interfaces.Keys.All(a => Zones.Of(a, "").Zone == Zone.ThisServer)
                    ? null
                    : interfaces.Any(i => Zones.IsPublicIPv4(i.Key, i.Value)),
                HandedOut = await RangeAsync(env.Root, ct),
                SeesEveryProgram = seesEveryProgram,
                NamesAccounts = nameOf is not null,
                Devices = DevicesOf(env.Root),
            }
        )
        {
            Gaps = gaps,
        };
    }

    private static async Task<PortRange?> RangeAsync(string root, CancellationToken ct)
    {
        try
        {
            var text = await File.ReadAllTextAsync(Path.Combine(root, "proc/sys/net/ipv4/ip_local_port_range"), ct);
            return
                text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) is [var from, var to]
                && ushort.TryParse(from, out var first)
                && ushort.TryParse(to, out var last)
                && first >= FirstForEverybody
                && first <= last
                ? new PortRange(first, last)
                : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Everybody may read what kind a device is, and whether it is up. Which port it holds, nobody tells us. One that is down holds none. null: we could not read all of them.</summary>
    private static List<Device>? DevicesOf(string root)
    {
        try
        {
            var found = new List<Device>();
            foreach (var device in Directory.EnumerateDirectories(Path.Combine(root, "sys/class/net")))
            {
                if (KindOf(device) is not { } kind)
                {
                    // It can go away while we look. If it is still there, it may be one of those we ask for.
                    if (Directory.Exists(device))
                    {
                        return null;
                    }
                }
                else if (kind is "vxlan" or "wireguard" && !IsDown(device))
                {
                    found.Add(new Device(Path.GetFileName(device), kind));
                }
            }

            return [.. found.OrderBy(d => d.Name, StringComparer.Ordinal)];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The first of the flags is "up". When we cannot read them, nothing says that it is down.</summary>
    private static bool IsDown(string device)
    {
        try
        {
            var flags = File.ReadAllText(Path.Combine(device, "flags")).Trim();
            return flags.StartsWith("0x", StringComparison.Ordinal)
                && uint.TryParse(
                    flags.AsSpan(2),
                    NumberStyles.AllowHexSpecifier,
                    CultureInfo.InvariantCulture,
                    out var on
                )
                && (on & 1) == 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>"" for one that says nothing of its kind, as a network card. null: we could not read it.</summary>
    private static string? KindOf(string device)
    {
        const string kind = "DEVTYPE=";
        try
        {
            return File.ReadLines(Path.Combine(device, "uevent"))
                .FirstOrDefault(l => l.StartsWith(kind, StringComparison.Ordinal))
                ?[kind.Length..]
                ?? "";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static (List<Listener> Items, int Unread) ParseAll(
        RunResult result,
        string proto,
        IReadOnlyDictionary<string, string> interfaces
    )
    {
        // One sign for each byte. Linux counts the bytes of a name, and it need not be text at all.
        var lines = Encoding
            .Latin1.GetString(result.Stdout.Span)
            .Split('\n')
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .Select(line => Parse(line, proto, interfaces))
            .ToList();
        return ([.. lines.OfType<Listener>()], lines.Count(l => l is null));
    }

    private static Listener? Parse(string line, string proto, IReadOnlyDictionary<string, string> interfaces)
    {
        // A name can hold a line break, so a line can be one that a program wrote. It has 15 bytes for that, or more pieces
        // of 15 when several programs share a port. That is not enough for a line that fits here from its beginning on.
        if (Port().Match(line) is not { Success: true } it || !ushort.TryParse(it.Groups["port"].Value, out var port))
        {
            return null;
        }

        var address = it.Groups["address"].Value;
        var iface = "";
        if (address.IndexOf('%') is var percent and >= 0)
        {
            iface = Text(address[(percent + 1)..].Trim(']'));
            address = address[..percent];
        }
        address = address.Trim('[', ']');
        if (address != "*" && !IPAddress.TryParse(address, out _))
        {
            return null;
        }

        if (iface == "")
        {
            iface = interfaces.GetValueOrDefault(address, "");
        }

        var (program, pid) = HolderIn(it.Groups["rest"].Value.TrimEnd(' '));
        return new Listener(proto, address, port, iface, program, pid);
    }

    /// <summary>
    /// The first program of users:(("name",pid=1,fd=2),("name",pid=3,fd=4)). ss before 7.4 writes a name as it is, also with
    /// a quote sign or a line break in it. So a name counts only when all of it fits, to the end of the line. When it does
    /// not, somebody holds the port all the same, and that is never "no program".
    /// </summary>
    private static (string Program, int Pid) HolderIn(string rest)
    {
        const string start = "users:(";
        if (!rest.StartsWith(start + "(", StringComparison.Ordinal))
        {
            return ("", 0);
        }

        Match? first = null;
        for (var at = start.Length; ; at++)
        {
            var one = Holder().Match(rest, at);
            at += one.Length;
            if (!one.Success || at >= rest.Length)
            {
                break;
            }

            first ??= one;
            if (rest[at] == ',')
            {
                continue;
            }

            // Of a name with nothing in it that a person can see, no sentence could be made.
            return rest.AsSpan(at) is ")" && Text(first.Groups[1].Value) is var name && PlainText.Name(name) != ""
                ? (name, int.Parse(first.Groups[2].Value, CultureInfo.InvariantCulture))
                : (Listener.Unread, 0);
        }

        return (Listener.Unread, 0);
    }

    private static string Text(string bytes) => Encoding.UTF8.GetString(Encoding.Latin1.GetBytes(bytes));

    private static Dictionary<string, string> LocalAddresses()
    {
        var found = new Dictionary<string, string>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            foreach (var address in nic.GetIPProperties().UnicastAddresses)
            {
                found.TryAdd(address.Address.ToString().Split('%')[0], nic.Name);
            }
        }

        return found;
    }

    /// <summary>State Recv-Q Send-Q Local:Port Peer:Port, and what comes after it.</summary>
    [GeneratedRegex(
        @"^(?:LISTEN|UNCONN) +[0-9]+ +[0-9]+ +(?<address>[^ ""]+):(?<port>[0-9]{1,5}) +[^ ""]+(?: +(?<rest>.*))?$",
        RegexOptions.Singleline,
        250
    )]
    private static partial Regex Port();

    [GeneratedRegex(@"\G\(""([^""]{1,15})"",pid=([0-9]{1,9}),fd=[0-9]{1,9}\)", RegexOptions.None, 250)]
    private static partial Regex Holder();
}
