using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Checkup.Answers;
using Checkup.Json;
using Checkup.Notes;
using Checkup.Plugins.KnownHoles;
using Checkup.Probes;
using Checkup.Reach;
using Checkup.Records;
using Checkup.Rules;
using Checkup.Tests.Support;
using static Checkup.Tests.SamePortTests;

namespace Checkup.Tests;

/// <summary>The note as data: each finding with all of its sentences, and what the owner did since.</summary>
public class ViewBuilderTests
{
    private static ViewDocument View(SeenServer server)
    {
        var view = ReadAgain.View(server.Data);
        Schema.AssertValidView(Json(view));
        return view;
    }

    private static string Json(ViewDocument view) => ViewJson.Of(view, ViewJson.Types.ViewDocument);

    private static async Task<ViewDocument> First(params IEnumerable<Observation>[] seen)
    {
        using var server = new SeenServer();
        await server.Visit(seen);
        return View(server);
    }

    /// <summary>The same server on two visits, so there is something to compare with.</summary>
    private static async Task<ViewDocument> Again(params IEnumerable<Observation>[] seen)
    {
        using var server = new SeenServer();
        await server.Visit(seen);
        await server.Visit(seen);
        return View(server);
    }

    private static ViewTile Tile(ViewDocument view, string key) => view.Tiles.Single(t => t.Key == key);

    private static ViewFinding[] All(ViewDocument view) => [.. view.Questions, .. view.Everything];

    private static ViewFinding Finding(ViewDocument view, FindingRecord r) =>
        All(view).Single(f => f.Id == r.FindingInfo.Uid);

    private static string Words(ViewFinding f) => string.Join(" ", f.Says.Select(s => s.Words));

    private static Container Root(string name, string image) =>
        Build.Container(name, user: "root") with
        {
            Image = image,
            ImageDigest = "sha256:" + image,
        };

    private static ContainerHoles Holes(string name, string image, int critical, int high) =>
        Build.HolesIn(name, criticalFix: critical, highFix: high) with
        {
            Image = image,
        };

    /// <summary>
    /// The page leaves the doubt off the rows when all of them have the same one, and then only the tile says it. So the tile
    /// has a word for each reason that a row can have, and the same reason is the same text on every row. A number that is not
    /// the whole has that word too, for whoever reads the file without the page: the row says only the reason.
    /// </summary>
    [Theory]
    [InlineData("java", "java.off", false)]
    [InlineData("java", "java.no_list", false)]
    [InlineData("java.new", "java.old_list", false)]
    [InlineData("no_updates", "no_updates.why", true)]
    [InlineData("odd_word", "odd_word.why", true)]
    [InlineData("an old list", null, false)]
    [InlineData("no Docker", null, false)]
    [InlineData("a part of Docker", null, false)]
    public async Task WhatMakesARowDoubtTheTileSaysToo(string reason, string? why, bool ofSome)
    {
        static string Say(string key) => Wording.Say("plugin.known-holes." + key, ("images", "x"), ("days", "9 days"));
        var ports = Ss(Tcp("", 9100), Tcp("", 9102));
        var docker = Build.Docker(Root("shop", "shop:1"), Root("blog", "blog:1"));
        var holes = Build.Holes(Holes("shop", "shop:1", 0, 0), Holes("blog", "blog:1", 0, 0));
        var view = await First(
            ports,
            reason switch
            {
                "no Docker" => [Build.Blind("docker", Sight.NotAllowed, "this account may not use the Docker socket")],
                "a part of Docker" => [Build.Seen("docker", new DockerState([], 0, 0, 0, 0, 1, ["hidden"]))],
                _ => docker,
            },
            reason switch
            {
                "no Docker" or "a part of Docker" => [],
                "an old list" => [holes[0] with { Sight = Sight.Stale, Why = Say("old_list") }],
                _ => holes.With(
                    new Gap(Say(reason), Say(why!)) { Subjects = ofSome ? ["docker/shop", "docker/blog"] : null }
                ),
            }
        );
        var said = view.Reach.Groups.SelectMany(g => g.Rows).Select(r => r.HolesNotChecked).OfType<Sentence>().ToList();
        Assert.Equal(2, said.Count);
        Assert.Single(said.Distinct());
        var ofTile = Tile(view, "known_holes").CouldNotSee?.Words;
        Assert.NotNull(ofTile);
        var hasNumber = view.Reach.Groups.SelectMany(g => g.Rows).Any(r => r.Holes is not null);
        Assert.Equal(hasNumber, reason is not ("no Docker" or "a part of Docker"));
        if (hasNumber)
        {
            Assert.EndsWith(", so there may be more.", ofTile);
            Assert.DoesNotContain("may be more", said[0].Words);
        }
    }

    [Fact]
    public async Task EveryFindingCarriesAllSentencesNoIdsAndNoMachineNamesInAdvice()
    {
        string[] names = ["shop-db", "shop-app", "blog-app", "wiki-app"];
        var view = await First(
            Ss(Tcp("node_exporter", 9100), Tcp("metricsd", 9102)),
            Build.Docker([.. names.Select((n, i) => Root(n, $"{n}-image:{i}"))]),
            Build.Holes([.. names.Select((n, i) => Holes(n, $"{n}-image:{i}", i + 1, 20))])
        );
        Assert.Equal(4, All(view).Count(f => f.Rule == "R-HOLE-01"));
        Assert.All(All(view), f =>
        {
            Assert.DoesNotMatch(@"\b[0-9a-f]{6,16}\b", Words(f));
            Assert.NotNull(f.WhatToDo);
            Assert.DoesNotContain("the same as", f.WhatToDo);
            Assert.All([.. names, "node_exporter", "metricsd"], n => Assert.DoesNotContain(n, f.WhatToDo));
        });
        Assert.All(All(view).Where(f => f.Rule == "R-HOLE-01"), f =>
        {
            Assert.EndsWith("it cannot tell whether one can be used here.", Words(f));
            Assert.Contains("Somebody who can reach", Words(f));
        });
        Assert.DoesNotContain("proposal", Json(view));
    }

    /// <summary>The first sentence of a finding is the heading, and the names in it stand apart.</summary>
    [Fact]
    public async Task ATitleHasItsNamesApart()
    {
        var view = await First(Ss(Tcp("node exporter", 9100)));
        Assert.Equal(
            [
                SentencePart.Name("node exporter"),
                SentencePart.Plain(" listens on port 9100 (tcp) on every network of this server."),
            ],
            view.Questions[0].Says[0].Parts
        );
    }

    /// <summary>
    /// Whatever the note says of a question, the view says too, and in the same words. What root means it says in one way for one
    /// container and for many: see WhatRootMeansIsSaidInOneWay.
    /// </summary>
    [Fact]
    public async Task TheSentencesAreThoseOfTheNote()
    {
        using var server = new SeenServer();
        var visit = await server.Visit(
            Ss(Tcp("nc", 9100)),
            Build.Docker(Root("shop", "shop:1")),
            Build.Holes(Holes("shop", "shop:1", 0, 50))
        );
        var note = Regex.Replace(visit.Note, @"\s+", " ");
        Assert.All(View(server).Questions, q =>
            Assert.All(q.Says, s =>
                Assert.Contains(NoteRenderer.Escape(s.Words.Replace("If a container keeps", "If this one keeps")), note)
            )
        );
    }

