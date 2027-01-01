using Checkup.Answers;
using Checkup.Notes;
using Checkup.Probes;
using Checkup.Reach;
using Checkup.Records;
using Checkup.Tests.Support;
using static Checkup.Tests.SamePortTests;

namespace Checkup.Tests;

/// <summary>
/// What changed among the ports and sites that raise no question. Without it a file says "new: 0" beside a site that
/// opened to the internet.
/// </summary>
public class ViewUnaskedTests
{
    private static ViewTile Tile(ViewDocument view) => view.Tiles.Single(t => t.Key == "since_last_visit");

    private static (int? New, int? Gone, int? WithoutQuestion) Numbers(ViewDocument view) =>
        (Tile(view).New, Tile(view).Gone, Tile(view).WithoutQuestion);

    private static string[] Says(ViewDocument view) => [.. view.ChangedWithoutQuestion.Select(c => c.Says.Words)];

    private static Listener Vpn(int port, string program) => new("tcp", "100.64.0.7", port, "tailscale0", program, 0);

    private static Observation[] Web(params string[] names) =>
        [
            Build.Seen(
                "web",
                new WebState(
                    "www-data",
                    [.. names.Select(n => new Site([n], ["443 ssl"], ["127.0.0.1:3000"], false, "/etc/nginx/x"))],
                    [],
                    []
                )
            ),
        ];

    private static readonly Observation[] Unread =
    [
        Build.Blind("docker", Sight.NotAllowed, "this account may not ask Docker"),
    ];

    private const string NotRead =
            "We could not read the list of ports and sites of the last visit, so we cannot say which are new.",
        NoArea = "We could not look into every area, so more may be new or gone.";

    private static void Break(SeenServer server, Visit visit, string file) =>
        File.WriteAllText(Path.Combine(server.Data, "visits", visit.Id, file), "{");

    [Fact]
    public async Task ANewSiteStandsInTheFile()
    {
        using var server = new SeenServer();
        var ports = SsAsRoot(Tcp("nginx", 443), Tcp("node", 3000, "127.0.0.1"));
        await server.Visit(ports, Web("shop.example.org"));
        var second = await server.Visit(ports, Web("shop.example.org", "admin.example.org"));
        var view = ReadAgain.View(server.Data);
        var change = Assert.Single(view.ChangedWithoutQuestion);
        Assert.Equal(
            Sentence.Of(
                SentencePart.Plain("New: site "),
                SentencePart.Name("admin.example.org"),
                SentencePart.Plain(". It can be reached from anywhere, as far as we can see.")
            ),
            change.Says
        );
        Assert.Equal(["site:admin.example.org"], change.Rows);
        Assert.Equal((0, 0, 1), Numbers(view));
        Assert.Contains("- " + change.Says.Words, second.Note);
    }

    /// <summary>In the words and the order of the note. The names stand apart.</summary>
    [Fact]
    public async Task AnotherProgramAndANewPort()
    {
        using var server = new SeenServer();
        await server.Visit(SsAsRoot(Vpn(8181, "one")));
        var second = await server.Visit(SsAsRoot(Vpn(8181, "two"), Vpn(8182, "three")));
        var view = ReadAgain.View(server.Data);
        Assert.Equal(
            [
                "Another program: port 8181 (tcp) on the VPN interface tailscale0 (100.64.0.7). Then: one. Now: two.",
                "New: port 8182 (tcp) on the VPN interface tailscale0 (100.64.0.7): three. It can be reached from the private network.",
            ],
            Says(view)
        );
        Assert.All(Says(view), s => Assert.Contains("- " + s, second.Note));
        Assert.Equal(
            ["tailscale0", "one", "two"],
            view.ChangedWithoutQuestion[0].Says.Parts.Where(p => p.IsName).Select(p => p.Text)
        );
        Assert.Equal(
            ["listener:tcp/100.64.0.7/8181", "listener:tcp/100.64.0.7/8182"],
            view.ChangedWithoutQuestion.Select(c => Assert.Single(c.Rows))
        );
        Assert.Equal(2, Tile(view).WithoutQuestion);
    }

