using System.Text.Json;
using System.Text.RegularExpressions;
using Checkup.Plugins;
using Checkup.Probes;
using Checkup.Records;
using Checkup.Run;
using Checkup.Tests.Support;

namespace Checkup.Tests.Plugins;

/// <summary>What Senn does when a plugin asks or says more than its label.</summary>
public sealed class HeldTests : IDisposable
{
    private const string Fault = "This is a fault in the plugin. A report with this line helps us fix it.";
    private readonly TempTree _tree = CheckupTests.FullTree(),
        _ours = TempTree.OnlyOurs();
    private string Data => Path.Combine(_ours.Root, "data");

    public void Dispose()
    {
        _tree.Dispose();
        _ours.Dispose();
    }

    /// <summary>Stands in the place of the probe of the made-up look.</summary>
    private sealed class Its(Func<ProbeEnv, CancellationToken, Task<Observation?>> run) : IProbe
    {
        public Its(Func<Observation?> says)
            : this((_, _) => Task.FromResult(says())) { }

        public string Id => MadeUpPlugins.Probe;
        public string Title => "made-up";

        public Task<Observation> RunAsync(ProbeEnv env, CancellationToken ct) => run(env, ct)!;
    }

    private static Observation Fine => Build.Updates()[0];

    private async Task<(string Note, Observation Seen)> Visit(
        IProbe probe,
        Func<Stream, RunConfig, IRunner>? runners = null,
        string command = "checkup",
        int hours = 0
    )
    {
        new RecordStore(Data).SavePluginSettings(
            PluginSettings.None.With(
                MadeUpPlugins.Name,
                new(["deep"], new Dictionary<string, string> { ["program"] = "/a", ["lists"] = "/b" })
            )
        );
        var output = new StringWriter();
        Assert.Equal(
            0,
            await Program.RunAsync(
                [command, "--data", Data, "--root", _tree.Root, "--docker-socket", TestProbes.NoSocket],
                output,
                output,
                runners ?? ((_, _) => CheckupTests.FullRunner()),
                new FixedClock(FixedClock.Now.AddHours(hours)),
                [probe],
                TestContext.Current.CancellationToken,
                plugins: MadeUpPlugins.WithLook
            )
        );
        var store = new RecordStore(Data);
        return (output.ToString(), store.ReadObservations(store.LastVisit()!).Single());
    }

    /// <summary>The real runner, with rows that leave a file behind when they were started.</summary>
    private Func<Stream, RunConfig, IRunner> Runners =>
        (trail, config) =>
            new Runner(
                trail,
                config,
                new[] { "pro.updates", "df.all" }.ToDictionary(
                    id => new CommandId(id),
                    id => new[] { "sh", "-c", $"echo x > '{_ours.Root}/{id}'; echo started" }
                ),
                TimeSpan.FromSeconds(20)
            );

    private Its Asking(params string[] rows) =>
        new(
            async (env, ct) =>
            {
                foreach (var row in rows)
                {
                    var r = await env.Runner.RunAsync(new CommandId(row), ct);
                    Assert.Equal(row == "pro.updates" ? RunOutcome.Ok : RunOutcome.NotAllowed, r.Outcome);
                }
                return Fine;
            }
        );

    private string Trail() =>
        File.ReadAllText(Path.Combine(Data, "visits", new RecordStore(Data).LastVisit()!, "trail.jsonl"));

    [Fact]
    public async Task AStartOnTheLabelRuns()
    {
        var (note, seen) = await Visit(Asking("pro.updates"), Runners);
        Assert.True(File.Exists(Path.Combine(_ours.Root, "pro.updates")));
        Assert.Contains("\"pro.updates\"", Trail());
        Assert.Empty(seen.Gaps);
        Assert.DoesNotContain("label", note);
    }

    [Theory]
    [InlineData("checkup")]
    [InlineData("weekly")]
    public async Task AStartThatIsNotOnTheLabelIsRefusedAndSaid(string command)
    {
        var (note, seen) = await Visit(Asking("df.all", "pro.updates", "df.all"), Runners, command); // it is in our table, and there is such a program
        Assert.False(File.Exists(Path.Combine(_ours.Root, "df.all")));
        Assert.True(File.Exists(Path.Combine(_ours.Root, "pro.updates")));
        Assert.DoesNotContain("df.all", Trail());
        Assert.Equal(
            (
                "what the plugin made-up-look asked us to start (df.all)",
                "it is not on its label, so we did not start it"
            ),
            seen.Gaps.Select(g => (g.What, g.Why)).Single()
        );
        Assert.Contains(
            "What the plugin made-up-look asked us to start (df.all): it is not on its label, so we did not start it.",
            CheckupTests.Section(note, "What we could not see")
        );
    }

