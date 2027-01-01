using Checkup.Answers;
using Checkup.Notes;
using Checkup.Probes;
using Checkup.Reach;
using Checkup.Records;
using Checkup.Tests.Support;
using static Checkup.Tests.SamePortTests;

namespace Checkup.Tests;

/// <summary>What is wrong with our own files is said, and a file of another visit is not taken for one of this visit.</summary>
public class ViewOwnFilesTests
{
    private const string NotWhole =
        "The newest visit is not saved as a whole. It is being saved right now, or it was cut off. Try again in a minute, and if this stays, run \"senn checkup\" for a new one.\n";

    private static string FileOf(SeenServer server, Visit visit, string name) =>
        Path.Combine(server.Data, "visits", visit.Id, name);

    private static LastVisitIs StateOf(string data) => new RecordStore(data).ReadLastVisit().Is;

    private static ViewFinding Finding(ViewDocument view, FindingRecord r) =>
        view.Questions.Concat(view.Everything).Single(f => f.Id == r.FindingInfo.Uid);

    private static ViewTile Since(ViewDocument view) => view.Tiles.Single(t => t.Key == ViewTile.SinceLastVisit);

    private static string NotSeen(ViewDocument view) => string.Join("\n", view.CouldNotSee.Select(s => s.Words));

    // ---- a visit that is not whole ----

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task ANewestVisitWithoutItsFindingsIsNotSkipped(int visits)
    {
        using var server = new SeenServer();
        Visit? last = null;
        for (var i = 0; i < visits; i++)
        {
            last = await server.Visit(Ss(Tcp("nc", 9100)));
        }

        File.Delete(FileOf(server, last!, "findings.json"));
        Assert.Equal((2, "", NotWhole), await ViewCommandTests.View(server.Data));
    }

    /// <summary>Whatever else somebody keeps there is no visit of ours.</summary>
    [Fact]
    public async Task AFolderWithAnotherNameIsNoVisit()
    {
        using var server = new SeenServer();
        await server.Visit(Ss(Tcp("nc", 9100)));
        Directory.CreateDirectory(Path.Combine(server.Data, "visits", "old copies"));
        Assert.Equal(LastVisitIs.Whole, StateOf(server.Data));
    }

    /// <summary>Whoever looks while a visit is being saved sees that, and never half of it.</summary>
    [Fact]
    public void TheFindingsAreTheLastFileOfAVisit()
    {
        using var tree = new TempTree();
        var visit = Build.Visit(
            Build.Now.UtcDateTime.ToString("yyyyMMdd'T'HHmmss.fff'Z'"),
            Build.Record("R-REACH-01", "a", "host.listeners")
        );
        var seen = new List<(string, LastVisitIs)>();
        new RecordStore(tree.Root, beforeMove: path =>
        {
            if (Path.GetDirectoryName(path) != tree.Root)
            {
                seen.Add((Path.GetFileName(path), StateOf(tree.Root)));
            }
        }).SaveVisit(visit);
        Assert.Equal(
            [
                ("observations.json", LastVisitIs.NotWhole),
                ("visit.json", LastVisitIs.NotWhole),
                ("reach.json", LastVisitIs.NotWhole),
                ("note.md", LastVisitIs.NotWhole),
                ("trail.jsonl", LastVisitIs.NotWhole),
                ("findings.json", LastVisitIs.NotWhole),
                (visit.Records[0].FindingInfo.Uid + ".json", LastVisitIs.Whole),
            ],
            seen
        );
    }

    // ---- files of another visit ----

    [Theory]
    [InlineData("findings.json")]
    [InlineData("observations.json")]
    [InlineData("reach.json")]
    public async Task AFileOfAnotherVisitIsNoticed(string name)
    {
        using var server = new SeenServer();
        var first = await server.Visit(Ss(Tcp("nc", 9100)));
        var second = await server.Visit(
            Ss(Tcp("nc", 9100), Tcp("chatd", 5222)),
            Build.Docker(Build.Container("a", user: "root"))
        );
        Assert.Equal(LastVisitIs.Whole, StateOf(server.Data));
        File.Copy(FileOf(server, first, name), FileOf(server, second, name), overwrite: true);
        Assert.Equal(LastVisitIs.Damaged, StateOf(server.Data));
    }

    [Theory]
    [InlineData("findings.json")]
    [InlineData("observations.json")]
    public async Task AnEmptyListIsNoticed(string name)
    {
        using var server = new SeenServer();
        var visit = await server.Visit(Ss(Tcp("nc", 9100)));
        File.WriteAllText(FileOf(server, visit, name), "[]");
        Assert.Equal(LastVisitIs.Damaged, StateOf(server.Data));
    }

