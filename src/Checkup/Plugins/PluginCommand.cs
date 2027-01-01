using Checkup.Notes;
using Checkup.Probes;
using Checkup.Records;
using Checkup.Redact;
using Checkup.Rules;
using Checkup.Run;

namespace Checkup.Plugins;

/// <summary>What was typed after "plugins" or "plugin".</summary>
/// <param name="Name">null: all of them.</param>
/// <param name="Rest">What only the label can tell right from wrong.</param>
internal sealed record PluginOptions(string Data, string What, string? Name, IReadOnlyList<string> Rest)
{
    /// <summary>null when the command line is wrong.</summary>
    public static PluginOptions? Parse(string[] args)
    {
        var all = args[0] == "plugins";
        if (!all && (args is not ["plugin", "show" or "on" or "off" or "try", var name, ..] || name.StartsWith('-')))
        {
            return null;
        }

        var (data, rest) = (CheckupOptions.DefaultData(), new List<string>());
        for (var i = all ? 1 : 3; i < args.Length; i++)
        {
            if (args[i] != "--data")
            {
                rest.Add(args[i]);
            }
            else if (++i < args.Length && args[i] != "")
            {
                data = DataFolder.Typed(args[i]);
            }
            else
            {
                return null;
            }
        }
        return rest.Count > 0 && (all || args[1] != "on")
            ? null
            : new PluginOptions(data, all ? "list" : args[1], all ? null : args[2], rest);
    }
}

/// <summary>Lists the plugins, shows the label of one, and turns it on and off. Only a plugin with a check of its own starts something, when it is turned on or tried.</summary>
internal static class PluginCommand
{
    public static async Task<int> RunAsync(
        PluginOptions options,
        IReadOnlyList<Plugin> plugins,
        TextWriter output,
        TextWriter errors,
        Func<Stream, RunConfig, IRunner> runners,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        async Task<int> No(string key, params (string, string)[] slots)
        {
            await errors.WriteLineAsync(
                $"{Wording.Say("plugin." + key, slots)} {Wording.Say("plugin.nothing_changed")}"
            );
            return 2;
        }
        var store = new RecordStore(options.Data);
        try
        {
            if (options.Name is null)
            {
                return await ListAsync(store, plugins, output, errors);
            }

            if (plugins.FirstOrDefault(p => p.Name == options.Name) is not { } plugin)
            {
                return await No("unknown", ("name", PlainText.Name(options.Name)), ("program", Brand.Name));
            }

            if (options.What == "show")
            {
                return await ShowAsync(plugin, store, plugins, output, errors, clock);
            }

            if (plugin.AlwaysThere)
            {
                return await No("fixed", ("name", plugin.Name));
            }

            Task<Checked> Check(PluginChoice choice) => CheckAsync(plugin, choice, store, errors, runners, clock, ct);
            return options.What switch
            {
                "off" => await OffAsync(plugin, options.Data, store, plugins, output, errors),
                "try" => await TryAsync(plugin, store, plugins, output, errors, Check, No),
                _ => await OnAsync(plugin, options, store, plugins, output, errors, Check, No),
            };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            await errors.WriteLineAsync(
                Shut.After(Wording.Say("plugin.no_data", ("path", PlainText.OneLine(options.Data))), options.Data)
            );
            return 1;
        }
    }

    private static async Task<int> ListAsync(
        RecordStore store,
        IReadOnlyList<Plugin> plugins,
        TextWriter output,
        TextWriter errors
    )
    {
        var switches = store.LoadPluginSettings(plugins);
        var width = plugins.Max(p => p.Name.Length);
        foreach (var plugin in plugins)
        {
            await output.WriteLineAsync(
                $"{plugin.Name.PadRight(width)}  {(plugin.AlwaysThere ? "always" : switches.IsOn(plugin) ? "on" : "off"), -6}  {InTheList(plugin, switches)}"
            );
        }

        if (
            switches
                .Settings.Off?.Where(o => o != PluginSettings.InDoubt && plugins.All(p => p.Name != o))
                .Select(PlainText.Name)
                .ToList() is
            { Count: > 0 } unknown
        )
        {
            await output.WriteLineAsync(Wording.Say("plugin.off_unknown", ("names", string.Join(", ", unknown))));
        }

        await output.WriteLineAsync(
            Wording.Say(store.HasJudge ? "plugin.opinion_there" : "plugin.opinion_none", ("program", Brand.Name))
        );
        return await Usable(switches, store, errors) ? 0 : 1;
    }