    [Fact]
    public async Task NonImageMultipleMatchesAreOneEntryPerRecordWithSharedItemKey()
    {
        var view = await First(
            Build.Docker(Root("a", "a:1"), Root("b", "b:1"), Root("c", "b:1")),
            Build.Holes(Holes("b", "b:1", 4, 0), Holes("c", "b:1", 4, 0))
        );
        var roots = All(view).Index().Where(f => f.Item.Rule == "R-PRIV-02").ToList();
        Assert.Equal(3, roots.Count);
        Assert.Equal([0, 1, 2], roots.Select(r => r.Index - roots[0].Index));
        Assert.NotNull(Assert.Single(roots.Select(r => r.Item.Item).Distinct()));
        var image = Assert.Single(All(view), f => f.Rule == "R-HOLE-01");
        Assert.Equal(["b", "c"], image.Each!.Select(p => p.Name).Order());
        Assert.Null(image.Answer);
        Assert.Null(image.Rows);
        Assert.All(image.Each!, p => Assert.NotEmpty(p.Rows));
    }

    [Fact]
    public async Task AllFindingsIncludedIncludingCrewAndLow()
    {
        using var server = new SeenServer();
        var visit = await server.Visit(
            Ss(Tcp("node_exporter", 9100), Udp("wireguard-go", 51820)),
            Build.Updates(),
            Build.Basics(files: [Build.File("/srv/shop/.env", UnixFileMode.OtherRead, everyone: true)])
        );
        var view = View(server);
        Assert.Equal(visit.Records.Select(r => r.FindingInfo.Uid).Order(), All(view).Select(f => f.Id).Order());
        Assert.Equal(0, view.LeftOut);
        Assert.Equal(["intended", "not_true"], view.Answers);
        Assert.All(visit.Records, r =>
        {
            var f = Finding(view, r);
            Assert.Equal(r.FindingInfo.Analytic.Uid, f.Rule);
            Assert.Equal(r.Unmapped.Ours.Decision.Owner, f.Decides);
            Assert.Equal(CheckupJson.KindText(r.Unmapped.Ours.Kind), f.Kind);
            Assert.Equal(new[] { "informational", "low", "medium", "high", "critical" }[r.SeverityId - 1], f.Severity);
            // What to do can stand at the end of a title. Then it is said there alone.
            Assert.StartsWith(f.Says[0].Words.TrimEnd('.'), r.FindingInfo.Title);
        });
        Assert.Contains(All(view), f => f.Decides == "crew");
        Assert.Contains(All(view), f => f.Severity == "low");
    }

    [Fact]
    public async Task LaterReflectsAnswerGivenOrClearedSinceVisitWithoutChangingTileCounts()
    {
        using var server = new SeenServer();
        var seen = Ss(Tcp("node_exporter", 9100), Tcp("chatd", 5222));
        var first = await server.Visit(seen);
        FindingRecord Of(Visit v, string port) => Assert.Single(Open(v, port));
        await server.Answer(Of(first, "5222"), "intended", "a chat for the family");
        var second = await server.Visit(seen);
        Assert.Null(Finding(View(server), Of(second, "5222")).Later);
        await server.Answer(Of(second, "9100"), "intended", "monitoring");
        await server.Answer(Of(second, "5222"), "clear");

        var view = View(server);
        Assert.Equal((1, 1), (Tile(view, "open_questions").Count, Tile(view, "answered").Count));
        var asked = Assert.Single(view.Questions);
        Assert.Null(asked.Answer);
        Assert.Equal(new ViewAnswer("intended", "monitoring", asked.Later!.At), asked.Later.Answer);
        var answered = Finding(view, Of(second, "5222"));
        Assert.Equal("a chat for the family", answered.Answer!.Why);
        Assert.NotNull(answered.Later);
        Assert.Null(answered.Later.Answer);
        Assert.Contains("We do not ask again, unless", answered.Until!.Words);
    }

    [Fact]
    public async Task AnAnswerThatNoLongerHoldsIsAnEarlierOne()
    {
        using var server = new SeenServer();
        var first = await server.Visit(Ss(Tcp("node_exporter", 9100)));
        await server.Answer(first.Records[0], "intended", "monitoring");
        await server.Visit(Ss(Tcp("nc", 9100)));
        var asked = Assert.Single(View(server).Questions);
        Assert.Null(asked.Answer);
        Assert.Equal(
            ("intended", "monitoring", "process:node_exporter"),
            (asked.EarlierAnswer!.Says, asked.EarlierAnswer.Why, asked.EarlierAnswer.Then)
        );
        Assert.Contains(SentencePart.Name("node_exporter"), asked.EarlierAnswer.Changed.Parts);
        Assert.Contains(SentencePart.Name("nc"), asked.EarlierAnswer.Changed.Parts);
        Assert.EndsWith("Then: node_exporter. Now: nc.", asked.EarlierAnswer.Changed.Words);
    }

    [Fact]
    public async Task WhatIsNewAndGoneIsCountedFromTheVisitBefore()
    {
        using var server = new SeenServer();
        await server.Visit(Ss(Tcp("node_exporter", 9100)));
        Assert.Null(View(server).Visit.ComparedWith);
        var before = ViewFindings.At(server.At);
        await server.Visit(Ss(Tcp("chatd", 5222)));
        var view = View(server);
        Assert.Equal(new ViewBaseline("visit", before), view.Visit.ComparedWith);
        Assert.Equal((1, 1), (Tile(view, "since_last_visit").New, Tile(view, "since_last_visit").Gone));
        var gone = view.Everything[^1];
        Assert.Equal("gone", gone.Since);
        Assert.StartsWith("node_exporter listens on port 9100", Words(gone));
        Assert.True(
            (gone.Severity, gone.WhyHere, gone.Reach, gone.WhatToDo, gone.Rows) is (null, null, null, null, null)
        );
    }

    [Fact]
    public async Task PartlySeenPopulatesVisitPartlyAndSeenInPartAndTileCount()
    {
        var view = await Again(
            Ss(Tcp("cloudflared", 45000, "127.0.0.1"))
                .With(new Gap("two lines of ss", "we did not understand them"), new Gap("one more", "it was too long"))
        );
        Assert.Equal(SomeInPart, view.Visit.Partly!.Words);
        Assert.Empty(view.CouldNotSee);
        Assert.Equal(3, view.SeenInPart.Count);
        Assert.Equal("Two lines of ss: we did not understand them.", view.SeenInPart[0].Words);
        Assert.StartsWith("Cloudflare Tunnel (cloudflared): ", view.SeenInPart[2].Words);
        Assert.Equal(3, Tile(view, "could_not_see").Count);
        Assert.Equal("We looked at 1 area of this server. We only looked.", view.Visit.Sentence.Words);
        Assert.Equal(
            "We saw some areas only in part, so there may be more to decide.",
            Tile(view, "open_questions").CouldNotSee!.Words
        );
        Assert.Equal(
            "We saw some areas only in part, so more may be new or gone.",
            Tile(view, "since_last_visit").CouldNotSee!.Words
        );
    }

    private const string SomeInPart = "Some of it we saw only in part. The list says what is missing.",
        SomeOfTheRest = "Some of the rest we saw only in part. The list says what is missing.";

    /// <summary>The first sentence of the page is short. What we saw in numbers stands in the note.</summary>
    [Fact]
    public async Task TheFirstSentenceIsShort()
    {
        var all = await First(Ss(Tcp("nc", 9100)), Build.Docker());
        Assert.Equal(
            "We looked at 2 areas of this server. We only looked. We could look into every area we know how to look at.",
            all.Visit.Sentence.Words
        );
        Assert.Null(all.Visit.Partly);
        Assert.All(all.Tiles.Where(t => t.Key is "open_questions" or "since_last_visit"), t =>
            Assert.Null(t.CouldNotSee)
        );

        var full = await First(FullServer.Seen());
        Assert.Matches("^We looked at [0-9]+ areas of this server[.] We only looked[.]$", full.Visit.Sentence.Words);
    }

