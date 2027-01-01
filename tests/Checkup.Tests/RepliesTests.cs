using System.Text.Json;
using Checkup.Answers;
using Checkup.Json;
using Checkup.Notes;
using Checkup.Probes;
using Checkup.Records;
using Checkup.Run;
using Checkup.Tests.Support;

namespace Checkup.Tests;

public class RepliesTests
{
    private const string Yours = "Yours to decide",
        Told = "What you told us",
        All = "Everything we saw",
        Crew = "What we would do";
    private const string Port = MadeUpServer.Port;
    private static readonly DateTimeOffset Now = FixedClock.Now;

    private static int Rows(string note) => CheckupTests.Section(note, All).Split("\n- `").Length - 1;

    private static void AssertNoSection(string note, string title) => Assert.DoesNotContain("## " + title, note);

    [Fact]
    public async Task IntendedMovesItDownNotOut()
    {
        using var server = new MadeUpServer();
        var before = await server.Visit();
        Assert.Contains("9100", CheckupTests.Section(before, Yours));
        AssertNoSection(before, Told);
        await server.Answer(Port, "intended", "--why", "the monitoring asks it");
        var after = await server.Visit();
        Assert.DoesNotContain("9100", CheckupTests.Section(after, Yours));
        Assert.DoesNotContain("9100", CheckupTests.Section(after, Crew));
        var told = CheckupTests.Section(after, Told);
        Assert.Contains("node_exporter listens on port 9100", told);
        Assert.Contains("the monitoring asks it", told);
        Assert.Contains("5 March 2030", told);
        Assert.Equal(Rows(before), Rows(after));
        Assert.Contains("intended", CheckupTests.Section(after, All).Split('\n').Single(l => l.Contains(Port)));
        Assert.Contains("\n- port 9100 (tcp)", after); // and the reach map does not change
        Assert.True(
            after.IndexOf("## What we could not see", StringComparison.Ordinal)
                < after.IndexOf("## " + Told, StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task RecordSaysSo()
    {
        using var server = new MadeUpServer();
        await server.Visit();
        await server.Answer(Port, "intended");
        await server.Visit();
        var record = server.Record(Port);
        Assert.Equal(3, record.StatusId);
        Assert.Equal(
            (ReplyValue.Intended, Now.AddHours(1), true, null),
            (
                record.Unmapped.Ours.Answer!.Value,
                record.Unmapped.Ours.Answer.At,
                record.Unmapped.Ours.Answer.Holds,
                record.Unmapped.Ours.Answer.ChangedHow
            )
        );
        Schema.AssertValid(record);
        using var json = JsonDocument.Parse(Schema.Json(record));
        Assert.Equal(
            "intended",
            json.RootElement.GetProperty("unmapped")
                .GetProperty("senn")
                .GetProperty("answer")
                .GetProperty("value")
                .GetString()
        );
    }

    [Fact]
    public async Task SeverityRisingBringsItBack()
    {
        using var server = new MadeUpServer();
        await server.Visit();
        await server.Answer(Port, "intended");
        server.AnsweredWhen(Port, was: "\"severity_id\": 2", isNow: "\"severity_id\": 3");
        var note = await server.Visit();
        var record = server.Record(Port);
        Assert.Equal(
            (2, false, "severity_rose"),
            (record.StatusId, record.Unmapped.Ours.Answer!.Holds, record.Unmapped.Ours.Answer.ChangedHow)
        );
        Schema.AssertValid(record);
        var yours = CheckupTests.Section(note, Yours);
        Assert.Contains("9100", yours);
        Assert.Contains("5 March 2030", yours);
        Assert.Contains("more severe", yours);
        AssertNoSection(note, Told);
    }

    /// <summary>The time it stopped is when it was first seen, and not every visit after that. The weekly note counts by it.</summary>
    [Fact]
    public async Task WhenItStoppedHoldingStays()
    {
        using var server = new MadeUpServer();
        await server.Visit();
        await server.Answer(Port, "intended");
        server.AnsweredWhen(Port, was: "\"severity_id\": 2", isNow: "\"severity_id\": 3");
        await server.Visit();
        var stopped = server.At;
        await server.Visit();
        Assert.Equal(stopped, server.Record(Port).Unmapped.Ours.Answer!.ChangedAt);
        await server.Answer(Port, "intended"); // what is true now is accepted
        await server.Visit();
        Assert.Equal((3, null), (server.Record(Port).StatusId, server.Record(Port).Unmapped.Ours.Answer!.ChangedAt));
    }

    private static Reply ReplyTo(FindingRecord r, int? severity = null, string? special = null) =>
        new(
            r.FindingInfo.Uid,
            ReplyValue.Intended,
            Build.Now,
            null,
            r.FindingInfo.Analytic.Uid,
            r.Resources[0].Uid,
            new Answers.Seen(severity ?? r.SeverityId, special, new Dictionary<string, string>())
        );

    [Fact]
    public void CaseChangeBringsItBack()
    {
        var onItsOwn = Assert.Single(
            Rules
                .Checker.Run(Build.Kube(Build.Workload(Build.KContainer(probes: true, hostPorts: [5432]))), Build.Now)
                .Found,
            f => f.FindingInfo.Analytic.Uid == "R-REACH-04"
        );
        var wholeNetwork = Assert.Single(
            Rules.Checker.Run(Build.Kube(Build.Workload(Build.Healthy) with { HostNetwork = true }), Build.Now).Found,
            f => f.FindingInfo.Analytic.Uid == "R-REACH-04"
        );
        Assert.Equal(onItsOwn.FindingInfo.Uid, wholeNetwork.FindingInfo.Uid);
        Assert.True(Replies.Holds(ReplyTo(onItsOwn, special: "host_port"), onItsOwn, out var how, out _));
        Assert.Null(how);
        Assert.False(Replies.Holds(ReplyTo(onItsOwn, special: "host_port"), wholeNetwork, out how, out _));
        Assert.Equal("case_changed", how);
        Assert.False(Replies.Holds(ReplyTo(wholeNetwork), onItsOwn, out _, out _));
    }

    [Fact]
    public void LowerSeverityKeepsIt()
    {
        var record = Build.Record("R-REACH-01", "x", "host.listeners");
        Assert.True(Replies.Holds(ReplyTo(record, severity: 4), record, out _, out _));
        Assert.True(Replies.Holds(ReplyTo(record, severity: 3), record, out _, out _));
        Assert.False(Replies.Holds(ReplyTo(record, severity: 2), record, out var how, out _));
        Assert.Equal("severity_rose", how);
    }

    [Fact]
    public async Task AnswerSurvivesTwoVisits()
    {
        using var server = new MadeUpServer();
        await server.Visit();
        var first = server.Record(Port).FindingInfo.FirstSeenTime;
        await server.Answer(Port, "intended", "--why", "mine");
        for (var i = 0; i < 2; i++)
        {
            await server.Visit();
            var record = server.Record(Port);
            Assert.Equal(
                (3, "mine", first),
                (record.StatusId, record.Unmapped.Ours.Answer!.Why, record.FindingInfo.FirstSeenTime)
            );
        }
        await server.Answer(Port, "clear");
        var note = await server.Visit();
        Assert.Equal(2, server.Record(Port).StatusId);
        Assert.Null(server.Record(Port).Unmapped.Ours.Answer);
        Assert.Contains("9100", CheckupTests.Section(note, Yours));
    }

    [Fact]
    public async Task BlindProbeKeepsBoth()
    {
        using var server = new MadeUpServer();
        await server.Visit();
        await server.Answer(Port, "intended");
        var note = await server.Visit(MadeUpServer.BlindToPorts());
        var record = server.Record(Port);
        Assert.Equal(3, record.StatusId);
        Assert.StartsWith("not checked this time: ", record.StatusDetail);
        Schema.AssertValid(record);
        Assert.Contains("We could not check this one again", CheckupTests.Section(note, Told));
        // Taken back while nobody can look: it is open again, and still not checked.
        await server.Answer(Port, "clear");
        await server.Visit(MadeUpServer.BlindToPorts());
        Assert.Equal(2, server.Record(Port).StatusId);
        Assert.Null(server.Record(Port).Unmapped.Ours.Answer);
        Assert.NotNull(server.Record(Port).StatusDetail);
    }

    /// <summary>Saying "intended" to a blind area must not make it read as clean.</summary>
    [Fact]
    public async Task AnAnsweredBlindSpotIsStillABlindSpot()
    {
        using var server = new MadeUpServer();
        await server.Visit(MadeUpServer.BlindToPorts());
        var blind = new RecordStore(server.Data)
            .Load()
            .Values.First(r => r.FindingInfo.Analytic.Uid == "R-BLIND-01")
            .FindingInfo.Uid;
        await server.Answer(blind, "intended");
        var note = await server.Visit(MadeUpServer.BlindToPorts());
        Assert.Contains("ss is not installed", CheckupTests.Section(note, "What we could not see"));
        Assert.Contains("Areas we could not see: ", note.Split("\n## ")[0]);
    }

    [Fact]
    public async Task GoneRetiresTheAnswer()
    {
        using var server = new MadeUpServer();
        await server.Visit();
        await server.Answer(Port, "intended");
        await server.Visit();
        await server.Visit(MadeUpServer.NoPort());
        Assert.Equal(4, server.Record(Port).StatusId);
        Assert.False(File.Exists(Path.Combine(server.Data, "answers", Port + ".json")));
        Assert.Single(Directory.EnumerateFiles(Path.Combine(server.Data, "answers/past")));
        var note = await server.Visit();
        Assert.Equal(1, server.Record(Port).StatusId);
        Assert.Null(server.Record(Port).Unmapped.Ours.Answer);
        Assert.Contains("9100", CheckupTests.Section(note, Yours));
    }

    /// <summary>The visit was saved, and then the answer could not be put away. It must not count for what comes back.</summary>
    [Fact]
    public async Task AnAnswerThatWasLeftBehindDoesNotCount()
    {
        using var server = new MadeUpServer();
        await server.Visit();
        await server.Answer(Port, "intended");
        var file = Path.Combine(server.Data, "answers", Port + ".json");
        var reply = File.ReadAllText(file);
        await server.Visit(MadeUpServer.NoPort());
        File.WriteAllText(file, reply);
        await server.Visit();
        Assert.Equal(1, server.Record(Port).StatusId);
        Assert.False(File.Exists(file));
    }

    /// <summary>Without its record nobody knows whether the finding was gone in between. Asking once more is the safe side.</summary>
    [Fact]
    public async Task ADamagedRecordIsAskedAgain()
    {
        using var server = new MadeUpServer();
        await server.Visit();
        await server.Answer(Port, "intended");
        File.WriteAllText(Path.Combine(server.Data, "records", Port + ".json"), "{");
        var note = await server.Visit();
        Assert.Equal(1, server.Record(Port).StatusId);
        Assert.Contains("9100", CheckupTests.Section(note, Yours));
        await server.Visit();
        Assert.Equal(2, server.Record(Port).StatusId); // it does not count on a later visit either
        // It was our record that was damaged. That is no reason to put the owner's answer away.
        Assert.True(File.Exists(Path.Combine(server.Data, "answers", Port + ".json")));
        Assert.False(Directory.Exists(Path.Combine(server.Data, "answers/past")));
    }

    [Fact]
    public async Task ADamagedRecordAndAFindingThatWentAndCameBack()
    {
        using var server = new MadeUpServer();
        await server.Visit();
        await server.Answer(Port, "intended");
        File.WriteAllText(Path.Combine(server.Data, "records", Port + ".json"), "{");
        await server.Visit(MadeUpServer.NoPort());
        await server.Visit();
        Assert.Equal(1, server.Record(Port).StatusId);
        Assert.Null(server.Record(Port).Unmapped.Ours.Answer);
    }

    /// <summary>answers/past is a file, so no answer can ever be put away. It still does not count, on no later visit either.</summary>
    [Fact]
    public async Task AnAnswerThatCannotBePutAwayIsSaidAndDoesNotCount()
    {
        using var server = new MadeUpServer();
        await server.Visit();
        await server.Answer(Port, "intended");
        File.WriteAllText(Path.Combine(server.Data, "answers/past"), "");
        var note = await server.Visit(MadeUpServer.NoPort()); // ends with exit 0
        Assert.Contains("could not put away", CheckupTests.Section(note, "What we could not see"));
        var saved = Directory
            .EnumerateFiles(server.Data, "note.md", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal)
            .Last();
        Assert.Equal(note, server.Named(File.ReadAllText(saved)));
        for (var i = 0; i < 2; i++)
        {
            note = await server.Visit();
            Assert.Contains("9100", CheckupTests.Section(note, Yours));
        }
    }

    [Fact]
    public async Task AnswersArePutAwayOnlyAfterTheVisitIsSaved()
    {
        using var server = new MadeUpServer();
        await server.Visit();
        await server.Answer(Port, "intended");
        // Files where the folder of the next visit should be, and wherever it could go instead.
        for (var i = 0; i < CheckupCommand.MostAtOnce; i++)
        {
            var id = CheckupCommand.IdOf(server.At.AddHours(1).AddMilliseconds(i));
            File.WriteAllText(Path.Combine(server.Data, "visits", id), "");
        }

        await server.Visit(MadeUpServer.NoPort(), code: 1);
        Assert.True(File.Exists(Path.Combine(server.Data, "answers", Port + ".json")));
        Assert.False(Directory.Exists(Path.Combine(server.Data, "answers/past")));
    }

    [Fact]
    public async Task AVisitClosesTheFoldersToOthers()
    {
        using var server = new MadeUpServer();
        await server.Weekly();
        await server.Answer(Port, "intended");
        await server.Answer(Port, "wrong");
        string[] folders = ["answers", "answers/past", "weekly"];
        foreach (var f in folders)
        {
            File.SetUnixFileMode(Path.Combine(server.Data, f), (UnixFileMode)0b111_101_101);
        }

        await server.Visit();
        Assert.All(folders, f =>
            Assert.Equal((UnixFileMode)0b111_000_000, File.GetUnixFileMode(Path.Combine(server.Data, f)))
        );
    }

    /// <summary>The disk itself fills up. Nobody touches the answer.</summary>
    [Fact]
    public async Task TheSentenceSaysWhatChanged()
    {
        const string disk = "7ae901bbac3461ba";
        using var server = new MadeUpServer();
        await server.Visit(MadeUpServer.DiskAt(91));
        await server.Answer(disk, "intended");
        Assert.DoesNotContain(
            "The disk at /",
            CheckupTests.Section(await server.Visit(MadeUpServer.DiskAt(94)), Yours)
        );
        var yours = CheckupTests.Section(await server.Visit(MadeUpServer.DiskAt(100)), Yours);
        Assert.Contains("Then: 91 % full. Now: 100 % full.", yours);
        var json = Schema.Json(server.Record(disk));
        Schema.AssertValid(json);
        Assert.Contains("\"changed_how\": \"level_rose\"", json);
        Assert.Contains("\"used_percent\"\n", json[json.IndexOf("changed_facts", StringComparison.Ordinal)..]);
        await server.Answer(disk, "intended"); // this state is accepted too
        Assert.DoesNotContain(
            "The disk at /",
            CheckupTests.Section(await server.Visit(MadeUpServer.DiskAt(100)), Yours)
        );
    }

    [Fact]
    public async Task ADamagedAnswerIsSaidInTheNote()
    {
        using var server = new MadeUpServer();
        await server.Visit();
        await server.Answer(Port, "intended");
        File.WriteAllText(Path.Combine(server.Data, "answers", Port + ".json"), "{");
        var note = await server.Visit();
        Assert.Contains("9100", CheckupTests.Section(note, Yours));
        Assert.Contains("1 of your answers", CheckupTests.Section(note, "What we could not see"));
    }

    [Fact]
    public void MergeTreatsAnsweredAsOpen()
    {
        var record = Build.Record("R-REACH-01", "x", "host.listeners", Build.Earlier) with { StatusId = 3 };
        var prev = new Dictionary<string, FindingRecord> { [record.FindingInfo.Uid] = record };
        Assert.Equal(4, Assert.Single(Lifecycle.Merge(prev, [], [], Build.Now)).StatusId);
        var again = Assert.Single(
            Lifecycle.Merge(prev, [Build.Record("R-REACH-01", "x", "host.listeners")], [], Build.Now)
        );
        Assert.Equal((2, record.FindingInfo.FirstSeenTime), (again.StatusId, again.FindingInfo.FirstSeenTime));
    }

    [Fact]
    public void OldRecordsStillLoad()
    {
        var record = JsonSerializer.Deserialize(
            Fixture.Text("record/before-answers.json"),
            CheckupJson.Default.FindingRecord
        )!;
        Assert.True(record.IsWhole());
        Assert.Null(record.Unmapped.Ours.Answer);
        Assert.Equal(Fixture.Text("record/before-answers.json"), Schema.Json(record));
    }

    /// <summary>A record file can be changed by hand. What does not fit together is not ours.</summary>
    [Fact]
    public void AnAnswerThatMakesNoSenseIsNotWhole()
    {
        var plain = Build.Record("R-REACH-01", "x", "host.listeners");
        FindingRecord With(int status, Answer? answer) =>
            plain with
            {
                StatusId = status,
                Unmapped = new Unmapped(plain.Unmapped.Ours with { Answer = answer }),
            };
        var holds = new Answer(ReplyValue.Wrong, Build.Now, null, true, null);
        Assert.True(With(3, holds).IsWhole());
        Assert.True(
            With(2, holds with { Holds = false, ChangedHow = "severity_rose", ChangedAt = Build.Now }).IsWhole()
        );
        Assert.False(With(3, null).IsWhole());
        Assert.False(With(3, holds with { Holds = false, ChangedHow = "severity_rose" }).IsWhole());
        Assert.False(With(2, holds with { Holds = false, ChangedHow = "{title}" }).IsWhole());
        Assert.False(With(2, holds with { Holds = false }).IsWhole());
    }

    [Fact]
    public async Task WrongIsListedApart()
    {
        using var server = new MadeUpServer();
        await server.Visit();
        await server.Answer(Port, "wrong");
        var told = CheckupTests.Section(await server.Visit(), Told);
        Assert.Contains("You told us these are not true", told);
        Assert.DoesNotContain("meant to be", told);
    }

    [Fact]
    public async Task AnswersShowsWhetherItHolds()
    {
        using var server = new MadeUpServer();
        await server.Visit();
        await server.Answer(Port, "intended");
        async Task<string> Line() =>
            (await AnswerCommandTests.Cli(server.Data, server.At, "answers"))
                .Out.Split('\n')
                .Single(l => l.Contains(Port));
        Assert.Contains("  holds  ", await Line());
        server.AnsweredWhen(Port, was: "\"severity_id\": 2", isNow: "\"severity_id\": 3");
        Assert.Contains("more severe now", await Line());
    }

    /// <summary>A reason is the owner's own text, and still only text in the note.</summary>
    [Fact]
    public async Task TheReasonStaysPlain()
    {
        using var server = new MadeUpServer();
        await server.Visit();
        await server.Answer(
            Port,
            "intended",
            "--why",
            "# x](http://evil.example) <img src=x> {title}\n## Yours to decide"
        );
        var note = await server.Visit();
        Assert.DoesNotContain("<img", note);
        Assert.DoesNotContain("](http", note);
        Assert.DoesNotContain("http://evil", note);
        Assert.Contains("{title}", note);
        Assert.Equal(2, note.Split("\n## Yours to decide").Length);
    }

    /// <summary>One of thirty is answered: the item stays, and counts one less.</summary>
    [Fact]
    public void AnAnswerTakesOneOutOfAGroup()
    {
        var found = Rules
            .Checker.Run(
                Build.Listeners(("tcp", "0.0.0.0", 9100), ("tcp", "0.0.0.0", 9101), ("tcp", "0.0.0.0", 9102)),
                Build.Now
            )
            .Found;
        var (records, _) = Replies.Apply(
            found,
            new Dictionary<string, Reply> { [Port] = ReplyTo(found.Single(f => f.FindingInfo.Uid == Port)) },
            new Dictionary<string, FindingRecord>(),
            Build.Now
        );
        var note = NoteRenderer.Render(Build.Visit("v", [.. records]));
        var yours = CheckupTests.Section(note, Yours);
        Assert.Contains("what holds 2 ports, on", yours);
        Assert.DoesNotContain("9100", yours);
        Assert.Contains("yours to decide: 1.", note);
    }

    [Fact]
    public async Task AnsweredNoteMatchesGolden()
    {
        using var server = new MadeUpServer();
        await server.Visit();
        await server.Answer(Port, "intended", "--why", "the monitoring server asks this port");
        await Golden.Check("note/answered.golden.md", await server.Visit());
    }
}