    [Fact]
    public async Task TheCoreAsksAsItAlwaysDid()
    {
        var runner = Runners(Stream.Null, new RunConfig(null));
        Assert.Equal(
            RunOutcome.Ok,
            (await runner.RunAsync(new CommandId("df.all"), TestContext.Current.CancellationToken)).Outcome
        );

        // A probe of the core beside a plugin that is on gets the runner without a label.
        IRunner? got = null;
        var core = new FakeRunner([]);
        await Visit(new Its(() => Fine), (_, _) => core);
        var output = new StringWriter();
        await Program.RunAsync(
            ["checkup", "--data", Data, "--root", _tree.Root, "--docker-socket", TestProbes.NoSocket],
            output,
            output,
            (_, _) => core,
            new FixedClock(FixedClock.Now.AddHours(1)),
            [new Core(env => got = env.Runner)],
            TestContext.Current.CancellationToken,
            plugins: MadeUpPlugins.WithLook
        );
        Assert.Same(core, got);
    }

    private sealed class Core(Action<ProbeEnv> look) : IProbe
    {
        public string Id => "host.basics";
        public string Title => "one of ours";

        public Task<Observation> RunAsync(ProbeEnv env, CancellationToken ct)
        {
            look(env);
            return Task.FromResult(Build.Basics()[0]);
        }
    }

    [Fact]
    public async Task APluginsProbeGetsOnlyTheBoundRunner()
    {
        var core = CheckupTests.FullRunner();
        ProbeEnv? got = null;
        await Visit(
            new Its(
                (env, _) =>
                {
                    got = env;
                    return Task.FromResult<Observation?>(Fine);
                }
            ),
            (_, _) => core
        );
        Assert.NotSame(core, got!.Runner);
        Assert.Equal(["deep"], got.Choice!.Options); // and what the owner chose for it
        // It cannot get another one out of the one it has.
        var other = got.Runner.For(new Asker("made-up-look", ["df.all"]));
        Assert.Equal(
            RunOutcome.NotAllowed,
            (await other.RunAsync(new CommandId("df.all"), TestContext.Current.CancellationToken)).Outcome
        );

        var real = Runners(Stream.Null, new RunConfig(null)).For(Asker.Of(MadeUpPlugins.Look));
        Assert.Same(real, real.For(new Asker("made-up-look", ["df.all"])));
        Assert.Equal(
            RunOutcome.NotAllowed,
            (await real.RunAsync(new CommandId("df.all"), TestContext.Current.CancellationToken)).Outcome
        );
    }

    /// <summary>However a plugin gets hold of a runner: only the one that the core gave to it starts anything.</summary>
    [Theory]
    [InlineData("made")]
    [InlineData("created")]
    [InlineData("in the background")]
    [InlineData("bound to another")]
    public async Task APluginWithARunnerOfItsOwnStartsNothing(string how)
    {
        var (note, seen) = await Visit(
            new Its(
                async (env, ct) =>
                {
                    IRunner own =
                        how == "created"
                            ? Runner.Create(Stream.Null, new RunConfig(null))
                            : Runners(Stream.Null, new RunConfig(null));
                    if (how == "bound to another")
                    {
                        own = own.For(new Asker("another", ["pro.updates", "df.all"]));
                    }

                    Task<RunResult> Ask(string row) =>
                        how == "in the background"
                            ? Task.Run(() => own.RunAsync(new CommandId(row), ct), ct)
                            : own.RunAsync(new CommandId(row), ct);
                    Assert.Equal(RunOutcome.NotAllowed, (await Ask("df.all")).Outcome);
                    if (how != "created")
                    {
                        Assert.Equal(RunOutcome.NotAllowed, (await Ask("pro.updates")).Outcome); // on the label, but not our command
                    }

                    return Fine;
                }
            ),
            Runners
        );
        Assert.Empty(Directory.EnumerateFiles(_ours.Root));
        var rows = how == "created" ? "df.all" : "a command of its own, df.all";
        Assert.Contains(
            $"What the plugin made-up-look asked us to start ({rows}): it is not on its label, so we did not start it.",
            CheckupTests.Section(note, "What we could not see")
        );
        Assert.Single(seen.Gaps);

        // The core's own runner is as free as before.
        Assert.Equal(
            RunOutcome.Ok,
            (
                await Runners(Stream.Null, new RunConfig(null))
                    .RunAsync(new CommandId("df.all"), TestContext.Current.CancellationToken)
            ).Outcome
        );
    }

