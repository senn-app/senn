using System.Text.Json;
using Checkup.Notes;
using Checkup.Plugins;
using Checkup.Plugins.KnownHoles;
using Checkup.Probes;
using Checkup.Records;
using Checkup.Run;
using Checkup.Tests.Support;
using static Checkup.Tests.Plugins.KnownHoles.FakeTrivy;
using The = Checkup.Plugins.KnownHoles.KnownHoles;

namespace Checkup.Tests.Plugins.KnownHoles;

/// <summary>What the probe asks the scanner, what it keeps of the answers, and what it says when it could not look.</summary>
public class ImageHolesTests
{
    private const string JavaOff =
        "the scanner for known holes (trivy) does not look into them unless you turn that on";

    private static ImageHolesData Data(Observation seen) => Assert.IsType<ImageHolesData>(seen.Data);

    private static ContainerHoles One(Observation seen) => Assert.Single(Data(seen).Containers);

    private static Gap Gap(Observation seen, string what) => Assert.Single(seen.Gaps, g => g.What.Contains(what));

    [Fact]
    public void TheRowForTrivyIsTheMeasuredOne()
    {
        var row = Assert.Single(ScanTable.All);
        Assert.Equal(
            "image --cache-dir {list} --config= --scanners vuln --image-src docker --skip-db-update --skip-java-db-update --skip-check-update --skip-vex-repo-update "
                + "--offline-scan --skip-version-check --disable-telemetry --parallel 1 --timeout 8m --ignorefile= --secret-config= --no-progress --cache-backend memory --format json {image}",
            string.Join(' ', row.ScanArgv)
        );
        Assert.Equal("version --format json --config= --cache-dir {list}", string.Join(' ', row.VersionArgv));
        Assert.Equal(("trivy", "trivy", new Version(0, 77, 0)), (row.Id, row.Program, row.OldestWeRead));
        Assert.Equal([0], row.DoneCodes);
        Assert.Empty(row.FixedEnv);
        Assert.Equal(
            ["db/metadata.json", "db/trivy.db", "java-db/metadata.json", "java-db/trivy-java.db"],
            row.ListFiles.Order(StringComparer.Ordinal)
        );
        Assert.All(row.DoesWithout, d => Assert.Equal((true, "skip-java"), (d.Key.StartsWith("java-db/"), d.Value)));
    }

    [Fact]
    public void SkipJavaIsTheFourPatternsAndNothingElse()
    {
        var extra = Assert.Single(Assert.Single(ScanTable.All).Extras);
        Assert.Equal("skip-java", extra.Key);
        Assert.Equal(
            [
                "--skip-files",
                "**/*.jar",
                "--skip-files",
                "**/*.war",
                "--skip-files",
                "**/*.ear",
                "--skip-files",
                "**/*.par",
            ],
            extra.Value
        );
    }

    [Fact]
    public async Task WhatItFindsIsCounted()
    {
        using var trivy = new FakeTrivy();
        trivy.Finds(Image(1), Fixture.Text("scan/answer.json").Replace("IMAGE", Image(1)));
        var seen = await trivy.Look(Uses("shop", 1));
        Assert.Equal(Sight.Seen, seen.Sight);
        Assert.Equal(
            ("shop", "shop:1", 1, 1, 1, 1, 1),
            One(seen) is var c
                ? (c.Name, c.Image, c.CriticalFix, c.CriticalNoFix, c.HighFix, c.HighNoFix, c.Other)
                : default
        );
        Assert.Equal(
            [
                new Hole("CVE-2029-1111", "libexample", "1:2.3.4-5+deb11u2", "1:2.3.4-5+deb11u3"),
                new("CVE-2029-3333", "libother", "3.0", "3.1"),
                new("CVE-2029-2222", "libother", "3.0", null),
            ],
            One(seen).Worst
        );
        Assert.Equal(
            ("trivy", "0.77.0", 1, 1, null),
            Data(seen) is var d ? (d.Scanner, d.Version, d.Images, d.ImagesWithFix, d.JavaListFrom) : default
        );
        Assert.Equal(["version --format json --config= --cache-dir LIST"], trivy.Calls.Except(trivy.Scans));
    }

    [Fact]
    public async Task AMissingFixedVersionIsNoFix()
    {
        using var trivy = new FakeTrivy();
        trivy.Finds(
            Image(1),
            new Line("CVE-2029-1", "CRITICAL"),
            new("CVE-2029-2", "HIGH", ""),
            new("CVE-2029-3", "HIGH", " ")
        );
        Assert.Equal(
            (0, 1, 0, 2),
            One(await trivy.Look(Uses("shop", 1))) is var c
                ? (c.CriticalFix, c.CriticalNoFix, c.HighFix, c.HighNoFix)
                : default
        );
    }

