using System.Formats.Tar;
using System.IO.Compression;
using System.Text.Json;
using Checkup.Answers;
using Checkup.Json;
using Checkup.Notes;
using Checkup.Probes;
using Checkup.Records;
using Checkup.Rules;
using Checkup.Tests.Support;

namespace Checkup.Tests;

/// <summary>What becomes of the answer for a port: when its program gets a name or loses it, and when it moves to another address.</summary>
public class MovedAnswerTests
{
    private const string Yours = "Yours to decide",
        Told = "What you told us",
        Since = "Since the last visit";

    private static Observation[] Ports(params (string Address, int Port, string Program)[] ports) =>
        [
            Build.Seen(
                "host.listeners",
                new Listeners([.. ports.Select(p => new Listener("tcp", p.Address, p.Port, "", p.Program, 0))], true)
                {
                    HasPublicIPv4 = true,
                }
            ),
        ];

    private static FindingRecord Open(Visit visit, int port = 8096) =>
        Assert.Single(visit.Records, r =>
            r.StatusId != FindingRecord.Gone && r.Unmapped.Ours.Evidence[0].Facts.GetValueOrDefault("port") == $"{port}"
        );

    // ---- a port without a name ----

    [Theory]
    [InlineData("", "intended", "so your yes is for the port and the address.")]
    [InlineData("", "wrong", "so your answer is for the port and the address.")]
    [InlineData("player", "intended", null)]
    public async Task TheAnswerSaysWhatItIsFor(string program, string value, string? said)
    {
        using var server = new SeenServer();
        var output = await server.Answer(Open(await server.Visit(Ports(("0.0.0.0", 8096, program)))), value);
        Assert.Equal(said is not null, output.Contains("We cannot see which program holds this port, "));
        Assert.Contains(said ?? "We do not ask again, unless another program listens there, or none.", output);
        if (said is not null)
        {
            Assert.Contains("We do not ask again, unless we see which program listens there.", output);
        }
    }

    [Fact]
    public async Task ADockerPortHasItsContainerSoNothingIsSaid()
    {
        using var server = new SeenServer();
        var visit = await server.Visit(
            Build.Docker(Build.Container("shop", published: [new("0.0.0.0", 8096, 80, "tcp")]))
        );
        Assert.DoesNotContain("We cannot see which program", await server.Answer(Open(visit), "intended"));
    }

    [Fact]
    public async Task ANameThatAppearsAsksAgainOnceAndShowsTheOldAnswer()
    {
        using var server = new SeenServer();
        await server.Answer(Open(await server.Visit(Ports(("0.0.0.0", 8096, "")))), "intended", "the music at home");
        Assert.Equal(FindingRecord.Answered, Open(await server.Visit(Ports(("0.0.0.0", 8096, "")))).StatusId);

        var named = await server.Visit(Ports(("0.0.0.0", 8096, "player")));
        var record = Open(named);
        Assert.Equal(
            (FindingRecord.StillThere, false, "facts_changed"),
            (record.StatusId, record.Unmapped.Ours.Answer!.Holds, record.Unmapped.Ours.Answer.ChangedHow)
        );
        Schema.AssertValid(record);
        var yours = CheckupTests.Section(named.Note, Yours);
        Assert.Contains("You answered this on 5 March 2030 for port 8096 (tcp).", yours);
        Assert.Contains("Your answer was: intended, because \"the music at home\".", yours);
        Assert.Contains("Then: a program we could not see. Now: player.", yours);

        await server.Answer(record, "intended");
        foreach (var program in new[] { "player", "", "player" })
        {
            Assert.Equal(FindingRecord.Answered, Open(await server.Visit(Ports(("0.0.0.0", 8096, program)))).StatusId);
        }

        Assert.Equal(FindingRecord.StillThere, Open(await server.Visit(Ports(("0.0.0.0", 8096, "miner")))).StatusId);
    }

