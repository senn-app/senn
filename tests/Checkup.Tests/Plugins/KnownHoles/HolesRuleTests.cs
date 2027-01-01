using System.Text.RegularExpressions;
using Checkup.Answers;
using Checkup.Notes;
using Checkup.Plugins.KnownHoles;
using Checkup.Probes;
using Checkup.Records;
using Checkup.Redact;
using Checkup.Rules;
using Checkup.Tests.Support;
using static Checkup.Tests.Plugins.KnownHoles.FakeTrivy;
using The = Checkup.Plugins.KnownHoles.KnownHoles;

namespace Checkup.Tests.Plugins.KnownHoles;

/// <summary>One finding for a container, however many holes its image has, and what the note says about it.</summary>
public class HolesRuleTests
{
    private static List<FindingRecord> All(params Observation[] seen) =>
        [.. Checker.Run(seen, Build.Now).Found.Where(f => f.FindingInfo.Analytic.Uid == The.Rule)];

    private static FindingRecord One(params Observation[] seen) => Assert.Single(All(seen));

    private static IReadOnlyDictionary<string, string> Facts(FindingRecord r) => r.Unmapped.Ours.Evidence[0].Facts;

    private static Observation[] Open(ContainerHoles holes, string address = "0.0.0.0") =>
        [
            .. Build.Docker(Build.Container(holes.Name, published: [new(address, 443, 443, "tcp")])),
            .. Build.Holes(holes),
        ];

    [Theory]
    [InlineData(1, 0, 0, 0, "critical", 3)]
    [InlineData(1, 90, 90, 90, "critical", 3)]
    [InlineData(0, 90, 1, 0, "high", 2)]
    [InlineData(0, 90, 0, 90, null, 0)] // nothing that a newer version would mend
    [InlineData(0, 0, 0, 0, null, 0)]
    public void HolesWithoutAFixDoNotRaiseIt(
        int criticalFix,
        int criticalNoFix,
        int highFix,
        int highNoFix,
        string? which,
        int severity
    )
    {
        var found = All(
            Build.Holes(
                Build.HolesIn(
                    criticalFix: criticalFix,
                    criticalNoFix: criticalNoFix,
                    highFix: highFix,
                    highNoFix: highNoFix,
                    other: 1000
                )
            )
        );
        Assert.Equal(which is null ? [] : [(which, severity)], found.Select(f => (Facts(f)["case"], f.SeverityId)));
    }

    [Theory]
    [InlineData(1, 1, "0.0.0.0", 4)]
    [InlineData(99, 999, "0.0.0.0", 4)] // never critical
    [InlineData(0, 1, "0.0.0.0", 3)]
    [InlineData(0, 1, "", 3)]
    [InlineData(1, 1, "127.0.0.1", 3)]
    [InlineData(0, 1, "127.0.0.1", 2)]
    public void AnOpenPortIsOneStepUpAndNeverCritical(int critical, int high, string address, int severity)
    {
        var it = One(Open(Build.HolesIn(criticalFix: critical, highFix: high), address));
        Assert.Equal(severity, it.SeverityId);
        Assert.Equal(address != "127.0.0.1", it.FindingInfo.Title.EndsWith(", and there is a way in from anywhere"));
        Assert.Equal(
            address != "127.0.0.1" ? ["docker.holes", "docker"] : (string[])["docker.holes"],
            it.Unmapped.Ours.Evidence.Select(e => e.Probe)
        );
        // Somebody else's port changes nothing.
        Assert.Equal(
            critical > 0 ? 3 : 2,
            One([
                .. Build.Docker(Build.Container("another", published: [new("0.0.0.0", 443, 443, "tcp")])),
                .. Build.Holes(Build.HolesIn(criticalFix: critical, highFix: high)),
            ]).SeverityId
        );
    }

    [Fact]
    public void TheSubjectHasNoTagAndNoDigest()
    {
        var before = One(Build.Holes(Build.HolesIn(criticalFix: 1)));
        var after = One(
            Build.Holes(
                Build.HolesIn(criticalFix: 1) with
                {
                    Image = "registry.example.org/shop:2@sha256:" + new string('1', 64),
                }
            )
        );
        Assert.Equal("docker/shop-app", before.Resources[0].Uid);
        Assert.Equal(before.FindingInfo.Uid, after.FindingInfo.Uid);
    }

    [Fact]
    public async Task AThousandLinesAreOneFinding()
    {
        using var trivy = new FakeTrivy();
        trivy.Finds(
            Image(1),
            [.. Enumerable.Range(0, 1000).Select(i => new Line($"CVE-2029-{i / 10}", "CRITICAL", "2", $"lib{i}"))]
        );
        var it = One(await trivy.Look(Uses("shop", 1)));
        Assert.Equal("100", Facts(it)["critical_fix"]);
        Assert.Equal("The image of shop (shop:1) has known holes with a fix: 100 critical", it.FindingInfo.Title);
        Assert.Equal(["worst_1", "worst_2", "worst_3"], Facts(it).Keys.Where(k => k.StartsWith("worst")));
    }

