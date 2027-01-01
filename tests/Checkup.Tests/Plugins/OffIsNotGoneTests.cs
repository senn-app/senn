using System.Text.RegularExpressions;
using Checkup.Notes;
using Checkup.Plugins;
using Checkup.Probes;
using Checkup.Reach;
using Checkup.Records;
using Checkup.Rules;
using Checkup.Run;
using Checkup.Tests.Support;

namespace Checkup.Tests.Plugins;

/// <summary>Turning a plugin off is no news about the server: what it found is neither gone nor new.</summary>
public sealed class OffIsNotGoneTests : IDisposable
{
    private const string Off = "not checked, because it is off (plugin made-up-look)";
    private readonly TempTree _tree = CheckupTests.FullTree(),
        _ours = TempTree.OnlyOurs();
    private string Data => Path.Combine(_ours.Root, "data");
    private int _visits;

    private const string Fix = "To use another file or folder, turn the plugin on again with that one.";

    /// <summary>What is always right for a folder that others can change.</summary>
    private static string Move => World.WayOut;

    public void Dispose()
    {
        _tree.Dispose();
        _ours.Dispose();
    }

    private sealed record Seen(string Note, string Errors, FakeRunner Runner);

    /// <summary>Each visit is an hour after the one before.</summary>
    private async Task<Seen> Visit(
        string command = "checkup",
        string? data = null,
        IReadOnlyList<Plugin>? plugins = null,
        IReadOnlyList<IProbe>? probes = null
    )
    {
        var (output, errors, runner) = (
            new StringWriter(),
            new StringWriter(),
            MadeUpServer
                .NoPort()
                .With(
                    "pro.reboot",
                    FakeRunner.Result(RunOutcome.Ok, Fixture.Text("host/pro_reboot.json").Replace("\"no\"", "\"yes\""))
                )
        );
        Assert.Equal(
            0,
            await Program.RunAsync(
                [command, "--data", data ?? Data, "--root", _tree.Root, "--docker-socket", TestProbes.NoSocket],
                output,
                errors,
                (_, _) => runner,
                new FixedClock(FixedClock.Now.AddHours(_visits++)),
                probes ?? TestProbes.With(TestProbes.NoDial),
                TestContext.Current.CancellationToken,
                plugins: plugins ?? MadeUpPlugins.WithLook
            )
        );
        return new Seen(output.ToString(), errors.ToString(), runner);
    }

    private void TurnOn() =>
        new RecordStore(Data).SavePluginSettings(
            PluginSettings.None.With(
                MadeUpPlugins.Name,
                new([], new Dictionary<string, string> { ["program"] = "/a", ["lists"] = "/b" })
            )
        );

    private void TurnOff() => new RecordStore(Data).SavePluginSettings(PluginSettings.None);

    private List<FindingRecord> Its() =>
        [
            .. new RecordStore(Data)
                .Load()
                .Values.Where(r => MadeUpPlugins.Rules.Contains(r.FindingInfo.Analytic.Uid))
                .OrderBy(r => r.FindingInfo.Uid),
        ];

    private Observation[] Observations() =>
        [.. new RecordStore(Data).ReadObservations(new RecordStore(Data).LastVisit()!)];

    [Fact]
    public async Task TurnedOffItsProbeDoesNotRunAndNothingIsStarted()
    {
        TurnOn();
        Assert.Contains("pro.updates", (await Visit()).Runner.Asked);
        TurnOff();
        var r = await Visit();
        Assert.DoesNotContain(r.Runner.Asked, a => a.StartsWith("pro.") || a.StartsWith("apt."));
        Assert.Contains("ss.tcp", r.Runner.Asked);
        var seen = Observations().Single(o => o.Probe == MadeUpPlugins.Probe);
        Assert.Equal((Sight.Off, null), (seen.Sight, seen.Data));
        Assert.Equal(MadeUpPlugins.Rules, seen.Gaps.Single().Rules);
        Assert.Equal(TestProbes.With(TestProbes.NoDial).Select(p => p.Id), Observations().Select(o => o.Probe));
    }