    /// <summary>What it does, and why it is on or off when nobody chose that.</summary>
    private static string InTheList(Plugin plugin, Switches switches) =>
        switches.OffNow.GetValueOrDefault(plugin.Name) is { } why
            ? Wording.Say("plugin.list_off_because", ("what", plugin.Say("what")), ("why", why))
        : switches.IsOnByItself(plugin) ? Wording.Say("plugin.list_on_by_itself", ("what", plugin.Say("what")))
        : plugin.Say("what");

    /// <summary>False when we may not use the settings, or what a plugin was given. Then it says so.</summary>
    /// <param name="shown">Only what is about this one. null: about all of them.</param>
    private static async Task<bool> Usable(
        Switches switches,
        RecordStore store,
        TextWriter errors,
        Plugin? shown = null
    )
    {
        if (shown?.AlwaysThere == true)
        {
            return true;
        }

        var lines = NotUsable(
                shown is null
                    ? switches
                    : switches with
                    {
                        Open = switches.Open.Where(p => p.Key == shown.Name).ToDictionary(),
                    },
                store
            )
            .ToList();
        foreach (var line in lines)
        {
            await errors.WriteLineAsync(line);
        }

        return lines.Count == 0;
    }

    /// <summary>For the error output of a visit too.</summary>
    internal static IEnumerable<string> NotUsable(Switches switches, RecordStore store) =>
        switches.Unusable is { } why
            ?
            [
                Shut.After(
                    Wording.Say(
                        "plugin.unusable",
                        ("path", PlainText.OneLine(store.PluginsFile)),
                        ("why", Wording.Say(why)),
                        ("program", Brand.Name)
                    ),
                    store.Folder,
                    store.PluginsFile
                )
                    + (
                        switches.Field is { } field
                            ? " " + Wording.Say("plugin.field", ("word", PlainText.Name(field)))
                            : ""
                    ),
            ]
            : switches.Open.Select(p =>
                Wording.Say(
                    "plugin.open",
                    ("name", p.Key),
                    ("path", PlainText.OneLine(p.Value.Path)),
                    ("why", p.Value.InWords(PlainText.OneLine))
                )
            );

    private static async Task<int> ShowAsync(
        Plugin plugin,
        RecordStore store,
        IReadOnlyList<Plugin> plugins,
        TextWriter output,
        TextWriter errors,
        TimeProvider clock
    )
    {
        var switches = store.LoadPluginSettings(plugins);
        var (label, on, choice) = (plugin.Label, switches.IsOn(plugin), switches.ChoiceOf(plugin));
        var state =
            plugin.AlwaysThere ? "is_fixed"
            : switches.OffNow.ContainsKey(plugin.Name) ? "is_off_because"
            : switches.IsOnByItself(plugin) ? "is_on_by_itself"
            : on ? "is_on"
            : "is_off";
        var lines = new List<string>
        {
            Wording.Say(
                "plugin." + state,
                ("name", plugin.Name),
                ("what", plugin.Say("what")),
                ("why", switches.OffNow.GetValueOrDefault(plugin.Name) ?? "")
            ),
        };
        if (label.Says.Probes.Count > 0)
        {
            lines.Add(
                Row(
                    "looks_at",
                    Wording.Say(
                        "plugin.looks",
                        ("areas", string.Join(", ", label.Says.Probes.Select(RuleTable.ProbeTitle))),
                        ("count", NoteRenderer.Number(label.Says.Rules.Count))
                    )
                )
            );
        }

        lines.Add(
            Row(
                "needs",
                label.Needs.Count == 0
                    ? Wording.Say("plugin.nothing")
                    : string.Join("; ", label.Needs.Select(n => plugin.Say("needs." + n.Key)))
            )
        );
        lines.AddRange(Missing(plugin, choice, isKnown: switches.Unusable is null));
        lines.AddRange(Starts(plugin));
        lines.Add(Sends(plugin));
        if (plugin.WouldSend is { } wouldSend)
        {
            lines.AddRange(
                Asker
                    .Of(plugin)
                    .Run(() => wouldSend(store.ReadFileOf(plugin), clock.GetUtcNow()))
                    .Select((line, i) => i == 0 ? Row("request", line) : new string(' ', 11) + line)
            );
        }

        if (label.OffWhen.Count > 0)
        {
            lines.Add(Row("off_when", string.Join("; ", label.OffWhen.Select(o => plugin.Say("off_when." + o.Key)))));
        }

        var width = label.Options.Concat(label.Asks.Select(a => a.Id)).Select(id => id.Length + 4).Append(11).Max();
        string Named(string id, string state, string key) => $"{("--" + id).PadRight(width)}{state}: {plugin.Say(key)}";
        lines.AddRange(label.Options.Select(o => Named(o, choice.Options.Contains(o) ? "on" : "off", "options." + o)));
        lines.AddRange(
            label.Asks.Select(a =>
                Named(
                    a.Id,
                    choice.Values.GetValueOrDefault(a.Id) is var value && a.Kind == AskKind.Seconds
                            ? Wording.Say("plugin.seconds", ("count", value ?? NoteRenderer.Number(a.Usual)))
                        : value is null ? Wording.Say("plugin.not_named")
                        : PlainText.Short(value, 200),
                    "asks." + a.Id
                )
            )
        );
        lines.Add(
            label.NotHeld is { } why
                ? Wording.Say("plugin.not_held", ("why", plugin.Say(why)), ("product", Brand.Product))
                : Wording.Say("plugin.held", ("product", Brand.Product))
        );
        foreach (var line in lines)
        {
            await output.WriteLineAsync(line);
        }

        return await Usable(switches, store, errors, plugin) ? 0 : 1;
    }