    /// <summary>A version with a hole in it, or cut in the middle, would be a wrong version.</summary>
    [Theory]
    [InlineData("libexample", "1:2.3.4-5+deb11u2", "1:2.3.4-5+deb11u3")]
    [InlineData("perl-base", "2.0.0~rc1", "2.0.0")]
    [InlineData("golang.org/x/crypto", "v1.2.3-0.20240101120000-abcdef123456", "0.0.0-20290102030405-0123456789ab")]
    [InlineData("@scope/token", "1.0.0", "1.0.1, 2.0.4, 3.1.0")]
    [InlineData("passwd", "1:4.8.1-1", "1:4.8.1-2")]
    [InlineData("secret-token", "1.0", "2.0")]
    [InlineData(
        "org.example.somebody:a-long-name-for-a-library",
        "2.13.4.1-20290102-with-more",
        "2.13.4.2, 2.14.0-rc1"
    )]
    public async Task NoFactOfThisRuleIsEverRemovedByTheScrubber(string package, string installed, string fix)
    {
        using var trivy = new FakeTrivy();
        trivy.Finds(Image(1), new Line("GHSA-abcd-1234-efgh", "CRITICAL", fix, package, installed));
        var it = One(await trivy.Look(Uses("shop", 1)));
        Assert.Equal($"GHSA-abcd-1234-efgh in {package} {installed}, fixed in {fix}", Facts(it)["worst_1"]);
        Assert.All(Facts(it).Values, v => Assert.Equal(v, Scrubber.Scrub(v).Text));
        Schema.AssertValid(it);
    }

    [Fact]
    public void WhatCannotBeSaidWholeIsShorter()
    {
        string Said(Hole hole) =>
            Facts(One(Build.Holes(Build.HolesIn(criticalFix: 1) with { Worst = [hole] })))["worst_1"];
        Assert.Equal("CVE-2029-1 in lib, a fix exists", Said(new("CVE-2029-1", "lib", "", "2")));
        Assert.Equal("CVE-2029-1 in lib, a fix exists", Said(new("CVE-2029-1", "lib", "1", "")));
        Assert.Equal("CVE-2029-1 in lib 1, no fix is known", Said(new("CVE-2029-1", "lib", "1", null)));
        Assert.Equal("CVE-2029-1 in lib, no fix is known", Said(new("CVE-2029-1", "lib", "", null)));
        var longest = new string('p', 80);
        Assert.Equal(
            $"CVE-2029-1 in {longest}, a fix exists",
            Said(
                new(
                    "CVE-2029-1",
                    longest,
                    string.Join('.', Enumerable.Repeat("1", 40)),
                    string.Join('.', Enumerable.Repeat("2", 40))
                )
            )
        );
        Assert.DoesNotContain("removed", Said(new("CVE-2029-1", "password", "=hunter22", "2")));
    }

    [Fact]
    public void ANewerListAloneAsksNothingAgain()
    {
        var then = Build.Holes(Build.HolesIn(criticalFix: 1, highFix: 2));
        var now = then.Select(o =>
                o with
                {
                    Data = (ImageHolesData)o.Data! with { ListFrom = Build.Now, Version = "0.99.0" },
                }
            )
            .ToArray();
        Assert.Empty(Changes.Between(The.Rule, Seen.Of(One(then)).Facts, Seen.Of(One(now)).Facts));
    }

    /// <summary>We ask again when it got better too, because it is another case. The reply to an answer says so before.</summary>
    [Fact]
    public void WhatCanBringItBackNamesTheOtherCase()
    {
        const string fixed_ = "the last critical hole is fixed and high ones are left";
        var (critical, high) = (
            One(Build.Holes(Build.HolesIn(criticalFix: 1, highFix: 9))),
            One(Build.Holes(Build.HolesIn(highFix: 9)))
        );
        Assert.Contains(fixed_, Changes.Ahead(critical));
        Assert.DoesNotContain(fixed_, Changes.Ahead(high));
        Assert.True(Assert.Single(Changes.Between(The.Rule, Seen.Of(critical).Facts, Seen.Of(high).Facts)).Better); // so no weekly note calls it worse
        var worse = Assert.Single(Changes.Between(The.Rule, Seen.Of(high).Facts, Seen.Of(critical).Facts));
        Assert.Equal(
            ("only high holes with a fix", "critical holes with a fix", false),
            (worse.Then, worse.Now, worse.Better)
        );
    }

