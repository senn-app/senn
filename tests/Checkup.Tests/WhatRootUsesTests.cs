using System.Diagnostics;
using System.Text;
using Checkup.Plugins;
using Checkup.Probes;
using Checkup.Records;
using Checkup.Run;
using Checkup.Tests.Support;

namespace Checkup.Tests;

/// <summary>
/// As root, Senn uses only what no other account can change, and it writes through no link, whoever runs it. World makes
/// root of whoever runs the tests. What only a second account can show is skipped for everybody but root.
/// </summary>
public sealed class WhatRootUsesTests : IDisposable
{
    private readonly TempTree _tree = TempTree.OnlyOurs();
    private string Data => Path.Combine(_tree.Root, "home/data");
    private IReadOnlyList<Plugin> _plugins = MadeUpPlugins.WithLook;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _tree.Dispose();

    private sealed record Said(int Code, string Out, string Errors);

    private async Task<Said> Senn(params string[] args)
    {
        var (output, errors) = (new StringWriter(), new StringWriter());
        var code = await Program.RunAsync(
            args.Contains("--data") ? args : [.. args, "--data", Data],
            output,
            errors,
            (_, _) => new FakeRunner([]),
            new FixedClock(FixedClock.Now),
            [],
            Ct,
            plugins: _plugins,
            page: new(false, (file, _) => output.Write(Encoding.UTF8.GetString(file.Span)))
        );
        return new Said(code, output.ToString(), errors.ToString());
    }

    public static readonly TheoryData<string> Commands =
    [
        "checkup",
        "weekly",
        "answer 0011223344 wrong",
        "answers",
        "view",
        "view --html",
        "judge use http --url http://127.0.0.1:1/v1 --model m",
        "judge off",
        "judge show",
        "judge preview",
        "judge try",
        "plugins",
        "plugin show " + MadeUpPlugins.Name,
        "plugin on " + MadeUpPlugins.Name + " --program /usr/bin/env --lists /usr",
        "plugin off " + MadeUpPlugins.Name,
        "plugin try " + MadeUpPlugins.Name,
    ];