    /// <summary>
    /// Every file that says the name of the class at all. The property of that name on ProbeEnv is not the class: it is read
    /// from something with a small letter, declared once and set once.
    /// </summary>
    private static string[] WhoNamesTheRunner(IEnumerable<Sources.Source> sources) =>
        [
            .. sources
                .Where(s =>
                    Regex.IsMatch(
                        Regex.Replace(
                            s.Text,
                            @"\b[a-z]\w*\s*\.\s*Runner\b|\bIRunner\s+Runner\b|\bwith\s*\{\s*Runner\s*=\s*",
                            ""
                        ),
                        @"\bRunner\b"
                    )
                )
                .Select(s => s.Name)
                .Order(StringComparer.Ordinal),
        ];

    /// <summary>
    /// The guard in the code stops a slip. This stops what gets past it: without the name nobody makes a runner of their own.
    /// </summary>
    [Fact]
    public void OnlyTheCoreNamesTheRunner()
    {
        // JudgeCommand reads the folders it looks in.
        Assert.Equal(
            [
                "Judge/JudgeSettings.cs",
                "JudgeCommand.cs",
                "Program.cs",
                "Run/JudgeRunner.cs",
                "Run/Runner.cs",
                "Run/ScanRunner.cs",
            ],
            WhoNamesTheRunner(Sources.All())
        );
        foreach (
            var way in new[]
            {
                "Runner.Create(trail, config)",
                "new Runner(trail, config, table, limit)",
                "new Checkup.Run.Runner(trail, config)",
                "Runner own = new(trail, config, table, limit)",
                "Runner Mine() => new(trail, config)",
                "using R = Checkup.Run.Runner;",
                "using static Checkup.Run.Runner;",
                "Runner? r;\nr = new(trail, config)",
                "typeof(Runner)",
                "(Runner)env.Runner",
                "env.Runner as Runner",
                "List<Runner>",
                "global::Checkup.Run.Runner.Create",
            }
        )
        {
            Assert.Equal(["Plugins/Other.cs"], WhoNamesTheRunner([new("Plugins/Other.cs", way)]));
        }

        Assert.Empty(
            WhoNamesTheRunner([
                new(
                    "Plugins/Other.cs",
                    "await env.Runner.RunAsync(id, ct); IRunner it = env.Runner; (env.Runner as IScanRunner)"
                ),
            ])
        );
    }

    /// <summary>What a plugin starts beside itself carries its name, see Asker. These ways would lose it.</summary>
    [Fact]
    public void NobodyLosesWhoAsks()
    {
        static string[] Lose(IEnumerable<Sources.Source> sources) =>
            [
                .. sources
                    .Where(s =>
                        Regex.IsMatch(
                            s.Text,
                            @"\bSuppressFlow\b|\bUnsafe(?!RelaxedJsonEscaping\b)\w*|\bExecutionContext\b"
                        )
                    )
                    .Select(s => s.Name),
            ];
        Assert.Empty(Lose(Sources.All()));
        foreach (
            var way in new[]
            {
                "ExecutionContext.SuppressFlow()",
                "ThreadPool.UnsafeQueueUserWorkItem(x, null)",
                "thread.UnsafeStart()",
                "ct.UnsafeRegister(x, null)",
                "JsonSerializer.UnsafeSomething()",
            }
        )
        {
            Assert.Single(Lose([new("Plugins/Other.cs", way)]));
        }
    }

