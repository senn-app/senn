using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Checkup.Judge;
using Checkup.Records;
using Checkup.Run;
using Checkup.Tests.Support;

namespace Checkup.Tests;

public class JudgeRunnerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly JudgeProgram Claude = JudgeTable.All["claude"];
    private const string Start = "echo '" + FakeProgram.RightStart + "'\n";

    private sealed class Place : IDisposable
    {
        public TempTree Data { get; } = new();
        public MemoryStream Trail { get; } = new();
        public Dictionary<string, string> Ours { get; } = [];
        public string Tmp => Path.Combine(Data.Root, "tmp");
        public string Line => Encoding.UTF8.GetString(Trail.ToArray());

        public Task<RunResult> Ask(
            string path,
            string stdin = "",
            string? model = null,
            string? keyEnv = null,
            TimeSpan? limit = null,
            CancellationToken? ct = null
        ) =>
            new Runner(Trail, new RecordStore(Data.Root), Ours.GetValueOrDefault, anyLimit: true).AskAsync(
                Claude,
                new JudgeCall(path, model, keyEnv, limit ?? TimeSpan.FromSeconds(20)),
                Encoding.UTF8.GetBytes(stdin),
                ct ?? Ct
            );

        public void Dispose() => Data.Dispose();
    }

    private static string Text(RunResult r) => Encoding.UTF8.GetString(r.Stdout.Span);

    [Fact]
    public async Task TextArrivesOnStdin()
    {
        using var place = new Place();
        using var program = new FakeProgram(Start + "cat");
        var text = new string('x', 300_000) + "\nthe end"; // more than a pipe holds
        var r = await place.Ask(program.Path, text);
        Assert.Equal((RunOutcome.Ok, 0, false), (r.Outcome, r.ExitCode, r.Truncated));
        Assert.Equal(FakeProgram.RightStart + "\n" + text, Text(r));
    }

    /// <summary>Only a scan gives way to others. Somebody waits for the second opinion.</summary>
    [Fact]
    public async Task ItKeepsTheUsualPriority()
    {
        using var place = new Place();
        using var program = new FakeProgram(Start + "sleep 0.3; sh -c 'cut -d\" \" -f19 /proc/$$/stat'");
        Assert.EndsWith("\n" + ScanRunnerTests.NiceOf("/proc/self/stat") + "\n", Text(await place.Ask(program.Path)));
    }

    [Fact]
    public async Task ArgumentsAreTheOnesInTheTable()
    {
        using var place = new Place();
        using var program = new FakeProgram(Start + "for a in \"$@\"; do printf '<%s>\\n' \"$a\"; done");
        Assert.EndsWith("additionalProperties\":false}>\n", Text(await place.Ask(program.Path)));
        var said = Text(await place.Ask(program.Path, model: "sonnet"));
        Assert.EndsWith("<--model>\n<sonnet>\n", said);
        Assert.Contains(
            "<--restricted>\n<--tools>\n<>\n<--strict-mcp-config>\n<--disallowedTools>\n<mcp__*>\n<--disable-slash-commands>\n<--no-session-persistence>\n<--output-format>\n<stream-json>\n<--verbose>\n",
            said
        );
        Assert.Contains($"<{JudgePrompt.Policy}>", said);
        Assert.DoesNotContain("budget", said);
    }

    [Fact]
    public async Task EnvironmentIsOnlyWhatTheRulesName()
    {
        using var place = new Place();
        foreach (var name in new[] { "KUBECONFIG", "SSH_AUTH_SOCK", "AWS_SECRET_ACCESS_KEY", "ANTHROPIC_API_KEY" })
        {
            place.Ours[name] = "x";
        }

        using var program = new FakeProgram(Start + "echo \"FOLDER=$(pwd)\"\nexec env", marked: false);
        var lines = Text(await place.Ask(program.Path)).Split('\n', StringSplitOptions.RemoveEmptyEntries)[1..];
        string[] expected =
        [
            "CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC",
            "CLAUDE_CODE_SKIP_PROMPT_HISTORY",
            "DISABLE_AUTOUPDATER",
            "HOME",
            "LC_ALL",
            "PATH",
            "SENN_CALL",
        ];
        Assert.Equal("SENN_CALL=" + Path.GetFileName(lines[0]), lines.Single(l => l.StartsWith("SENN_CALL=")));
        Assert.Equal(
            expected,
            lines[1..]
                .Select(l => l.Split('=')[0])
                .Except(["PWD", "_", "SHLVL", "OLDPWD"])
                .Order(StringComparer.Ordinal)
        ); // those are the shell's own
        Assert.EndsWith(":" + Path.GetDirectoryName(program.Path), lines.Single(l => l.StartsWith("PATH=")));
    }

    [Fact]
    public async Task KeyVariableIsPassedOnlyWhenNamed()
    {
        using var place = new Place();
        place.Ours["ANTHROPIC_API_KEY"] = "made-up-key";
        using var program = new FakeProgram(Start + "exec env");
        Assert.DoesNotContain("made-up-key", Text(await place.Ask(program.Path)));
        Assert.Contains(
            "\nANTHROPIC_API_KEY=made-up-key\n",
            Text(await place.Ask(program.Path, keyEnv: "ANTHROPIC_API_KEY"))
        );
        Assert.DoesNotContain("made-up-key", place.Line);
        Assert.Equal(RunOutcome.Ok, (await place.Ask(program.Path, keyEnv: "NOT_SET_TOKEN")).Outcome);
        foreach (
            var bad in new[]
            {
                "HOME",
                "PATH",
                "LD_PRELOAD",
                "LD_KEY",
                "DISABLE_AUTOUPDATER",
                "NODE_OPTIONS",
                "BASH_ENV",
                "ANTHROPIC_BASE_URL",
                "HTTPS_PROXY",
                "CLAUDE_CONFIG_DIR",
                "MY_KEYS",
                "lower_KEY",
                "A=KEY",
                "KEY\n",
                "",
            }
        )
        {
            Assert.Equal(RunOutcome.NotAllowed, (await place.Ask(program.Path, keyEnv: bad)).Outcome);
        }
    }

    [Fact]
    public async Task RunsInAnEmptyFolderThatIsGoneAfterwards()
    {
        using var place = new Place();
        using var program = new FakeProgram(
            Start + "pwd; ls -A | wc -l; stat -c %a .; mkdir left; echo x > left/file; ln -s \"$HERE\" out"
        );
        var said = Text(await place.Ask(program.Path)).Split('\n')[1..];
        Assert.Matches("^" + place.Tmp + "/judge-[0-9a-f]{16}$", said[0]);
        Assert.Equal(("0", "700"), (said[1].Trim(), said[2]));
        Assert.Empty(Directory.EnumerateFileSystemEntries(place.Tmp));
        Assert.True(File.Exists(program.Path)); // the link was removed and not followed

        using var slow = new FakeProgram(Start + "echo x > file; exec sleep 30");
        Assert.Equal(RunOutcome.Timeout, (await place.Ask(slow.Path, limit: TimeSpan.FromMilliseconds(300))).Outcome);
        Assert.Empty(Directory.EnumerateFileSystemEntries(place.Tmp));
    }

    [Fact]
    public async Task LeftoverFoldersAreRemovedAtTheNextStart()
    {
        using var place = new Place();
        place.Data.Add("tmp/judge-0011223344556677/file", "x");
        Directory.SetLastWriteTimeUtc(Path.Combine(place.Tmp, "judge-0011223344556677"), DateTime.UtcNow.AddHours(-2));
        place.Data.Add("tmp/judge-8899aabbccddeeff/file", "x"); // of a run that is going on now
        place.Data.Add("tmp/somebody/file", "x");
        using var program = new FakeProgram(Start + "ls ..");
        Assert.DoesNotContain("judge-0011223344556677", Text(await place.Ask(program.Path)));
        Assert.Equal(
            ["judge-8899aabbccddeeff", "somebody"],
            Directory.EnumerateDirectories(place.Tmp).Select(Path.GetFileName).Order()
        );
    }

    [Fact]
    public async Task TimeLimitStopsTheWholeTree()
    {
        const string marker = "5.01370141";
        using var place = new Place();
        using var program = new FakeProgram(Start + $"sleep {marker} & wait");
        var clock = Stopwatch.StartNew();
        var r = await place.Ask(program.Path, limit: TimeSpan.FromMilliseconds(300));
        Assert.Equal((RunOutcome.Timeout, 0), (r.Outcome, r.Stdout.Length));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), $"took {clock.Elapsed}");
        await Task.Delay(100, Ct);
        Assert.False(Runs(marker));
    }

    /// <summary>A child whose own parent is gone is nobody's child any more. It must not stay behind either.</summary>
    [Theory]
    [InlineData("5.01370151", "(sleep 5.01370151 &)\nsleep 30", 300, RunOutcome.Timeout)]
    [InlineData("5.01370152", "(sleep 5.01370152 >/dev/null 2>&1 &)\necho an-answer", 20_000, RunOutcome.Ok)]
    [InlineData("5.01370153", "sleep 5.01370153 &\necho an-answer", 20_000, RunOutcome.Ok)] // it holds our end of the output, and we do not wait for it
    [InlineData(
        "5.01370154",
        "(setsid sleep 5.01370154 >/dev/null 2>&1 &)\nsleep 0.2\necho an-answer",
        20_000,
        RunOutcome.Ok
    )] // a session of its own
    [InlineData("5.01370155", "(setsid sleep 5.01370155 &)\nsleep 30", 300, RunOutcome.Timeout)]
    public async Task NoChildStaysBehind(string marker, string body, int limit, RunOutcome how)
    {
        using var place = new Place();
        using var program = new FakeProgram(Start + body);
        var clock = Stopwatch.StartNew();
        var r = await place.Ask(program.Path, limit: TimeSpan.FromMilliseconds(limit));
        Assert.False(Runs(marker));
        Assert.Equal(how, r.Outcome);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(4), $"took {clock.Elapsed}");
        if (how == RunOutcome.Ok)
        {
            Assert.EndsWith("an-answer\n", Text(r));
        }

        Assert.Empty(Directory.EnumerateFileSystemEntries(place.Tmp));
    }

    /// <summary>However a child tries to be nobody's, it carries the tag it was started with. After a good end, and after the limit.</summary>
    [Theory]
    [InlineData("01", "sleep M &")]
    [InlineData("02", "(sleep M &)")]
    [InlineData("03", "sleep M >/dev/null 2>&1 &")]
    [InlineData("04", "(sleep M >/dev/null 2>&1 &)")]
    [InlineData("05", "(cd / && sleep M &)")]
    [InlineData("06", "(trap '' HUP INT TERM; sleep M &)")]
    [InlineData("07", "setsid sleep M &")]
    [InlineData("08", "(setsid sleep M &)")]
    [InlineData("09", "(cd / && setsid sleep M &)")] // the kind that once was not found
    [InlineData("10", "(sh -c 'sleep M & wait' &)")]
    [InlineData("11", "(cd / && setsid sh -c '(setsid sleep M &)' &)")]
    [InlineData("12", "cp /bin/sh \"$HERE/a) S 1 1 (b\"; (cd / && setsid \"$HERE/a) S 1 1 (b\" -c 'sleep M; :' &)")]
    public async Task NoKindOfChildStaysBehind(string kind, string child)
    {
        foreach (var (turn, end) in new[] { "sleep 0.2\necho an-answer", "sleep 30" }.Index())
        {
            var marker = $"5.01372{turn}{kind}";
            using var place = new Place();
            using var program = new FakeProgram(Start + child.Replace("M", marker) + "\n" + end);
            var r = await place.Ask(program.Path, limit: TimeSpan.FromMilliseconds(turn == 0 ? 20_000 : 400));
            Assert.False(Runs(marker), end);
            Assert.Equal(turn == 0 ? RunOutcome.Ok : RunOutcome.Timeout, r.Outcome);
        }
    }

    [Theory]
    [InlineData("5.01370166", "i=0; while [ $i -lt 200 ]; do sleep M & i=$((i+1)); done")]
    [InlineData("5.01370167", "(while :; do sleep M & sleep 0.01; done) &")]
    public async Task TheLimitLeavesNoneOfManyChildren(string marker, string children)
    {
        using var place = new Place();
        using var program = new FakeProgram(Start + children.Replace("M", marker) + "\nsleep 30");
        var clock = Stopwatch.StartNew();
        Assert.Equal(RunOutcome.Timeout, (await place.Ask(program.Path, limit: TimeSpan.FromSeconds(1.5))).Outcome);
        Assert.False(Runs(marker));
        Assert.Empty(Directory.EnumerateFileSystemEntries(place.Tmp));
        Assert.InRange(clock.Elapsed.TotalSeconds, 1.5, 5.5);
    }

    /// <summary>What we did not start lives, wherever it stands and whatever it is called.</summary>
    [Theory, CombinatorialEnds]
    public async Task WhatWeDidNotStartLivesOn(string which, string end)
    {
        using var place = new Place();
        using var elsewhere = new TempTree();
        using var program = new FakeProgram(
            Start + "echo x > \"$HERE/calls\"\nwhile [ ! -e \"$HERE/go\" ]; do sleep 0.02; done\necho an-answer"
        );
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var asking = place.Ask(program.Path, limit: TimeSpan.FromSeconds(end == "limit" ? 1 : 20), ct: stop.Token);
        while (program.Calls == 0)
        {
            await Task.Delay(5, Ct);
        }

        var folder = Assert.Single(Directory.EnumerateDirectories(place.Tmp));
        var call = Path.GetFileName(folder);
        using var other = which switch
        {
            "in the folder" => new Bystander(folder),
            "in one with the same name" => new Bystander(
                Directory.CreateDirectory(Path.Combine(elsewhere.Root, call)).FullName
            ),
            "with the tag of another call" => new Bystander("/", ("SENN_CALL", "judge-0011223344556677")),
            "with a longer tag" => new Bystander("/", ("SENN_CALL", call + "0")),
            _ => new Bystander("/", ("NOTE", "SENN_CALL=" + call)),
        };
        if (end == "good")
        {
            File.WriteAllText(program.Beside("go"), "");
        }

        if (end == "stop")
        {
            stop.Cancel();
        }

        if (end == "stop")
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asking);
        }
        else
        {
            Assert.Equal(end == "good" ? RunOutcome.Ok : RunOutcome.Timeout, (await asking).Outcome);
        }

        await Task.Delay(50, Ct);
        Assert.True(other.Lives);
    }

    private sealed class CombinatorialEndsAttribute : Xunit.v3.DataAttribute
    {
        public override ValueTask<IReadOnlyCollection<ITheoryDataRow>> GetData(
            System.Reflection.MethodInfo testMethod,
            Xunit.Sdk.DisposalTracker disposalTracker
        ) =>
            new([
                .. from which in new[]
                {
                    "in the folder",
                    "in one with the same name",
                    "with the tag of another call",
                    "with a longer tag",
                    "with the tag in another variable",
                }
                from end in new[] { "good", "stop", "limit" }
                select new TheoryDataRow<string, string>(which, end),
            ]);

        public override bool SupportsDiscoveryEnumeration() => true;
    }

    /// <summary>Somebody else's process. The test run started it, so a rule that is too wide does end it, and the test sees that.</summary>
    internal sealed class Bystander : IDisposable
    {
        private readonly Process _process;

        public Bystander(string folder, params (string Name, string Value)[] environment)
        {
            var start = new ProcessStartInfo("sleep", ["30"]) { WorkingDirectory = folder };
            foreach (var (name, value) in environment)
            {
                start.Environment[name] = value;
            }

            _process = Process.Start(start)!;
        }

        public bool Lives => !_process.HasExited;

        public void Dispose()
        {
            _process.Kill();
            _process.Dispose();
        }
    }

    [Fact]
    public async Task TwoCallsAtOnceLeaveEachOtherAlone()
    {
        using var place = new Place();
        using var slow = new FakeProgram(
            Start
                + "(setsid sleep 5.01370181 >/dev/null 2>&1 &)\necho x > \"$HERE/calls\"\nwhile [ ! -e \"$HERE/go\" ]; do sleep 0.02; done\necho an-answer"
        );
        using var quick = new FakeProgram(Start + "(setsid sleep 5.01370182 >/dev/null 2>&1 &)\nsleep 0.1");
        var asking = place.Ask(slow.Path);
        while (slow.Calls == 0 || !Runs("5.01370181"))
        {
            await Task.Delay(5, Ct);
        }

        Assert.Equal(RunOutcome.Ok, (await place.Ask(quick.Path)).Outcome);
        Assert.Equal((true, false), (Runs("5.01370181"), Runs("5.01370182")));
        File.WriteAllText(slow.Beside("go"), "");
        Assert.EndsWith("an-answer\n", Text(await asking));
        Assert.False(Runs("5.01370181"));
    }

    /// <summary>What docs/adapters/claude.md says is left: when we cannot show that it is ours, it lives.</summary>
    [Fact]
    public async Task AChildWithoutTheTagIsLeftAlone()
    {
        const string marker = "2.01370183";
        using var place = new Place();
        using var program = new FakeProgram(
            Start + $"(env -u SENN_CALL sleep {marker} >/dev/null 2>&1 &)\nsleep 0.2\necho an-answer"
        );
        Assert.Equal(RunOutcome.Ok, (await place.Ask(program.Path)).Outcome);
        Assert.True(Runs(marker));

        const string below = "3.01370184"; // it still hangs below the program
        using var slow = new FakeProgram(Start + $"env -u SENN_CALL sleep {below} >/dev/null 2>&1 &\nsleep 30");
        Assert.Equal(RunOutcome.Timeout, (await place.Ask(slow.Path, limit: TimeSpan.FromMilliseconds(500))).Outcome);
        Assert.True(Runs(below));
    }

    /// <summary>So that a Ctrl-C in the owner's terminal reaches us and not the program too, and we end it in our order.</summary>
    [Fact]
    public async Task TheProgramHasASessionOfItsOwn()
    {
        using var place = new Place();
        using var program = new FakeProgram(Start + "cut -d' ' -f1,5,6 /proc/$$/stat");
        var ids = Text(await place.Ask(program.Path)).Split('\n')[1].Split(' ');
        Assert.Equal((ids[0], ids[0]), (ids[1], ids[2]));
    }

    [Fact]
    public async Task NoChildStaysBehindAfterAWrongStart()
    {
        const string marker = "5.01370156";
        using var place = new Place();
        using var program = new FakeProgram($"(sleep {marker} &)\necho Welcome\nsleep 30");
        Assert.Equal(RunOutcome.Stopped, (await place.Ask(program.Path)).Outcome);
        Assert.False(Runs(marker));
    }

    /// <summary>Before anything else, the program says which tools the model has. If that is not what we ask for, we do not wait.</summary>
    [Theory]
    [InlineData("""{"type":"system","subtype":"init","tools":["StructuredOutput","Bash"],"mcp_servers":[]}""")]
    [InlineData("""{"type":"system","subtype":"init","tools":[],"mcp_servers":[]}""")]
    [InlineData(
        """{"type":"system","subtype":"init","tools":["StructuredOutput"],"mcp_servers":[{"name":"files","status":"connected"}]}"""
    )]
    [InlineData("""{"type":"system","subtype":"init","tools":["StructuredOutput"]}""")]
    [InlineData("""{"type":"system","subtype":"init","tools":["structuredoutput"],"mcp_servers":[]}""")]
    [InlineData(
        """{"type":"system","subtype":"init","tools":["Bash"],"tools":["StructuredOutput"],"mcp_servers":[]}"""
    )]
    [InlineData("""{"type":"result","subtype":"success"}""")]
    [InlineData("Welcome")]
    [InlineData("")]
    public async Task AWrongStartEndsItAtOnce(string first)
    {
        const string marker = "5.01370143";
        using var place = new Place();
        using var program = new FakeProgram($"echo '{first}'\necho 'an answer'\nsleep {marker} & wait");
        var clock = Stopwatch.StartNew();
        var r = await place.Ask(program.Path);
        Assert.Equal((RunOutcome.Stopped, first), (r.Outcome, Text(r)));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), $"took {clock.Elapsed}");
        await Task.Delay(100, Ct);
        Assert.False(Runs(marker));
        Assert.Empty(Directory.EnumerateFileSystemEntries(place.Tmp));
    }

    [Theory]
    [InlineData("without an end")]
    [InlineData("with an end and a well-formed answer after it")]
    [InlineData("empty")]
    public async Task ARefusedFirstLineWhenTheProgramHasEndedIsStopped(string kind)
    {
        using var place = new Place();
        var (body, first) = kind switch
        {
            "without an end" => ("printf 'no end'", "no end"),
            "with an end and a well-formed answer after it" => (
                $"echo Welcome\necho '{FakeProgram.RightStart}'\necho an-answer",
                "Welcome"
            ),
            _ => ($"echo\necho '{FakeProgram.RightStart}'\necho an-answer", ""),
        };
        using var program = new FakeProgram(body);
        var waited = false;
        World.Is(
            new()
            {
                BeforeStop = others =>
                {
                    others.GetAwaiter().GetResult();
                    waited = true;
                },
                // Else we could be waiting already, and the limit would wake us as it always did.
                BeforeAwait = all => all.WaitAsync(Ct),
            }
        );
        RunResult r;
        try
        {
            r = await place.Ask(program.Path);
        }
        finally
        {
            World.Is(new());
        }

        Assert.True(waited);
        Assert.Equal(
            (RunOutcome.Stopped, first, -1, "", false),
            (r.Outcome, Text(r), r.ExitCode, r.StderrHead, r.Truncated)
        );
        var line = JsonDocument.Parse(Assert.Single(place.Line.TrimEnd('\n').Split('\n'))).RootElement;
        Assert.Equal(
            ("judge.claude", Encoding.UTF8.GetByteCount(first)),
            (line.GetProperty("id").GetString(), line.GetProperty("bytes").GetInt32())
        );
    }

    /// <summary>
    /// The limit wakes us, we end the program, and only its end can show us the line. If it still does, the line was refused.
    /// If it comes too late, there is no line. Never a limit that ran out together with a refused line.
    /// </summary>
    [Fact]
    public async Task OutcomeAndLineFitTogetherWhenTheLimitEndsAPartOfALine()
    {
        using var place = new Place();
        using var program = new FakeProgram("printf 'no end'\nexec sleep 5.01371203");
        World.Is(new() { BeforeAwait = _ => Task.Delay(300, Ct) });
        RunResult r;
        try
        {
            // Task.Run: as in the program, where nothing stands between the limit and what it wakes.
            r = await Task.Run(() => place.Ask(program.Path, limit: TimeSpan.FromMilliseconds(600)), Ct);
        }
        finally
        {
            World.Is(new());
        }

        // Which of the two comes depends on what the limit wakes first.
        Assert.Contains((r.Outcome, Text(r)), new[] { (RunOutcome.Stopped, "no end"), (RunOutcome.Timeout, "") });
    }

    [Fact]
    public async Task ARightFirstLineWhenTheProgramHasEndedStaysOk()
    {
        using var place = new Place();
        using var program = new FakeProgram($"echo '{FakeProgram.RightStart}'\necho an-answer");
        var waited = false;
        World.Is(
            new()
            {
                BeforeAwait = async all =>
                {
                    await all.WaitAsync(Ct);
                    waited = true;
                },
            }
        );
        RunResult r;
        try
        {
            r = await place.Ask(program.Path);
        }
        finally
        {
            World.Is(new());
        }

        Assert.True(waited);
        Assert.Equal(
            (RunOutcome.Ok, FakeProgram.RightStart + "\nan-answer\n", 0, "", false),
            (r.Outcome, Text(r), r.ExitCode, r.StderrHead, r.Truncated)
        );
    }

    [Fact]
    public async Task AFinishedRunStaysOkWhenTheLimitEndsAtTheSameMoment()
    {
        using var place = new Place();
        using var program = new FakeProgram($"echo '{FakeProgram.RightStart}'\necho an-answer");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        World.Is(
            new()
            {
                BeforeAwait = async all =>
                {
                    await all.WaitAsync(Ct);
                    stop.Cancel();
                },
            }
        );
        RunResult r;
        try
        {
            r = await place.Ask(program.Path, ct: stop.Token);
        }
        finally
        {
            World.Is(new());
        }

        Assert.Equal((RunOutcome.Ok, FakeProgram.RightStart + "\nan-answer\n", 0), (r.Outcome, Text(r), r.ExitCode));
    }

    [Fact]
    public async Task AFirstLineRefusedWhileTheProgramIsStillRunningIsStoppedAndGone()
    {
        const string marker = "5.01371201";
        using var place = new Place();
        using var program = new FakeProgram($"echo Welcome\nsleep {marker} & wait");
        var clock = Stopwatch.StartNew();
        var r = await place.Ask(program.Path);
        Assert.Equal((RunOutcome.Stopped, "Welcome"), (r.Outcome, Text(r)));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), $"took {clock.Elapsed}");
        Assert.False(JudgeRunnerTests.Runs(marker));
        Assert.Empty(Directory.EnumerateFileSystemEntries(place.Tmp));
    }

    [Fact]
    public async Task AFirstLineRefusedWhenTheProgramHasEndedLeavesNoChildBehind()
    {
        const string marker = "5.01371202";
        using var place = new Place();
        using var program = new FakeProgram($"(sleep {marker} &)\necho Welcome");
        World.Is(new() { BeforeStop = others => others.GetAwaiter().GetResult() });
        RunResult r;
        try
        {
            r = await place.Ask(program.Path);
        }
        finally
        {
            World.Is(new());
        }

        Assert.Equal((RunOutcome.Stopped, "Welcome"), (r.Outcome, Text(r)));
        Assert.False(JudgeRunnerTests.Runs(marker));
    }

    [Fact]
    public async Task AStartWithoutAnEndIsCheckedToo()
    {
        using var place = new Place();
        using var one = new FakeProgram("printf 'no end'");
        Assert.Equal(RunOutcome.Stopped, (await place.Ask(one.Path)).Outcome);
        using var endless = new FakeProgram("exec cat /dev/zero");
        Assert.Equal(RunOutcome.Stopped, (await place.Ask(endless.Path)).Outcome);
        using var none = new FakeProgram("echo trouble >&2; exit 1");
        var r = await place.Ask(none.Path);
        Assert.Equal((RunOutcome.Ok, 1, 0, "trouble\n"), (r.Outcome, r.ExitCode, r.Stdout.Length, r.StderrHead));
    }

    /// <summary>The first line can come in parts. It is checked once its end is there, and whole.</summary>
    [Theory]
    [InlineData(FakeProgram.RightStart, RunOutcome.Ok)]
    [InlineData("Welcome to the program", RunOutcome.Stopped)]
    public async Task AFirstLineInPartsIsCheckedWhole(string first, RunOutcome outcome)
    {
        using var place = new Place();
        using var program = new FakeProgram(
            $"cat > /dev/null\nprintf %s '{first[..9]}'; sleep 0.3; printf %s '{first[9..15]}'; sleep 0.3; printf '%s\\nan answer\\n' '{first[15..]}'"
        );
        var r = await place.Ask(program.Path);
        Assert.Equal((outcome, outcome == RunOutcome.Ok ? first + "\nan answer\n" : first), (r.Outcome, Text(r)));
    }

    [Fact]
    public async Task ProgramThatDoesNotReadIsAnAnswer()
    {
        using var place = new Place();
        using var program = new FakeProgram(Start + "exec 0<&-; exit 3");
        var r = await place.Ask(program.Path, new string('x', 1 << 20));
        Assert.Equal((RunOutcome.Failed, 3), (r.Outcome, r.ExitCode));
    }

    [Fact]
    public async Task OutputOverOneMegabyteIsMarked()
    {
        using var place = new Place();
        using var program = new FakeProgram(Start + "head -c 3000000 /dev/zero");
        var r = await place.Ask(program.Path);
        Assert.Equal((RunOutcome.Ok, true, 1 << 20), (r.Outcome, r.Truncated, r.Stdout.Length));
    }

    [Fact]
    public async Task BadPathsAreRefused()
    {
        using var place = new Place();
        using var program = new FakeProgram("echo started > \"$HERE/started\"");
        using var other = new FakeProgram("echo started > \"$HERE/started\"", "another");
        async Task Refused(string path, RunOutcome how, string why)
        {
            var r = await place.Ask(path);
            Assert.Equal(how, r.Outcome);
            Assert.Contains(why, r.StderrHead);
        }
        await Refused("claude", RunOutcome.Missing, "full one");
        await Refused(
            Path.GetDirectoryName(program.Path)
                + "/../"
                + Path.GetFileName(Path.GetDirectoryName(program.Path))
                + "/claude",
            RunOutcome.NotAllowed,
            "full one"
        );
        await Refused(other.Path, RunOutcome.NotAllowed, "end in claude");
        await Refused("/nonexistent/claude", RunOutcome.Missing, "no such program");
        await Refused(Path.GetDirectoryName(program.Path)!, RunOutcome.Missing, "end in claude");
        using var open = TempTree.Open(); // everybody may write in /tmp
        File.Copy(program.Path, Path.Combine(open.Root, "claude"));
        await Refused(Path.Combine(open.Root, "claude"), RunOutcome.NotAllowed, "is open to them");
        File.SetUnixFileMode(program.Path, (UnixFileMode)0b111_101_111);
        await Refused(program.Path, RunOutcome.NotAllowed, "the file is open to them");
        Assert.False(File.Exists(program.Beside("started")) || File.Exists(other.Beside("started")));
        Assert.Equal("", place.Line); // nothing was started, so there is nothing to write down
    }

    /// <summary>A link such as the tool's own installer makes. What it leads to is what counts.</summary>
    [Fact]
    public async Task ALinkIsFollowedAndItsTargetChecked()
    {
        using var place = new Place();
        using var real = new FakeProgram(Start + "echo here", "2.1.0");
        using var links = TempTree.OnlyOurs();
        var link = Path.Combine(links.Root, "claude");
        File.CreateSymbolicLink(link, real.Path);
        Assert.EndsWith("here\n", Text(await place.Ask(link)));
        File.SetUnixFileMode(real.Path, (UnixFileMode)0b111_101_111);
        Assert.Equal(RunOutcome.NotAllowed, (await place.Ask(link)).Outcome);
    }

    [Theory]
    [InlineData("-x")]
    [InlineData("a b")]
    [InlineData("{model}")]
    [InlineData("")]
    [InlineData("x\n")]
    [InlineData("xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx")]
    public async Task BadModelNamesAreRefused(string model)
    {
        using var place = new Place();
        using var program = new FakeProgram("echo started > \"$HERE/started\"");
        Assert.Equal(RunOutcome.NotAllowed, (await place.Ask(program.Path, model: model)).Outcome);
        Assert.False(File.Exists(program.Beside("started")));
    }

    /// <summary>The real runner, as a visit has it. Settings are checked too, but it does not rely on that.</summary>
    [Fact]
    public async Task TheTimeForAQuestionHasBounds()
    {
        using var place = new Place();
        using var program = new FakeProgram(Start + "sleep 0.6");
        var r = await Runner
            .ForJudge(place.Trail, new RecordStore(place.Data.Root))
            .AskAsync(Claude, new JudgeCall(program.Path, null, null, TimeSpan.FromMilliseconds(100)), default, Ct);
        Assert.Equal(RunOutcome.Ok, r.Outcome); // 30 seconds, and not a tenth of one
        Assert.Equal(
            [30, 30, 120, 600, 600],
            new[] { -1, 1, 120, 600, 100_000 }.Select(s => Runner.Within(TimeSpan.FromSeconds(s)).TotalSeconds)
        );
    }

    [Fact]
    public async Task TrailHasSizesNotText()
    {
        using var place = new Place();
        using var program = new FakeProgram(Start + "cat; echo the-answer");
        await place.Ask(program.Path, "the-question", model: "sonnet");
        var line = JsonDocument.Parse(place.Line).RootElement;
        Assert.Equal(
            ["id", "argv", "exit", "ms", "bytes", "stdin_bytes", "at"],
            line.EnumerateObject().Select(p => p.Name)
        );
        Assert.Equal(
            ("judge.claude", 12),
            (line.GetProperty("id").GetString(), line.GetProperty("stdin_bytes").GetInt32())
        );
        var argv = line.GetProperty("argv").EnumerateArray().Select(a => a.GetString()!).ToList();
        Assert.Equal(["<policy>", "--json-schema", "<schema>", "--model", "sonnet"], argv[^5..]);
        Assert.All(["the-question", "the-answer", "You help the owner"], t => Assert.DoesNotContain(t, place.Line));
    }

    [Fact]
    public async Task StoppedFromOutsideItIsInTheTrailAndTheFolderIsGone()
    {
        using var place = new Place();
        using var program = new FakeProgram(Start + "exec sleep 30");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        stop.CancelAfter(300);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => place.Ask(program.Path, ct: stop.Token));
        Assert.Contains("judge.claude", place.Line);
        Assert.Empty(Directory.EnumerateFileSystemEntries(place.Tmp));
    }

    /// <summary>The probes ask for what they asked for before there was a second opinion.</summary>
    [Fact]
    public async Task TheProbeTableIsUntouched()
    {
        Assert.Equal(16, CommandTable.All.Keys.Select(k => k.Value).Except(Plugins.LabelTests.RowsOfPlugins).Count());
        Assert.DoesNotContain(CommandTable.All, c => c.Key.Value.StartsWith("judge") || c.Value[0] == "claude");
        Assert.Equal(["claude"], JudgeTable.All.Keys);
        using var tree = CheckupTests.FullTree();
        var runner = CheckupTests.FullRunner();
        using var r = await CheckupTests.Run(runner, tree);
        Assert.All(runner.Asked, id => Assert.True(CommandTable.All.ContainsKey(new CommandId(id)), id));
        Assert.Equal(
            ["plugins.json", "records", "visits"],
            Directory.EnumerateFileSystemEntries(r.Data).Select(Path.GetFileName).Order()
        );
    }

    internal static bool Runs(string marker) =>
        Directory
            .EnumerateDirectories("/proc")
            .Where(d => char.IsAsciiDigit(Path.GetFileName(d)[0]))
            .Any(d =>
            {
                try
                {
                    return File.ReadAllText(d + "/cmdline").Contains(marker);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    return false;
                }
            });
}