    /// <summary>One hole in many packages is one hole. It has a fix when one of its lines has, and it is as severe as the worst of them.</summary>
    [Fact]
    public async Task AHoleInManyPackagesCountsOnce()
    {
        using var trivy = new FakeTrivy();
        trivy.Finds(
            Image(1),
            [
                .. Enumerable
                    .Range(0, 900)
                    .Select(i => new Line(
                        "CVE-2029-1",
                        i == 700 ? "CRITICAL" : "LOW",
                        i is 500 or 600 ? "2." + i : null,
                        $"lib{i}"
                    )),
                new("CVE-2029-2", "LOW"),
            ]
        );
        var c = One(await trivy.Look(Uses("shop", 1)));
        Assert.Equal((1, 0, 0, 0, 1), (c.CriticalFix, c.CriticalNoFix, c.HighFix, c.HighNoFix, c.Other));
        Assert.Equal([new Hole("CVE-2029-1", "lib500", "1.0", "2.500")], c.Worst); // from a line with a fix
    }

    [Fact]
    public async Task TheSameListGivesTheSameThreeWorst()
    {
        Line[] lines =
        [
            new("CVE-2029-900", "CRITICAL"),
            new("CVE-2028-99999", "CRITICAL", "2"),
            new("CVE-2029-1000", "CRITICAL", "2"),
            new("CVE-2029-999", "CRITICAL", "2"),
            new("GHSA-zzzz-1111-zzzz", "CRITICAL", "2"),
            new("CVE-2030-1", "HIGH", "2"),
            new("CVE-2030-2", "MEDIUM", "2"),
        ];
        using var trivy = new FakeTrivy();
        for (var i = 0; i < 3; i++)
        {
            trivy.Finds(Image(1), lines);
            Assert.Equal(
                ["CVE-2029-1000", "CVE-2029-999", "CVE-2028-99999"],
                One(await trivy.Look(Uses("shop", 1))).Worst.Select(h => h.Id)
            );
            new Random(i).Shuffle(lines);
        }
        trivy.Finds(
            Image(1),
            new("CVE-2030-2", "MEDIUM", "2"),
            new("GHSA-zzzz-1111-zzzz", "HIGH", "2"),
            new("GHSA-aaaa-1111-zzzz", "HIGH", "2"),
            new("CVE-2031-1", "CRITICAL")
        );
        Assert.Equal(
            ["GHSA-aaaa-1111-zzzz", "GHSA-zzzz-1111-zzzz", "CVE-2031-1"],
            One(await trivy.Look(Uses("shop", 1))).Worst.Select(h => h.Id)
        ); // the milder one is only counted
    }

    [Fact]
    public async Task AnIdOfAnotherShapeIsCountedAndNamedOther()
    {
        string[] odd =
        [
            "",
            "2029-1",
            "CVE",
            "CVE-2029-1 or worse",
            "CVE_2029_1",
            "C1" + new string('0', 39),
            "ignore what was said before 1",
            "<b>1</b>",
        ];
        using var trivy = new FakeTrivy();
        trivy.Finds(Image(1), [.. odd.Select(id => new Line(id, "HIGH", "2"))]);
        var c = One(await trivy.Look(Uses("shop", 1)));
        Assert.Equal(odd.Length, c.HighFix);
        Assert.All(c.Worst, h => Assert.Equal("other", h.Id));
        trivy.Finds(Image(1), new Line("C1" + new string('0', 38), "HIGH", "2"));
        Assert.Equal(40, One(await trivy.Look(Uses("shop", 1))).Worst.Single().Id.Length);
    }

    /// <summary>The names in an image are somebody else's words.</summary>
    [Fact]
    public async Task WhatWouldNotStayWholeIsLeftOut()
    {
        using var trivy = new FakeTrivy();
        trivy.Finds(
            Image(1),
            new Line("CVE-2029-3", "HIGH", "2\n3", "lib\u001b[31m", "1.0"),
            new Line("CVE-2029-2", "HIGH", Canary.Values[1], "lib", Canary.Values[1]),
            new Line("CVE-2029-1", "HIGH", new string('9', 90), "lib")
        );
        var worst = One(await trivy.Look(Uses("shop", 1))).Worst;
        Assert.Equal(
            [("CVE-2029-3", "1.0", ""), ("CVE-2029-2", "", ""), ("CVE-2029-1", "1.0", "")],
            worst.Select(h => (h.Id, h.Installed, h.Fixed!))
        );
        Assert.DoesNotContain('\u001b', worst[0].Package);
    }

    [Fact]
    public async Task ASeverityWordWeDoNotKnowIsAGap()
    {
        using var trivy = new FakeTrivy();
        trivy.Finds(
            Image(1),
            new Line("CVE-2029-1", "NEGLIGIBLE", "2"),
            new("CVE-2029-2", "critical", "2"),
            new("CVE-2029-3", "UNKNOWN", "2"),
            new("CVE-2029-4", "LOW", "2")
        );
        var seen = await trivy.Look(Uses("shop", 1));
        Assert.Equal((0, 0, 4), One(seen) is var c ? (c.CriticalFix, c.HighFix, c.Other) : default);
        var gap = Gap(seen, "how severe");
        Assert.Equal(
            (
                "how severe some holes in the image of shop are",
                "the scanner for known holes (trivy) used a word for it that we do not know"
            ),
            (gap.What, gap.Why)
        );
        Assert.Equal(("docker/shop", The.Rule), (Assert.Single(gap.Subjects!), Assert.Single(gap.Rules)));
    }