    /// <summary>Whether a hole is used by attackers is in no answer we read, so nothing here may sound as if we knew.</summary>
    [Fact]
    public void ThereIsNoCaseForAttacks() =>
        Assert.DoesNotMatch(
            new Regex("attack|exploit|in the wild", RegexOptions.IgnoreCase),
            string.Join(
                '\n',
                Wording
                    .All.Where(w => w.Key.Contains(The.Rule) || w.Key.Contains(The.Name))
                    .Select(w => w.Value)
                    .Append(RuleTable.All.Single(r => r.Id == The.Rule).Means)
            )
        );

    private static Observation[] Four =>
        [
            .. Build.Docker(
                Build.Container("shop"),
                Build.Container("db"),
                Build.Container("queue"),
                Build.Container("proxy", published: [new("0.0.0.0", 443, 443, "tcp")])
            ),
            .. Build.Holes(
                Build.HolesIn("shop", criticalFix: 13, highFix: 118),
                Build.HolesIn("db", highFix: 9) with
                {
                    Image = "db:17",
                },
                Build.HolesIn("queue", criticalNoFix: 2),
                Build.HolesIn("proxy", highFix: 3)
            ),
        ];

    [Fact]
    public void TheNoteSaysWhatWasFoundAndHowOldTheListIs()
    {
        var note = NoteRenderer.Render(NoteTests.VisitOf(Four));
        Assert.Contains(
            "images searched for known holes: 4, of these with holes that have a fix: 3, age of the list of known holes: 2 days.\n",
            note
        );
        var yours = CheckupTests.Section(note, "Yours to decide");
        Assert.Matches(
            @"2\. `[0-9a-f]{6}` The image of shop \(shop:1\) has known holes with a fix: 13 critical, 118 high\.",
            yours
        );
        Assert.Matches(
            @"1\. `[0-9a-f]{6}` The image of proxy \(shop:1\) has known holes with a fix: 3 high, and there is a way in from anywhere\. ",
            yours
        );
        Assert.Contains(
            "What to do: If you want the fixes, look whether a newer version is out. Fixed versions of the packages exist, but we cannot see whether an image has them. If none does, build the image anew or use another one.",
            yours
        );
        // Said once, in the first line about an image, also when only a later one has a critical hole.
        Assert.Equal(1, Regex.Count(yours, "Somebody who can reach such a program may be able to use one"));
        Assert.Equal(1, Regex.Count(yours, "The scanner only compares"));
        Assert.DoesNotContain("Move to", yours); // nobody told us that there is such an image
        Assert.DoesNotContain("db:17", yours); // low
        Assert.Contains(
            "The image of db (db:17) has known holes with a fix: 9 high\n",
            CheckupTests.Section(note, "Everything we saw")
        );
        Assert.DoesNotContain("queue", CheckupTests.Section(note, "Everything we saw"));
    }

    [Fact]
    public void ManyContainersAreOneItem()
    {
        var note = NoteRenderer.Render(
            NoteTests.VisitOf(
                Build.Holes([.. Enumerable.Range(0, 30).Select(i => Build.HolesIn($"c{i}", criticalFix: 1))])
            )
        );
        var yours = CheckupTests.Section(note, "Yours to decide");
        Assert.Contains(
            "1. The image shop:1 has known holes with a fix: 1 critical. These 30 containers use it: c0, c1,",
            Regex.Replace(NoteTests.WithoutIds(yours), @"\s*\n\s+", " ")
        );
        Assert.DoesNotContain("\n2. ", yours);
    }

    /// <summary>The item stands as high as its worst one. So it says which of them have the way in.</summary>
    [Theory]
    [InlineData("", null)]
    [InlineData("dd", "Of these, with a way in from anywhere: dd.")]
    [InlineData("bb dd", "Of these, with a way in from anywhere: bb, dd.")]
    [InlineData("aa bb dd", "There is a way in from anywhere to all of them.")]
    public void WhichOfThemHaveAnOpenPortIsSaid(string open, string? said)
    {
        string[] names = ["aa", "bb", "dd"];
        Observation[] seen =
        [
            .. Build.Docker([
                .. names.Select(n =>
                    Build.Container(n, published: [new(open.Contains(n) ? "0.0.0.0" : "127.0.0.1", 443, 443, "tcp")])
                ),
                Build.Container("another", published: [new("0.0.0.0", 80, 80, "tcp")]),
            ]),
            .. Build.Holes([.. names.Select(n => Build.HolesIn(n, criticalFix: 1))]),
        ];
        var visit = NoteTests.VisitOf(seen);
        var first = WeeklyRenderer.Render(visit, [], null);
        var known = WeeklyRenderer.Render(
            visit with
            {
                Records =
                [
                    .. visit.Records.Select(r =>
                        r with
                        {
                            StatusId = FindingRecord.StillThere,
                            FindingInfo = r.FindingInfo with { FirstSeenTime = 1 },
                        }
                    ),
                ],
            },
            [],
            new WeeklyMark(Build.Earlier, "before"),
            then: visit.Records
        );
        Assert.Contains(
            "1. The image shop:1 has known holes with a fix: 1 critical. These 3 containers use it: ",
            NoteRenderer.Render(visit)
        );
        // The full note has it at the end of the line, with what it rests on.
        Assert.Equal(open is "dd" or "bb dd", NoteRenderer.Render(visit).Contains("It stands here because of "));
        Assert.DoesNotContain("The scanner only compares", known); // there it is the short form
        foreach (var note in new[] { first, known })
        {
            Assert.Contains("have critical known holes with a fix: ", note);
            Assert.Equal(
                said is null ? 0 : 1,
                Regex.Count(
                    note,
                    "Of these, with a way in from anywhere|There is a way in from anywhere to all of them"
                )
            );
            Assert.Contains(said?.TrimEnd('.') ?? "", note);
            Assert.DoesNotContain("..", note.Replace("...", ""));
            Assert.DoesNotMatch("[^ \\n-]  [A-Z]", note);
        }
        // One alone has it in its title.
        Assert.DoesNotContain(
            "Of these",
            NoteRenderer.Render(NoteTests.VisitOf(Open(Build.HolesIn("dd", criticalFix: 1))))
        );
    }

