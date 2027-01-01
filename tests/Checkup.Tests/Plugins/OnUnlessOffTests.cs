using Checkup.Notes;
using Checkup.Plugins;
using Checkup.Probes;
using Checkup.Records;
using Checkup.Tests.Support;

namespace Checkup.Tests.Plugins;

/// <summary>A plugin that is on unless somebody turns it off. A made-up one, that looks at something. Ours is in HelloTests.</summary>
public sealed class OnUnlessOffTests : IDisposable
{
    private const string Name = MadeUpPlugins.Name,
        NotKept = "we could not remember it if you turned it off";
    private static readonly Plugin Other = MadeUpPlugins.Look with
    {
        Name = "other",
        Kind = PluginKind.Opinion,
        Label = new Label(),
        Words = MadeUpPlugins.Words("other", new() { ["what"] = "does nothing" }),
    };
    private static readonly IReadOnlyList<Plugin> Usual = [.. PluginList.All, MadeUpPlugins.ByItself, Other];
    private readonly TempTree _ours = TempTree.OnlyOurs(),
        _tree = CheckupTests.FullTree();
    private string Data => Path.Combine(_ours.Root, "data");
    private string Settings => Path.Combine(Data, "plugins.json");
    private int _visits;

    public void Dispose()
    {
        if (Directory.Exists(Data))
        {
            File.SetUnixFileMode(Data, (UnixFileMode)0b111_000_000);
        }

        _ours.Dispose();
        _tree.Dispose();
    }