    /// <summary>What a tunnel passes on is missing too, although we looked into every area.</summary>
    [Fact]
    public async Task ATunnelAloneIsSeenInPart()
    {
        var view = await Again(Ss(Tcp("cloudflared", 45000, "127.0.0.1")));
        Assert.Single(view.SeenInPart);
        Assert.Equal(SomeInPart, view.Visit.Partly!.Words);
        Assert.Equal("We looked at 1 area of this server. We only looked.", view.Visit.Sentence.Words);
        Assert.Equal(
            "We cannot see yet which ports Cloudflare Tunnel passes on, so there may be more to decide.",
            Tile(view, "open_questions").CouldNotSee!.Words
        );
        Assert.Equal(
            "We cannot see yet which ports Cloudflare Tunnel passes on, so more may be new or gone.",
            Tile(view, "since_last_visit").CouldNotSee!.Words
        );
        // We looked everywhere, so what we count is a number.
        Assert.Equal((0, 0), (Tile(view, "open_questions").Count, Tile(view, "since_last_visit").New));
    }

    /// <summary>When an area is missing or seen in part, that sentence is enough. Two tunnels are named as in the note.</summary>
    [Fact]
    public async Task ATunnelIsNamedOnlyWhenItIsAllThatIsMissing()
    {
        var two = Ss(Tcp("cloudflared", 45000, "127.0.0.1"), Udp("tailscaled", 41641));
        var asked = Tile(await First(two), "open_questions").CouldNotSee!.Words;
        Assert.Equal(
            "We cannot see yet which ports Cloudflare Tunnel or Tailscale passes on, so there may be more to decide.",
            asked
        );
        var blind = await First(two, [Build.Blind("docker", Sight.NotAllowed, "this account may not ask Docker")]);
        Assert.StartsWith("We could not look into every area,", Tile(blind, "open_questions").CouldNotSee!.Words);
    }

    /// <summary>"Nearly nothing read" must not read as if all were well. The line is the one of the note.</summary>
    [Fact]
    public async Task TheFirstSentenceSaysHowManyAreasAreMissing()
    {
        const string line =
            "Areas we could not see: 1. They are listed below, because \"nothing found\" would be wrong for them.";
        using var server = new SeenServer();
        var visit = await server.Visit(
            Ss(Tcp("nc", 9100)),
            [Build.Blind("docker", Sight.NotAllowed, "this account may not ask Docker")]
        );
        Assert.Contains(line, visit.Note);
        Assert.Equal("We looked at 1 area of this server. We only looked. " + line, View(server).Visit.Sentence.Words);
    }

    /// <summary>What we could not see has its own list. A finding about it is there only when a number leads to it.</summary>
    [Theory]
    [InlineData("nothing", false)]
    [InlineData("answer", true)]
    [InlineData("new", true)]
    [InlineData("gone", true)]
    public async Task AnAreaWeCouldNotSeeIsAFindingOnlyBehindANumber(string what, bool isThere)
    {
        using var server = new SeenServer();
        Observation[] ports = Ss(Tcp("nc", 9100)),
            blind = [.. ports, Build.Blind("docker", Sight.NotAllowed, "this account may not ask Docker")],
            seen = [.. ports, .. Build.Docker()];
        var first = await server.Visit(what == "new" ? seen : blind);
        if (what == "answer")
        {
            await server.Answer(first.Records.Single(r => r.FindingInfo.Analytic.Uid == "R-BLIND-01"), "intended");
        }

        await server.Visit(what == "gone" ? seen : blind);
        var view = View(server);
        var its = All(view).Where(f => f.Rule == "R-BLIND-01").ToList();
        Assert.Equal(isThere ? 1 : 0, its.Count);
        Assert.Equal(0, view.LeftOut);
        Assert.Equal(what == "gone", view.CouldNotSee.Count == 0);
        if (isThere)
        {
            var tile = Tile(view, what == "answer" ? "answered" : "since_last_visit");
            Assert.Contains(its[0].Id, tile.LeadsTo);
        }
    }

    // ---- a number that nobody knows ----

    private static string InFile(ViewDocument view, string key, string field) =>
        JsonNode.Parse(Json(view))!["tiles"]!
            .AsArray()
            .Single(t => (string?)t!["key"] == key)!
            .AsObject()
            .TryGetPropertyValue(field, out var value)
            ? value?.ToJsonString() ?? "null"
            : "left out";

    /// <summary>When an area is missing and we found nothing, not even 0 is true. What we found is a number all the same.</summary>
    [Theory]
    [InlineData("area", false, "null")]
    [InlineData("area", true, "1")]
    [InlineData("part", false, "0")]
    [InlineData("old", false, "0")]
    [InlineData("nothing", false, "0")]
    public async Task WithoutALookThereIsNoNumber(string missing, bool isAsked, string questions)
    {
        Observation[] seen =
        [
            .. Ss(isAsked ? [Tcp("nc", 9100)] : []),
            .. missing switch
            {
                "area" => [Build.Blind("docker", Sight.NotAllowed, "this account may not ask Docker")],
                "part" => Build.Docker().With(new Gap("one container", "it took too long")),
                "old" => [Build.Docker()[0] with { Sight = Sight.Stale, Why = "it is from yesterday" }],
                _ => Build.Docker(),
            },
        ];
        using var server = new SeenServer();
        await server.Visit(seen);
        var first = View(server);
        Assert.Equal(questions, InFile(first, "open_questions", "count"));
        // There is nothing to compare with, so there is no number, whatever we saw.
        Assert.All(new[] { "new", "gone", "without_question" }, n =>
            Assert.Equal("null", InFile(first, "since_last_visit", n))
        );
        Assert.Null(Tile(first, "since_last_visit").CouldNotSee);
        await server.Visit(seen);
        var view = View(server);
        Assert.Equal(questions, InFile(view, "open_questions", "count"));
        var isKnown = missing != "area";
        Assert.Equal(
            isKnown ? ("0", "0") : ("null", "null"),
            (InFile(view, "since_last_visit", "new"), InFile(view, "since_last_visit", "gone"))
        );
        Assert.Equal("left out", InFile(view, "since_last_visit", "count"));
        Assert.Equal("left out", InFile(view, "open_questions", "new"));
        Assert.All(view.Tiles.Where(t => t.Key != "could_not_see"), t =>
            Assert.True(t.Count is not null || t.New is not null || t is { LeadsTo: [], CouldNotSee: not null }, t.Key)
        );
        Assert.Equal("0", InFile(view, "answered", "count"));
    }

    /// <summary>One that is new makes both a number.</summary>
    [Fact]
    public async Task WhatIsNewOrGoneIsKnownTogether()
    {
        using var server = new SeenServer();
        Observation blind = Build.Blind("kube", Sight.NotAllowed, "this account may not ask the cluster");
        await server.Visit([blind]);
        await server.Visit(Ss(Tcp("nc", 9100)), [blind]);
        var view = View(server);
        Assert.Equal(("1", "0"), (InFile(view, "since_last_visit", "new"), InFile(view, "since_last_visit", "gone")));
    }