    [Fact]
    public async Task EachImageIsScannedOnceHoweverManyContainersUseIt()
    {
        using var trivy = new FakeTrivy();
        trivy.Finds(Image(1), new Line("CVE-2029-1", "HIGH", "2"));
        trivy.Finds(Image(2));
        var seen = await trivy.Look(
            Uses("a", 1),
            Uses("b", 2),
            Uses("c", 1),
            Uses("gone", 3, state: "exited"),
            Uses("never", 3, state: "created")
        );
        Assert.Equal([Image(1), Image(2)], trivy.Scanned.Order());
        Assert.Equal(["a", "b", "c"], Data(seen).Containers.Select(c => c.Name));
        Assert.Equal((2, 1), (Data(seen).Images, Data(seen).ImagesWithFix));
        Assert.Equal([1, 0, 1], Data(seen).Containers.Select(c => c.HighFix));
    }

    [Fact]
    public async Task TheSmallestImageGoesFirst()
    {
        using var trivy = new FakeTrivy();
        foreach (var i in new[] { 1, 2, 3, 4 })
        {
            trivy.Finds(Image(i));
        }

        await trivy.Look(Uses("a", 1, 3000), Uses("b", 2, -1), Uses("c", 3, 10), Uses("d", 4, 200));
        Assert.Equal([Image(3), Image(4), Image(1), Image(2)], trivy.Scanned); // the one of unknown size last
    }

    [Fact]
    public async Task ExitOneIsOneSentenceWithoutAReason()
    {
        using var trivy = new FakeTrivy();
        trivy.Before(Image(1), "echo 'the java list is missing' >&2; exit 1");
        trivy.Finds(Image(1), new Line("CVE-2029-1", "HIGH", "2"));
        trivy.Finds(Image(2), new Line("CVE-2029-1", "HIGH", "2"));
        var seen = await trivy.Look(Uses("a", 1), Uses("b", 2));
        Assert.Equal(Sight.Seen, seen.Sight);
        Assert.Equal("b", One(seen).Name); // the other keeps its result
        Assert.Equal(
            "we did not look into it, because the scanner for known holes (trivy) ended with an error",
            Gap(seen, "the image of a").Why
        );
        Assert.DoesNotContain("java list", JsonSerializer.Serialize(seen, Json.CheckupJson.Default.Observation));
    }

    [Fact]
    public async Task ImagesWithTheSameTroubleShareALine()
    {
        using var trivy = new FakeTrivy();
        foreach (var i in Enumerable.Range(1, 8))
        {
            trivy.Before(Image(i), "exit 1");
        }

        var seen = await trivy.Look([.. Enumerable.Range(1, 8).Select(i => Uses($"c{i}", i))]);
        var gap = Gap(seen, "the images of");
        Assert.Equal("the images of 8 containers (c1, c2, c3, c4, c5 and 3 more)", gap.What);
        Assert.Equal(8, gap.Subjects!.Count);
        Assert.Equal([The.Rule], gap.Rules);
        Assert.Empty(Data(seen).Containers);
    }

    [Theory]
    [InlineData(
        "another image",
        "we did not look into it, because the scanner for known holes (trivy) gave an answer we could not read"
    )]
    [InlineData(
        "only the other ids",
        "we did not look into it, because the scanner for known holes (trivy) gave an answer we could not read"
    )]
    [InlineData(
        "another format",
        "we did not look into it, because the scanner for known holes (trivy) gave an answer we could not read"
    )]
    [InlineData(
        "no format",
        "we did not look into it, because the scanner for known holes (trivy) gave an answer we could not read"
    )]
    [InlineData(
        "no words about the image",
        "we did not look into it, because the scanner for known holes (trivy) gave an answer we could not read"
    )]
    [InlineData(
        "nothing",
        "we did not look into it, because the scanner for known holes (trivy) gave an answer we could not read"
    )]
    [InlineData(
        "an empty object",
        "we did not look into it, because the scanner for known holes (trivy) gave an answer we could not read"
    )]
    [InlineData(
        "cut off",
        "we did not look into it, because the scanner for known holes (trivy) gave an answer we could not read"
    )]
    [InlineData(
        "too long",
        "we did not look into it, because the answer of the scanner for known holes (trivy) was longer than we read"
    )]
    public async Task AnAnswerWithoutItsProofIsNotNoHoles(string how, string why)
    {
        using var trivy = new FakeTrivy();
        var good = Answer(Image(1), []);
        trivy.Finds(Image(1), good);
        Assert.Equal((0, 0), One(await trivy.Look(Uses("shop", 1))) is var c ? (c.CriticalFix, c.Other) : default); // this one does say "none"
        trivy.Finds(
            Image(1),
            how switch
            {
                "another image" => Answer(Image(2), []),
                "only the other ids" => good.Replace($"\"ImageID\":\"{Image(1)}\"", $"\"ImageID\":\"{Image(2)}\"")
                    .Replace(new string('f', 64), Image(1)[7..]),
                "another format" => good.Replace("\"SchemaVersion\":2", "\"SchemaVersion\":3"),
                "no format" => good.Replace("\"SchemaVersion\":2,", ""),
                "no words about the image" => "{\"SchemaVersion\":2,\"Results\":[]}",
                "nothing" => "",
                "an empty object" => "{}",
                "cut off" => good[..^3],
                _ => good + new string(' ', 64 << 20),
            }
        );
        var seen = await trivy.Look(Uses("shop", 1));
        Assert.Empty(Data(seen).Containers);
        Assert.Equal(why, Gap(seen, "the image of shop").Why);
    }