    /// <summary>What another probe saw is saved, and findings rest on it. A look gets a copy, down to the last list.</summary>
    [Fact]
    public async Task ALookCannotChangeWhatAnotherProbeSaid()
    {
        var docker = Build.Docker(
            Build.Container("queue") with
            {
                ImageDigest = "sha256:" + new string('a', 64),
                CapAdd = new List<string> { "CHOWN" },
            }
        )[0] with
        {
            Gaps = new List<Gap>
            {
                new("a part", "a reason", new List<string> { "R-PRIV-01" })
                {
                    Subjects = new List<string> { "x" },
                    Except = new List<string>(),
                    Unlock = "try",
                },
            },
        };
        var before = JsonSerializer.Serialize(docker, Json.CheckupJson.Default.Observation);
        var changed = 0;
        string? got = null;
        new RecordStore(Data).SavePluginSettings(
            PluginSettings.None.With(
                MadeUpPlugins.Name,
                new([], new Dictionary<string, string> { ["program"] = "/a", ["lists"] = "/b" })
            )
        );
        var output = new StringWriter();
        var look = new Its(
            (env, _) =>
            {
                var its = env.Earlier.Single();
                got = JsonSerializer.Serialize(its, Json.CheckupJson.Default.Observation);
                void Change<T>(IReadOnlyList<T> list, T more)
                {
                    changed++;
                    if (list is IList<T> { IsReadOnly: false } open)
                    {
                        open.Add(more);
                    }
                }
                var state = (DockerState)its.Data!;
                Change(its.Gaps[0].Rules, "R-REACH-02");
                Change(its.Gaps[0].Subjects!, "y");
                Change(its.Gaps[0].Except, "x");
                Change(its.Gaps, new Gap("the ports", "a reason", "R-REACH-02"));
                Change(state.Containers[0].CapAdd, "SYS_ADMIN");
                Change(state.Containers, Build.Container("other"));
                return Task.FromResult<Observation?>(Fine);
            }
        );
        await Program.RunAsync(
            ["checkup", "--data", Data, "--root", _tree.Root, "--docker-socket", TestProbes.NoSocket],
            output,
            output,
            (_, _) => CheckupTests.FullRunner(),
            new FixedClock(FixedClock.Now),
            [new Says(docker), look],
            TestContext.Current.CancellationToken,
            plugins: MadeUpPlugins.WithLook
        );
        Assert.Equal(6, changed);
        Assert.Equal(before, got); // the look sees all of it, the id of the image too
        var store = new RecordStore(Data);
        Assert.Equal(
            before,
            JsonSerializer.Serialize(
                store.ReadObservations(store.LastVisit()!)[0],
                Json.CheckupJson.Default.Observation
            )
        );
    }

    private sealed class Says(Observation it) : IProbe
    {
        public string Id => it.Probe;
        public string Title => "one of ours";

        public Task<Observation> RunAsync(ProbeEnv env, CancellationToken ct) => Task.FromResult(it);
    }

    /// <summary>A look that we left behind still runs. What it does to its own list then comes too late.</summary>
    [Fact]
    public void ALookCannotAddToWhatWeTook()
    {
        var rules = new List<string> { "R-UPD-01" };
        var (subjects, except) = (new List<string> { "one" }, new List<string> { "two" });
        var gaps = new List<Gap>
        {
            new("a part", "a reason", rules) { Subjects = subjects, Except = except },
        };
        var took = Held.Take(
            Fine with
            {
                Gaps = gaps,
            },
            MadeUpPlugins.Probe,
            MadeUpPlugins.Look,
            Asker.Of(MadeUpPlugins.Look),
            FixedClock.Now
        );
        rules.Add("R-REACH-02");
        gaps.Add(new Gap("the ports", "a reason", "R-REACH-02"));
        subjects.Add("three");
        except.Add("three");
        Assert.Equal(["R-UPD-01"], took.Gaps.SelectMany(g => g.Rules));
        Assert.Equal(["one"], took.Gaps.Single().Subjects!);
        Assert.Equal(["two"], took.Gaps.Single().Except);
    }

    /// <summary>All three ways to start a program go through one place, so a scanner is held to it too.</summary>
    [Fact]
    public async Task AScanThatIsNotOnTheLabelIsRefused()
    {
        using var lists = TempTree.OnlyOurs();
        foreach (var file in MadeUpScanner.Row.ListFiles)
        {
            lists.Add(file);
        }

        using var program = new FakeProgram("echo started > \"$HERE/started\"", "holes");
        var call = new ScanCall(program.Path, lists.Root, MadeUpScanner.Image, [], TimeSpan.FromSeconds(30));
        IRunner Scanner() => new Runner(Stream.Null, new RecordStore(Data), [MadeUpScanner.Row]);
        Task<RunResult> Scan(params string[] rows) =>
            ((IScanRunner)Scanner().For(new Asker("made-up-look", rows))).ScanAsync(
                MadeUpScanner.Row,
                call,
                TestContext.Current.CancellationToken
            );
        Assert.Equal(RunOutcome.NotAllowed, (await Scan("pro.updates")).Outcome);
        Assert.False(File.Exists(program.Beside("started")));
        Assert.Equal(RunOutcome.Ok, (await Scan("scan.holes")).Outcome);
        Assert.True(File.Exists(program.Beside("started")));
    }

