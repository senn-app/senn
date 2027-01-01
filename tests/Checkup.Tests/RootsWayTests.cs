using System.Text;
using Checkup.Plugins;
using Checkup.Probes;
using Checkup.Records;
using Checkup.Run;
using Checkup.Tests.Support;

namespace Checkup.Tests;

/// <summary>
/// What root starts without being told, what root is told to do about it, and what stays as it was left. See
/// WhatRootUsesTests for the rule itself. World makes root of whoever runs the tests.
/// </summary>
public sealed class RootsWayTests : IDisposable
{
    private readonly TempTree _tree = TempTree.OnlyOurs();
    private string Home => Path.Combine(_tree.Root, "home");
    private string Data => Path.Combine(Home, "data");
    private string Settings => Path.Combine(Data, "plugins.json");
    private IReadOnlyList<Plugin> _plugins = [.. PluginList.All, MadeUpPlugins.ByItself];
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public RootsWayTests() => Directory.CreateDirectory(Home);

    public void Dispose() => _tree.Dispose();

    private Task<Command.Said> Senn(params string[] args) => Command.Senn(Data, _plugins, args);

    private static string Mode(string path) => Convert.ToString((int)File.GetUnixFileMode(path), 8);

    // A. The programs that nobody named

    private const string Ss = "/usr/bin/ss",
        Changed = "Somebody else could have changed it until now. ",
        There =
            Changed
            + "Put it there anew as root, from where you got it. Do not copy it over the old file: then others could still change it.",
        Install =
            Changed
            + "As root, Senn starts only what root alone can change, with every folder above it. Install it anew as root, in such a folder.";

    private static ProbeEnv Here(IRunner runner) => new(runner, new FixedClock(), "/", "/nonexistent", null);

    /// <summary>
    /// As "sudo mv kubectl /usr/local/bin/" leaves it. It is not started, and we do not look for another one in the next
    /// folder: the note would speak of a program that is not the one root types.
    /// </summary>
    [Theory]
    [InlineData(Ss, "it", There)]
    [InlineData("/usr/bin", "the folder /usr/bin above it", Install)]
    public async Task RootStartsNoProgramOfAnotherAccount(string at, string place, string way)
    {
        Assert.SkipUnless(new FileInfo(Ss) is { Exists: true, LinkTarget: null }, "there is no ss here");
        var trail = new MemoryStream();
        var env = Here(Runner.Create(trail, new RunConfig((string?)null)));
        World.Is(World.AsRoot(at));
        var seen = await ProbeList.All.Single(p => p.Id == "host.listeners").RunAsync(env, Ct);
        Assert.Equal(
            (
                Sight.NotAllowed,
                $"we do not start {Ss}, because {place} belongs to the account 4242, and not to root",
                way
            ),
            (seen.Sight, seen.Why, seen.Unlock)
        );
        Assert.Equal(0, trail.Length);

        World.Is(World.AsRoot(at) with { Account = 1000 }); // whoever is not root starts what is there, as before
        Assert.NotEqual(
            Sight.NotAllowed,
            (await ProbeList.All.Single(p => p.Id == "host.listeners").RunAsync(env, Ct)).Sight
        );
        World.Is(World.AsRoot());
        Assert.NotEqual(
            Sight.NotAllowed,
            (await ProbeList.All.Single(p => p.Id == "host.listeners").RunAsync(env, Ct)).Sight
        );
        Assert.NotEqual(0, trail.Length);
    }

    /// <summary>It is held until the start like everything else.</summary>
    [Fact]
    public async Task AProgramThatChangesHandsBeforeTheStartIsNotStarted()
    {
        Assert.SkipUnless(File.Exists(Ss), "there is no ss here");
        World.Is(World.AsRoot() with { BeforeStart = () => World.Is(World.AsRoot("/usr/bin")) });
        var r = await Runner.Create(new MemoryStream(), new RunConfig((string?)null)).RunAsync(new("ss.tcp"), Ct);
        Assert.Equal(
            (RunOutcome.NotAllowed, "a file changed between our check and the start, so we did not start it"),
            (r.Outcome, r.StderrHead)
        );
    }

    // B. A command for pasting takes nothing from anybody