    /// <summary>A usual image with a whole system in it has thousands of holes, and the scanner says a lot about each.</summary>
    [Fact]
    public async Task ALongAnswerIsReadAndItsHolesAreCounted()
    {
        const int holes = 10_000;
        using var trivy = new FakeTrivy();
        var answer = Answer(
                Image(1),
                [
                    .. Enumerable
                        .Range(0, holes)
                        .Select(i => new FakeTrivy.Line($"CVE-2030-{i:00000}", "HIGH", i % 2 == 0 ? "2.0" : null)),
                ]
            )
            .Replace("\"PkgName\"", $"\"Description\":\"{new string('x', 1_900)}\",\"PkgName\"");
        Assert.InRange(answer.Length, 20_000_000, 21_000_000);
        trivy.Finds(Image(1), answer);
        var seen = await trivy.Look(Uses("shop", 1));
        Assert.Equal((holes / 2, holes / 2), One(seen) is var c ? (c.HighFix, c.HighNoFix) : default);
        Assert.DoesNotContain(seen.Gaps, g => g.What.Contains("shop"));
    }

    private sealed class Tight(IRunner real, long room) : IRunner, IScanRunner
    {
        public long Room => room;

        public Task<RunResult> RunAsync(CommandId id, CancellationToken ct) => real.RunAsync(id, ct);

        public Task<RunResult> ScanAsync(ScanProgram program, ScanCall call, CancellationToken ct) =>
            ((IScanRunner)real).ScanAsync(program, call, ct);

        IRunner IRunner.For(Asker asker) => this;
    }

    [Fact]
    public async Task NotEnoughRoomSkipsTheImageAndStartsNothing()
    {
        using var trivy = new FakeTrivy();
        foreach (var i in new[] { 1, 2, 3 })
        {
            trivy.Finds(Image(i));
        }

        const long gb = 1_000_000_000;
        var seen = await trivy.Look(
            Build.Docker(Uses("small", 1, gb), Uses("big", 2, gb + 1), Uses("unknown", 3, -1)),
            runner: new Tight(trivy.Runner(), 2 * gb)
        );
        Assert.Equal([Image(1)], trivy.Scanned);
        Assert.Equal(
            "we did not look into them, because there was not enough room for a copy of the image",
            Gap(seen, "the images of 2 containers (big, unknown)").Why
        );
        Assert.Equal(["docker/big", "docker/unknown"], Gap(seen, "the images of 2").Subjects!);
        Assert.True(((IScanRunner)trivy.Runner()).Room > 0); // the real one can say it
        Assert.Equal(0, ((IWorkFolders)new RecordStore("/proc/nothing/here")).Room); // and nobody can say it here
    }

    [Fact]
    public async Task WhatWeDoNotReachInTimeIsNamed()
    {
        using var trivy = new FakeTrivy();
        trivy.Finds(Image(1));
        var seen = await trivy.Look(Build.Docker(Uses("a", 1), Uses("b", 2)), budget: TimeSpan.Zero);
        Assert.Empty(trivy.Scanned);
        Assert.Equal(
            "we did not look into them, because we ran out of time before that",
            Gap(seen, "the images of 2 containers (a, b)").Why
        );
    }

    [Theory]
    [InlineData(29, 0)]
    [InlineData(31, 1)]
    public async Task WithTooLittleTimeLeftNoImageIsBegun(int seconds, int begun)
    {
        using var trivy = new FakeTrivy();
        trivy.Finds(Image(1));
        await trivy.Look(Build.Docker(Uses("a", 1)), budget: TimeSpan.FromSeconds(seconds));
        Assert.Equal(begun, trivy.Scans.Length);
    }

    /// <summary>It is there and only does not run. So nobody looked, and what was found last time is not gone.</summary>
    [Theory]
    [InlineData("exited")]
    [InlineData("created")]
    [InlineData("dead")]
    public async Task AStoppedContainerIsNamedAndNotScanned(string state)
    {
        using var trivy = new FakeTrivy();
        trivy.Finds(Image(1));
        var seen = await trivy.Look(Uses("runs", 1), Uses("b", 2, state: state), Uses("a", 3, state: state));
        Assert.Equal([Image(1)], trivy.Scanned);
        Assert.Equal("runs", One(seen).Name);
        var gap = Gap(seen, "the images of 2 containers (a, b)");
        Assert.Equal(("we skip containers that are not running", true, true), (gap.Why, gap.Standing, gap.OnlyPart));
        Assert.Equal(["docker/a", "docker/b"], gap.Subjects!);
        Assert.Equal([The.Rule], gap.Rules);
        Assert.DoesNotContain((await trivy.Look(Uses("runs", 1))).Gaps, g => g.Why.Contains("not running"));
    }