    [Fact]
    public void AWayOutGetsNoRunner()
    {
        var given = new[] { typeof(Given), typeof(Handover) }
            .SelectMany(t =>
                t.GetProperties(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public)
            )
            .Select(p => p.PropertyType)
            .Distinct();
        Assert.Equal(
            [typeof(Checkup.Outside.Door), typeof(NoteKind), typeof(string), typeof(TextWriter)],
            given.OrderBy(t => t.Name)
        );
    }

    [Fact]
    public async Task AnObservationUnderAnotherNameIsDropped()
    {
        Func<Observation?>[] bad =
        [
            () => Fine with { Probe = "docker" },
            () => Build.Docker()[0] with { Probe = MadeUpPlugins.Probe },
            () => Fine with { Sight = Sight.Off },
            () => null,
        ];
        var hour = 0;
        foreach (var says in bad)
        {
            var (note, seen) = await Visit(new Its(says), hours: hour++);
            Assert.Equal(
                (
                    MadeUpPlugins.Probe,
                    Sight.Failed,
                    null,
                    "the plugin made-up-look said something that is not on its label, so we left it out",
                    Fault
                ),
                (seen.Probe, seen.Sight, seen.Data, seen.Why, seen.Unlock)
            );
            Assert.Contains(
                "the plugin made-up-look said something that is not on its label, so we left it out.",
                CheckupTests.Section(note, "What we could not see")
            );
            Assert.DoesNotContain("running Docker containers", note);
        }
    }

    [Theory]
    [InlineData(Sight.Seen)]
    [InlineData(Sight.NotPresent)] // nobody would read its gaps, so it counts as not seen
    public async Task AGapForARuleNotOnTheLabelIsDropped(Sight sight)
    {
        var its = new Gap("a part", "a reason", "R-UPD-01", "R-HOUSE-01");
        var (note, seen) = await Visit(
            new Its(() =>
                (
                    sight == Sight.Seen
                        ? Fine
                        : new Observation(MadeUpPlugins.Probe, sight, "it is not here", null, FixedClock.Now, null)
                ) with
                {
                    Gaps =
                    [
                        its,
                        new Gap("the ports", "a reason", "R-REACH-02"),
                        new Gap("a corner", "no rule rests on it"),
                    ],
                }
            )
        );
        Assert.Equal(["R-UPD-01"], seen.Gaps.SelectMany(g => g.Rules));
        Assert.Equal(
            ["a part", "a corner"],
            seen.Gaps.Where(g => !g.What.Contains("made-up-look")).Select(g => g.What)
        );
        Assert.Contains(
            "Some of what the plugin made-up-look said: it is not on its label, so we left it out.",
            CheckupTests.Section(note, "What we could not see")
        );
        Assert.Equal(sight == Sight.Seen ? Sight.Seen : Sight.Failed, seen.Sight);
    }

    /// <summary>So a plugin cannot keep a finding of somebody else open.</summary>
    [Fact]
    public async Task WhatAPluginDoesNotOwnItCannotKeepOpen()
    {
        var store = new RecordStore(Data);
        var others = Build.Record("R-HOUSE-01", "disk//", MadeUpPlugins.Probe, Build.Earlier, "a disk is full");
        store.SaveVisit(Build.Visit("20300101T000000.000Z") with { Records = [others] });
        await Visit(new Its(() => Fine with { Gaps = [new Gap("the disks", "a reason", "R-HOUSE-01")] }));
        Assert.Equal(FindingRecord.Gone, new RecordStore(Data).Load()[others.FindingInfo.Uid].StatusId);
    }

    [Fact]
    public void ProcessesAreStartedInOnePlaceOnly()
    {
        const string means =
            @"\bProcessStartInfo\b|\bnew\s+Process\b|\bProcess\s*\.\s*(Start|Get)|\bLibraryImport\(\s*""libc""[^;]*?\b(kill|fork|exec\w*|posix_spawn\w*|system)\s*\(";
        var found = Sources
            .All()
            .Where(s => System.Text.RegularExpressions.Regex.IsMatch(s.Text, means))
            .Select(s => s.Name)
            .ToArray();
        Assert.Contains("Run/Runner.cs", found);
        Assert.All(found, f => Assert.StartsWith("Run/", f));
    }
}