    private async Task<(int Code, string Out, string Errors)> Senn(IReadOnlyList<Plugin> plugins, params string[] args)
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
            plugins: plugins
        );
        return (code, output.ToString(), errors.ToString());
    }

    private Task<(int Code, string Out, string Errors)> Senn(params string[] args) => Senn(Usual, args);

    private bool IsOn(IReadOnlyList<Plugin>? plugins = null, string? data = null) =>
        new RecordStore(data ?? Data).LoadPluginSettings(plugins ?? Usual).IsOn(MadeUpPlugins.ByItself);

    private async Task<string> Line(IReadOnlyList<Plugin>? plugins = null) =>
        (await Senn(plugins ?? Usual, "plugins")).Out.Split('\n').Single(l => l.StartsWith(Name));

    private static IReadOnlyList<Plugin> When(params OffWhen[] off) =>
        [
            .. PluginList.All,
            MadeUpPlugins.ByItself with
            {
                Label = MadeUpPlugins.ByItself.Label with { OffWhen = off },
            },
            Other,
        ];

    [Fact]
    public async Task ItIsOnAndSaysWhy()
    {
        Assert.Equal(
            $"{Name}  on      looks for waiting updates, in the tests only. It is on because nobody turned it off.",
            await Line()
        );
        var show = await Senn("plugin", "show", Name);
        Assert.Equal((0, ""), (show.Code, show.Errors));
        Assert.StartsWith(
            $"{Name} is on, because nobody turned it off. It looks for waiting updates, in the tests only.\n",
            show.Out
        );
        Assert.DoesNotContain("Off when:", show.Out);
        Assert.Matches("(?m)^other +off +does nothing$", (await Senn("plugins")).Out); // the others are as before
        Assert.False(Path.Exists(Data)); // nobody decided anything
        Assert.Equal(
            "30",
            new RecordStore(Data).LoadPluginSettings(Usual).ChoiceOf(MadeUpPlugins.ByItself).Values["wait"]
        );
    }

    [Fact]
    public async Task OffIsRememberedWhateverComesAfter()
    {
        Assert.Equal(
            (0, $"{Name} is off, and stays off until you turn it on. {TestProbes.CountsFor(Data)}\n", ""),
            await Senn("plugin", "off", Name)
        );
        Assert.True(File.Exists(Settings));
        Assert.False(IsOn());
        Assert.Matches($"^{Name}  off     looks for waiting updates, in the tests only$", await Line());
        Assert.StartsWith($"{Name} is off. It looks", (await Senn("plugin", "show", Name)).Out);

        // Another one goes on and off.
        await Senn("plugin", "on", "other");
        Assert.False(IsOn());
        await Senn("plugin", "off", "other");
        Assert.False(IsOn());
        // Another version of Senn does not have it, somebody uses that, and then comes back. Or one has more.
        IReadOnlyList<Plugin> without = [.. PluginList.All, Other];
        Assert.Equal((0, ""), await Senn(without, "plugins") is var r ? (r.Code, r.Errors) : default);
        await Senn(without, "plugin", "on", "other");
        await Senn(without, "plugin", "off", "other");
        Assert.False(IsOn());
        Assert.False(IsOn([.. Usual, Other with { Name = "one-more", OnUnlessOff = true }]));
        // Once more changes nothing.
        var before = File.ReadAllText(Settings);
        Assert.Equal(0, (await Senn("plugin", "off", Name)).Code);
        Assert.Equal(before, File.ReadAllText(Settings));
    }

    [Fact]
    public async Task OffIsRememberedInAFolderNamedFromHere()
    {
        var data = Path.GetRelativePath(Environment.CurrentDirectory, Data);
        Assert.True(IsOn(data: data));
        Assert.Equal(
            (0, ""),
            await Senn("plugin", "off", Name, "--data", data) is var r ? (r.Code, r.Errors) : default
        );
        Assert.False(IsOn(data: data));
        Assert.False(IsOn());
    }

    [Fact]
    public async Task OnBringsItBack()
    {
        await Senn("plugin", "off", Name);
        Assert.StartsWith(
            $"{Name} is on, from the next visit on. {TestProbes.CountsFor(Data)}\n",
            (await Senn("plugin", "on", Name)).Out
        );
        Assert.True(IsOn());
        Assert.Equal($"{Name}  on      looks for waiting updates, in the tests only", await Line()); // now somebody did say so
        await Senn("plugin", "off", Name);
        Assert.False(IsOn());
    }

    [Fact]
    public void AFileFromBeforeOrByHandIsRead()
    {
        void Holds(string text) => _ours.Add("data/plugins.json", text);
        Holds("""{"on": {}}""");
        Assert.True(IsOn());
        Holds("""{"on": {}, "off": null}""");
        Assert.True(IsOn());
        Holds(
            "{\"on\": {\""
                + Name
                + "\": {\"options\": [], \"values\": {\"wait\": \"30\"}}}, \"off\": [\""
                + Name
                + "\"]}"
        );
        Assert.False(IsOn()); // both: then off
        Holds("""{"on": {}, "off": ["terminal", "of-tomorrow"]}""");
        Assert.All(Usual.Where(p => p.Name != "hello"), p =>
            Assert.Equal(p.AlwaysThere || p.OnUnlessOff, new RecordStore(Data).LoadPluginSettings(Usual).IsOn(p))
        );
    }

    /// <summary>It may have been off in there. And getting out of it must not turn it on.</summary>
    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("""{"on": {}, "off": "all"}""")]
    [InlineData("""{"on": {"of-tomorrow": {"options": [], "values": {}}}}""")]
    public async Task SettingsWeCannotUseTurnItOff(string text)
    {
        foreach (var way in new[] { "on", "off" })
        {
            _ours.Add("data/plugins.json", text);
            Assert.False(IsOn());
            Assert.EndsWith(
                $"  off     looks for waiting updates, in the tests only. It is off because {NotKept}.",
                await Line()
            );
            Assert.StartsWith($"{Name} is off, because {NotKept}. It looks", (await Senn("plugin", "show", Name)).Out);
            var r = await Senn("plugin", way, "other");
            Assert.Equal((0, ""), (r.Code, r.Errors));
            Assert.Null(new RecordStore(Data).LoadPluginSettings(Usual).Unusable);
            Assert.False(IsOn());
        }
        _ours.Add("data/plugins.json", text);
        await Senn("plugin", "on", Name);
        Assert.True(IsOn());
        _ours.Add("data/plugins.json", text);
        Assert.Equal(
            (
                0,
                $"We could not use the settings, so we started over. Every plugin that can be off is off, and stays off until you turn it on. {TestProbes.CountsFor(Data)}\n"
            ),
            await Senn("plugin", "off", Name) is var off ? (off.Code, off.Out) : default
        );
        Assert.False(IsOn());
    }

    [Fact]
    public async Task WhereWeCannotKeepAnythingItIsOff()
    {
        TempTree.NotAsRoot();
        // Nobody but we could change it, and we cannot either.
        Directory.CreateDirectory(Data, (UnixFileMode)0b101_000_000);
        Assert.False(IsOn());
        Assert.EndsWith($"It is off because {NotKept}.", await Line());
        Assert.False(IsOn(data: Path.Combine(Data, "not/there/yet")));
        var me = Accounts.Read("/", []).User(FileStat.OwnUser());
        var closed =
            $"We cannot write in {Data}. It belongs to {me}, as it should, and is closed all the same. The data folder and everything in it has to belong to the account that runs Senn, and that account has to be able to read and write it.";
        Assert.Equal(
            (
                1,
                "",
                $"We could not write down that {Name} is off: we could not read or write in {Data}. It is off as long as that is so. After that it may be on again. So turn it off once more when we can write there. {closed}\n"
            ),
            await Senn("plugin", "off", Name)
        );
        Assert.Equal((1, "", $"We could not read or write in {Data}. {closed}\n"), await Senn("plugin", "on", Name));
        File.SetUnixFileMode(Data, (UnixFileMode)0b111_000_000);
        Assert.True(IsOn());
    }

    [Fact]
    public async Task WhereOthersCouldChangeItOrNoFolderCanBeItIsOff()
    {
        TempTree.OnlyAsANormalUser();
        using var open = TempTree.Open();
        Assert.False(IsOn(data: open.Root));
        Assert.False(IsOn(data: Path.Combine(open.Root, "not/there/yet")));
        foreach (var way in new[] { "off", "on" })
        {
            var said = await Senn("plugin", way, Name, "--data", open.Root);
            Assert.Equal((2, ""), (said.Code, said.Out));
            Assert.Contains($"e cannot use {open.Root}: others could change it, or a folder above it. ", said.Errors);
            Assert.EndsWith("every plugin that can be off is off there.\n", said.Errors);
            Assert.Contains($"\"{Name}\"", File.ReadAllText(Path.Combine(open.Root, "plugins.json"))); // the off is there, whatever comes after
            Assert.False(IsOn(data: open.Root));
        }
        // A file is in the place of the folder.
        Assert.False(IsOn(data: _ours.Add("in-the-way")));
        // To ask leaves nothing behind.
        Assert.True(IsOn(data: Path.Combine(_ours.Root, "new")));
        Assert.DoesNotContain(Directory.EnumerateFileSystemEntries(_ours.Root), e =>
            e.Contains("write-test") || e.EndsWith("new")
        );
    }

    [Fact]
    public async Task ItCanTurnItselfOff()
    {
        var variable = "SENN_MADE_UP_QUIET"; // nobody else in the tests knows it
        var plugins = When(new("quiet", a => a.Variable(variable) is not null), new("no_place", a => !a.CanKeep));
        Assert.True(IsOn(plugins));
        Assert.Contains(
            "\nOff when:  the variable SENN_MADE_UP_QUIET is set; there is no place for its file\n",
            (await Senn(plugins, "plugin", "show", Name)).Out
        );
        try
        {
            Environment.SetEnvironmentVariable(variable, "1");
            Assert.False(IsOn(plugins));
            Assert.EndsWith(
                "  off     looks for waiting updates, in the tests only. It is off because the variable SENN_MADE_UP_QUIET is set.",
                await Line(plugins)
            );
            Assert.StartsWith(
                $"{Name} is off, because the variable SENN_MADE_UP_QUIET is set. It looks",
                (await Senn(plugins, "plugin", "show", Name)).Out
            );
            // It goes before what somebody chose.
            Assert.StartsWith(
                $"You turned {Name} on. It is still off, because the variable SENN_MADE_UP_QUIET is set. {TestProbes.CountsFor(Data)}\n",
                (await Senn(plugins, "plugin", "on", Name)).Out
            );
            Assert.False(IsOn(plugins));
            // And off is remembered also while it is off already.
            Assert.Equal(0, (await Senn(plugins, "plugin", "off", Name)).Code);
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, null);
        }
        Assert.False(IsOn(plugins));
        await Senn(plugins, "plugin", "on", Name);
        Assert.True(IsOn(plugins));

        // One that breaks counts as yes.
        Assert.False(IsOn(When(new OffWhen("quiet", _ => throw new InvalidOperationException()))));
        // It is asked only when it would be on, and also for one that somebody turned on.
        await Senn(plugins, "plugin", "off", Name);
        Assert.DoesNotContain(Name, new RecordStore(Data).LoadPluginSettings(plugins, _ => "1").OffNow.Keys);
    }

    [Fact]
    public void ItsOwnReasonComesBeforeOurs()
    {
        TempTree.NotAsRoot();
        var plugins = When(new OffWhen("no_place", a => !a.CanKeep));
        Directory.CreateDirectory(Path.Combine(_ours.Root, "closed"), (UnixFileMode)0b101_000_000);
        Assert.Equal(
            "there is no place for its file",
            new RecordStore(Path.Combine(_ours.Root, "closed")).LoadPluginSettings(plugins).OffNow[Name]
        );
    }

    private const string InDoubt =
        $"we could not tell whether you had turned it off. \"senn plugin on {MadeUpPlugins.Name}\" turns it on";
    private static readonly IReadOnlyList<Plugin> Before = [.. PluginList.All, Other];

    private void Open() => File.SetUnixFileMode(Data, (UnixFileMode)0b111_111_111);

    /// <summary>A folder that is open to others, an off in it, and a visit that closes the folder.</summary>
    [Fact]
    public async Task AnOffInAnOpenFolderStays()
    {
        TempTree.OnlyAsANormalUser();
        Directory.CreateDirectory(Data);
        Open();
        var said = await Senn("plugin", "off", Name);
        Assert.Equal((2, ""), (said.Code, said.Out));
        Assert.StartsWith(
            $"{Name} is off, and we wrote that down. But we cannot use {Data}: others could change it, or a folder above it. ",
            said.Errors
        );
        Assert.Equal([PluginSettings.InDoubt, Name], new RecordStore(Data).LoadPluginSettings(Usual).Settings.Off!);
        Assert.False(IsOn());
        Assert.DoesNotContain("pro.updates", (await Visit(Usual)).Runner.Asked);
        Assert.Equal((UnixFileMode)0b111_000_000, File.GetUnixFileMode(Data));
        Assert.False(IsOn());
    }

    /// <summary>The off was kept, and the folder was opened later. No command throws it away.</summary>
    [Theory]
    [InlineData("on", "other")]
    [InlineData("off", "other")]
    [InlineData("off", Name)]
    [InlineData("on", Name)]
    public async Task AnOffFromBeforeTheFolderWasOpenStays(string way, string whose)
    {
        TempTree.OnlyAsANormalUser();
        await Senn("plugin", "off", Name);
        Open();
        Assert.Equal(2, (await Senn("plugin", way, whose)).Code);
        Assert.Contains($"\"{Name}\"", File.ReadAllText(Settings));
        File.SetUnixFileMode(Data, (UnixFileMode)0b111_000_000);
        Assert.False(IsOn());
        Open();
        Assert.DoesNotContain("pro.updates", (await Visit(Usual)).Runner.Asked);
        Assert.False(IsOn());
    }

    /// <summary>While it was open, others could have taken the off away, or put an older file of ours back. So it is off, also in the next version of Senn.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AfterAFolderWasOpenItIsOff(bool putBack, bool withoutIt)
    {
        TempTree.OnlyAsANormalUser();
        await Senn("plugin", "on", Name);
        var on = File.ReadAllText(Settings);
        await Senn("plugin", "off", Name);
        Open();
        if (putBack)
        {
            File.WriteAllText(Settings, on);
        }
        else
        {
            File.Delete(Settings);
        }

        var visit = await Visit(withoutIt ? Before : Usual, says: putBack && withoutIt); // it does not know what is on there
        if (!withoutIt) // an older Senn has this check as one of its own
        {
            Assert.DoesNotContain("pro.updates", visit.Runner.Asked);
        }

        Assert.False(IsOn());
        if (!(putBack && withoutIt)) // that one could not tell which of its names is on by itself, so the name itself is among the offs
        {
            Assert.EndsWith(
                $"  off     looks for waiting updates, in the tests only. It is off because {InDoubt}.",
                await Line()
            );
        }

        _visits++;
        Assert.DoesNotContain("pro.updates", (await Visit(Usual)).Runner.Asked); // and it stays so
        Assert.Equal(0, (await Senn("plugin", "on", Name)).Code);
        Assert.True(IsOn());
        _visits++;
        Assert.Contains("pro.updates", (await Visit(Usual)).Runner.Asked);
    }

    /// <summary>The disk is full, somebody says off, and later there is room again.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnOffThatDidNotFitLeavesAMark(bool wasOn)
    {
        await Senn("plugin", "on", "other");
        if (wasOn)
        {
            await Senn("plugin", "on", Name);
        }

        var before = File.ReadAllText(Settings);
        var full = new RecordStore(Data, file =>
        {
            if (file.EndsWith("plugins.json"))
            {
                throw new IOException("made up: no space left");
            }
        });
        Assert.Throws<IOException>(() => full.ChangePluginSettings(Usual, s => s.Without(Name), isOff: true));
        Assert.Equal(before, File.ReadAllText(Settings));

        Assert.False(IsOn());
        Assert.EndsWith($"It is off because {InDoubt}.", await Line());
        Assert.DoesNotContain("pro.updates", (await Visit(Usual)).Runner.Asked);
        Assert.True(new RecordStore(Data).LoadPluginSettings(Usual).IsOn(Other));
        // The next command that saves takes it along, whatever it is about.
        Assert.Equal(0, (await Senn("plugin", "on", "other")).Code);
        Assert.Equal(["plugins.json"], Directory.EnumerateFiles(Data).Select(Path.GetFileName));
        Assert.False(IsOn());
        await Senn("plugin", "on", Name);
        Assert.True(IsOn());
    }

    /// <summary>What somebody turned on that needs turning on is not in doubt.</summary>
    [Fact]
    public async Task WhatNeedsTurningOnStaysOnAfterAFolderWasOpen()
    {
        TempTree.OnlyAsANormalUser();
        await Senn("plugin", "on", "other");
        Open();
        await Visit(Usual);
        Assert.True(new RecordStore(Data).LoadPluginSettings(Usual).IsOn(Other));
        Assert.False(IsOn());
    }

    /// <summary>We could not write in it, somebody said off, and then a visit repairs the folder.</summary>
    [Theory]
    [InlineData(0b101_000_000)]
    [InlineData(0b110_000_000)] // we may write in it, and not enter
    public async Task AFolderThatAVisitRepairsWasInDoubt(int mode)
    {
        TempTree.NotAsRoot();
        Directory.CreateDirectory(Data);
        File.SetUnixFileMode(Data, (UnixFileMode)mode);
        Assert.False(IsOn());
        if ((mode & 0b001_000_000) != 0)
        {
            Assert.EndsWith($"It is off because {NotKept}.", await Line());
        }
        else
        {
            Assert.StartsWith("We may not look into the data folder ", (await Senn("plugins")).Errors);
        }

        var said = await Senn("plugin", "off", Name);
        Assert.Equal((1, ""), (said.Code, said.Out));
        Assert.StartsWith($"We could not write down that {Name} is off: ", said.Errors);
        Assert.DoesNotContain("pro.updates", (await Visit(Usual)).Runner.Asked);
        Assert.False(IsOn());
    }

    private const string ForNow =
            "It is off as long as that is so. After that it may be on again. So turn it off once more when we can write there.",
        Stays = "It is off all the same, and stays off until you turn it on.",
        NoWriting = " It is also off when the variable SENN_MADE_UP_QUIET is set. For that we write nothing.";

    /// <summary>An off that we could not write down: what is said about now and about later is so, now and after the folder is repaired by hand.</summary>
    /// <param name="before">What is typed first, one after the other.</param>
    /// <param name="quiet">null: nothing on its label turns it off by itself.</param>
    [Theory]
    [InlineData(Name, "", 0b101_000_000, null, ForNow, false, true)]
    [InlineData(Name, "on " + Name, 0b101_000_000, null, ForNow, false, true)]
    [InlineData(Name, "", 0b101_000_000, false, ForNow + NoWriting, false, true)]
    [InlineData(Name, "", 0b110_000_000, null, ForNow, false, true)]
    [InlineData(
        "other",
        "on other",
        0b101_000_000,
        null,
        "So it is still on. Turn it off once more when we can write there.",
        true,
        true
    )]
    [InlineData(
        "other",
        "on other",
        0b101_000_000,
        false,
        "So it is still on. Turn it off once more when we can write there." + NoWriting,
        true,
        true
    )]
    [InlineData(
        "other",
        "on other",
        0b101_000_000,
        true,
        "It is off only because the variable SENN_MADE_UP_QUIET is set. So turn it off once more when we can write there.",
        false,
        false
    )]
    [InlineData("other", "on other", 0b110_000_000, null, ForNow, false, true)] // we cannot see that it was on
    [InlineData("other", "", 0b101_000_000, false, "It was not on, and that stays so.", false, false)]
    public async Task AnOffThatWeCouldNotWriteDownSaysWhatIsTrue(
        string whose,
        string before,
        int mode,
        bool? quiet,
        string says,
        bool now,
        bool later
    )
    {
        TempTree.NotAsRoot();
        IReadOnlyList<Plugin> plugins =
        [
            .. Usual.Select(p =>
                p.Name != whose || quiet is not { } so
                    ? p
                    : p with
                    {
                        Label = p.Label with { OffWhen = [new("quiet", _ => so)] },
                        Words = key =>
                            key.EndsWith("off_when.quiet") ? "the variable SENN_MADE_UP_QUIET is set" : p.Words!(key),
                    }
            ),
        ];
        var plugin = plugins.Single(p => p.Name == whose);
        bool On() => new RecordStore(Data).LoadPluginSettings(plugins).IsOn(plugin);
        Directory.CreateDirectory(Data, (UnixFileMode)0b111_000_000);
        if (before != "")
        {
            await Senn(plugins, ["plugin", .. before.Split(' ')]);
        }

        File.SetUnixFileMode(Data, (UnixFileMode)mode);
        Assert.Equal(
            (
                1,
                "",
                $"{Shut.After($"We could not write down that {whose} is off: we could not read or write in {Data}. {says}", Data)}\n"
            ),
            await Senn(plugins, "plugin", "off", whose)
        );
        Assert.Equal(now, On());
        File.SetUnixFileMode(Data, (UnixFileMode)0b111_000_000);
        Assert.Equal(later, On());
    }

    /// <summary>The settings cannot be replaced, and the mark fits. That is as good for one that is on by itself, and no help for the other kind.</summary>
    [Fact]
    public async Task AnOffThatLeftOnlyAMarkSaysThatItStays()
    {
        Directory.CreateDirectory(Settings);
        var said = await Senn("plugin", "off", Name);
        Assert.Equal(
            (
                1,
                $"{Shut.After($"We could not write down that {Name} is off: we could not read or write in {Data}. {Stays}", Data)}\n"
            ),
            (said.Code, said.Errors)
        );
        Assert.Contains($" {ForNow} ", (await Senn("plugin", "off", "other")).Errors);
        Directory.Delete(Settings);
        Assert.False(IsOn());
    }

    /// <summary>Not even a mark, and our doubt from before is in the settings.</summary>
    [Fact]
    public async Task AnOffThatWasInDoubtBeforeStays()
    {
        TempTree.NotAsRoot();
        _ours.Add("data/plugins.json", """{"on": {}, "off": ["*"]}""");
        File.SetUnixFileMode(Data, (UnixFileMode)0b101_000_000);
        Assert.Contains($" {Stays} ", (await Senn("plugin", "off", Name)).Errors);
        Assert.False(Path.Exists(Path.Combine(Data, "plugins.doubt")));
        File.SetUnixFileMode(Data, (UnixFileMode)0b111_000_000);
        Assert.False(IsOn());
    }

    /// <summary>Somebody could not write their off down while another one of us was saving. The one who saves takes only the doubt away that they read.</summary>
    [Fact]
    public async Task AMarkThatComesWhileAnotherOneSavesStays()
    {
        await Senn("plugin", "on", Name);
        var mark = Path.Combine(Data, "plugins.doubt");
        new RecordStore(Data, file =>
        {
            if (file == Settings)
            {
                File.WriteAllText(mark, "");
            }
        }).ChangePluginSettings(Usual, s => s.With("other", PluginChoice.None), isOff: false);
        Assert.True(File.Exists(mark));
        Assert.False(IsOn());
    }

    /// <summary>What a plugin says about itself is its code. It runs in its name, wherever the core asks.</summary>
    [Fact]
    public async Task WhatTheCoreAsksAPluginRunsAsThePlugin()
    {
        var asked = new List<string?>();
        bool Hear(bool answer)
        {
            asked.Add(Asker.Current?.Name);
            return answer;
        }
        var plugin = MadeUpPlugins.ByItself with
        {
            Label = MadeUpPlugins.ByItself.Label with
            {
                Needs = [new("list", _ => Hear(true))],
                OffWhen = [new("quiet", _ => Hear(false))],
            },
        };
        await Senn([.. PluginList.All, plugin], "plugin", "show", Name);
        Assert.True(asked.Count >= 2);
        Assert.All(asked, name => Assert.Equal(Name, name));
        Assert.Null(Asker.Current);
    }

    /// <summary>Nothing is on in it, and somebody else can write in the file itself. Then it may have been more before.</summary>
    [Fact]
    public async Task AnEmptyFileThatOthersCanChangeIsSaid()
    {
        TempTree.OnlyAsANormalUser();
        Directory.CreateDirectory(Data, (UnixFileMode)0b111_000_000);
        _ours.Add("data/plugins.json", """{"on": {}}""", (UnixFileMode)0b110_110_110);
        Assert.Equal("plugin.open_itself", new RecordStore(Data).LoadPluginSettings(Usual).Unusable);
        Assert.False(IsOn());
        Assert.Contains("others could change it", (await Senn("plugins")).Errors);
    }

    /// <summary>The settings were no use already when the folder was opened. The offs in them stay.</summary>
    [Fact]
    public async Task AnOffInSettingsWeCannotUseStaysInAnOpenFolder()
    {
        TempTree.OnlyAsANormalUser();
        _ours.Add("data/plugins.json", $$"""{"on": {}, "of": [], "off": ["{{Name}}", "another"]}""");
        Open();
        Assert.Equal(2, (await Senn("plugin", "off", "other")).Code);
        Assert.Equal(
            [Name, "another", PluginSettings.InDoubt, "other"],
            new RecordStore(Data).LoadPluginSettings(Usual).Settings.Off!
        );
    }

    /// <summary>
    /// A visit that cannot write down its doubt goes on: what it finds out may be just why. An empty file still fits on a
    /// full disk, and stands for the doubt. When not even that fits, the folder stays open, so that the next visit still sees it.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ADoubtThatDidNotFitIsSeenAgain(bool anEmptyFileFits)
    {
        Directory.CreateDirectory(Data);
        Open();
        var mode = File.GetUnixFileMode(Data);
        var isFull = true;
        var full = new RecordStore(Data, file =>
        {
            if (isFull && (file.EndsWith("plugins.json") || !anEmptyFileFits))
            {
                throw new IOException("made up: no space left");
            }
        });
        full.Prepare(Usual);
        Assert.Equal(anEmptyFileFits ? (UnixFileMode)0b111_000_000 : mode, File.GetUnixFileMode(Data));
        Assert.Equal(anEmptyFileFits, File.Exists(Path.Combine(Data, "plugins.doubt")));
        // It is off in this visit, also when there is room again a moment later.
        isFull = false;
        File.SetUnixFileMode(Data, (UnixFileMode)0b111_000_000);
        Assert.False(full.LoadPluginSettings(Usual).IsOn(MadeUpPlugins.ByItself));
        File.SetUnixFileMode(Data, mode);
        new RecordStore(Data).Prepare(Usual);
        Assert.False(IsOn());
    }

    /// <summary>
    /// That the folder is open to all is the only thing here that tells of a doubt. A visit that stops at what is in the
    /// folder leaves that as it was, or the next one would see a closed folder without an off, and turn it on.
    /// </summary>
    [Fact]
    public void AVisitThatStopsLeavesTheDoubtForTheNextOne()
    {
        Directory.CreateDirectory(Data);
        Open();
        var mode = File.GetUnixFileMode(Data);
        var inTheWay = Path.Combine(Data, "answers");
        File.WriteAllText(inTheWay, "");
        Assert.ThrowsAny<IOException>(() => new RecordStore(Data).Prepare(Usual));
        Assert.Equal(mode, File.GetUnixFileMode(Data));
        Assert.Equal([inTheWay], Directory.EnumerateFileSystemEntries(Data));
        File.Delete(inTheWay);
        new RecordStore(Data).Prepare(Usual);
        Assert.False(IsOn());
    }

    /// <summary>
    /// A Senn that can make files and put nothing in them, as on a full disk. It shows the whole note, as ever, and says that
    /// it is not saved. That the mark is there afterwards shows that the disk was found to be full: an empty file fits.
    /// </summary>
    [Theory]
    [InlineData("checkup", false)]
    [InlineData("checkup", true)]
    [InlineData("weekly", false)]
    [InlineData("weekly", true)]
    public async Task OnAFullDiskAVisitStillShowsItsNote(string command, bool used)
    {
        using var tree = new TempTree();
        async Task<(int Code, string Said)> Look(string shell)
        {
            using var senn = OpinionTests.Senn(
                shell + "exec \"$@\" 2>&1",
                command,
                "--root",
                tree.Root,
                "--data",
                Data,
                "--docker-socket",
                TestProbes.NoSocket
            );
            var said = await senn.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
            await senn.WaitForExitAsync(TestContext.Current.CancellationToken);
            return (senn.ExitCode, said);
        }
        Directory.CreateDirectory(Data, (UnixFileMode)0b111_000_000);
        if (used)
        {
            Assert.Equal(0, (await Look("")).Code);
        }
        // No file may get longer than nothing. The signal that the system sends then would end it, so it is not to come. The last one is for .NET, which has a file of its own.
        var full = await Look("ulimit -f 0; trap '' XFSZ; export DOTNET_EnableWriteXorExecute=0; ");
        Assert.True(full.Code == 1, full.ToString());
        Assert.Contains("# Check-up of", full.Said); // a weekly one too: it cannot compare with what is not saved
        Assert.Contains($"We could not save this visit in {Data}.", full.Said);
        Assert.Contains($"We cannot write in {Data}. The disk may be full, or nobody may write on it.", full.Said);
        Assert.True(File.Exists(Path.Combine(Data, "plugins.doubt")));
        Assert.Equal(used, File.Exists(Settings)); // the first visit had written them
        Assert.False(IsOn());
    }

    /// <summary>The settings from before a save and the doubt from after it must never be seen together: for that visit the plugin would be on.</summary>
    [Fact]
    public async Task ASaveInBetweenHidesNoDoubt()
    {
        var on = await Senn("plugin", "on", Name) is var _ ? File.ReadAllText(Settings) : "";
        var mark = Path.Combine(Data, "plugins.doubt");
        File.WriteAllText(mark, "");
        var (done, looks) = (false, 0);
        using var starting = new ReaderWriterLockSlim(); // nobody looks while the test puts everything back
        var readers = Enumerable
            .Range(0, 4)
            .Select(_ =>
                Task.Run(
                    () =>
                    {
                        var seenOn = 0;
                        for (; !Volatile.Read(ref done); Interlocked.Increment(ref looks))
                        {
                            starting.EnterReadLock();
                            seenOn += IsOn() ? 1 : 0;
                            starting.ExitReadLock();
                        }
                        return seenOn;
                    },
                    TestContext.Current.CancellationToken
                )
            )
            .ToArray();
        for (var waited = System.Diagnostics.Stopwatch.StartNew(); waited.Elapsed < TimeSpan.FromSeconds(3); )
        {
            new RecordStore(Data).ChangePluginSettings(Usual, s => s.Without("other"), isOff: true); // takes the doubt along
            starting.EnterWriteLock();
            File.WriteAllText(mark, "");
            File.WriteAllText(Settings, on);
            starting.ExitWriteLock();
            Thread.Sleep(1);
        }
        Volatile.Write(ref done, true);
        var seen = (await Task.WhenAll(readers)).Sum();
        Assert.True(seen == 0 && looks > 100, $"on {seen} times in {looks} looks");
    }

    /// <summary>A command that ends hard in between leaves both, and never neither.</summary>
    [Fact]
    public async Task TheMarkGoesOnlyWhenItsDoubtIsWrittenDown()
    {
        await Senn("plugin", "on", Name);
        var mark = Path.Combine(Data, "plugins.doubt");
        File.WriteAllText(mark, "");
        var there = new List<bool>();
        new RecordStore(Data, file =>
        {
            if (file == Settings)
            {
                there.Add(File.Exists(mark));
            }
        }).ChangePluginSettings(Usual, s => s.Without("other"), isOff: true);
        Assert.Equal([true], there);
        Assert.False(File.Exists(mark));
        Assert.False(IsOn());
    }

    /// <summary>Somebody turns something on or off while a visit runs. An off counts at once, and an on from the next visit on, as we say.</summary>
    [Fact]
    public async Task AnOffReachesAVisitThatIsRunning()
    {
        async Task<IReadOnlyList<string>> During(params string[] typed)
        {
            var asked = MadeUpServer.NoPort();
            var typing = new Typing(() => Senn(typed));
            _visits++;
            Assert.Equal(
                0,
                await Program.RunAsync(
                    ["checkup", "--data", Data, "--root", _tree.Root, "--docker-socket", TestProbes.NoSocket],
                    new StringWriter(),
                    new StringWriter(),
                    (_, _) => asked,
                    new FixedClock(FixedClock.Now.AddHours(_visits)),
                    [typing, .. TestProbes.With(TestProbes.NoDial)],
                    TestContext.Current.CancellationToken,
                    plugins: Usual
                )
            );
            Assert.Equal(0, typing.Code);
            return [.. asked.Asked];
        }
        Assert.Contains("pro.updates", await During("plugins"));
        Assert.DoesNotContain("pro.updates", await During("plugin", "off", Name));
        Assert.DoesNotContain("pro.updates", await During("plugin", "on", Name));
        Assert.Contains("pro.updates", await During("plugins"));
        Assert.Contains($"\"{Name}\"", File.ReadAllText(Settings));
    }

    /// <summary>What it was given goes with the settings that we just looked at, because those are the ones whose files we checked.</summary>
    [Fact]
    public async Task APluginRunsWithWhatTheSettingsSayWhenItStarts()
    {
        var given = "";
        await Program.RunAsync(
            ["checkup", "--data", Data, "--root", _tree.Root, "--docker-socket", TestProbes.NoSocket],
            new StringWriter(),
            new StringWriter(),
            (_, _) => MadeUpServer.NoPort(),
            new FixedClock(FixedClock.Now),
            [
                new Typing(() => Senn("plugin", "on", Name, "--wait", "45")),
                new Typing(() => Task.FromResult((0, "", "")))
                {
                    Id = MadeUpPlugins.Probe,
                    Hears = env => given = env.Choice!.Values["wait"],
                },
            ],
            TestContext.Current.CancellationToken,
            plugins: Usual
        );
        Assert.Equal("45", given);
    }

    /// <summary>The settings stop being usable while a visit runs. Then its note says so, as it does when they were like that before.</summary>
    [Fact]
    public async Task ANoteSaysWhatHappenedToTheSettingsWhileItsVisitRan()
    {
        async Task<string> During(Action change)
        {
            var (asked, output) = (MadeUpServer.NoPort(), new StringWriter());
            _visits++;
            Assert.Equal(
                0,
                await Program.RunAsync(
                    ["checkup", "--data", Data, "--root", _tree.Root, "--docker-socket", TestProbes.NoSocket],
                    output,
                    new StringWriter(),
                    (_, _) => asked,
                    new FixedClock(FixedClock.Now.AddHours(_visits)),
                    [
                        new Typing(() =>
                        {
                            change();
                            return Task.FromResult((0, "", ""));
                        }),
                        .. TestProbes.With(TestProbes.NoDial),
                    ],
                    TestContext.Current.CancellationToken,
                    plugins: MadeUpPlugins.WithLook
                )
            );
            Assert.DoesNotContain("pro.updates", asked.Asked);
            return CheckupTests.Section(output.ToString(), "What we could not see");
        }
        using var open = TempTree.Open();
        var link = Path.Combine(_ours.Root, "link");
        File.CreateSymbolicLink(link, _ours.Add("asks"));
        new RecordStore(Data).SavePluginSettings(
            PluginSettings.None.With(
                Name,
                new([], new Dictionary<string, string> { ["program"] = link, ["lists"] = "/b" })
            )
        );
        Assert.Contains(
            $"The plugin {Name} did not run. We cannot use {NoteRenderer.Escape(link)}: ",
            await During(() =>
            {
                File.Delete(link);
                File.CreateSymbolicLink(link, open.Add("asks"));
            })
        );
        File.Delete(link);
        File.CreateSymbolicLink(link, Path.Combine(_ours.Root, "asks"));
        Assert.Contains(
            "We could not use plugins.json: we cannot read it.",
            await During(() => File.WriteAllText(Settings, "{"))
        );
    }

    private sealed class Typing(Func<Task<(int Code, string Out, string Errors)>> type) : IProbe
    {
        public int Code { get; private set; } = -1;
        public Action<ProbeEnv>? Hears { get; init; }
        public string Id { get; init; } = "host.typing";
        public string Title => Id;

        public async Task<Observation> RunAsync(ProbeEnv env, CancellationToken ct)
        {
            Hears?.Invoke(env);
            Code = (await type()).Code;
            return new Observation(Id, Sight.NotPresent, "made up", null, env.Clock.GetUtcNow(), null);
        }
    }

    /// <summary>Whoever reads the answer may be somewhere else by then.</summary>
    [Fact]
    public async Task TheAnswerNamesTheFolderInFull()
    {
        var typed = Path.GetRelativePath(Environment.CurrentDirectory, Data);
        Assert.False(Path.IsPathRooted(typed));
        foreach (var way in new[] { "off", "on" })
        {
            Assert.EndsWith(
                $" {TestProbes.CountsFor(Data)}",
                (await Senn("plugin", way, Name, "--data", typed)).Out.Split('\n')[0]
            );
        }
    }

    /// <summary>A visit waits for its turn too, and nobody waits for ever.</summary>
    [Fact]
    public async Task WhoeverWritesTakesTheFolderForItself()
    {
        Directory.CreateDirectory(Data);
        Open();
        Task visit;
        using (FolderLock.Take(Data))
        {
            visit = Task.Run(() => new RecordStore(Data).Prepare(Usual), TestContext.Current.CancellationToken);
            await Task.Delay(400, TestContext.Current.CancellationToken);
            Assert.False(File.Exists(Settings));
            var waited = System.Diagnostics.Stopwatch.StartNew();
            Assert.Throws<IOException>(() => FolderLock.Take(Data, TimeSpan.FromSeconds(0.02)));
            Assert.InRange(waited.Elapsed.TotalSeconds, 0, 5);
        }
        await visit;
        Assert.True(File.Exists(Settings));
    }

    /// <summary>Looking while another one of us replaces the file is no reason to say that others could change it.</summary>
    [Fact]
    public async Task ReadingWhileSomebodySavesIsNoTrouble()
    {
        await Senn("plugin", "on", "other");
        var done = false;
        var saving = Task.Run(
            () =>
            {
                for (var on = true; !Volatile.Read(ref done); on = !on)
                {
                    new RecordStore(Data).ChangePluginSettings(
                        Usual,
                        s => on ? s.Without(Name) : s.With(Name, PluginChoice.None),
                        isOff: on
                    );
                }
            },
            TestContext.Current.CancellationToken
        );
        for (var waited = System.Diagnostics.Stopwatch.StartNew(); waited.Elapsed < TimeSpan.FromSeconds(1.5); )
        {
            Assert.Null(new RecordStore(Data).LoadPluginSettings(Usual).Unusable);
        }

        Volatile.Write(ref done, true);
        await saving;
    }

    /// <summary>Two at once, many times. What a command says is so afterwards.</summary>
    [Fact]
    public async Task TwoCommandsAtOnceLoseNothing()
    {
        for (var i = 0; i < 40; i++)
        {
            if (File.Exists(Settings))
            {
                File.Delete(Settings);
            }

            using var both = new Barrier(2);
            Task<(int Code, string Out, string Errors)> Go(params string[] args) =>
                Task.Run(() =>
                {
                    both.SignalAndWait();
                    return Senn(args);
                });
            var (off, on) = (Go("plugin", "off", Name), Go("plugin", "on", "other"));
            Assert.Equal(
                (0, $"{Name} is off, and stays off until you turn it on. {TestProbes.CountsFor(Data)}\n", ""),
                await off
            );
            Assert.Equal((0, ""), await on is var r ? (r.Code, r.Errors) : default);
            Assert.False(IsOn());
            Assert.True(new RecordStore(Data).LoadPluginSettings(Usual).IsOn(Other));
        }
    }

    /// <summary>The settings name something of a newer Senn. This one cannot use them, starts over, and does not know whose the off is.</summary>
    [Theory]
    [InlineData("""{"on": {"of-tomorrow": {"options": [], "values": {}}}, "off": ["NAME", "another"]}""")]
    [InlineData("""{"on": {}, "off": ["NAME"], "off": ["another"]}""")]
    [InlineData("""{"on": {}, "OFF": ["NAME", "another"]}""")]
    [InlineData("""{"on": {}, "off": ["NAME", "another", 7]}""")]
    [InlineData("""{"off": ["NAME", "another"], "on": {"x""")]
    public async Task StartingOverKeepsEveryOffItCanRead(string text)
    {
        foreach (var way in new[] { "on", "off" })
        {
            _ours.Add("data/plugins.json", text.Replace("NAME", Name));
            Assert.Equal((0, ""), await Senn(Before, "plugin", way, "other") is var r ? (r.Code, r.Errors) : default);
            Assert.Contains($"\"{Name}\"", File.ReadAllText(Settings));
            Assert.Contains("\"another\"", File.ReadAllText(Settings));
            Assert.False(IsOn());
            Assert.False(IsOn([.. Usual, Other with { Name = "one-more", OnUnlessOff = true }]));
        }
    }

    /// <summary>A slip in a file changed by hand. What it was to say, nobody knows.</summary>
    [Theory]
    [InlineData(
        """{"on": {}, "Off": ["NAME"]}""",
        "it has a field that we do not know, or has one twice. So every plugin that you turned on is off. Turn it on again with \"senn plugin on\". The field is \"Off\"."
    )]
    [InlineData(
        """{"on": {}, "of": ["NAME"]}""",
        "it has a field that we do not know, or has one twice. So every plugin that you turned on is off. Turn it on again with \"senn plugin on\". The field is \"of\"."
    )]
    [InlineData(
        """{"on": {}, "off": ["NAME"], "off": []}""",
        "it has a field that we do not know, or has one twice. So every plugin that you turned on is off. Turn it on again with \"senn plugin on\". The field is \"off\"."
    )]
    [InlineData(
        """{"on": {"other": {"options": [], "values": {}, "of": 1}}}""",
        "it has a field that we do not know, or has one twice. So every plugin that you turned on is off. Turn it on again with \"senn plugin on\". The field is \"of\"."
    )]
    [InlineData("""{"on": {}, "off": [null]}""", "we cannot read it")]
    public async Task ASlipInTheFileIsSaidAndTurnsItOff(string text, string says)
    {
        _ours.Add("data/plugins.json", text.Replace("NAME", Name));
        Assert.False(IsOn());
        var said = await Senn("plugins");
        Assert.Equal(1, said.Code);
        Assert.Contains(says, said.Errors);
    }

    [Fact]
    public async Task ANameThatWeDoNotKnowIsSaid()
    {
        _ours.Add("data/plugins.json", """{"on": {}, "off": ["Made-Up-Look", "helo"]}""");
        var said = await Senn("plugins");
        Assert.Equal((0, ""), (said.Code, said.Errors));
        Assert.Contains("\nTurned off, and not in this list: Made-Up-Look, helo.\n", said.Out);
    }

    /// <summary>No is no, also when a later version starts it another way.</summary>
    [Fact]
    public async Task AnOffForWhatNeedsTurningOnIsKeptToo()
    {
        Assert.Equal(
            (0, $"other was not on. It stays off until you turn it on. {TestProbes.CountsFor(Data)}\n", ""),
            await Senn("plugin", "off", "other")
        );
        var other = Other with { OnUnlessOff = true };
        Assert.False(new RecordStore(Data).LoadPluginSettings([.. PluginList.All, other]).IsOn(other));
        await Senn("plugin", "on", "other");
        await Senn("plugin", "off", "other");
        Assert.False(new RecordStore(Data).LoadPluginSettings([.. PluginList.All, other]).IsOn(other));
    }

    private async Task<(string Note, FakeRunner Runner)> Visit(
        IReadOnlyList<Plugin> plugins,
        string command = "checkup",
        string? data = null,
        bool says = false
    )
    {
        var (output, errors, runner) = (new StringWriter(), new StringWriter(), MadeUpServer.NoPort());
        Assert.Equal(
            0,
            await Program.RunAsync(
                [command, "--data", data ?? Data, "--root", _tree.Root, "--docker-socket", TestProbes.NoSocket],
                output,
                errors,
                (_, _) => runner,
                new FixedClock(FixedClock.Now.AddHours(_visits)),
                TestProbes.With(TestProbes.NoDial),
                TestContext.Current.CancellationToken,
                plugins: plugins
            )
        );
        Assert.Equal(says, errors.ToString().StartsWith($"We cannot use {Settings}: ", StringComparison.Ordinal));
        if (!says)
        {
            Assert.Equal("", errors.ToString());
        }

        return (output.ToString(), runner);
    }

    /// <summary>Off means the same as for a plugin that needs turning on: it does not run, nothing is gone, and the note is the same.</summary>
    [Theory]
    [InlineData("checkup")]
    [InlineData("weekly")]
    public async Task AVisitRunsItUntilItIsOff(string command)
    {
        Assert.Contains("pro.updates", (await Visit(Usual, command)).Runner.Asked);
        Assert.True(IsOn()); // a visit decides nothing
        var before = new RecordStore(Data).Load().Keys.Order(StringComparer.Ordinal).ToArray();
        await Senn("plugin", "off", Name);
        _visits++;
        var text = File.ReadAllText(Settings);
        var off = await Visit(Usual, command);
        Assert.DoesNotContain(off.Runner.Asked, a => a.StartsWith("pro.") || a.StartsWith("apt."));
        Assert.Equal(text, File.ReadAllText(Settings));
        Assert.Equal(before, new RecordStore(Data).Load().Keys.Order(StringComparer.Ordinal));
        Assert.All(
            new RecordStore(Data).Load().Values.Where(r => MadeUpPlugins.Rules.Contains(r.FindingInfo.Analytic.Uid)),
            r => Assert.NotEqual(FindingRecord.Gone, r.StatusId)
        );

        // The same two visits with one that somebody had turned on.
        var second = Path.Combine(_ours.Root, "second");
        IReadOnlyList<Plugin> needsIt = [.. PluginList.All, MadeUpPlugins.ByItself with { OnUnlessOff = false }, Other];
        new RecordStore(second).SavePluginSettings(
            PluginSettings.None.With(Name, new([], new Dictionary<string, string>()))
        );
        _visits = 0;
        await Visit(needsIt, command, second);
        await Senn(needsIt, "plugin", "off", Name, "--data", second);
        _visits++;
        Assert.Equal(
            off.Note.Replace(Data, "DATA"),
            (await Visit(needsIt, command, second)).Note.Replace(second, "DATA")
        );
        Assert.DoesNotContain("turned it off", off.Note);
    }

    [Fact]
    public async Task WhileItIsOffByItselfTheNoteSaysNoMoreThanWhenItIsOff()
    {
        var quiet = await Visit(When(new OffWhen("quiet", _ => true)));
        var second = Path.Combine(_ours.Root, "second");
        await Senn("plugin", "off", Name, "--data", second);
        Assert.Equal((await Visit(Usual, data: second)).Note.Replace(second, "DATA"), quiet.Note.Replace(Data, "DATA"));
        Assert.DoesNotContain(quiet.Runner.Asked, a => a.StartsWith("pro."));
        Assert.Equal(
            Sight.Off,
            new RecordStore(Data)
                .ReadObservations(new RecordStore(Data).LastVisit()!)
                .Single(o => o.Probe == MadeUpPlugins.Probe)
                .Sight
        );
    }
}