    /// <summary>Nothing changed between the two, so there are as many. Each finding has the time of its visit.</summary>
    [Fact]
    public async Task FindingsOfAnotherVisitAreNoticedWhenTheyAreAsMany()
    {
        using var server = new SeenServer();
        var first = await server.Visit(Ss(Tcp("nc", 9100)));
        var second = await server.Visit(Ss(Tcp("nc", 9100)));
        Assert.Equal(first.Records.Count, second.Records.Count);
        File.Copy(FileOf(server, first, "findings.json"), FileOf(server, second, "findings.json"), overwrite: true);
        Assert.Equal(LastVisitIs.Damaged, StateOf(server.Data));
    }

    // ---- what broke since ----

    /// <summary>The name of the file still says whose answer it was, and when it was put away.</summary>
    [Fact]
    public async Task ABrokenAnswerThatWasTakenBackDoesNotLookAsIfItHeld()
    {
        using var server = new SeenServer();
        var seen = Ss(Tcp("nc", 9100));
        var first = await server.Visit(seen);
        await server.Answer(first.Records[0], "intended", "it is so");
        await server.Visit(seen);
        await server.Answer(first.Records[0], "clear");
        var whole = Finding(ReadAgain.View(server.Data), first.Records[0]);
        Assert.NotNull(whole.Later);

        File.WriteAllText(Directory.GetFiles(Path.Combine(server.Data, "answers", "past")).Single(), "{");
        var view = ReadAgain.View(server.Data);
        Assert.Equal(whole.Later, Finding(view, first.Records[0]).Later);
        Assert.Contains("taken back or put away, and that we could not read: 1.", NotSeen(view));
    }

    /// <summary>The next visit asks again, so the page may not show it as answered until then.</summary>
    [Fact]
    public async Task ABrokenAnswerDoesNotLookAsIfItHeld()
    {
        using var server = new SeenServer();
        var seen = Ss(Tcp("nc", 9100));
        var first = await server.Visit(seen);
        await server.Answer(first.Records[0], "intended", "it is so");
        await server.Visit(seen);
        var file = Path.Combine(server.Data, "answers", first.Records[0].FindingInfo.Uid + ".json");
        File.WriteAllText(file, "{");
        var changed = server.At.AddHours(3);
        File.SetLastWriteTimeUtc(file, changed.UtcDateTime);
        var view = ReadAgain.View(server.Data);
        Assert.Equal(new ViewLater(ViewFindings.At(changed), null), Finding(view, first.Records[0]).Later);
        Assert.Contains("We could not read 1 of your answers, so we ask again.", NotSeen(view));

        // From a backup it can have an older time. When the visit was made, it still held.
        File.SetLastWriteTimeUtc(file, server.At.AddDays(-9).UtcDateTime);
        view = ReadAgain.View(server.Data);
        Assert.Equal(new ViewLater(ViewFindings.At(server.At), null), Finding(view, first.Records[0]).Later);
    }

    /// <summary>What is gone since a weekly note stands only in our records.</summary>
    [Fact]
    public async Task ABrokenRecordAfterAWeeklyNoteIsSaidAtTheNumber()
    {
        using var server = new MadeUpServer();
        await server.Weekly();
        await server.Visit(MadeUpServer.NoPort());
        await server.Weekly(MadeUpServer.NoPort());
        const string Doubt = "We could not read all of our own records, so more may be new or gone.";
        var view = ReadAgain.View(server.Data);
        Assert.Contains(view.Everything, f => f.Id == MadeUpServer.Port && f.Since == ViewFinding.Gone);
        Assert.DoesNotContain(Doubt, Since(view).CouldNotSee?.Words ?? "");

        File.WriteAllText(Path.Combine(server.Data, "records", MadeUpServer.Port + ".json"), "{");
        view = ReadAgain.View(server.Data);
        Assert.DoesNotContain(view.Everything, f => f.Id == MadeUpServer.Port);
        Assert.Contains(Doubt, Since(view).CouldNotSee!.Words);
        Assert.Contains("Our own records from earlier visits: 1 could not be read.", NotSeen(view));
    }

    /// <summary>Two names that differ only in a secret are one in every file of ours.</summary>
    [Fact]
    public async Task ThingsThatFellTogetherAreCounted()
    {
        string[] names = ["ghp_0123456789abcdefghij0123456789abcdef", "ghp_9876543210abcdefghij0123456789abcdef"];
        using var server = new SeenServer();
        await server.Visit(Build.Docker([.. names.Select(n => Build.Container(n, user: "root"))]));
        Assert.Contains("so they are not in this file: 1.", NotSeen(ReadAgain.View(server.Data)));
    }