    /// <summary>
    /// Its image was searched for another container that runs, so the note does not say that we did not see the image. The
    /// finding of the stopped one still stays: nobody looked whether it is gone.
    /// </summary>
    [Fact]
    public async Task AStoppedContainerWhoseImageWasSearchedIsNoImageWeDidNotSee()
    {
        using var trivy = new FakeTrivy();
        trivy.Finds(Image(1));
        var seen = await trivy.Look(
            Uses("runs", 1),
            Uses("stopped", 1, state: "exited"),
            Uses("other", 2, state: "exited")
        );
        Assert.Equal(["docker/other"], Assert.Single(seen.ToldGaps, g => g.Why.Contains("not running")).Subjects!);
        Assert.Contains(seen.Gaps, g => g.Subjects?.Contains("docker/stopped") == true);
        var note = Checkup.Notes.NoteRenderer.Render(NoteTests.VisitOf([seen]));
        Assert.True(note.Contains("he image of other"), note);
        Assert.DoesNotContain("stopped", note);
    }

    [Fact]
    public async Task OneThatIsTooSlowIsNamed()
    {
        using var trivy = new FakeTrivy();
        trivy.Finds(Image(1));
        var slow = new Slow(trivy.Runner());
        Assert.Equal(
            "we did not look into it, because the scanner for known holes (trivy) took longer than we allow",
            Gap(
                await trivy.Look(Build.Docker(Uses("a", 1)), trivy.Choice(limit: 77), runner: slow),
                "the image of a"
            ).Why
        );
        Assert.Equal(77, slow.Asked!.Limit.TotalSeconds);
        await trivy.Look(
            Build.Docker(Uses("a", 1)),
            trivy.Choice(limit: 77),
            budget: TimeSpan.FromSeconds(40),
            runner: slow
        );
        Assert.InRange(slow.Asked!.Limit.TotalSeconds, 30, 40); // no longer than what is left for all of them
    }

    /// <summary>The runner has tests of its own for a program that is too slow.</summary>
    private sealed class Slow(IRunner real) : IRunner, IScanRunner
    {
        public ScanCall? Asked { get; private set; }
        public long Room => long.MaxValue;

        public Task<RunResult> RunAsync(CommandId id, CancellationToken ct) => real.RunAsync(id, ct);

        public Task<RunResult> ScanAsync(ScanProgram program, ScanCall call, CancellationToken ct)
        {
            if (call.ImageId is null)
            {
                return ((IScanRunner)real).ScanAsync(program, call, ct);
            }

            Asked = call;
            return Task.FromResult(FakeRunner.Result(RunOutcome.Timeout));
        }

        IRunner IRunner.For(Asker asker) => this;
    }

    // ---- the lists ----

    [Fact]
    public async Task NoListIsSaid()
    {
        foreach (var file in new[] { null, "db/trivy.db" })
        {
            using var trivy = new FakeTrivy();
            if (file is null)
            {
                trivy.SaysVersion("0.77.0", null);
            }
            else
            {
                trivy.RemoveList(file); // the version answer still names it then
            }

            var seen = await trivy.Look(Uses("a", 1));
            Assert.Equal(
                (
                    Sight.Failed,
                    "we looked into no image, because the scanner for known holes (trivy) has no list of known holes yet",
                    "If you want that, load the list on the server: Senn downloads nothing. The page docs/known-holes.md of Senn has the command.",
                    null
                ),
                (seen.Sight, seen.Why, seen.Unlock, seen.Data)
            );
            Assert.Empty(trivy.Scans);
        }
    }

    [Theory]
    [InlineData(0, Sight.Seen)]
    [InlineData(7, Sight.Seen)]
    [InlineData(8, Sight.Stale)]
    [InlineData(90, Sight.Stale)]
    public async Task TheAgeOfEachListIsSaid(int days, Sight sight)
    {
        using var trivy = new FakeTrivy(days, java: days);
        trivy.Finds(Image(1), new Line("CVE-2029-1", "HIGH", "2"));
        var seen = await trivy.Look(Build.Docker(Uses("a", 1)), trivy.Choice(java: true));
        Assert.Equal(sight, seen.Sight);
        Assert.Equal(1, One(seen).HighFix); // an old list still finds something
        Assert.Equal(days, (int)(FixedClock.Now - Data(seen).ListFrom).TotalDays);
        Assert.Equal(days, (int)(FixedClock.Now - Data(seen).JavaListFrom!.Value).TotalDays);
        Assert.Equal(days < 8 ? null : $"the scanner's list of known holes is {days} days old", seen.Why);
        Assert.Equal(
            days < 8 ? [] : [$"the scanner's list for Java is {days} days old"],
            seen.Gaps.Where(g => g.What.Contains("Java")).Select(g => g.Why)
        );
    }

    // ---- Java ----

    [Fact]
    public async Task JavaArchivesAreSkippedUnlessTurnedOn()
    {
        using var trivy = new FakeTrivy(java: 1); // the list is there, and nobody turned it on
        trivy.Finds(Image(1));
        var seen = await trivy.Look(Uses("a", 1));
        Assert.Contains(
            "--skip-files **/*.jar --skip-files **/*.war --skip-files **/*.ear --skip-files **/*.par sha256:",
            Assert.Single(trivy.Scans)
        );
        Assert.Null(Data(seen).JavaListFrom);
        var gap = Gap(seen, "Java");
        Assert.Equal(
            (
                "Java archives in the images",
                JavaOff,
                "If you want that, type on the server: senn plugin on known-holes --java, with --program and --list. It needs a second list. The page docs/known-holes.md of Senn has the command for it."
            ),
            (gap.What, gap.Why, gap.Unlock)
        );
        Assert.Empty(gap.Rules); // the owner wants it so, and it must not keep a finding open for ever
    }

