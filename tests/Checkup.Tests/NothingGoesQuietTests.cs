using System.Text.RegularExpressions;
using Checkup.Probes;
using Checkup.Records;
using Checkup.Run;
using Checkup.Tests.Support;
using static Checkup.Tests.ComesAndGoesTests;
using static Checkup.Tests.SamePortTests;

namespace Checkup.Tests;

/// <summary>
/// An answer for a port whose holder comes into sight and goes out of it. It is asked again, or it holds and is listed.
/// It never goes away without a word, and the list of answers never says that there was none.
/// </summary>
public class NothingGoesQuietTests
{
    private static async Task<string> Answers(SeenServer server)
    {
        var (code, said, _) = await AnswerCommandTests.Cli(server.Data, server.At, ["answers"]);
        Assert.Equal(0, code);
        return said;
    }

    private static string Flat(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static bool Names(string text, int port) => Regex.IsMatch(text, $@"\b{port}\b");

    /// <summary>What has to be true of every visit: an open port is a question, or stands there with an answer.</summary>
    private static void IsNotQuiet(Visit v, int port)
    {
        Assert.True(Names(Part(v, Yours), port) || v.Note.Contains(Told) && Names(Part(v, Told), port), v.Note);
    }

    private static readonly Observation[] Nameless = Ss(Udp("", 45999));

    /// <summary>A user says yes, root looks once, and then the user looks again and again.</summary>
    [Theory]
    [InlineData("cloudflared")]
    [InlineData("ngrok")]
    [InlineData("python3")]
    public async Task AYesForAPortWithoutANameIsAskedAgainOnceANameIsSeen(string program)
    {
        using var server = new SeenServer();
        await server.Answer(Assert.Single((await server.Visit(Nameless)).Records), "intended", "my own");
        var root = await server.Visit(SsAsRoot(Udp(program, 45999)));
        Assert.Contains(
            $"That was for a program we could not see. It is {program} now, so we ask again.",
            Part(root, Yours)
        );
        Assert.Contains("Things that are yours to decide: 1.", root.Note);
        for (var i = 0; i < 3; i++)
        {
            var list = await Answers(server);
            Assert.Contains("asked again, changed since", list);
            Assert.DoesNotContain("not answered anything", list);
            var visit = await server.Visit(Nameless);
            Assert.Contains("Things that are yours to decide: 1.", visit.Note);
            Assert.DoesNotContain($"It is {program} now", visit.Note);
            var yours = Part(visit, Yours);
            Assert.Contains("because \"my own\"", yours);
            Assert.Contains(
                $"On 6 March 2030 we saw {program} there. This time we could not see which program it is. So we ask again.",
                yours
            );
        }

        // A new yes is for the program, whoever looks.
        await server.Answer(Assert.Single(Open(await server.Visit(Nameless), "45999")), "intended");
        foreach (var root2 in new[] { false, true, false })
        {
            var visit = await server.Visit(root2 ? SsAsRoot(Udp(program, 45999)) : Nameless);
            Assert.Equal(FindingRecord.Answered, Assert.Single(Open(visit, "45999")).StatusId);
            Assert.Contains("Things that are yours to decide: 0.", visit.Note);
        }

        Assert.Contains("holds", await Answers(server));
    }

    /// <summary>One account: its own program is seen, and the one of root that comes after it is not.</summary>
    [Fact]
    public async Task OneAccountGetsThereToo()
    {
        using var server = new SeenServer();
        await server.Answer(Assert.Single((await server.Visit(Nameless)).Records), "intended");
        var own = await server.Visit(Ss(Udp("cloudflared", 45999)));
        IsNotQuiet(own, 45999);
        IsNotQuiet(await server.Visit(Nameless), 45999);
    }

    /// <summary>The real one was there before, runs beside it, or came with it.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task AnotherProgramWithTheSameNameTakesNoAnswerAway(bool wasSeen, bool rootSeesOne)
    {
        using var server = new SeenServer();
        var both = SsAsRoot(Udp("cloudflared", 45999), Udp("cloudflared", 51947));
        var blind = Ss(Udp("", 45999), Udp("", 51947));
        if (wasSeen)
        {
            await server.Visit(SsAsRoot(Udp("cloudflared", 51947)));
        }

        await server.Answer(Assert.Single(Open(await server.Visit(blind), "45999")), "intended");
        var then = await server.Visit(rootSeesOne ? SsAsRoot(Udp("cloudflared", 45999)) : both);
        Assert.Contains("You answered port 45999 (udp) for every address on", Part(then, Yours));
        Assert.Contains("It is cloudflared now, so we ask again.", Part(then, Yours));
        foreach (var root in new[] { false, false, true, false })
        {
            var visit = await server.Visit(root ? both : blind);
            Assert.Contains("You answered port 45999 (udp) for every address on", Part(visit, Yours));
            Assert.Contains("asked again, changed since", await Answers(server));
        }
    }

    /// <summary>The finding that takes over has an answer that holds. Then nothing is asked, and it is said once.</summary>
    [Fact]
    public async Task AnAnswerThatAnotherOneCoversIsNamedWhenItGoes()
    {
        using var server = new SeenServer();
        await server.Answer(
            Assert.Single((await server.Visit(SsAsRoot(Udp("cloudflared", 51947), Udp("cloudflared", 51948)))).Records),
            "intended"
        );
        var blind = await server.Visit(Ss(Udp("", 51947), Udp("", 45999)));
        await server.Answer(Assert.Single(Open(blind, "45999")), "intended");
        var now = SsAsRoot(Udp("cloudflared", 51947), Udp("cloudflared", 45999));
        var visit = await server.Visit(now);
        Assert.Contains("Things that are yours to decide: 0.", visit.Note);
        Assert.Contains("You answered port 45999 (udp) for every address on", Part(visit, Told));
        Assert.Contains("It is cloudflared now, and your answer for that holds.", Part(visit, Told));
        Assert.DoesNotContain("You answered port 45999", (await server.Visit(now)).Note);
        Assert.Contains("Put away: 1.", await Answers(server));
    }

    /// <summary>How bad a port is depends on who holds it. Who does not see that says nothing new.</summary>
    [Fact]
    public async Task AYesForATunnelHoldsForWhoDoesNotSeeIt()
    {
        using var server = new SeenServer();
        await server.Answer(
            Assert.Single((await server.Visit(SsAsRoot(Udp("cloudflared", 45999)))).Records),
            "intended"
        );
        foreach (var root in new[] { false, false, true, false })
        {
            var visit = await server.Visit(root ? SsAsRoot(Udp("cloudflared", 45999)) : Nameless);
            Assert.Equal(FindingRecord.Answered, Assert.Single(visit.Records).StatusId);
            Assert.DoesNotContain("ask again", visit.Note);
        }
    }

    /// <summary>Without an answer each visit rates it by what it sees, and never lower than a question that waits.</summary>
    [Fact]
    public async Task APortWithoutAnAnswerIsAQuestionForWhoDoesNotSeeItsHolder()
    {
        using var server = new SeenServer();
        await server.Visit(SsAsRoot(Udp("cloudflared", 45999)));
        for (var i = 0; i < 3; i++)
        {
            var visit = await server.Visit(Nameless);
            Assert.Contains("On 5 March 2030 we saw cloudflared there.", Part(visit, Yours));
        }

        // The other way round: the number alone looks harmless, and root has seen that it is not.
        using var second = new SeenServer();
        await second.Visit(SsAsRoot(Udp("python3", 51820)));
        IsNotQuiet(await second.Visit(Ss(Udp("", 51820))), 51820);
        IsNotQuiet(await second.Visit(Ss(Udp("", 51820))), 51820);
    }

    /// <summary>On another address too, and for every port that is rated low.</summary>
    [Fact]
    public async Task ALowPortThatMovedIsAskedUntilItIsAnswered()
    {
        using var server = new SeenServer();
        await server.Answer(
            Assert.Single((await server.Visit(SsAsRoot(Udp("tailscaled", 41641)))).Records),
            "intended"
        );
        var moved = SsAsRoot(Udp("tailscaled", 41641, "203.0.113.9"));
        for (var i = 0; i < 2; i++)
        {
            Assert.Contains("It is at another address now, so we ask again.", Part(await server.Visit(moved), Yours));
        }

        await server.Answer(Assert.Single(Open(await server.Visit(moved), "41641")), "intended");
        Assert.Contains("Things that are yours to decide: 0.", (await server.Visit(moved)).Note);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnAnswerToWhatIsGoneIsNamedOnce(bool root)
    {
        using var server = new SeenServer();
        var both = Seen(root, [], Tcp("node", 3000), Tcp("nc", 9999));
        var visit = await server.Visit(both);
        await server.Answer(Assert.Single(Open(visit, "9999")), "intended", "a test");
        var one = Seen(root, [], Tcp("node", 3000));
        var gone = await server.Visit(one);
        Assert.Contains(
            "You answered it on 5 March 2030: intended, because \"a test\". If it comes back, we ask again.",
            Part(gone, Since)
        );
        Assert.Contains("You answered it on 5 March 2030: intended", Weekly(gone, visit));
        Assert.DoesNotContain("You answered it", (await server.Visit(one)).Note);
        var list = await Answers(server);
        Assert.DoesNotContain("not answered anything", list);
        Assert.Contains("Put away: 1.", list);
        // And it is a question again when it is back, with no word about a yes that is long over.
        IsNotQuiet(await server.Visit(both), 9999);
    }

    /// <summary>The program started again, and has another number. Who does not see it cannot tell that from its end.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public async Task ANormalUserInBetweenTakesNoAnswerAway(int count)
    {
        Listener[] Ports(string program, int from) => [.. Enumerable.Range(from, count).Select(p => Udp(program, p))];
        using var server = new SeenServer();
        await server.Answer(
            Assert.Single((await server.Visit(SsAsRoot(Ports("player", 39756)))).Records),
            "intended",
            "my own"
        );
        for (var i = 0; i < 2; i++)
        {
            var user = await server.Visit(Ss(Ports("", 52990)));
            Assert.Contains("player", Part(user, Told));
            Assert.Contains("We could not check this one again, so it may have changed.", Flat(Part(user, Told)));
            Assert.Contains(
                "player is not on port"
                    + (count == 1 ? " 39756 (udp)" : "s 39756, 39757 and 39758 (udp)")
                    + " any more, and this visit cannot see whether it has another one now.",
                Flat(Part(user, Told))
            );
            Assert.DoesNotContain("player", Part(user, Since));
            // What we cannot see is a question all the same.
            IsNotQuiet(user, 52990);
            Assert.Empty(server.PutAway());
            Assert.DoesNotContain("not answered anything", await Answers(server));
        }

        var root = await server.Visit(SsAsRoot(Ports("player", 52990)));
        Assert.Contains("Things that are yours to decide: 0.", root.Note);
        Assert.Contains("Your answer still holds.", Part(root, Told));
        Assert.Equal(FindingRecord.Answered, Assert.Single(Open(root, "52990")).StatusId);
    }

    /// <summary>The same account sees more on the server than in a container. And another program may have the old number.</summary>
    [Fact]
    public async Task ThatAnotherProgramHasItsNumberIsNotItsEnd()
    {
        using var server = new SeenServer();
        await server.Answer(Assert.Single((await server.Visit(SsAsRoot(Udp("player", 39756)))).Records), "intended");
        var user = await server.Visit(Ss(Udp("mine", 39756), Udp("", 52990)));
        Assert.Contains("player", Part(user, Told));
        Assert.Empty(server.PutAway());
        var root = await server.Visit(SsAsRoot(Udp("mine", 39756), Udp("player", 52990)));
        Assert.Equal(FindingRecord.Answered, Assert.Single(Open(root, "52990")).StatusId);
        Assert.NotEqual(FindingRecord.Answered, Assert.Single(Open(root, "39756")).StatusId);
    }

    /// <summary>Where every port has a name, or root looked, there is nothing left to doubt.</summary>
    [Fact]
    public async Task WhatWeCouldSeeIsGone()
    {
        foreach (
            var now in new[]
            {
                SsAsRoot(Udp("", 52990)),
                Ss(Udp("mine", 52990)),
                Ss(Udp("", 111)),
                Ss(Tcp("", 52990)),
                Ss(Udp("", 52990, "203.0.113.9")),
            }
        )
        {
            using var server = new SeenServer();
            await server.Answer(
                Assert.Single((await server.Visit(SsAsRoot(Udp("player", 39756)))).Records),
                "intended"
            );
            Assert.Contains("player", Part(await server.Visit(now), Since));
            Assert.Single(server.PutAway());
        }
    }

    /// <summary>What the kernel holds for a part that we cannot name goes by its number, for root too. The number is closed.</summary>
    [Fact]
    public async Task APortOfTheKernelThatIsClosedIsGone()
    {
        using var server = new SeenServer();
        await server.Answer(Assert.Single((await server.Visit(SsAsRoot(Udp("", 34025)))).Records), "intended");
        Assert.Contains("34025", Part(await server.Visit(Ss(Udp("", 40100))), Since));
        Assert.Single(server.PutAway());
    }

    /// <summary>It was another one when it was gone in between.</summary>
    [Fact]
    public async Task WhatATunnelTookOverIsOverWhenItWasGone()
    {
        using var server = new SeenServer();
        await server.Answer(Assert.Single((await server.Visit(Nameless)).Records), "intended");
        await server.Visit(SsAsRoot(Udp("cloudflared", 45999)));
        await server.Visit(SsAsRoot(Tcp("nc", 9999)));
        var visit = await server.Visit(SsAsRoot(Udp("cloudflared", 47000)));
        Assert.DoesNotContain("You answered", visit.Note);
    }

    [Fact]
    public async Task TheWeeklyNoteSaysItToo()
    {
        using var server = new SeenServer();
        await server.Visit(SsAsRoot(Udp("cloudflared", 51947)));
        var then = await server.Visit(Ss(Udp("", 45999), Udp("", 51947)));
        await server.Answer(Assert.Single(Open(then, "45999")), "intended");
        var root = await server.Visit(SsAsRoot(Udp("cloudflared", 45999), Udp("cloudflared", 51947)));
        var gone = root.Records.Where(r => r.StatusId == FindingRecord.Gone).ToArray();
        Assert.Contains("You answered port 45999 (udp)", Weekly(root, then));
        var user = await server.Visit(Ss(Udp("", 45999), Udp("", 51947)));
        var weekly = Weekly(user, then, gone);
        Assert.Contains("You answered port 45999 (udp)", weekly);
        Assert.DoesNotContain("It is cloudflared now", weekly);
        Assert.Contains("yours to decide: 1", weekly);
        // A week later it is still a question.
        Assert.Contains("yours to decide: 1", Weekly(await server.Visit(Ss(Udp("", 45999), Udp("", 51947))), user));
    }

    /// <summary>The same goes for every port, whoever picked its number.</summary>
    [Fact]
    public async Task NoVisitNamesAsOfNowWhatOnlyAnEarlierOneSaw()
    {
        using var server = new SeenServer();
        await server.Answer(Assert.Single((await server.Visit(Ss(Tcp("")))).Records), "intended");
        await server.Visit(SsAsRoot(Tcp("postgres")));
        var visit = await server.Visit(Ss(Tcp("")));
        Assert.Contains(
            "Then: a program we could not see. On 6 March 2030 we saw postgres there. This time we could not see which program it is.",
            Part(visit, Yours)
        );
        Assert.DoesNotContain("Now: postgres", visit.Note);
        await server.Answer(Assert.Single(visit.Records), "intended");
        Assert.Contains(
            "On 6 March 2030 we saw postgres there. This time we could not see which program it is. Your answer still holds.",
            Part(await server.Visit(Ss(Tcp(""))), Told)
        );
    }

    /// <summary>We did not see the program, and it has another number than at the answer. That the answer holds is said once.</summary>
    [Fact]
    public async Task ThatAnAnswerHoldsIsSaidOnce()
    {
        using var server = new SeenServer();
        await server.Answer(Assert.Single((await server.Visit(SsAsRoot(Udp("game", 39756)))).Records), "intended");
        await server.Visit(SsAsRoot(Udp("game", 40100)));
        var told = Part(await server.Visit(Ss(Udp("", 40100))), Told);
        Assert.Contains("This time we could not see which program it is.", told);
        Assert.Contains("When you answered, it was port 39756 (udp).", told);
        Assert.Equal(2, told.Split("Your answer still holds.").Length);
    }

    /// <summary>A record from before we kept the day.</summary>
    [Fact]
    public async Task WithoutADayThereIsNone()
    {
        using var server = new SeenServer();
        await server.Visit(SsAsRoot(Tcp("postgres")));
        await server.Visit(Ss(Tcp("")));
        foreach (var file in Directory.EnumerateFiles(Path.Combine(server.Data, "records"), "*.json"))
        {
            var text = await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(
                file,
                Regex.Replace(text, @",\s*""last_seen_on"": *""[^""]*""", ""),
                TestContext.Current.CancellationToken
            );
        }

        Assert.Contains("On an earlier visit we saw postgres there.", (await server.Visit(Ss(Tcp("")))).Note);
    }

    // ---- the list of answers, where it cannot be read ----

    [Theory]
    [InlineData("answers/past")]
    [InlineData("answers")]
    public async Task AFolderThatIsShutIsNotCalledEmpty(string folder)
    {
        Assert.SkipWhen(FileStat.OwnUser() == 0, "root may look into every folder");
        using var server = new SeenServer();
        await server.Answer(Assert.Single((await server.Visit(Nameless)).Records), "intended");
        await server.Visit(SsAsRoot(Udp("cloudflared", 45999)));
        var path = Path.Combine(server.Data, folder);
        var mode = File.GetUnixFileMode(path);
        File.SetUnixFileMode(path, UnixFileMode.None);
        try
        {
            var (code, said, errors) = await AnswerCommandTests.Cli(server.Data, server.At, ["answers"]);
            Assert.Equal((1, ""), (code, said));
            Assert.Contains("We could not read the answers in", errors);
        }
        finally
        {
            File.SetUnixFileMode(path, mode);
        }
    }

    /// <summary>An answer whose record we cannot read. The list would call it one without a record.</summary>
    [Fact]
    public async Task ARecordThatWeCannotReadIsNotCalledMissing()
    {
        Assert.SkipWhen(FileStat.OwnUser() == 0, "root may read every file");
        using var server = new SeenServer();
        var record = Assert.Single((await server.Visit(Nameless)).Records);
        await server.Answer(record, "intended");
        var path = Assert.Single(Directory.GetFiles(Path.Combine(server.Data, "records")));
        File.SetUnixFileMode(path, UnixFileMode.None);
        var (code, said, errors) = await AnswerCommandTests.Cli(server.Data, server.At, ["answers"]);
        Assert.Equal((1, ""), (code, said));
        Assert.Contains("We could not read the answers in", errors);
        Assert.Contains(path, errors);
    }

    // ---- our own record of the last visit ----

    /// <summary>What we cannot read is what we wrote. That says nothing about Docker, or about a cluster.</summary>
    [Fact]
    public async Task ThatWeCannotReadOurOwnRecordIsNoWordAboutTheServer()
    {
        Observation[] none =
        [
            .. Ss(Tcp("nc", 9999)),
            Build.Blind("docker", Sight.NotPresent, "there is no Docker here"),
            Build.Blind("kube", Sight.NotPresent, "there is no Kubernetes here"),
        ];
        using var server = new SeenServer();
        await server.Visit(none);
        await server.Visit(none);
        var last = Directory.EnumerateDirectories(Path.Combine(server.Data, "visits")).Max(StringComparer.Ordinal)!;
        await File.WriteAllTextAsync(
            Path.Combine(last, "observations.json"),
            "shut",
            TestContext.Current.CancellationToken
        );
        var visit = await server.Visit(none);
        Assert.DoesNotContain("last time we could not see", visit.Note, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Areas we could not", visit.Note);
        Assert.All(visit.Observations, o => Assert.NotEqual(Sight.Failed, o.Sight));
        const string line = "We could not read our own record of the last visit. So we cannot say what was here then.";
        Assert.Equal(2, visit.Note.Split(line).Length);
        Assert.DoesNotContain(line, (await server.Visit(none)).Note);
    }

    /// <summary>What we have a finding about is not gone because we cannot read what we saw.</summary>
    [Fact]
    public async Task WhatWeHaveAFindingAboutIsLookedAtTwice()
    {
        using var server = new SeenServer();
        await server.Visit([.. Ss(Tcp("nc", 9999)), .. Db()]);
        var last = Directory.EnumerateDirectories(Path.Combine(server.Data, "visits")).Max(StringComparer.Ordinal)!;
        File.Delete(Path.Combine(last, "observations.json"));
        Observation[] none =
        [
            .. Ss(Tcp("nc", 9999)),
            Build.Blind("docker", Sight.NotPresent, "there is no Docker here"),
        ];
        foreach (var isGone in new[] { false, true })
        {
            var its = Assert.Single((await server.Visit(none)).Records, r =>
                r.FindingInfo.Analytic.Uid == "R-REACH-03"
            );
            Assert.Equal(isGone, its.StatusId == FindingRecord.Gone);
        }
    }

    // ---- a title that leaves ports out ----

    [Fact]
    public async Task AQuotedNoteNamesThePortsInQuestion()
    {
        using var server = new SeenServer();
        var many = Enumerable.Range(34000, 40).Select(p => Udp("python3", p)).ToArray();
        await server.Visit(SsAsRoot(many));
        var visit = await server.Visit(SsAsRoot(Udp("other", 34021), Udp("other", 34035)));
        Assert.Contains(
            "An earlier note said of port 34021 (udp) and port 34035 (udp): \"python3 listens on ports 34000, 34001",
            Part(visit, Yours)
        );
        Assert.DoesNotContain("said of the same port", visit.Note);
    }
}
