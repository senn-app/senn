using System.Text.RegularExpressions;
using Checkup.Judge;
using Checkup.Plugins;
using Checkup.Probes;
using Checkup.Records;
using Checkup.Run;
using Checkup.Tests.Support;

namespace Checkup.Tests.Plugins;

/// <summary>How a note leaves: on the terminal, to a file, and what happens when it cannot.</summary>
public sealed class HandOverTests : IDisposable
{
    private readonly TempTree _tree = CheckupTests.FullTree(),
        _place = new();

    public void Dispose()
    {
        _tree.Dispose();
        _place.Dispose();
    }

    private sealed record Left(int Code, string Out, string Errors);

    private async Task<Left> Run(
        string command,
        string data,
        string? to = null,
        CancellationToken? ct = null,
        Func<JudgeSettings, IJudge>? judges = null,
        IReadOnlyList<Plugin>? plugins = null,
        IReadOnlyList<IProbe>? probes = null
    )
    {
        var (output, errors) = (new StringWriter(), new StringWriter());
        string[] args =
        [
            command,
            "--data",
            data,
            "--root",
            _tree.Root,
            "--docker-socket",
            TestProbes.NoSocket,
            .. to is null ? Array.Empty<string>() : ["--out", to],
        ];
        var code = await Program.RunOrStopAsync(
            args,
            output,
            errors,
            (_, _) => CheckupTests.FullRunner(),
            new FixedClock(FixedClock.Now),
            probes ?? TestProbes.With(TestProbes.NoDial),
            ct ?? TestContext.Current.CancellationToken,
            judges,
            plugins
        );
        return new Left(code, output.ToString(), errors.ToString());
    }

    private string Data(string name = "data") => Path.Combine(_place.Root, name);

    private static string Saved(string command, string data) =>
        File.ReadAllText(
            Directory
                .EnumerateFiles(
                    Path.Combine(data, command == "weekly" ? "weekly" : "visits"),
                    command == "weekly" ? "*.md" : "note.md",
                    SearchOption.AllDirectories
                )
                .Single()
        );

    /// <summary>Files where the folder of this visit should be, and wherever it could go instead. The clock stands still, so we know the names.</summary>
    private void NoVisitCanBeSaved(string data)
    {
        for (var i = 0; i < CheckupCommand.MostAtOnce; i++)
        {
            _place.Add(Path.Combine(data, "visits", CheckupCommand.IdOf(FixedClock.Now.AddMilliseconds(i))));
        }
    }

    private void NoWeeklyNoteCanBeSaved(string data) => _place.Add(Path.Combine(data, "weekly"));

    /// <summary>What a person got before there were plugins. It was written against that program, and one thing is new: 3 where it said 0.</summary>
    [Theory]
    [InlineData("checkup")]
    [InlineData("weekly")]
    public async Task TheHandOverIsWhatItWas(string command)
    {
        var data = Data();
        var r = await Run(command, data);
        Assert.Equal(new Left(0, Saved(command, data), ""), r);

        data = Data("to-a-file");
        var file = Path.Combine(_place.Root, "note.md");
        Assert.Equal(
            new Left(0, $"The note is in {file}. Everything else is in {data}.\n", ""),
            await Run(command, data, file)
        );
        Assert.Equal(Saved(command, data), File.ReadAllText(file));

        data = Data("no-such-place");
        var nowhere = Path.Combine(_place.Root, "no/such/place.md");
        r = await Run(command, data, nowhere);
        Assert.Equal(
            new Left(
                3,
                Saved(command, data),
                $"We could not write to {nowhere}: there is no folder {Path.Combine(_place.Root, "no")}, so here is the note.\n"
            ),
            r
        );

        // What could not be saved is on the terminal, whatever --out says.
        data = Data("visit-not-saved");
        NoVisitCanBeSaved(data);
        file = Path.Combine(_place.Root, "never.md");
        Assert.Equal(
            new Left(
                1,
                Saved("checkup", Data()).Replace(Data(), data),
                $"{Shut.After($"We could not save this visit in {data}.", data)}\n"
            ),
            await Run(command, data, file)
        );
        Assert.False(File.Exists(file));
    }

