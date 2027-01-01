using System.Text.Json;
using Checkup.Json;
using Checkup.Notes;
using Checkup.Plugins;
using Checkup.Probes;
using Checkup.Run;

namespace Checkup.Records;

/// <summary>
/// Which plugins are on. No file before the first visit: as Senn comes. That visit writes one, so when there is none later,
/// somebody took it away, and we are in doubt. An off that somebody typed is never lost here: the file is replaced and
/// never deleted, and whoever starts over takes every off along. Else a visit writes only one thing in it, that we are in doubt.
/// </summary>
public sealed partial class RecordStore
{
    private const string PluginsName = "plugins.json",
        PluginTry = "plugin-try.jsonl";

    /// <summary>There when somebody typed an off and we could not write it down. It is empty, because that still fits on a full disk.</summary>
    private const string DoubtName = "plugins.doubt";

    private string DoubtFile => Path.Combine(_folder, DoubtName);

    internal string PluginsFile => Path.GetFullPath(Path.Combine(_folder, PluginsName));

    /// <summary>Settings that others can change count for nothing: they say what runs, and with which files.</summary>
    /// <param name="variable">One of the environment. null: the real one.</param>
    internal Switches LoadPluginSettings(IReadOnlyList<Plugin> plugins, Func<string, string?>? variable = null)
    {
        // The mark first. Whoever saves writes the doubt down and then takes the mark away, so one of the two is always seen.
        var inDoubt = _doubtNotWritten || Path.Exists(DoubtFile);
        var switches = ReadPluginSettings(plugins);
        if (inDoubt)
        {
            switches = switches with { Settings = switches.Settings.Doubted(plugins) };
        }

        var around = new Around(variable ?? Environment.GetEnvironmentVariable, new Lazy<bool>(CanKeep));
        return switches with
        {
            OffNow = (
                from plugin in plugins
                where !plugin.AlwaysThere && switches.Wanted(plugin)
                let why = WhyOff(plugin, switches, around)
                where why is not null
                select (plugin.Name, why)
            ).ToDictionary(p => p.Name, p => p.why),
        };
    }

    /// <summary>null: nothing turns it off. A plugin that is on by itself is off wherever we could not remember that somebody turned it off.</summary>
    private static string? WhyOff(Plugin plugin, Switches switches, Around around)
    {
        static bool IsSo(Plugin plugin, OffWhen it, Around around)
        {
            try
            {
                return Asker.Of(plugin).Run(() => it.IsSo(around)); // its code, so it runs in its name
            }
            catch (Exception)
            {
                return true;
            }
        }
        return plugin.Label.OffWhen.FirstOrDefault(o => IsSo(plugin, o, around)) is { } own
                ? plugin.Say("off_when." + own.Key)
            : !plugin.OnUnlessOff ? null
            : switches.Unusable is not null || !around.CanKeep ? Wording.Say("plugin.cannot_keep")
            : switches.Settings.IsInDoubt(plugin)
                ? Wording.Say("plugin.in_doubt", ("name", plugin.Name), ("program", Brand.Name))
            : null;
    }