    /// <summary>Whoever owns one of our files goes on reading it, and only cannot change it any more.</summary>
    [Theory]
    [InlineData(0b111_101_101, true, true)]
    [InlineData(0b110_100_100, true, true)]
    [InlineData(0b110_000_000, false, true)]
    [InlineData(0b110_100_000, false, true)]
    [InlineData(0b100_111_101_101, false, false)] // set-user-id
    [InlineData(0b010_111_101_101, false, false)] // set-group-id
    public void AnOwnerIsOnlyChangedWhereTheyCanStillReadIt(int mode, bool inAnOpenFolder, bool inAClosedOne)
    {
        var file = _tree.Add("answers");
        foreach (var isOpen in new[] { true, false })
        {
            var open = OpenPath.Of(
                file,
                path =>
                    World.AsRoot().Look!(path) is not { } it ? null
                    : path == file ? it with { Uid = World.Bob, Mode = (UnixFileMode)mode }
                    : it with { Mode = (UnixFileMode)(isOpen ? 0b111_101_101 : 0b111_000_000) },
                Accounts.Read(Who(), []),
                0,
                OpenKind.Ours
            )!;
            Assert.Equal(isOpen ? inAnOpenFolder : inAClosedOne, open.Place!.Command is not null);
            Assert.Contains("belongs to the account 4242", open.Saw(p => p));
        }
    }

    private string Who(string? map = null)
    {
        _tree.Add("who/etc/passwd", "root:x:0:0::/:/bin/sh\nanna:x:1000:1000::/:/bin/sh\n");
        _tree.Add("who/etc/group", "root:x:0:\nanna:x:1000:\n");
        if (map is not null)
        {
            _tree.Add("who/proc/self/uid_map", map);
        }

        return Path.Combine(_tree.Root, "who");
    }

    /// <summary>In a container with accounts of its own a file from outside belongs to nobody that is known inside.</summary>
    [Theory]
    [InlineData("         0          0 4294967295\n", true)]
    [InlineData("         0       1000          1\n", false)]
    [InlineData("         0     100000      65536\n", false)]
    public void WhereItsAccountIsNotKnownWeSaySo(string map, bool isKnown)
    {
        var file = _tree.Add("trivy");
        var words = OpenPath
            .Of(
                file,
                path =>
                    World.AsRoot().Look!(path) is not { } it ? null
                    : path == file ? it with { Uid = 65534, Mode = (UnixFileMode)0b111_101_101 }
                    : it,
                Accounts.Read(Who(map), []),
                0
            )!
            .InWords(p => p);
        Assert.Equal(
            "it belongs to the account 65534, and not to root. "
                + (
                    isKnown
                        ? ""
                        : "This looks like a container with accounts of its own, and this one may not be among them. So maybe only somebody outside can change whose it is. "
                )
                + There,
            words
        );
    }

    // D. An off does not come back

    private bool IsOn() => new RecordStore(Data).LoadPluginSettings(_plugins).IsOn(MadeUpPlugins.ByItself);

    /// <summary>
    /// The off was typed, the folder was open for a while, somebody took the file away, and root closed the folder as we
    /// ask. Nothing tells us any more, so it is off until somebody turns it on. The same for root and for everybody else.
    /// </summary>
    [Theory]
    [InlineData(0u)]
    [InlineData(1000u)]
    public async Task AnOffThatWasTakenAwayStaysOff(uint account)
    {
        World.Is(World.AsRoot() with { Account = account });
        Assert.Equal(0, (await Senn("plugin", "off", MadeUpPlugins.Name)).Code);
        Assert.Equal(0, (await Senn("checkup")).Code);
        File.Delete(Settings);
        Assert.False(IsOn());
        Assert.Contains(
            $"It is off because we could not tell whether you had turned it off. \"senn plugin on {MadeUpPlugins.Name}\" turns it on.",
            (await Senn("plugins")).Out
        );
        Assert.Equal(0, (await Senn("checkup")).Code);
        Assert.False(IsOn());
        Assert.True(File.Exists(Settings)); // now it is written down
        Assert.Equal(0, (await Senn("plugin", "on", MadeUpPlugins.Name)).Code);
        Assert.True(IsOn());
        Assert.Equal(0, (await Senn("checkup")).Code);
        Assert.True(IsOn());
    }