    /// <summary>No number of known holes when nobody looked into any image and there may be one.</summary>
    [Theory]
    [InlineData("nobody", "null", "Nobody looked for known holes on this visit.")]
    [InlineData("docker shut", "null", "Nobody looked for known holes on this visit.")]
    [InlineData("only a cluster", "null", OfCluster)]
    [InlineData("neither", "0", null)]
    [InlineData("no image let us in", "null", "We could not look into every image, so there may be more.")]
    [InlineData("one image", "0", "We could not look into every image, so there may be more.")]
    [InlineData("one image and a cluster", "0", OfCluster)]
    [InlineData(
        "a cluster and an image that we missed",
        "0",
        "We could not look into every image, so there may be more."
    )]
    public async Task WithoutAnImageThereIsNoNumberOfHoles(string there, string count, string? says)
    {
        var shop = Build.Docker(Build.Container("shop"), Build.Container("db"));
        Observation[] none = [Build.Blind("docker", Sight.NotPresent, "there is no Docker here")];
        var cluster = Build.Kube(Build.Workload(Build.Healthy));
        Gap Missed(string name) =>
            new("the image of " + name, "it took too long", KnownHoles.Rule) { Subjects = ["docker/" + name] };
        var one = Build.Holes(Holes("shop", "shop:1", 0, 0));
        var view = await First(
            there switch
            {
                "nobody" => shop,
                "docker shut" => [Build.Blind("docker", Sight.NotAllowed, "this account may not ask Docker")],
                "only a cluster" => [.. none, .. cluster],
                "neither" => none,
                "no image let us in" => [.. shop, .. Build.Holes().With(Missed("shop"), Missed("db"))],
                "one image" => [.. shop, .. one.With(Missed("db"))],
                "one image and a cluster" => [.. shop, .. one, .. cluster],
                _ => [.. shop, .. one.With(Missed("db")), .. cluster],
            }
        );
        Assert.Equal(
            (count, says),
            (InFile(view, "known_holes", "count"), Tile(view, "known_holes").CouldNotSee?.Words)
        );
    }

    private const string OfCluster = "Senn does not look into the images of the cluster yet, so there may be more.";

    /// <summary>An area that we did not see at all is more than one that we saw in part. The list has both.</summary>
    [Fact]
    public async Task AnAreaThatWeDidNotSeeIsNotOneInPart()
    {
        var view = await Again(
            Ss(Tcp("nc", 9100)).With(new Gap("two lines of ss", "we did not understand them")),
            [Build.Blind("docker", Sight.NotAllowed, "this account may not ask Docker")]
        );
        // The sentence before it says how many areas are missing. "Some of it" would be some of those.
        Assert.Equal(SomeOfTheRest, view.Visit.Partly!.Words);
        Assert.Contains(view.CouldNotSee, s => s.Words.Contains("this account may not ask Docker"));
        Assert.Equal(
            "We could not look into every area, so there may be more to decide.",
            Tile(view, "open_questions").CouldNotSee!.Words
        );
        Assert.Equal(
            "We could not look into every area, so more may be new or gone.",
            Tile(view, "since_last_visit").CouldNotSee!.Words
        );
    }

    /// <summary>Of an image that we looked into, nobody says that we did not. And the disk of Docker is no image.</summary>
    [Theory]
    [InlineData("nothing", null)]
    [InlineData("disk", null)]
    [InlineData("java", "We did not get to see everything in the images, so there may be more.")]
    [InlineData("old", "We did not get to see everything in the images, so there may be more.")]
    [InlineData("stopped", "We could not look into every image, so there may be more.")]
    [InlineData("cluster", OfCluster)]
    [InlineData("none", "Nobody looked for known holes on this visit.")]
    public async Task TheHolesSayWhatWasNotSeen(string missing, string? says)
    {
        var docker = Build.Docker(Root("shop", "shop:1"));
        var holes = Build.Holes(Holes("shop", "shop:1", 1, 0));
        var view = await First(
            missing == "disk"
                ? docker.With(new Gap("how much space Docker uses", "it took too long", "R-HOUSE-02"))
                : docker,
            missing switch
            {
                "java" => holes.With(new Gap("Java archives", "there is no list for them", KnownHoles.Rule)),
                "old" =>
                [
                    holes[0] with
                    {
                        Sight = Sight.Stale,
                        Why = "the list is 20 days old",
                        Unlock = "Get a new one.",
                    },
                ],
                "stopped" => holes.With(
                    new Gap("the image of old-shop", "it does not run", KnownHoles.Rule)
                    {
                        Subjects = ["docker/old-shop"],
                    }
                ),
                "none" => [],
                _ => holes,
            },
            missing == "cluster" ? Build.Kube(Build.Workload(Build.Healthy)) : []
        );
        Assert.Equal(says, Tile(view, "known_holes").CouldNotSee?.Words);
    }

    /// <summary>What we do not read of a site is nothing that a port has to say.</summary>
    [Fact]
    public async Task AFindingHasOnlyWhatWasNotReadForIt()
    {
        var view = await First(
            Ss(Tcp("nginx", 443), Tcp("chatd", 5222), Tcp("", 8080, "127.0.0.1")),
            Build.Docker(
                Build.Container("shop", user: "root", published: [new PortBinding("127.0.0.1", 8080, 80, "tcp")])
            ),
            [
                Build.Seen(
                    "web",
                    new WebState(
                        "www-data",
                        [new(["shop.example.org"], ["443 ssl"], ["127.0.0.1:8080"], false, "/etc/nginx/x")],
                        [],
                        []
                    )
                ),
            ]
        );
        static bool IsOfSites(Sentence s) => s.Words.StartsWith("For a site we do not read");
        var group = view.Reach.Groups.Single(g => g.Key == "anywhere");
        Assert.Contains(group.NotRead, IsOfSites);
        var port = All(view).Single(f => f.Says[0].Words.StartsWith("chatd listens"));
        Assert.Equal("anywhere", port.Reach!.Group);
        Assert.NotEmpty(port.Reach.NotRead);
        Assert.DoesNotContain(port.Reach.NotRead, IsOfSites);
        var behindSite = All(view).Single(f => f.Rule == "R-PRIV-02");
        Assert.Equal("anywhere", behindSite.Reach!.Group);
        // The row that makes it open is one of its rows, also when there is a port in between.
        Assert.Contains("site:shop.example.org", behindSite.Rows!);
        Assert.Contains(behindSite.Reach.NotRead, IsOfSites);
    }

    /// <summary>
    /// A port on 127.0.0.1 and on the network of the containers has one row, and its finding stands where the row does. This
    /// goes when the rule changes: today a finding goes by 127.0.0.1 alone there (WaysIn.Width). Once it goes by both, the
    /// first check of the test fails. Then take out ViewReach.GroupOf and this test.
    /// </summary>
    [Fact]
    public async Task AFindingStandsInTheGroupOfItsRow()
    {
        using var server = new SeenServer();
        var visit = await server.Visit(FullServer.Seen());
        var ofRule = visit.Records.Single(r => r.FindingInfo.Title.StartsWith("The image of courier"));
        Assert.Equal(Zone.ThisServer, ReachFacts.ZoneOf(ofRule));

        var view = View(server);
        var groups = view.Reach.Groups.SelectMany(g => g.Rows.Select(r => (r.Id, g.Key))).ToDictionary();
        var courier = All(view).Single(f => f.Rule == "R-HOLE-01" && f.Each!.Any(p => p.Name == "courier"));
        Assert.Equal("containers", courier.Reach!.Group);
        Assert.DoesNotContain(courier.Reach.NotRead, s => s.Words.StartsWith("Another tunnel"));
        Assert.All(All(view).Where(f => f.Reach is not null), f =>
        {
            string[] rows = [.. f.Rows ?? [], .. f.Each?.Take(1).SelectMany(p => p.Rows) ?? []];
            Assert.True(rows.Length == 0 || rows.Any(r => groups[r] == f.Reach!.Group), Words(f));
        });
    }