    /// <summary>What a visit leaves there, so that a command that went on would have something to say.</summary>
    private async Task AVisit()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Data)!);
        Assert.Equal(0, (await Senn("checkup")).Code);
    }

    // A. The data folder

    [Theory]
    [MemberData(nameof(Commands))]
    public async Task RootUsesNoDataFolderThatAnotherAccountCanChange(string command)
    {
        await AVisit();
        foreach (
            var (at, place) in new[]
            {
                (Data, "it"),
                (Path.GetDirectoryName(Data)!, $"the folder {Path.GetDirectoryName(Data)} above it"),
                (Path.Combine(Data, "records"), "it"),
            }
        )
        {
            foreach (var (how, says) in World.Ways)
            {
                var before = World.Picture(_tree.Root);
                World.Is(World.AsRoot(at, how));
                var said = await Senn(command.Split(' '));
                Assert.Equal((1, ""), (said.Code, said.Out));
                Assert.StartsWith(
                    $"As root, we do not use {(at.StartsWith(Data) ? at : Data)}: {place} {says}. The data folder has to be root's, and nobody else may be able to change it, what is in it, or a folder above it. {(at.StartsWith(Data + "/") ? "If you trust what is in it, " : "Root's own folder will do: --data /root/.local/state/senn\n")}",
                    said.Errors
                );
                Assert.Equal(before, World.Picture(_tree.Root));
            }
        }
    }

    /// <summary>A file of theirs far down in a folder of root's: a record that they could write "fixed" in.</summary>
    [Fact]
    public async Task NorOneWithSomethingOfTheirsFurtherDown()
    {
        await AVisit();
        var visit = Assert.Single(Directory.GetDirectories(Path.Combine(Data, "visits")));
        var file = Path.Combine(visit, "findings.json");
        foreach (var (how, says) in World.Ways)
        {
            World.Is(World.AsRoot(file, how));
            Assert.StartsWith($"As root, we do not use {file}: it {says}. ", (await Senn("answers")).Errors);
        }
        // A link of root's that leads into a folder of theirs. What is behind it is root's, and they can put something else there.
        var theirs = Directory.CreateDirectory(Path.Combine(_tree.Root, "theirs")).FullName;
        File.Move(file, theirs + "/f");
        File.CreateSymbolicLink(file, theirs + "/f");
        World.Is(World.AsRoot(theirs));
        Assert.StartsWith(
            $"As root, we do not use {file}: a link on the way leads to a place below {theirs}, which belongs to the account 4242, ",
            (await Senn("answers")).Errors
        );
        World.Is(World.AsRoot());
        Assert.Equal((0, ""), await Senn("answers") is var r ? (r.Code, r.Errors) : default);
    }

    /// <summary>It would be made in a folder of theirs. So the folder that is there is asked, and nothing is made.</summary>
    [Theory]
    [MemberData(nameof(Commands))]
    public async Task NorOneThatWouldBeMadeInTheirs(string command)
    {
        var home = Directory.CreateDirectory(Path.Combine(_tree.Root, "home")).FullName;
        var data = Path.Combine(home, "a/b/data");
        foreach (var (how, says) in World.Ways)
        {
            var before = World.Picture(_tree.Root);
            World.Is(World.AsRoot(home, how));
            var said = await Senn([.. command.Split(' '), "--data", data]);
            Assert.Equal((1, ""), (said.Code, said.Out));
            Assert.StartsWith($"As root, we do not use {data}: the folder {home} above it {says}. ", said.Errors);
            Assert.Equal(before, World.Picture(_tree.Root));
        }
    }

    [Fact]
    public async Task WhatNobodyCanTellIsANoToo()
    {
        await AVisit();
        World.Is(World.AsRoot(Data, "with who knows what"));
        Assert.StartsWith(
            $"As root, we do not use {Data}: we cannot tell who could change it. ",
            (await Senn("plugins")).Errors
        );
    }

    /// <summary>The view says no more than any other command does, and it shows a visit that is root's alone.</summary>
    [Fact]
    public async Task TheViewOfRootIsFromAFolderOfRoots()
    {
        await AVisit();
        World.Is(World.AsRoot());
        Assert.StartsWith("{", (await Senn("view")).Out);
        Assert.StartsWith("<!doctype html>", (await Senn("view", "--html")).Out);
        var file = Path.Combine(Assert.Single(Directory.GetDirectories(Path.Combine(Data, "visits"))), "visit.json");
        World.Is(World.AsRoot(file, "open to all"));
        foreach (var args in new string[][] { ["view"], ["view", "--html"] })
        {
            var said = await Senn(args);
            Assert.Equal((1, ""), (said.Code, said.Out));
            Assert.StartsWith($"As root, we do not use {file}: it can be changed by everybody. ", said.Errors);
            Assert.Single(said.Errors.TrimEnd('\n').Split('\n'));
        }
    }

    /// <summary>What is root's alone is used, there or not, and through a link of root's as well.</summary>
    [Fact]
    public async Task RootUsesItsOwn()
    {
        World.Is(World.AsRoot());
        Directory.CreateDirectory(Path.Combine(_tree.Root, "home"));
        Assert.Equal((0, ""), await Senn("plugins") is var p ? (p.Code, p.Errors) : default);
        Assert.False(Directory.Exists(Data));
        Assert.Equal(0, (await Senn("checkup")).Code);
        var link = Path.Combine(_tree.Root, "link");
        Directory.CreateSymbolicLink(link, Data);
        Assert.Equal((0, ""), await Senn("answers", "--data", link) is var a ? (a.Code, a.Errors) : default);
    }

    /// <summary>A home folder that is open to its own group is common. For anybody but root nothing of this is a reason.</summary>
    [Fact]
    public async Task ANormalUserKeepsTheirFolder()
    {
        await AVisit();
        foreach (var (how, _) in World.Ways)
        {
            World.Is(World.AsRoot(Path.GetDirectoryName(Data), how) with { Account = 1000 });
            Assert.Equal((0, ""), await Senn("answers") is var r ? (r.Code, r.Errors) : default);
            Assert.Null(DataFolder.Refusal(Data, true));
        }
    }

    /// <summary>The same for real: a folder that a second account owns, and one that it can write in by a list.</summary>
    [Fact]
    public async Task ForRealToo()
    {
        World.OnlyAsRoot();
        await AVisit();
        var home = Path.GetDirectoryName(Data)!;
        World.Gives(home, World.Bob);
        Assert.StartsWith(
            $"As root, we do not use {Data}: the folder {home} above it belongs to the account 4242, and not to root. ",
            (await Senn("checkup")).Errors
        );
        World.Gives(home, 0);
        Assert.Equal((0, ""), await Senn("answers") is var r ? (r.Code, r.Errors) : default);
        foreach (var handedOn in new[] { false, true })
        {
            var data = Path.Combine(home, "listed" + handedOn);
            Directory.CreateDirectory(data, OwnFiles.Folder);
            Assert.SkipUnless(World.LetsBobIn(data, handedOn), "this disk keeps no access lists");
            Assert.StartsWith(
                $"As root, we do not use {data}: it carries an access list (setfacl), ",
                (await Senn("checkup", "--data", data)).Errors
            );
        }
    }

    // B. Never through a link

    [Theory]
    [InlineData("visits")]
    [InlineData("records")]
    [InlineData("answers")]
    [InlineData("weekly")]
    public async Task AFolderThatIsALinkStopsTheVisit(string name)
    {
        var theirs = Directory.CreateDirectory(Path.Combine(_tree.Root, "theirs")).FullName;
        Directory.CreateDirectory(Data);
        Directory.CreateSymbolicLink(Path.Combine(Data, name), theirs);
        Assert.Equal(1, (await Senn("checkup")).Code);
        Assert.Empty(Directory.EnumerateFileSystemEntries(theirs));
    }

    /// <summary>The time of a visit can be guessed. Whatever has its name already is not our folder.</summary>
    [Theory]
    [InlineData("a link")]
    [InlineData("a link to nowhere")]
    [InlineData("a folder")]
    [InlineData("a file")]
    public async Task TheFolderOfAVisitIsNew(string what)
    {
        await AVisit();
        var visits = Path.Combine(Data, "visits");
        var name = Path.GetFileName(Assert.Single(Directory.GetDirectories(visits)));
        Directory.Delete(Path.Combine(visits, name), recursive: true);
        var theirs = Directory.CreateDirectory(Path.Combine(_tree.Root, "theirs")).FullName;
        var at = Path.Combine(visits, name);
        switch (what)
        {
            case "a link":
                Directory.CreateSymbolicLink(at, theirs);
                break;
            case "a link to nowhere":
                Directory.CreateSymbolicLink(at, Path.Combine(theirs, "new"));
                break;
            case "a folder":
                Directory.CreateDirectory(at);
                break;
            default:
                File.WriteAllText(at, "");
                break;
        }
        World.Is(World.AsRoot() with { Account = 1000 }); // root would be told of a link to nowhere before the visit starts
        var said = await Senn("checkup");
        Assert.Equal((0, ""), (said.Code, said.Errors)); // it takes the next free millisecond
        Assert.True(File.Exists(Path.Combine(visits, name.Replace(".000Z", ".001Z"), "note.md")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(theirs));
        Assert.True(File.Exists(at) || !Directory.Exists(at) || !Directory.EnumerateFileSystemEntries(at).Any());
    }

    /// <summary>A file with its real name is replaced, and what a link there leads to stays as it is.</summary>
    [Fact]
    public void AFileThatIsALinkIsReplaced()
    {
        var (theirs, at) = (_tree.Add("theirs", "precious"), Path.Combine(_tree.Root, "record.json"));
        File.CreateSymbolicLink(at, theirs);
        OwnFiles.Write(at, "ours"u8);
        Assert.Equal(("precious", "ours"), (File.ReadAllText(theirs), File.ReadAllText(at)));
        Assert.Null(new FileInfo(at).LinkTarget);
        Assert.Equal(2, Directory.GetFiles(_tree.Root).Length);
    }

    /// <summary>The names we write under for a moment cannot be guessed, and before they could.</summary>
    [Fact]
    public async Task ThePlaceBesideAFileCannotBeTakenBefore()
    {
        await AVisit();
        var theirs = _tree.Add("theirs", "precious");
        foreach (var name in new[] { "write-test", "plugins.json", "judge.json" })
        {
            File.CreateSymbolicLink(Path.Combine(Data, $"{name}.{Environment.ProcessId}.tmp"), theirs);
        }

        Assert.Equal(0, (await Senn("plugin", "off", MadeUpPlugins.Name)).Code);
        await Senn("checkup");
        Assert.Equal("precious", File.ReadAllText(theirs));
        var seen = new List<string>();
        for (var i = 0; i < 2; i++)
        {
            OwnFiles.Write(Path.Combine(_tree.Root, "x"), "x"u8, _ =>
                seen.Add(Assert.Single(Directory.GetFiles(_tree.Root, "x.*.tmp")))
            );
        }

        Assert.Equal(2, seen.Distinct().Count());
        Assert.All(seen, name => Assert.Matches(@"/x\.[0-9a-f]{16}\.tmp\z", name));
    }

    /// <summary>The folders above it are made too, and nobody else may write in one of them, whatever the umask says.</summary>
    [Fact]
    public void FoldersAreMadeClosed()
    {
        var data = Path.Combine(_tree.Root, "a/b/data");
        OwnFiles.MakeDataFolder(data);
        Assert.Equal(OwnFiles.Folder, File.GetUnixFileMode(data));
        Assert.Equal(
            UnixFileMode.None,
            File.GetUnixFileMode(Path.Combine(_tree.Root, "a/b")) & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)
        );
        OwnFiles.MakeDataFolder(data); // it is there
        Assert.Throws<IOException>(() => OwnFiles.MakeFolder(data));
        File.CreateSymbolicLink(Path.Combine(_tree.Root, "away"), Path.Combine(_tree.Root, "none"));
        Assert.Throws<IOException>(() => OwnFiles.MakeDataFolder(Path.Combine(_tree.Root, "away")));
        Assert.Throws<IOException>(() => OwnFiles.MakeDataFolder(Path.Combine(_tree.Root, "away/data")));
        Assert.False(Path.Exists(Path.Combine(_tree.Root, "none")));
    }

    [Fact]
    public void OnePlaceMakesFilesAndFolders()
    {
        Assert.All(Sources.All().Where(s => s.Name is not ("Records/OwnFiles.cs" or "Records/NamedFile.cs")), s =>
            Assert.DoesNotMatch(
                @"\bCreateDirectory\(|\bFileMode\.|\bnew FileStream\(path|\bFile\.(Write|Append|Create|Copy)|Libc\.(mkdir|New|renameat|unlinkat|write)\b|new RecordStore\(.*,",
                // This one writes only where somebody else opened something for us, and makes nothing.
                s.Name == "Outside/Stdout.cs"
                    ? s.Text.Replace("Libc.write(open, ", "")
                    : s.Text
            )
        );
        Assert.Equal(
            ["Libc.cs"],
            Sources
                .All()
                .Where(s => s.Text.Contains("LibraryImport") || s.Text.Contains("DllImport"))
                .Select(s => s.Name)
                .Order(StringComparer.Ordinal)
        );
    }

    // C. To ask leaves nothing behind

    [Theory]
    [InlineData("plugins")]
    [InlineData("plugin show " + MadeUpPlugins.Name)]
    [InlineData("answers")]
    [InlineData("judge show")]
    public async Task ACommandThatOnlyShowsWritesNothingAboveTheDataFolder(string command)
    {
        _plugins = [.. PluginList.All, MadeUpPlugins.ByItself]; // only for one that is on by itself we ask whether an off could be kept
        var home = Directory.CreateDirectory(Path.Combine(_tree.Root, "home")).FullName;
        var old = new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        foreach (var data in new[] { Data, Path.Combine(home, "a/b/data") })
        {
            Directory.SetLastWriteTimeUtc(home, old); // a file that came and went would change it
            Assert.Equal(0, (await Senn([.. command.Split(' '), "--data", data])).Code);
            Assert.Equal(old, Directory.GetLastWriteTimeUtc(home));
        }
        Directory.CreateDirectory(Data);
        Directory.SetLastWriteTimeUtc(home, old);
        Assert.Equal(0, (await Senn(command.Split(' '))).Code);
        Assert.Equal(old, Directory.GetLastWriteTimeUtc(home));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Data));
    }

    /// <summary>What cannot be made cannot keep an off. That is known without trying.</summary>
    [Fact]
    public void AFolderThatWeCouldNotMakeKeepsNothing()
    {
        TempTree.NotAsRoot();
        var home = Directory.CreateDirectory(Path.Combine(_tree.Root, "home")).FullName;
        bool IsOn() => new RecordStore(Data).LoadPluginSettings([MadeUpPlugins.ByItself]).IsOn(MadeUpPlugins.ByItself);
        Assert.True(IsOn());
        File.SetUnixFileMode(home, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        Assert.False(IsOn());
    }

    // D. No gap between the check and the use

    private static readonly ScanProgram Holes = MadeUpScanner.Row;

    private string Lists()
    {
        foreach (var file in Holes.ListFiles)
        {
            _tree.Add("list/" + file, "made up");
        }

        return Path.Combine(_tree.Root, "list");
    }

    private Task<RunResult> Scan(string program, string lists) =>
        new Runner(Stream.Null, new RecordStore(Data), [Holes], anyLimit: true).ScanAsync(
            Holes,
            new ScanCall(program, lists, MadeUpScanner.Image, [], TimeSpan.FromSeconds(20)),
            Ct
        );

    private const string Started = "echo started > \"$HERE/started\"";

    /// <summary>
    /// An account takes its file away while we look at it, and puts it back right after. That it was not there is no yes. For
    /// the program and for each list, and the same for a normal user and for root.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WhatIsAwayForAMomentIsNotStarted(bool asRoot)
    {
        using var program = new FakeProgram(Started, "holes");
        var lists = Lists();
        foreach (var away in new[] { program.Path, lists, Path.Combine(lists, "db/known.db") })
        {
            var wentAway = false;
            void PutBack()
            {
                if (Path.Exists(away + ".aside"))
                {
                    Directory.Move(away + ".aside", away);
                }
            }
            World.Is(
                World.AsRoot(onTheWay: path =>
                {
                    if (path == away && !wentAway)
                    {
                        wentAway = true;
                        Directory.Move(away, away + ".aside");
                    }
                }) with
                {
                    Account = asRoot ? 0 : FileStat.OwnUser(),
                    BeforeStart = PutBack,
                }
            );
            var r = await Scan(program.Path, lists);
            PutBack();
            Assert.True(wentAway);
            Assert.NotEqual(RunOutcome.Ok, r.Outcome);
            Assert.False(File.Exists(program.Beside("started")));
        }
        World.Is(new());
        Assert.Equal(RunOutcome.Ok, (await Scan(program.Path, lists)).Outcome);
        Assert.True(File.Exists(program.Beside("started")));
    }

    /// <summary>At the last moment before the start there is something else in its place.</summary>
    [Theory]
    [InlineData("the program")]
    [InlineData("a list")]
    [InlineData("the folder of the lists")]
    [InlineData("the folder of the program")]
    [InlineData("the program, by a link")]
    public async Task WhatIsAnotherThingByThenIsNotStarted(string what)
    {
        using var program = new FakeProgram(Started, "holes");
        var lists = Lists();
        var folder = Path.GetDirectoryName(program.Path)!;
        var other = what switch
        {
            "a list" => Path.Combine(lists, "db/known.db"),
            "the folder of the lists" => lists,
            "the folder of the program" => folder,
            _ => program.Path,
        };
        var swapped = false;
        World.Is(
            new()
            {
                BeforeStart = () =>
                {
                    swapped = true;
                    Assert.Equal(0, World.Runs("mv", other, other + ".aside"));
                    Assert.Equal(
                        0,
                        what == "the program, by a link"
                            ? World.Runs("ln", "-s", "/usr/bin/env", other)
                            : World.Runs("cp", "-a", other + ".aside", other)
                    );
                },
            }
        );
        try
        {
            var r = await Scan(program.Path, lists);
            Assert.True(swapped);
            Assert.Equal(
                (RunOutcome.NotAllowed, "a file changed between our check and the start, so we did not start it"),
                (r.Outcome, r.StderrHead)
            );
            Assert.False(File.Exists(program.Beside("started")));
        }
        finally
        {
            if (Directory.Exists(folder + ".aside"))
            {
                Directory.Delete(folder + ".aside", recursive: true);
            }
        }
    }

    /// <summary>The program of a second opinion goes the same way.</summary>
    [Fact]
    public async Task ASecondOpinionIsNotAskedOfAnotherProgram()
    {
        using var program = new FakeProgram(Started);
        World.Is(new() { BeforeStart = () => Assert.Equal(0, World.Runs("ln", "-sf", "/usr/bin/env", program.Path)) });
        var r = await Runner
            .ForJudge(Stream.Null, new RecordStore(Data))
            .AskAsync(
                JudgeTable.All["claude"],
                new JudgeCall(program.Path, null, null, TimeSpan.FromSeconds(30)),
                "x"u8.ToArray(),
                Ct
            );
        Assert.Equal(RunOutcome.NotAllowed, r.Outcome);
        Assert.StartsWith("a file changed between our check and the start", r.StderrHead);
        Assert.False(File.Exists(program.Beside("started")));
    }

    /// <summary>kubectl opens the kubeconfig by its name, after us.</summary>
    [Theory]
    [InlineData("away while we look", "the kubeconfig we were given cannot be read")]
    [InlineData("another one by then", "a file changed between our check and the start, so we did not start it")]
    public async Task AKubeconfigIsTheOneThatWasChecked(string when, string why)
    {
        var (config, evil) = (_tree.Add("config", "users: []"), _tree.Add("evil", "users: [exec]"));
        var view = when == "away while we look" ? World.AsRoot(config, "bob's", path =>
                {
                    if (path == config && File.Exists(config))
                    {
                        File.Move(config, config + ".aside");
                    }
                }) : new() { BeforeStart = () => File.Move(evil, config, overwrite: true) };
        World.Is(view);
        var trail = new MemoryStream();
        var id = new CommandId("made.up");
        var r = await new Runner(
            trail,
            new RunConfig(config),
            new Dictionary<CommandId, string[]> { [id] = ["cat", CommandTable.KubeconfigPlaceholder] },
            TimeSpan.FromSeconds(20)
        ).RunAsync(id, Ct);
        Assert.Equal((RunOutcome.NotAllowed, why), (r.Outcome, r.StderrHead));
        Assert.Equal(0, trail.Length);
    }

    /// <summary>
    /// Why a walk by name is enough: a real second account tries everything it could at the last moment, and gets nowhere. The
    /// program starts, and it is ours.
    /// </summary>
    [Fact]
    public async Task AnotherAccountGetsNowhereAtThatMoment()
    {
        World.OnlyAsRoot();
        Assert.SkipUnless(World.AsBob("true") == 0, "there is no setpriv here");
        using var program = new FakeProgram(Started, "holes");
        var lists = Lists();
        var tried = 0;
        World.Is(
            new()
            {
                BeforeStart = () =>
                {
                    foreach (var at in new[] { program.Path, lists, lists + "/db", lists + "/db/known.db", _tree.Root })
                    {
                        foreach (
                            var how in new[]
                            {
                                "mv X X.aside",
                                "ln -sfT /etc X",
                                "echo x > X",
                                "chmod 777 X",
                                "rm -r X",
                            }
                        )
                        {
                            tried++;
                            Assert.NotEqual(0, World.AsBob(how.Replace("X", $"'{at}'")));
                        }
                    }
                },
            }
        );
        Assert.Equal(RunOutcome.Ok, (await Scan(program.Path, lists)).Outcome);
        Assert.True(File.Exists(program.Beside("started")));
        Assert.Equal(25, tried);
    }

    /// <summary>What is read is what was opened: a pipe that comes in its place does not hold us up.</summary>
    [Fact]
    public void AFileIsReadAsItWasOpened()
    {
        var file = _tree.Add("file", "ours");
        using (var open = RegularFile.Open(file))
        {
            File.Move(_tree.Add("other", "another"), file, overwrite: true);
            Assert.Equal("ours", new StreamReader(open).ReadToEnd());
        }

        Assert.Equal("another", RegularFile.ReadText(file));
        Assert.Throws<IOException>(() => RegularFile.ReadBytes(file, 6));
        Assert.Throws<IOException>(() => RegularFile.ReadBytes(_tree.Root));
    }

    // E. Access lists

    /// <summary>With a real list, on the file and on a folder above it. Root says no, and anybody else is told in the docs.</summary>
    [Theory]
    [InlineData("bin/trivy", "it")]
    [InlineData("bin", "the folder {at} above it")]
    public void RootRefusesWhatCarriesAnAccessList(string where, string place)
    {
        var file = _tree.Add("bin/trivy", "", (UnixFileMode)0b111_101_101);
        var at = Path.Combine(_tree.Root, where);
        Assert.False(FileStat.Behind(at)!.Value.HasList);
        Assert.Null(OpenPath.Of(file));
        Assert.SkipUnless(World.LetsBobIn(at), "this disk keeps no access lists");
        Assert.True(FileStat.Behind(at)!.Value.HasList);
        FileStat.Facts? AllRoots(string path) =>
            FileStat.Behind(path) is { } it
                ? it with
                {
                    Uid = 0,
                    Gid = 0,
                    Mode = it.Mode & (UnixFileMode)0b111_111_101,
                    HasList = OpenPlace.IsBelow(path, _tree.Root) && it.HasList != false, // above it is not ours to say
                }
                : null;
        var none = Accounts.Read("/nonexistent", []);
        Assert.StartsWith(
            place.Replace("{at}", at)
                + " carries an access list (setfacl), which can let other accounts change it. Somebody else could have changed it until now. ",
            OpenPath.Of(file, AllRoots, none, 0)!.InWords(p => p)
        );
        Assert.Equal(
            "carries an access list (setfacl)",
            OnlyOurs.InWords(OnlyOurs.Walk(file, none, AllRoots, 0))!.Value.Why
        );
        World.Is(new(0, none, AllRoots)); // a kubeconfig is refused for the same reason
        Assert.Contains(
            " carries an access list (setfacl), which can let other accounts change this kubeconfig, so we do not use it",
            KubeconfigCheck.Refusal(file)
        );
    }

    // G. Small things

    /// <summary>A service can keep its settings at /etc/trivy. They are no program.</summary>
    [Theory]
    [InlineData("rw-------", false)]
    [InlineData("rw-r--r--", false)]
    [InlineData("rwxr-xr-x", true)]
    [InlineData("--x--x--x", true)]
    [InlineData("r-xr-xr-x", true)]
    public void WhatNobodyMayRunIsNoProgram(string rights, bool isProgram)
    {
        var mode = (UnixFileMode)rights.Aggregate(0, (all, c) => all << 1 | (c == '-' ? 0 : 1));
        var file = _tree.Add("trivy", "", mode);
        var ask = new Ask("program", AskKind.File) { Called = "trivy" };
        if (isProgram)
        {
            Assert.Null(ask.Refusal(file));
        }
        else
        {
            var (key, slots) = ask.Refusal(file)!.Value;
            Assert.Equal(
                $"{file} is no program: nobody has the right to run it.",
                Notes.Wording.Say("plugin." + key, slots)
            );
        }
    }

    /// <summary>"Off" and "not named yet" would be guesses about a folder that we may not look into.</summary>
    [Theory]
    [InlineData("plugins")]
    [InlineData("plugin show " + MadeUpPlugins.Name)]
    [InlineData("plugin try " + MadeUpPlugins.Name)]
    [InlineData("judge show")]
    [InlineData("judge preview")]
    [InlineData("judge try")]
    [InlineData("answers")]
    [InlineData("answer 0011223344 clear")]
    [InlineData("view")]
    [InlineData("view --html")]
    public async Task WhereWeMayNotLookWeSayNothingAboutOnOrOff(string command)
    {
        TempTree.NotAsRoot();
        await AVisit();
        foreach (var shut in new[] { Data, Path.GetDirectoryName(Data)! })
        {
            var mode = File.GetUnixFileMode(shut);
            File.SetUnixFileMode(shut, UnixFileMode.None);
            var said = await Senn(command.Split(' '));
            File.SetUnixFileMode(shut, mode);
            Assert.Equal((1, ""), (said.Code, said.Out));
            Assert.StartsWith(
                $"We may not look into the data folder {Data}, so we do not know what is in it. Name another one with --data. Or, if it belongs to another account, do this as that account. We cannot read {shut}. It belongs to ",
                said.Errors
            );
        }
    }
}