    public static TheoryData<string> OtherNames =>
        [.. RecordStore.KnownNames.Where(n => n is not ("plugins.json" or "plugins.doubt"))];

    /// <summary>Whoever could take the settings away could take the visits away too. Anything else of ours that is left shows that we were here.</summary>
    [Theory, MemberData(nameof(OtherNames))]
    public async Task AnOffStaysWhereAnythingOfOursIsLeft(string left)
    {
        World.Is(World.AsRoot());
        Assert.Equal(0, (await Senn("plugin", "off", MadeUpPlugins.Name)).Code);
        Assert.Equal(0, (await Senn("checkup")).Code);
        File.Delete(Settings);
        var aside = Directory.CreateDirectory(Path.Combine(Home, "aside")).FullName;
        foreach (var entry in new DirectoryInfo(Data).GetFileSystemInfos().Where(e => e.Name != left))
        {
            Directory.Move(entry.FullName, Path.Combine(aside, entry.Name));
        }

        var it = Path.Combine(Data, left);
        if (!left.Contains('.'))
        {
            Directory.CreateDirectory(it, (UnixFileMode)0b111_000_000);
        }
        else if (!File.Exists(it))
        {
            File.WriteAllText(it, "{}");
        }

        Assert.False(IsOn());
        Assert.Equal(0, (await Senn("checkup")).Code);
        Assert.False(IsOn());
        Assert.Equal(0, (await Senn("plugin", "on", MadeUpPlugins.Name)).Code);
        Assert.True(IsOn());
    }

    /// <summary>What comes into a new folder before the first visit does not make it look like one that lost its settings.</summary>
    [Theory]
    [InlineData("the second opinion")]
    [InlineData("a work folder")]
    [InlineData("what a plugin started")]
    public async Task WhatComesBeforeTheFirstVisitTurnsNothingOff(string first)
    {
        var store = new RecordStore(Data);
        switch (first)
        {
            case "the second opinion":
                Assert.Equal(0, (await TurnsASecondOpinionOn()).Code);
                break;
            case "a work folder":
                ((IWorkFolders)store).Make();
                break;
            default:
                Directory.CreateDirectory(Data, (UnixFileMode)0b111_000_000);
                store.SavePluginTrail("{}"u8.ToArray());
                break;
        }

        Assert.NotEmpty(Directory.GetFileSystemEntries(Data));
        Assert.True(IsOn());
        File.Delete(Path.Combine(Data, "judge.json")); // nobody listens there
        Assert.Equal(0, (await Senn("checkup")).Code);
        Assert.True(IsOn());
    }

    private Task<Command.Said> TurnsASecondOpinionOn() =>
        Senn("judge", "use", "http", "--url", "http://127.0.0.1:1/v1", "--model", "m");

    /// <summary>The settings are gone, and somebody sets up the second opinion before the next visit. The doubt stays.</summary>
    [Fact]
    public async Task ASecondOpinionTakesNoDoubtAway()
    {
        World.Is(World.AsRoot());
        Assert.Equal(0, (await Senn("plugin", "off", MadeUpPlugins.Name)).Code);
        Assert.Equal(0, (await Senn("checkup")).Code);
        File.Delete(Settings);
        Assert.Equal(0, (await TurnsASecondOpinionOn()).Code);
        Assert.False(IsOn());
    }

    /// <summary>While others can change the folder, a file without an off in it says nothing. So none is written, and closing the folder does not help.</summary>
    [Fact]
    public void NorDoesOneInAnOpenFolder()
    {
        Directory.CreateDirectory(Data, (UnixFileMode)0b111_000_000);
        World.Is(World.AsRoot(Data, "open to all") with { Account = 1000 });
        new RecordStore(Data).SaveJudgeSettings(new("claude", "/nowhere/claude", null, null, 30, 1));
        World.Is(World.AsRoot() with { Account = 1000 });
        Assert.False(IsOn());
    }