    /// <summary>
    /// The line of a note that prints the command which turns a plugin off for one data folder, so that a shell takes it as it is
    /// printed. A cut command would turn it off in another folder, so the folder is named only when the line stays whole on its way
    /// out. The usual folder needs no name. It is the one that counts without XDG_STATE_HOME: whoever types this may not have that
    /// variable.
    /// </summary>
    /// <param name="line">Makes the whole line out of the command, which is marked as code already.</param>
    internal static string LineWithOff(string name, string data, Func<string, string> line)
    {
        var command = $"{Brand.Name} plugin off {name}";
        if (IsUsual(data))
        {
            return line($"`{command}`");
        }

        if (
            WithFolder(command, data) is { } there
            && line($"`{there}`") is { Length: <= NoteRenderer.MaxLine } whole
            && Scrubber.Scrub(whole).Text == whole
        )
        {
            return whole;
        }

        return line(Wording.Say("plugin.off_there", ("command", command)));
    }

    /// <summary>
    /// The command for one data folder, so that a shell takes it as it is printed. null: the path would not stay whole, because
    /// a part of it looks like a secret or has a sign that a note cannot show as it is.
    /// </summary>
    internal static string? WithFolder(string command, string data) =>
        Full(data) is var folder
        && !folder.Contains('`')
        && PlainText.OneLine(folder) == folder
        && Scrubber.Scrub(folder).Text == folder
            ? $"{command} --data {ForAShell(folder)}"
            : null;

    /// <summary>A command needs no --data for it.</summary>
    internal static bool IsUsual(string data) => Full(data) == Full(CheckupOptions.UsualData());

