using System.Diagnostics;
using Checkup.Answers;
using Checkup.Judge;
using Checkup.Probes;
using Checkup.Records;
using Checkup.Tests.Support;

namespace Checkup.Tests;

/// <summary>
/// No command may end with an error of .NET because of a file or folder in the data folder. Nothing in here knows a name:
/// every file and every folder of a filled one is shut, one after the other, and every command runs.
/// </summary>
public sealed class ShutFolderTests : IDisposable
{
    private const string Port = MadeUpServer.Port;

    public enum Way
    {
        NotToRead,
        NotToWrite,
        NotAtAll,

        /// <summary>A folder whose names we can list, and nothing more.</summary>
        NotToEnter,

        /// <summary>A file where a folder should be, and the other way round. That stops root too.</summary>
        AnotherKind,
    }

    private readonly TempTree _server = CheckupTests.FullTree();

    /// <summary>Beside the tests, because settings below /tmp are not ours alone and count for nothing.</summary>
    private readonly TempTree _place = TempTree.OnlyOurs();

    private string Full => Path.Combine(_place.Root, "full");

    private string Data => Path.Combine(_place.Root, "data");

    public void Dispose()
    {
        if (Path.Exists(Data))
        {
            Remove(Data);
        }

        _place.Dispose();
        _server.Dispose();
    }

    private sealed record Left(int Code, string Out, string Errors);

    /// <param name="during">Runs when the last probe has looked, so after we said that we can write.</param>
    private async Task<Left> Senn(string data, int hour, string[] args, Action? during = null)
    {
        var (output, errors) = (new StringWriter(), new StringWriter());
        var probes = TestProbes.With(TestProbes.NoDial);
        var visit = args[0] is "checkup" or "weekly";
        var code = await Program.RunAsync(
            [
                .. args,
                "--data",
                data,
                .. visit ? (string[])["--root", _server.Root, "--docker-socket", TestProbes.NoSocket] : [],
            ],
            output,
            errors,
            (_, _) => CheckupTests.FullRunner(),
            new FixedClock(FixedClock.Now.AddHours(hour)),
            during is null ? probes : [.. probes.SkipLast(1), new Then(probes[^1], during)],
            TestContext.Current.CancellationToken,
            _ => FakeJudge.Always("normal")
        );
        return new Left(code, output.ToString(), errors.ToString());
    }

    private sealed class Then(IProbe probe, Action after) : IProbe
    {
        public string Id => probe.Id;
        public string Title => probe.Title;

        public async Task<Observation> RunAsync(ProbeEnv env, CancellationToken ct)
        {
            var seen = await probe.RunAsync(env, ct);
            after();
            return seen;
        }
    }

    /// <summary>A data folder with something in every place that we ever write to.</summary>
    private async Task Fill()
    {
        async Task Fine(int hour, params string[] args)
        {
            var left = await Senn(Full, hour, args);
            Assert.True(left.Code == 0, string.Join(' ', args) + ": " + left.Errors);
        }
        await Fine(0, "checkup");
        await Fine(1, "judge", "use", "http", "--url", "http://127.0.0.1:9/v1", "--model", "made-up");
        await Fine(1, "judge", "try");
        await Fine(1, "answer", Port, "wrong");
        await Fine(2, "answer", Port, "intended");
        await Fine(3, "weekly");
        await Fine(4, "plugin", "off", "hello");
        await File.WriteAllTextAsync(Path.Combine(Full, "plugin-try.jsonl"), "{}\n");
        await File.WriteAllTextAsync(Path.Combine(Full, "hello.json"), "{}\n");
        Directory.CreateDirectory(Path.Combine(Full, "tmp"), Closed);
        Assert.NotEmpty(Directory.EnumerateFiles(Path.Combine(Full, "answers/past")));
        Assert.NotEmpty(Directory.EnumerateFiles(Full, "judgement.json", SearchOption.AllDirectories));
    }