    /// <summary>So that a file that is missing later says something. Nobody turned anything off, and it stays on.</summary>
    [Fact]
    public async Task TheFirstVisitWritesTheSettings()
    {
        Assert.True(IsOn());
        Assert.False(File.Exists(Settings));
        Assert.Equal(0, (await Senn("checkup")).Code);
        Assert.True(File.Exists(Settings));
        Assert.Equal("600", Mode(Settings));
        Assert.True(IsOn());
        Assert.Contains("because nobody turned it off", (await Senn("plugins")).Out);
        Assert.Equal(0, (await Senn("checkup")).Code);
        Assert.True(IsOn());
    }

    /// <summary>The first visit does not wait for whoever turns something off just then, and takes nothing back.</summary>
    [Fact]
    public void AnOffThatIsTypedDuringTheFirstVisitStays()
    {
        World.Is(World.AsRoot());
        var isTyped = false;
        var visit = new RecordStore(Data, beforeMove: path =>
        {
            if (path == Settings && !isTyped)
            {
                isTyped = true;
                new RecordStore(Data).ChangePluginSettings(
                    _plugins,
                    s => s.Without(MadeUpPlugins.ByItself.Name),
                    isOff: true
                );
            }
        });
        visit.Prepare(_plugins);
        Assert.True(isTyped);
        Assert.False(IsOn());
        Assert.True(new RecordStore(Data).LoadPluginSettings(_plugins).Settings.IsOff(MadeUpPlugins.Name));
        Assert.Empty(Directory.GetFiles(Data, "*.tmp"));
    }

    /// <summary>What the tests that root skips ask: while the folder is open, root's Senn says no, and the off is there after it.</summary>
    [Theory]
    [InlineData("it is as we left it")]
    [InlineData("it is gone")]
    public async Task ForRootAnOffOutlivesAnOpenFolder(string settings)
    {
        World.Is(World.AsRoot());
        await Senn("checkup");
        await Senn("plugin", "off", MadeUpPlugins.Name);
        World.Is(World.AsRoot(Data, "open to all"));
        Assert.Equal(1, (await Senn("checkup")).Code);
        Assert.Equal(1, (await Senn("plugin", "on", MadeUpPlugins.Name)).Code);
        if (settings == "it is gone")
        {
            File.Delete(Settings);
        }

        World.Is(World.AsRoot());
        Assert.False(IsOn());
        await Senn("checkup");
        Assert.False(IsOn());
    }

    // E. The data folder

    [Theory]
    [InlineData("checkup")]
    [InlineData("plugin off " + MadeUpPlugins.Name)]
    [InlineData("judge use http --url http://127.0.0.1:1/v1 --model m")]
    public async Task ASlashAtTheEndMakesNoOtherFolder(string command)
    {
        var data = Path.Combine(_tree.Root, "a/data");
        Assert.Equal(0, (await Senn([.. command.Split(' '), "--data", data + "//"])).Code);
        Assert.Equal(("700", "755"), (Mode(data), Mode(Path.GetDirectoryName(data)!)));
    }

    [Fact]
    public void TheSlashIsGoneInEveryCommand()
    {
        Assert.Equal("/a/b", CheckupOptions.Parse(["--data", "/a/b/"])!.Data);
        Assert.Equal("/a/b", AnswerOptions.Parse(["answers", "--data", "/a/b/"])!.Data);
        Assert.Equal("/a/b", JudgeOptions.Parse(["judge", "show", "--data", "/a/b//"])!.Data);
        Assert.Equal("/a/b", PluginOptions.Parse(["plugins", "--data", "/a/b/"])!.Data);
        Assert.Equal("/", CheckupOptions.Parse(["--data", "/"])!.Data);
        Assert.Equal("a", CheckupOptions.Parse(["--data", "a/"])!.Data);
    }

    private const string Rule =
            "The data folder has to be root's, and nobody else may be able to change it, what is in it, or a folder above it.",
        Own = "/root/.local/state/senn",
        Nowhere = "Senn has no place of its own as root until that is put right.";

    private static OnlyOurs.View RootSees(params (string At, string How)[] places)
    {
        var views = places.ToDictionary(p => p.At, p => World.AsRoot(p.At, p.How).Look!);
        return new(0, null, path => views.GetValueOrDefault(path, World.AsRoot().Look!)(path));
    }

