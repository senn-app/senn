using System.Text.Json.Serialization;

namespace Checkup.Plugins;

/// <summary>What plugins.json holds: what somebody turned on, with what they chose for it, and what they turned off.</summary>
public sealed record PluginSettings(IReadOnlyDictionary<string, PluginChoice> On)
{
    internal static readonly PluginSettings None = new(new Dictionary<string, PluginChoice>());

    /// <summary>
    /// Stands among those that are off when we could not tell whether somebody had turned something off. Then everything
    /// that is on by itself is off until somebody turns it on, also what only a later version of Senn has.
    /// </summary>
    internal const string InDoubt = "*";

    /// <summary>
    /// Only names, and InDoubt. One that we do not have stays: another version of Senn may have it, and the decision is
    /// still theirs. Only "plugin on" takes one out. null: none.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Off { get; init; }

    internal bool IsOff(string name) => Off?.Contains(name) == true;

    /// <summary>It would be on by itself, and we cannot tell whether that is what they want.</summary>
    internal bool IsInDoubt(Plugin plugin) => plugin.OnUnlessOff && IsOff(InDoubt) && !On.ContainsKey(plugin.Name);

    internal PluginSettings With(string name, PluginChoice choice) =>
        new(new Dictionary<string, PluginChoice>(On) { [name] = choice }) { Off = Names(Off?.Where(o => o != name)) };

    /// <summary>Written down for every plugin. A later version may start it another way, and then the no is there.</summary>
    internal PluginSettings Without(string name) =>
        new(On.Where(p => p.Key != name).ToDictionary()) { Off = Names([.. Off ?? [], name]) };

    /// <summary>
    /// Others could have changed these. They cannot write in our name, but they can take the file away, or put an older one
    /// of ours back. So an "on" from before no longer shows that nobody turned it off since.
    /// </summary>
    internal PluginSettings Doubted(IReadOnlyList<Plugin> plugins)
    {
        bool NeedsTurningOn(string name) => plugins.Any(p => p.Name == name && !p.OnUnlessOff);
        bool IsOnByItself(string name) => plugins.Any(p => p.Name == name && p.OnUnlessOff);
        return new(On.Where(p => !IsOnByItself(p.Key)).ToDictionary())
        {
            Off = Names([.. Off ?? [], .. On.Keys.Where(n => !NeedsTurningOn(n) && !IsOnByItself(n)), InDoubt]),
        };
    }

    /// <summary>After settings that we could not use, with every off that could still be read in them.</summary>
    internal static PluginSettings StartOver(IEnumerable<string> off) => None with { Off = Names([.. off, InDoubt]) };

    private static string[]? Names(IEnumerable<string>? names) =>
        names?.Distinct().ToArray() is { Length: > 0 } some ? some : null;

    /// <summary>Whether what is on is only what we have. Somebody may have changed the file, or another version wrote it.</summary>
    internal bool Fits(IReadOnlyList<Plugin> plugins) =>
        On is not null
        && On.All(on =>
            plugins.FirstOrDefault(p => p.Name == on.Key) is { AlwaysThere: false, Label: var label }
            && on.Value is { Options: { } options, Values: { } values, Kept: { } kept }
            && kept.Values.All(v => v is not null)
            && options.All(label.Options.Contains)
            && values.Keys.All(k => label.Asks.Any(a => a.Id == k))
            && label.Asks.All(a => values.TryGetValue(a.Id, out var value) ? a.Fits(value) : a.Kind == AskKind.Seconds)
        );

    internal bool IsSameAs(PluginSettings? other) =>
        other is not null
        && (Off ?? []).SequenceEqual(other.Off ?? [])
        && On.Count == other.On.Count
        && On.All(on =>
            other.On.TryGetValue(on.Key, out var it)
            && it.Options.SequenceEqual(on.Value.Options)
            && it.Values.Count == on.Value.Values.Count
            && on.Value.Values.All(v => it.Values.GetValueOrDefault(v.Key) == v.Value)
            && it.Kept.Count == on.Value.Kept.Count
            && on.Value.Kept.All(k => it.Kept.GetValueOrDefault(k.Key) == k.Value)
        );
}

/// <summary>What is on for one visit. When the settings are there and we may not use them, everything that needs turning on is off.</summary>
/// <param name="Unusable">The key of the sentence that says why. null: all is well, also when there are no settings.</param>
internal sealed record Switches(PluginSettings Settings, string? Unusable)
{
    /// <summary>The field in the file that made it unusable.</summary>
    public string? Field { get; init; }

    /// <summary>Plugins that are on and do not run now, each with the file or folder it was given and that we may not use.</summary>
    public IReadOnlyDictionary<string, OpenPath> Open { get; init; } = new Dictionary<string, OpenPath>();

    /// <summary>Plugins that would be on and are off by themselves, each with the reason in words.</summary>
    public IReadOnlyDictionary<string, string> OffNow { get; init; } = new Dictionary<string, string>();

    public bool Runs(Plugin plugin) => IsOn(plugin) && !Open.ContainsKey(plugin.Name);

    public bool IsOn(Plugin plugin) =>
        plugin.AlwaysThere || Wanted(plugin) && Unusable is null && !OffNow.ContainsKey(plugin.Name);

    /// <summary>By what somebody chose, or did not choose.</summary>
    public bool Wanted(Plugin plugin) =>
        !Settings.IsOff(plugin.Name) && (plugin.OnUnlessOff || Settings.On.ContainsKey(plugin.Name));

    /// <summary>It is on, and nobody said so.</summary>
    public bool IsOnByItself(Plugin plugin) =>
        plugin.OnUnlessOff && IsOn(plugin) && !Settings.On.ContainsKey(plugin.Name);

    public PluginChoice ChoiceOf(Plugin plugin) =>
        Settings.On.GetValueOrDefault(plugin.Name)
        ?? (IsOnByItself(plugin) ? PluginChoice.UsualOf(plugin.Label) : PluginChoice.None);
}