    /// <summary>What to do has it already.</summary>
    [Fact]
    public async Task WhatToLeaveAsItIsIsSaidOnce()
    {
        var view = await First(Ss(Udp("", 51820)));
        var port = Assert.Single(All(view), f => f.Rule == "R-REACH-02");
        Assert.EndsWith("on every network of this server.", port.Says[0].Words);
        Assert.Equal("If you use WireGuard, leave port 51820 as it is.", port.WhatToDo);
        Assert.DoesNotContain(port.Says, s => s.Words.Contains("If you use WireGuard"));
    }

    /// <summary>A title from an earlier visit is a plain text when no name can be in it.</summary>
    [Fact]
    public async Task OnlyWhatHasANameIsUnsplit()
    {
        using var server = new SeenServer();
        await server.Visit(
            Ss(Tcp("", 9100), Udp("", 51820), Tcp("chatd", 5222)),
            Build.Docker(5_000_000_000, 0, 2, Build.Container("old", state: "exited", project: "")),
            Build.Updates(total: 9, security: 2, reboot: true, auto: false, esm: 3)
        );
        await server.Visit(Ss(), Build.Docker(), Build.Updates());
        var gone = View(server).Everything.Where(f => f.Since == "gone").ToList();
        Assert.True(gone.Count >= 9, string.Join("\n", gone.Select(Words)));
        Assert.Equal(
            ["chatd listens on port 5222 (tcp) on every network of this server."],
            gone.Where(f => f.Says[0].IsUnsplit).Select(f => f.Says[0].Words)
        );
    }

    /// <summary>The signs of a file as the page counts them, without spaces and new lines between the values.</summary>
    private static int Signs(ViewDocument view) => ViewJson.Of(view, ViewJson.Compact.ViewDocument).Length;

    /// <summary>Just under our limit all of it is there, and with one finding more one is left out. The page counts the same.</summary>
    [Fact]
    public void TheLimitIsCountedAsThePageCounts()
    {
        static ViewDocument Files(int count) => Of(Many(1, count, 0));
        static int Values(ViewDocument view) => ViewBuilder.ValuesIn(Json(view));
        var (some, more) = (Files(1100), Files(1200));
        int Up(Func<ViewDocument, int> size, int limit) => (limit - size(some)) * 100 / (size(more) - size(some));
        var most = 1100 + Math.Min(Up(Values, ViewBuilder.MaxValues), Up(Signs, ViewBuilder.MaxCharacters));
        var (whole, cut) = (Files(most), Files(most + 1));
        Assert.Equal((0, 1), (whole.LeftOut, cut.LeftOut));
        Assert.All([whole, cut], v => Assert.Equal(PageReads.Values(JsonNode.Parse(Json(v))), Values(v)));
        Assert.InRange(Signs(whole), ViewBuilder.MaxCharacters - 1000, ViewBuilder.MaxCharacters);
    }

    /// <summary>What we went by on an earlier visit has no name in it either, when it is one of our sentences with a place.</summary>
    [Fact]
    public async Task AnEarlierWayWithoutANameIsPlain()
    {
        using var server = new SeenServer();
        await server.Visit(
            Ss(Tcp("", 9100), Tcp("", 9200, "203.0.113.9")),
            Build.Docker(
                Build.Container("db", user: "root", published: [new PortBinding("0.0.0.0", 5432, 5432, "tcp")])
            )
        );
        await server.Visit(
            [Build.Blind("host.listeners", Sight.Failed, "ss gave no answer")],
            [Build.Blind("docker", Sight.Failed, "Docker gave no answer")]
        );
        var kept = All(View(server)).Where(f => f.Reach is not null).ToList();
        Assert.Contains(kept, f => f.Reach!.RestsOn.Any(s => s.Words == "It listens on every IPv4 address."));
        Assert.Contains(kept, f => f.Reach!.RestsOn.Any(s => s.Words.Contains("203.0.113.9")));
        Assert.Contains(kept, f => f.Reach!.RestsOn.Any(s => s.Words.StartsWith("Docker publishes its port")));
        Assert.All(kept.SelectMany(f => f.Reach!.RestsOn), s => Assert.False(s.IsUnsplit, s.Words));

        await server.Visit(Ss(), Build.Docker());
        var seenAgain = View(server).Everything.Where(f => f.Rule == "R-BLIND-01" && f.Since == "gone").ToList();
        Assert.Equal(2, seenAgain.Count);
        Assert.All(seenAgain, f => Assert.False(f.Says[0].IsUnsplit, Words(f)));
    }

    /// <summary>The note calls both the same. In the view each has an id of its own, and its kind stands beside its name.</summary>
    [Fact]
    public async Task TwoAppsOfOneNameAreTwo()
    {
        var app = Build.Workload(Build.Healthy) with { Namespace = "web", Name = "shop", HostNetwork = true };
        var view = await First(Build.Kube(app, app with { Kind = "StatefulSet" }));
        var both = All(view).Where(f => f.Rule == "R-REACH-04").ToList();
        Assert.Equal(2, both.Select(f => f.Id).Distinct().Count());
        Assert.NotNull(both[0].Item);
        Assert.Equal(both[0].Item, both[1].Item);
        Assert.Equivalent(
            new[]
            {
                Sentence
                    .Of(
                        SentencePart.Name("web/shop"),
                        SentencePart.Plain(" (Deployment) uses the server's own network.")
                    )
                    .Parts,
                Sentence
                    .Of(
                        SentencePart.Name("web/shop"),
                        SentencePart.Plain(" (StatefulSet) uses the server's own network.")
                    )
                    .Parts,
            },
            both.Select(f => f.Says[0].Parts)
        );
        Assert.Equal(
            [
                ("workload:web/Deployment/shop", "web/shop (Deployment)"),
                ("workload:web/StatefulSet/shop", "web/shop (StatefulSet)"),
            ],
            view.Reach.Groups.SelectMany(g => g.Rows).Select(r => (r.Id, r.What)).Order()
        );
    }

    /// <summary>A kind that Kubernetes does not have was typed by whoever may create a pod. It must not read like our words.</summary>
    [Fact]
    public async Task AMadeUpKindStaysInTheName()
    {
        const string kind = "is fine\"</script>/x";
        var app = Build.Workload(Build.Healthy) with { Namespace = "web", Name = "shop", HostNetwork = true };
        var alone = app with { Name = "blog", Kind = kind };
        var root = Build.Healthy with { Name = "proxy", RunAsUser = 0 };
        var view = await First(
            Build.Kube(app with { Containers = [root] }, app with { Kind = kind, Containers = [root] }, alone)
        );
        var titles = All(view).Select(f => f.Says[0]).ToList();
        Assert.Contains(titles, t => t.Parts[0] == SentencePart.Name($"web/shop ({kind})"));
        Assert.All(titles.SelectMany(t => t.Parts).Where(p => !p.IsName), p => Assert.DoesNotContain("fine", p.Text));
        // The same name for both kinds of findings, and the container behind it.
        Assert.Contains(titles, t =>
            t.Words.StartsWith("The container web/shop (Deployment) (proxy) is set to run as root")
        );
        Assert.Contains(titles, t =>
            t.Words.StartsWith($"The container web/shop ({kind}) (proxy) is set to run as root")
        );
        // It stands there once, so nothing is added.
        Assert.Contains(titles, t => t.Parts[0] == SentencePart.Name("web/blog"));
        var rows = view.Reach.Groups.SelectMany(g => g.Rows).ToList();
        Assert.Equal("web/shop (" + kind + ")", rows.Single(r => r.Id == $"workload:web/{kind}/shop").What);
        Assert.Equal("web/blog", rows.Single(r => r.Id == $"workload:web/{kind}/blog").What);
    }