    /// <summary>Another folder is named only after we looked at it.</summary>
    [Fact]
    public void RootsOwnFolderIsLookedAtBeforeItIsNamed()
    {
        World.Is(RootSees((Home, "bob's")));
        Assert.Equal(
            $"As root, we do not use {Data}: the folder {Home} above it belongs to the account 4242, and not to root. {Rule} Root's own folder will do: --data {Own}",
            DataFolder.Refusal(Data, false)
        );
        World.Is(RootSees((Home, "bob's"), ("/root", "open to all")));
        Assert.Equal(
            $"As root, we do not use {Data}: the folder {Home} above it belongs to the account 4242, and not to root. {Rule} Root's own folder will not do either: the folder /root above it can be changed by everybody. {Nowhere}",
            DataFolder.Refusal(Data, false)
        );
    }

    private static OnlyOurs.View WithAFolderForAll(string at, OnlyOurs.View view) =>
        view with
        {
            Look = path =>
                view.Look!(path) is { } it && path == at
                    ? it with
                    {
                        Mode = (UnixFileMode)0b1_111_111_111,
                    }
                    : view.Look(path),
        };

    /// <summary>In / and in /var there is a "tmp" of the system. Whoever closes that breaks half of the server.</summary>
    [Theory]
    [InlineData("/", "/tmp")]
    [InlineData("/var", "/var/tmp")]
    public void NobodyIsToldToCloseAFolderForAll(string folder, string forAll)
    {
        Assert.SkipUnless(
            new DirectoryInfo(forAll) is { Exists: true, LinkTarget: null },
            $"there is no {forAll} here"
        );
        World.Is(WithAFolderForAll(forAll, World.AsRoot()));
        Assert.Equal(
            $"As root, we do not use {forAll}: it can be changed by everybody. {Rule} Name another one with --data.",
            DataFolder.Refusal(folder, false)
        );
    }

    /// <summary>The same as the system itself has it.</summary>
    [Theory]
    [InlineData("/", "/tmp")]
    [InlineData("/var", "/var/tmp")]
    public void NorForReal(string folder, string forAll)
    {
        World.OnlyAsRoot();
        Assert.SkipUnless(
            FileStat.Behind(forAll) is { Uid: 0 } it && it.Mode.HasFlag(UnixFileMode.StickyBit),
            $"there is no {forAll} for everybody here"
        );
        Assert.Equal(
            $"As root, we do not use {forAll}: it can be changed by everybody. {Rule} Name another one with --data.",
            DataFolder.Refusal(folder, false)
        );
    }

    /// <summary>It is not the first one that we find, and counts all the same.</summary>
    [Theory]
    [InlineData("answers")]
    [InlineData("plugins.json")]
    public void NorWhereSomethingElseIsOpenToo(string other)
    {
        var (theirs, tmp) = (Path.Combine(Data, other), Path.Combine(Data, "tmp"));
        Directory.CreateDirectory(tmp);
        Directory.CreateDirectory(theirs);
        World.Is(WithAFolderForAll(tmp, World.AsRoot(theirs)));
        var said = DataFolder.Refusal(Data, false);
        Assert.EndsWith($" {Rule} Name another one with --data.", said);
        Assert.DoesNotContain("only root can change", said);
    }