    // ---- what the visit itself could not do with them ----

    [Fact]
    public void WhatTheVisitCouldNotReadOfOurOwnFilesIsInTheList()
    {
        var visit = ViewBuilderTests.Many(1, 0, 0) with { DamagedRecords = 2, DamagedReplies = 3, LeftReplies = 4 };
        var said = NotSeen(Of(visit));
        Assert.All(NoteRenderer.OwnFiles(visit).ToList(), own => Assert.Contains(Sentence.Read(own.Text).Words, said));
        // Broken then and still broken: that is one file, and not two.
        said = NotSeen(Of(visit, new(new Dictionary<string, Reply>(), []) { BrokenRecords = 1 }));
        Assert.Contains("Our own records from earlier visits: 2 could not be read.", said);
    }

    /// <summary>A group that may miss rows says so. When no area gave a reason, the group is the only place that has it.</summary>
    [Fact]
    public void WhyRowsMayBeMissingIsInTheListToo()
    {
        var visit = ViewBuilderTests.Many(1, 0, 0);
        Assert.Empty(Of(visit).CouldNotSee);
        var view = Of(visit with { Reach = visit.Reach with { Unread = [new Unread(UnreadPart.Docker, 1, [])] } });
        Assert.Empty(view.SeenInPart);
        Assert.Equal("We could not see, or only in part: what runs in Docker.", Assert.Single(view.CouldNotSee).Words);
    }

    // ---- new and gone ----

    /// <summary>The port has another program now. Its old finding is over, and the port is not.</summary>
    [Fact]
    public async Task AFindingWhosePortIsStillOpenIsNotGone()
    {
        using var server = new SeenServer();
        await server.Visit(Ss(Tcp("nc", 9100)));
        var second = await server.Visit(Ss(Tcp("nc", 9100, "203.0.113.9")));
        var over = Assert.Single(second.Records, r => r.StatusId == FindingRecord.Gone);
        Assert.NotNull(over.Unmapped.Ours.Became);
        var view = ReadAgain.View(server.Data);
        Assert.DoesNotContain(view.Everything, f => f.Id == over.FindingInfo.Uid);
        Assert.Equal(0, Since(view).Gone);
    }

    /// <summary>A visit in between does not make a finding old: the owner has not read of it in a weekly note.</summary>
    [Fact]
    public async Task NewSinceTheWeeklyNoteIsMoreThanNewSinceTheLastVisit()
    {
        using var server = new MadeUpServer();
        await server.Weekly();
        await server.Visit(MadeUpServer.OnePortMore(7777));
        await server.Weekly(MadeUpServer.OnePortMore(7777));
        var visit = ReadAgain.Last(server.Data);
        Assert.DoesNotContain(visit.Records, r => r.StatusId == FindingRecord.New);
        var view = ReadAgain.View(server.Data);
        Assert.Equal(1, Since(view).New);
        Assert.Contains("7777", view.Questions.Single(q => q.Since == ViewFinding.New).Says[0].Words);
    }

    /// <summary>Such an answer stands in visit.json, because it is not among those that were put away.</summary>
    [Fact]
    public async Task TheAnswerToWhatIsGoneIsThereAlsoWhenItCouldNotBePutAway()
    {
        using var server = new SeenServer();
        var first = await server.Visit(Ss(Tcp("nc", 9100), Tcp("chatd", 5222)));
        var port = first.Records.Single(r => r.FindingInfo.Title.Contains("9100"));
        await server.Answer(port, "intended", "for the printer");
        // Something else has the name of the folder. Without it the view does not know which answers were taken back.
        var past = Path.Combine(server.Data, "answers", "past");
        File.WriteAllText(past, "");
        var second = await server.Visit(Ss(Tcp("chatd", 5222)));
        Assert.Equal(1, second.LeftReplies);
        File.Delete(past);
        var gone = Finding(ReadAgain.View(server.Data), port);
        Assert.Equal(ViewFinding.Gone, gone.Since);
        Assert.Contains("for the printer", string.Join(" ", gone.Says.Select(s => s.Words)));
    }

    private static ViewDocument Of(Visit visit, AnswersNow? now = null) =>
        ViewBuilder.Build(visit, [], now ?? new(new Dictionary<string, Reply>(), []))!;
}