    [Fact]
    public async Task TurnedOffItsFindingsStayOpen()
    {
        TurnOn();
        await Visit();
        var before = Its();
        Assert.NotEmpty(before);
        TurnOff();
        await Visit();
        var after = Its();
        Assert.Equal(
            before.Select(r => (r.FindingInfo.Uid, r.FindingInfo.FirstSeenTime, r.FindingInfo.LastSeenTime)),
            after.Select(r => (r.FindingInfo.Uid, r.FindingInfo.FirstSeenTime, r.FindingInfo.LastSeenTime))
        );
        Assert.All(after, r => Assert.Equal((FindingRecord.StillThere, Off), (r.StatusId, r.StatusDetail)));
    }

    [Fact]
    public async Task TurnedOffTheOwnersAnswerStays()
    {
        TurnOn();
        await Visit();
        var id = Its()[0].FindingInfo.Uid;
        Assert.Equal(
            0,
            (await AnswerCommandTests.Cli(Data, FixedClock.Now.AddMinutes(5), ["answer", id, "intended"])).Code
        );
        TurnOff();
        await Visit();
        await Visit("weekly");
        Assert.True(File.Exists(Path.Combine(Data, "answers", id + ".json")));
        Assert.False(Directory.Exists(Path.Combine(Data, "answers/past")));
        Assert.Equal(
            (FindingRecord.Answered, true),
            Its().Where(r => r.FindingInfo.Uid == id).Select(r => (r.StatusId, r.Unmapped.Ours.Answer!.Holds)).Single()
        );
    }

    [Theory]
    [InlineData("checkup")]
    [InlineData("weekly")]
    public async Task TurnedOffAndOnAgainNothingIsGoneOrNew(string command)
    {
        TurnOn();
        await Visit("weekly");
        var before = Its();
        var id = before[0].FindingInfo.Uid;
        await AnswerCommandTests.Cli(Data, FixedClock.Now.AddMinutes(5), ["answer", id, "intended"]);
        for (var i = 0; i < 4; i++)
        {
            if (i % 2 == 0)
            {
                TurnOff();
            }
            else
            {
                TurnOn();
            }

            var note = (await Visit(command)).Note;
            if (command == "checkup")
            {
                Assert.Contains("new: 0, gone: 0, ", note);
            }
            else
            {
                Assert.Contains("New since the last weekly note: 0. Gone: 0. Asked again: 0.", note);
            }

            Assert.Equal(
                before.Select(r => (r.FindingInfo.Uid, r.FindingInfo.FirstSeenTime)),
                Its().Select(r => (r.FindingInfo.Uid, r.FindingInfo.FirstSeenTime))
            );
            Assert.All(Its(), r => Assert.Equal(i % 2 == 0 ? Off : null, r.StatusDetail));
            Assert.Equal([id], Its().Where(r => r.StatusId == FindingRecord.Answered).Select(r => r.FindingInfo.Uid));
        }
    }

    /// <summary>One record of a rule that is in no table would make the findings of the whole visit unreadable.</summary>
    [Fact]
    public async Task RecordsOfAPluginThatIsOffAreStillWhole()
    {
        TurnOn();
        await Visit();
        TurnOff();
        await Visit();
        var store = new RecordStore(Data);
        var found = store.LoadFindings(store.LastVisit()!);
        Assert.NotNull(found);
        Assert.Equal(
            Its().Select(r => r.FindingInfo.Uid),
            found
                .Where(r => MadeUpPlugins.Rules.Contains(r.FindingInfo.Analytic.Uid))
                .Select(r => r.FindingInfo.Uid)
                .Order()
        );
        Assert.Equal(found.Count, store.Load().Values.Count(r => r.StatusId != FindingRecord.Gone));
        Assert.Equal(0, store.Damaged);
    }