    /// <summary>In root's own home too: another place helps, and to close this one does not.</summary>
    [Fact]
    public void AFolderForAllInRootsHomeStaysOne()
    {
        var file = _tree.Add("drop/trivy");
        var drop = Path.GetDirectoryName(file)!;
        World.Is(WithAFolderForAll(drop, World.AsRoot()) with { RootsHome = _tree.Root });
        Assert.EndsWith(
            ". " + Changed + "Put it anew into root's home folder, from where you got it.",
            OpenPath.Of(file)!.InWords(p => p)
        );
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/root")]
    public void WhereRootHasNoPlaceNoneIsNamed(string open)
    {
        World.Is(RootSees((open, "bob's")));
        foreach (var folder in open == "/" ? new[] { Data, Own, Own + "/" } : [Own, "/root/else"])
        {
            Assert.Equal(
                $"As root, we do not use {folder.TrimEnd('/')}: the folder {open} above it belongs to the account 4242, and not to root. {Rule} {Nowhere}",
                DataFolder.Refusal(folder, false)
            );
        }
    }

    /// <summary>Another folder would lose the answers and what we know from before. So both ways are said.</summary>
    [Fact]
    public async Task WhatIsOfAnotherAccountInTheFolderCanBeKept()
    {
        World.Is(World.AsRoot());
        await Senn("checkup");
        var file = Settings;
        await Senn("plugin", "off", MadeUpPlugins.Name);
        const string other = "If not, name another folder with --data. Senn starts there without your earlier answers.";
        World.Is(World.AsRoot(file));
        var said = (await Senn("answers")).Errors;
        Assert.Equal(
            $"As root, we do not use {file}: it belongs to the account 4242, and not to root. {Rule} If you trust what is in it, make it root's: `chown root:root {file}`. {other}\n",
            said
        );
        World.Is(World.AsRoot(file, "open to all"));
        Assert.Contains(
            $" If you trust what is in it, take the right to change it away from the others: `chmod go-w {file}`. {other}",
            (await Senn("answers")).Errors
        );
        World.Is(World.AsRoot(file, "with an access list"));
        Assert.Contains(
            $" If you trust what is in it, see to it that only root can change it. {other}",
            (await Senn("answers")).Errors
        );
        // Several: how many, and which one is the first.
        World.Is(RootSees((Path.Combine(Data, "visits"), "bob's"), (file, "bob's")));
        said = (await Senn("answers")).Errors;
        Assert.Contains(
            $"As root, we do not use {Path.Combine(Data, "visits")}: it belongs to the account 4242, and not to root. {Rule} That is so for 2 files and folders in it, and this is the first. If you trust what is in them, see to it that only root can change them. {other}",
            said
        );
        Assert.DoesNotContain("chown", said);
    }

    /// <summary>Another command of ours puts new settings in the place of the old ones, just when we look at them. That is nobody else.</summary>
    [Theory]
    [InlineData(3, true)]
    [InlineData(100, false)] // it does not come to rest, so we cannot tell
    public async Task SettingsThatAreSavedMeanwhileAreNoReasonToStop(int times, bool isFine)
    {
        World.Is(World.AsRoot());
        await Senn("checkup");
        // All of them are there at once, so no two have the same number.
        var next = new Queue<string>(Enumerable.Range(0, times).Select(i => _tree.Add($"next/{i}", "{}")));
        World.Is(
            World.AsRoot(onTheWay: path =>
            {
                if (path == Settings && next.TryDequeue(out var one))
                {
                    File.Move(one, Settings, overwrite: true);
                }
            })
        );
        var said = DataFolder.Refusal(Data, false);
        Assert.Equal(isFine, said is null);
        if (!isFine)
        {
            Assert.StartsWith($"As root, we do not use {Settings}: we cannot tell who could change it. ", said);
        }
    }

    /// <summary>Nobody is told to close the place that a link leads to: it can be /tmp.</summary>
    [Fact]
    public async Task ALinkOutOfTheDataFolderIsToBeReplaced()
    {
        var there = Directory.CreateDirectory(Path.Combine(_tree.Root, "for-all")).FullName;
        Directory.CreateDirectory(Data);
        Directory.CreateSymbolicLink(Path.Combine(Data, "visits"), there);
        World.Is(World.AsRoot(there, "open to all"));
        Assert.Equal(
            $"As root, we do not use {Data}/visits: a link on the way leads to {there}, which can be changed by everybody. {Rule} What we keep has to lie in the data folder itself. Put a folder or a file in the place of the link, or name another folder with --data. Senn starts there without your earlier answers.\n",
            (await Senn("answers")).Errors
        );
    }

    [Fact]
    public async Task TwoVisitsInTheSameMillisecondAreBothKept()
    {
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(0, (await Senn("checkup")).Code);
        }

        var visits = Directory.GetDirectories(Path.Combine(Data, "visits")).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(
            ["20300305T120000.000Z", "20300305T120000.001Z", "20300305T120000.002Z"],
            visits.Select(Path.GetFileName)
        );
        Assert.All(visits, v => Assert.True(File.Exists(Path.Combine(v, "note.md"))));
    }

    // F. Sentences