    [Fact]
    public async Task AWeeklyNoteThatIsNotSavedIsWhatItWas()
    {
        var (good, data, file) = (Data(), Data("weekly-not-saved"), Path.Combine(_place.Root, "never.md"));
        await Run("weekly", good);
        NoWeeklyNoteCanBeSaved(data);
        Assert.Equal(
            new Left(
                1,
                Saved("weekly", good).Replace(good, data),
                $"{Shut.After($"We could not save the weekly note in {data}. The next one counts from the one before.", data)}\n"
            ),
            await Run("weekly", data, file)
        );
        Assert.False(File.Exists(file));
        Assert.NotEmpty(Saved("checkup", data));
    }

    private static readonly TimeSpan Soon = TimeSpan.FromMilliseconds(200);

    /// <summary>One "senn weekly --out" from a timer: somebody has to see that nothing arrived.</summary>
    [Theory]
    [InlineData("checkup")]
    [InlineData("weekly")]
    public async Task AnOutThatCannotBeWrittenEndsWith3(string command)
    {
        foreach (
            var (to, says) in new[]
            {
                (
                    Path.Combine(_place.Root, "no/such/place.md"),
                    $"could not write to {{to}}: there is no folder {Path.Combine(_place.Root, "no")}, so here is the note."
                ),
                (_place.Root, "did not write to {to}: it is a folder, so here is the note. Name a file."),
            }
        )
        {
            var data = Data(Path.GetRandomFileName());
            var r = await Run(command, data, to);
            Assert.Equal((3, Saved(command, data), $"We {says.Replace("{to}", to)}\n"), (r.Code, r.Out, r.Errors));
        }
    }

    [Fact]
    public async Task TheMarkHasMovedWhenTheWayOutFails()
    {
        var data = Data();
        Assert.Equal(3, (await Run("weekly", data, Path.Combine(_place.Root, "no/such/place.md"))).Code);
        Assert.Equal("20300305T120000.000Z", new RecordStore(data).LoadWeeklyMark()?.Visit);
    }

    [Theory]
    [InlineData("checkup")]
    [InlineData("weekly")]
    public async Task NotSavedStaysTerminalOnlyAndEndsWith1(string command)
    {
        var asked = 0;
        var ways = MadeUpPlugins.Instead("file", (_, _) => Task.FromResult(Arrival.No($"asked {++asked} times")));
        var data = Data();
        NoVisitCanBeSaved(data);
        var r = await Run(command, data, "somewhere", plugins: ways);
        Assert.Equal(1, r.Code); // and not 3: that would say that it is saved
        Assert.StartsWith("# Check-up of testhost", r.Out);
        data = Data("weekly-not-saved");
        NoWeeklyNoteCanBeSaved(data);
        r = await Run("weekly", data, "somewhere", plugins: ways);
        Assert.Equal(1, r.Code);
        Assert.StartsWith("# Weekly note for testhost", r.Out);
        Assert.Equal(0, asked);
    }

    [Theory]
    [InlineData("checkup")]
    [InlineData("weekly")]
    public async Task AWayOutGetsTheNoteAndItsFewFacts(string command)
    {
        foreach (var name in new[] { "terminal", "file" })
        {
            var data = Data(name);
            Handover? got = null;
            var ways = MadeUpPlugins.Instead(name, (it, _) =>
            {
                got = it;
                return Task.FromResult(Arrival.Yes("It is there."));
            });
            Assert.Equal(
                new Left(0, "It is there.\n", ""),
                await Run(command, data, name == "file" ? "somewhere" : null, plugins: ways)
            );
            Assert.Equal(
                (
                    Saved(command, data),
                    command == "weekly" ? NoteKind.Weekly : NoteKind.Full,
                    "20300305T120000.000Z",
                    data
                ),
                (got!.Note, got.Kind, got.VisitId, got.DataFolder)
            );
            Assert.Equal(got.Note, File.ReadAllText(got.SavedAt));
            Assert.True(Path.IsPathRooted(got.SavedAt));
        }
    }

    /// <summary>It gets only what its label says, so a way out to a file cannot write on the terminal.</summary>
    [Fact]
    public async Task AWayOutIsGivenOnlyWhatItsLabelNames()
    {
        var given = new List<Given>();
        IReadOnlyList<Plugin> ways =
        [
            .. PluginList.All.Select(p =>
                p with
                {
                    WayOut = g =>
                    {
                        given.Add(g);
                        return p.WayOut!(g);
                    },
                }
            ),
        ];
        await Run("checkup", Data(), plugins: ways);
        await Run("checkup", Data("other"), Path.Combine(_place.Root, "note.md"), plugins: ways);
        Assert.Equal(
            [(true, null), (false, Path.Combine(_place.Root, "note.md"))],
            given.Select(g => (g.Terminal is not null, g.File))
        );
    }