    [Fact]
    public void TheOpeningCountsImagesAndNotContainers()
    {
        var seen = Build.Holes(
            Build.HolesIn("a", highFix: 1),
            Build.HolesIn("b", highFix: 1),
            Build.HolesIn("c", highFix: 1)
        );
        var shared = seen[0] with
        {
            Data = (ImageHolesData)seen[0].Data! with { Images = 2, ImagesWithFix = 1, ListFrom = Build.Now },
        };
        Assert.Contains(
            "images searched for known holes: 2, of these with holes that have a fix: 1, age of the list of known holes: less than a day.\n",
            NoteRenderer.Render(NoteTests.VisitOf([shared]))
        );
    }

    [Fact]
    public void TheOpeningSaysTheAgeOfBothLists()
    {
        var seen = Build.Holes(Build.HolesIn());
        var both = seen[0] with { Data = (ImageHolesData)seen[0].Data! with { JavaListFrom = Build.Now.AddDays(-1) } };
        Assert.Contains(
            "age of the list of known holes: 2 days, of the one for Java: 1 day.\n",
            NoteRenderer.Render(NoteTests.VisitOf([both]))
        );
    }

    // ---- the weekly note ----

    /// <summary>What stays as it is until somebody changes something is said once, and after that only counted.</summary>
    [Fact]
    public void WhatStaysTheSameIsInOneWeeklyNoteOnly()
    {
        static Observation[] Seen(
            string why = "the scanner for known holes (trivy) does not look into them unless you turn that on"
        ) =>
            Build
                .Holes(Build.HolesIn())
                .With(
                    new Gap("Java archives in the images", why) { Standing = true },
                    new Gap("the image of shop", "it failed", The.Rule) { Subjects = ["docker/shop"] }
                );
        static string Note(Observation[] seen, Observation[]? before) =>
            CheckupTests.Section(
                WeeklyRenderer.Render(
                    NoteTests.VisitOf(seen),
                    [],
                    new WeeklyMark(Build.Earlier, "before"),
                    before: before
                ),
                "What we could not see"
            );
        Assert.Contains("Java archives", Note(Seen(), null));
        Assert.Contains("Java archives", Note(Seen(), Build.Holes(Build.HolesIn())));
        Assert.Contains("Java archives", Note(Seen("another reason"), Seen()));
        var again = Note(Seen(), Seen());
        Assert.DoesNotContain("Java archives", again);
        Assert.Contains("it failed", again); // that one is no standing one
        Assert.Contains("\n- and 1 more in the full note", again);
    }

    // ---- whole notes ----

    [Fact]
    public Task GoldenWithHoles() =>
        Golden.Check(
            "note/holes.golden.md",
            NoteRenderer.Render(
                NoteTests.VisitOf(
                    Four.Select(o =>
                            o.Data is ImageHolesData
                                ? o with
                                {
                                    Gaps =
                                    [
                                        new Gap("the image of cache", "trivy ended with an error", The.Rule)
                                        {
                                            Subjects = ["docker/cache"],
                                        },
                                        new Gap(
                                            "Java archives in the images",
                                            "the scanner for known holes (trivy) does not look into them unless you turn that on"
                                        )
                                        {
                                            Unlock =
                                                "If you want that, type on the server: senn plugin on known-holes --java, with --program and --list. It needs a second list. The page docs/known-holes.md of Senn has the command for it.",
                                        },
                                    ],
                                }
                                : o
                        )
                        .ToArray()
                )
            )
        );
}