    /// <summary>A rule may rest on what another probe saw. It is the plugin's all the same.</summary>
    [Fact]
    public void ARuleOfAPluginThatIsOffIsNotCheckedAsAWhole()
    {
        var elsewhere = Build.Record(
            "R-UPD-01",
            "system/packages",
            "docker",
            Build.Earlier,
            "found with the help of another probe"
        );
        var others = Build.Record("R-HOUSE-01", "disk//", "host.basics", Build.Earlier, "not of the plugin");
        var off = CheckupCommand.IsOff(
            MadeUpPlugins.Look,
            MadeUpPlugins.Probe,
            new Switches(PluginSettings.None, null),
            Build.Now
        );
        var (found, notChecked) = Checker.Run([off, .. Build.Basics(), .. Build.Docker()], Build.Now);
        var merged = Lifecycle.Merge(
            new[] { elsewhere, others }.ToDictionary(r => r.FindingInfo.Uid),
            found,
            notChecked,
            Build.Now
        );
        Assert.Equal(
            (FindingRecord.StillThere, Off),
            merged
                .Where(r => r.FindingInfo.Uid == elsewhere.FindingInfo.Uid)
                .Select(r => (r.StatusId, r.StatusDetail))
                .Single()
        );
        Assert.Equal(FindingRecord.Gone, merged.Single(r => r.FindingInfo.Uid == others.FindingInfo.Uid).StatusId);
    }

    [Fact]
    public async Task AnOpenFindingOfAPluginThatIsOffSaysNotCheckedBecauseItIsOff()
    {
        TurnOn();
        await Visit();
        TurnOff();
        var note = (await Visit()).Note;
        Assert.Contains(
            "   Not checked, because it is off (plugin made-up-look). It may have changed.\n",
            CheckupTests.Section(note, "Yours to decide") + CheckupTests.Section(note, "What we would do")
        );
        Assert.DoesNotContain("not checked this time: not checked", note);
        Assert.DoesNotContain("made-up-look", CheckupTests.Section(note, "What we could not see"));
    }

    /// <summary>The same note as from a Senn that does not have the plugin at all.</summary>
    [Fact]
    public async Task WithNoOpenFindingAPluginThatIsOffLeavesNoWordInTheNote()
    {
        var without = TestProbes.With(TestProbes.NoDial).Where(p => p.Id != MadeUpPlugins.Probe).ToArray();
        var other = Path.Combine(_ours.Root, "data-of-another");
        foreach (var command in new[] { "checkup", "checkup", "weekly", "weekly" })
        {
            var off = await Visit(command);
            _visits--;
            var none = await Visit(command, other, PluginList.All, without);
            Assert.Equal(none.Note.Replace(other, Data), off.Note);
            Assert.Equal("", off.Errors);
        }
    }

    [Fact]
    public async Task OffIsNotCountedAsABlindSpot()
    {
        static string Opening(string note) => note.Split("\n## ")[0];
        TurnOn();
        var on = Opening((await Visit()).Note);
        TurnOff();
        var off = Opening((await Visit()).Note);
        static int Areas(string text) =>
            int.Parse(System.Text.RegularExpressions.Regex.Match(text, @"We looked at (\d+) areas").Groups[1].Value);
        Assert.Equal(Areas(on) - 1, Areas(off));
        Assert.DoesNotContain("Areas we could not see", on + off);
        Assert.Equal(on.TrimEnd().Split('\n')[^1], off.TrimEnd().Split('\n')[^1]);
        Assert.False(Checker.CouldNotSee(Observations().Single(o => o.Probe == MadeUpPlugins.Probe)));
        Assert.DoesNotContain(new RecordStore(Data).Load().Values, r =>
            r.FindingInfo.Analytic.Uid == "R-BLIND-01" && r.Resources[0].Uid.EndsWith(MadeUpPlugins.Probe)
        );
    }