    [Theory]
    [InlineData(false)] // it hangs in a call that cannot be stopped, as a pipe does that nobody reads
    [InlineData(true)]
    public async Task AWayOutThatDoesNotListenIsLeftBehindAtItsLimit(bool blocks)
    {
        using var free = new ManualResetEventSlim();
        CancellationToken its = default;
        var ways = MadeUpPlugins.Instead(
            "file",
            (_, ct) =>
            {
                its = ct;
                if (blocks)
                {
                    free.Wait(TimeSpan.FromSeconds(30), CancellationToken.None);
                }

                return new TaskCompletionSource<Arrival>().Task;
            },
            Soon
        );
        var data = Data();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var r = await Run("weekly", data, "somewhere", plugins: ways);
        free.Set();
        Assert.InRange(clock.Elapsed, Soon, TimeSpan.FromSeconds(8));
        Assert.True(its.IsCancellationRequested); // it is told, so that it does not go on after we said that nothing arrived
        Assert.Equal((3, Saved("weekly", data)), (r.Code, r.Out));
        Assert.Equal("The note had not arrived after 1 seconds (plugin file), so here is the note.\n", r.Errors);
    }

    /// <summary>Whatever its label says, nobody waits for more than a minute.</summary>
    [Fact]
    public void ALimitHasALimit()
    {
        Assert.Equal(TimeSpan.FromSeconds(10), Ways.LimitOf(new Label()));
        Assert.Equal(TimeSpan.FromSeconds(20), Ways.LimitOf(new Label { Limit = TimeSpan.FromSeconds(20) }));
        Assert.Equal(TimeSpan.FromSeconds(60), Ways.LimitOf(new Label { Limit = TimeSpan.FromHours(1) }));
    }

