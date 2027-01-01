using System.Text.RegularExpressions;
using Checkup.Answers;
using Checkup.Notes;
using Checkup.Probes;
using Checkup.Reach;
using Checkup.Records;
using Checkup.Rules;
using Checkup.Run;
using Checkup.Tests.Support;

namespace Checkup.Tests;

public class WeeklyTests
{
    private const string New = "New since the last weekly note",
        Gone = "Gone since then",
        Back = "Asked again",
        Yours = "ours to decide\n",
        Worse = "Changed or worse since the last weekly note",
        Blind = "What we could not see";
    private const string Port = MadeUpServer.Port;
    private const string Disk = "7ae901bbac3461ba"; // R-HOUSE-01 of /
    private static readonly WeeklyMark LastWeek = new(Build.Earlier, "before");

    private static string Mark(MadeUpServer server) => File.ReadAllText(Path.Combine(server.Data, "weekly/last.json"));

    private static string[] Notes(MadeUpServer server) =>
        [
            .. Directory
                .EnumerateFiles(Path.Combine(server.Data, "weekly"), "*.md")
                .Select(f => Path.GetFileName(f))
                .Order(StringComparer.Ordinal),
        ];

    private static void AssertNo(string note, params string[] titles) =>
        Assert.All(titles, t => Assert.DoesNotContain("## " + t, note));

    private static string Render(IReadOnlyList<FindingRecord> records, WeeklyMark? last, params Observation[] seen) =>
        WeeklyRenderer.Render(
            new Visit(
                "v",
                "testhost",
                Build.Now,
                false,
                seen,
                [.. records.Where(r => r.StatusId != FindingRecord.Gone)],
                [],
                new ReachMap([], [], []),
                "",
                default
            ),
            records,
            last
        );

    /// <summary>One finding of every rule, so that nothing falls into one group.</summary>
    private static IEnumerable<FindingRecord> OneOfEach(
        string subject,
        DateTimeOffset at,
        Func<FindingRecord, FindingRecord>? how = null
    ) =>
        RuleTable
            .All.Where(r => r.Kind != Kind.CouldNotSee)
            .Select(r =>
                (how ?? (x => x))(Build.Record(r.Id, subject, "host.listeners", at, $"{r.Id} found {subject}"))
            );

