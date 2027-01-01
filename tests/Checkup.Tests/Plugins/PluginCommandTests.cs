using System.Text.RegularExpressions;
using Checkup.Judge;
using Checkup.Plugins;
using Checkup.Probes;
using Checkup.Records;
using Checkup.Tests.Support;

namespace Checkup.Tests.Plugins;

/// <summary>senn plugins, and senn plugin show, on and off. With a made-up look. The one of ours that can be turned on has tests of its own.</summary>
public sealed class PluginCommandTests : IDisposable
{
    private const string Look = MadeUpPlugins.Name;
    private readonly TempTree _ours = TempTree.OnlyOurs();
    private string Data => Path.Combine(_ours.Root, "data");
    private string Settings => Path.Combine(Data, "plugins.json");

    public void Dispose() => _ours.Dispose();

    private sealed record Said(int Code, string Out, string Errors)
    {
        public string[] Lines => Out.TrimEnd('\n').Split('\n');
    }

    /// <summary>A command that starts a program or looks at the server would fail in here.</summary>
    private async Task<Said> Senn(IReadOnlyList<Plugin>? plugins, params string[] args)
    {
        var (output, errors) = (new StringWriter(), new StringWriter());
        var code = await Program.RunAsync(
            args.Contains("--data") ? args : [.. args, "--data", Data],
            output,
            errors,
            (_, _) => throw new InvalidOperationException("this needs no visit"),
            new FixedClock(FixedClock.Now),
            [],
            TestContext.Current.CancellationToken,
            _ => throw new InvalidOperationException("nobody may be asked"),
            plugins
        );
        return new Said(code, output.ToString(), errors.ToString());
    }

    private Task<Said> WithLook(params string[] args) => Senn(MadeUpPlugins.WithLook, args);

    private string Lists() => Path.GetDirectoryName(_ours.Add("lists/known.txt"))!;

    private string[] On(params string[] more) =>
        ["plugin", "on", Look, "--program", _ours.Add("bin/asks"), "--lists", Lists(), .. more];

    private PluginChoice? Choice() =>
        new RecordStore(Data).LoadPluginSettings(MadeUpPlugins.WithLook).Settings.On.GetValueOrDefault(Look);

    [Fact]
    public async Task PluginsHasOneLineEach()
    {
        var r = await Senn(null, "plugins");
        Assert.Equal((0, ""), (r.Code, r.Errors));
        Assert.Equal([.. PluginList.All.Select(p => p.Name), "Second"], r.Lines.Select(l => l.Split(' ')[0]));
        Assert.All(r.Lines[..2], l => Assert.Matches(@"^\w+ +always  \w", l));
        Assert.Matches($"(?m)^{Look} +off +looks for waiting updates", (await WithLook("plugins")).Out);
        Assert.Equal(0, (await WithLook(On())).Code);
        Assert.Matches($"(?m)^{Look} +on +looks for waiting updates", (await WithLook("plugins")).Out);
    }

    /// <summary>Never that it is on: its settings can be there and be no use.</summary>
    [Fact]
    public async Task TheSecondOpinionHasItsLine()
    {
        Assert.Equal("Second opinion: not set up. See \"senn judge show\".", (await Senn(null, "plugins")).Lines[^1]);
        new RecordStore(Data).SaveJudgeSettings(new JudgeSettings("claude", "/usr/bin/claude", null, null, 30, 1));
        Assert.Equal("Second opinion: set up. See \"senn judge show\".", (await Senn(null, "plugins")).Lines[^1]);
        File.WriteAllText(Path.Combine(Data, "judge.json"), "{");
        Assert.Equal("Second opinion: set up. See \"senn judge show\".", (await Senn(null, "plugins")).Lines[^1]);
    }

    [Fact]
    public async Task ListingAndShowingWriteNothing()
    {
        await WithLook("plugins");
        foreach (var name in new[] { "terminal", "file", Look })
        {
            Assert.Equal(0, (await WithLook("plugin", "show", name)).Code);
        }

        Assert.False(Path.Exists(Data));
        await WithLook(On());
        var before = (
            File.ReadAllText(Settings),
            File.GetLastWriteTimeUtc(Settings),
            Directory.GetLastWriteTimeUtc(Data)
        );
        await WithLook("plugins");
        await WithLook("plugin", "show", Look);
        Assert.Equal(
            before,
            (File.ReadAllText(Settings), File.GetLastWriteTimeUtc(Settings), Directory.GetLastWriteTimeUtc(Data))
        );
        Assert.Single(Directory.EnumerateFileSystemEntries(Data));
    }