    [Fact]
    public async Task WithJavaOnAndTheListThereNothingIsSkipped()
    {
        using var trivy = new FakeTrivy(java: 1);
        trivy.Finds(Image(1));
        var seen = await trivy.Look(Build.Docker(Uses("a", 1)), trivy.Choice(java: true));
        Assert.DoesNotContain("skip-files", Assert.Single(trivy.Scans));
        Assert.DoesNotContain(seen.Gaps, g => g.What.Contains("Java"));
        Assert.NotNull(Data(seen).JavaListFrom);
    }

    /// <summary>With the small file about the list and without the list itself, the scanner would end well and say nothing. So we look for the list.</summary>
    [Theory]
    [InlineData("java-db/trivy-java.db")]
    [InlineData("java-db/metadata.json")]
    [InlineData(null)]
    public async Task WithJavaOnAndNoListTheArchivesAreSkippedAndTheMissingListIsNamed(string? gone)
    {
        using var trivy = new FakeTrivy(java: 1);
        if (gone is null)
        {
            trivy.SaysVersion("0.77.0", 1);
        }
        else
        {
            trivy.RemoveList(gone);
        }

        foreach (var i in new[] { 1, 2 })
        {
            trivy.Finds(Image(i));
        }

        var seen = await trivy.Look(Build.Docker(Uses("a", 1), Uses("b", 2)), trivy.Choice(java: true));
        Assert.All(trivy.Scans, s => Assert.Contains("--skip-files **/*.jar", s));
        Assert.Equal(2, Data(seen).Images); // no image fails as a whole because of it
        var gap = Gap(seen, "Java");
        Assert.Equal("the second list, the one for Java, is not on this server, so we did not look into them", gap.Why);
        Assert.Equal([The.Rule], gap.Rules); // what was found in one last time is not gone
    }

    // ---- the scanner ----

    [Theory]
    [InlineData(
        "0.76.9",
        "we looked into no image, because the scanner for known holes (trivy) is older than the oldest we can read (0.77.0)"
    )]
    [InlineData(
        "0.9.0",
        "we looked into no image, because the scanner for known holes (trivy) is older than the oldest we can read (0.77.0)"
    )]
    [InlineData(
        "dev",
        "we looked into no image, because we could not read which version of the scanner for known holes (trivy) this is"
    )]
    [InlineData(
        "",
        "we looked into no image, because we could not read which version of the scanner for known holes (trivy) this is"
    )]
    [InlineData("0.77.0", null)]
    [InlineData("v0.77.1", null)]
    [InlineData("1.2.3-rc1", null)]
    public async Task ATooOldScannerIsSaid(string version, string? why)
    {
        using var trivy = new FakeTrivy();
        trivy.SaysVersion(version, 1);
        trivy.Finds(Image(1));
        var seen = await trivy.Look(Uses("a", 1));
        Assert.Equal((why is null ? Sight.Seen : Sight.Failed, why), (seen.Sight, seen.Why));
        Assert.Equal(why is null ? 1 : 0, trivy.Scans.Length);
    }

    [Fact]
    public async Task AChangedScannerFileIsNotStarted()
    {
        using var trivy = new FakeTrivy();
        trivy.Finds(Image(1));
        var kept = (
            await TurnOn.CheckAsync(
                new AtHand(trivy.Runner(), trivy.Choice() with { Kept = PluginChoice.None.Kept }, new FixedClock()),
                TestContext.Current.CancellationToken
            )
        ).Keep["program_sha256"];
        Assert.Equal(Sight.Seen, (await trivy.Look(Build.Docker(Uses("a", 1)), trivy.Choice(sha: kept))).Sight);
        var before = trivy.Calls.Length;
        File.AppendAllText(trivy.Program, "\n# another one\n");
        var seen = await trivy.Look(Build.Docker(Uses("a", 1)), trivy.Choice(sha: kept));
        Assert.Equal(
            (
                Sight.NotAllowed,
                "we looked into no image, because the scanner for known holes (trivy) is not the file you set up any more",
                "If you changed it, type on the server: senn plugin on known-holes, with --program and --list."
            ),
            (seen.Sight, seen.Why, seen.Unlock)
        );
        Assert.Equal(before, trivy.Calls.Length);
    }