    /// <summary>The page goes by the ids in the file. What is gone has none there, so nothing stands twice.</summary>
    [Fact]
    public async Task OneThatIsGoneMakesNoNameStandTwice()
    {
        using var server = new SeenServer();
        var app = Build.Workload(Build.Healthy) with { Namespace = "web", Name = "shop", HostNetwork = true };
        await server.Visit(Build.Kube(app));
        await server.Visit(Build.Kube(app with { Kind = "StatefulSet" }));
        var view = View(server);
        Assert.All(All(view).Where(f => f.Rule == "R-REACH-04"), f => Assert.StartsWith("web/shop uses", Words(f)));
        Assert.Equal("web/shop", Assert.Single(view.Reach.Groups.SelectMany(g => g.Rows)).What);
    }

    /// <summary>What anybody can do with a hole is one sentence on the page, for one container and for several.</summary>
    [Fact]
    public async Task WhatAHoleMeansIsSaidInOneWay()
    {
        const string means = "Somebody who can reach such a program may be able to use one.";
        var view = await First(
            Build.Docker(Root("a", "a:1"), Root("b", "b:1"), Root("c", "b:1")),
            Build.Holes(Holes("a", "a:1", 4, 0), Holes("b", "b:1", 4, 0), Holes("c", "b:1", 4, 0))
        );
        var holes = All(view).Where(f => f.Rule == "R-HOLE-01").ToList();
        Assert.Equal([1, 2], holes.Select(f => f.Each!.Count).Order());
        Assert.All(holes, f => Assert.Single(f.Says, s => s.Words == means));
        // After it stands only what the scanner cannot tell.
        Assert.All(holes, f => Assert.Equal(means, f.Says[^2].Words));
        Assert.DoesNotContain("reach the program", Json(view));
    }

    /// <summary>The same for a container that is set to run as root. The page gathers the same sentences of several findings.</summary>
    [Fact]
    public async Task WhatRootMeansIsSaidInOneWay()
    {
        const string means = "If a container keeps root, a flaw in the app has more to work with.";
        var view = await First(
            Build.Docker(
                Build.Container("a", user: "root"),
                Build.Container("b", user: "root"),
                Build.Container("c", user: "root")
            )
        );
        var root = All(view).Where(f => f.Rule == "R-PRIV-02").ToList();
        Assert.NotEmpty(root);
        Assert.All(root, f => Assert.Equal(means, f.Says[2].Words));
        Assert.All(root, f => Assert.StartsWith("Some programs switch to another user by themselves", f.Says[1].Words));
        Assert.DoesNotContain("keeps root", Json(view).Replace(means, ""));
    }

    [Fact]
    public async Task CriticalAndInformationalSeveritiesEmitCleanly()
    {
        var view = await First(
            Build.Web(Build.Cert(TimeSpan.FromDays(2))),
            [Build.Blind("docker", Sight.NotAllowed, "this account may not ask Docker")]
        );
        Assert.Contains(All(view), f => f.Rule == "R-EXP-01" && f.Severity == "critical");
        Assert.Contains(view.CouldNotSee, s => s.Words.EndsWith(": this account may not ask Docker. Let us in."));
        Assert.Null(view.Visit.Partly);

        using var server = new SeenServer();
        await server.Visit(Build.Docker());
        await server.Visit([Build.Blind("docker", Sight.NotAllowed, "this account may not ask Docker")]);
        Assert.Contains(All(View(server)), f =>
            f.Rule == "R-BLIND-01" && f.Severity == "informational" && f.WhyHere is null
        );
    }

    [Fact]
    public async Task WhatNobodyCouldCheckSaysWhy()
    {
        using var server = new SeenServer();
        await server.Visit(Build.Docker(Root("shop", "shop:1")));
        await server.Visit([Build.Blind("docker", Sight.NotAllowed, "this account may not ask Docker")]);
        var view = View(server);
        var kept = Assert.Single(All(view), f => f.Rule == "R-PRIV-02");
        Assert.Equal(
            "We could not check this one again, so it may have changed. The reason: this account may not ask Docker.",
            kept.NotChecked!.Words
        );
        Assert.Contains(kept.Id, Tile(view, "since_last_visit").LeadsTo);
        // Its title is from an earlier visit, so nothing of now tells where the name is.
        Assert.True(kept.Says[0].IsUnsplit);
    }

    /// <summary>Every sentence that says why something is where it is starts with how bad it is, and the view takes that off.</summary>
    [Fact]
    public void EveryReasonIsASentenceWithoutTheGrade()
    {
        var keys = Wording
            .All.Keys.Where(k => Wording.All[k].StartsWith("Rated {severity}") && k != "why.said")
            .ToList();
        Assert.True(keys.Count >= 7);
        Assert.All(keys, k => Assert.Matches("^[A-Z].*[.]$", Wording.SayAfter(k, "Rated {severity}", ("names", "x"))));
    }

    internal static Visit Many(int ports, int others, int longer, int local = 0)
    {
        Listener[] items =
        [
            .. Enumerable.Range(0, ports).Select(i => Tcp($"p{i}", 10_000 + i)),
            .. Enumerable.Range(0, local).Select(i => Tcp($"p{i}", 20_000 + i, "127.0.0.1")),
        ];
        Observation[] seen =
        [
            .. Ss(items),
            .. Build.Basics(
                files:
                [
                    .. Enumerable
                        .Range(0, others)
                        .Select(i =>
                            Build.File(
                                $"/srv/{i:0000}{new string('x', longer)}/.env",
                                UnixFileMode.OtherRead,
                                everyone: true
                            )
                        ),
                ]
            ),
        ];
        var (found, not) = Checker.Run(seen, Build.Now);
        var map = ReachBuilder.Build(seen);
        return new Visit("v", "testhost", Build.Now, true, seen, found, not, map, "", default)
        {
            Earlier = [new(() => map, m => new Hidden(seen, m))],
        };
    }

    [Fact]
    public void SizeBudgetDropsNonQuestionsAtThreeQuartersAndNeverDropsQuestions()
    {
        var visit = Many(200, 2500, 40);
        var view = ViewBuilder.Build(visit, [], new(new Dictionary<string, Reply>(), []))!;
        var json = Json(view);
        Schema.AssertValidView(json);
        PageReads.Whole(json);
        Assert.InRange(Signs(view), ViewBuilder.MaxCharacters / 2, ViewBuilder.MaxCharacters);
        Assert.InRange(ViewBuilder.ValuesIn(json), 0, ViewBuilder.MaxValues);
        Assert.Equal(visit.Records.Count(NoteRenderer.IsToDecide), view.Questions.Count);
        Assert.True(view.LeftOut > 0);
        Assert.Equal(visit.Records.Count, view.Questions.Count + view.Everything.Count + view.LeftOut);
    }