    [Fact]
    public async Task ANameThatDisappearsKeepsTheAnswerAndTheLineSaysSo()
    {
        const string said =
            "On 6 March 2030 we saw player there. This time we could not see which program it is. Your answer still holds.";
        using var server = new SeenServer();
        await server.Answer(Open(await server.Visit(Ports(("0.0.0.0", 8096, "player")))), "intended");
        Assert.DoesNotContain(said, (await server.Visit(Ports(("0.0.0.0", 8096, "player")))).Note);
        var visit = await server.Visit(Ports(("0.0.0.0", 8096, "")));
        Assert.Equal(FindingRecord.Answered, Open(visit).StatusId);
        Assert.Contains(said, CheckupTests.Section(visit.Note, Told));

        // It never had a name when it was answered. Then nothing went away.
        using var other = new SeenServer();
        await other.Answer(Open(await other.Visit(Ports(("0.0.0.0", 8096, "")))), "intended");
        visit = await other.Visit(Ports(("0.0.0.0", 8096, "")));
        Assert.Equal(FindingRecord.Answered, Open(visit).StatusId);
        Assert.DoesNotContain(said, visit.Note);
    }

    /// <summary>Nothing got worse, and nobody had answered it. So a name that appears is no news for the week.</summary>
    [Fact]
    public async Task ANameThatAppearsIsNoNewsWithoutAnAnswer()
    {
        using var server = new SeenServer();
        var then = await server.Visit(Ports(("0.0.0.0", 8096, "")));
        var now = await server.Visit(Ports(("0.0.0.0", 8096, "player")));
        var weekly = WeeklyRenderer.Render(now, [], new WeeklyMark(then.At, then.Id), then: then.Records);
        Assert.DoesNotContain("Changed or worse", weekly);
    }

    // ---- another address ----

    [Fact]
    public async Task APortAtAnotherAddressShowsTheOldAnswer()
    {
        using var server = new SeenServer();
        var first = await server.Visit(Ports(("203.0.113.9", 8096, "player")));
        await server.Answer(Open(first), "intended", "the music at home");
        var second = await server.Visit(Ports(("203.0.113.10", 8096, "player")));
        const string said =
            "You answered port 8096 (tcp) for 203.0.113.9 on 5 March 2030: intended, because \"the music at home\". That was for player. It is at another address now, so we ask again.";
        Assert.Contains(said, CheckupTests.Section(second.Note, Yours));
        Assert.Equal(FindingRecord.New, Open(second).StatusId);
        Assert.Equal("the music at home", Assert.Single(server.PutAway()).Why); // no answer is lost

        // As long as it is asked, and not once it is answered.
        Assert.Contains(said, (await server.Visit(Ports(("203.0.113.10", 8096, "player")))).Note);
        await server.Answer(Open(second), "intended");
        Assert.DoesNotContain(
            "It is at another address now",
            (await server.Visit(Ports(("203.0.113.10", 8096, "player")))).Note
        );

        // Asked again for another reason: then the newer answer is the one that is shown.
        var other = CheckupTests.Section((await server.Visit(Ports(("203.0.113.10", 8096, "miner")))).Note, Yours);
        Assert.Contains("Then: player. Now: miner.", other);
        Assert.DoesNotContain("It is at another address now", other);
    }

    [Fact]
    public async Task AnAnswerForAnotherPortOrOneTakenBackIsNotShown()
    {
        using var server = new SeenServer();
        var first = await server.Visit(Ports(("203.0.113.9", 8096, "player"), ("203.0.113.9", 8097, "other")));
        await server.Answer(Open(first, 8097), "intended");
        await server.Answer(Open(first), "intended");
        await AnswerCommandTests.Cli(
            server.Data,
            server.At.AddHours(7),
            "answer",
            Open(first).FindingInfo.Uid,
            "clear"
        );
        var second = await server.Visit(Ports(("203.0.113.10", 8096, "player")));
        Assert.DoesNotContain("You answered port", second.Note);
    }

    /// <summary>What we rate low is a question all the same when it had an answer at another address.</summary>
    [Fact]
    public async Task ALowOneThatMovedIsAsked()
    {
        static Observation[] Vpn(string address) =>
            [
                Build.Seen(
                    "host.listeners",
                    new Listeners([new("udp", address, 51820, "", "", 0)], true) { HasPublicIPv4 = true }
                ),
            ];
        using var server = new SeenServer();
        await server.Answer(Open(await server.Visit(Vpn("203.0.113.9")), 51820), "intended");
        var note = (await server.Visit(Vpn("203.0.113.10"))).Note;
        Assert.Contains("You answered port 51820 (udp) for 203.0.113.9 on", CheckupTests.Section(note, Yours));
        Assert.DoesNotContain("You answered", CheckupTests.Section(note, Since)); // once
    }