    [Fact]
    public async Task ShowSaysTheLabelAndWhatIsMissing()
    {
        var off = await WithLook("plugin", "show", Look);
        Assert.Equal((0, ""), (off.Code, off.Errors));
        Assert.Equal(
            [
                $"{Look} is off. It looks for waiting updates, in the tests only.",
                "Looks at:  Pending system updates, restarts and automatic updates, with 5 of our rules",
                "Needs:     a list with the name known.txt in the folder you name",
                "Not named yet: a list with the name known.txt in the folder you name",
                "Starts:    pro, which may ask Ubuntu's servers. We cannot keep it from that.",
                "Starts:    apt, which only reads its own lists here.",
                "Sends:     nothing by itself",
                "--deep     off: look twice",
                "--program  not named: the program it asks",
                "--lists    not named: the folder with its lists",
                "--wait     30 seconds: how long it may take",
                "Senn starts nothing for it that is not on this label.",
            ],
            off.Lines
        );

        await WithLook(On("--deep", "--wait", "45"));
        var on = await WithLook("plugin", "show", Look);
        Assert.StartsWith($"{Look} is on.", on.Out);
        Assert.DoesNotContain("Missing:", on.Out);
        Assert.DoesNotContain("Not named yet:", on.Out);
        Assert.Contains("--deep     on: look twice", on.Lines);
        Assert.Contains($"--lists    {_ours.Root}/lists: the folder with its lists", on.Lines);
        Assert.Contains("--wait     45 seconds: how long it may take", on.Lines);

        Assert.Equal(
            [
                "terminal is always there. It shows the note on the terminal.",
                "Needs:     nothing",
                "Starts:    nothing",
                "Sends:     the note, to the terminal you run it in",
                "Senn starts nothing for it that is not on this label.",
            ],
            (await Senn(null, "plugin", "show", "terminal")).Lines
        );

        var notHeld = MadeUpPlugins.Look with { Label = MadeUpPlugins.Look.Label with { NotHeld = "options.deep" } };
        Assert.Equal(
            "Senn cannot hold it to this label: look twice",
            (await Senn([notHeld], "plugin", "show", Look)).Lines[^1]
        );
    }

    [Fact]
    public async Task OnSavesAndReadsBack()
    {
        var r = await WithLook(On());
        Assert.Equal((0, ""), (r.Code, r.Errors));
        Assert.Equal(
            [
                $"{Look} is on, from the next visit on. {TestProbes.CountsFor(Data)}",
                "Starts:    pro, which may ask Ubuntu's servers. We cannot keep it from that.",
                "Starts:    apt, which only reads its own lists here.",
                "Sends:     nothing by itself",
            ],
            r.Lines
        );
        Assert.Equal((UnixFileMode)0b110_000_000, File.GetUnixFileMode(Settings));
        Assert.Empty(Choice()!.Options);
        Assert.Equal(
            new Dictionary<string, string>
            {
                ["program"] = _ours.Root + "/bin/asks",
                ["lists"] = _ours.Root + "/lists",
                ["wait"] = "30",
            },
            Choice()!.Values
        );

        // Once more, with an option: what is new counts, all of it.
        await WithLook(On("--deep"));
        Assert.Equal(["deep"], Choice()!.Options);

        // What is missing is said, and it is on all the same: a list can be there tomorrow.
        File.Delete(Path.Combine(_ours.Root, "lists/known.txt"));
        r = await WithLook(
            "plugin",
            "on",
            Look,
            "--program",
            _ours.Root + "/bin/asks",
            "--lists",
            _ours.Root + "/lists"
        );
        Assert.Equal((0, "Missing:   a list with the name known.txt in the folder you name"), (r.Code, r.Lines[^1]));
        Assert.Empty(Choice()!.Options);
        r = await WithLook("plugin", "show", Look);
        Assert.Contains("Missing:   a list with the name known.txt in the folder you name", r.Lines);
        Assert.DoesNotContain("Not named yet:", r.Out);
    }

    [Fact]
    public async Task NothingIsTurnedOnWhereOthersCouldChangeIt()
    {
        TempTree.OnlyAsANormalUser();
        using var open = TempTree.Open(); // under /tmp, where everybody may write
        var r = await WithLook([.. On(), "--data", open.Root]);
        Assert.Equal((2, ""), (r.Code, r.Out));
        const string end = "So we turned nothing on, and every plugin that can be off is off there.\n";
        var says = $"We cannot use {open.Root}: others could change it, or a folder above it. {end}";
        Assert.Equal(says, r.Errors);
        Assert.False(new RecordStore(open.Root).LoadPluginSettings(MadeUpPlugins.WithLook).IsOn(MadeUpPlugins.Look));

        // What stood there from before is no use there, and stays all the same: it may hold an off.
        open.Add("plugins.json", "{\"on\": {}, \"off\": [\"another\"]}");
        Assert.Equal(says, (await WithLook([.. On(), "--data", open.Root])).Errors);
        Assert.Contains("\"another\"", File.ReadAllText(Path.Combine(open.Root, "plugins.json")));
        Assert.DoesNotContain(Look, File.ReadAllText(Path.Combine(open.Root, "plugins.json")));

        // Through a link the open place is somewhere else, and that is where to look.
        var link = Path.Combine(_ours.Root, "link");
        Directory.CreateSymbolicLink(link, open.Root);
        Assert.Equal(
            $"We cannot use {link}: a link on the way leads to a place that others could change. {end}",
            (await WithLook([.. On(), "--data", link])).Errors
        );
    }