    /// <summary>
    /// The page shows a mark that is piled up on a letter as its code, such as "U+0301", and counts that. We count one sign.
    /// So the room above our limit has to be enough for it.
    /// </summary>
    [Fact]
    public void PiledUpAccentsFitIntoTheRoomAboveOurLimit()
    {
        var piled = "a" + new string('\u0301', 252);
        var many = Many(20, 2500, 40);
        Observation[] seen =
        [
            .. many.Observations,
            .. Build.Docker([.. Enumerable.Range(0, 10).Select(i => Root(piled + i, "shop:1"))]),
        ];
        var (found, not) = Checker.Run(seen, Build.Now);
        var view = Of(
            many with
            {
                Observations = seen,
                Records = found,
                NotChecked = not,
                Reach = ReachBuilder.Build(seen),
            }
        );
        Assert.True(view.LeftOut > 0); // it is as full as we make one
        var json = ViewJson.Of(view, ViewJson.Compact.ViewDocument);
        Assert.InRange(json.Length, ViewBuilder.MaxCharacters * 9 / 10, ViewBuilder.MaxCharacters);
        var marks = json.Count(c => c == '\u0301');
        Assert.True(marks > 5_000, $"only {marks}");
        Assert.InRange(json.Length + marks * ("U+0301".Length - 1), 0, ViewBuilder.MostCharacters);
    }

    /// <summary>The page counts values too, and a map of short rows has many in few characters.</summary>
    [Fact]
    public void TheLimitOfValuesHoldsByItself()
    {
        var some = Many(5, 1500, 0, local: 2300);
        var view = ViewBuilder.Build(some, [], new(new Dictionary<string, Reply>(), []))!;
        Assert.InRange(Signs(view), 0, ViewBuilder.MaxCharacters * 9 / 10);
        Assert.InRange(ViewBuilder.ValuesIn(Json(view)), ViewBuilder.MaxValues * 9 / 10, ViewBuilder.MaxValues);
        Assert.True(view.LeftOut > 0);

        // Here the rows alone are too many values, and nobody can leave out a row.
        var all = Many(5, 0, 0, local: 4500);
        Assert.Null(ViewBuilder.Build(all, [], new(new Dictionary<string, Reply>(), [])));
    }

    /// <summary>New ones are counted, so they stay as long as there is another one to leave out.</summary>
    [Fact]
    public void WhatATileCountsGoesLast()
    {
        var visit = Many(10, 3000, 40) with { ComparedWith = new(ComparedBaseline.Visit, Build.Earlier) };
        var records = visit
            .Records.Select(
                (r, i) =>
                    i % 100 == 0
                        ? r
                        : r with
                        {
                            StatusId = NoteRenderer.IsToDecide(r) ? r.StatusId : FindingRecord.StillThere,
                        }
            )
            .ToList();
        var view = ViewBuilder.Build(visit with { Records = records }, [], new(new Dictionary<string, Reply>(), []))!;
        Assert.True(view.LeftOut > 0);
        Assert.Equal(records.Count(r => r.StatusId == FindingRecord.New), Tile(view, "since_last_visit").New);
        Assert.Null(Tile(view, "since_last_visit").CouldNotSee);
    }

    [Fact]
    public void WhenEvenTheCountedOnesDoNotFitTheTileSaysSo()
    {
        var visit = Many(10, 3000, 40) with { ComparedWith = new(ComparedBaseline.Visit, Build.Earlier) };
        var view = ViewBuilder.Build(visit, [], new(new Dictionary<string, Reply>(), []))!;
        PageReads.Whole(Json(view));
        Assert.True(view.LeftOut > 0);
        Assert.Equal(visit.Records.Count - view.LeftOut, Tile(view, "since_last_visit").New);
        Assert.Contains("did not fit", Tile(view, "since_last_visit").CouldNotSee!.Words);
    }

    [Fact]
    public async Task FullServerPassesViewSchema()
    {
        using var server = new SeenServer();
        await server.Visit(FullServer.Seen(cacheRuns: false));
        await server.Visit(FullServer.Seen(player: "other", newRow: true));
        var view = View(server);
        Assert.NotEmpty(view.Questions);
        Assert.All(All(view).Where(f => f.Since != "gone"), f =>
            Assert.All(f.Says, s => Assert.False(s.IsUnsplit, s.Words))
        );
        Assert.All(All(view), f => Assert.True(f.WhyHere?.IsUnsplit != true, f.WhyHere?.Words));
        Assert.All(All(view), f => Assert.All(f.Reach?.RestsOn ?? [], s => Assert.False(s.IsUnsplit, s.Words)));
    }

    /// <summary>A program can call itself anything. It cannot look like our words, and no control sign gets out.</summary>
    [Fact]
    public async Task TerminalEscapesAndAllSpaceName()
    {
        using var server = new SeenServer();
        await server.Visit(Ss(Tcp("\u001b[2J\u202e", 9100), Tcp("   ", 9101)));
        var json = Json(View(server));
        Assert.DoesNotContain(json, c => char.IsControl(c) && c != '\n' || c == '\u202e');
        Assert.Contains("""{ "name": "   " }""", Regex.Replace(json, @"\s*\n\s*", " "));
    }

    /// <summary>The visit puts answers away too. Only what the owner did after it is later, and of that the last thing.</summary>
    [Fact]
    public async Task LaterIgnoresVisitTimeRetirementsAndPicksNewestPostVisitChange()
    {
        using var server = new SeenServer();
        Observation[] Seen(string program) => Ss(Tcp(program, 9100), Tcp("chatd", 5222));
        var first = await server.Visit(Seen("node_exporter"));
        await server.Answer(Assert.Single(Open(first, "9100")), "intended", "the first");
        await server.Answer(Assert.Single(Open(first, "5222")), "intended", "it stays");
        var second = await server.Visit(Ss(Tcp("nc", 9100, "203.0.113.9"), Tcp("chatd", 5222)));
        Assert.NotEmpty(server.PutAway());
        var (port, chat) = (Assert.Single(Open(second, "9100")), Assert.Single(Open(second, "5222")));
        var before = View(server);
        Assert.All(All(before), f => Assert.Null(f.Later));
        Assert.Equal("the first", Finding(before, port).EarlierAnswer!.Why);

        async Task Do(FindingRecord record, int hours, params string[] what)
        {
            var (code, _, errors) = await AnswerCommandTests.Cli(
                server.Data,
                server.At.AddHours(hours),
                ["answer", record.FindingInfo.Uid, .. what]
            );
            Assert.Equal((0, ""), (code, errors));
        }

        await Do(chat, 1, "clear");
        await Do(chat, 2, "wrong", "--why", "no longer");
        await Do(chat, 3, "clear");
        Assert.Equal(new ViewLater(ViewFindings.At(server.At.AddHours(3)), null), Finding(View(server), chat).Later);
        await Do(chat, 4, "intended", "--why", "it is right after all");
        await Do(port, 5, "wrong");
        var after = View(server);
        var at = ViewFindings.At(server.At.AddHours(4));
        Assert.Equal(new ViewLater(at, new("intended", "it is right after all", at)), Finding(after, chat).Later);
        Assert.Equal("it stays", Finding(after, chat).Answer!.Why);
        Assert.Equal("not_true", Finding(after, port).Later!.Answer!.Says);
        Assert.Equal("the first", Finding(after, port).EarlierAnswer!.Why);
        Assert.Equal(
            before.Tiles.Select(t => (t.Key, t.Count, string.Join(' ', t.LeadsTo))),
            after.Tiles.Select(t => (t.Key, t.Count, string.Join(' ', t.LeadsTo)))
        );
    }

