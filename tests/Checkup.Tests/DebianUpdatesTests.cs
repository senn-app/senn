using Checkup.Notes;
using Checkup.Probes;
using Checkup.Records;
using Checkup.Run;
using Checkup.Tests.Support;

namespace Checkup.Tests;

/// <summary>Without pro, apt names the archives that have an update, and so it tells which are security fixes.</summary>
public class DebianUpdatesTests
{
    private static readonly string Debian =
            AptAnswer.Waits("apt", "stable,stable-security")
            + AptAnswer.Waits("bash")
            + AptAnswer.Waits("bsdutils", "stable,stable-security"),
        OldDebian = AptAnswer.Waits("apt", "oldstable-security"),
        Ubuntu = AptAnswer.Waits("openssl", "noble-updates,noble-security", older: "noble"),
        // None of these is from an archive for security, whatever the names say.
        Ordinary =
            AptAnswer.Waits("bash")
            + AptAnswer.Waits("harden-security")
            + AptAnswer.Waits("tool", "stable-security-tests");

    private static async Task<Observation> Look(
        string lines,
        bool isUbuntu = false,
        RunResult? pro = null,
        string? pin = null
    )
    {
        using var tree = new TempTree().AddPackageList("archive.example.org", isUbuntu ? "Ubuntu" : "Debian");
        if (!isUbuntu)
        {
            tree.Add("etc/os-release", "NAME=\"Debian GNU/Linux\"\nID=debian\n");
        }

        if (pin is not null)
        {
            tree.Add(pin, "Package: *\nPin: release a=stable\nPin-Priority: 900\n");
        }

        var runner = Fake.With("apt.upgradable", FakeRunner.Result(RunOutcome.Ok, AptAnswer.Head + lines));
        return await new HostUpdates().RunAsync(
            new ProbeEnv(
                pro is null ? runner : runner.With("pro.updates", pro),
                new FixedClock(),
                tree.Root,
                "/nonexistent.sock",
                null
            ),
            TestContext.Current.CancellationToken
        );
    }

    [Theory]
    [InlineData("Debian", false, "2 security updates wait to be installed. They close holes that are publicly known.")]
    [InlineData(
        "OldDebian",
        false,
        "1 security update waits to be installed. It closes holes that are publicly known."
    )]
    [InlineData("Ubuntu", true, "1 security update waits to be installed. It closes holes that are publicly known.")]
    public async Task TheNoteSaysThatSecurityUpdatesWait(string which, bool isUbuntu, string said)
    {
        var lines = which switch
        {
            "Debian" => Debian,
            "OldDebian" => OldDebian,
            _ => Ubuntu,
        };
        var note = NoteRenderer.Render(NoteTests.VisitOf([await Look(lines, isUbuntu)]));
        Assert.Contains(said, note);
        Assert.DoesNotContain("only tells how many", note);
    }

    [Fact]
    public async Task OrdinaryUpdatesAreNoSecurityUpdates()
    {
        var seen = await Look(Ordinary + AptAnswer.Many(20));
        Assert.Equal((23, 0), (((Updates)seen.Data!).Total, ((Updates)seen.Data).Security));
        var visit = NoteTests.VisitOf([seen]);
        Assert.Equal("R-UPD-02", Assert.Single(visit.Records).FindingInfo.Analytic.Uid);
        Assert.DoesNotContain("security updates wait", NoteRenderer.Render(visit));
    }

    /// <summary>An archive of its own does not say what a version repairs, so we do not say that the others are not about security.</summary>
    [Theory]
    [InlineData(0, 0, "21 updates wait to be installed")]
    [InlineData(-1, 0, "21 updates wait to be installed")]
    [InlineData(2, 0, "21 other updates wait to be installed")]
    [InlineData(0, 3, "21 other updates wait to be installed")]
    public void TheOthersAreCalledOthersBesideSecurityUpdates(int security, int esm, string said)
    {
        var visit = NoteTests.VisitOf(Build.Updates(21 + Math.Max(0, security) + esm, security, esm: esm));
        Assert.Equal(
            said,
            Assert.Single(visit.Records, r => r.FindingInfo.Analytic.Uid == "R-UPD-02").FindingInfo.Title
        );
    }

    private const string Automatic =
            "Whether automatic updates are on: we only know how to ask Ubuntu's pro for that, and it is not installed.",
        Extended =
            "Which updates come from Ubuntu's extended support (ESM): only Ubuntu's pro tells that, and it is not installed.";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheGapSaysOnlyWhatIsLeft(bool isUbuntu)
    {
        var note = NoteRenderer.Render(NoteTests.VisitOf([await Look(Debian, isUbuntu)]));
        Assert.Contains(Automatic, note);
        Assert.Equal(isUbuntu, note.Contains(Extended));
    }