    private const UnixFileMode Closed = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private static readonly string[][] Commands =
    [
        ["checkup"],
        ["weekly"],
        ["answers"],
        ["answer", Port, "wrong", "--why", "no"],
        ["answer", Port, "clear"],
        ["judge", "show"],
        ["judge", "preview"],
        ["judge", "try"],
        ["judge", "off"],
        ["judge", "use", "http", "--url", "http://127.0.0.1:9/v2", "--model", "made-up"],
        ["plugins"],
        ["plugin", "show", "hello"],
        ["plugin", "on", "hello"],
        ["plugin", "off", "hello"],
        ["plugin", "try", "hello"],
    ];

    /// <summary>A copy that has the modes, as nobody else shares it.</summary>
    private static void Copy(string from, string to)
    {
        Directory.CreateDirectory(to, Closed);
        foreach (var file in Directory.EnumerateFiles(from))
        {
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
        }

        foreach (var folder in Directory.EnumerateDirectories(from))
        {
            Copy(folder, Path.Combine(to, Path.GetFileName(folder)));
        }
    }

    private static void Remove(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
            return;
        }

        Reopen(path);
        Directory.Delete(path, recursive: true);
    }

    private static void Reopen(string path)
    {
        if (File.Exists(path))
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            return;
        }

        File.SetUnixFileMode(path, Closed);
        foreach (var inside in Directory.EnumerateFileSystemEntries(path))
        {
            Reopen(inside);
        }
    }

    private static void Shut(string path, Way way)
    {
        var isFolder = Directory.Exists(path);
        if (way == Way.AnotherKind)
        {
            Remove(path);
            if (isFolder)
            {
                File.WriteAllText(path, "");
            }
            else
            {
                Directory.CreateDirectory(Path.Combine(path, "in the way"));
            }

            return;
        }

        var enter = isFolder ? UnixFileMode.UserExecute : UnixFileMode.None;
        File.SetUnixFileMode(
            path,
            way switch
            {
                Way.NotToRead => UnixFileMode.UserWrite | enter,
                Way.NotToWrite => UnixFileMode.UserRead | enter,
                Way.NotToEnter => UnixFileMode.UserRead | UnixFileMode.UserWrite,
                _ => UnixFileMode.None,
            }
        );
    }

    /// <summary>The findings as they stand, and what was answered. Not when: that is another time for each command.</summary>
    private static string State(string data)
    {
        var store = new RecordStore(data);
        return string.Join(
            "\n",
            store
                .Load()
                .Values.OrderBy(r => r.FindingInfo.Uid, StringComparer.Ordinal)
                .Select(r => $"{r.FindingInfo.Uid} {r.StatusId} {r.SeverityId} {r.Unmapped.Ours.Answer?.Holds}")
                .Concat(
                    store
                        .LoadReplies()
                        .Values.OrderBy(r => r.Uid, StringComparer.Ordinal)
                        .Select(r => $"{r.Uid} {r.Value}")
                )
        );
    }

    /// <summary>What no command thought of ends in a sentence too. A clock that fails is something that none of them expects.</summary>
    [Fact]
    public async Task WhatNobodyThoughtOfEndsInASentence()
    {
        Directory.CreateDirectory(Data, Closed);
        Assert.Equal(
            (1, "We stopped, because a file or folder could not be read or written.\n"),
            await WithoutAClock()
        );

        // Where something in the data folder is in the way, it is named.
        var inTheWay = Path.Combine(Data, "visits/20300101T000000Z-made-up/findings.json");
        Directory.CreateDirectory(inTheWay, Closed);
        Assert.Equal(
            (
                1,
                $"We stopped, because a file or folder could not be read or written. {inTheWay} should be a file, and it is not. The data folder and everything in it has to belong to the account that runs Senn, and that account has to be able to read and write it.\n"
            ),
            await WithoutAClock()
        );
    }

    private async Task<(int Code, string Errors)> WithoutAClock()
    {
        var errors = new StringWriter();
        var code = await Program.RunAsync(
            ["checkup", "--data", Data, "--root", _server.Root, "--docker-socket", TestProbes.NoSocket],
            new StringWriter(),
            errors,
            (_, _) => CheckupTests.FullRunner(),
            new NoClock(),
            TestProbes.With(TestProbes.NoDial),
            TestContext.Current.CancellationToken
        );
        return (code, errors.ToString());
    }

    /// <summary>
    /// A folder in there that is another account's and closed, as after a visit with sudo. It has the mode that we want, so only
    /// trying shows that we cannot use it, and that has to be before we make anything beside it.
    /// </summary>
    [Fact]
    public async Task AFolderOfAnotherAccountIsTriedBeforeWeMakeAnything()
    {
        World.OnlyAsRoot();
        Assert.SkipUnless(World.AsBob("true") == 0, "there is no setpriv here");
        Assert.SkipUnless(
            World.AsBob($"test -r '{typeof(Program).Assembly.Location}'") == 0,
            "another account may not start this Senn"
        );
        using var open = TempTree.Open();
        File.SetUnixFileMode(open.Root, (UnixFileMode)0b111_101_101);
        var data = Directory.CreateDirectory(Path.Combine(open.Root, "data"), Closed).FullName;
        var roots = Directory.CreateDirectory(Path.Combine(data, "records"), Closed).FullName;
        World.Gives(data, World.Bob);
        File.SetUnixFileMode(Fence.Run, (UnixFileMode)0b111_101_101); // its Senn has to read how it is started
        using var senn = OpinionTests.Senn(
            $"exec setpriv --reuid={World.Bob} --regid={World.Bob} --clear-groups \"$@\" 2>&1",
            "checkup",
            "--root",
            open.Root,
            "--data",
            data
        );
        var said = await senn.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        await senn.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, senn.ExitCode);
        Assert.StartsWith($"We cannot use the data folder {data}, ", said);
        Assert.Contains($"{roots}. It belongs to root, and we run as ", said);
        Assert.Equal([roots], Directory.EnumerateFileSystemEntries(data));
    }

    /// <summary>What we find out by trying is gone afterwards. OnUnlessOffTests has the full disk.</summary>
    [Fact]
    public void AFolderThatWeCanUseIsNotCalledShut()
    {
        Directory.CreateDirectory(Data, Closed);
        Assert.Null(Checkup.Records.Shut.Say(Data));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Data));
    }

    /// <summary>Everybody may write into /dev/shm, and it is root's. So we can use it, and cannot close it.</summary>
    [Fact]
    public async Task AFolderOfSomebodyElseThatIsOpenToAllIsCalledOne()
    {
        TempTree.NotAsRoot();
        const string open = "/dev/shm";
        Assert.SkipUnless(
            FileStat.Behind(open) is { Uid: 0 } && !Directory.EnumerateFileSystemEntries(open).Any(),
            "there is no empty /dev/shm of root's here"
        );
        var left = await Senn(open, 0, ["checkup"]);
        Assert.Equal((1, ""), (left.Code, left.Out));
        Assert.Contains(
            $"{open} is open to other accounts, and we cannot close it. It belongs to root, and we run as ",
            left.Errors
        );
        Assert.Empty(Directory.EnumerateFileSystemEntries(open));
    }

    /// <summary>
    /// What we made before we stopped would be a folder that nobody asked for. A file in the place of a folder we see
    /// before we make any. That a folder is a link, and leads somewhere else, only when we want to use it.
    /// </summary>
    [Theory]
    [InlineData("visits", false)]
    [InlineData("records", false)]
    [InlineData("answers", false)]
    [InlineData("visits", true)]
    [InlineData("records", true)]
    [InlineData("answers", true)]
    public async Task NoEmptyFolderStaysBehind(string name, bool isLink)
    {
        Directory.CreateDirectory(Data, Closed);
        var there = Path.Combine(Data, name);
        if (isLink)
        {
            var elsewhere = Directory.CreateDirectory(Path.Combine(_place.Root, "elsewhere"), Closed).FullName;
            Directory.CreateSymbolicLink(there, elsewhere);
        }
        else
        {
            await File.WriteAllTextAsync(there, "", TestContext.Current.CancellationToken);
        }

        Assert.Equal(1, (await Senn(Data, 0, ["checkup"])).Code);
        Assert.Equal([there], Directory.EnumerateFileSystemEntries(Data));
    }

    private sealed class NoClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => throw new IOException("made up");
    }

    public static TheoryData<Way, bool> Ways
    {
        get
        {
            var all = new TheoryData<Way, bool>();
            foreach (var way in Enum.GetValues<Way>())
            {
                all.Add(way, false);
                all.Add(way, true);
            }

            return all;
        }
    }

    /// <param name="during">It is shut while a visit looks, and not before.</param>
    [Theory, MemberData(nameof(Ways))]
    public async Task NothingThatIsShutEndsACommandWithAnError(Way way, bool during)
    {
        if (way != Way.AnotherKind)
        {
            TempTree.NotAsRoot();
        }

        await Fill();
        var paths = Directory
            .EnumerateFileSystemEntries(Full, "*", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(Full, p))
            .Prepend("")
            .Order(StringComparer.Ordinal)
            .ToList();
        // The first records are like the others.
        paths = [.. paths.Except(paths.Where(p => p.StartsWith("records/") && !p.Contains(Port)).Skip(2))];
        var wrong = new List<string>();
        var refused = 0;
        if (way == Way.NotToEnter)
        {
            paths.RemoveAll(p => p != "" && File.Exists(Path.Combine(Full, p)));
        }

        foreach (var args in during ? Commands[..2] : Commands)
        {
            // What the command does where nothing is shut, and what the folder is without it.
            Copy(Full, Data);
            var whole = await Senn(Data, 5, args);
            await Senn(Data, 6, ["checkup"]);
            var after = State(Data);
            Remove(Data);
            Copy(Full, Data);
            await Senn(Data, 6, ["checkup"]);
            var without = State(Data);
            Remove(Data);
            foreach (var path in paths)
            {
                Copy(Full, Data);
                var shut = path == "" ? Data : Path.Combine(Data, path);
                void Now() => Shut(shut, way);
                var what = $"{string.Join(' ', args)}, {(path == "" ? "the folder" : path)}";
                try
                {
                    if (!during)
                    {
                        Now();
                    }

                    var left = await Senn(Data, 5, args, during ? Now : null);
                    if (left.Code == whole.Code)
                    {
                        continue;
                    }

                    refused++;
                    // Which path, whose it is, and what is always right.
                    if (
                        left.Code != 1
                        || !left.Errors.Contains(shut, StringComparison.Ordinal)
                        || !left.Errors.Contains(
                            "has to belong to the account that runs Senn",
                            StringComparison.Ordinal
                        )
                        || left.Errors.Contains("   at ", StringComparison.Ordinal)
                        || left.Errors.Contains("Exception", StringComparison.Ordinal)
                    )
                    {
                        wrong.Add($"{what}: {left.Code} {left.Errors}");
                    }

                    // A folder we cannot use is said before we look at the server. When it is too late for that, there is still a note.
                    var isFolder = Directory.Exists(path == "" ? Full : Path.Combine(Full, path));
                    var hasNote = left.Out.StartsWith("# ", StringComparison.Ordinal);
                    if (args[0] is "checkup" or "weekly" && hasNote != (during || !isFolder || path == "weekly"))
                    {
                        wrong.Add($"{what}: a note is {(hasNote ? "" : "not ")}there");
                    }

                    if (way == Way.NotToEnter && !left.Errors.Contains($"We cannot read {shut}."))
                    {
                        wrong.Add($"{what}: {left.Errors}");
                    }

                    if (way == Way.AnotherKind)
                    {
                        if (!left.Errors.Contains($"should be a {(isFolder ? "folder" : "file")}, and it is not"))
                        {
                            wrong.Add($"{what}: {left.Errors}");
                        }

                        continue; // what was there is lost
                    }

                    // As if the command had run, or as if it had not.
                    Reopen(Data);
                    var next = await Senn(Data, 6, ["checkup"]);
                    var state = State(Data);
                    if (next.Code != 0 || state != after && state != without)
                    {
                        wrong.Add($"{what}: the next visit, {next.Code} {next.Errors}\n{state}\n-- not\n{after}");
                    }
                }
                catch (Exception e)
                {
                    wrong.Add(
                        $"{what}: {e.GetType().Name} {e.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains("Checkup."))}"
                    );
                }
                finally
                {
                    Remove(Data);
                }
            }
        }

        Assert.True(wrong.Count == 0, $"{wrong.Count}\n{string.Join("\n", wrong)}");
        TestContext.Current.TestOutputHelper?.WriteLine($"{paths.Count} paths, refused {refused}");
    }
}