    /// <summary>A secret that stands where a name is cut must not get out as half of one.</summary>
    [Fact]
    public void ScrubsBeforeCuttingAndKeepsTileCountsConsistentAtSizeLimit()
    {
        const string secret = "canary7Qx9canary7Qx9";
        var many = Many(20, 3000, 40);
        Observation[] seen =
        [
            .. many.Observations,
            .. Build.Docker(
                Enumerable
                    .Range(50, 40)
                    .Select(i => Root(new string('n', i) + "-password=" + secret, "shop:1"))
                    .ToArray()
            ),
        ];
        var (found, not) = Checker.Run(seen, Build.Now);
        var visit = many with
        {
            Observations = seen,
            Records = found,
            NotChecked = not,
            Reach = ReachBuilder.Build(seen),
        };
        var view = ViewBuilder.Build(visit, [], new(new Dictionary<string, Reply>(), []))!;
        var json = Json(view);
        Schema.AssertValidView(json);
        PageReads.Whole(json);
        Assert.DoesNotContain("canary", json);
        Assert.True(view.LeftOut > 0);
        var ids = All(view).Select(f => f.Id).ToHashSet();
        Assert.All(view.Tiles, t => Assert.All(t.LeadsTo, id => Assert.Contains(id, ids)));
        Assert.All(view.Tiles.Where(t => t.Key is "open_questions" or "known_holes" or "answered"), t =>
            Assert.Equal(t.LeadsTo.Count, t.Count ?? 0)
        );
    }

    /// <summary>The fields of an interface in portal/src/format.ts, those that it takes from another one first.</summary>
    private static string[] FieldsOf(string format, string type)
    {
        var its = Regex.Match(
            format,
            $$"""export interface {{type}}(?: extends (\w+))? \{\n(.*?)\n\}""",
            RegexOptions.Singleline
        );
        Assert.True(its.Success, type);
        return
        [
            .. its.Groups[1].Success ? FieldsOf(format, its.Groups[1].Value) : [],
            .. Regex
                .Matches(its.Groups[2].Value, @"^  (\w+)\??:", RegexOptions.Multiline)
                .Select(m => m.Groups[1].Value),
        ];
    }

    [Fact]
    public async Task TheFieldsStandInTheOrderOfThePagesFormat()
    {
        var format = File.ReadAllText(Path.Combine(ChangesTests.Repo(), "portal/src/format.ts"));
        using var server = new SeenServer();
        var first = await server.Visit(FullServer.Seen(cacheRuns: false));
        foreach (var asked in first.Records.Where(NoteRenderer.IsToDecide))
        {
            await server.Answer(asked, "intended", "it is meant to be so");
        }

        var second = await server.Visit(FullServer.Seen(player: "other", dbHoles: 20, newRow: true));
        await server.Answer(second.Records.First(NoteRenderer.IsToDecide), "intended", "this too");
        var view = JsonNode.Parse(Json(View(server)))!;
        JsonObject[] In(JsonNode? list) => [.. (list?.AsArray() ?? []).Select(n => n!.AsObject())];
        JsonObject[] findings = [.. In(view["questions"]), .. In(view["everything"])],
            parts = [.. findings.SelectMany(f => In(f["each"]))],
            answered = [.. findings, .. parts],
            groups = In(view["reach"]!["groups"]),
            rows = [.. groups.SelectMany(g => In(g["rows"]))];
        JsonObject[] Its(IEnumerable<JsonObject> of, string field) =>
            [.. of.Select(o => o[field]).OfType<JsonObject>()];
        Assert.All(
            new (string Type, JsonObject[] Its)[]
            {
                ("SennFile", [view.AsObject()]),
                ("Visit", [view["visit"]!.AsObject()]),
                ("ComparedWith", [view["visit"]!["compared_with"]!.AsObject()]),
                ("Change", In(view["changed_without_question"])),
                ("Finding", findings),
                ("NamedPart", parts),
                ("FindingReach", Its(findings, "reach")),
                ("Answer", Its(answered, "answer")),
                ("EarlierAnswer", Its(findings, "earlier_answer")),
                ("Later", Its(answered, "later")),
                ("SinceTile", [.. In(view["tiles"]).Where(t => t.ContainsKey("new"))]),
                ("CountTile", [.. In(view["tiles"]).Where(t => !t.ContainsKey("new"))]),
                ("Reach", [view["reach"]!.AsObject()]),
                ("Group", groups),
                ("Row", rows),
                ("Port", Its(rows, "port")),
                ("KnownHoles", Its(rows, "known_holes")),
            },
            one =>
            {
                Assert.True(one.Its.Length > 0, one.Type);
                var order = FieldsOf(format, one.Type);
                Assert.All(one.Its, o => Assert.Equal(order.Where(o.ContainsKey), o.Select(f => f.Key)));
            }
        );
    }

    private static ViewDocument Of(Visit visit) =>
        ViewBuilder.Build(visit, visit.Records, new(new Dictionary<string, Reply>(), []))!;

    /// <summary>The page shows them in the order of the file. So what is worse stands first, whatever the order of the records is.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhatIsWorseStandsFirstInEverything(bool turned)
    {
        Observation[] seen =
        [
            .. Build.Basics(
                disks: [new("/", "ext4", 100, 86)],
                files:
                [
                    Build.File("/srv/a/.env", UnixFileMode.OtherRead, everyone: true),
                    Build.File("/srv/b/.env", UnixFileMode.OtherRead, everyone: true),
                ]
            ),
        ];
        using var server = new SeenServer();
        var first = await server.Visit(seen);
        // The owner is asked about the disk. With an answer it is one of the others.
        await server.Answer(first.Records.Single(r => r.FindingInfo.Analytic.Uid == "R-HOUSE-01"), "intended");
        await server.Visit(seen);
        var last = ReadAgain.Last(server.Data);
        // One that is gone comes last, however bad it was.
        var gone = Build.Record("R-SECRET-01", "file/srv/old/.env", "host.basics") with
        {
            StatusId = FindingRecord.Gone,
            SeverityId = 5,
        };
        var visit = last with { Records = [gone, .. turned ? last.Records.Reverse() : last.Records] };
        var everything = Of(visit).Everything;
        Assert.Equal(["R-SECRET-01", "R-SECRET-01", "R-HOUSE-01"], everything.Take(3).Select(f => f.Rule));
        Assert.NotNull(everything[0].Item);
        Assert.Equal(everything[0].Item, everything[1].Item);
        Assert.Equal(gone.FindingInfo.Uid, everything[^1].Id);
    }

    /// <summary>Also a bad one that is gone stays longer than a harmless one that is there.</summary>
    [Fact]
    public void TheLowestRatedGoFirst()
    {
        var visit = Many(10, 3000, 40) with { ComparedWith = new(ComparedBaseline.Visit, Build.Earlier) };
        List<FindingRecord> records =
        [
            .. visit.Records.Select(
                (r, i) =>
                    NoteRenderer.IsToDecide(r)
                        ? r
                        : r with
                        {
                            SeverityId = i % 2 == 0 ? 2 : 4,
                            StatusId =
                                i % 3 == 0 ? FindingRecord.New
                                : i % 3 == 1 ? FindingRecord.StillThere
                                : r.StatusId,
                        }
            ),
        ];
        var view = Of(visit with { Records = records });
        var kept = All(view).Select(f => f.Id).ToHashSet();
        Assert.True(view.LeftOut > 0);
        // Those that a tile names go after the ones that none names.
        foreach (var its in records.GroupBy(r => r.StatusId == FindingRecord.New))
        {
            var worstLeft = its.Where(r => !kept.Contains(r.FindingInfo.Uid))
                .Select(r => r.SeverityId)
                .DefaultIfEmpty();
            var mildestKept = its.Where(r => kept.Contains(r.FindingInfo.Uid) && !NoteRenderer.IsToDecide(r))
                .Select(r => r.SeverityId)
                .DefaultIfEmpty(5);
            Assert.True(worstLeft.Max() <= mildestKept.Min(), $"new: {its.Key}");
        }
    }
}