    /// <summary>It was ours when the plugin was turned on. The link leads elsewhere now.</summary>
    [Fact]
    public async Task ShowAndTheListSayWhatOthersCanChangeNow()
    {
        using var open = TempTree.Open();
        var link = Path.Combine(_ours.Root, "link");
        Directory.CreateSymbolicLink(link, Lists());
        Assert.Equal(
            0,
            (await WithLook("plugin", "on", Look, "--program", _ours.Add("bin/asks"), "--lists", link)).Code
        );
        Assert.Equal(
            (0, ""),
            (await WithLook("plugin", "show", Look)) is var fine ? (fine.Code, fine.Errors) : default
        );
        Directory.Delete(link);
        Directory.CreateSymbolicLink(link, open.Root);
        foreach (var args in new string[][] { ["plugin", "show", Look], ["plugins"] })
        {
            var r = await WithLook(args);
            Assert.Equal(
                (
                    1,
                    $"The plugin {Look} does not run. We cannot use {link}: a link on the way leads to a place below /tmp, which can be changed by everybody. {World.WayOutForLists} To use another file or folder, turn the plugin on again with that one.\n"
                ),
                (r.Code, r.Errors)
            );
        }
        Assert.Contains($"{Look} is on.", (await WithLook("plugin", "show", Look)).Out); // the owner turned it on, and that stays
        Assert.Equal((0, ""), (await WithLook("plugin", "off", Look)) is var off ? (off.Code, off.Errors) : default);
    }

    /// <summary>A plugin that is always there has nothing to do with what is wrong with another.</summary>
    [Fact]
    public async Task ShowSpeaksOfTheShownPluginOnly()
    {
        using var open = TempTree.Open();
        var given = new Dictionary<string, string> { ["program"] = open.Add("asks"), ["lists"] = "/b" };
        new RecordStore(Data).SavePluginSettings(PluginSettings.None.With(Look, new([], given)));
        async Task<(int, bool)> Show(string name) =>
            await WithLook("plugin", "show", name) is var r ? (r.Code, r.Errors == "") : default;
        Assert.Equal((1, false), await Show(Look));
        Assert.Equal((0, true), await Show("terminal"));

        // Also not of another one that can be turned on.
        var other = MadeUpPlugins.Look with
        {
            Name = "other",
            Label = new Label(),
            Words = MadeUpPlugins.Words("other", new() { ["what"] = "does nothing" }),
        };
        IReadOnlyList<Plugin> both = [.. MadeUpPlugins.WithLook, other];
        new RecordStore(Data).SavePluginSettings(
            PluginSettings.None.With(Look, new([], given)).With("other", PluginChoice.None)
        );
        Assert.Equal((0, ""), await Senn(both, "plugin", "show", "other") is var it ? (it.Code, it.Errors) : default);

        File.WriteAllText(Settings, "{");
        Assert.Equal((1, false), await Show(Look));
        Assert.Equal((0, true), await Show("file"));
        Assert.Equal(1, (await WithLook("plugins")).Code); // the list is about all of them
    }

    /// <summary>A path can hold anything but a zero. On the terminal it is one plain line.</summary>
    [Fact]
    public async Task APathIsNeverPrintedRaw()
    {
        using var open = TempTree.Open();
        const string odd = "a\nb\u001b[31mc\u202ed";
        var given = new Dictionary<string, string> { ["program"] = open.Add(odd), ["lists"] = "/b" };
        new RecordStore(Data).SavePluginSettings(PluginSettings.None.With(Look, new([], given)));
        void Plain(Said r, int errors)
        {
            Assert.Equal(errors, r.Errors.Count(c => c == '\n'));
            Assert.All("\u001b\u202e", c => Assert.DoesNotContain(c, r.Out + r.Errors));
        }
        foreach (var args in new string[][] { ["plugins"], ["plugin", "show", Look] })
        {
            var r = await WithLook(args);
            Assert.Contains("We cannot use /", r.Errors);
            Plain(r, 1);
        }
        Assert.Single((await WithLook("plugin", "show", Look)).Lines, l => l.StartsWith("--program"));
        var data = Path.Combine(_ours.Root, odd);
        Plain(await WithLook([.. On(), "--data", Path.Combine(_ours.Add(odd + "-file"), "x")]), 1);
        Directory.CreateSymbolicLink(data, open.Root);
        Plain(await WithLook([.. On(), "--data", data]), 1);
        open.Add("plugins.json", "{");
        Plain(await WithLook("plugins", "--data", data), 1);
    }