    /// <summary>
    /// Whether we could write something down in here that only we can change. It is tried in the folder, because its owner and
    /// its mode do not say that the disk is full. A folder that is not there yet is not made for a question, and nothing is
    /// written above it. Then we go by whether we may make it there and whether there is room, and whoever makes it tries.
    /// </summary>
    private bool CanKeep()
    {
        try
        {
            switch (OnlyOurs.Walk(_folder))
            {
                case OnlyOurs.Way.Ours(_, { IsFolder: true }):
                    if (!FolderLock.Works(_folder))
                    {
                        return false;
                    }

                    OwnFiles.TryIn(_folder, OwnFiles.SmallestRoom);
                    return true;
                case OnlyOurs.Way.NotThere(var above):
                    const int writeAndEnter = 3; // W_OK, X_OK
                    return Libc.access(above, writeAndEnter) == 0 && RoomIn(above) >= OwnFiles.SmallestRoom;
                default:
                    return false;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private Switches ReadPluginSettings(IReadOnlyList<Plugin> plugins)
    {
        static Switches No(string why, string? field = null) =>
            new(PluginSettings.None, "plugin." + why) { Field = field };
        if (HasLostSettings)
        {
            return new Switches(PluginSettings.None.Doubted(plugins), null);
        }

        if (!Path.Exists(PluginsFile))
        {
            return new Switches(PluginSettings.None, null);
        }

        if (WhoCanChange(PluginsFile) is { } who)
        {
            // Where nobody turned anything on, nothing is lost that we would have to say. What we wrote there is only that we are in doubt.
            return
                who is "plugin.open_itself" or "plugin.open_link" && OursInAnOpenFolder() is { On.Count: 0 } nothingOn
                ? new Switches(nothingOn.Doubted(plugins), null)
                : new Switches(PluginSettings.None, who);
        }

        var (settings, field) = Parse();
        return settings is null ? No(field is null ? "unusable_damaged" : "unusable_field", field)
            : settings.Fits(plugins) ? new Switches(settings, null) { Open = OpenToOthers(settings, plugins) }
            : No("unusable_unknown");
    }

    /// <summary>
    /// There is something of ours here, and no settings. Another account could have taken them away while the folder was open to
    /// it, and an off with them, and the visits too. Everything else is asked first: the settings are written before the first
    /// of it, by another one of us maybe.
    /// </summary>
    private bool HasLostSettings
    {
        get
        {
            try
            {
                MustSee();
                return KnownNames.Any(name => name != PluginsName && Path.Exists(Path.Combine(_folder, name)))
                    && !Path.Exists(PluginsFile);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return true; // we may not look what is there
            }
        }
    }

    /// <summary>The key of the words for it. null: only we. When another one of us replaces the file while we look, we cannot tell, and look again.</summary>
    private static string? WhoCanChange(string path)
    {
        for (var i = 0; ; i++)
        {
            if (OpenPath.Of(path) is not { Why: var why })
            {
                return null;
            }

            if (why is not ("plugin.open_unclear" or "plugin.open_nowhere") || i == 20)
            {
                return why;
            }

            Thread.Sleep(5);
        }
    }

    /// <summary>What the file says, whoever could change it. null: nobody can read it, or it has a field that we do not understand.</summary>
    private (PluginSettings? Settings, string? Field) Parse()
    {
        try
        {
            var bytes = RegularFile.ReadBytes(PluginsFile);
            using (var json = JsonDocument.Parse(bytes))
            {
                if (Strange(json.RootElement) is { } field)
                {
                    return (null, field);
                }
            }

            var settings = JsonSerializer.Deserialize(bytes, CheckupJson.Default.PluginSettings);
            return (settings?.Off?.Contains(null!) == true ? null : settings, null);
        }
        catch (Exception e) when (IsNotReadable(e))
        {
            return (null, null);
        }
    }

    /// <summary>The first field that we do not know, or that is there twice. Somebody may have wanted to say off with it.</summary>
    private static string? Strange(JsonElement settings)
    {
        static string? In(JsonElement it, params string[] known)
        {
            if (it.ValueKind != JsonValueKind.Object)
            {
                return null; // said by whoever reads it
            }

            var left = known.ToList();
            return it.EnumerateObject().Select(p => p.Name).FirstOrDefault(name => !left.Remove(name));
        }
        return In(settings, "on", "off")
            ?? (
                settings.ValueKind == JsonValueKind.Object
                && settings.TryGetProperty("on", out var on)
                && on.ValueKind == JsonValueKind.Object
                    ? on.EnumerateObject()
                        .Select(p => In(p.Value, "options", "values", "kept"))
                        .FirstOrDefault(f => f is not null)
                    : null
            );
    }

    /// <summary>Every off in a file that we cannot use, up to where it can be read. Better one too many than one too few.</summary>
    private List<string> OffsLeft()
    {
        var found = new List<string>();
        try
        {
            var json = new Utf8JsonReader(RegularFile.ReadBytes(PluginsFile));
            var (field, inside) = ("", false);
            while (json.Read())
            {
                if (json.CurrentDepth == 1 && json.TokenType == JsonTokenType.PropertyName)
                {
                    field = json.GetString()!;
                }
                else if (json.CurrentDepth == 1)
                {
                    inside =
                        json.TokenType == JsonTokenType.StartArray
                        && field.Equals("off", StringComparison.OrdinalIgnoreCase);
                }
                else if (inside && json.CurrentDepth == 2 && json.TokenType == JsonTokenType.String)
                {
                    found.Add(json.GetString()!);
                }
            }
        }
        catch (Exception e) when (IsNotReadable(e))
        {
            // Then this is all there is.
        }
        return found;
    }

    /// <summary>Asked each time. What was ours when the plugin was turned on may be a link that leads elsewhere now.</summary>
    private static Dictionary<string, OpenPath> OpenToOthers(PluginSettings settings, IReadOnlyList<Plugin> plugins) =>
        (
            from plugin in plugins
            where settings.On.ContainsKey(plugin.Name)
            let open = plugin
                .Label.Asks.Where(a => a.Kind != AskKind.Seconds)
                .Select(a => a.Open(settings.On[plugin.Name].Values[a.Id]))
                .FirstOrDefault(o => o is not null)
            where open is not null
            select (plugin.Name, open)
        ).ToDictionary(p => p.Name, p => p.open);

    /// <summary>
    /// Reads, changes and saves while nobody else of us does. Where others can change the folder, only an off is written: it
    /// can do no harm, and it is there when the folder is closed.
    /// </summary>
    /// <param name="change">What the command makes of the settings.</param>
    /// <param name="isOff">Whether that is an off.</param>
    /// <returns>What was there before, and the key of the words for why the change does not count. null: it does. When the disk takes nothing, an IOException or an UnauthorizedAccessException.</returns>
    internal (Switches Before, string? Open) ChangePluginSettings(
        IReadOnlyList<Plugin> plugins,
        Func<PluginSettings, PluginSettings> change,
        bool isOff
    )
    {
        try
        {
            return Change(plugins, change, isOff);
        }
        catch (Exception e) when (isOff && e is (IOException or UnauthorizedAccessException))
        {
            MarkDoubt();
            throw;
        }
    }

    /// <summary>What a plugin started when it was last turned on or tried. It belongs to no visit.</summary>
    internal void SavePluginTrail(ReadOnlyMemory<byte> trail)
    {
        if (trail.Length > 0)
        {
            BeginSettings();
            Write(Path.Combine(_folder, PluginTry), trail.Span);
        }
    }

    /// <summary>What is in the one file of this plugin. null: there is none. Empty: we cannot read it.</summary>
    internal byte[]? ReadFileOf(Plugin plugin)
    {
        var path = Path.Combine(_folder, plugin.Label.Says.Files.Single());
        try
        {
            return Path.Exists(path) || !CanLookInside() ? RegularFile.ReadBytes(path) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>
    /// Changes the one file of a plugin while nobody else of us changes anything, and only while the plugin is on. So an off
    /// that somebody typed a moment ago counts, and of two visits at once only the first changes what was there before. A visit
    /// does not wait for this: when another one has the folder, "change" still sees the file, and nothing is written.
    /// </summary>
    /// <param name="change">Gets what ReadFileOf says. null: nothing is to be written.</param>
    /// <returns>Whether it is written down now.</returns>
    internal bool ChangeFileOf(Plugin plugin, IReadOnlyList<Plugin> plugins, Func<byte[]?, byte[]?> change)
    {
        try
        {
            using var alone = FolderLock.TakeNow(_folder);
            if (alone is null)
            {
                change(ReadFileOf(plugin));
                return false;
            }
            if (!LoadPluginSettings(plugins).Runs(plugin) || change(ReadFileOf(plugin)) is not { } content)
            {
                return false;
            }

            Write(Path.Combine(_folder, plugin.Label.Says.Files.Single()), content);
            return ReadFileOf(plugin) is { } written && written.AsSpan().SequenceEqual(content);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>False when nothing at all can be kept here.</summary>
    private bool MarkDoubt()
    {
        try
        {
            Write(DoubtFile, []);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Whether it is written down that it is off, or that we are in doubt about it. Then it is off until somebody turns it on.</summary>
    internal bool StaysOff(Plugin plugin) =>
        plugin.OnUnlessOff && Path.Exists(DoubtFile)
        || Path.Exists(PluginsFile)
            && WhoCanChange(PluginsFile) is null
            && Parse().Settings is { On: not null } settings
            && (settings.IsOff(plugin.Name) || settings.IsInDoubt(plugin));

    /// <summary>Whether we can see what is in the folder. Otherwise "no settings" only means that we do not see them.</summary>
    internal bool CanLookInside() => DataFolder.CanLookInside(_folder);

    private (Switches Before, string? Open) Change(
        IReadOnlyList<Plugin> plugins,
        Func<PluginSettings, PluginSettings> change,
        bool isOff
    )
    {
        OwnFiles.MakeDataFolder(_folder);
        using var alone = FolderLock.Take(_folder);
        var marked = Path.Exists(DoubtFile);
        var before = LoadPluginSettings(plugins);
        if (WhoCanChange(Path.GetFullPath(_folder)) is { } open)
        {
            var doubted =
                OursInAnOpenFolder() is { } it ? it.Doubted(plugins)
                : isOff ? PluginSettings.StartOver(OffsLeft())
                : null;
            if (doubted is not null)
            {
                SavePluginSettings(isOff ? change(doubted) : doubted);
            }

            return (before, open);
        }
        var after = change(before.Unusable is null ? before.Settings : PluginSettings.StartOver(OffsLeft()));
        if (before.Unusable is not null || marked || !after.IsSameAs(before.Settings))
        {
            SavePluginSettings(after, marked);
        }

        return ReadPluginSettings(plugins) is { Unusable: null, Settings: var saved } && after.IsSameAs(saved)
            ? (before, null)
            : throw new IOException("it is not there as we wrote it");
    }

    /// <summary>What we wrote before the folder was open, when the file itself is still ours alone. No file is the same as an empty one. null: we cannot use it.</summary>
    private PluginSettings? OursInAnOpenFolder() =>
        !Path.Exists(PluginsFile) ? PluginSettings.None
        : FileStat.TryGet(PluginsFile, out var owner, out _, out var mode, out _)
        && (owner == 0 || owner == FileStat.OwnUser())
        && (mode & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) == 0
        && FileStat.IsRegular(PluginsFile)
        && Parse().Settings is { On: not null } settings
            ? settings
        : null;

    /// <summary>
    /// For a visit that found a folder where we could not keep an off, as soon as that is repaired. Settings that we cannot
    /// use stay as they are: while they are there, everything that is on by itself is off.
    /// </summary>
    private void WriteDoubt(IReadOnlyList<Plugin> plugins)
    {
        if (!FolderLock.Works(_folder))
        {
            return; // some network folders have no locks. Then nothing can be kept in there, and that stays so
        }

        using var alone = FolderLock.Take(_folder);
        if (
            OursInAnOpenFolder() is { } settings
            && settings.Doubted(plugins) is var doubted
            && !doubted.IsSameAs(settings)
        )
        {
            SavePluginSettings(doubted);
        }
    }

    /// <summary>
    /// Before the first thing that is no visit lands in a new folder, such as the settings of the second opinion. Without the
    /// file the folder would look like one that lost it.
    /// </summary>
    private void BeginSettings()
    {
        try
        {
            if (!HasLostSettings && CanKeep())
            {
                WriteFirstSettings();
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Whoever called us writes there next, and says what is wrong.
        }
    }

    /// <summary>
    /// Before anything else of ours is there. So a folder of ours without this file is one that lost it. A visit does not
    /// wait for the folder, and what somebody turned off meanwhile stays: only a name that nothing has is taken.
    /// </summary>
    private void WriteFirstSettings()
    {
        if (!Path.Exists(PluginsFile) && FolderLock.Works(_folder))
        {
            OwnFiles.WriteFirst(
                PluginsFile,
                Bytes(PluginSettings.None, CheckupJson.Default.PluginSettings),
                _beforeMove
            );
        }
    }

    /// <param name="withDoubt">Whether the settings hold the doubt that a mark stands for. A mark that came after we read them stays.</param>
    internal void SavePluginSettings(PluginSettings settings, bool withDoubt = true)
    {
        OwnFiles.MakeDataFolder(_folder);
        Write(PluginsFile, Bytes(settings, CheckupJson.Default.PluginSettings));
        if (withDoubt)
        {
            File.Delete(DoubtFile); // after the settings: a hard end in between leaves both
        }
    }
}