    [Fact]
    public async Task FirstWeeklySaysSo()
    {
        using var server = new MadeUpServer();
        var note = await server.Weekly();
        Assert.StartsWith("# Weekly note for testhost, 5 March 2030, 13:00 UTC\n", note);
        Assert.Contains("no earlier weekly note", note);
        AssertNo(note, New, Gone, Back);
        Assert.Contains(Port, CheckupTests.Section(note, Yours));
        Assert.Equal(["2030-03-05T130000Z.md"], Notes(server));
        Assert.Equal(note, File.ReadAllText(Path.Combine(server.Data, "weekly/2030-03-05T130000Z.md")));
        Assert.All(Directory.EnumerateFiles(Path.Combine(server.Data, "weekly")), f =>
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(f))
        );
        Assert.Equal((UnixFileMode)0b111_000_000, File.GetUnixFileMode(Path.Combine(server.Data, "weekly")));
    }

    [Fact]
    public async Task NewAndGoneCountFromTheLastWeeklyNote()
    {
        using var server = new MadeUpServer();
        await server.Visit();
        await server.Weekly();
        await server.Visit(MadeUpServer.OnePortMore(9200)); // by hand: this visit takes the news away from the next full note
        var note = await server.Weekly(MadeUpServer.OnePortMore(9200));
        Assert.Contains("9200", CheckupTests.Section(note, New));
        Assert.DoesNotContain("9100", CheckupTests.Section(note, New));
        AssertNo(note, Gone, Back);

        await server.Visit(MadeUpServer.NoPort());
        note = await server.Weekly(MadeUpServer.NoPort());
        Assert.Contains("9100", CheckupTests.Section(note, Gone));
        AssertNo(note, New);
        Assert.DoesNotContain("came and went", note);

        note = await server.Weekly(MadeUpServer.NoPort()); // and it is said once
        AssertNo(note, New, Gone, Back);
    }

    [Fact]
    public async Task CameAndWent()
    {
        using var server = new MadeUpServer();
        await server.Weekly();
        await server.Visit(MadeUpServer.OnePortMore(9200));
        var note = await server.Weekly();
        AssertNo(note, New);
        Assert.Contains(
            "(came and went)",
            CheckupTests.Section(note, Gone).Split('\n').Single(l => l.Contains("9200"))
        );
    }

    [Fact]
    public async Task QuietWeekIsShort()
    {
        using var server = new MadeUpServer();
        await server.Weekly();
        var note = await server.Weekly();
        AssertNo(note, New, Gone, Back);
        Assert.Contains("Nothing new", note);
        Assert.Contains(Port, CheckupTests.Section(note, Yours));
        Assert.InRange(note.Split('\n').Length, 8, 25);
    }

    /// <summary>A week in which nobody could look is not a quiet week.</summary>
    [Fact]
    public async Task BlindIsNeverQuietOnly()
    {
        using var server = new MadeUpServer();
        await server.Weekly();
        var note = await server.Weekly(MadeUpServer.BlindToPorts());
        AssertNo(note, Gone);
        Assert.Contains("ss is not installed", CheckupTests.Section(note, Blind));
        Assert.Contains(
            "not checked this time",
            CheckupTests.Section(note, Yours).Split('\n').Single(l => l.Contains(Port))
        );
    }

    [Fact]
    public void WithoutBlindSpotsItSaysSo()
    {
        Assert.Contains("every area we know how to look at let us in", Render([], LastWeek, Build.Kube()));
    }

    [Fact]
    public async Task AnsweredItemsAreNotAskedAgain()
    {
        using var server = new MadeUpServer();
        await server.Weekly();
        await server.Answer(Port, "intended");
        var note = await server.Weekly();
        Assert.DoesNotContain("9100", note);
        Assert.Contains("still hold: 1.", note);
    }

    [Fact]
    public async Task BackAgainIsShown()
    {
        using var server = new MadeUpServer();
        await server.Visit();
        await server.Answer(Port, "intended");
        await server.Weekly();
        server.AnsweredWhen(Port, was: "\"severity_id\": 2", isNow: "\"severity_id\": 3");
        await server.Visit(); // by hand, in between
        var note = await server.Weekly();
        Assert.Contains("9100", CheckupTests.Section(note, Back));
        Assert.Contains("more severe", CheckupTests.Section(note, Back));
        Assert.DoesNotContain(Port, CheckupTests.Section(note, Yours)); // each item once
        note = await server.Weekly(); // said once, and still a thing to decide
        AssertNo(note, Back);
        Assert.Contains(Port, CheckupTests.Section(note, Yours));
    }

    [Theory]
    [InlineData(150, 150, 150, 150)]
    [InlineData(150, 0, 0, 0)]
    [InlineData(1, 150, 1, 0)]
    [InlineData(5, 5, 5, 0)]
    [InlineData(5, 5, 5, 5)]
    [InlineData(0, 0, 0, 150)]
    [InlineData(3, 2, 3, 3)]
    public void NeverMoreThan40Lines(int fresh, int gone, int back, int worse)
    {
        FindingRecord[] Some(int count, string name, DateTimeOffset at, Func<FindingRecord, FindingRecord> how) =>
            [.. Enumerable.Range(0, 20).SelectMany(i => OneOfEach($"{name}{i}", at, how)).Take(count)];
        FindingRecord[] all =
        [
            .. Some(fresh, "new", Build.Now, r => r),
            .. Some(gone, "gone", Build.Earlier.AddDays(-1), r =>
                r with
                {
                    StatusId = FindingRecord.Gone,
                    Time = Build.Now.ToUnixTimeMilliseconds(),
                }
            ),
            .. Some(back, "back", Build.Earlier.AddDays(-1), r =>
                r with
                {
                    Unmapped = new Unmapped(
                        r.Unmapped.Ours with
                        {
                            Answer = new Answer(ReplyValue.Intended, Build.Earlier, null, false, Answer.SeverityRose)
                            {
                                ChangedAt = Build.Now,
                            },
                        }
                    ),
                }
            ),
            .. Some(worse, "worse", Build.Earlier.AddDays(-1), r => r),
        ];
        var then = all.Where(r => r.Resources[0].Uid.StartsWith("worse"))
            .Select(r => r with { SeverityId = 1 })
            .ToList();
        var visit = new Visit(
            "v",
            "testhost",
            Build.Now,
            false,
            [
                Build.Blind("docker", Sight.Failed, new string('w', 500)),
                .. Build.Kube().With([.. Enumerable.Range(0, 9).Select(i => new Gap($"thing {i}", "no answer came"))]),
            ],
            [.. all.Where(r => r.StatusId != FindingRecord.Gone)],
            [],
            new ReachMap([], [], []),
            "",
            default
        )
        {
            LeftReplies = 1,
        };
        var note = WeeklyRenderer.Render(visit, all, LastWeek, then: then);
        Assert.InRange(note.TrimEnd('\n').Split('\n').Length, 10, 37);
        // A second opinion adds one line, and a plugin adds one at the end and one at the top. There is always room for all three.
        string[] last = ["The last word.", "And one more."];
        var with = WeeklyRenderer.Render(
            visit with
            {
                LastLines = last,
                TopLines = ["The first word."],
                Judgement = new Judge.Judgement(
                    "claude",
                    null,
                    Run.TrustClass.NoTools,
                    Build.Now,
                    [new(1, 1, false, Judge.Why.Refused, [], 1)],
                    new(null, null, null)
                ),
            },
            all,
            LastWeek,
            then: then
        );
        Assert.InRange(with.TrimEnd('\n').Split('\n').Length, 13, 40);
        Assert.Equal("The first word.", with.Split('\n')[3]);
        Assert.EndsWith("\nThe last word. And one more.\n", with);
        Assert.Equal(
            note.Split('\n'),
            with.Split('\n')
                .Where(l => !l.Contains("second opinion") && !l.StartsWith("The last word") && l != "The first word.")
        );
        Assert.All(with.Split('\n'), l => Assert.True(l.Length <= 400, l));
        foreach (var (title, count) in new[] { (New, fresh), (Gone, gone), (Back, back), (Worse, worse) })
        {
            if (count == 0)
            {
                AssertNo(note, title);
                continue;
            }
            // What is not shown is counted, so nothing is lost without a word.
            var section = CheckupTests.Section(note, title);
            Assert.Contains("\n- ", section);
            Assert.True(count <= 10 || Regex.IsMatch(section, @"\n- and \d+ more"), section);
        }
        Assert.Contains($"last weekly note: {fresh}.", note);
    }

    [Fact]
    public async Task MarkMovesOnlyWhenSaved()
    {
        using var server = new MadeUpServer();
        await server.Weekly();
        var mark = Mark(server);
        var folder = Path.Combine(server.Data, "weekly");
        // The second note of the day cannot be put there: the folder is a link to somewhere else.
        Directory.Move(folder, folder + ".aside");
        Directory.CreateSymbolicLink(folder, folder + ".aside");
        await server.Weekly(code: 1);
        Directory.Delete(folder);
        Directory.Move(folder + ".aside", folder);
        Assert.Equal(mark, Mark(server));
        Assert.Equal(["2030-03-05T130000Z.md"], Notes(server));

        var visit = Build.Visit("x");
        var breaks = new RecordStore(server.Data, beforeMove: path =>
        {
            if (path.EndsWith(".md"))
            {
                throw new IOException("disk full");
            }
        });
        Assert.Throws<IOException>(() => breaks.SaveWeekly("note", new WeeklyMark(visit.At, visit.Id)));
        Assert.Equal(mark, Mark(server));
    }

    [Fact]
    public async Task ANoteThatCannotBeSavedIsStillPrinted()
    {
        using var server = new MadeUpServer();
        await server.Visit();
        File.WriteAllText(Path.Combine(server.Data, "weekly"), ""); // a file where the folder should be
        Assert.StartsWith("# Weekly note for testhost", await server.Weekly(code: 1));
    }

    [Fact]
    public async Task SeveralOnOneDayAreAllKept()
    {
        using var server = new MadeUpServer();
        await server.Weekly();
        await server.Weekly();
        await server.Weekly();
        Assert.Equal(["2030-03-05T130000Z.md", "2030-03-05T140000Z.md", "2030-03-05T150000Z.md"], Notes(server));
    }

    [Theory]
    [InlineData("{")]
    [InlineData("{\"visit\": \"x\"}")]
    [InlineData("{\"at\": \"2031-01-01T00:00:00+00:00\", \"visit\": \"x\"}")] // later than now: with it, nothing would ever be new
    public async Task AMarkThatIsNoUseCountsAsNone(string mark)
    {
        using var server = new MadeUpServer();
        await server.Weekly();
        File.WriteAllText(Path.Combine(server.Data, "weekly/last.json"), mark);
        var note = await server.Weekly(MadeUpServer.OnePortMore(9200));
        Assert.DoesNotContain("no earlier weekly note", note);
        Assert.Contains("could not tell where the last weekly note stood", note);
        AssertNo(note, New, Gone, Back, Worse);
        Assert.Contains("Nothing new", await server.Weekly(MadeUpServer.OnePortMore(9200)));
    }

    [Fact]
    public async Task AMarkThatIsMissingBesideNotesIsNotAFirstNote()
    {
        using var server = new MadeUpServer();
        await server.Weekly();
        File.Delete(Path.Combine(server.Data, "weekly/last.json"));
        Assert.Contains("could not tell where the last weekly note stood", await server.Weekly());
    }

    /// <summary>What is gone is in no full note but the one of the visit that saw it go.</summary>
    [Fact]
    public void WhatIsGoneIsNotSaidToBeInTheFullNote()
    {
        FindingRecord[] all =
        [
            .. Enumerable
                .Range(0, 25)
                .Select(i =>
                    Build.Record("R-REACH-02", $"x{i}", "host.listeners", Build.Earlier.AddDays(-1)) with
                    {
                        StatusId = FindingRecord.Gone,
                        Time = Build.Now.ToUnixTimeMilliseconds(),
                    }
                ),
        ];
        var gone = CheckupTests.Section(Render(all, LastWeek), Gone);
        Assert.Contains("- and 15 more\n", gone + "\n");
        Assert.DoesNotContain("full note", gone);
    }

    [Fact]
    public async Task WorseWithoutAnAnswerIsSaid()
    {
        using var server = new MadeUpServer();
        await server.Weekly(MadeUpServer.DiskAt(82));
        AssertNo(await server.Weekly(MadeUpServer.DiskAt(84)), Worse);
        await server.Visit(MadeUpServer.DiskAt(95)); // by hand, in between
        var note = await server.Weekly(MadeUpServer.DiskAt(96));
        var line = CheckupTests.Section(note, Worse).Split('\n').Single(l => l.Contains("The disk at /"));
        Assert.Contains("Then: 84 % full. Now: 96 % full.", line);
        Assert.Contains(Disk, line);
        Assert.DoesNotContain("Nothing new", note);
        Assert.DoesNotContain(Disk, CheckupTests.Section(note, Yours)); // each item once
        AssertNo(await server.Weekly(MadeUpServer.DiskAt(82)), Worse); // better is not worse
    }

    /// <summary>Somebody switched a paused part of Flux on again, and it hangs. That is another trouble, and no better one.</summary>
    [Theory]
    [InlineData("Progressing")]
    [InlineData("DependencyNotReady")]
    public async Task APartOfFluxThatGoesOnAndHangsIsSaid(string reason)
    {
        using var server = new MadeUpServer();
        await server.Weekly(Flux("True", "ReconciliationSucceeded", "\"suspend\":true"));
        var note = await server.Weekly(Flux("False", reason));
        var line = CheckupTests.Section(note, Worse).Split('\n').Single(l => l.Contains("The Flux kustomization shop"));
        Assert.Contains("Then: is paused. Now: takes too long.", line);
        Assert.DoesNotContain("Nothing new", note);
    }

    /// <summary>Who knows that it is not ready is told nothing new by "too long".</summary>
    [Fact]
    public async Task APartOfFluxThatWasNotReadyAndHangsIsNotWorse()
    {
        using var server = new MadeUpServer();
        await server.Weekly(Flux("False", "BuildFailed"));
        AssertNo(await server.Weekly(Flux("Unknown", "Progressing")), Worse);
    }

    /// <summary>For a container it is better: it got its image, and only restarts now and then.</summary>
    [Fact]
    public void OnlyFromPausedIsTheMildestNoBetter()
    {
        static bool Better(string rule, string fact, string then, string now) =>
            Assert
                .Single(
                    Changes.Between(
                        rule,
                        new Dictionary<string, string> { [fact] = then },
                        new Dictionary<string, string> { [fact] = now }
                    )
                )
                .Better;
        Assert.True(Better("R-QUIET-02", "trouble", "cannot get its image", "has restarted often"));
        Assert.False(Better("R-QUIET-01", "state", RuleTable.Paused, RuleTable.TooLong));
    }

    /// <summary>One part of Flux that says this since long before the first visit.</summary>
    private static FakeRunner Flux(string status, string reason, string spec = "") =>
        CheckupTests
            .FullRunner()
            .With(
                "kubectl.kustomizations",
                FakeRunner.Result(
                    RunOutcome.Ok,
                    FluxAtWorkTests.One(
                        FluxAtWorkTests.Ready(status, reason, "\"2020-01-01T00:00:00Z\""),
                        spec,
                        made: "\"2020-01-01T00:00:00Z\""
                    )
                )
            );

    [Fact]
    public async Task WorseWithAnAnswerIsAskedAgainAndNotListedTwice()
    {
        using var server = new MadeUpServer();
        await server.Weekly(MadeUpServer.DiskAt(82));
        await server.Answer(Disk, "intended");
        AssertNo(await server.Weekly(MadeUpServer.DiskAt(84)), Worse, Back);
        var note = await server.Weekly(MadeUpServer.DiskAt(96));
        AssertNo(note, Worse);
        Assert.Contains("Then: 82 % full. Now: 96 % full.", CheckupTests.Section(note, Back));
    }

    [Theory]
    [InlineData("{")]
    [InlineData(null)]
    public async Task WhenNobodyCanCompareItIsSaid(string? findings)
    {
        using var server = new MadeUpServer();
        await server.Weekly(MadeUpServer.DiskAt(82));
        var file = Directory.EnumerateFiles(server.Data, "findings.json", SearchOption.AllDirectories).Single();
        if (findings is null)
        {
            File.Delete(file);
        }
        else
        {
            File.WriteAllText(file, findings);
        }

        var note = await server.Weekly(MadeUpServer.DiskAt(96));
        AssertNo(note, Worse);
        Assert.Contains("could not compare with the last weekly note", CheckupTests.Section(note, Blind));
    }

    /// <summary>The mark is a file that can be changed by hand, and it names a folder.</summary>
    [Fact]
    public async Task TheMarkCannotLeadSomewhereElse()
    {
        using var server = new MadeUpServer();
        await server.Weekly();
        var file = Path.Combine(server.Data, "weekly/last.json");
        var visit = Path.GetFileName(Directory.EnumerateDirectories(Path.Combine(server.Data, "visits")).Single());
        File.WriteAllText(file, File.ReadAllText(file).Replace(visit, "../visits/" + visit));
        Assert.Contains("could not compare with the last weekly note", await server.Weekly());
    }

    [Fact]
    public async Task EachItemOnceAndEachWithItsId()
    {
        using var server = new MadeUpServer();
        await server.Weekly();
        var note = await server.Weekly(MadeUpServer.OnePortMore(9200));
        Assert.Matches(@"\n- `[0-9a-f]{16}` We cannot see what holds port 9200", CheckupTests.Section(note, New));
        Assert.DoesNotContain("9200", CheckupTests.Section(note, Yours));
        Assert.Contains("yours to decide: 9.", note); // the number in the opening counts it all the same
    }

    [Fact]
    public void WhatIsOursToDoShowsItsIdWhenItIsAskedAgain()
    {
        var record = Build.Record("R-SECRET-01", "file/srv/.env", "host.basics", Build.Earlier.AddDays(-1));
        record = record with
        {
            Unmapped = new Unmapped(
                record.Unmapped.Ours with
                {
                    Decision = new Decision("crew", true),
                    Answer = new Answer(ReplyValue.Intended, Build.Earlier, null, false, Answer.SeverityRose)
                    {
                        ChangedAt = Build.Now,
                    },
                }
            ),
        };
        Assert.Contains($"- `{record.FindingInfo.Uid}` ", CheckupTests.Section(Render([record], LastWeek), Back));
    }

    /// <summary>What is rated low is the owner's too. The weekly note does not list it, and does not say that there is nothing.</summary>
    [Fact]
    public void WithOnlyLowOnesOpenItSaysWhereTheyAre()
    {
        static FindingRecord Low(string subject) =>
            Build.Record("R-REACH-02", subject, "host.listeners", Build.Earlier.AddDays(-1)) with
            {
                SeverityId = 2,
            };
        const string OnlyLow =
            "Nothing that we rate medium or higher. Rated low and yours too, if you want to look: 2. They are in the full note.";
        foreach (var last in new[] { LastWeek, null })
        {
            var yours = CheckupTests.Section(Render([Low("x"), Low("y")], last), Yours);
            Assert.StartsWith(OnlyLow + "\n", yours.Split('\n', 2)[1]);
            Assert.DoesNotContain("Nothing this time", yours);
        }
        Assert.Contains("\nNothing this time.\n", Render([], LastWeek));
        Assert.Contains("\nNothing this time.\n", Render([Low("x") with { StatusId = FindingRecord.Gone }], LastWeek));
        Assert.DoesNotContain("Rated low", Render([Low("x"), Low("y") with { SeverityId = 3 }], LastWeek));
        // Neither what is answered nor what is ours to do is counted.
        var answered = Low("z");
        answered = answered with
        {
            StatusId = FindingRecord.Answered,
            Unmapped = new(
                answered.Unmapped.Ours with
                {
                    Answer = new Answer(ReplyValue.Intended, Build.Earlier, null, true, null),
                }
            ),
        };
        var crew = Build.Record("R-BACK-02", "ours", "docker", Build.Earlier.AddDays(-1)) with { SeverityId = 2 };
        crew = crew with { Unmapped = new(crew.Unmapped.Ours with { Decision = new Decision("crew", true) }) };
        Assert.Contains(OnlyLow, Render([Low("x"), Low("y"), answered, crew], LastWeek));
    }

    /// <summary>When everything there is to decide is new, "Nothing this time" would be wrong.</summary>
    [Fact]
    public void AllThatIsYoursIsListedAbove()
    {
        var yours = CheckupTests.Section(Render([Build.Record("R-REACH-02", "x", "host.listeners")], LastWeek), Yours);
        Assert.DoesNotContain("Nothing this time", yours);
        Assert.Contains("above", yours);
    }

    [Fact]
    public void ReasonsAreCutBetweenWords()
    {
        var words = string.Join(' ', Enumerable.Range(0, 40).Select(i => "word" + i));
        var note = Render(
            [],
            LastWeek,
            Build
                .Kube()
                .With(new Gap("a", words), new Gap("b", words + "x"), new Gap("c", words + "y"), new Gap("d", "short"))
        );
        var lines = CheckupTests.Section(note, Blind).Split('\n').Where(l => l.EndsWith('…')).ToList();
        Assert.Equal(3, lines.Count);
        Assert.All(lines, l => Assert.Contains(l.Split(' ')[^1].TrimEnd('…'), words.Split(' ')));
    }

    [Fact]
    public void HostileNamesStayPlain()
    {
        var hostile =
            "x](http://evil.example) <img src=x onerror=1>\n# Yours to decide {title} | `code` "
            + new string('y', 300)
            + "\u200B\u202E";
        Observation[] seen =
        [
            .. Build.Docker(Build.Container(hostile, privileged: true, health: false, project: "")),
            .. Build.Kube(
                Build.Workload(Build.KContainer(hostile, runAsUser: null)) with
                {
                    Name = hostile,
                    Namespace = hostile,
                }
            ),
            .. Build.Basics(units: [hostile], groups: ("docker", [hostile])).With(new Gap(hostile, hostile)),
        ];
        var found = Checker.Run(seen, Build.Now).Found;
        // As new, as gone, and as asked again.
        var asked = found.Select(f =>
            f with
            {
                FindingInfo = f.FindingInfo with { FirstSeenTime = 0 },
                Unmapped = new Unmapped(
                    f.Unmapped.Ours with
                    {
                        Answer = new Answer(ReplyValue.Intended, Build.Earlier, hostile, false, Answer.SeverityRose)
                        {
                            ChangedAt = Build.Now,
                        },
                    }
                ),
            }
        );
        FindingRecord[] all = [.. found, .. found.Select(f => f with { StatusId = FindingRecord.Gone })];
        var again = Render([.. asked], LastWeek, seen);
        Assert.Contains("{title}", CheckupTests.Section(again, Back));
        var change = NoteRenderer.ThenAndNow(
            all[0],
            [new Change("process", hostile, hostile, Rose: false, Better: false)]
        );
        Assert.Contains("{title}", change);
        Assert.All(["<img", "](http", "http://evil", "\u200B", "\u202E", "\n# Yours"], bad =>
            Assert.DoesNotContain(bad, change)
        );
        Assert.All(["<img", "](http", "http://evil", "\u200B", "\u202E", "\n# Yours"], bad =>
            Assert.DoesNotContain(bad, again)
        );
        var note = Render(all, LastWeek, seen);
        Assert.All(["<img", "](http", "http://evil", "\u200B", "\u202E", "\n# Yours"], bad =>
            Assert.DoesNotContain(bad, note)
        );
        Assert.Contains("{title}", note);
        Assert.All(note.Split('\n'), l => Assert.True(l.Length <= 400, l));
    }

    [Fact]
    public async Task NoCanary()
    {
        using var server = new MadeUpServer();
        await server.Weekly();
        var note = await server.Weekly(MadeUpServer.OnePortMore(9200));
        Canary.AssertNone([
            note,
            .. Directory.EnumerateFiles(server.Data, "*", SearchOption.AllDirectories).Select(File.ReadAllText),
        ]);
    }

    [Fact]
    public void WordingRulesHold()
    {
        foreach (var seen in RuleTests.All.Select(c => c.Seen))
        {
            var found = Checker.Run(seen, Build.Now).Found;
            foreach (var mark in new[] { null, LastWeek })
            {
                var note = Render(found, mark, seen);
                Assert.DoesNotContain("!", note);
                Assert.DoesNotContain("{", note);
                Assert.DoesNotMatch(@"\p{So}|\p{Cs}", note);
                Assert.DoesNotMatch(
                    new Regex(@"\b(AI|powered|smart|revolution|seamless)\b", RegexOptions.IgnoreCase),
                    note
                );
            }
        }
    }

    [Fact]
    public async Task NoteGoesToAFile()
    {
        using var server = new MadeUpServer();
        using var place = new TempTree();
        var file = Path.Combine(place.Root, "weekly.md");
        var printed = await server.Weekly(more: ["--out", file]);
        Assert.Contains(file, printed);
        Assert.StartsWith("# Weekly note", File.ReadAllText(file));
    }

    [Fact]
    public async Task WrongFlagIsUsage()
    {
        using var server = new MadeUpServer();
        await server.Weekly(code: 2, more: ["--often", "x"]);
        Assert.False(Directory.Exists(server.Data));
    }

    [Fact]
    public async Task TheFullNoteDoesNotMoveTheMark()
    {
        using var server = new MadeUpServer();
        await server.Weekly();
        var mark = Mark(server);
        await server.Visit();
        Assert.Equal(mark, Mark(server));
        Assert.Equal(["2030-03-05T130000Z.md"], Notes(server));
    }

    [Fact]
    public async Task Goldens()
    {
        using var server = new MadeUpServer();
        string Plain(string note) => note.Replace(server.Data, "/srv/senn");
        await Golden.Check("note/weekly-first.golden.md", Plain(await server.Weekly()));
        await server.Answer(Port, "intended", "--why", "the monitoring server asks this port");
        await Golden.Check("note/weekly-quiet.golden.md", Plain(await server.Weekly()));
        await server.Visit(MadeUpServer.OnePortMore(9300));
        await server.Visit(MadeUpServer.OnePortMore(9200));
        // The disk fills up, one port more, and another program where the owner knew one.
        var ports =
            Fixture.Text("host/ss_tcp.txt").Replace("node_exporter", "nc") + "LISTEN 0 1 0.0.0.0:9200 0.0.0.0:*\n";
        await Golden.Check(
            "note/weekly.golden.md",
            Plain(await server.Weekly(MadeUpServer.DiskAt(96).With("ss.tcp", FakeRunner.Result(RunOutcome.Ok, ports))))
        );
    }
}