    // ---- rows that raise no question ----

    private static async Task<string> SinceOf(Observation[] then, Observation[] now)
    {
        using var server = new SeenServer();
        await server.Visit(then);
        return CheckupTests.Section((await server.Visit(now)).Note, Since);
    }

    [Fact]
    public async Task ARowThatIsNewOrHasAnotherProgramIsSaid()
    {
        var since = await SinceOf(
            Ports(("0.0.0.0", 443, "nginx"), ("127.0.0.1", 5432, "postgres"), ("0.0.0.0", 22, "sshd")),
            Ports(
                ("0.0.0.0", 443, "caddy"),
                ("127.0.0.1", 5432, "postgres"),
                ("0.0.0.0", 22, "sshd"),
                ("10.0.0.5", 8443, "panel"),
                ("127.0.0.1", 6000, ""),
                ("0.0.0.0", 9100, "exporter")
            )
        );
        Assert.EndsWith(
            """
            Ports and sites that raise no question, and are new or have another program behind them:

            - Another program: port 443 (tcp) on every IPv4 address. Then: nginx. Now: caddy.
            - New: port 8443 (tcp) on the private address 10.0.0.5: panel. It can be reached from the private network.
            - New: port 6000 (tcp) on 127.0.0.1: a program we could not see. It can be reached from this server only, as far as we saw.
            """.ReplaceLineEndings("\n"),
            since.TrimEnd()
        );
    }

    [Fact]
    public async Task WhatStaysOrGetsANameIsNotSaid()
    {
        var since = await SinceOf(
            Ports(("0.0.0.0", 443, ""), ("127.0.0.1", 5432, "postgres")),
            Ports(("0.0.0.0", 443, "nginx"), ("127.0.0.1", 5432, ""))
        );
        Assert.DoesNotContain("Ports and sites", since);
    }

    /// <summary>What we could not see last time may have been there. So it is not called new.</summary>
    [Fact]
    public async Task WhatNobodyCouldSeeLastTimeIsNotNew()
    {
        Observation[] blind = [Build.Blind("host.listeners", Sight.ToolMissing, "ss is not installed")];
        Assert.DoesNotContain("Ports and sites", await SinceOf(blind, Ports(("0.0.0.0", 443, "nginx"))));
    }

    [Fact]
    public async Task AMapNobodyCanReadIsSaid()
    {
        using var server = new SeenServer();
        await server.Visit(Ports(("0.0.0.0", 443, "nginx")));
        File.WriteAllText(
            Directory.EnumerateFiles(server.Data, "reach.json", SearchOption.AllDirectories).Single(),
            "{"
        );
        Assert.Contains(
            "We could not read the list of ports and sites of the last visit",
            (await server.Visit(Ports(("0.0.0.0", 443, "nginx")))).Note
        );
    }

    // ---- what is gone ----

    [Fact]
    public async Task WhatIsGoneIsWhatTheLastNoteSaid()
    {
        using var server = new SeenServer();
        await server.Visit(Ports(("0.0.0.0", 8096, "player")));
        Assert.Contains(
            "Gone. This is what the last note said about it:\n\n- player listens on port 8096",
            (await server.Visit(Ports(("0.0.0.0", 22, "sshd")))).Note
        );
    }

    // ---- a folder that the version before this one wrote ----

    private static string Written => Fixture.PathOf("data/before-order.tar.gz");

    private const string Full = "full",
        OpenHoles = "open-holes",
        Kinds = "kinds";

    /// <summary>
    /// Every case of every rule, each on a server of its own, or they would take each other's place. The full server is there
    /// three times, so that each of its findings has each of the answers once.
    /// </summary>
    private static IEnumerable<(string Name, Observation[] Seen)> Everything =>
        [
            .. RuleTests.All.Select((c, i) => ($"{i:000}", c.Seen)),
            .. Enumerable.Range(0, 3).Select(i => ($"{Full}{i}", FullServer.Seen(player: ""))),
            (OpenHoles, HolesBehindASite),
        ];