    /// <summary>It is there, and we may not look. "There is no file" would send the owner to the wrong place.</summary>
    [Fact]
    public async Task AFileInAFolderWeMayNotEnterIsNotCalledMissing()
    {
        TempTree.NotAsRoot();
        var (file, folder) = (_ours.Add("closed/asks"), _ours.Root + "/closed");
        Directory.CreateDirectory(folder + "/lists");
        File.SetUnixFileMode(folder, UnixFileMode.None);
        try
        {
            await Refused(
                $"We cannot use {file}: we may not look there.",
                "plugin",
                "on",
                Look,
                "--program",
                file,
                "--lists",
                Lists()
            );
            await Refused(
                $"We cannot use {folder}/lists: we may not look there.",
                "plugin",
                "on",
                Look,
                "--program",
                _ours.Add("bin/asks"),
                "--lists",
                folder + "/lists"
            );
        }
        finally
        {
            File.SetUnixFileMode(folder, (UnixFileMode)0b111_000_000);
        }
    }

    private async Task Refused(string says, params string[] args)
    {
        var before = File.Exists(Settings) ? File.ReadAllText(Settings) : null;
        var r = await WithLook(args);
        Assert.Equal((2, ""), (r.Code, r.Out));
        Assert.Contains(says, r.Errors);
        Assert.EndsWith(" Nothing was changed.\n", r.Errors);
        Assert.Single(r.Errors, '\n');
        Assert.Equal(before, File.Exists(Settings) ? File.ReadAllText(Settings) : null);
    }

    [Fact]
    public async Task AValueThatLooksLikeASecretIsRefused()
    {
        var secret = _ours.Add($"{Canary.Values[0]}/known.txt");
        await Refused(
            "looks like a secret",
            "plugin",
            "on",
            Look,
            "--program",
            _ours.Add("bin/asks"),
            "--lists",
            Path.GetDirectoryName(secret)!
        );
        Canary.AssertNone([(await WithLook("plugin", "on", Look, "--program", secret, "--lists", Lists())).Errors]);
    }

    [Fact]
    public async Task AnOptionOrValueTheLabelDoesNotNameIsRefused()
    {
        await WithLook(On());
        await Refused("does not know --deeper", On("--deeper"));
        await Refused("does not know --url", On("--url", "https://example.org"));
        await Refused("does not know deep", On("deep"));
        await Refused("--wait needs a value", On("--wait"));
        foreach (var wait in new[] { "4", "61", "-10", "ten", "10.5", " 10", "" })
        {
            await Refused("--wait must be a whole number from 5 to 60", On("--wait", wait));
        }

        await Refused(
            "needs --lists: the folder with its lists",
            "plugin",
            "on",
            Look,
            "--program",
            _ours.Root + "/bin/asks"
        );
    }

    [Fact]
    public async Task AFileOrFolderMustBeOurs()
    {
        var program = _ours.Add("bin/asks");
        Task No(string says, string file, string folder) =>
            Refused(says, "plugin", "on", Look, "--program", file, "--lists", folder);
        await No("--lists must be a full path", program, "lists");
        await No("--lists must be a full path", program, Lists() + "/../lists");
        await No($"There is no folder {_ours.Root}/none.", program, _ours.Root + "/none");
        await No($"There is no folder {program}.", program, program);
        await No($"There is no file {_ours.Root}/lists.", _ours.Root + "/lists", Lists());
        using var open = TempTree.Open(); // everybody may write in /tmp
        await No(
            $"We cannot use {open.Root}: the folder /tmp above it can be changed by everybody.",
            program,
            open.Root
        );
        await No(
            $"We cannot use {open.Root}/file: the folder /tmp above it can be changed by everybody.",
            open.Add("file"),
            Lists()
        );
        var link = Path.Combine(_ours.Root, "link");
        Directory.CreateSymbolicLink(link, open.Root);
        await No(
            $"We cannot use {link}: a link on the way leads to a place below /tmp, which can be changed by everybody.",
            program,
            link
        );
        File.SetUnixFileMode(program, (UnixFileMode)0b110_110_110);
        await No($"We cannot use {program}: it can be changed by everybody.", program, Lists());
        Assert.False(File.Exists(Settings));
    }

    [Theory]
    [InlineData("terminal")]
    [InlineData("file")]
    public async Task WhatIsAlwaysThereCannotBeTurnedOnOrOff(string name)
    {
        await Refused($"The plugin {name} is always there.", "plugin", "on", name);
        await Refused($"The plugin {name} is always there.", "plugin", "off", name);
        Assert.False(Path.Exists(Data));
    }