    /// <summary>The ports of a tunnel are one finding, and no question. The rows are those of all its ports.</summary>
    [Fact]
    public async Task ATunnelWithMorePortsThanBefore()
    {
        using var server = new SeenServer();
        await server.Visit(SsAsRoot(Udp("ngrok", 40001)));
        await server.Visit(SsAsRoot(Udp("ngrok", 40001), Udp("ngrok", 40002), Udp("ngrok", 40003)));
        var view = ReadAgain.View(server.Data);
        var change = Assert.Single(view.ChangedWithoutQuestion);
        Assert.StartsWith("ngrok holds 3 UDP ports now that the system picked. Before, we saw 1.", change.Says.Words);
        Assert.Equal(SentencePart.Name("ngrok"), change.Says.Parts[0]);
        Assert.Equal(
            ["listener:udp/0.0.0.0/40001", "listener:udp/0.0.0.0/40002", "listener:udp/0.0.0.0/40003"],
            change.Rows.Order(StringComparer.Ordinal)
        );
    }

    /// <summary>The note stops after ten. A list in a file has no reason to.</summary>
    [Fact]
    public async Task NoneIsCutOff()
    {
        using var server = new SeenServer();
        await server.Visit(SsAsRoot(Vpn(9000, "p")));
        var second = await server.Visit(SsAsRoot([.. Enumerable.Range(9000, 16).Select(p => Vpn(p, "p"))]));
        var view = ReadAgain.View(server.Data);
        Assert.Contains("- and 5 more", second.Note);
        Assert.Equal(15, view.ChangedWithoutQuestion.Count);
        Assert.Equal(15, Tile(view).WithoutQuestion);
    }

    /// <summary>The findings could be compared and the ports could not. Then only the one number is not known.</summary>
    [Fact]
    public async Task WithoutTheListOfTheLastVisitTheNumberIsNotKnown()
    {
        using var server = new SeenServer();
        var seen = SsAsRoot(Tcp("nginx", 443));
        var first = await server.Visit(seen);
        Break(server, first, "reach.json");
        await server.Visit(seen);
        var view = ReadAgain.View(server.Data);
        Assert.Equal((0, 0, null), Numbers(view));
        Assert.Empty(view.ChangedWithoutQuestion);
        Assert.Equal(NotRead, Tile(view).CouldNotSee!.Words);
    }

    [Fact]
    public async Task TwoDoubtsStandInOneSentence()
    {
        using var server = new SeenServer();
        var seen = SsAsRoot(Tcp("chatd", 5222));
        var first = await server.Visit(Build.Docker());
        Break(server, first, "reach.json");
        await server.Visit(seen, Unread);
        var view = ReadAgain.View(server.Data);
        Assert.Null(Tile(view).WithoutQuestion);
        Assert.Equal($"{NoArea} {NotRead}", Tile(view).CouldNotSee!.Words);
    }

    /// <summary>Before this visit nobody could look into Docker. The other ports are compared all the same, so there is a number.</summary>
    [Fact]
    public async Task WhenSomeCouldBeComparedThereIsANumberAndTheReason()
    {
        using var server = new SeenServer();
        var ports = SsAsRoot(Vpn(8181, "one"));
        await server.Visit(ports, Unread);
        var second = await server.Visit(
            ports,
            Build.Docker(Build.Container("shop", published: [new PortBinding("100.64.0.7", 9443, 80, "tcp")]))
        );
        const string some =
            "Some ports or sites may be new without a word about it here: before this visit we did not read Docker.";
        Assert.Contains(some, second.Note);
        var view = ReadAgain.View(server.Data);
        Assert.Equal(0, Tile(view).WithoutQuestion);
        Assert.Contains(some, Tile(view).CouldNotSee!.Words);
    }

