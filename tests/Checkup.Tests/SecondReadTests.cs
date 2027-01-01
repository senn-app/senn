using System.Diagnostics;
using System.Text.RegularExpressions;
using Checkup.Notes;
using Checkup.Probes;
using Checkup.Reach;
using Checkup.Records;
using Checkup.Rules;
using Checkup.Tests.Support;

namespace Checkup.Tests;

/// <summary>Sentences that were true for most servers, and not for the one in front of the reader.</summary>
public class SecondReadTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string NoteOf(params Observation[] seen) => NoteRenderer.Render(NoteTests.VisitOf(seen));

    private static string WeeklyOf(params Observation[] seen)
    {
        var visit = NoteTests.VisitOf(seen);
        return WeeklyRenderer.Render(visit, visit.Records, null);
    }

    private const string Nothing = "Nothing that we rate medium or higher.",
        InWhatWeSaw = "Nothing that we rate medium or higher in what we could see. What we could not see is listed ";

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // only a part of an area
    public void NothingWorseIsOnlySaidOfWhatWeSaw(bool partly)
    {
        // Leftovers of Docker are the owner's to decide, and rated low.
        var low = Build.Docker(0, 0, 3)[0];
        Assert.Contains(Nothing, NoteOf(low));
        Assert.Contains(Nothing, WeeklyOf(low));
        var blind = partly
            ? Build.Basics().With(new Gap("some disks", "we could not read them", "R-HOUSE-01"))[0]
            : Build.Blind("kube", Sight.NotAllowed, "this kubeconfig may not list pods");
        Assert.DoesNotContain(Nothing, NoteOf(low, blind));
        Assert.Contains(InWhatWeSaw + "under \"What we could not see\". Rated low and yours too", NoteOf(low, blind));
        Assert.DoesNotContain(Nothing, WeeklyOf(low, blind));
        Assert.Contains(InWhatWeSaw + "below. Rated low and yours too", WeeklyOf(low, blind));

        // Without anything that is rated low it is the short sentence, in both notes.
        foreach (var note in new[] { NoteOf(blind), WeeklyOf(blind) })
        {
            Assert.Contains("Nothing in what we could see.", note);
            Assert.DoesNotContain("Nothing this time.", note);
        }

        Assert.Contains("Nothing this time.", WeeklyOf(Build.Docker(Build.Container())));
    }

    // ---- the command that answers ----

    private static readonly IEnumerable<Observation> OnePort = Build.Listeners(("tcp", "0.0.0.0", 5432));

    /// <summary>A shell takes the line apart, as when somebody pastes it.</summary>
    private static async Task<string[]> Typed(string command)
    {
        var start = new ProcessStartInfo("/bin/sh") { RedirectStandardOutput = true };
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add("senn() { printf '%s\\n' \"$@\"; }\n" + command);
        using var shell = Process.Start(start)!;
        var said = await shell.StandardOutput.ReadToEndAsync(Ct);
        await shell.WaitForExitAsync(Ct);
        Assert.Equal(0, shell.ExitCode);
        return said.TrimEnd('\n').Split('\n');
    }

    private static string Command(string note) => Regex.Match(note, "`(senn answer [^`]*)`").Groups[1].Value;

    private static async Task<int> Run(string[] args) =>
        await Program.RunAsync(
            args,
            TextWriter.Null,
            TextWriter.Null,
            (_, _) => throw new InvalidOperationException("an answer needs no other program"),
            new FixedClock(),
            [],
            Ct
        );

    [Theory]
    [InlineData("data")]
    [InlineData("my data")]
    [InlineData("anna's \"data\"")]
    [InlineData("$(id) ; & | * ~ #")]
    public async Task ThePrintedCommandAnswersInTheFolderOfTheVisit(string folder)
    {
        using var tree = new TempTree();
        var data = Path.Combine(tree.Root, folder);
        using var server = new SeenServer(data);
        var visit = await server.Visit(OnePort);
        Assert.Equal(0, await Run(await Typed(Command(visit.Note))));
        var reply = Assert.Single(new RecordStore(data).LoadReplies()).Value;
        Assert.Equal(visit.Records[0].FindingInfo.Uid, reply.Uid);

        var weekly = WeeklyRenderer.Render(visit, visit.Records, null);
        var typed = await Typed(Command(weekly).Replace(" ID ", $" {reply.Uid} "));
        Assert.Equal(["answer", reply.Uid, "intended", "--data", data], typed);
        Assert.Contains(", or `wrong`. The ID is the code at the start of its line.", weekly);
    }

    [Theory]
    [InlineData("password=hunter2hunter2")]
    [InlineData("a`b")]
    [InlineData("a\nb")]
    [InlineData(null)] // too long for a line
    public async Task ACommandThatCannotWorkIsNotPrinted(string? folder)
    {
        using var tree = new TempTree();
        var data = Path.Combine(tree.Root, folder ?? string.Join('/', Enumerable.Repeat(new string('d', 60), 7)));
        using var server = new SeenServer(data);
        var visit = await server.Visit(OnePort);
        foreach (var note in new[] { visit.Note, WeeklyRenderer.Render(visit, visit.Records, null) })
        {
            Assert.Contains("To answer one, use `senn answer` on the server with its ", note);
            Assert.Contains(
                "and the `--data` of this visit. The path of that folder is too long or has signs that we cannot print safely, so the command is not here.",
                note
            );
            Assert.DoesNotContain("intended --data", note);
            Assert.DoesNotContain("intended`, or", note);
        }
    }

    /// <summary>Typed by another account, the answer would land in the folder of that account.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("/srv/data")]
    [InlineData("/srv/a`b")]
    public void AnAnswerToAVisitAsRootIsForRootToType(string? data)
    {
        foreach (var asRoot in new[] { false, true })
        {
            var visit = NoteTests.VisitOf([.. OnePort]) with { AsRoot = asRoot, Data = data };
            var full = Assert.Single(NoteRenderer.Render(visit).Split('\n'), l => l.StartsWith("To answer one"));
            var weekly = Assert.Single(WeeklyRenderer.Render(visit, visit.Records, null).Split('\n'), l =>
                l.StartsWith("To answer one")
            );
            Assert.Equal(asRoot, full.Contains(" as root"));
            Assert.Equal(asRoot, weekly.Contains(" as root"));
            if (data?.Contains('`') != true)
            {
                Assert.StartsWith(
                    $"To answer one, type this on the server{(asRoot ? " as root" : "")}: `senn answer ",
                    full
                );
                Assert.StartsWith($"To answer one{(asRoot ? " as root" : "")}: `senn answer ID intended", weekly);
            }
        }
    }

    /// <summary>Whoever reads it need not know that there is such an option.</summary>
    [Fact]
    public void TheUsualFolderNeedsNoName()
    {
        Assert.Contains("intended`, or `wrong`", NoteOf([.. OnePort]));
        Assert.Contains("To answer one: `senn answer ID intended`, or `wrong`.", WeeklyOf([.. OnePort]));
    }

    // ---- the ids ----

    private static readonly Regex WholeId = new("`([0-9a-f]{16})`"),
        ShortId = new("`([0-9a-f]{6,15})`");

    [Theory]
    [InlineData(2)]
    [InlineData(30)]
    [InlineData(200)]
    public void EveryFindingHasItsIdSomewhere(int count)
    {
        var visit = NoteTests.VisitOf(
            Build.Docker([
                .. Enumerable
                    .Range(0, count)
                    .Select(i => Build.Container($"container-{i:000}", project: "") with { User = "root" }),
            ])
        );
        var note = NoteRenderer.Render(visit);
        const string beside = "Each finding has its id beside it.",
            named = "Each finding that a line names has its id beside it. The others are under \"Everything we saw\"";
        Assert.Equal(count == 2, note.Contains(beside));
        Assert.Equal(count == 30, note.Contains(named + ", where each line begins with the id."));
        Assert.Equal(count == 200, note.Contains(named + ", or in the file that is named at its end."));

        var yours = CheckupTests.Section(note, "Yours to decide");
        var all = CheckupTests.Section(note, "Everything we saw");
        var listed = WholeId.Matches(all).Select(m => m.Groups[1].Value).ToHashSet();
        var asked = visit.Records.Where(NoteRenderer.IsToDecide).Select(r => r.FindingInfo.Uid).ToList();
        Assert.True(asked.Count >= count);
        Assert.All(ShortId.Matches(yours), m => Assert.Contains(asked, id => id.StartsWith(m.Groups[1].Value)));
        if (count == 200)
        {
            Assert.EndsWith("more in findings.json, beside this note's copy in the data folder.", all.TrimEnd());
        }
        else
        {
            Assert.Empty(asked.Except(listed));
        }
    }

    private const string Several = "A line with several ids needs an answer for each.";

    private static string NoteOf(bool asRoot, params Observation[] seen) =>
        NoteRenderer.Render(NoteTests.VisitOf(seen) with { AsRoot = asRoot });

    [Theory]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    [InlineData(30, false)]
    [InlineData(30, true)]
    public void SeveralIdsOnALineNeedSeveralAnswers(int count, bool asRoot)
    {
        var containers = Enumerable
            .Range(0, count)
            .Select(i => Build.Container($"container-{i:000}", project: "") with { User = "root" });
        var yours = CheckupTests.Section(NoteOf(asRoot, Build.Docker([.. containers])), "Yours to decide");
        var most = yours.Split('\n').Max(l => ShortId.Count(l));
        Assert.Equal(count > 1, most > 1);
        Assert.Equal(count > 1, yours.Contains(Several));
    }

    /// <summary>Two things to decide with one id each: no line has several. Neither has one that only counts the rest.</summary>
    [Fact]
    public void OneIdOnEachLineNeedsNoSuchSentence()
    {
        Assert.DoesNotContain(
            Several,
            NoteOf(
                Build.Docker(Build.Container() with { User = "root" })[0],
                Build.Listeners(("tcp", "0.0.0.0", 8000))[0]
            )
        );
        var tooLong = Enumerable
            .Range(0, 2)
            .Select(i => Build.Container(new string((char)('a' + i), 300), project: "") with { User = "root" });
        var note = NoteOf(Build.Docker([.. tooLong]));
        Assert.Contains("and 1 more", CheckupTests.Section(note, "Yours to decide"));
        Assert.DoesNotContain(Several, note);
    }

    /// <summary>An answer to six signs that fit two findings would be refused.</summary>
    [Fact]
    public void AShortIdFitsOneFindingOnly()
    {
        var visit = NoteTests.VisitOf(Build.Listeners(("tcp", "0.0.0.0", 5432), ("tcp", "0.0.0.0", 6379)));
        string[] ids = ["abcdef0123456789", "abcdef0199999999"];
        visit = visit with
        {
            Records = [.. visit.Records.Zip(ids, (r, id) => r with { FindingInfo = r.FindingInfo with { Uid = id } })],
        };
        var yours = CheckupTests.Section(NoteRenderer.Render(visit), "Yours to decide");
        Assert.Contains("`abcdef012`", yours);
        Assert.Contains("`abcdef019`", yours);
        Assert.DoesNotContain("`abcdef`", yours);
    }

    // ---- advice ----

    [Theory]
    [InlineData(
        "Many firewalls close everything that no rule allows, so allow SSH and your websites first. If not everybody should reach it, let a firewall allow only you, and let that be one at your provider. One on the server itself can cut the cluster off: its apps use this port too, through the server's own address. If the cluster has more servers, they need it too.",
        6443
    )]
    [InlineData(
        "Many firewalls close everything that no rule allows, so allow SSH and your websites first. If not everybody should reach them, let a firewall allow only you, and let that be one at your provider. One on the server itself can cut the cluster off: its apps use these ports too, through the server's own address. If the cluster has more servers, they need them too.",
        6443,
        10250
    )]
    public void AFirewallCanCutTheClusterOff(string advice, params int[] ports)
    {
        var note = NoteOf(
            Build.Seen(
                "host.listeners",
                new Listeners([.. ports.Select(p => new Listener("tcp", "*", p, "", "k3s-server", 7))], true)
            )
        );
        Assert.Contains(advice, Regex.Replace(note, @"\n +", " "));
    }

    [Fact]
    public void OneAndSeveral()
    {
        var one = NoteOf(Build.Updates(1, 1));
        Assert.Contains("If you have no reason to hold it back, install it. A service may restart on the way.", one);
        var many = NoteOf(Build.Updates(690, 3));
        Assert.Contains(
            "If you have no reason to hold them back, install them. A service may restart on the way.",
            many
        );
        Assert.Contains(
            "If you want to catch up, do it in a quiet hour: with so many at once, several services may",
            many
        );
        Assert.Equal(2, many.Split("install them").Length);
        // Two containers of one project are one finding.
        Container Of(string name) => Build.Container(name, health: false, project: "shop") with { User = "" };
        foreach (var containers in new[] { new[] { Of("db") }, [Of("db"), Of("api")] })
        {
            var note = NoteOf(Build.Docker(containers));
            Assert.Contains("When a container hangs, the server does not notice by itself.", note);
            Assert.Contains("If you want to notice when a container hangs, add a small check", note);
            Assert.DoesNotContain("If it hangs", note);
            var withoutUser = NoteTests
                .VisitOf([Build.Docker(containers)[0]])
                .Records.Single(r => r.FindingInfo.Analytic.Uid == "R-PRIV-06");
            Assert.Contains("set a user for each container that has none.", withoutUser.Remediation!.Desc);
        }
    }

    /// <summary>In the line about several places, "one" would be a place, and the others in it may have a check.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WhatHangsIsAContainer(bool asRoot)
    {
        static Container Of(string name) => Build.Container(name, health: false, project: name);
        var one = NoteOf(asRoot, Build.Docker(Of("shop")));
        Assert.Contains("When a container hangs, the server does not notice by itself.", one);
        var several = NoteOf(asRoot, Build.Docker(Of("shop"), Of("blog")));
        Assert.Contains("When one of these containers hangs, the server does not notice by itself.", several);
        Assert.All([one, several], n => Assert.DoesNotContain("If one hangs", n));
    }

    /// <summary>With one container there is no other to try it on first. That it may not start stays said.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OneContainerIsNotTriedOnAnotherFirst(bool asRoot)
    {
        static Workload Of(string name) =>
            Build.Workload(Build.KContainer(runAsUser: null, probes: true)) with
            {
                Name = name,
            };
        const string tryIt = "Try it on one app first",
            refuses = "an image that needs root will not start with it.";
        var one = NoteOf(asRoot, Build.Kube(Of("web")));
        Assert.DoesNotContain(tryIt, one);
        Assert.Contains("refuses to start it as root. " + refuses.Replace("an image", "An image"), one);
        Assert.Contains($"{tryIt}: {refuses}", NoteOf(asRoot, Build.Kube(Of("web"), Of("api"))));
    }

    // ---- the pages ----

    [Fact]
    public void ANoteThatNamesAPageSaysWhereThePagesAre()
    {
        var shut = Build.Blind("kube", Sight.NotAllowed, "this kubeconfig may not list pods") with
        {
            Unlock = "The page docs/kubeconfig.md of Senn shows how.",
        };
        var place = NoteRenderer.PlaceOfPages(Program.Version);
        Assert.EndsWith(
            $"\n\nThe pages that this note names are here: https://github.com/senn-app/senn/tree/{place}/docs\n",
            NoteOf(shut)
        );
        // A file of the server with such a name is no page of ours.
        var file = Build.Basics(
            files: [Build.File("/srv/docs/kubeconfig.md", (UnixFileMode)0b110_100_100, everyone: true)]
        );
        Assert.DoesNotContain("The pages that", NoteOf(file));
    }

    [Theory]
    [InlineData("0.1.0", "v0.1.0")]
    [InlineData("1.2.0-rc.1", "v1.2.0-rc.1")]
    [InlineData("1.2.0+0a1b2c3", "v1.2.0")]
    [InlineData("0.0.0", "main")]
    [InlineData("0.0.0-dev+0a1b2c3", "main")]
    public void ThePagesAreThoseOfTheVersion(string version, string place) =>
        Assert.Equal(place, NoteRenderer.PlaceOfPages(version));
}