    [Fact]
    public async Task ANameWeDoNotHaveIsUsage()
    {
        foreach (var what in new[] { "show", "on", "off", "try" })
        {
            await Refused("We have no plugin nothing.", "plugin", what, "nothing");
            Assert.Equal(2, (await Senn(null, "plugin", what, Look)).Code); // the real list does not have it
        }
        Canary.AssertNone([(await WithLook("plugin", "show", Canary.Values[0])).Errors]);
        foreach (
            var args in new string[][]
            {
                ["plugin"],
                ["plugin", "on"],
                ["plugin", "try"],
                ["plugin", "try", Look, "--deep"],
                ["plugin", "tries", Look],
                ["plugins", "extra"],
                ["plugin", "off", Look, "--deep"],
                ["plugin", "show", Look, "--lists", "x"],
            }
        )
        {
            var r = await WithLook(args);
            Assert.Equal((2, ""), (r.Code, r.Out));
            Assert.Contains("Usage:", r.Errors);
        }
    }

    [Fact]
    public async Task OffRemovesTheEntryAndIsWrittenDown()
    {
        var other = MadeUpPlugins.Look with
        {
            Name = "other",
            Label = new Label(),
            Words = MadeUpPlugins.Words("other", new() { ["what"] = "does nothing" }),
        };
        IReadOnlyList<Plugin> both = [.. MadeUpPlugins.WithLook, other];
        await Senn(both, On());
        await Senn(both, "plugin", "on", "other");
        var r = await Senn(both, "plugin", "off", Look);
        Assert.Equal(
            (
                0,
                $"{Look} is off. What it found stays, and we do not check it while it is off. {TestProbes.CountsFor(Data)}\n",
                ""
            ),
            (r.Code, r.Out, r.Errors)
        );
        Assert.Equal(["other"], new RecordStore(Data).LoadPluginSettings(both).Settings.On.Keys);
        await Senn(both, "plugin", "off", "other");
        r = await Senn(both, "plugin", "off", "other");
        Assert.Equal(
            (0, $"other was not on. It stays off until you turn it on. {TestProbes.CountsFor(Data)}\n", ""),
            (r.Code, r.Out, r.Errors)
        );
        Assert.Equal([Look, "other"], new RecordStore(Data).LoadPluginSettings(both).Settings.Off!);
    }

    [Theory]
    [InlineData("checkup")]
    [InlineData("weekly")]
    public async Task OnlyTheFirstVisitWritesTheSettings(string command)
    {
        using var tree = CheckupTests.FullTree();
        var visits = 0;
        Task<int> Visit() =>
            Program.RunAsync(
                [command, "--data", Data, "--root", tree.Root, "--docker-socket", TestProbes.NoSocket],
                new StringWriter(),
                new StringWriter(),
                (_, _) => CheckupTests.FullRunner(),
                new FixedClock(FixedClock.Now.AddMinutes(visits++)),
                TestProbes.With(TestProbes.NoDial),
                TestContext.Current.CancellationToken,
                plugins: MadeUpPlugins.WithLook
            );
        Assert.Equal(0, await Visit());
        Assert.Equal(
            (0, null),
            new RecordStore(Data).LoadPluginSettings(MadeUpPlugins.WithLook).Settings is var s
                ? (s.On.Count, s.Off)
                : default
        );
        Assert.True(Path.Exists(Settings)); // so that one that is missing later says something
        await WithLook(On());
        foreach (var text in new[] { File.ReadAllText(Settings), "{" })
        {
            File.WriteAllText(Settings, text);
            var before = File.GetLastWriteTimeUtc(Settings);
            Assert.Equal(0, await Visit());
            Assert.Equal((text, before), (File.ReadAllText(Settings), File.GetLastWriteTimeUtc(Settings)));
        }
    }

    public static TheoryData<string, string> Bad =>
        new()
        {
            { "{", "we cannot read it" },
            { "null", "we cannot read it" },
            {
                "{\"on\": {\"known-holes-of-tomorrow\": {\"options\": [], \"values\": {}}}}",
                "it names something that we do not have"
            },
            { "{\"on\": {\"terminal\": {\"options\": [], \"values\": {}}}}", "it names something that we do not have" },
            {
                "{\"on\": {\"made-up-look\": {\"options\": [\"deeper\"], \"values\": {\"program\": \"/a\", \"lists\": \"/b\"}}}}",
                "it names something that we do not have"
            },
            {
                "{\"on\": {\"made-up-look\": {\"options\": [], \"values\": {\"program\": \"/a\", \"lists\": \"/b\", \"url\": \"x\"}}}}",
                "it names something that we do not have"
            },
            {
                "{\"on\": {\"made-up-look\": {\"options\": [], \"values\": {\"program\": \"/a\", \"lists\": \"b\"}}}}",
                "it names something that we do not have"
            },
            {
                "{\"on\": {\"made-up-look\": {\"options\": [], \"values\": {\"program\": \"/a\", \"lists\": \"/b\", \"wait\": \"900\"}}}}",
                "it names something that we do not have"
            },
            {
                "{\"on\": {\"made-up-look\": {\"options\": [], \"values\": {\"program\": null, \"lists\": \"/b\"}}}}",
                "it names something that we do not have"
            },
            { "{\"on\": {\"made-up-look\": null}}", "it names something that we do not have" },
            { "{}", "it names something that we do not have" },
        };