    private static string Full(string folder) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));

    internal static string ForAShell(string path) =>
        path.All(c => char.IsAsciiLetterOrDigit(c) || "/._-+=:,@%".Contains(c))
            ? path
            : $"'{path.Replace("'", @"'\''")}'";

    /// <summary>Another account and another folder have settings of their own, so whoever turns something on or off is told which ones these are.</summary>
    private static string CountsFor(string data) =>
        " " + Wording.Say("plugin.counts_for", ("path", PlainText.OneLine(Full(data))));

    private static string Row(string name, string text) => Wording.Say("plugin." + name).PadRight(10) + " " + text;

    private static IEnumerable<string> Starts(Plugin plugin) =>
        plugin
            .Label.Starts.Select(s => Row("starts", plugin.Say("starts." + s.Key)))
            .DefaultIfEmpty(Row("starts", Wording.Say("plugin.nothing")));

    /// <summary>"By itself", because a program that it starts may send something. Then that stands under "Starts:".</summary>
    private static string Sends(Plugin plugin) =>
        Row("sends", plugin.Label.Sends == Place.Nowhere ? Wording.Say("plugin.sends_nothing") : plugin.Say("sends"));

    /// <summary>
    /// What is not there, and what nobody named so far: a line for each, or none. The core asks, with what the owner chose, and
    /// in the name of the plugin.
    /// </summary>
    /// <param name="isKnown">We could read what the owner chose. If not, we cannot say that something was not named.</param>
    private static IEnumerable<string> Missing(Plugin plugin, PluginChoice choice, bool isKnown)
    {
        bool IsNamed(Need need) => need.NamedBy is not { } id || choice.Values.ContainsKey(id);
        IEnumerable<string> Line(string row, IEnumerable<Need> needs) =>
            needs.Select(n => plugin.Say("needs." + n.Key)).ToList() is { Count: > 0 } said
                ? [Row(row, string.Join("; ", said))]
                : [];
        var notThere = plugin.Label.Needs.Where(n => !Asker.Of(plugin).Run(() => n.IsThere(choice))).ToList();
        return
        [
            .. Line("missing", notThere.Where(IsNamed)),
            .. Line("not_named_yet", notThere.Where(n => isKnown && !IsNamed(n))),
        ];
    }

    private static async Task<int> OffAsync(
        Plugin plugin,
        string data,
        RecordStore store,
        IReadOnlyList<Plugin> plugins,
        TextWriter output,
        TextWriter errors
    )
    {
        try
        {
            var (before, open) = store.ChangePluginSettings(plugins, s => s.Without(plugin.Name), isOff: true);
            if (open is not null)
            {
                await errors.WriteLineAsync(
                    Wording.Say(
                        "plugin.off_in_the_open",
                        ("name", plugin.Name),
                        ("path", PlainText.OneLine(data)),
                        ("why", Wording.Say(open))
                    )
                );
                return 2;
            }
            await output.WriteLineAsync(
                Wording.Say(
                    before.Unusable is not null ? "plugin.all_off"
                        : plugin.OnUnlessOff ? "plugin.stays_off"
                        : before.Wanted(plugin) ? "plugin.turned_off"
                        : "plugin.was_off",
                    ("name", plugin.Name)
                ) + CountsFor(data)
            );
            return 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            await errors.WriteLineAsync(
                Shut.After(
                    Wording.Say("plugin.off_not_kept", ("name", plugin.Name), ("path", PlainText.OneLine(data)))
                        + " "
                        + WhatIsTrueNow(plugin, store, store.LoadPluginSettings(plugins)),
                    data
                )
            );
            return 1;
        }
    }

    /// <summary>After an off that we could not write down: whether it is off now, and whether it will be later.</summary>
    private static string WhatIsTrueNow(Plugin plugin, RecordStore store, Switches now)
    {
        var state =
            store.StaysOff(plugin) ? "off_all_the_same"
            : plugin.OnUnlessOff || now.Unusable is not null || !store.CanLookInside() ? "off_for_now"
            : now.IsOn(plugin) ? "still_on"
            : now.Wanted(plugin) ? "off_only_because"
            : "was_not_on";
        var said = Wording.Say("plugin." + state, ("why", now.OffNow.GetValueOrDefault(plugin.Name) ?? ""));
        return state is "off_for_now" or "still_on" && plugin.Label.OffWhen.Count > 0
            ? said
                + " "
                + Wording.Say(
                    "plugin.off_without_writing",
                    ("why", string.Join(", or ", plugin.Label.OffWhen.Select(o => plugin.Say("off_when." + o.Key))))
                )
            : said;
    }

    /// <summary>With the settings as they are, so it also notices what changed since they were made. It keeps nothing.</summary>
    private static async Task<int> TryAsync(
        Plugin plugin,
        RecordStore store,
        IReadOnlyList<Plugin> plugins,
        TextWriter output,
        TextWriter errors,
        Func<PluginChoice, Task<Checked>> check,
        Func<string, (string, string)[], Task<int>> no
    )
    {
        if (plugin.Check is null)
        {
            return await no("nothing_to_try", [("name", plugin.Name)]);
        }

        var switches = store.LoadPluginSettings(plugins);
        if (!await Usable(switches, store, errors, plugin))
        {
            return 1;
        }

        if (!switches.IsOn(plugin))
        {
            return await no("try_off", [("name", plugin.Name)]);
        }

        var found = await check(switches.ChoiceOf(plugin));
        if (found.Wrong is { } wrong)
        {
            await errors.WriteLineAsync(
                Wording.Say("plugin.tried_no", ("name", plugin.Name), ("why", wrong))
                    + (found.Way is { } way ? " " + way : "")
            );
            return 1;
        }
        foreach (var line in found.Lines)
        {
            await output.WriteLineAsync(line);
        }

        return 0;
    }

    /// <summary>Lets the plugin look at what the owner named, held to its label. An error in there ends here.</summary>
    private static async Task<Checked> CheckAsync(
        Plugin plugin,
        PluginChoice choice,
        RecordStore store,
        TextWriter errors,
        Func<Stream, RunConfig, IRunner> runners,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        if (plugin.Check is not { } check)
        {
            return new Checked(null);
        }

        using var trail = new MemoryStream();
        var asker = Asker.Of(plugin);
        var runner = runners(trail, new RunConfig(null) { Folders = store }).For(asker);
        Checked found;
        try
        {
            found = await asker.RunAsync(() => check(new AtHand(runner, choice, clock), ct));
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            found = new Checked(Fault.InWords(e) ?? Wording.Say("fault.other")) { Way = Wording.Say("plugin.fault") }; // its message may hold anything
        }
        store.SavePluginTrail(trail.ToArray());
        if (Held.Asked(asker) is { } asked)
        {
            await errors.WriteLineAsync($"{NoteRenderer.Begin(asked.What)}: {asked.Why}. {asked.Unlock}");
        }

        return found;
    }

    private static async Task<int> OnAsync(
        Plugin plugin,
        PluginOptions options,
        RecordStore store,
        IReadOnlyList<Plugin> plugins,
        TextWriter output,
        TextWriter errors,
        Func<PluginChoice, Task<Checked>> check,
        Func<string, (string, string)[], Task<int>> no
    )
    {
        var (label, chosen, values) = (plugin.Label, new List<string>(), new Dictionary<string, string>());
        for (var i = 0; i < options.Rest.Count; i++)
        {
            var word = options.Rest[i];
            var id = word.StartsWith("--") ? word[2..] : "";
            if (label.Options.Contains(id))
            {
                chosen.Add(id);
            }
            else if (label.Asks.All(a => a.Id != id))
            {
                return await no("no_such", [("name", plugin.Name), ("word", PlainText.Name(word))]);
            }
            else if (++i == options.Rest.Count)
            {
                return await no("no_value", [("word", word)]);
            }
            else
            {
                values[id] = options.Rest[i];
            }
        }
        foreach (var ask in label.Asks)
        {
            var word = ("word", "--" + ask.Id);
            if (!values.TryGetValue(ask.Id, out var value))
            {
                if (ask.Kind != AskKind.Seconds)
                {
                    return await no(
                        "needs_value",
                        [("name", plugin.Name), word, ("what", plugin.Say("asks." + ask.Id))]
                    );
                }

                values[ask.Id] = NoteRenderer.Number(ask.Usual);
            }
            else if (Scrubber.Scrub(value).Text != value) // before anything else, because the rest says what was typed
            {
                return await no("secret", []);
            }
            else if (!ask.Fits(value))
            {
                return ask.Kind == AskKind.Seconds
                    ? await no(
                        "no_seconds",
                        [word, ("least", NoteRenderer.Number(ask.Least)), ("most", NoteRenderer.Number(ask.Most))]
                    )
                    : await no("no_path", [word]);
            }
            else if (ask.Refusal(value) is var (key, slots))
            {
                return await no(key, slots);
            }
        }

        var choice = new PluginChoice([.. label.Options.Where(chosen.Contains)], values);
        var found = await check(choice);
        if (found.Wrong is { } wrong)
        {
            return await no("check_no", [("name", plugin.Name), ("why", wrong)]);
        }

        choice = choice with { Kept = found.Keep };
        var (before, notOurs) = store.ChangePluginSettings(plugins, s => s.With(plugin.Name, choice), isOff: false);
        if (notOurs is not null)
        {
            await errors.WriteLineAsync(
                Wording.Say("plugin.others", ("path", PlainText.OneLine(options.Data)), ("why", Wording.Say(notOurs)))
            );
            return 2;
        }
        var offNow = store.LoadPluginSettings(plugins).OffNow.GetValueOrDefault(plugin.Name);
        await output.WriteLineAsync(
            Wording.Say(
                offNow is null ? "plugin.turned_on" : "plugin.on_later",
                ("name", plugin.Name),
                ("why", offNow ?? "")
            )
                + (before.Unusable is null ? "" : " " + Wording.Say("plugin.only_one"))
                + CountsFor(options.Data)
        );
        foreach (
            var line in found
                .Lines.Select(l => Row("found", l))
                .Concat(Starts(plugin))
                .Append(Sends(plugin))
                .Concat(Missing(plugin, choice, isKnown: true))
        )
        {
            await output.WriteLineAsync(line);
        }

        return 0;
    }
}
