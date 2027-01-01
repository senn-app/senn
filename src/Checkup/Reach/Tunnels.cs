using Checkup.Probes;

namespace Checkup.Reach;

/// <param name="Id">What stands in our files.</param>
/// <param name="Name">What stands in a sentence.</param>
/// <param name="InFull">The name with the program, where the two differ.</param>
/// <param name="Programs">The names it has as a program, as a service and as an image.</param>
internal sealed record Tunnel(string Id, string Name, string InFull, params string[] Programs)
{
    /// <summary>It only calls out and never waits for others, whatever it is set to.</summary>
    public bool OnlyCallsOut { get; init; }
}

/// <summary>
/// Programs that can pass a port on to somewhere else, also one that listens on this server only. We recognise that one
/// is here. Which port it passes on, we cannot see yet.
/// </summary>
internal static class Tunnels
{
    public const string Tailscale = "tailscale";

    /// <summary>The only place that holds the names. The programs that wait for others to come in, like frps, are not in it.</summary>
    private static readonly Tunnel[] Known =
    [
        new("cloudflared", "Cloudflare Tunnel", "Cloudflare Tunnel (cloudflared)", "cloudflared")
        {
            OnlyCallsOut = true,
        },
        new("ngrok", "ngrok", "ngrok", "ngrok", "ngrok-operator") { OnlyCallsOut = true },
        new(Tailscale, "Tailscale", "Tailscale", "tailscaled", "tailscale"),
        // By name only: we know no more about these.
        new("frp", "frp", "frp", "frpc"),
        new("bore", "bore", "bore", "bore"),
        new("zrok", "zrok", "zrok", "zrok", "zrok2"),
        new("rathole", "rathole", "rathole", "rathole"),
        new("chisel", "chisel", "chisel", "chisel"),
    ];

    /// <summary>The ids of those we saw, in the order of the table.</summary>
    public static IReadOnlyList<string> Seen(IReadOnlyList<Observation> observations) =>
        [.. Places(observations).Select(p => p.Id)];

    /// <summary>The same, and to what each of them gets. One that runs on the server and in a container too gets to more.</summary>
    internal static IReadOnlyList<(string Id, Reaches Reaches)> Places(IReadOnlyList<Observation> observations)
    {
        static IEnumerable<(string?, Reaches)> Here(IEnumerable<string?> ids) =>
            ids.Select(id => (id, Reaches.Everything));
        var seen = observations
            .SelectMany(o =>
                o.Data switch
                {
                    // Only Tailscale makes this interface. The system names it to everybody, and the program only to root.
                    Listeners l => Here(
                        l.Items.Select(i =>
                            i.Iface.StartsWith("tailscale", StringComparison.Ordinal) ? Tailscale : OfProgram(i.Process)
                        )
                    ),
                    Basics b => Here(b.TunnelUnits),
                    DockerState d => d
                        .Containers.Where(c => c.State is "running" or "restarting")
                        .Select(c => (OfImage(c.Image), NotRead.OfContainer(c))),
                    KubeState k => k.Workloads.SelectMany(w =>
                        w.Containers.SelectMany(c => c.EachSetup())
                            .Where(c => c.Runs)
                            .Select(c => (OfImage(c.Image), NotRead.OfWorkload(w)))
                    ),
                    _ => [],
                }
            )
            .Where(s => s.Item1 is not null)
            .ToLookup(s => s.Item1!, s => s.Item2);
        return [.. Known.Where(t => seen.Contains(t.Id)).Select(t => (t.Id, seen[t.Id].Min()))];
    }

    public static IEnumerable<Tunnel> Of(IReadOnlyList<string> ids) => Known.Where(t => ids.Contains(t.Id));

    /// <summary>"ngrok or Tailscale".</summary>
    public static string Names(IReadOnlyList<string> ids) => Either(Of(ids).Select(t => t.Name));

    public static string Either(IEnumerable<string> names) => string.Join(" or ", names);

    /// <summary>The whole name counts. "cloudflared-exporter" is another program.</summary>
    public static string? OfProgram(string name) => Known.FirstOrDefault(t => t.Programs.Contains(name))?.Id;

    /// <summary>
    /// The UDP port by which a tunnel program reaches its other end. The system picked its number, and nobody comes in
    /// there. A number of the program's own choice may be a door, and so may every port of a program that can wait for
    /// others. We know the program by its name alone, so the port is written down and only the question is left out.
    /// </summary>
    public static bool IsOwnWayOut(string proto, int port, string program, PortRange? handedOut) =>
        Rules.Picked.Is(proto, port, handedOut) && Known.Any(t => t.OnlyCallsOut && t.Programs.Contains(program));

    /// <summary>The names of the programs that we saw with such a port.</summary>
    public static IReadOnlyList<string> WithOwnWayOut(IReadOnlyList<Observation> observations) =>
        [
            .. observations
                .Select(o => o.Data)
                .OfType<Listeners>()
                .SelectMany(l => l.Items.Where(i => IsOwnWayOut(i.Proto, i.Port, i.Process, l.HandedOut)))
                .Select(i => i.Process)
                .Distinct(),
        ];

    /// <summary>"cloudflared.service" and "cloudflared@shop.service".</summary>
    public static string? OfService(string unit) => ServiceName(unit) is { } name ? OfProgram(name) : null;

    internal static string? ServiceName(string unit) =>
        unit.EndsWith(".service", StringComparison.Ordinal) ? unit[..^".service".Length].Split('@')[0] : null;

    /// <summary>The last part of "registry.example.org:5000/cloudflare/cloudflared:1@sha256:01", without version and digest.</summary>
    internal static string ImageName(string image) => image.Split('@')[0].Split('/')[^1].Split(':')[0];

    private static string? OfImage(string image) => OfProgram(ImageName(image));
}