    /// <summary>Settings that are there and that we may not use: as if nothing were on, and it is said.</summary>
    [Theory]
    [MemberData(nameof(Bad))]
    public async Task SettingsWeMayNotUseTurnOffWhatNeedsTurningOn(string text, string why)
    {
        await WithLook(On());
        Assert.Null(new RecordStore(Data).LoadPluginSettings(MadeUpPlugins.WithLook).Unusable);
        File.WriteAllText(Settings, text);
        var switches = new RecordStore(Data).LoadPluginSettings(MadeUpPlugins.WithLook);
        Assert.False(switches.IsOn(MadeUpPlugins.Look));
        Assert.All(PluginList.All, p => Assert.Equal(p.AlwaysThere, switches.IsOn(p)));

        var r = await WithLook("plugins");
        Assert.Equal(1, r.Code);
        Assert.Matches($"(?m)^{Look} +off", r.Out);
        Assert.Equal(
            $"We cannot use {Settings}: {why}. So every plugin that you turned on is off. Turn it on again with \"senn plugin on\".\n",
            r.Errors
        );
        // It was named, and we cannot read that. So nobody may say that it was not.
        r = await WithLook("plugin", "show", Look);
        Assert.Equal(1, r.Code);
        Assert.DoesNotContain("Not named yet:", r.Out);
        Assert.DoesNotContain("Missing:", r.Out);

        // On and off both get out of it, and both say that the rest is gone.
        r = await WithLook(On());
        Assert.Equal((0, ""), (r.Code, r.Errors));
        Assert.Equal(
            $"{Look} is on, from the next visit on. We could not use the settings from before, so it is the only one. {TestProbes.CountsFor(Data)}",
            r.Lines[0]
        );
        File.WriteAllText(Settings, text);
        r = await WithLook("plugin", "off", Look);
        Assert.Equal(
            (
                0,
                $"We could not use the settings, so we started over. Every plugin that can be off is off, and stays off until you turn it on. {TestProbes.CountsFor(Data)}\n"
            ),
            (r.Code, r.Out)
        );
        Assert.Empty(new RecordStore(Data).LoadPluginSettings(MadeUpPlugins.WithLook).Settings.On);
    }

    [Fact]
    public async Task SettingsThatOthersCanChangeAreNoUse()
    {
        TempTree.OnlyAsANormalUser();
        await WithLook(On());
        File.SetUnixFileMode(Settings, (UnixFileMode)0b110_000_010);
        var switches = new RecordStore(Data).LoadPluginSettings(MadeUpPlugins.WithLook);
        Assert.Equal((false, "plugin.open_itself"), (switches.IsOn(MadeUpPlugins.Look), switches.Unusable));
        Assert.Contains("others could change it, or a folder above it", (await WithLook("plugins")).Errors);

        // Each time the words are true for what is there.
        File.Delete(Settings);
        File.CreateSymbolicLink(Settings, _ours.Root + "/none");
        Assert.Equal(
            $"We cannot use {Settings}: it is a link that leads nowhere. So every plugin that you turned on is off. Turn it on again with \"senn plugin on\".\n",
            (await WithLook("plugins")).Errors
        );
        using var open = TempTree.Open();
        File.Delete(Settings);
        File.CreateSymbolicLink(Settings, open.Add("plugins.json", "{}"));
        Assert.Contains(
            "a link on the way leads to a place that others could change.",
            (await WithLook("plugins")).Errors
        );
    }

    /// <summary>With a name in it that we do not know, a data folder looks like somebody else's and stays open.</summary>
    [Fact]
    public async Task TheSettingsFileIsAKnownName()
    {
        await WithLook(On());
        File.SetUnixFileMode(Data, (UnixFileMode)0b111_101_101);
        new RecordStore(Data).Prepare();
        Assert.Equal((UnixFileMode)0b111_000_000, File.GetUnixFileMode(Data));
        File.SetUnixFileMode(Data, (UnixFileMode)0b111_101_101);
        File.WriteAllText(Path.Combine(Data, "of-somebody.txt"), "x");
        new RecordStore(Data).Prepare();
        Assert.Equal((UnixFileMode)0b111_101_101, File.GetUnixFileMode(Data));
    }