    [Fact]
    public async Task AFileInThePlaceOfTheDataFolderIsSaidToBeOne()
    {
        var file = _tree.Add("home/file");
        foreach (var account in new[] { 0u, 1000u })
        {
            World.Is(World.AsRoot() with { Account = account });
            foreach (var command in new[] { "checkup", "answers", "plugins" })
            {
                var said = await Senn(command, "--data", file);
                Assert.Equal(
                    (
                        1,
                        "",
                        $"{file} is a file, and the data folder has to be a folder. Name one with --data. {file} should be a folder, and it is not. The data folder and everything in it has to belong to the account that runs Senn, and that account has to be able to read and write it.\n"
                    ),
                    (said.Code, said.Out, said.Errors)
                );
            }
        }
    }

    [Theory]
    [InlineData("visits")]
    [InlineData("records")]
    public async Task ALinkInTheDataFolderIsNamed(string name)
    {
        Directory.CreateDirectory(Data);
        Directory.CreateSymbolicLink(
            Path.Combine(Data, name),
            Directory.CreateDirectory(Path.Combine(Home, "else")).FullName
        );
        var said = await Senn("checkup");
        Assert.Equal(
            (
                1,
                $"We do not write to {Data}: {Data}/{name} is a link, and what we keep there would end somewhere else. Put a folder in its place, or name another data folder with --data.\n"
            ),
            (said.Code, said.Errors)
        );
    }

    [Fact]
    public void AKubeconfigIsRefusedInTheWordsOfTheDataFolder()
    {
        var file = _tree.Add("config", "users: []");
        World.Is(World.AsRoot(file, "with an access list"));
        Assert.Equal(
            "the file carries an access list (setfacl), which can let other accounts change this kubeconfig, so we do not use it",
            KubeconfigCheck.Refusal(file)
        );
        World.Is(World.AsRoot(_tree.Root, "with an access list"));
        Assert.StartsWith("its folder carries an access list (setfacl), ", KubeconfigCheck.Refusal(file));
        World.Is(World.AsRoot(file));
        Assert.Equal(
            "this kubeconfig can be changed by others while we work (the file belongs to another account), so we do not use it",
            KubeconfigCheck.Refusal(file)
        );
    }

    /// <summary>Also in a folder that others can change, where that was said before.</summary>
    [Fact]
    public void AKubeconfigThatIsNotThereIsSaidToBeMissing()
    {
        foreach (var how in new[] { "root's", "bob's", "with an access list" })
        {
            World.Is(World.AsRoot(_tree.Root, how));
            Assert.Equal(
                "there is no file where the kubeconfig should be",
                KubeconfigCheck.Refusal(Path.Combine(_tree.Root, "none"))
            );
        }
    }

    private const string Only = "As root, Senn uses only what root alone can change, with every folder above it. ";

    /// <summary>What root is told to do about a thing depends on what it is, and on where it lies.</summary>
    [Fact]
    public void RootIsToldWhatHelpsWithThisOne()
    {
        var file = _tree.Add("bin/trivy");
        var bin = Path.GetDirectoryName(file)!;
        World.Is(World.AsRoot(bin));
        Assert.EndsWith(
            ". " + Changed + "Put it anew into root's home folder, from where you got it.",
            OpenPath.Of(file)!.InWords(p => p)
        );
        // Lists are loaded again and again, so root is told to do that as root.
        Assert.EndsWith(
            ". " + Only + "So load it as root, into a folder of root's. The page of the plugin shows how.",
            new Ask("lists", AskKind.Folder).Open(bin)!.InWords(p => p)
        );
        // It lies in root's home already.
        World.Is(World.AsRoot(bin) with { RootsHome = _tree.Root });
        Assert.EndsWith(
            ". " + Changed + "Put it anew into root's home folder, from where you got it.",
            OpenPath.Of(file)!.InWords(p => p)
        );
        // Then root's home will not do either.
        World.Is(World.AsRoot(_tree.Root) with { RootsHome = _tree.Root });
        Assert.EndsWith(". " + Only + Nowhere, OpenPath.Of(file)!.InWords(p => p));
    }

    // G. What nothing noticed when it was broken