    private static Observation[] HolesBehindASite =>
        [
            .. Build.Listeners(("tcp", "0.0.0.0", 443), ("tcp", "127.0.0.1", 9999)),
            .. Build.Docker(Build.Container("shop", published: [new("127.0.0.1", 9999, 80, "tcp")])),
            .. Build.Holes(Build.HolesIn("shop", criticalFix: 1)),
            Build.Seen(
                "web",
                new WebState(
                    "www-data",
                    [new Site(["shop.example.org"], ["443 ssl"], ["127.0.0.1:9999"], true, "/etc/nginx/x")],
                    [],
                    []
                )
            ),
        ];

    private static readonly string[] Answers = ["intended", "wrong", ""];

    /// <summary>
    /// What can become of an answer: it holds, was taken back, was replaced, does not hold any more, or was put away
    /// because its finding is gone. And one is for a finding that nobody could look at last time.
    /// </summary>
    private static async Task WriteKinds(SeenServer server)
    {
        Observation[] docker = Build.Docker(Build.Container("shop", published: [new("0.0.0.0", 2525, 25, "tcp")]));
        var first = await server.Visit(
            Ports([.. Enumerable.Range(8096, 5).Select(p => ("0.0.0.0", p, "player"))]),
            docker
        );
        foreach (var port in new[] { 2525, 8096, 8097, 8098, 8099, 8100 })
        {
            await server.Answer(Open(first, port), "intended", "I said so");
        }

        await server.Answer(Open(first, 8098), "wrong");
        await AnswerCommandTests.Cli(
            server.Data,
            server.At.AddHours(7),
            "answer",
            Open(first, 8097).FindingInfo.Uid,
            "clear"
        );
        // 8099 has another program now, and 8100 is gone.
        await server.Visit(
            Ports(
                ("0.0.0.0", 8096, "player"),
                ("0.0.0.0", 8097, "player"),
                ("0.0.0.0", 8098, "player"),
                ("0.0.0.0", 8099, "other")
            ),
            [Build.Blind("docker", Sight.NotAllowed, "we may not ask it")]
        );
    }

    /// <summary>
    /// WRITE_DATA=file writes the archive. That was done once, with the program as it was before findings had a reach.
    /// </summary>
    private static async Task Write(string to)
    {
        var folder = Directory.CreateDirectory(TempTree.NewData(), OwnFiles.Folder).FullName;
        foreach (var (i, (name, seen)) in Everything.Index())
        {
            using var server = new SeenServer(Path.Combine(folder, name));
            var visit = await server.Visit(seen);
            foreach (var (n, r) in visit.Records.OrderBy(r => r.FindingInfo.Uid, StringComparer.Ordinal).Index())
            {
                var value =
                    name == OpenHoles ? "intended"
                    : name.StartsWith(Full, StringComparison.Ordinal) ? Answers[(i + n) % 3]
                    : Answers[(i + n) % 2];
                if (value.Length > 0)
                {
                    await server.Answer(r, value, value == "wrong" ? null : "I said so");
                }
            }

            await server.Visit(seen);
        }

        using (var kinds = new SeenServer(Path.Combine(folder, Kinds)))
        {
            await WriteKinds(kinds);
        }

        await using var file = File.Create(to);
        await using var gzip = new GZipStream(file, CompressionLevel.SmallestSize);
        await TarFile.CreateFromDirectoryAsync(folder, gzip, false);
        Directory.Delete(folder, true);
    }

    private static async Task<string> Unpacked()
    {
        var folder = Directory.CreateDirectory(TempTree.NewData(), OwnFiles.Folder).FullName;
        await using var gzip = new GZipStream(File.OpenRead(Written), CompressionMode.Decompress);
        await TarFile.ExtractToDirectoryAsync(gzip, folder, false);
        return folder;
    }

    /// <summary>What the last visit in that folder saw. So a case that is added to the rules later changes nothing here.</summary>
    private static Observation[] SeenLast(string folder) =>
        [
            .. JsonSerializer.Deserialize(
                File.ReadAllText(
                    Directory
                        .EnumerateFiles(folder, "observations.json", SearchOption.AllDirectories)
                        .Max(StringComparer.Ordinal)!
                ),
                CheckupJson.Default.IReadOnlyListObservation
            )!,
        ];

