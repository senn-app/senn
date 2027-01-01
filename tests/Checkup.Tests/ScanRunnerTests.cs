using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Checkup.Probes;
using Checkup.Records;
using Checkup.Run;
using Checkup.Tests.Support;

namespace Checkup.Tests;

/// <summary>With a made-up program. Which real one there is, is for the table to say.</summary>
public class ScanRunnerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly string Image = MadeUpScanner.Image;
    private static readonly ScanProgram Holes = MadeUpScanner.Row;

    private const string Args = "for a in \"$@\"; do printf '<%s>' \"$a\"; done";
    private const string Started = "echo started > \"$HERE/started\"";

    private sealed class Place : IDisposable
    {
        private readonly TempTree _lists = TempTree.OnlyOurs();
        public TempTree Data { get; } = new();
        public MemoryStream Trail { get; } = new();
        public string List { get; }
        public string Tmp => Path.Combine(Data.Root, "tmp");
        public string Line => Encoding.UTF8.GetString(Trail.ToArray());

        public Place()
        {
            foreach (var file in Holes.ListFiles)
            {
                _lists.Add("list/" + file, "made up");
            }

            List = Path.Combine(_lists.Root, "list");
        }

        public Task<RunResult> Scan(
            string path,
            string? image,
            string? list = null,
            string[]? extras = null,
            TimeSpan? limit = null,
            ScanProgram? row = null,
            CancellationToken? ct = null
        ) =>
            new Runner(Trail, new RecordStore(Data.Root), [row ?? Holes], anyLimit: true).ScanAsync(
                row ?? Holes,
                new ScanCall(path, list ?? List, image, extras ?? [], limit ?? TimeSpan.FromSeconds(20)),
                ct ?? Ct
            );

        /// <summary>Refused, and nothing was started, made or written down.</summary>
        public async Task Refuses(
            FakeProgram program,
            string? image,
            string why,
            string? list = null,
            string[]? extras = null,
            ScanProgram? row = null
        )
        {
            var r = await Scan(program.Path, image, list, extras, row: row);
            Assert.Equal(RunOutcome.NotAllowed, r.Outcome);
            Assert.Contains(why, r.StderrHead);
            NothingHappened(program);
        }

        public void NothingHappened(FakeProgram program)
        {
            Assert.False(File.Exists(program.Beside("started")));
            Assert.False(Directory.Exists(Tmp));
            Assert.Equal("", Line);
        }

        public void Dispose()
        {
            Data.Dispose();
            _lists.Dispose();
        }
    }

    private static FakeProgram Program(string body, bool marked = true) => new(body, "holes", marked);

    private static string Text(RunResult r) => Encoding.UTF8.GetString(r.Stdout.Span);

    [Fact]
    public async Task WithoutARowOfItsOwnNothingCanBeStarted()
    {
        using var place = new Place();
        using var program = Program(Started);
        var r = await Runner
            .Create(place.Trail, new RunConfig(null) { Folders = new RecordStore(place.Data.Root) })
            .ScanAsync(Holes, new ScanCall(program.Path, place.List, Image, [], TimeSpan.FromSeconds(30)), Ct);
        Assert.Equal(RunOutcome.NotAllowed, r.Outcome);
        place.NothingHappened(program);
    }

    /// <summary>Also not one that only looks like the listed one. And a runner for something else starts none at all.</summary>
    [Fact]
    public async Task AProgramThatIsNotListedIsRefused()
    {
        using var place = new Place();
        using var program = Program(Started);
        var call = new ScanCall(program.Path, place.List, Image, [], TimeSpan.FromSeconds(30));
        var store = new RecordStore(place.Data.Root);
        foreach (
            var other in new[]
            {
                Holes with
                {
                    ScanArgv = ["remove", "{image}"],
                },
                Holes with
                {
                    DoneCodes = [0],
                },
                Holes with
                { },
            }
        )
        {
            Assert.Equal(
                RunOutcome.NotAllowed,
                (await new Runner(place.Trail, store, [Holes]).ScanAsync(other, call, Ct)).Outcome
            );
        }

        Assert.Equal(
            RunOutcome.NotAllowed,
            (await Runner.Create(place.Trail, new RunConfig(null)).ScanAsync(Holes, call, Ct)).Outcome
        );
        Assert.Equal(
            RunOutcome.NotAllowed,
            (await Runner.ForJudge(place.Trail, store).ScanAsync(Holes, call, Ct)).Outcome
        );
        place.NothingHappened(program);
    }

    [Theory]
    [InlineData("shop")]
    [InlineData("shop:1.2")]
    [InlineData("registry.example/shop@ID")]
    [InlineData("ID ")]
    [InlineData(" ID")]
    [InlineData("ID\n")]
    [InlineData("ID --debug")]
    [InlineData("-x")]
    [InlineData("")]
    [InlineData("{list}")]
    [InlineData("docker:ID")]
    [InlineData("sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcde")] // 63
    [InlineData("sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef0")] // 65
    [InlineData("sha256:0123456789ABCDEF0123456789abcdef0123456789abcdef0123456789abcdef")]
    public async Task ANameNeverReachesTheCommandLine(string name)
    {
        using var place = new Place();
        using var program = Program(Started);
        await place.Refuses(program, name.Replace("ID", Image), "no id of an image");
    }

    [Fact]
    public async Task TheArgumentsAreTheOnesInTheRow()
    {
        using var place = new Place();
        using var program = Program(Args);
        Assert.Equal(
            $"<image><--quiet><--cache-dir><{place.List}><{Image}>",
            Text(await place.Scan(program.Path, Image))
        );
        Assert.Equal($"<version><--cache-dir><{place.List}>", Text(await place.Scan(program.Path, null)));
    }

    /// <summary>A mistake in a row is found when the table is built, and not by what the program makes of it.</summary>
    [Fact]
    public void AWrongRowIsRefusedWhenTheTableIsBuilt()
    {
        Assert.Same(Holes, Assert.Single(ScanTable.Of(Holes)));
        void Refused(ScanProgram row, string why)
        {
            Assert.Contains(why, Assert.Throws<ArgumentException>(() => ScanTable.Of(Holes, row)).Message);
            Assert.Throws<ArgumentException>(() => new Runner(Stream.Null, new RecordStore("/nonexistent"), [row]));
        }
        foreach (
            var argv in new string[][]
            {
                ["--cache-dir", "{list}"],
                ["{image}", "--cache-dir", "{list}"],
                ["{image}", "--cache-dir", "{list}", "{image}"],
                ["--cache-dir", "{list}", "--name={image}"],
                [],
            }
        )
        {
            Refused(Holes with { ScanArgv = argv }, "the image");
        }

        foreach (
            var argv in new string[][]
            {
                ["{image}"],
                ["{list}", "{image}"],
                ["x", "{list}", "{image}"],
                ["--cache-dir={list}", "{image}"],
                ["--cache-dir", "{list}", "--cache-dir", "{list}", "{image}"],
            }
        )
        {
            Refused(Holes with { ScanArgv = argv }, "the lists");
        }

        foreach (
            var argv in new string[][] { ["version"], ["{list}"], ["version", "{list}"], ["--cache-dir={list}"], [] }
        )
        {
            Refused(Holes with { VersionArgv = argv }, "the lists");
        }

        Refused(Holes with { VersionArgv = ["--cache-dir", "{list}", "{image}"] }, "placeholder");
        Refused(Holes with { ScanArgv = ["{other}", "--cache-dir", "{list}", "{image}"] }, "placeholder");
        foreach (var last in new[] { "--cache-dir", "--format", "-f", "--" }) // it would take the image id for its value
        {
            Refused(Holes with { ScanArgv = ["--cache-dir", "{list}", last, "{image}"] }, "switch");
        }

        void Extra(string why, params string[] argv) =>
            Refused(Holes with { Extras = new Dictionary<string, string[]> { ["x"] = argv } }, why);
        Extra("switch", "--also");
        Extra("switch", "--also", "archives", "--format");
        Extra("placeholder", "{list}");
        Extra("placeholder", "--name", "{image}");
        Extra("empty");
        foreach (var file in new[] { "", "/etc/passwd", "../known.db", "db/../../known.db", "db//known.db", "db/." })
        {
            Refused(Holes with { ListFiles = [file] }, "file");
        }

        Refused(Holes with { ListFiles = [] }, "file");
        foreach (var (file, extra) in new[] { ("db/other.db", "archives"), ("db/known.db", "other") })
        {
            Refused(Holes with { DoesWithout = new Dictionary<string, string> { [file] = extra } }, "it does without");
        }
        // Each extra is looked at, and not only the first one.
        Refused(
            Holes with
            {
                Extras = new Dictionary<string, string[]> { ["archives"] = ["--also", "archives"], ["y"] = ["--more"] },
            },
            "switch"
        );
    }

    [Theory]
    [InlineData("list", "a full one")]
    [InlineData("", "a full one")]
    [InlineData("LIST/../list", "a full one")]
    [InlineData("LIST\0", "a full one")]
    [InlineData("LIST/db/known.db", "no such folder")]
    [InlineData("LIST/not-there", "no such folder")]
    [InlineData("OPEN", "is open to them")]
    [InlineData("LINK", "is open to them")]
    [InlineData("GROUP", "the folder is open to them")]
    public async Task TheListFolderIsAPathOfOurs(string list, string why)
    {
        using var place = new Place();
        using var open = TempTree.Open(); // everybody may write in /tmp
        using var program = Program(Started);
        var link = program.Beside("link");
        File.CreateSymbolicLink(link, open.Root);
        if (list == "GROUP")
        {
            File.SetUnixFileMode(place.List, (UnixFileMode)0b111_101_111);
        }

        foreach (var image in new[] { Image, null }) // the version is asked for first
        {
            await place.Refuses(
                program,
                image,
                why,
                list: list.Replace("LIST", place.List)
                    .Replace("OPEN", open.Root)
                    .Replace("LINK", link)
                    .Replace("GROUP", place.List)
            );
        }
    }

    /// <summary>Whoever can change a list can make known holes disappear. The row says which files the program reads.</summary>
    [Theory]
    [InlineData("the file is open", "db/known.db (the file is open to them)")]
    [InlineData("its folder is open", "db/known.db (its folder is open to them)")]
    [InlineData("the second file is open", "extra/more.db (the file is open to them)")]
    [InlineData("the file about it is open", "db/about.json (the file is open to them)")]
    [InlineData("a link to an open folder", "db/known.db (")]
    [InlineData("a link to a folder of ours elsewhere", "db/known.db leads out of")]
    [InlineData("a link to a file of ours elsewhere", "db/known.db leads out of")]
    [InlineData("a link to a folder beside it with a longer name", "db/known.db leads out of")]
    [InlineData("a link to nowhere", "db/known.db leads out of")]
    [InlineData("a folder", "db/known.db is no file")]
    public async Task AListThatOthersCouldChangeIsRefused(string how, string why)
    {
        using var place = new Place();
        using var open = TempTree.Open();
        using var ours = TempTree.OnlyOurs();
        using var program = Program(Started);
        var (file, folder) = (Path.Combine(place.List, "db/known.db"), Path.Combine(place.List, "db"));
        const UnixFileMode forAll = (UnixFileMode)0b111_111_111;
        open.Add("known.db");
        ours.Add("known.db");
        var beside = Directory.CreateDirectory(place.List + "-old").FullName;
        File.WriteAllText(Path.Combine(beside, "known.db"), "");
        void Link(string to)
        {
            Directory.Delete(folder, recursive: true);
            File.CreateSymbolicLink(folder, to);
        }
        switch (how)
        {
            case "the file is open":
                File.SetUnixFileMode(file, forAll);
                break;
            case "its folder is open":
                File.SetUnixFileMode(folder, forAll);
                break;
            case "the second file is open":
                File.SetUnixFileMode(Path.Combine(place.List, "extra/more.db"), forAll);
                break;
            case "the file about it is open":
                File.SetUnixFileMode(Path.Combine(place.List, "db/about.json"), forAll);
                break;
            case "a link to an open folder":
                Link(open.Root);
                break;
            case "a link to a folder of ours elsewhere":
                Link(ours.Root);
                break;
            case "a link to a folder beside it with a longer name":
                Link("../list-old");
                break;
            case "a link to nowhere":
                Link("/nonexistent/lists");
                break;
            case "a link to a file of ours elsewhere":
                File.Delete(file);
                File.CreateSymbolicLink(file, Path.Combine(ours.Root, "known.db"));
                break;
            default:
                File.Delete(file);
                Directory.CreateDirectory(file);
                break;
        }
        foreach (var image in new[] { Image, null })
        {
            await place.Refuses(program, image, why);
        }
    }

    /// <summary>A link that stays inside is fine, and so is a link to the whole folder. What is not there is for the version call to tell.</summary>
    [Fact]
    public async Task AListOfOursIsAcceptedThroughLinksToo()
    {
        using var place = new Place();
        using var program = Program("cat \"$4/db/known.db\"");
        File.Move(Path.Combine(place.List, "db/known.db"), Path.Combine(place.List, "db/today.db"));
        File.CreateSymbolicLink(Path.Combine(place.List, "db/known.db"), "today.db");
        var link = program.Beside("lists");
        File.CreateSymbolicLink(link, place.List);
        Assert.Equal("made up", Text(await place.Scan(program.Path, Image)));
        Assert.Equal("made up", Text(await place.Scan(program.Path, Image, link)));
        Directory.Delete(Path.Combine(place.List, "db"), recursive: true);
        Assert.Equal(RunOutcome.Ok, (await place.Scan(program.Path, null)).Outcome);
    }

    /// <summary>With a list that is not there a scanner can find nothing, and that would look like no holes.</summary>
    [Fact]
    public async Task AScanWithoutAListIsRefusedAndTheVersionIsNot()
    {
        foreach (var file in Holes.ListFiles)
        {
            using var place = new Place();
            using var program = Program(Started);
            File.Delete(Path.Combine(place.List, file));
            await place.Refuses(program, Image, $"there is no {file} in the folder with the lists");
            await place.Refuses(program, Image, $"there is no {file}", extras: ["more"]);
            if (file == "extra/more.db") // the row says that a scan with this extra does not need it
            {
                Assert.Equal(RunOutcome.Ok, (await place.Scan(program.Path, Image, extras: ["archives"])).Outcome);
            }
            else
            {
                await place.Refuses(program, Image, $"there is no {file}", extras: ["archives"]);
            }

            Assert.Equal(RunOutcome.Ok, (await place.Scan(program.Path, null)).Outcome);
        }
    }

    /// <summary>Somebody could put a list there while the scanner starts.</summary>
    [Theory]
    [InlineData("db/known.db", "db/known.db (its folder is open to them)")]
    [InlineData("db/about.json", "db/known.db (its folder is open to them)")]
    [InlineData("extra/more.db", "extra/more.db (its folder is open to them)")]
    public async Task AMissingListDoesNotHideAnOpenFolder(string missing, string why)
    {
        using var place = new Place();
        using var program = Program(Started);
        var at = Path.Combine(place.List, missing);
        File.Delete(at);
        File.SetUnixFileMode(Path.GetDirectoryName(at)!, (UnixFileMode)0b111_111_111);
        foreach (var image in new[] { Image, null })
        {
            await place.Refuses(program, image, why);
        }
    }

    [Fact]
    public void WhenWeCannotTellWhoCanChangeAListItIsRefused()
    {
        Assert.Contains("cannot tell", ScanCheck.Lists(("", ""), "the lists"));
        Assert.Contains(
            "the lists (its folder is open to them)",
            ScanCheck.Lists(("its folder", "is open to them"), "the lists")
        );
        Assert.Null(ScanCheck.Lists(null, "the lists"));
    }

    /// <summary>The scanner starts in its work folder, so a path that was typed from somewhere else leads nowhere there.</summary>
    [Fact]
    public async Task ADataFolderMayBeTypedAsARelativePath()
    {
        using var place = new Place();
        using var program = Program("cd \"$HOME\" && pwd && cd \"$TMPDIR\" && pwd");
        using var here = TempTree.OnlyOurs();
        var data = Path.GetRelativePath(Environment.CurrentDirectory, here.Root);
        Assert.DoesNotContain("..", data); // enough of them lead to / from anywhere, and then the mistake would not show
        var tmp = Path.Combine(here.Root, "tmp");
        var r = await new Runner(place.Trail, new RecordStore(data), [Holes]).ScanAsync(
            Holes,
            new ScanCall(program.Path, place.List, Image, [], TimeSpan.FromSeconds(30)),
            Ct
        );
        Assert.Matches($"^{tmp}/([^/]+)/home\n{tmp}/\\1/tmp\n$", Text(r));
        Assert.Empty(Directory.EnumerateFileSystemEntries(tmp));
    }

    [Fact]
    public async Task WithoutAWorkFolderItIsNotStarted()
    {
        using var place = new Place();
        using var program = Program(Started);
        place.Data.Add("tmp", "a file where the folder should be");
        foreach (var image in new[] { Image, null })
        {
            Assert.Equal(
                (RunOutcome.Failed, "we could not make an empty folder to start it in"),
                (await place.Scan(program.Path, image)) is var r ? (r.Outcome, r.StderrHead) : default
            );
        }

        place.NothingHappened(program);
    }

    /// <summary>A scan can leave a gigabyte. A folder that it closed must not keep it there.</summary>
    [Fact]
    public async Task AFolderThatTheScannerClosedIsRemovedToo()
    {
        using var place = new Place();
        using var outside = new TempTree();
        outside.Add("kept/file");
        var kept = Path.Combine(outside.Root, "kept");
        File.SetUnixFileMode(kept, (UnixFileMode)0b101_000_000);
        const string body =
            "cd \"$TMPDIR\"; mkdir -p a/b/c d; echo x > a/b/c/layer; echo x > d/layer; ln -s 'OUT' a/b/out; ln -s 'OUT' out; chmod 500 a/b/c; chmod 0 a/b d; chmod 500 a .";
        using var program = Program(body.Replace("OUT", kept));
        await place.Scan(program.Path, Image);
        Assert.Empty(Directory.EnumerateFileSystemEntries(place.Tmp));
        Assert.Equal((UnixFileMode)0b101_000_000, File.GetUnixFileMode(kept)); // no link was followed
        Assert.True(File.Exists(Path.Combine(kept, "file")));
        File.SetUnixFileMode(kept, (UnixFileMode)0b111_000_000);

        // Also what an earlier run had to leave behind, and nothing that is not ours.
        var left = Path.Combine(place.Tmp, "judge-0011223344556677");
        place.Data.Add("tmp/judge-0011223344556677/tmp/a/layer", "x");
        place.Data.Add("tmp/somebody/a/file", "x");
        foreach (var closed in new[] { Path.Combine(left, "tmp/a"), Path.Combine(place.Tmp, "somebody/a") })
        {
            File.SetUnixFileMode(closed, (UnixFileMode)0b101_000_000);
        }

        Directory.SetLastWriteTimeUtc(left, DateTime.UtcNow.AddHours(-2));
        await place.Scan(program.Path, null);
        Assert.Equal(["somebody"], Directory.EnumerateDirectories(place.Tmp).Select(Path.GetFileName));
        Assert.Equal((UnixFileMode)0b101_000_000, File.GetUnixFileMode(Path.Combine(place.Tmp, "somebody/a")));
        File.SetUnixFileMode(Path.Combine(place.Tmp, "somebody/a"), (UnixFileMode)0b111_000_000);
    }

    /// <summary>
    /// A path too long for the system stands for a folder that we cannot open. Everything else goes, and what has to stay
    /// was opened to us alone.
    /// </summary>
    [Fact]
    public void ClearingGoesOnAfterAFolderItCannotOpen()
    {
        const UnixFileMode open = (UnixFileMode)0b111_000_000,
            closed = (UnixFileMode)0b101_000_000;
        var name = new string('d', 240);
        using var data = TempTree.OnlyOurs();
        var folders = (IWorkFolders)new RecordStore(data.Root);
        var folder = folders.Make();
        // Two that are short enough, and then one put into the other.
        var (top, rest) = (Deep(folder), Deep(Path.Combine(data.Root, "rest")));
        Directory.Move(rest[0], Path.Combine(top[^1], name));
        foreach (var it in top.Append(Path.Combine(top[^1], name)))
        {
            File.SetUnixFileMode(it, closed);
        }

        folders.Remove(folder);

        Assert.All(top, f =>
            Assert.Equal((open, 1), (File.GetUnixFileMode(f), Directory.EnumerateFileSystemEntries(f).Count()))
        );
        Directory.Move(Path.Combine(top[^1], name), rest[0]); // .NET cannot remove what is that deep
        rest.ForEach(f => File.SetUnixFileMode(f, open));
        Assert.True(Directory.Exists(Path.Combine(rest[^1], "a")));
        foreach (
            var it in rest.SelectMany(f => new[] { Path.Combine(f, "a"), Path.Combine(f, "z") }).Where(Directory.Exists)
        )
        {
            File.SetUnixFileMode(it, open);
        }

        // In each folder the next one, made between two others: one of them is found after it, whatever the order.
        List<string> Deep(string at)
        {
            var all = new List<string>();
            for (; all.Count < 9; at = Path.Combine(at, name))
            {
                all.Add(at);
                foreach (var inside in new[] { "a", name, "z" })
                {
                    Directory.CreateDirectory(Path.Combine(at, inside));
                }

                foreach (var inside in new[] { "a", "z" })
                {
                    File.WriteAllText(Path.Combine(at, inside, "file"), "x");
                    File.SetUnixFileMode(Path.Combine(at, inside), closed);
                }
            }
            Directory.Delete(at);
            all[1..].ForEach(f => File.SetUnixFileMode(f, all[0] == folder ? open : closed));
            return all;
        }
    }

    /// <summary>No shell gets to read it line by line, and it does not look like a scan that ended.</summary>
    [Theory]
    [InlineData("a damaged program")]
    [InlineData("for another processor")]
    [InlineData("no program and no script")]
    [InlineData("no right to run")]
    [InlineData("its interpreter is not there")]
    public async Task AFileTheSystemCannotRunIsAFailure(string what)
    {
        using var place = new Place();
        using var program = Program(Started);
        var line = $"\necho started > '{program.Beside("started")}'\n";
        byte[] Foreign()
        {
            var real = File.ReadAllBytes("/bin/sh");
            // Which processor it is for. No processor has this number, so no emulator can stand in for it.
            (real[18], real[19]) = (0xFF, 0xFF);
            return real;
        }
        if (what == "no right to run")
        {
            File.SetUnixFileMode(program.Path, (UnixFileMode)0b110_000_000);
        }
        else
        {
            File.WriteAllBytes(
                program.Path,
                what switch
                {
                    "a damaged program" => Encoding.Latin1.GetBytes("\u007fELF\u0002\u0001\u0001" + line),
                    "for another processor" => Foreign(),
                    "no program and no script" => Encoding.UTF8.GetBytes(line),
                    _ => Encoding.UTF8.GetBytes("#!/nonexistent/shell" + line),
                }
            );
        }

        foreach (var image in new[] { Image, null })
        {
            var r = await place.Scan(program.Path, image);
            Assert.False(File.Exists(program.Beside("started")));
            Assert.Equal(
                (RunOutcome.Failed, "holes could not be started"),
                (r.Outcome, SightOf.Result(r, "holes", Holes.DoneCodes).Why)
            );
        }
        Assert.Empty(Directory.EnumerateFileSystemEntries(place.Tmp));
    }

    /// <summary>Nobody can catch that signal. The system ends the scanner for us.</summary>
    [Fact]
    public async Task WhenWeAreKilledTheScannerEndsToo()
    {
        const string marker = "9.01371120";
        using var place = new Place();
        using var program = Program($"exec sleep {marker}");
        using var senn = OpinionTests.Senn(
            $"export {MadeUpScanner.AskedOf}='{program.Path}|{place.List}|{place.Data.Root}'; exec \"$@\"",
            "help"
        );
        while (!JudgeRunnerTests.Runs(marker) && !senn.HasExited)
        {
            await Task.Delay(10, Ct);
        }

        Assert.False(senn.HasExited);
        senn.Kill();
        await senn.WaitForExitAsync(Ct);
        for (var i = 0; i < 50 && JudgeRunnerTests.Runs(marker); i++)
        {
            await Task.Delay(20, Ct);
        }

        Assert.False(JudgeRunnerTests.Runs(marker));
    }

    internal static int NiceOf(string stat) => int.Parse(File.ReadAllText(stat).Split(") ")[^1].Split(' ')[16]);

    /// <summary>A scanner has many threads, and each has a priority of its own. Here a Senn stands in for one.</summary>
    [Fact]
    public async Task EveryThreadGivesWay()
    {
        const string marker = "9.01371121";
        using var place = new Place();
        using var program = Program($"exec sleep {marker}");
        const string call = "judge-0011223344556677";
        using var senn = OpinionTests.Senn(
            $"export {MadeUpScanner.AskedOf}='{program.Path}|{place.List}|{place.Data.Root}' SENN_CALL={call}; exec setsid \"$@\"",
            "help"
        );
        while (!JudgeRunnerTests.Runs(marker) && !senn.HasExited)
        {
            await Task.Delay(10, Ct);
        }

        List<int> Threads() =>
            [.. Directory.EnumerateDirectories($"/proc/{senn.Id}/task").Select(t => NiceOf(t + "/stat"))];
        Runner.GiveWay(senn.Id, "judge-7766554433221100"); // not the mark it has
        var before = Threads();
        Runner.GiveWay(senn.Id, call);
        var threads = Threads();
        var ours = NiceOf("/proc/self/stat");
        senn.Kill();
        await senn.WaitForExitAsync(Ct);
        Assert.All(before, n => Assert.Equal(ours, n));
        Assert.True(threads.Count > 3);
        Assert.All(threads, n => Assert.Equal(Math.Max(ours, 10), n));
        Assert.Equal(ours, NiceOf("/proc/self/stat"));
    }

    /// <summary>With made-up processes. 0 is the group of whoever asks, and 1 starts the system.</summary>
    [Fact]
    public void OnlyWhatHasOurMarkGivesWay()
    {
        const string call = "judge-0011223344556677";
        static byte[] Env(string entry) => Encoding.UTF8.GetBytes($"HOME=/\0{entry}\0");
        List<int> Lowered(int id, string of, params byte[]?[] looks)
        {
            var (lowered, left) = (new List<int>(), new Queue<byte[]?>(looks));
            Runner.GiveWay(id, of, _ => left.Count > 1 ? left.Dequeue() : left.Peek(), lowered.Add, _ => [], _ => true);
            return lowered;
        }
        Assert.Equal([4242], Lowered(4242, call, Env("SENN_CALL=" + call)));
        Assert.Equal([4242], Lowered(4242, call, [], null, Env("SENN_CALL=" + call))); // just starting another program
        foreach (var id in new[] { 1, 0, -1, -4242, int.MinValue, Environment.ProcessId })
        {
            Assert.Empty(Lowered(id, call, Env("SENN_CALL=" + call)));
        }

        foreach (
            var other in new byte[]?[]
            {
                null,
                [],
                Env("SENN_CALL=judge-7766554433221100"),
                Env("SENN_CALL=" + call + "0"),
                Env("X_SENN_CALL=" + call),
            }
        )
        {
            Assert.Empty(Lowered(4242, call, other));
        }

        Assert.Empty(Lowered(4242, "", Env("SENN_CALL=")));
    }

    private static byte[] MarkOf(string call) => Encoding.UTF8.GetBytes($"HOME=/\0SENN_CALL={call}\0");

    /// <summary>What a program shows before it is in place: first the environment of whoever started it, then none.</summary>
    [Theory]
    [InlineData(1, 0)]
    [InlineData(5, 0)]
    [InlineData(3, 2)]
    public void TheEnvironmentOfTheStarterIsNoAnswerYet(int ofTheStarter, int none)
    {
        const string call = "judge-0011223344556677";
        var lowered = new List<int>();
        var looks = 0;
        byte[] Shows(int id) =>
            ++looks <= ofTheStarter ? Encoding.UTF8.GetBytes("HOME=/root\0PATH=/usr/bin\0")
            : looks <= ofTheStarter + none ? []
            : MarkOf(call);
        Runner.GiveWay(4242, call, Shows, lowered.Add, _ => [lowered.Count == 0 ? 0 : 10], _ => true);
        Assert.Equal([4242], lowered);
        Assert.Equal(ofTheStarter + none + 1, looks);
    }

    /// <summary>A wrapper script with nice, for example. For root the call would give it a better priority again.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void AProgramThatLowersItselfBeforeItsMarkShowsIsLeftAlone(int without)
    {
        const string call = "judge-0011223344556677";
        var lowered = new List<int>();
        var looks = 0;
        // It lowers itself after our last look without the mark. So only what we read after that look is true.
        byte[] Shows(int id) => ++looks <= without ? [] : MarkOf(call);
        Runner.GiveWay(4242, call, Shows, lowered.Add, _ => [looks < without ? 0 : 15], _ => true);
        Assert.Empty(lowered);
        Assert.Equal(without, looks);
    }

    [Fact]
    public void RightBeforeEachCallWeReadThePrioritiesAndThenLookAtTheMark()
    {
        const string call = "judge-0011223344556677";
        var (steps, looks, calls) = (new List<string>(), 0, 0);
        Runner.GiveWay(
            4242,
            call,
            _ =>
            {
                steps.Add("look");
                return ++looks <= 2 ? [] : MarkOf(call);
            },
            _ =>
            {
                steps.Add("call");
                calls++;
            },
            _ =>
            {
                steps.Add("read");
                return [calls < 2 ? 0 : 10];
            },
            _ =>
            {
                steps.Add("wait");
                return true;
            }
        );
        Assert.Equal("read look wait read look wait read look call read look call read", string.Join(' ', steps));
    }

    [Fact]
    public void AStrangerIsNeverAskedAndWeStopLooking()
    {
        var lowered = new List<int>();
        var looks = 0;
        byte[] Shows(int id)
        {
            looks++;
            return MarkOf("judge-7766554433221100");
        }
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Runner.GiveWay(4242, "judge-0011223344556677", Shows, lowered.Add, _ => [0], _ => true);
        Assert.Empty(lowered);
        Assert.True(looks > 1);
        Assert.InRange(clock.ElapsedMilliseconds, 100, 10_000); // room for a busy server, on both sides
    }

    [Fact]
    public void WeDoNotWaitForAProgramThatHasEnded()
    {
        var lowered = new List<int>();
        var (looks, asked) = (0, 0);
        byte[] Shows(int id)
        {
            looks++;
            return [];
        }
        Runner.GiveWay(4242, "judge-0011223344556677", Shows, lowered.Add, _ => [0], _ => ++asked < 3);
        Assert.Empty(lowered);
        Assert.Equal((3, 3), (looks, asked));
    }

    /// <summary>A real one that gets its mark late. It goes on only after we have seen it without.</summary>
    [Fact]
    public async Task AProgramThatGetsItsMarkLateGivesWayToo()
    {
        const string call = "judge-0011223344556677";
        var start = new System.Diagnostics.ProcessStartInfo(
            "/bin/sh",
            ["-c", $"read go; exec env SENN_CALL={call} sleep 9.01371123"]
        )
        {
            RedirectStandardInput = true,
            StartDetached = true,
        };
        using var program = System.Diagnostics.Process.Start(start)!;
        byte[]? first = null;
        byte[]? Shows(int id)
        {
            var shown = Strays.EnvironmentOf(id);
            if (first is null)
            {
                first = shown ?? [];
                program.StandardInput.WriteLine("go");
                program.StandardInput.Flush();
                return shown;
            }

            // Three programs start one after the other here. On a busy server that can take longer than we wait for one.
            for (var i = 0; i < 1000 && (shown is null || !Strays.IsOurs(id, shown, call)); i++)
            {
                Thread.Sleep(10);
                shown = Strays.EnvironmentOf(id);
            }

            return shown;
        }
        Runner.GiveWay(
            program.Id,
            call,
            Shows,
            group => Libc.setpriority(1, (uint)group, 10),
            Runner.ThreadsOf,
            Runner.IsThere
        );
        var nice = NiceOf($"/proc/{program.Id}/stat");
        program.Kill();
        await program.WaitForExitAsync(Ct);
        Assert.False(Strays.IsOurs(program.Id, first!, call));
        Assert.Equal(Math.Max(NiceOf("/proc/self/stat"), 10), nice);
    }

    [Fact]
    public async Task OneThatHasEndedIsNotThere()
    {
        // The shell becomes a program that never asks how its child ended. The child waits for our word, or the shell could
        // still be there when it ends, and would ask.
        var start = new System.Diagnostics.ProcessStartInfo(
            "/bin/sh",
            ["-c", "exec 3<&0; (read go <&3) & echo $!; exec sleep 9.01371124 3<&-"]
        )
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
        };
        using var program = System.Diagnostics.Process.Start(start)!;
        var child = int.Parse((await program.StandardOutput.ReadLineAsync(Ct))!);
        for (var i = 0; i < 500 && !File.ReadAllText($"/proc/{program.Id}/stat").Contains("(sleep)"); i++)
        {
            await Task.Delay(10, Ct);
        }

        Assert.True(Runner.IsThere(child));
        await program.StandardInput.WriteLineAsync("go");
        await program.StandardInput.FlushAsync(Ct);
        for (var i = 0; i < 500 && Runner.IsThere(child); i++)
        {
            await Task.Delay(10, Ct);
        }

        var (ended, runs, stat) = (Runner.IsThere(child), Runner.IsThere(program.Id), $"/proc/{child}/stat");
        var stillListed = File.Exists(stat);
        program.Kill();
        await program.WaitForExitAsync(Ct);
        Assert.Equal((false, true, true), (ended, runs, stillListed));
        Assert.False(Runner.IsThere(program.Id));
    }

    [Fact]
    public void GiveWayAsksAgainWhenAThreadStillGivesWayTooLittle()
    {
        const string call = "judge-0011223344556677";
        var lowered = new List<int>();
        var (looks, marks) = (0, 0);
        IReadOnlyList<int> Threads(int id) => ++looks < 3 ? [0] : [10, 10];
        Runner.GiveWay(
            4242,
            call,
            id =>
            {
                marks++;
                return MarkOf(call);
            },
            lowered.Add,
            Threads,
            _ => true
        );
        Assert.Equal([4242, 4242], lowered);
        Assert.Equal((3, 2), (looks, marks));
    }

    [Fact]
    public void GiveWayAsksOnceWhenEveryThreadGivesWayThen()
    {
        const string call = "judge-0011223344556677";
        var lowered = new List<int>();
        var (looks, marks) = (0, 0);
        IReadOnlyList<int> Threads(int id)
        {
            return ++looks == 1 ? [0, 10] : [10, 10];
        }
        Runner.GiveWay(
            4242,
            call,
            id =>
            {
                marks++;
                return MarkOf(call);
            },
            lowered.Add,
            Threads,
            _ => true
        );
        Assert.Equal([4242], lowered);
        Assert.Equal((2, 1), (looks, marks));
    }

    [Fact]
    public void GiveWayStopsAfterTheLastRoundWhenAThreadNeverGivesWay()
    {
        const string call = "judge-0011223344556677";
        var lowered = new List<int>();
        var (looks, marks) = (0, 0);
        IReadOnlyList<int> Threads(int id)
        {
            looks++;
            return [0];
        }
        Runner.GiveWay(
            4242,
            call,
            id =>
            {
                marks++;
                return MarkOf(call);
            },
            lowered.Add,
            Threads,
            _ => true
        );
        Assert.Equal(Enumerable.Repeat(4242, Runner.GiveWayRounds), lowered);
        Assert.Equal((Runner.GiveWayRounds, Runner.GiveWayRounds), (looks, marks));
    }

    [Fact]
    public void GiveWayStopsAtOnceWhenTheMarkIsLostBetweenTwoRounds()
    {
        const string call = "judge-0011223344556677";
        var lowered = new List<int>();
        var (looks, marks) = (0, 0);
        IReadOnlyList<int> Threads(int id)
        {
            looks++;
            return [0];
        }
        Runner.GiveWay(
            4242,
            call,
            id =>
            {
                marks++;
                return marks == 1 ? MarkOf(call) : null;
            },
            lowered.Add,
            Threads,
            _ => true
        );
        Assert.Equal([4242], lowered);
        Assert.Equal((2, 2), (looks, marks));
    }

    [Fact]
    public void GiveWayStillWantsTenFromOneThatStartedWithFive()
    {
        const string call = "judge-0011223344556677";
        var lowered = new List<int>();
        var looks = 0;
        IReadOnlyList<int> Threads(int id) =>
            ++looks == 1 ? [5]
            : looks == 2 ? [7]
            : [10];
        Runner.GiveWay(4242, call, _ => MarkOf(call), lowered.Add, Threads, _ => true);
        Assert.Equal([4242, 4242], lowered);
        Assert.Equal(3, looks);
    }

    /// <summary>For root the call would give it a better priority. When we see no thread at all, we ask once.</summary>
    [Theory]
    [InlineData(1, 9)]
    [InlineData(1, 15, 9)]
    [InlineData(0, 10)]
    [InlineData(0, 15)]
    [InlineData(0, 10, 15)]
    [InlineData(1)]
    public void NobodyIsAskedWhenTheProgramGivesWayAsMuchAlready(int calls, params int[] threads)
    {
        const string call = "judge-0011223344556677";
        var lowered = new List<int>();
        Runner.GiveWay(4242, call, _ => MarkOf(call), lowered.Add, _ => lowered.Count == 0 ? threads : [10], _ => true);
        Assert.Equal(calls, lowered.Count);
    }

    /// <summary>Each thread has a priority of its own, so that of our first one says nothing about the program.</summary>
    [Theory]
    [InlineData(10, 0)]
    [InlineData(0, 15)]
    public async Task ThePriorityOfTheProgramItselfCounts(int first, int starting)
    {
        using var place = new Place();
        using var program = Program("sleep 0.3; cut -d\" \" -f19 /proc/$$/stat > \"$HERE/nice\"");
        var ours = NiceOf("/proc/self/stat");
        (first, starting) = (Math.Max(ours, first), Math.Max(ours, starting)); // only root may go the other way
        using var senn = OpinionTests.Senn(
            $"export {MadeUpScanner.AskedOf}='{program.Path}|{place.List}|{place.Data.Root}|{first}|{starting}'; exec \"$@\"",
            "help"
        );
        await senn.WaitForExitAsync(Ct);
        Assert.Equal(Math.Max(starting, 10), int.Parse(File.ReadAllText(program.Beside("nice"))));
    }

    [Theory]
    [InlineData("7 (x) S 1 2 3 4 5 6 7 8 9 10 11 12 13 14 30 -5 1 0", -5)]
    [InlineData("7 (a) b) ) S 1 2 3 4 5 6 7 8 9 10 11 12 13 14 30 10 1 0", 10)]
    [InlineData("", null)]
    [InlineData("7 (x", null)]
    [InlineData("7 (x) S 1 2 3 4 5 6 7 8 9 10 11 12 13 14 30", null)]
    [InlineData("7 (x) S 1 2 3 4 5 6 7 8 9 10 11 12 13 14 30 ", null)]
    public void APriorityThatWeCannotReadIsNone(string stat, int? nice) => Assert.Equal(nice, Runner.NiceOf(stat));

    [Fact]
    public async Task WeSeeThePriorityOfARealThread()
    {
        using var program = System.Diagnostics.Process.Start("nice", ["-n", "3", "sleep", "9.01371122"]);
        var wanted = Math.Min(NiceOf("/proc/self/stat") + 3, 19);
        IReadOnlyList<int> seen = [];
        for (var i = 0; i < 500 && !seen.SequenceEqual([wanted]); i++)
        {
            await Task.Delay(10, Ct);
            seen = Runner.ThreadsOf(program.Id);
        }

        program.Kill();
        await program.WaitForExitAsync(Ct);
        Assert.Equal([wanted], seen);
        Assert.Empty(Runner.ThreadsOf(program.Id)); // it is gone
    }

    [Fact]
    public async Task AnExtraAddsOnlyItsOwnArguments()
    {
        using var place = new Place();
        using var program = Program(Args);
        Assert.Equal(
            $"<image><--quiet><--cache-dir><{place.List}><--also><archives><{Image}>",
            Text(await place.Scan(program.Path, Image, extras: ["archives"]))
        );
        Assert.Equal(
            $"<image><--quiet><--cache-dir><{place.List}><--more=yes><--also><archives><{Image}>",
            Text(await place.Scan(program.Path, Image, extras: ["more", "archives"]))
        );
    }

    [Fact]
    public async Task AnExtraTheRowDoesNotNameIsRefused()
    {
        using var place = new Place();
        using var program = Program(Started);
        foreach (var word in new[] { "--also", "Archives", "", "{image}" })
        {
            await place.Refuses(program, Image, "does not know", extras: ["archives", word]);
        }

        await place.Refuses(program, null, "only for a scan", extras: ["archives"]);
    }

    [Fact]
    public async Task EnvironmentIsOnlyWhatTheRulesName()
    {
        using var place = new Place();
        using var program = Program("echo \"FOLDER=$(pwd)\"\nexec env", marked: false);
        var row = Holes with
        {
            FixedEnv = new Dictionary<string, string>
            {
                ["HOLES_QUIET"] = "1",
                ["HOME"] = "/elsewhere",
                ["SENN_CALL"] = "x",
            },
        };
        foreach (
            var (image, it, more) in new[]
            {
                (Image, Holes, new string[0]),
                (null, Holes, []),
                (Image, row, ["HOLES_QUIET"]),
            }
        )
        {
            var lines = Text(await place.Scan(program.Path, image, row: it))
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Split('=', 2))
                .ToDictionary(l => l[0], l => l[1]);
            var folder = lines["FOLDER"];
            Assert.Equal(
                more.Concat(["HOME", "LC_ALL", "PATH", "SENN_CALL", "TMPDIR"]),
                lines.Keys.Except(["FOLDER", "PWD", "_", "SHLVL", "OLDPWD"]).Order(StringComparer.Ordinal)
            ); // those are the shell's own
            Assert.Equal(
                (folder + "/home", folder + "/tmp", Path.GetFileName(folder), "C", string.Join(':', Runner.SearchPath)),
                (lines["HOME"], lines["TMPDIR"], lines["SENN_CALL"], lines["LC_ALL"], lines["PATH"])
            );
        }
    }

    [Fact]
    public async Task TheHomeStaysEmptyAndTheWorkFolderIsGoneAfterwards()
    {
        using var place = new Place();
        using var program = Program(
            "pwd; ls -A; ls -A \"$HOME\" \"$TMPDIR\" | grep -v : | tr -d '\\n'; stat -c %a . \"$HOME\" \"$TMPDIR\"; echo x > \"$TMPDIR/layer\"; ln -s \"$HERE\" \"$TMPDIR/out\""
        );
        var said = Text(await place.Scan(program.Path, Image)).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.StartsWith(place.Tmp + "/", said[0]);
        Assert.Equal(["home", "tmp", "700", "700", "700"], said[1..]);
        Assert.Empty(Directory.EnumerateFileSystemEntries(place.Tmp));
        Assert.True(File.Exists(program.Path)); // the link was removed and not followed

        using var slow = Program("echo x > \"$TMPDIR/layer\"; exec sleep 30");
        Assert.Equal(
            RunOutcome.Timeout,
            (await place.Scan(slow.Path, Image, limit: TimeSpan.FromMilliseconds(300))).Outcome
        );
        Assert.Empty(Directory.EnumerateFileSystemEntries(place.Tmp));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        stop.CancelAfter(300);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => place.Scan(slow.Path, Image, ct: stop.Token));
        Assert.Empty(Directory.EnumerateFileSystemEntries(place.Tmp));
    }

    [Fact]
    public async Task TheListFolderIsNotWrittenByUs()
    {
        using var place = new Place();
        using var program = Program("[ $1 = version ] || cat \"$4/db/known.db\"");
        string State()
        {
            using var stat = Process.Start(
                new ProcessStartInfo("find", [place.List, "-printf", "%p %s %m %T@ %C@\\n"])
                {
                    RedirectStandardOutput = true,
                }
            )!;
            return stat.StandardOutput.ReadToEnd();
        }
        var before = State();
        Assert.Equal("made up", Text(await place.Scan(program.Path, Image)));
        await place.Scan(program.Path, null);
        Assert.Contains("known.db", before);
        Assert.Equal(before, State());
    }

    [Fact]
    public async Task BadPathsAreRefused()
    {
        using var place = new Place();
        using var program = Program(Started);
        using var other = new FakeProgram(Started, "another");
        async Task Refused(string path, RunOutcome how, string why)
        {
            foreach (var image in new[] { Image, null }) // the version is asked for first
            {
                var r = await place.Scan(path, image);
                Assert.Equal(how, r.Outcome);
                Assert.Contains(why, r.StderrHead);
            }
        }
        var folder = Path.GetDirectoryName(program.Path)!;
        await Refused("holes", RunOutcome.Missing, "full one");
        await Refused(program.Path + "\0", RunOutcome.Missing, "full one");
        await Refused($"{folder}/../{Path.GetFileName(folder)}/holes", RunOutcome.NotAllowed, "full one");
        await Refused(other.Path, RunOutcome.NotAllowed, "end in holes");
        await Refused("/nonexistent/holes", RunOutcome.Missing, "no such program");
        using var open = TempTree.Open(); // everybody may write in /tmp
        File.Copy(program.Path, Path.Combine(open.Root, "holes"));
        await Refused(Path.Combine(open.Root, "holes"), RunOutcome.NotAllowed, "is open to them");
        File.SetUnixFileMode(program.Path, (UnixFileMode)0b111_101_111);
        await Refused(program.Path, RunOutcome.NotAllowed, "the file is open to them");
        place.NothingHappened(program);
        place.NothingHappened(other);
    }

    /// <summary>A child in a session of its own, and one whose parent is gone. After the limit, and after a good end.</summary>
    [Theory]
    [InlineData("5.01371101", "sleep M & wait", 400)]
    [InlineData("5.01371102", "(cd / && setsid sleep M >/dev/null 2>&1 &)\nsleep 30", 400)]
    [InlineData("5.01371103", "(cd / && setsid sleep M >/dev/null 2>&1 &)\nsleep 0.2", 20_000)]
    [InlineData("5.01371104", "sleep M &\nsleep 0.2", 20_000)] // it holds our end of the output
    public async Task ASlowScannerIsEndedByTagAndItsChildrenToo(string marker, string body, int limit)
    {
        using var place = new Place();
        using var program = Program(body.Replace("M", marker));
        var clock = Stopwatch.StartNew();
        var r = await place.Scan(program.Path, Image, limit: TimeSpan.FromMilliseconds(limit));
        Assert.False(JudgeRunnerTests.Runs(marker));
        Assert.Equal(limit == 400 ? RunOutcome.Timeout : RunOutcome.Ok, r.Outcome);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(4), $"took {clock.Elapsed}");
    }

    [Theory]
    [InlineData("in the folder", true)]
    [InlineData("in the folder", false)]
    [InlineData("with the tag of another call", true)]
    [InlineData("with the tag of another call", false)]
    [InlineData("with a longer tag", true)]
    [InlineData("with a longer tag", false)]
    public async Task WhatWeDidNotStartLivesOn(string which, bool endsWell)
    {
        using var place = new Place();
        using var program = Program("echo x > \"$HERE/calls\"\nwhile [ ! -e \"$HERE/go\" ]; do sleep 0.02; done");
        var scan = place.Scan(program.Path, Image, limit: TimeSpan.FromSeconds(endsWell ? 20 : 1));
        while (program.Calls == 0)
        {
            await Task.Delay(5, Ct);
        }

        var folder = Assert.Single(Directory.EnumerateDirectories(place.Tmp));
        using var other = which switch
        {
            "in the folder" => new JudgeRunnerTests.Bystander(Path.Combine(folder, "home")),
            "with a longer tag" => new JudgeRunnerTests.Bystander("/", ("SENN_CALL", Path.GetFileName(folder) + "0")),
            _ => new JudgeRunnerTests.Bystander("/", ("SENN_CALL", "judge-0011223344556677")),
        };
        if (endsWell)
        {
            File.WriteAllText(program.Beside("go"), "");
        }

        Assert.Equal(endsWell ? RunOutcome.Ok : RunOutcome.Timeout, (await scan).Outcome);
        await Task.Delay(50, Ct);
        Assert.True(other.Lives);
    }

    /// <summary>Some programs end with another code when they find something.</summary>
    [Fact]
    public async Task AnotherExitCodeIsToldApartFromAFailure()
    {
        using var place = new Place();
        using var found = Program("exit 3");
        using var broke = Program("echo trouble >&2; exit 1");
        var three = await place.Scan(found.Path, Image);
        var one = await place.Scan(broke.Path, Image);
        Assert.Equal(
            (RunOutcome.Ok, 3, RunOutcome.Ok, 1, "trouble\n"),
            (three.Outcome, three.ExitCode, one.Outcome, one.ExitCode, one.StderrHead)
        );
        Assert.Equal((Sight.Seen, ""), SightOf.Result(three, "holes", Holes.DoneCodes));
        Assert.Equal((Sight.Failed, "holes ended with an error"), SightOf.Result(one, "holes", Holes.DoneCodes));
        Assert.Equal(Sight.Failed, SightOf.Result(three with { ExitCode = 0 }, "holes", [3]).Sight); // the row says all of them
        Assert.Equal(Sight.Failed, SightOf.Result(three, "ss").Sight); // nobody else's codes changed
        Assert.Equal(Sight.Failed, SightOf.Result(three with { Truncated = true }, "holes", Holes.DoneCodes).Sight);
    }

    [Fact]
    public async Task OutputOverTheCapIsMarked()
    {
        using var place = new Place();
        using var program = Program("head -c 70000000 /dev/zero");
        // It has no line end, and it still ends within the limit.
        var r = await place.Scan(program.Path, Image, limit: TimeSpan.FromSeconds(8));
        Assert.Equal((RunOutcome.Ok, true, 64 << 20), (r.Outcome, r.Truncated, r.Stdout.Length));
    }

    [Fact]
    public async Task TrailHasSizesNotOutput()
    {
        using var place = new Place();
        using var program = Program("echo the-answer; echo the-trouble >&2; exit 3");
        await place.Scan(program.Path, Image);
        var line = JsonDocument.Parse(Assert.Single(place.Line.TrimEnd('\n').Split('\n'))).RootElement;
        Assert.Equal(["id", "argv", "exit", "ms", "bytes", "at"], line.EnumerateObject().Select(p => p.Name));
        Assert.Equal(
            ("scan.holes", 3, 11),
            (
                line.GetProperty("id").GetString(),
                line.GetProperty("exit").GetInt32(),
                line.GetProperty("bytes").GetInt32()
            )
        );
        Assert.All(["the-answer", "the-trouble"], t => Assert.DoesNotContain(t, place.Line));
    }

    [Fact]
    public async Task TheTrailNamesTheImageIdAndNotTheListFolder()
    {
        using var place = new Place();
        using var program = Program("true");
        await place.Scan(program.Path, Image, extras: ["archives"]);
        await place.Scan(program.Path, null);
        var argv = place
            .Line.TrimEnd('\n')
            .Split('\n')
            .Select(l =>
                JsonDocument
                    .Parse(l)
                    .RootElement.GetProperty("argv")
                    .EnumerateArray()
                    .Select(a => a.GetString()!)
                    .ToArray()
            )
            .ToList();
        Assert.Equal([program.Path, "image", "--quiet", "--cache-dir", "{list}", "--also", "archives", Image], argv[0]);
        Assert.Equal([program.Path, "version", "--cache-dir", "{list}"], argv[1]);
        Assert.DoesNotContain(place.List, place.Line);
    }

    [Fact]
    public async Task ItGivesWayToOthers()
    {
        using var place = new Place();
        using var program = Program("sleep 0.3; sh -c 'cut -d\" \" -f19 /proc/$$/stat'");
        Assert.Equal(Math.Max(NiceOf("/proc/self/stat"), 10), int.Parse(Text(await place.Scan(program.Path, Image))));
        Assert.Equal(Math.Max(NiceOf("/proc/self/stat"), 10), int.Parse(Text(await place.Scan(program.Path, null)))); // asking for the version too
        Assert.DoesNotContain("nice", place.Line); // the trail shows what was started, and that is the scanner itself
    }

    [Fact]
    public void TheTimeForAScanHasBounds()
    {
        double Seconds(string? image, double limit) =>
            Runner.LimitOf(new ScanCall("", "", image, [], TimeSpan.FromSeconds(limit))).TotalSeconds;
        Assert.Equal([30, 30, 120, 600, 600], new double[] { -1, 1, 120, 600, 100_000 }.Select(s => Seconds(Image, s)));
        Assert.Equal([20, 20], new double[] { 1, 600 }.Select(s => Seconds(null, s))); // the version
    }

    [Fact]
    public async Task TheRealRunnerKeepsTheBounds()
    {
        using var place = new Place();
        using var program = Program("sleep 0.6");
        var r = await new Runner(place.Trail, new RecordStore(place.Data.Root), [Holes]).ScanAsync(
            Holes,
            new ScanCall(program.Path, place.List, Image, [], TimeSpan.FromMilliseconds(100)),
            Ct
        );
        Assert.Equal(RunOutcome.Ok, r.Outcome); // 30 seconds, and not a tenth of one
    }
}
