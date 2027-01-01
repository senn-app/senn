using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Checkup.Plugins;
using Checkup.Plugins.KnownHoles;
using Checkup.Probes;
using Checkup.Records;
using Checkup.Rules;
using Checkup.Run;
using Checkup.Tests.Support;
using static Checkup.Tests.Plugins.KnownHoles.FakeTrivy;
using The = Checkup.Plugins.KnownHoles.KnownHoles;

namespace Checkup.Tests.Plugins.KnownHoles;

/// <summary>The label, turning it on and off, and whole visits with it.</summary>
public sealed class KnownHolesLabelTests : IDisposable
{
    private readonly FakeTrivy _trivy = new(java: 5);
    private readonly TempTree _tree = CheckupTests.FullTree();
    private int _visits;

    public KnownHolesLabelTests() =>
        _trivy.Finds(Image(1), new Line("CVE-2029-1", "CRITICAL", "2"), new("CVE-2029-2", "HIGH", "2"));

    public void Dispose()
    {
        _trivy.Dispose();
        _tree.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Said(int Code, string Out, string Errors)
    {
        public string[] Lines => Out.TrimEnd('\n').Split('\n');
    }

    private sealed class Sees(Func<Observation> what) : IProbe
    {
        public string Id => "docker";
        public string Title => "containers";

        public Task<Observation> RunAsync(ProbeEnv env, CancellationToken ct) => Task.FromResult(what());
    }

    private Observation[] _docker = Build.Docker(Uses("shop", 1));

    /// <summary>With the real runner. The only probes are one that names the containers and the real one, so nothing of this machine is asked.</summary>
    private async Task<Said> Senn(params string[] args)
    {
        var (output, errors) = (new StringWriter(), new StringWriter());
        string[] visit = args[0] is "checkup" or "weekly"
            ? ["--root", _tree.Root, "--docker-socket", TestProbes.NoSocket]
            : [];
        var code = await Program.RunAsync(
            [.. args, "--data", _trivy.Data, .. visit],
            output,
            errors,
            Runner.Create,
            new FixedClock(FixedClock.Now.AddHours(_visits++)),
            [new Sees(() => _docker[0]), new ImageHoles()],
            Ct
        );
        return new Said(code, output.ToString(), errors.ToString());
    }

    private Task<Said> On(params string[] more) =>
        Senn(["plugin", "on", The.Name, "--program", _trivy.Program, "--list", _trivy.Lists, .. more]);

    private RecordStore Store => new(_trivy.Data);
    private PluginChoice? Choice => Store.LoadPluginSettings(PluginList.All).Settings.On.GetValueOrDefault(The.Name);
    private Observation Its => Store.ReadObservations(Store.LastVisit()!).Single(o => o.Probe == The.Probe);
    private FindingRecord Finding => Store.Load().Values.Single(r => r.FindingInfo.Analytic.Uid == The.Rule);

    [Fact]
    public void TheLabelNamesTheRowTheRuleAndWhatItNeeds()
    {
        var plugin = PluginList.All.Single(p => p.Name == "known-holes");
        Assert.Equal(
            (PluginKind.Look, false, Place.Nowhere, null),
            (plugin.Kind, plugin.AlwaysThere, plugin.Label.Sends, plugin.Label.NotHeld)
        );
        Assert.Equal(["scan.trivy"], plugin.Label.Starts.Single().Rows);
        var says = plugin.Label.Says;
        Assert.Equal(["docker.holes"], says.Probes);
        Assert.Equal(["R-HOLE-01"], says.Rules);
        Assert.Equal([typeof(ImageHolesData)], says.Data);
        Assert.Empty(says.Files);
        Assert.Equal(["docker", "scanner", "list", "java"], plugin.Label.Needs.Select(n => n.Key));
        Assert.Equal(
            [("program", AskKind.File, "trivy"), ("list", AskKind.Folder, null), ("limit", AskKind.Seconds, null)],
            plugin.Label.Asks.Select(a => (a.Id, a.Kind, a.Called))
        );
        Assert.Equal((30, 480, 120), plugin.Label.Asks[^1] is var a ? (a.Least, a.Most, a.Usual) : default);
        Assert.Equal(ImageHoles.ForAll.TotalSeconds, plugin.Label.Asks[^1].Most); // more than that for one image would do nothing
        Assert.Equal(["java"], plugin.Label.Options);
    }

    [Fact]
    public async Task TheProbeCanStartTheTrivyRowAndNothingElse()
    {
        var runner = _trivy.Runner();
        Assert.Equal(RunOutcome.NotAllowed, (await runner.RunAsync(new CommandId("df.all"), Ct)).Outcome);
        Assert.Equal(
            RunOutcome.Ok,
            (
                await ((IScanRunner)runner).ScanAsync(
                    ScanTable.All.Single(),
                    new ScanCall(_trivy.Program, _trivy.Lists, null, [], TimeSpan.FromSeconds(30)),
                    Ct
                )
            ).Outcome
        );
    }

    // ---- turning it on ----

    /// <summary>The page says to look at the label first, with trivy and its lists just loaded. Nothing went wrong then.</summary>
    [Fact]
    public async Task WhatNobodyNamedIsNotMissing()
    {
        const string both = "the program trivy; its list of known holes (db/trivy.db)";
        async Task<string[]> Rows()
        {
            var r = await Senn("plugin", "show", The.Name);
            Assert.Equal((0, ""), (r.Code, r.Errors));
            // Docker is not named by anybody, and the machine of this test may have none.
            return
            [
                .. r
                    .Lines.Where(l => Regex.IsMatch(l, "^(Missing|Not named yet):") && l != "Missing:   Docker")
                    .Select(l => l.Replace("Missing:   Docker; ", "Missing:   ")),
            ];
        }
        Assert.Equal(["Not named yet: " + both], await Rows());

        await On();
        Assert.Empty(await Rows());
        _trivy.RemoveList("db/trivy.db");
        Assert.Equal(["Missing:   its list of known holes (db/trivy.db)"], await Rows());

        await Senn("plugin", "off", The.Name);
        Assert.Equal(["Not named yet: " + both], await Rows());
    }

    /// <summary>
    /// What was named is asked first for its name and its kind, and only then whose it is. So nobody is given a command for
    /// a file that the scanner never was: the settings of a service, or a program of the system.
    /// </summary>
    [Fact]
    public async Task AWrongPathIsSaidAndHasNoCommand()
    {
        using var ours = TempTree.OnlyOurs();
        string Open(string name)
        {
            var file = ours.Add(name, "text", (UnixFileMode)(name.StartsWith("etc/") ? 0b110_000_000 : 0b111_101_101));
            Give(file);
            return file;
        }
        string Link(string name, string to)
        {
            var link = Path.Combine(ours.Root, name);
            Directory.CreateDirectory(Path.GetDirectoryName(link)!);
            File.CreateSymbolicLink(link, to);
            return link;
        }
        async Task Says(string says, string program, string list)
        {
            var r = await Senn("plugin", "on", The.Name, "--program", program, "--list", list);
            Assert.Equal((2, ""), (r.Code, r.Out));
            Assert.Contains(says, r.Errors);
            Assert.EndsWith(" Nothing was changed.\n", r.Errors);
            Assert.DoesNotContain("`", r.Errors);
            Assert.DoesNotMatch("chown|chmod", r.Errors);
            Assert.Null(Choice);
        }
        const string name = "--program must be the path of a file with the name trivy.";
        var (at, conf) = (Open("usr/at"), Open("etc/svc.conf"));
        var before = new[] { at, conf }.Select(f => FileStat.Behind(f)).ToList();
        await Says(name, at, _trivy.Lists);
        await Says(name, conf, conf);
        await Says(name, ours.Root, _trivy.Lists); // a folder
        await Says(name, Link("bin/at", _trivy.Program), _trivy.Lists); // the file would be the right one
        await Says($"There is no folder {conf}.", _trivy.Program, conf);
        var folder = Directory.CreateDirectory(Path.Combine(ours.Root, "folder/trivy")).FullName;
        Give(folder);
        await Says($"There is no file {folder}.", folder, _trivy.Lists);
        // The name fits, and we could start it. But the file has another name, and what it is we cannot tell.
        await Says($"a link on the way leads to {at}, which ", Link("bin/trivy", at), _trivy.Lists);
        await Says(" is no program: nobody has the right to run it.", Open("etc/trivy"), _trivy.Lists);
        await Says("it is a link that leads nowhere.", Link("dead/trivy", ours.Root + "/none"), _trivy.Lists);
        await Says($"There is no file {ours.Root}/trivy.", ours.Root + "/trivy", _trivy.Lists);
        Assert.Equal(before, new[] { at, conf }.Select(f => FileStat.Behind(f)));
        Assert.Empty(_trivy.Calls);
    }

    /// <summary>
    /// Somebody else could have changed it, so it has to be loaded anew. Turning it on says so and names the page, and so do
    /// the list of plugins, try and a visit.
    /// </summary>
    [Fact]
    public async Task AScannerThatOthersCouldChangeIsToBeLoadedAnew()
    {
        await On();
        File.SetUnixFileMode(_trivy.Program, (UnixFileMode)0b111_101_101);
        Give(_trivy.Program);
        var way = World.WayOutForItself + " The page docs/known-holes.md of Senn has the commands.";
        foreach (
            var said in new[]
            {
                (await On()).Errors,
                (await Senn("plugins")).Errors,
                (await Senn("plugin", "try", The.Name)).Errors,
                string.Join(' ', (await Senn("checkup")).Out.Split('\n')),
            }
        )
        {
            Assert.Contains(way, said);
            Assert.DoesNotMatch("chown|chmod", said);
        }

        Assert.Empty(_trivy.Scans);
    }

    /// <summary>To another account, which only root can. Else to everybody.</summary>
    private static void Give(string path)
    {
        if (!Environment.IsPrivilegedProcess)
        {
            File.SetUnixFileMode(path, File.GetUnixFileMode(path) | UnixFileMode.OtherWrite);
            return;
        }

        using var chown = Process.Start("chown", ["1001:1001", path]);
        chown.WaitForExit();
        Assert.Equal(0, chown.ExitCode);
    }

    [Fact]
    public async Task TurningOnKeepsTheShaAndSaysWhatItFound()
    {
        var r = await On();
        Assert.Equal((0, ""), (r.Code, r.Errors));
        Assert.StartsWith("known-holes is on, from the next visit on. ", r.Lines[0]);
        Assert.Contains("Found:     trivy 0.77.0. The list of known holes is 2 days old.", r.Lines);
        Assert.DoesNotContain("Java is", r.Out);
        Assert.Equal(
            "sha256:" + Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(_trivy.Program))),
            Choice!.Kept["program_sha256"]
        );
        Assert.Single(_trivy.Calls);
        Assert.Empty(_trivy.Scans);
        Assert.Contains("\"scan.trivy\"", File.ReadAllText(Path.Combine(_trivy.Data, "plugin-try.jsonl")));

