using Checkup.Plugins;
using Checkup.Probes;

namespace Checkup.Tests.Support;

/// <summary>Plugins that no Senn has. The look takes over a small probe that we have, with its rules and its commands.</summary>
internal static class MadeUpPlugins
{
    public const string Probe = "host.updates",
        Name = "made-up-look";
    public static readonly string[] Rules = ["R-UPD-01", "R-UPD-02", "R-UPD-03", "R-UPD-04", "R-UPD-05"];

    private static readonly Dictionary<string, string> Sentences = new()
    {
        ["what"] = "looks for waiting updates, in the tests only",
        ["needs.list"] = "a list with the name known.txt in the folder you name",
        ["starts.pro"] = "pro, which may ask Ubuntu's servers. We cannot keep it from that.",
        ["starts.apt"] = "apt, which only reads its own lists here.",
        ["options.deep"] = "look twice",
        ["asks.program"] = "the program it asks",
        ["asks.lists"] = "the folder with its lists",
        ["asks.wait"] = "how long it may take",
    };

    public static Plugin Look { get; } =
        new(
            Name,
            PluginKind.Look,
            new Label
            {
                Needs =
                [
                    new("list", c =>
                        File.Exists(Path.Combine(c.Values.GetValueOrDefault("lists", "/nonexistent"), "known.txt"))
                    )
                    {
                        NamedBy = "lists",
                    },
                ],
                Starts = [new("pro", "pro.updates", "pro.reboot", "pro.unattended"), new("apt", "apt.upgradable")],
                Says = new Says
                {
                    Probes = [Probe],
                    Rules = Rules,
                    Data = [typeof(Updates)],
                },
                Options = ["deep"],
                Asks =
                [
                    new("program", AskKind.File),
                    new("lists", AskKind.Folder),
                    new("wait", AskKind.Seconds)
                    {
                        Least = 5,
                        Most = 60,
                        Usual = 30,
                    },
                ],
            }
        )
        {
            Words = Words(Name, Sentences),
        };

    /// <summary>The same look, on unless somebody turns it off. It needs nothing named.</summary>
    public static Plugin ByItself { get; } =
        Look with
        {
            OnUnlessOff = true,
            Label = Look.Label with { Needs = [], Options = [], Asks = [Look.Label.Asks[2]] },
            Words = Words(
                Name,
                new(Sentences)
                {
                    ["off_when.quiet"] = "the variable SENN_MADE_UP_QUIET is set",
                    ["off_when.no_place"] = "there is no place for its file",
                }
            ),
        };

    /// <summary>It asks somebody outside, who does not exist.</summary>
    public static Plugin Asks { get; } =
        new("made-up-asks", PluginKind.Opinion, new Label { Sends = Place.Address, Hosts = ["asked.example.org"] })
        {
            Words = Words(
                "made-up-asks",
                new() { ["what"] = "asks somebody, in the tests only", ["sends"] = "one word to asked.example.org" }
            ),
        };

    /// <summary>The same as the real list, and the look.</summary>
    public static IReadOnlyList<Plugin> WithLook { get; } = [.. PluginList.All, Look];

    /// <summary>The real list, with this in the place of a way out.</summary>
    public static IReadOnlyList<Plugin> Instead(
        string name,
        Func<Handover, CancellationToken, Task<Arrival>> way,
        TimeSpan? limit = null
    ) =>
        [
            .. PluginList.All.Select(p =>
                p.Name == name ? p with { WayOut = _ => new Way(way), Label = p.Label with { Limit = limit } } : p
            ),
        ];

    private sealed class Way(Func<Handover, CancellationToken, Task<Arrival>> way) : IWayOut
    {
        public Task<Arrival> HandOverAsync(Handover it, CancellationToken ct) => way(it, ct);
    }

    public static Func<string, string?> Words(string name, Dictionary<string, string> sentences) =>
        key =>
            key.StartsWith($"plugin.{name}.", StringComparison.Ordinal)
                ? sentences.GetValueOrDefault(key[$"plugin.{name}.".Length..])
                : null;
}