    /// <summary>A folder above it gets another owner between the check and the start. The file in it is still the same one.</summary>
    [Fact]
    public async Task WhatStillLiesThereInAFolderThatChangedHandsIsNotStarted()
    {
        var config = _tree.Add("folder/config", "users: []");
        World.Is(World.AsRoot() with { BeforeStart = () => World.Is(World.AsRoot(Path.GetDirectoryName(config))) });
        var id = new CommandId("made.up");
        var r = await new Runner(
            Stream.Null,
            new RunConfig(config),
            new Dictionary<CommandId, string[]> { [id] = ["cat", CommandTable.KubeconfigPlaceholder] },
            TimeSpan.FromSeconds(20)
        ).RunAsync(id, Ct);
        Assert.Equal(
            (RunOutcome.NotAllowed, "a file changed between our check and the start, so we did not start it"),
            (r.Outcome, r.StderrHead)
        );
    }

    /// <summary>Far down in the data folder too: whoever cannot tell whether there is a list does not say that there is none.</summary>
    [Fact]
    public async Task InTheDataFolderCannotTellIsANoToo()
    {
        World.Is(World.AsRoot());
        await Senn("checkup");
        var file = Directory.GetFiles(Path.Combine(Data, "visits"), "note.md", SearchOption.AllDirectories).Single();
        World.Is(World.AsRoot(file, "with who knows what"));
        Assert.StartsWith(
            $"As root, we do not use {file}: we cannot tell who could change it. ",
            (await Senn("answers")).Errors
        );
    }

    [Theory]
    [InlineData(Libc.NoSuchAttribute, false)]
    [InlineData(Libc.NotSupported, false)]
    [InlineData(Libc.NotAllowed, null)]
    [InlineData(Libc.NotThere, null)]
    [InlineData(5, null)]
    public void OnlyWhereTheSystemSaysSoThereIsNoList(int why, bool? hasList)
    {
        Assert.Equal(
            hasList,
            FileStat.HasList(_ =>
            {
                System.Runtime.InteropServices.Marshal.SetLastPInvokeError(why);
                return -1;
            })
        );
        Assert.True(FileStat.HasList(_ => 0)); // an empty one
    }

    [Fact]
    public void WhatWeMakeIsNewOrWeStop()
    {
        var file = _tree.Add("file", "precious");
        Assert.Throws<IOException>(() => OwnFiles.New(file).Dispose());
        Assert.Equal("precious", File.ReadAllText(file));
        File.CreateSymbolicLink(Path.Combine(_tree.Root, "link"), Path.Combine(_tree.Root, "none"));
        Assert.Throws<IOException>(() => OwnFiles.New(Path.Combine(_tree.Root, "link")).Dispose());
        Assert.False(File.Exists(Path.Combine(_tree.Root, "none")));
    }

    /// <summary>The name leads to something else between the two looks: to a pipe that would hold us up, or to a folder.</summary>
    [Theory]
    [InlineData("a pipe")]
    [InlineData("a folder")]
    [InlineData("a device")]
    public async Task WhatIsNoFileAnyMoreIsNotRead(string what)
    {
        var file = _tree.Add("file", "ours");
        var reading = Task.Run(() => RegularFile.Open(file, beforeOpen: () =>
                {
                    File.Delete(file);
                    if (what == "a folder")
                    {
                        Directory.CreateDirectory(file);
                    }
                    else if (what == "a device")
                    {
                        File.CreateSymbolicLink(file, "/dev/zero");
                    }
                    else
                    {
                        Assert.Equal(0, World.Runs("mkfifo", file));
                    }
                }), Ct);
        await Assert.ThrowsAsync<IOException>(() => reading.WaitAsync(TimeSpan.FromSeconds(10), Ct));
    }

    /// <summary>With a umask that takes nothing away, so what we ask for is what there is. It counts for a whole program, so another one does it.</summary>
    [Fact]
    public async Task FoldersAboveTheDataFolderAreClosedWhateverTheUmaskIs()
    {
        var data = Path.Combine(_tree.Root, "a/b/data");
        using var senn = OpinionTests.Senn("umask 0; exec \"$@\"", "plugin", "off", "hello", "--data", data);
        await senn.WaitForExitAsync(Ct).WaitAsync(TimeSpan.FromSeconds(60), Ct);
        Assert.Equal(0, senn.ExitCode);
        Assert.Equal(
            ("755", "755", "700"),
            (Mode(Path.Combine(_tree.Root, "a")), Mode(Path.Combine(_tree.Root, "a/b")), Mode(data))
        );
    }
}