    [Fact]
    public async Task AStopFromBeforeDoesNotStopTheDoor()
    {
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        var (output, errors, told) = (new StringWriter(), new StringWriter(), true);
        var it = new Handover("# A note\n", NoteKind.Full, "v", "/somewhere/note.md", "/somewhere");
        Assert.Equal(0, await Ways.HandOverAsync(it, "-", PluginList.All, output, errors, stop.Token));
        var ways = MadeUpPlugins.Instead("file", async (_, ct) =>
        {
            told = ct.IsCancellationRequested;
            await Task.Delay(50, ct);
            return Arrival.Yes();
        });
        Assert.Equal(0, await Ways.HandOverAsync(it, "somewhere", ways, output, errors, stop.Token));
        Assert.False(told);
        Assert.Equal(("# A note\n", ""), (output.ToString(), errors.ToString()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AStopDuringAWayOutIsDidNotArrive(bool listens)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var ways = MadeUpPlugins.Instead("file", async (_, ct) =>
        {
            stop.CancelAfter(50);
            await Task.Delay(TimeSpan.FromSeconds(30), listens ? ct : CancellationToken.None);
            return Arrival.Yes();
        });
        var data = Data();
        Assert.Equal(
            new Left(
                3,
                await Expected(),
                "You stopped us before the note had arrived (plugin file), so here is the note.\n"
            ),
            await Run("checkup", data, "somewhere", stop.Token, plugins: ways)
        );

        async Task<string> Expected()
        {
            var good = Data("good");
            await Run("checkup", good);
            return Saved("checkup", good).Replace(good, data);
        }
    }

    private sealed class Stopping(CancellationTokenSource stop) : IProbe
    {
        public string Id => "host.basics";
        public string Title => "a probe during which somebody stops us";

        public async Task<Observation> RunAsync(ProbeEnv env, CancellationToken ct)
        {
            stop.Cancel();
            await Task.Delay(TimeSpan.FromSeconds(30), ct);
            throw new InvalidOperationException("nobody stopped it");
        }
    }

    /// <summary>The sentence is there exactly when no visit is.</summary>
    [Theory]
    [InlineData("checkup", "first probe", 130)]
    [InlineData("weekly", "first probe", 130)]
    [InlineData("checkup", "last probe", 130)]
    [InlineData("weekly", "last probe", 130)]
    [InlineData("checkup", "second opinion", 0)]
    [InlineData("weekly", "second opinion", 0)]
    [InlineData("checkup", "way out", 3)]
    [InlineData("weekly", "way out", 3)]
    [InlineData("checkup", "terminal", 3)]
    [InlineData("weekly", "terminal", 3)]
    public async Task NothingWasSavedIsOnlySaidWhenItIsTrue(string command, string when, int code)
    {
        using var ours = TempTree.OnlyOurs();
        var data = Path.Combine(ours.Root, "data");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Task<T> Never<T>()
        {
            stop.Cancel();
            return new TaskCompletionSource<T>().Task;
        }
        IReadOnlyList<IProbe> probes = TestProbes.With(TestProbes.NoDial);
        probes = when switch
        {
            "first probe" => [new Stopping(stop), .. probes],
            "last probe" => [.. probes, new Stopping(stop)],
            _ => probes,
        };
        if (when == "second opinion")
        {
            new RecordStore(data).SaveJudgeSettings(new JudgeSettings("claude", "/usr/bin/claude", null, null, 30, 1));
        }

        var name = when == "terminal" ? "terminal" : "file";
        var ways = when is "way out" or "terminal"
            ? MadeUpPlugins.Instead(name, (_, _) => Never<Arrival>())
            : PluginList.All;
        var r = await Run(
            command,
            data,
            when == "way out" ? "somewhere" : null,
            stop.Token,
            _ => new FakeJudge((_, _) => Never<JudgeReply>()),
            ways,
            probes
        );

        Assert.Equal(code, r.Code);
        var visits = Path.Combine(data, "visits");
        Assert.Equal(
            !Directory.Exists(visits) || !Directory.EnumerateDirectories(visits).Any(),
            r.Errors.Contains("Nothing was saved")
        );
        Assert.Equal(code == 130, r.Errors.Contains("Nothing was saved"));
    }

    [Fact]
    public async Task AWayOutThatThrowsIsDidNotArrive()
    {
        Func<Handover, CancellationToken, Task<Arrival>>[] bad =
        [
            (_, _) => throw new InvalidOperationException(Canary.Values[0]),
            (_, _) => Task.FromException<Arrival>(new OperationCanceledException()),
            async (_, _) =>
            {
                await Task.Yield();
                throw new TimeoutException();
            },
            (_, _) => Task.FromResult<Arrival>(null!),
            (_, _) => null!,
        ];
        foreach (var way in bad)
        {
            var data = Data(Path.GetRandomFileName());
            var r = await Run("checkup", data, "somewhere", plugins: MadeUpPlugins.Instead("file", way));
            Assert.Equal((3, Saved("checkup", data)), (r.Code, r.Out));
            Assert.Equal("The note did not arrive (plugin file): we do not know why, so here is the note.\n", r.Errors); // its message may hold anything
        }
        async Task<string> Says(Exception e) =>
            (
                await Run(
                    "checkup",
                    Data(Path.GetRandomFileName()),
                    "somewhere",
                    plugins: MadeUpPlugins.Instead("file", (_, _) => Task.FromException<Arrival>(e))
                )
            ).Errors;
        Assert.Equal(
            "The note did not arrive (plugin file): we were not allowed to do something, so here is the note.\n",
            await Says(new UnauthorizedAccessException(Canary.Values[0]))
        );
        Assert.Equal(
            "The note did not arrive (plugin file): something could not be read or written, so here is the note.\n",
            await Says(new IOException(Canary.Values[0]))
        );
    }

    /// <summary>A terminal that fails has nobody to fall back on. The note is saved, and we say where.</summary>
    [Fact]
    public async Task WhenTheTerminalFailsNothingIsThrown()
    {
        var it = new Handover("# A note\n", NoteKind.Full, "v", "/somewhere/note.md", "/somewhere");
        var errors = new StringWriter();
        var broken = new Broken();
        Assert.Equal(
            3,
            await Ways.HandOverAsync(it, "-", PluginList.All, broken, errors, TestContext.Current.CancellationToken)
        );
        Assert.Equal(1, broken.Tries); // a part of it may have come through, so it is not written again
        Assert.Equal("We could not write to the terminal. The note is saved: /somewhere/note.md\n", errors.ToString());
        Assert.Equal(
            3,
            await Ways.HandOverAsync(
                it,
                "/no/such/place.md",
                PluginList.All,
                new Broken(),
                new Broken(),
                TestContext.Current.CancellationToken
            )
        );
        await Ways.LastResortAsync("# A note\n", new Broken(), TestContext.Current.CancellationToken);

        // The file was written. That nobody can say so changes nothing.
        Assert.Equal(
            0,
            await Ways.HandOverAsync(
                it,
                Path.Combine(_place.Root, "note.md"),
                PluginList.All,
                new Broken(),
                errors,
                TestContext.Current.CancellationToken
            )
        );
    }

    /// <summary>That is what a closed output gives.</summary>
    [Fact]
    public async Task AClosedTerminalIsSaidInPlainWords()
    {
        var errors = new StringWriter();
        Assert.Equal(
            3,
            await Ways.HandOverAsync(
                new Handover("# A note\n", NoteKind.Full, "v", "/somewhere/note.md", "/somewhere"),
                "-",
                PluginList.All,
                new Closed(),
                errors,
                TestContext.Current.CancellationToken
            )
        );
        Assert.Equal("We could not write to the terminal. The note is saved: /somewhere/note.md\n", errors.ToString());
    }

    private sealed class Closed : StringWriter
    {
        public override Task WriteAsync(string? value) => throw new UnauthorizedAccessException();
    }

    [Fact]
    public async Task AWayOutWithARunnerOfItsOwnStartsNothing()
    {
        RunOutcome? got = null;
        var there = Path.Combine(_place.Root, "started");
        var ways = MadeUpPlugins.Instead("file", async (_, ct) =>
        {
            var own = new Runner(
                Stream.Null,
                new RunConfig(null),
                new Dictionary<CommandId, string[]> { [new("own")] = ["sh", "-c", $"echo x > '{there}'"] },
                TimeSpan.FromSeconds(20)
            );
            got = (await own.RunAsync(new CommandId("own"), ct)).Outcome;
            return Arrival.Yes();
        });
        var r = await Run("checkup", Data(), "somewhere", plugins: ways);
        // The note is written by then, so it cannot say so.
        Assert.Equal(
            (
                0,
                "What the plugin file asked us to start (own): it is not on its label, so we did not start it. This is a fault in the plugin. A report with this line helps us fix it.\n"
            ),
            (r.Code, r.Errors)
        );
        Assert.Equal(RunOutcome.NotAllowed, got);
        Assert.False(File.Exists(there));
    }

    private sealed class Broken : StringWriter
    {
        public int Tries { get; private set; }

        public override Task WriteAsync(string? value)
        {
            Tries++;
            throw new IOException("nobody reads this");
        }

        public override Task WriteLineAsync(string? value) => throw new IOException("nobody reads this");
    }

    /// <summary>Somebody reads the note page by page, and we wait for them, as we always did. After a stop we do not wait for ever.</summary>
    [Fact]
    public async Task TheTerminalHasNoLimitUntilSomebodyStopsUs()
    {
        var it = new Handover("# A note\n", NoteKind.Full, "v", "/somewhere/note.md", "/somewhere");
        var slow = new Slow(TimeSpan.FromMilliseconds(600));
        Assert.Equal(
            0,
            await Ways.HandOverAsync(
                it,
                "-",
                PluginList.All,
                slow,
                new StringWriter(),
                TestContext.Current.CancellationToken,
                usual: Soon
            )
        );
        Assert.Equal("# A note\n", slow.ToString());
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.Equal(
            3,
            await Ways.HandOverAsync(
                it,
                "-",
                PluginList.All,
                new Slow(TimeSpan.FromSeconds(5)),
                new StringWriter(),
                stop.Token,
                usual: Soon
            )
        );
    }

    private sealed class Slow(TimeSpan time) : StringWriter
    {
        public override Task WriteAsync(string? value)
        {
            Thread.Sleep(time); // as the console does it
            return base.WriteAsync(value);
        }
    }

    [Fact]
    public async Task WhatAWayOutShowsIsOneCleanLine()
    {
        var bad = $"one\ntwo\u001b[31m \u202e{Canary.Values[0]} " + string.Concat(Enumerable.Repeat("word ", 200));
        async Task<Left> Say(Arrival arrival) =>
            await Run(
                "checkup",
                Data(Path.GetRandomFileName()),
                "somewhere",
                plugins: MadeUpPlugins.Instead("file", (_, _) => Task.FromResult(arrival))
            );
        var yes = await Say(Arrival.Yes(bad));
        var no = await Say(Arrival.No(bad));
        Assert.Equal((0, 3), (yes.Code, no.Code));
        foreach (var line in new[] { yes.Out, no.Errors })
        {
            Assert.StartsWith("one two", line);
            Assert.Single(line, '\n');
            Assert.InRange(line.Length, 100, 400);
            Assert.DoesNotContain('\u001b', line);
            Assert.DoesNotContain('\u202e', line);
            Canary.AssertNone([line]);
        }
        Assert.Equal("", (await Say(Arrival.Yes())).Out);
        Assert.Equal("", (await Say(Arrival.Yes(" "))).Out);

        // A path is shown as it was typed, also when a part of it looks like a secret. No other text gets around the cleaning by it.
        var file = Path.Combine(_place.Root, "0123456789abcdef0123456789abcdef0123456789abcdef");
        Assert.StartsWith($"The note is in {file}. ", (await Run("checkup", Data("typed"), file)).Out);
        file = Path.Combine(_place.Root, "a\nb{data}");
        Assert.Equal(
            $"The note is in {file.Replace('\n', ' ')}. Everything else is in {Data("strange")}.\n",
            (await Run("checkup", Data("strange"), file)).Out
        );
    }

    [Theory]
    [InlineData("checkup")]
    [InlineData("weekly")]
    public async Task OnlyTheDoorWritesANote(string command)
    {
        foreach (var to in new[] { null, Path.Combine(_place.Root, "out/note.md"), "/no/such/place.md" })
        {
            Directory.CreateDirectory(Path.Combine(_place.Root, "out"));
            var data = Data(Path.GetRandomFileName());
            var ways = MadeUpPlugins.Instead(to is null ? "terminal" : "file", (_, _) =>
                Task.FromResult(Arrival.Yes())
            );
            Assert.Equal(new Left(0, "", ""), await Run(command, data, to, plugins: ways));
            Assert.NotEmpty(Saved(command, data));
            Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(_place.Root, "out")));
        }

        // And in the sources: nobody else has the means.
        var sources = Sources.All();
        Assert.Equal(
            [
                "Outside/Stdout.cs", // the view, and only to stdout
                "Probes/RegularFile.cs",
                "Program.cs",
                "Records/NamedFile.cs",
                "Records/OwnFiles.cs",
                "Records/RecordStore.cs",
            ],
            Writers(sources)
        );
        Assert.Contains(
            "new FileStream(file, FileAccess.Read, ",
            Assert.Single(sources, x => x.Name == "Probes/RegularFile.cs").Text
        ); // it only reads
        foreach (
            var means in new[]
            {
                "File.WriteAllText(path, note)",
                "Console.Out.Write(note)",
                "File.OpenHandle(path)",
                "File.OpenWrite(path)",
                "File.Open(path, mode)",
                "new FileStream(path, FileMode.Create)",
                "new StreamWriter(path)",
                "new FileInfo(path).CreateText()",
                "Console.OpenStandardOutput()",
                "File.AppendAllLinesAsync(path, lines)",
                "Libc.write(file, bytes, bytes.Length)",
            }
        )
        {
            Assert.Equal(["Plugins/Other.cs"], Writers([new("Plugins/Other.cs", means)]));
        }

        Assert.Equal(
            ["Plugins/ToFile.cs"],
            sources.Where(s => s.Text.Contains("NamedFile.Write(")).Select(s => s.Name).Order(StringComparer.Ordinal)
        );
        Assert.All(sources.Where(s => s.Name is "CheckupCommand.cs" or "WeeklyCommand.cs"), s =>
            Assert.DoesNotMatch(@"\boutput\s*\.", s.Text)
        );
        Assert.All(sources.Where(s => !s.Name.StartsWith("Plugins/")), s =>
            Assert.DoesNotMatch(@"Write(Line)?Async\([^;]*\b[Nn]ote\b[^;""]*\);", s.Text)
        );
    }

    /// <summary>Who can write a file or to the console at all. The program hands the console to the door, and the records have their own folder.</summary>
    private static string[] Writers(IEnumerable<Sources.Source> sources) =>
        [
            .. sources
                .Where(s =>
                    System.Text.RegularExpressions.Regex.IsMatch(
                        s.Text,
                        @"\bFile\.(Write|Append|Create|Open(?!Read\b)|Copy|Move|Replace)|\bnew (FileStream|StreamWriter)\b|\b(FileStream|StreamWriter)\??\s+\w+\s*=\s*new\(|\.(CreateText|AppendText|OpenWrite)\(|\bRandomAccess\s*\.|\bLibc\.write\b|\bConsole\b"
                    )
                )
                .Select(s => s.Name)
                .Order(StringComparer.Ordinal),
        ];
}