    /// <summary>Every text is scrubbed on its way to a file. So a path that would not get through whole is refused before, and every other one comes back as it was.</summary>
    [Fact]
    public async Task APathInTheSettingsIsNotScrubbed()
    {
        var folder = Path.GetDirectoryName(_ours.Add("Lists of mine (new), v1.2 ü/known.txt"))!;
        Assert.Equal(
            0,
            (await WithLook("plugin", "on", Look, "--program", _ours.Add("bin/asks"), "--lists", folder)).Code
        );
        Assert.Equal(folder, Choice()!.Values["lists"]);
        var secret = new PluginSettings(
            new Dictionary<string, PluginChoice>
            {
                [Look] = new([], new Dictionary<string, string> { ["lists"] = "/" + Canary.Values[0] }),
            }
        );
        new RecordStore(Data).SavePluginSettings(secret);
        Canary.AssertNone([File.ReadAllText(Settings)]);
    }

    [Fact]
    public async Task NoPluginCommandPrintsAPage()
    {
        void AtMost(int lines, Said r)
        {
            Assert.InRange(r.Lines.Length, 1, lines);
            Assert.True(r.Errors.Split('\n').Length <= 2, r.Errors);
            Assert.All(r.Lines.Append(r.Errors), l => Assert.InRange(l.Length, 0, 250 + 2 * _ours.Root.Length));
            Assert.DoesNotContain("!", r.Out + r.Errors);
            Assert.DoesNotContain("{", r.Out + r.Errors);
            Assert.DoesNotMatch(
                new Regex(@"\b(AI|feature|module|powered|smart)\b", RegexOptions.IgnoreCase),
                r.Out + r.Errors
            );
        }
        foreach (var plugins in new[] { PluginList.All, MadeUpPlugins.WithLook })
        {
            AtMost(plugins.Count + 2, await Senn(plugins, "plugins"));
            foreach (var p in plugins)
            {
                AtMost(12, await Senn(plugins, "plugin", "show", p.Name));
            }
        }
        AtMost(5, await WithLook(On("--deep")));
        AtMost(12, await WithLook("plugin", "show", Look));
        File.WriteAllText(Settings, "{");
        AtMost(6, await WithLook("plugins"));
        AtMost(12, await WithLook("plugin", "show", Look));
        File.Delete(Path.Combine(_ours.Root, "lists/known.txt"));
        AtMost(
            5,
            await WithLook(
                "plugin",
                "on",
                Look,
                "--program",
                _ours.Root + "/bin/asks",
                "--lists",
                _ours.Root + "/lists"
            )
        );
        AtMost(2, await WithLook("plugin", "off", Look));
        AtMost(2, await WithLook("plugin", "off", Look));
    }

    [Fact]
    public async Task AFolderWeCannotWriteInIsSaidInOneLine()
    {
        var file = _ours.Add("in-the-way");
        var data = Path.Combine(file, "data");
        var r = await WithLook([.. On(), "--data", data]);
        Assert.Equal(
            (1, "", $"We could not read or write in {data}. {file} should be a folder, and it is not.\n"),
            (r.Code, r.Out, r.Errors)
        );
    }

    // ---- what a plugin looks at when it is turned on or tried ----

    /// <summary>The look, with this for its check. "Asked" counts how often that ran.</summary>
    private static (IReadOnlyList<Plugin> Plugins, List<PluginChoice> Asked) Checking(Func<AtHand, Task<Checked>> check)
    {
        var asked = new List<PluginChoice>();
        return (
            [
                .. PluginList.All,
                MadeUpPlugins.Look with
                {
                    Check = (it, _) =>
                    {
                        asked.Add(it.Choice);
                        return check(it);
                    },
                },
            ],
            asked
        );
    }

    private async Task<Said> SennWith(IReadOnlyList<Plugin> plugins, params string[] args)
    {
        var (output, errors) = (new StringWriter(), new StringWriter());
        var code = await Program.RunAsync(
            [.. args, "--data", Data],
            output,
            errors,
            Checkup.Run.Runner.Create,
            new FixedClock(FixedClock.Now),
            [],
            TestContext.Current.CancellationToken,
            plugins: plugins
        );
        return new Said(code, output.ToString(), errors.ToString());
    }

