namespace Checkup.Plugins;

/// <summary>
/// Every plugin there is. A new one gets its line here. None of our other lists is filled from this one: they are whole,
/// whatever is on.
/// </summary>
internal static class PluginList
{
    public const string TerminalName = "terminal",
        FileName = "file";

    public static IReadOnlyList<Plugin> All { get; } =
    [
        new(TerminalName, PluginKind.WayOut, new Label { Sends = Place.Terminal })
        {
            AlwaysThere = true,
            WayOut = given => new Terminal(given.Terminal!),
        },
        new(FileName, PluginKind.WayOut, new Label { Sends = Place.File })
        {
            AlwaysThere = true,
            WayOut = given => new ToFile(given.File!),
        },
        KnownHoles.KnownHoles.Plugin(),
        Hello.Hello.Plugin(Program.Version),
    ];

    public static Plugin? WithProbe(this IReadOnlyList<Plugin> plugins, string probe) =>
        plugins.FirstOrDefault(p => p.Label.Says.Probes.Contains(probe));
}