        r = await On("--java", "--limit", "300");
        Assert.Contains(
            "Found:     trivy 0.77.0. The list of known holes is 2 days old. The one for Java is 5 days old.",
            r.Lines
        );
        Assert.Equal(("java", "300"), (Assert.Single(Choice!.Options), Choice.Values["limit"]));
        _trivy.RemoveList("java-db/trivy-java.db");
        r = await On("--java");
        Assert.Contains(
            "Found:     trivy 0.77.0. The list of known holes is 2 days old. The one for Java is not there, so we do not look into Java archives.",
            r.Lines
        );
        Assert.Contains(r.Lines, l => l.StartsWith("Missing:") && l.Contains("second list"));
    }

    /// <summary>Nothing that anybody typed differs from the first time. Only what the plugin keeps does, and that has to be saved too.</summary>
    [Fact]
    public async Task TurningOnAgainAfterAnUpdateTakesTheNewFile()
    {
        await On();
        var before = Choice!;
        File.AppendAllText(_trivy.Program, "\n# a newer one\n");
        await Senn("checkup");
        Assert.Equal(
            (
                Sight.NotAllowed,
                "we looked into no image, because the scanner for known holes (trivy) is not the file you set up any more"
            ),
            (Its.Sight, Its.Why)
        );

        Assert.StartsWith("known-holes is on, from the next visit on. ", (await On()).Lines[0]);
        Assert.Equal(before.Options, Choice!.Options);
        Assert.Equal(before.Values, Choice.Values);
        Assert.NotEqual(before.Kept["program_sha256"], Choice.Kept["program_sha256"]);
        await Senn("checkup");
        Assert.Equal(Sight.Seen, Its.Sight);
        Assert.Equal(FindingRecord.New, Finding.StatusId);
    }

    /// <summary>We take a newer one, and say that what we know about its ways comes from another.</summary>
    [Theory]
    [InlineData("0.77.0", "")]
    [InlineData("0.77.1", " We watched 0.77.0 at work, and not this version.")]
    [InlineData("1.0.0", " We watched 0.77.0 at work, and not this version.")]
    public async Task AVersionWeDidNotWatchIsSaid(string version, string more)
    {
        _trivy.SaysVersion(version, 2);
        Assert.Contains(
            $"Found:     trivy {version}.{more} The list of known holes is 2 days old.",
            (await On()).Lines
        );
        Assert.Equal(
            $"trivy {version}.{more} The list of known holes is 2 days old.\n",
            (await Senn("plugin", "try", The.Name)).Out
        );
    }

    [Fact]
    public async Task MoreSecondsThanAllImagesGetAreRefused()
    {
        Assert.Equal(0, (await On("--limit", "480")).Code);
        var r = await On("--limit", "481");
        Assert.Equal(2, r.Code);
        Assert.Contains("from 30 to 480", r.Errors);
        Assert.Equal("480", Choice!.Values["limit"]);
    }

    [Fact]
    public async Task TurningOnWithoutAListSaysWhatIsYoursToDo()
    {
        _trivy.SaysVersion("0.77.0", null);
        _trivy.RemoveList("db/trivy.db");
        var r = await On();
        Assert.Equal((0, ""), (r.Code, r.Errors)); // it can be there tomorrow
        Assert.Contains(
            "Found:     trivy 0.77.0. It has no list of known holes yet. Loading it is yours to do: we download nothing.",
            r.Lines
        );
    }

    [Fact]
    public async Task TurningOnATooOldScannerIsRefused()
    {
        _trivy.SaysVersion("0.76.0", 1);
        var r = await On();
        Assert.Equal(
            (
                2,
                "",
                "We did not turn on known-holes: the scanner for known holes (trivy) is older than the oldest we can read (0.77.0). Nothing was changed.\n"
            ),
            (r.Code, r.Out, r.Errors)
        );
        Assert.Null(Choice);
    }

    [Fact]
    public async Task TryAsksForTheVersionAndScansNothing()
    {
        var r = await Senn("plugin", "try", The.Name);
        Assert.Equal(
            (2, "", "known-holes is not on, so there is nothing to try. Nothing was changed.\n"),
            (r.Code, r.Out, r.Errors)
        );
        Assert.Empty(_trivy.Calls);
        await On();
        var before = File.ReadAllText(Path.Combine(_trivy.Data, "plugins.json"));
        r = await Senn("plugin", "try", The.Name);
        Assert.Equal((0, "trivy 0.77.0. The list of known holes is 2 days old.\n", ""), (r.Code, r.Out, r.Errors));
        Assert.Equal((2, 0), (_trivy.Calls.Length, _trivy.Scans.Length));
        Assert.Equal(before, File.ReadAllText(Path.Combine(_trivy.Data, "plugins.json")));

        File.AppendAllText(_trivy.Program, "\n# another\n");
        r = await Senn("plugin", "try", The.Name);
        Assert.Equal(
            (
                1,
                "",
                "We tried known-holes: the scanner for known holes (trivy) is not the file you set up any more. If you changed it, type on the server: senn plugin on known-holes, with --program and --list.\n"
            ),
            (r.Code, r.Out, r.Errors)
        );
        Assert.Equal(2, _trivy.Calls.Length);
        Assert.Equal(0, (await On()).Code); // and that is the way out
    }

    [Fact]
    public async Task ShowSaysWhetherJavaIsOnAndStartsNothing()
    {
        Assert.Contains("--java     off: ", (await Senn("plugin", "show", The.Name)).Out);
        await On("--java");
        var (calls, r) = (_trivy.Calls.Length, await Senn("plugin", "show", The.Name));
        Assert.Contains("--java     on: ", r.Out);
        Assert.InRange(r.Lines.Length, 8, 12);
        Assert.Equal(calls, _trivy.Calls.Length);
    }

    // ---- visits ----

    /// <summary>What is in the folder of the lists gets the same words as the folder: the full path, who, and what is always right.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("db")]
    [InlineData("db/trivy.db")]
    [InlineData("db/metadata.json")]
    [InlineData("java-db")]
    [InlineData("java-db/trivy-java.db")]
    public async Task AListThatOthersCanChangeIsNamedWithItsPath(string which)
    {
        await On();
        var path = Path.Combine(_trivy.Lists, which).TrimEnd('/');
        File.SetUnixFileMode(path, File.GetUnixFileMode(path) | UnixFileMode.OtherWrite);
        var words = $"{path}: it can be changed by everybody. " + World.WayOutForLists;
        var note = (await Senn("checkup")).Out;
        Assert.Contains(words, note);
        Assert.DoesNotContain("we do not use the lists", note);
        Assert.DoesNotContain("chmod", note);
        Assert.Empty(_trivy.Scans);
        // The list of plugins and turning it on again say the same.
        Assert.Contains(words, (await Senn("plugins")).Errors);
        var again = await On();
        Assert.NotEqual(0, again.Code);
        Assert.Contains($"We cannot use {words}", again.Errors);

        File.SetUnixFileMode(path, File.GetUnixFileMode(path) & ~UnixFileMode.OtherWrite);
        await Senn("checkup");
        Assert.Single(_trivy.Scans);
    }

    [Fact]
    public async Task TurnedOffNothingIsStarted()
    {
        await Senn("checkup");
        Assert.Empty(_trivy.Calls);
        Assert.Equal(Sight.Off, Its.Sight);
        await On();
        await Senn("checkup");
        Assert.Equal((Sight.Seen, 1), (Its.Sight, _trivy.Scans.Length));
        Assert.Contains(
            Image(1),
            File.ReadAllText(Path.Combine(_trivy.Data, "visits", Store.LastVisit()!, "trail.jsonl"))
        );
        await Senn("plugin", "off", The.Name);
        var calls = _trivy.Calls.Length;
        await Senn("checkup");
        Assert.Equal((Sight.Off, calls), (Its.Sight, _trivy.Calls.Length));
    }

    /// <summary>One line of the note is about every container of the image.</summary>
    [Theory]
    [InlineData(1, "It may have changed.")]
    [InlineData(2, "They may have changed.")]
    public async Task TurnedOffItSaysSoOfOneAndOfSeveral(int containers, string end)
    {
        _docker = Build.Docker([.. new[] { "shop", "mail" }.Take(containers).Select(c => Uses(c, 1))]);
        await On();
        await Senn("checkup");
        await Senn("plugin", "off", The.Name);
        var note = (await Senn("checkup")).Out;
        Assert.Contains(
            $"   Not checked, because it is off (plugin known-holes). {end}\n",
            CheckupTests.Section(note, "Yours to decide")
        );
    }

    [Fact]
    public async Task TurnedOffAndOnAgainItsFindingsAndAnswersHold()
    {
        await On();
        await Senn("checkup");
        var id = Finding.FindingInfo.Uid;
        Assert.Equal(
            0,
            (await AnswerCommandTests.Cli(_trivy.Data, FixedClock.Now.AddMinutes(90), ["answer", id, "intended"])).Code
        );
        foreach (var on in new[] { false, true, false, true })
        {
            await (on ? On() : Senn("plugin", "off", The.Name));
            Assert.Contains("new: 0, gone: 0, ", (await Senn("checkup")).Out);
            Assert.Equal(
                (id, FindingRecord.Answered, on ? null : "not checked, because it is off (plugin known-holes)"),
                (Finding.FindingInfo.Uid, Finding.StatusId, Finding.StatusDetail)
            );
        }
    }

    [Fact]
    public async Task AnImageWeDidNotGetToKeepsItsFinding()
    {
        await On();
        await Senn("checkup");
        _trivy.Before(Image(1), "exit 1");
        for (var i = 0; i < 3; i++)
        {
            var note = (await Senn("checkup")).Out;
            Assert.Equal(
                (
                    FindingRecord.StillThere,
                    "the image of shop: we did not look into it, because the scanner for known holes (trivy) ended with an error"
                ),
                (Finding.StatusId, Finding.StatusDetail!.Replace("not checked this time: ", ""))
            );
            Assert.Contains(
                "The image of shop: we did not look into it, because the scanner for known holes (trivy) ended with an error.",
                CheckupTests.Section(note, "What we could not see")
            );
        }
        _trivy.Before(Image(1), "");
        _trivy.Finds(Image(1));
        await Senn("checkup");
        Assert.Equal(FindingRecord.Gone, Finding.StatusId); // looked at, and not found
    }

    [Fact]
    public async Task AStoppedContainerKeepsItsFindingAndTheAnswer()
    {
        await On();
        await Senn("checkup");
        var id = Finding.FindingInfo.Uid;
        Assert.Equal(
            0,
            (await AnswerCommandTests.Cli(_trivy.Data, FixedClock.Now.AddMinutes(90), ["answer", id, "intended"])).Code
        );
        foreach (var state in new[] { "exited", "exited", "running", "exited", "running" })
        {
            _docker = Build.Docker(Uses("shop", 1, state: state));
            Assert.Contains("new: 0, gone: 0, ", (await Senn("checkup")).Out);
            Assert.Equal(
                (
                    id,
                    FindingRecord.Answered,
                    state == "running"
                        ? null
                        : "not checked this time: the image of shop: we skip containers that are not running"
                ),
                (Finding.FindingInfo.Uid, Finding.StatusId, Finding.StatusDetail)
            );
        }
        _docker = Build.Docker(Uses("another", 1));
        await Senn("checkup");
        Assert.Contains(Store.Load().Values, r => r.FindingInfo.Uid == id && r.StatusId == FindingRecord.Gone); // now it is gone
    }

    /// <summary>With the command itself: it has to look up what the last weekly note saw.</summary>
    [Fact]
    public async Task WhatStaysTheSameIsInTheFirstWeeklyNoteOnly()
    {
        await On();
        Assert.Contains("Java archives in the images", (await Senn("weekly")).Out);
        await Senn("checkup");
        var note = CheckupTests.Section((await Senn("weekly")).Out, "What we could not see");
        Assert.DoesNotContain("Java archives", note);
        Assert.Contains("1 more in the full note", note);
    }

    [Fact]
    public async Task AnOldListIsSaidAndNothingIsTakenAsGone()
    {
        await On();
        await Senn("checkup");
        _trivy.SaysVersion("0.77.0", 90);
        _trivy.Finds(Image(1)); // with an old list it finds nothing any more
        var note = (await Senn("checkup")).Out;
        Assert.Contains(
            "the scanner's list of known holes is 90 days old",
            CheckupTests.Section(note, "What we could not see")
        );
        Assert.Equal(FindingRecord.StillThere, Finding.StatusId);
        Assert.Contains("90 days old", Finding.StatusDetail);
    }

    /// <summary>The first visit after the update, and the first one after turning it on, on a server without Docker.</summary>
    [Fact]
    public async Task AFirstVisitAfterTheUpdateDoesNotCryBlind()
    {
        _docker = [Build.Blind("docker", Sight.NotPresent, "there is no Docker here")];
        await Senn("checkup");
        await On();
        Assert.DoesNotContain("Areas we could not see", (await Senn("checkup")).Out);
        Assert.Equal((Sight.NotPresent, null), (Its.Sight, Its.OwnSight));

        // With something found before, one visit without Docker is still no proof that it is gone.
        _docker = Build.Docker(Uses("shop", 1));
        await Senn("checkup");
        _docker = [Build.Blind("docker", Sight.NotPresent, "there is no Docker here")];
        await Senn("checkup");
        Assert.Equal((Sight.Failed, Sight.NotPresent), (Its.Sight, Its.OwnSight));
        Assert.Equal(FindingRecord.StillThere, Finding.StatusId);
    }

    /// <summary>The same commands, and the same note as from a Senn that does not have the plugin.</summary>
    [Fact]
    public async Task WithThePluginOffAVisitIsWhatItWasBefore()
    {
        IReadOnlyList<Plugin> before = [.. PluginList.All.Where(p => p.Name != The.Name)];
        foreach (var command in new[] { "checkup", "weekly", "checkup", "weekly" })
        {
            async Task<(string Note, string Asked, string Errors)> Visit(
                string data,
                IReadOnlyList<Plugin> plugins,
                bool with
            )
            {
                var (output, errors, runner) = (new StringWriter(), new StringWriter(), CheckupTests.FullRunner());
                await Program.RunAsync(
                    [command, "--data", data, "--root", _tree.Root, "--docker-socket", TestProbes.NoSocket],
                    output,
                    errors,
                    (_, _) => runner,
                    new FixedClock(FixedClock.Now.AddHours(_visits)),
                    [.. TestProbes.With(TestProbes.NoDial).Where(p => with || p.Id != The.Probe)],
                    Ct,
                    plugins: plugins
                );
                return (output.ToString().Replace(data, "DATA"), string.Join(' ', runner.Asked), errors.ToString());
            }
            Assert.Equal(
                await Visit(_trivy.Data + "-1", before, with: false),
                await Visit(_trivy.Data + "-2", PluginList.All, with: true)
            );
            _visits++;
        }
    }

    [Fact]
    public async Task WhatTheScannerSaysLeavesNoTrace()
    {
        _trivy.Finds(Image(1), Fixture.Text("scan/answer.json").Replace("IMAGE", Image(1)));
        await On();
        var notes = (await Senn("checkup")).Out + (await Senn("weekly")).Out;
        Assert.Contains(
            "CVE-2029-1111",
            File.ReadAllText(Path.Combine(_trivy.Data, "visits", Store.LastVisit()!, "observations.json"))
        );
        string[] all =
        [
            notes,
            .. Directory.EnumerateFiles(_trivy.Data, "*", SearchOption.AllDirectories).Select(File.ReadAllText),
        ];
        Assert.True(all.Length > 8);
        Canary.AssertNone(all);
        Assert.All(all, text =>
            Assert.All(["a-title", "a-link", "a-description", "a-word-on-stderr", "DB_PASSWORD"], word =>
                Assert.DoesNotContain(word, text)
            )
        );
    }

    /// <summary>One plugin, one folder. The core names it only in the lists that everybody uses.</summary>
    [Fact]
    public void TheCoreNamesThePluginOnlyWhereTheListsNeedIt() =>
        Assert.Equal(
            [
                "Plugins/PluginList.cs",
                "Notes/NoteRenderer.cs",
                "Notes/Order.cs", // one line per image
                "Notes/ViewImages.cs", // a row of the page has the numbers of its image, and why there may be more
                "Probes/Probe.cs",
                "Rules/ReachFacts.cs", // its findings are the ones that a way in makes worse
                "Rules/RuleTable.cs",
                "Run/ScanTable.cs",
            ],
            Sources
                .All()
                .Where(s =>
                    !s.Name.StartsWith("Plugins/KnownHoles/")
                    && Regex.IsMatch(s.Text, "KnownHoles|ImageHoles|HolesRule|Trivy|trivy|known-holes")
                )
                .Select(s => s.Name)
                .OrderBy(n => n != "Plugins/PluginList.cs")
                .ThenBy(n => n, StringComparer.Ordinal)
        );

    [Theory]
    [InlineData(-30, "less than a day")]
    [InlineData(0, "less than a day")]
    [InlineData(23.9, "less than a day")]
    [InlineData(24, "1 day")]
    [InlineData(47.9, "1 day")]
    [InlineData(48, "2 days")]
    public void TheAgeOfAListIsSaidAsAPersonWould(double hours, string words) =>
        Assert.Equal(words, The.Days(TimeSpan.FromHours(hours)));
}