    [Fact]
    public async Task WhatAPluginKeepsAtTurningOnIsInTheSettings()
    {
        var (plugins, asked) = Checking(_ =>
            Task.FromResult(
                new Checked(null, "one thing", "another") { Keep = new Dictionary<string, string> { ["mark"] = "7" } }
            )
        );
        var r = await SennWith(plugins, On());
        Assert.Equal((0, ""), (r.Code, r.Errors));
        Assert.Equal(["Found:     one thing", "Found:     another"], r.Lines[1..3]);
        Assert.Equal("7", Choice()!.Kept["mark"]);
        Assert.Empty(Assert.Single(asked).Kept); // turning it on begins anew
        r = await SennWith(plugins, "plugin", "try", Look);
        Assert.Equal((0, "one thing\nanother\n", ""), (r.Code, r.Out, r.Errors));
        Assert.Equal("7", asked[^1].Kept["mark"]);
        Assert.False(Path.Exists(Path.Combine(Data, "plugin-try.jsonl"))); // it started nothing

        foreach (
            var (was, isNow) in new[]
            {
                ("\"mark\": \"7\"", "\"mark\": null"),
                ("\"kept\": {", "\"kept\": null, \"other\": {"),
            }
        )
        {
            await SennWith(plugins, On());
            Assert.Contains(was, File.ReadAllText(Settings));
            File.WriteAllText(Settings, File.ReadAllText(Settings).Replace(was, isNow));
            Assert.NotNull(new RecordStore(Data).LoadPluginSettings(MadeUpPlugins.WithLook).Unusable);
        }
    }

    [Fact]
    public async Task APluginWithoutATrySaysSo()
    {
        await WithLook(On());
        Assert.Equal(
            (2, "", $"The plugin {Look} has nothing to try. Nothing was changed.\n"),
            await WithLook("plugin", "try", Look) is var r ? (r.Code, r.Out, r.Errors) : default
        );
        await Refused("The plugin terminal is always there.", "plugin", "try", "terminal");
    }

    [Fact]
    public async Task WhatThePluginDoesNotLikeIsNotTurnedOn()
    {
        var (plugins, asked) = Checking(_ => Task.FromResult(new Checked("it is too old") { Way = "Get a new one." }));
        Assert.Equal(
            (2, "", $"We did not turn on {Look}: it is too old. Nothing was changed.\n"),
            await SennWith(plugins, On()) is var r ? (r.Code, r.Out, r.Errors) : default
        );
        Assert.Null(Choice());
        await WithLook(On("--wait", "10"));
        await SennWith(plugins, On("--wait", "20"));
        Assert.Equal("10", Choice()!.Values["wait"]); // what was there stays
        Assert.Equal(
            (1, "", $"We tried {Look}: it is too old. Get a new one.\n"),
            await SennWith(plugins, "plugin", "try", Look) is var s ? (s.Code, s.Out, s.Errors) : default
        );
        // What is wrong with the words themselves is said first, and the plugin is not asked.
        var before = asked.Count;
        await SennWith(plugins, On("--wait", "999"));
        Assert.Equal(before, asked.Count);
    }

    /// <summary>It is held to its label here as in a visit, and an error in it is no crash.</summary>
    [Fact]
    public async Task ACheckIsHeldToTheLabelToo()
    {
        var (plugins, _) = Checking(async it =>
        {
            Assert.Equal(
                Checkup.Run.RunOutcome.NotAllowed,
                (await it.Runner.RunAsync(new("df.all"), CancellationToken.None)).Outcome
            );
            return new Checked(null, "it went on");
        });
        var r = await SennWith(plugins, On());
        Assert.Equal(0, r.Code);
        Assert.Contains(
            $"What the plugin {Look} asked us to start (df.all): it is not on its label, so we did not start it.",
            r.Errors
        );

        (plugins, _) = Checking(async _ =>
        {
            var own = Checkup.Run.Runner.Create(new MemoryStream(), new Checkup.Run.RunConfig(null));
            Assert.Equal(
                Checkup.Run.RunOutcome.NotAllowed,
                (await own.RunAsync(new("df.all"), CancellationToken.None)).Outcome
            );
            return new Checked(null, "it went on");
        });
        r = await SennWith(plugins, On());
        Assert.Equal(0, r.Code);
        Assert.Contains("(df.all): it is not on its label", r.Errors);

        (plugins, _) = Checking(_ => throw new FormatException(Canary.Values[0]));
        foreach (var args in new string[][] { On(), ["plugin", "try", Look] })
        {
            r = await SennWith(plugins, args);
            Assert.Equal((args.Length > 3 ? 2 : 1, ""), (r.Code, r.Out));
            Assert.DoesNotContain("could not read or write", r.Errors);
            Canary.AssertNone([r.Errors]);
        }
    }

    [Fact]
    public async Task TheUsageTextNamesBothWords()
    {
        var help = new StringWriter();
        Assert.Equal(
            2,
            await Program.RunAsync(
                ["help"],
                help,
                help,
                (_, _) => CheckupTests.FullRunner(),
                new FixedClock(FixedClock.Now),
                [],
                TestContext.Current.CancellationToken
            )
        );
        Assert.Matches(@"(?m)^  senn plugins ", help.ToString());
        Assert.Matches(@"(?m)^  senn plugin show\|on\|off\|try NAME", help.ToString());
    }
}