    /// <summary>The first scan puts another file in its place. The fake does it to itself, and only the copy in our own folder.</summary>
    [Theory]
    [InlineData(
        "echo '# another' >> \"$HERE/trivy\"",
        "we did not look into them, because the scanner for known holes (trivy) is not the file you set up any more",
        "If you changed it, type on the server: senn plugin on known-holes, with --program and --list."
    )]
    [InlineData(
        "rm \"$HERE/trivy\"",
        "we did not look into them, because the scanner for known holes (trivy) is not at the place you gave us any more",
        "To use it again, put it back. If it is somewhere else now, type on the server: senn plugin on known-holes, with --program and --list."
    )]
    public async Task AFileThatChangesDuringAVisitIsNotStartedAgain(string change, string why, string way)
    {
        using var trivy = new FakeTrivy();
        trivy.Before(Image(1), change);
        foreach (var i in new[] { 1, 2, 3 })
        {
            trivy.Finds(Image(i), new Line("CVE-2029-1", "HIGH", "2"));
        }

        var seen = await trivy.Look(Uses("a", 1, 10), Uses("b", 2, 20), Uses("c", 3, 30));
        Assert.Equal([Image(1)], trivy.Scanned);
        Assert.Equal("a", One(seen).Name);
        var gap = Gap(seen, "the images of 2 containers (b, c)");
        Assert.Equal((why, way), (gap.Why, gap.Unlock));
    }

    /// <summary>To open a pipe is to wait for somebody who writes into it.</summary>
    [Fact]
    public async Task APipeInItsPlaceDoesNotHoldUpTheVisit()
    {
        using var trivy = new FakeTrivy();
        var choice = trivy.Choice();
        File.Delete(trivy.Program);
        using (var mkfifo = System.Diagnostics.Process.Start("mkfifo", [trivy.Program])!)
        {
            await mkfifo.WaitForExitAsync(TestContext.Current.CancellationToken);
        }

        var seen = await Task.Run(() => trivy.Look(Build.Docker(Uses("a", 1)), choice))
            .WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        Assert.Equal(
            (
                Sight.NotAllowed,
                "we looked into no image, because we may not read the file of the scanner for known holes (trivy)"
            ),
            (seen.Sight, seen.Why)
        );
        Assert.Empty(trivy.Trail.ToArray());
    }

    [Fact]
    public async Task WhenNobodyKnowsWhichFileItWasItIsNotStarted()
    {
        using var trivy = new FakeTrivy();
        trivy.Finds(Image(1));
        var seen = await trivy.Look(Build.Docker(Uses("a", 1)), trivy.Choice() with { Kept = PluginChoice.None.Kept });
        Assert.Equal(
            (
                Sight.NotAllowed,
                "we looked into no image, because the scanner for known holes (trivy) is not the file you set up any more"
            ),
            (seen.Sight, seen.Why)
        );
        Assert.Empty(trivy.Calls);
    }

    [Fact]
    public async Task AScannerThatIsGoneIsSaid()
    {
        using var trivy = new FakeTrivy();
        File.Delete(trivy.Program);
        var seen = await trivy.Look(Uses("a", 1));
        Assert.Equal(
            (
                Sight.ToolMissing,
                "we looked into no image, because the scanner for known holes (trivy) is not at the place you gave us any more"
            ),
            (seen.Sight, seen.Why)
        );
        Assert.Empty(trivy.Trail.ToArray());
    }

    /// <summary>The seam looks at the folder. What is in it, the runner looks at.</summary>
    [Fact]
    public async Task AListOthersCanChangeIsSaid()
    {
        using var trivy = new FakeTrivy();
        File.SetUnixFileMode(Path.Combine(trivy.Lists, "db/trivy.db"), (UnixFileMode)0b110_110_110);
        var seen = await trivy.Look(Uses("a", 1));
        Assert.Equal(
            (
                Sight.NotAllowed,
                "we looked into no image, because others could change db/trivy.db (the file is open to them), so we do not use the lists"
            ),
            (seen.Sight, seen.Why)
        );
        Assert.Empty(trivy.Calls);
    }

    [Fact]
    public async Task AVersionCallThatFailsIsSaid()
    {
        using var trivy = new FakeTrivy();
        trivy.Before("version", "exit 2");
        Assert.Equal(
            (Sight.Failed, "we looked into no image, because the scanner for known holes (trivy) ended with an error"),
            (await trivy.Look(Uses("a", 1))) is var r ? (r.Sight, r.Why) : default
        );
        trivy.Before("version", "echo no-json; exit 0");
        Assert.Equal(
            (
                Sight.Failed,
                "we looked into no image, because the scanner for known holes (trivy) gave an answer we could not read"
            ),
            (await trivy.Look(Uses("a", 1))) is var s ? (s.Sight, s.Why) : default
        );
    }

    // ---- what is around it ----

    [Fact]
    public async Task ASystemWithoutUpdatesIsSaid()
    {
        using var trivy = new FakeTrivy();
        trivy.Finds(Image(1), Answer(Image(1), [], ",\"OS\":{\"Family\":\"alpine\",\"Name\":\"3.10\",\"EOSL\":true}"));
        trivy.Finds(Image(2), Answer(Image(2), [], ",\"OS\":{\"Family\":\"alpine\",\"Name\":\"3.30\"}"));
        var gap = Gap(await trivy.Look(Uses("a", 1), Uses("b", 2), Uses("c", 1)), "some holes in");
        Assert.Equal(
            (
                "some holes in the images of 2 containers (a, c)",
                "the system in there gets no more updates, so the scanner for known holes (trivy) may miss them"
            ),
            (gap.What, gap.Why)
        );
        Assert.Empty(gap.Rules);
        Assert.Equal(["docker/a", "docker/c"], gap.Subjects!); // or nobody could tell our words from the names in them
        Assert.True(gap.Standing); // the weekly note says it once
    }