    [Fact]
    public async Task TheWeeklyNoteDoesNotNameWhatIsOff()
    {
        TurnOn();
        await Visit("weekly");
        TurnOff();
        var note = (await Visit("weekly")).Note;
        Assert.DoesNotContain("made-up-look", note);
        Assert.DoesNotContain("is off", note);
        Assert.DoesNotContain("everything it looks at", note, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("(not checked this time)", note); // as today, and it is true
    }

    [Fact]
    public async Task ARuleOnALabelIsInTheTableWhateverTheSettingsSay()
    {
        foreach (
            var change in new[] { TurnOff, TurnOn, () => File.WriteAllText(Path.Combine(Data, "plugins.json"), "{") }
        )
        {
            change();
            await Visit();
            Assert.All(MadeUpPlugins.Rules, id => Assert.Contains(RuleTable.All, r => r.Id == id));
            Assert.Contains(ProbeList.All, p => p.Id == MadeUpPlugins.Probe);
        }
    }

    /// <summary>Settings we may not use are no wish of the owner. So this is said, in both notes and on the error output.</summary>
    [Theory]
    [InlineData("checkup")]
    [InlineData("weekly")]
    public async Task SettingsWeMayNotUseCloseNothing(string command)
    {
        TurnOn();
        await Visit("weekly");
        var before = Its();
        File.WriteAllText(Path.Combine(Data, "plugins.json"), "{");
        var r = await Visit(command);
        Assert.DoesNotContain("pro.updates", r.Runner.Asked);
        Assert.Equal(
            $"We cannot use {Data}/plugins.json: we cannot read it. So every plugin that you turned on is off. Turn it on again with \"senn plugin on\".\n",
            r.Errors
        );
        Assert.Contains(
            "We could not use plugins.json: we cannot read it. So no plugin that you turned on ran.",
            CheckupTests.Section(r.Note, "What we could not see")
        );
        Assert.DoesNotContain("every area we know", r.Note);
        Assert.Equal(before.Select(b => b.FindingInfo.Uid), Its().Select(b => b.FindingInfo.Uid));
        Assert.All(Its(), it =>
            Assert.Equal(
                (FindingRecord.StillThere, "not checked, because we could not use the settings (plugin made-up-look)"),
                (it.StatusId, it.StatusDetail)
            )
        );
    }

    /// <summary>For a scanner this is the program it starts. So we ask at every visit, and not only when it is turned on.</summary>
    [Theory]
    [InlineData("checkup")]
    [InlineData("weekly")]
    public async Task ANamedFileThatOthersCanChangeNowStopsThePlugin(string command)
    {
        using var open = TempTree.Open();
        var link = Path.Combine(_ours.Root, "link");
        File.CreateSymbolicLink(link, _ours.Add("asks"));
        new RecordStore(Data).SavePluginSettings(
            PluginSettings.None.With(
                MadeUpPlugins.Name,
                new([], new Dictionary<string, string> { ["program"] = link, ["lists"] = "/b" })
            )
        );
        var r = await Visit("weekly");
        Assert.Contains("pro.updates", r.Runner.Asked);
        Assert.Equal("", r.Errors);
        var before = Its();
        File.Delete(link);
        File.CreateSymbolicLink(link, open.Add("asks"));
        r = await Visit(command);
        Assert.DoesNotContain("pro.updates", r.Runner.Asked);
        Assert.Contains("ss.tcp", r.Runner.Asked);
        Assert.Equal(
            $"The plugin made-up-look does not run. We cannot use {link}: a link on the way leads to a place below /tmp, which can be changed by everybody. {Move} {Fix}\n",
            r.Errors
        );
        Assert.Contains(
            // A long path is cut in the weekly note, and in the full one a long line goes on in the next.
            $": a link on the way leads to a place below /tmp, which can be changed by everybody. {Move} {Fix}",
            Regex.Replace(CheckupTests.Section(r.Note, "What we could not see"), @"\n *", " ")
        );
        Assert.DoesNotContain("every area we know", r.Note);
        Assert.Equal(before.Select(b => b.FindingInfo.Uid), Its().Select(b => b.FindingInfo.Uid));
        Assert.All(Its(), it =>
            Assert.Equal(
                (
                    FindingRecord.StillThere,
                    "not checked, because we could not use the file or folder you gave it (plugin made-up-look)"
                ),
                (it.StatusId, it.StatusDetail)
            )
        );
        Assert.Contains(
            MadeUpPlugins.Name,
            new RecordStore(Data).LoadPluginSettings(MadeUpPlugins.WithLook).Settings.On.Keys
        ); // a visit never changes the settings

        File.Delete(link);
        File.CreateSymbolicLink(link, Path.Combine(_ours.Root, "asks"));
        Assert.Contains("pro.updates", (await Visit(command)).Runner.Asked);
    }

    /// <summary>
    /// Two of our openings say that we could look into every area. When a plugin did not run, that is not true, whatever
    /// else we saw or did not see.
    /// </summary>
    [Theory]
    [InlineData("nothing")]
    [InlineData("a tunnel")]
    [InlineData("a part")]
    [InlineData("an area")]
    public void TheOpeningNeverSaysEveryAreaWhenAPluginDidNotRun(string missing)
    {
        var listeners = Build.Seen(
            "host.listeners",
            new Listeners(missing == "a tunnel" ? [new("tcp", "127.0.0.1", 3000, "", "ngrok", 1)] : [], true)
        );
        Observation[] seen = missing switch
        {
            "a part" => [listeners with { Gaps = [new Gap("some ports", "a reason")] }],
            "an area" => [listeners, Build.Blind("docker", Sight.NotAllowed, "a reason")],
            _ => [listeners],
        };
        var (found, not) = Checker.Run(seen, Build.Now);
        var visit = new Visit(
            "v",
            "testhost",
            Build.Now,
            true,
            seen,
            found,
            not,
            ReachBuilder.Build(seen),
            "",
            default
        );
        static string Opening(Visit visit) => NoteRenderer.Render(visit).Split("\n## ")[0];
        const string open = "A plugin that you turned on did not run. Why is listed below.",
            unusable = "We could not use the settings of your plugins. What that means is listed below.";

        var fine = Opening(visit);
        Assert.Contains(
            missing switch
            {
                "nothing" => "\nWe could look into every area we know how to look at.\n",
                "an area" => "Areas we could not see: 1.",
                "a part" => "but into some only in part: 1.",
                _ => "We cannot see yet which ports",
            },
            fine
        );
        Assert.DoesNotContain(open, fine);
        foreach (
            var (opening, says) in new[]
            {
                (
                    Opening(
                        visit with
                        {
                            OpenPlugins = new Dictionary<string, OpenPath>
                            {
                                [MadeUpPlugins.Name] = new("/a/list", "plugin.open_itself"),
                            },
                        }
                    ),
                    open
                ),
                (Opening(visit with { UnusablePlugins = "plugin.unusable_damaged" }), unusable),
            }
        )
        {
            Assert.Contains(says, opening);
            Assert.DoesNotContain("every area", opening);
            Assert.Equal(missing == "an area", opening.Contains("Areas we could not see: 1."));
        }
    }

    /// <summary>A folder name can hold anything. In a note it is one short piece of plain text.</summary>
    [Fact]
    public void ThePathInTheNoteIsShortAndPlain()
    {
        Observation[] seen = [Build.Seen("host.listeners", new Listeners([], true))];
        var visit = new Visit("v", "testhost", Build.Now, true, seen, [], [], ReachBuilder.Build(seen), "", default)
        {
            OpenPlugins = new Dictionary<string, OpenPath>
            {
                [MadeUpPlugins.Name] = new(
                    "/a/<b>*c*/" + string.Concat(Enumerable.Repeat("long/", 100)),
                    "plugin.open_itself"
                ),
            },
        };
        var line = CheckupTests
            .Section(NoteRenderer.Render(visit), "What we could not see")
            .Split('\n')
            .Single(l => l.Contains("did not run"));
        Assert.Contains(@"We cannot use /a/&lt;b&gt;\*c\*/long/", line);
        Assert.InRange(line.Split("long/").Length - 1, 10, 40);
    }

    /// <summary>With nothing else that we could not see, a plugin that did not run is still no "nothing".</summary>
    [Fact]
    public void APluginThatDidNotRunIsNeverAllIsWell()
    {
        Observation[] seen = [Build.Seen("host.listeners", new Listeners([], true))];
        var (found, not) = Checker.Run(seen, Build.Now);
        string Note(Dictionary<string, OpenPath> open) =>
            NoteRenderer.Render(
                new Visit("v", "testhost", Build.Now, true, seen, found, not, ReachBuilder.Build(seen), "", default)
                {
                    OpenPlugins = open,
                }
            );
        const string well = "every area we know how to look at let us in";
        Assert.Contains(well, CheckupTests.Section(Note([]), "What we could not see"));
        var note = Note(new() { [MadeUpPlugins.Name] = new("/a/list", "plugin.open_itself") });
        Assert.DoesNotContain("every area we know", note);
        Assert.Contains("A plugin that you turned on did not run. Why is listed below.", note.Split("\n## ")[0]);
        Assert.Contains(
            "The plugin made-up-look did not run. We cannot use /a/list: others could change it, or a folder above it. "
                + Fix,
            CheckupTests.Section(note, "What we could not see")
        );
    }

    /// <summary>Each time the sentence is true for what the owner finds there.</summary>
    [Theory]
    [InlineData("itself", "it can be changed by everybody. {itself}")]
    [InlineData("above", "the folder {folder} above it can be changed by everybody. {way}")]
    [InlineData("link", "a link on the way leads to a place below /tmp, which can be changed by everybody. {way}")]
    [InlineData(
        "link above",
        "a link on the way leads to a place below /tmp, which can be changed by everybody. {way}"
    )]
    [InlineData("link here", "the folder {folder} above it can be changed by everybody. {way}")]
    [InlineData("nowhere", "it is a link that leads nowhere")]
    [InlineData("in circles", "it is a link that leads nowhere")]
    [InlineData("closed", "we may not look there")]
    [InlineData("in a closed folder", "we may not look there")]
    [InlineData(
        "a link beside it with a longer name",
        "a link on the way leads to {given}-really, which can be changed by everybody. {itself}"
    )]
    public async Task WhyWeCannotUseWhatItWasGivenIsTrue(string how, string why)
    {
        using var open = TempTree.Open();
        var given = Path.Combine(_ours.Root, "given");
        if (how == "itself")
        {
            _ours.Add("given");
            File.SetUnixFileMode(given, (UnixFileMode)0b111_110_110);
        }
        else if (how is "above" or "link here")
        {
            given = _ours.Add("wide/given", "", (UnixFileMode)0b111_000_000);
            if (how == "link here")
            {
                File.Move(given, given + "-really");
                File.CreateSymbolicLink(given, given + "-really");
            }
            File.SetUnixFileMode(Path.GetDirectoryName(given)!, (UnixFileMode)0b111_111_111);
        }
        else if (how == "a link beside it with a longer name")
        {
            var beside = Directory.CreateDirectory(given + "-really", (UnixFileMode)0b111_000_000).FullName;
            File.SetUnixFileMode(beside, (UnixFileMode)0b111_111_111);
            given = beside + "-too"; // it begins with the name of the open one, and is not below it
            Directory.CreateSymbolicLink(given, beside);
        }
        else if (how == "in a closed folder")
        {
            given = _ours.Add("closed/asks");
        }
        else if (how == "link above")
        {
            open.Add("asks");
            Directory.CreateSymbolicLink(given, open.Root);
            given += "/asks";
        }
        else
        {
            File.CreateSymbolicLink(
                given,
                how switch
                {
                    "link" => open.Add("asks"),
                    "closed" => _ours.Add("closed/asks"),
                    "in circles" => given,
                    _ => _ours.Root + "/none",
                }
            );
        }

        if (how.Contains("closed"))
        {
            TempTree.NotAsRoot();
            File.SetUnixFileMode(_ours.Root + "/closed", UnixFileMode.None);
        }

        new RecordStore(Data).SavePluginSettings(
            PluginSettings.None.With(
                MadeUpPlugins.Name,
                new([], new Dictionary<string, string> { ["program"] = given, ["lists"] = "/b" })
            )
        );
        var r = await Visit(plugins: [.. PluginList.All, MadeUpPlugins.Look]);
        if (how.Contains("closed"))
        {
            File.SetUnixFileMode(
                _ours.Root + "/closed",
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            ); // so that it can be cleared
        }

        // What the last case calls "given" is the name without its ending.
        why = why.Replace("{given}-really", _ours.Root + "/given-really")
            .Replace("{given}", given)
            .Replace("{folder}", Path.GetDirectoryName(given))
            .Replace("{way}", Move.TrimEnd('.'))
            .Replace("{itself}", World.WayOutForItself.TrimEnd('.'));
        Assert.DoesNotContain("pro.updates", r.Runner.Asked);
        Assert.Equal($"The plugin made-up-look does not run. We cannot use {given}: {why}. {Fix}\n", r.Errors);
        Assert.Contains(
            $"The plugin made-up-look did not run. We cannot use {NoteRenderer.Escape(given)}: {why}. {Fix}",
            CheckupTests.Section(r.Note, "What we could not see").Replace('\n', ' ') // a long one goes on in the next line
        );
    }
}