    [Fact]
    public async Task NoAnswerOfAnOlderVersionIsLost()
    {
        if (Environment.GetEnvironmentVariable("WRITE_DATA") is { Length: > 0 } to)
        {
            await Write(to);
            return;
        }

        static bool IsThere(FindingRecord r) => r.StatusId != FindingRecord.Gone;
        var (held, putAway, asked, rules) = (0, 0, new List<string>(), new HashSet<string>());
        var root = await Unpacked();
        foreach (var folder in Directory.EnumerateDirectories(root))
        {
            var before = new RecordStore(folder);
            var (records, replies) = (before.Load(), before.LoadReplies());
            var seen = SeenLast(folder);
            using var server = new SeenServer(folder) { At = FixedClock.Now.AddDays(2) };
            var past = server.PutAway();
            var visit = await server.Visit(seen);
            Assert.Equal(past, server.PutAway(), (a, b) =>
                (a.Uid, a.Value, a.Why, a.At) == (b.Uid, b.Value, b.Why, b.At)
            );
            putAway += past.Count;
            rules.UnionWith(replies.Values.Select(r => r.RuleId));
            Assert.Equal((0, 0, 0), (visit.DamagedRecords, visit.OtherVersions, visit.DamagedReplies));
            Assert.Equal(
                records.Values.Where(IsThere).Select(r => r.FindingInfo.Uid).Order(),
                visit.Records.Where(IsThere).Select(r => r.FindingInfo.Uid).Order()
            );
            foreach (var (uid, reply) in replies)
            {
                var now = visit.Records.Single(r => r.FindingInfo.Uid == uid);
                var answer = now.Unmapped.Ours.Answer!;
                Assert.Equal((reply.Value, reply.Why, reply.At), (answer.Value, answer.Why, answer.At));
                if (answer.Holds)
                {
                    held++;
                    continue;
                }

                asked.Add($"{Path.GetFileName(folder)} {reply.RuleId} {answer.ChangedHow}");
                Assert.True(
                    visit.Note.Contains(
                        reply.Why is null
                            ? "Your answer was: wrong."
                            : "Your answer was: intended, because \"I said so\"."
                    ),
                    $"{asked[^1]} {now.FindingInfo.Title}\n{visit.Note}"
                );
                await server.Answer(now, "intended");
                Assert.DoesNotContain("Your answer was:", (await server.Visit(seen)).Note); // once
            }

            Assert.Equal(replies.Keys.Order(), new RecordStore(folder).LoadReplies().Keys.Order());
        }

        Directory.Delete(root, true);
        Assert.InRange(held, 80, int.MaxValue);
        Assert.Equal(3, putAway); // taken back, replaced, and gone
        Assert.Equal(RuleTable.All.Select(r => r.Id).Order(), rules.Order());
        // One was asked again before too. The others this version rates higher: a site leads to its container, and a port of
        // Tailscale belongs to another program.
        Assert.Equal(
            [
                $"{Full}1 R-REACH-02 severity_rose",
                $"{Full}2 R-REACH-02 severity_rose",
                $"{Kinds} R-REACH-02 facts_changed",
                $"{OpenHoles} R-HOLE-01 severity_rose",
            ],
            asked.Order(StringComparer.Ordinal)
        );
    }

    /// <summary>The port was answered while nobody could see its program, and by the version before this one.</summary>
    [Fact]
    public async Task ANameThatAppearsAsksAgainForAnAnswerOfAnOlderVersion()
    {
        var root = await Unpacked();
        var asked = 0;
        foreach (var folder in Directory.EnumerateDirectories(root, Full + "*"))
        {
            using var server = new SeenServer(folder) { At = FixedClock.Now.AddDays(2) };
            var answered = new RecordStore(folder).LoadReplies();
            var visit = await server.Visit(FullServer.Seen());
            var record = Open(visit);
            if (!answered.TryGetValue(record.FindingInfo.Uid, out var reply))
            {
                Assert.Null(record.Unmapped.Ours.Answer);
                continue;
            }

            asked++;
            Assert.Equal((false, reply.Value), (record.Unmapped.Ours.Answer!.Holds, record.Unmapped.Ours.Answer.Value));
            var yours = CheckupTests.Section(visit.Note, Yours);
            Assert.Contains("You answered this on 5 March 2030 for port 8096 (tcp).", yours);
            Assert.Contains($"Your answer was: {(reply.Value == ReplyValue.Intended ? "intended" : "wrong")}", yours);
            Assert.Contains("Then: a program we could not see. Now: player.", yours);
        }

        Directory.Delete(root, true);
        Assert.Equal(2, asked);
    }
}