    [Fact]
    public async Task AProThatFailsLeavesTheCountToApt()
    {
        var note = NoteRenderer.Render(
            NoteTests.VisitOf([await Look(Ubuntu, isUbuntu: true, FakeRunner.Result(RunOutcome.Failed))])
        );
        Assert.Contains("1 security update waits", note);
        Assert.Contains("Whether automatic updates are on: pro ", note);
        Assert.DoesNotContain("it is not installed", note);
    }

    private static RunResult Pro(int total, int security) =>
        FakeRunner.Result(
            RunOutcome.Ok,
            """{"data":{"attributes":{"summary":{"num_updates":ALL,"num_standard_security_updates":SOME,"num_esm_apps_updates":0,"num_esm_infra_updates":0}}}}"""
                .Replace("ALL", $"{total}")
                .Replace("SOME", $"{security}")
        );

    private const string FromAPin =
        "Whether updates wait for packages that are pinned to a version: pro did not answer in time, and apt leaves them out";

    private static FindingRecord Its(Visit visit, string rule = "R-UPD-01") =>
        Assert.Single(visit.Records, r => r.FindingInfo.Analytic.Uid == rule);

    /// <summary>
    /// A newer ordinary update hides a fix, and pro and apt both see it. So when pro is silent for one visit the finding
    /// stays as it is, with its number and its answer, and there is nothing that we could not tell.
    /// </summary>
    [Fact]
    public async Task ASilentProChangesNoNumber()
    {
        var waits =
            AptAnswer.Waits("curl", "noble-updates", between: "noble-security", older: "noble")
            + Ubuntu
            + AptAnswer.Waits("tzdata", "noble-updates");
        using var server = new SeenServer();
        var first = await server.Visit([await Look("", isUbuntu: true, Pro(3, 2))]);
        Assert.Contains("2 security updates wait", Its(first).FindingInfo.Title);
        await server.Answer(Its(first), "intended");
        var silent = await server.Visit([await Look(waits, isUbuntu: true, FakeRunner.Result(RunOutcome.Timeout))]);
        Assert.Contains("2 security updates wait", Its(silent).FindingInfo.Title);
        Assert.Equal(FindingRecord.Answered, Its(silent).StatusId);
        Assert.DoesNotContain("security fix too", silent.Note);
        Assert.DoesNotContain("pinned to a version", silent.Note);
        Assert.Empty(server.PutAway());
    }