    /// <summary>A 0 with nothing to compare with is no count. On the first visit there is nothing more to say.</summary>
    [Fact]
    public async Task TheFirstVisitHasNoNumbers()
    {
        using var server = new SeenServer();
        await server.Visit(SsAsRoot(Tcp("nc", 9100)), Unread);
        var view = ReadAgain.View(server.Data);
        Assert.Equal((null, null, null), Numbers(view));
        Assert.Null(Tile(view).CouldNotSee);
        Assert.Empty(view.ChangedWithoutQuestion);
    }

    // ---- after a weekly note ----

    /// <summary>The note of the visit counts from the visit before, and may name something that is gone. The file counts from nothing, and says so.</summary>
    [Fact]
    public async Task TheFirstWeeklyNoteAfterCheckUpsSaysThatThereIsNone()
    {
        using var server = new MadeUpServer();
        await server.Visit();
        await server.Weekly(MadeUpServer.NoPort());
        var view = ReadAgain.View(server.Data);
        Assert.Null(view.Visit.ComparedWith);
        Assert.Equal((null, null, null), Numbers(view));
        Assert.Equal("There is no earlier weekly note to count from.", Tile(view).CouldNotSee!.Words);
    }

    [Fact]
    public async Task ALostWeeklyNoteIsNotTheSameAsNone()
    {
        using var server = new MadeUpServer();
        await server.Weekly();
        File.WriteAllText(Path.Combine(server.Data, "weekly", "last.json"), "{");
        await server.Weekly();
        var view = ReadAgain.View(server.Data);
        Assert.Equal((null, null, null), Numbers(view));
        Assert.StartsWith("We could not tell where the last weekly note stood", Tile(view).CouldNotSee!.Words);
    }

    /// <summary>
    /// New and gone count from the last weekly note, so these do too: a visit by hand in between takes no news away.
    /// </summary>
    [Fact]
    public async Task AfterAWeeklyNoteItCountsFromThere()
    {
        using var server = new SeenServer();
        var first = await server.Visit(SsAsRoot(Vpn(8181, "one"), Udp("ngrok", 40001)));
        Observation[] later = SsAsRoot(Vpn(8181, "two"), Vpn(8182, "three"), Udp("ngrok", 40001), Udp("ngrok", 40002));
        await server.Visit(later);
        var third = await server.Visit(later);
        Assert.Empty(ReadAgain.View(server.Data).ChangedWithoutQuestion);

        new RecordStore(server.Data).SaveComparedWith(
            third with
            {
                ComparedWith = new(ComparedBaseline.WeeklyNote, first.At),
            }
        );
        var view = ReadAgain.View(server.Data);
        Assert.Equal(["ngrok holds 2", "Another progr", "New: port 818"], Says(view).Select(s => s[..13]));
        Assert.Equal(3, Tile(view).WithoutQuestion);

        // The visit of that note cannot be read any more. The one after it is no answer to what is new since then.
        Directory.Delete(Path.Combine(server.Data, "visits", first.Id), true);
        view = ReadAgain.View(server.Data);
        Assert.Null(Tile(view).WithoutQuestion);
        Assert.Empty(view.ChangedWithoutQuestion);
        Assert.Contains("We could not compare with the last weekly note", Tile(view).CouldNotSee!.Words);
    }

    /// <summary>The map and this list are never cut. Without a single question it is not the questions that are too much.</summary>
    [Fact]
    public void AMapThatDoesNotFitIsNoFile()
    {
        var seen = Ss([.. Enumerable.Range(0, 6000).Select(i => Tcp($"p{i}", 10_000 + i, "127.0.0.1"))]);
        var visit = new Visit("v", "testhost", Build.Now, true, seen, [], [], ReachBuilder.Build(seen), "", default);
        Assert.Null(ViewBuilder.Build(visit, [], new(new Dictionary<string, Reply>(), [])));
        Assert.StartsWith("This visit is more than a page can take", Wording.Say("view.too_big"));
    }
}