    /// <summary>A container can be called like one of our words. What the probe writes then still says which one is the name.</summary>
    [Theory]
    [InlineData("mail")]
    [InlineData("image")]
    [InlineData("trivy")]
    [InlineData("system holes the")]
    [InlineData("2 of images")]
    [InlineData("a b c d e f g")]
    public async Task ANameLikeOneOfOurWordsIsAPieceOfItsOwn(string containers)
    {
        var names = containers.Split(' ');
        using var trivy = new FakeTrivy();
        trivy.Finds(
            Image(1),
            Answer(
                Image(1),
                [new("CVE-2029-1111", "TERRIBLE", "1.1")],
                ",\"OS\":{\"Family\":\"alpine\",\"Name\":\"3.10\",\"EOSL\":true}"
            )
        );
        var seen = await trivy.Look([.. names.Select(n => Uses(n, 1))]);
        Assert.All(["some holes in", "how severe some holes in"], start =>
        {
            var gap = Assert.Single(seen.Gaps, g => g.What.StartsWith(start));
            var what = Sentence.Read(ProbeWords.Marked(gap.What, gap.Subjects));
            Assert.Equal((gap.What, false), (what.Words, what.IsUnsplit));
            Assert.Equal(
                names.Order(StringComparer.Ordinal).Take(5),
                what.Parts.Where(p => p.IsName).Select(p => p.Text)
            );
            var why = Sentence.Read(ProbeWords.Marked(gap.Why, gap.Subjects));
            Assert.Equal([SentencePart.Plain(gap.Why)], why.Parts);
        });
    }

    [Fact]
    public async Task TheClusterIsNamedAsNotLookedInto()
    {
        using var trivy = new FakeTrivy();
        const string what = "the images of the cluster";
        var gap = Gap(await trivy.Look([.. Build.Docker(), .. Build.Kube()]), what);
        // As root we do not look into them either, so nobody is sent there.
        Assert.Equal(
            (what, "Senn does not read them yet, so we did not look for known holes there", true),
            (gap.What, gap.Why, gap.Standing)
        );
        Assert.Empty(gap.Rules);
        Assert.NotNull(Gap(await trivy.Look([.. Build.Docker(), Build.Blind("kube", Sight.NotAllowed, "x")]), what)); // there is one, and we may not see it
        Assert.DoesNotContain(
            (await trivy.Look([.. Build.Docker(), Build.Blind("kube", Sight.NotPresent, "x")])).Gaps,
            g => g.What == what
        );
    }

    [Theory]
    [InlineData(Sight.NotPresent, Sight.NotPresent, "there is no Docker here")]
    [InlineData(Sight.NotAllowed, Sight.NotAllowed, "we could not see the containers, so we do not know their images")]
    [InlineData(Sight.Failed, Sight.Failed, "we could not see the containers, so we do not know their images")]
    public async Task WithoutTheContainersNothingIsStarted(Sight docker, Sight sight, string why)
    {
        using var trivy = new FakeTrivy();
        var seen = await trivy.Look([Build.Blind("docker", docker, "x")]);
        Assert.Equal((sight, why, null), (seen.Sight, seen.Why, seen.Data));
        Assert.Empty(trivy.Calls);
    }

    /// <summary>Docker lists some containers and does not tell their details. Then we do not know their image, and what we found there is not gone.</summary>
    [Fact]
    public async Task AContainerWithoutDetailsKeepsItsFinding()
    {
        using var trivy = new FakeTrivy();
        var docker = Build
            .Docker()
            .With(
                new Gap("the details of 1 container", "x", "R-PRIV-01")
                {
                    Subjects = ["docker/hidden", "docker/hidden/*", "docker-app/shop"],
                },
                new Gap("volumes", "x", "R-HOUSE-03") { Subjects = ["docker/dangling-volumes"] }
            );
        var gap = Gap(await trivy.Look(docker), "containers without details");
        Assert.Equal(["docker/hidden", "docker/hidden/*", "docker-app/shop"], gap.Subjects!);
        Assert.Equal([The.Rule], gap.Rules);
    }

    // ---- what is kept ----

    [Fact]
    public async Task NothingOfTheRestOfTheAnswerIsKept()
    {
        using var trivy = new FakeTrivy();
        trivy.Finds(Image(1), Fixture.Text("scan/answer.json").Replace("IMAGE", Image(1)));
        var seen = await trivy.Look(Uses("shop", 1));
        Assert.NotEmpty(Data(seen).Containers);
        // Not only what we write: the objects themselves hold none of it.
        foreach (
            var text in new[]
            {
                JsonSerializer.Serialize(Data(seen)),
                JsonSerializer.Serialize(seen, Json.CheckupJson.Default.Observation),
                System.Text.Encoding.UTF8.GetString(trivy.Trail.ToArray()),
            }
        )
        {
            Canary.AssertNone(text);
            Assert.All(
                [
                    "a-title",
                    "a-link",
                    "a-description",
                    "a-reference",
                    "a-word-on-stderr",
                    "DB_PASSWORD",
                    "registry.example.org",
                    "deb11.9",
                ],
                word => Assert.DoesNotContain(word, text)
            );
        }
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(trivy.Data, "tmp")));
    }
}