    /// <summary>
    /// pro counts a package that a pin keeps from its update, and apt does not list it. When pro is silent for one visit,
    /// the finding and its answer stay, whether apt names fewer or none.
    /// </summary>
    [Theory]
    [InlineData(1, false, "etc/apt/preferences", "1 security update waits")]
    [InlineData(12, true, "etc/apt/preferences.d/mine.pref", "12 security updates wait")]
    public async Task ASilentProTakesNoFindingAway(int security, bool more, string pin, string said)
    {
        var ordinary = AptAnswer.Waits("curl", "noble-updates");
        using var server = new SeenServer();
        var first = await server.Visit([await Look("", isUbuntu: true, Pro(34, security), pin)]);
        Assert.Contains(said, Its(first).FindingInfo.Title);
        await server.Answer(Its(first), "intended");

        var silent = await server.Visit([
            await Look(ordinary + (more ? Ubuntu : ""), isUbuntu: true, FakeRunner.Result(RunOutcome.Timeout), pin),
        ]);
        Assert.Equal(FindingRecord.Answered, Its(silent).StatusId);
        Assert.Equal(FindingRecord.StillThere, Its(silent, "R-UPD-02").StatusId);
        Assert.Contains(FromAPin, silent.Note);
        if (more)
        {
            Assert.Contains("1 security update waits", Its(silent).FindingInfo.Title);
        }

        Assert.DoesNotContain("better", silent.Note, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(server.PutAway());

        var last = await server.Visit([await Look("", isUbuntu: true, Pro(34, security), pin)]);
        Assert.Equal(FindingRecord.Answered, Its(last).StatusId);
        Assert.Equal(Its(first).FindingInfo.FirstSeenTime, Its(last).FindingInfo.FirstSeenTime);

        // Without pro on the server there is nobody else to ask, so what apt does not name is gone.
        var without = await server.Visit([await Look(ordinary, isUbuntu: true, pin: pin)]);
        Assert.Equal(FindingRecord.Gone, Its(without).StatusId);
        Assert.DoesNotContain("pinned to a version", without.Note);
    }

    /// <summary>Without a pin apt lists what pro counts. The two files that come with pro hold nothing back.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("etc/apt/preferences.d/ubuntu-pro-esm-apps")]
    [InlineData("etc/apt/preferences.d/ubuntu-pro-esm-infra")]
    public async Task ASilentProKeepsNothingThatIsInstalled(string? pin)
    {
        using var server = new SeenServer();
        await server.Visit([await Look("", isUbuntu: true, Pro(1, 1), pin)]);
        var silent = FakeRunner.Result(RunOutcome.Timeout);
        var visit = await server.Visit([await Look(AptAnswer.Waits("curl"), isUbuntu: true, silent, pin)]);
        Assert.Equal(FindingRecord.Gone, Its(visit).StatusId);
        Assert.DoesNotContain("pinned to a version", visit.Note);
    }

    /// <summary>Somebody can have pinned a package where we may not look.</summary>
    [Fact]
    public async Task ASilentProAndAShutFolderOfPins()
    {
        Assert.SkipWhen(FileStat.OwnUser() == 0, "root may look into every folder");
        using var tree = new TempTree().AddPackageList("archive.example.org");
        tree.Add("etc/apt/preferences.d/mine");
        var folder = Path.Combine(tree.Root, "etc/apt/preferences.d");
        File.SetUnixFileMode(folder, UnixFileMode.None);
        var seen = await new HostUpdates().RunAsync(
            new ProbeEnv(
                Fake.With("apt.upgradable", FakeRunner.Result(RunOutcome.Ok, AptAnswer.Head))
                    .With("pro.updates", FakeRunner.Result(RunOutcome.Timeout)),
                new FixedClock(),
                tree.Root,
                "/nonexistent.sock",
                null
            ),
            TestContext.Current.CancellationToken
        );
        File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Assert.Contains(seen.Gaps, g => g.What.Contains("pinned to a version"));
    }

    /// <summary>
    /// pro has an entry for each version, and apt a block for each package. When pro is silent for one visit nothing is new
    /// or gone, and an answer stays: neither when 24 versions are 8 packages, too few for a finding, nor when it is there.
    /// </summary>
    [Theory]
    [InlineData(8, false)]
    [InlineData(25, true)]
    public async Task ASilentProChangesNothingAboutOrdinaryUpdates(int packages, bool isFinding)
    {
        var entries = Enumerable
            .Range(0, packages * 3)
            .Select(i =>
                $$"""{"package":"lib{{i % packages}}","origin":"a.example.org","provided_by":"standard-updates"}"""
            );
        var pro = FakeRunner.Result(
            RunOutcome.Ok,
            """{"data":{"attributes":{"summary":{"num_updates":ALL,"num_standard_security_updates":0,"num_esm_apps_updates":0,"num_esm_infra_updates":0},"updates":[ENTRIES]}}}"""
                .Replace("ALL", $"{packages * 3}")
                .Replace("ENTRIES", string.Join(",", entries))
        );
        var apt = string.Concat(
            Enumerable.Range(0, packages).Select(i => AptAnswer.Waits($"lib{i}", between: "stable"))
        );
        using var server = new SeenServer();
        var first = await server.Visit([await Look("", isUbuntu: true, pro)]);
        if (isFinding)
        {
            await server.Answer(Its(first, "R-UPD-02"), "intended");
        }

        foreach (var answer in new[] { FakeRunner.Result(RunOutcome.Timeout), pro })
        {
            var next = await server.Visit([await Look(apt, isUbuntu: true, answer)]);
            Assert.Equal(first.Records.Select(r => r.FindingInfo.Uid), next.Records.Select(r => r.FindingInfo.Uid));
            Assert.All(next.Records, r => Assert.Equal(FindingRecord.Answered, r.StatusId));
            Assert.Equal(isFinding ? 1 : 0, next.Records.Count);
        }

        Assert.Empty(server.PutAway());
    }

    /// <summary>A line that we cannot read may be a security update, so none of them counts as gone.</summary>
    [Fact]
    public async Task ALineThatWeCannotReadKeepsTheFinding()
    {
        var first = NoteTests.VisitOf([await Look(OldDebian)], at: Build.Earlier);
        var second = NoteTests.VisitOf(
            [await Look(AptAnswer.Many(1) + "something else\n")],
            first.Records.ToDictionary(r => r.FindingInfo.Uid)
        );
        Assert.Equal(FindingRecord.StillThere, Assert.Single(second.Records).StatusId);
    }

    /// <summary>An older Senn counted all of them as updates, and wrote that it could not tell which are for security.</summary>
    [Fact]
    public async Task TheFindingOfAnOlderSennGoesOn()
    {
        var old = (await Look(AptAnswer.Many(36))) with
        {
            Data = (Updates)Build.Updates(36)[0].Data! with { Security = -1 },
        };
        var first = NoteTests.VisitOf([old], at: Build.Earlier);
        Assert.Equal("36", Assert.Single(first.Records).Unmapped.Ours.Evidence[0].Facts["other"]);
        var second = NoteTests.VisitOf(
            [await Look(Debian + AptAnswer.Many(24))],
            first.Records.ToDictionary(r => r.FindingInfo.Uid)
        );
        Assert.Equal(
            [("R-UPD-01", FindingRecord.New), ("R-UPD-02", FindingRecord.StillThere)],
            second.Records.Select(r => (r.FindingInfo.Analytic.Uid, r.StatusId)).Order()
        );
    }
}
