using System.Text.RegularExpressions;
using Checkup.Notes;
using Checkup.Probes;
using Checkup.Reach;
using Checkup.Records;
using Checkup.Rules;
using Checkup.Run;
using Checkup.Tests.Support;
using static Checkup.Tests.ComesAndGoesTests;

namespace Checkup.Tests;

/// <summary>What a port is called may change from one visit to the next, while the port stays open. Then it is not gone.</summary>
public class SamePortTests
{
    private const string Reach = "What can reach what";
    internal const string Blind = "What we could not see",
        All = "Everything we saw";
    private static readonly PortRange Range = new(32768, 60999);

    internal static Listener Tcp(string program, int port = 5432, string address = "0.0.0.0") =>
        new("tcp", address, port, "", program, 0);

    internal static Listener Udp(string program, int port, string address = "0.0.0.0") =>
        new("udp", address, port, "", program, 0);

    internal static Observation[] Ss(params Listener[] items) => Seen(false, [], items);

    internal static Observation[] SsAsRoot(params Listener[] items) => Seen(true, [], items);

    internal static Observation[] Seen(bool root, Device[]? devices, params Listener[] items) =>
        [
            Build.Seen(
                "host.listeners",
                new Listeners(items, root || items.All(i => i.Process != ""))
                {
                    HasPublicIPv4 = true,
                    HandedOut = Range,
                    SeesEveryProgram = root,
                    Devices = devices!,
                }
            ),
        ];

    internal static Observation[] Db(
        string name = "shop-db",
        string image = "postgres:16",
        string address = "0.0.0.0",
        int port = 5432
    ) => Build.Docker(Build.Container(name, published: [new(address, port, 5432, "tcp")]) with { Image = image });

    private static Observation[] HostPort(string app, params int[] ports) =>
        Build.Kube(
            Build.Workload(Build.Healthy with { HostPorts = [.. ports.Select(p => new HostPort("", p, "tcp"))] }) with
            {
                Name = app,
            }
        );

    internal static List<FindingRecord> Open(Visit v, string port) =>
        [
            .. v.Records.Where(r =>
                r.StatusId != FindingRecord.Gone && Regex.IsMatch(r.FindingInfo.Title, $@"\bports? [^.]*\b{port}\b")
            ),
        ];

    private static string Said(FindingRecord old) =>
        $"An earlier note said of the same port: \"{old.FindingInfo.Title}\".";

    private static FindingRecord Again(Visit v, FindingRecord r) =>
        Assert.Single(v.Records, x => x.FindingInfo.Uid == r.FindingInfo.Uid);

    /// <summary>That Docker can be read, or cannot, is a finding of its own, and comes and goes.</summary>
    internal static string Counts(Visit v, int fresh, int gone)
    {
        int Blind(int status) =>
            v.Records.Count(r => r.FindingInfo.Analytic.Uid == "R-BLIND-01" && r.StatusId == status);
        return $"new: {fresh + Blind(FindingRecord.New)}, gone: {gone + Blind(FindingRecord.Gone)}, ";
    }

    /// <param name="between">What was gone already on a visit between the two.</param>
    internal static string Weekly(Visit now, Visit then, params FindingRecord[] between) =>
        WeeklyRenderer.Render(now, [.. now.Records, .. between], new WeeklyMark(then.At, then.Id), then: then.Records);

    // ---- 1. a port that is still open is never gone ----

    public static TheoryData<string> Pairs =>
        [
            "docker is read now",
            "docker is read now, ss is not",
            "another program than docker's",
            "the container has another name",
            "a program after a container",
            "a container after a program",
            "one address of all",
            "all addresses after one",
            "an app of the cluster after a program",
            "a program after an app of the cluster",
            "another app of the cluster",
        ];

    private static (Observation[] Then, Observation[] Now) Pair(string name) =>
        name switch
        {
            "docker is read now" => ([.. Ss(Tcp("")), .. NoDocker], [.. Ss(Tcp("")), .. Db()]),
            "docker is read now, ss is not" => ([.. Ss(Tcp("")), .. NoDocker], [.. NoSs, .. Db()]),
            "another program than docker's" => ([.. Ss(Tcp("")), .. Db()], [.. Ss(Tcp("mysqld")), .. NoDocker]),
            "the container has another name" => ([.. Ss(Tcp("")), .. Db()], [.. Ss(Tcp("")), .. Db("shop-db-2")]),
            "a program after a container" => ([.. Ss(Tcp("")), .. Db()], [.. Ss(Tcp("postgres")), .. Build.Docker()]),
            "a container after a program" => ([.. Ss(Tcp("postgres")), .. Build.Docker()], [.. Ss(Tcp("")), .. Db()]),
            "one address of all" => (Ss(Tcp("postgres")), Ss(Tcp("postgres", address: "203.0.113.9"))),
            "all addresses after one" => (Ss(Tcp("postgres", address: "203.0.113.9")), Ss(Tcp("postgres"))),
            "an app of the cluster after a program" => (
                [.. Ss(Tcp("postgres")), .. HostPort("db")],
                [.. Ss(), .. HostPort("db", 5432)]
            ),
            "a program after an app of the cluster" => (
                [.. Ss(), .. HostPort("db", 5432)],
                [.. Ss(Tcp("postgres")), .. HostPort("db")]
            ),
            _ => ([.. Ss(), .. HostPort("db", 5432)], [.. Ss(), .. HostPort("db-2", 5432)]),
        };

    [Theory, MemberData(nameof(Pairs))]
    public async Task APortThatIsStillOpenIsNotGone(string pair)
    {
        var (then, now) = Pair(pair);
        using var server = new SeenServer();
        var first = await server.Visit(then);
        var old = Assert.Single(Open(first, "5432"));
        await server.Answer(old, "intended", "I know it");
        var visit = await server.Visit(now);
        var its = Assert.Single(Open(visit, "5432"));
        Assert.NotEqual(old.FindingInfo.Uid, its.FindingInfo.Uid);
        Assert.NotEqual(FindingRecord.Answered, its.StatusId);

        var since = Part(visit, Since);
        Assert.Contains(Counts(visit, 1, 0), since);
        Assert.DoesNotContain("- " + old.FindingInfo.Title, since);
        Assert.Equal(1, Regex.Count(visit.Note, Regex.Escape(Said(old))));
        var closed = Again(visit, old);
        Assert.Equal(
            (FindingRecord.Gone, its.FindingInfo.Uid),
            (closed.StatusId, Assert.Single(closed.Unmapped.Ours.Became!))
        );

        var weekly = Weekly(visit, first);
        Assert.DoesNotContain("- " + old.FindingInfo.Title, weekly);
        Assert.Contains(
            $"Gone: {visit.Records.Count(r => r.FindingInfo.Analytic.Uid == "R-BLIND-01" && r.StatusId == FindingRecord.Gone)}.",
            weekly
        );
        Assert.Contains(Said(old), weekly);
        // It says it once. The visit after that has nothing to tell.
        var next = await server.Visit(now);
        Assert.DoesNotContain("An earlier note", next.Note);
        Assert.Contains(Counts(next, 0, 0), Part(next, Since));
    }

    /// <summary>He is asked once, and his old answer stands there until then.</summary>
    [Theory, MemberData(nameof(Pairs))]
    public async Task TheAnswerOfBeforeIsShownAndAskedOnce(string pair)
    {
        var (then, now) = Pair(pair);
        using var server = new SeenServer();
        await server.Answer(Assert.Single(Open(await server.Visit(then), "5432")), "intended", "I know it");
        foreach (var _ in new[] { 1, 2 })
        {
            Assert.Contains("\"I know it\"", Part(await server.Visit(now), Yours));
        }

        await server.Answer(Assert.Single(Open(await server.Visit(now), "5432")), "intended");
        var after = await server.Visit(now);
        Assert.Equal(FindingRecord.Answered, Assert.Single(Open(after, "5432")).StatusId);
        Assert.DoesNotContain("I know it", after.Note);
    }

    /// <summary>As with the name of a program: a visit that sees less asks nothing, and the last thing we knew counts.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("docker-proxy")]
    public async Task ThatDockerCannotBeReadThisTimeIsNoOtherPort(string program)
    {
        using var server = new SeenServer();
        var old = Its(await server.Visit(Ss(Tcp(program)), Db()), "R-REACH-03");
        await server.Answer(old, "intended");
        foreach (var docker in new[] { NoDocker, Db(), NoDocker })
        {
            var visit = await server.Visit(Ss(Tcp(program)), docker);
            var its = Assert.Single(Open(visit, "5432"));
            Assert.Equal((old.FindingInfo.Uid, FindingRecord.Answered), (its.FindingInfo.Uid, its.StatusId));
            Assert.Contains(Counts(visit, 0, 0), Part(visit, Since));
        }
    }

    /// <summary>Docker tells us that no container has it any more. So what listens there is another finding.</summary>
    [Fact]
    public async Task APortThatDockerGaveUpIsAnotherFinding()
    {
        using var server = new SeenServer();
        var old = Its(await server.Visit(Ss(Tcp("")), Db()), "R-REACH-03");
        await server.Answer(old, "intended", "I know it");
        var visit = await server.Visit(Ss(Tcp("")), Build.Docker());
        Assert.Equal("R-REACH-01", Assert.Single(Open(visit, "5432")).FindingInfo.Analytic.Uid);
        Assert.NotNull(Again(visit, old).Unmapped.Ours.Became);
        Assert.Contains("\"I know it\"", Part(visit, Yours));
    }

    /// <summary>Root sees that no program holds it. So it is not the one that Docker starts for a container.</summary>
    [Fact]
    public async Task WhatTheKernelHoldsIsNotDockers()
    {
        using var server = new SeenServer();
        await server.Visit(SsAsRoot(Tcp("docker-proxy")), Db());
        var visit = await server.Visit(SsAsRoot(Tcp("")), NoDocker);
        Assert.StartsWith(
            "We found no program that holds port 5432",
            Assert.Single(Open(visit, "5432")).FindingInfo.Title
        );
    }

    /// <summary>Two findings about one port, and nobody could look. Neither says that the other is open.</summary>
    [Fact]
    public async Task WhatNobodyCouldLookAtTakesNoPlace()
    {
        using var server = new SeenServer();
        var first = await server.Visit(Ss(Tcp("postgres")), HostPort("db", 5432));
        Assert.Equal(2, Open(first, "5432").Count);
        var visit = await server.Visit(NoSs, [Build.Blind("kube", Sight.NotAllowed, "we may not ask it")]);
        Assert.Equal(2, Open(visit, "5432").Count);
        Assert.All(Open(first, "5432"), r => Assert.Null(Again(visit, r).Unmapped.Ours.Became));
    }

    /// <summary>A host port is opened by the firewall's rules, beside whatever listens. So a program there closes nothing.</summary>
    [Fact]
    public async Task AProgramOnTheHostPortOfAnAppNobodyCouldAskAboutTakesNoPlace()
    {
        using var server = new SeenServer();
        var old = Its(await server.Visit(Ss(), HostPort("db", 5432)), "R-REACH-04");
        var visit = await server.Visit(
            Ss(Tcp("postgres")),
            [Build.Blind("kube", Sight.NotAllowed, "we may not ask it")]
        );
        var its = Again(visit, old);
        Assert.NotEqual(FindingRecord.Gone, its.StatusId);
        Assert.Null(its.Unmapped.Ours.Became);
        Assert.Equal(2, Open(visit, "5432").Count);
    }

    /// <summary>Docker has one of its two ports now. Of the other one nobody knows, so nothing is gone.</summary>
    [Fact]
    public async Task APortThatNobodyCouldLookAtIsNotClosed()
    {
        using var server = new SeenServer();
        var old = Assert.Single(
            (await server.Visit(SsAsRoot(Udp("player", 40001), Udp("player", 50001)), Build.Docker())).Records
        );
        var visit = await server.Visit(
            NoSs,
            Build.Docker(Build.Container("game", published: [new("0.0.0.0", 40001, 40001, "udp")]))
        );
        var its = Again(visit, old);
        Assert.NotEqual(FindingRecord.Gone, its.StatusId);
        Assert.Null(its.Unmapped.Ours.ClosedPorts);
        Assert.Contains("gone: 0, ", Part(visit, Since));
    }

    /// <summary>A version before this one kept both. The one that names the container stays.</summary>
    [Fact]
    public async Task TwoFindingsOfAnOlderVersionBecomeOne()
    {
        using var other = new SeenServer();
        var twin = Its(await other.Visit(Ss(Tcp(""))), "R-REACH-01");
        using var server = new SeenServer();
        await server.Visit(Ss(Tcp("")), Db());
        var file = $"records/{twin.FindingInfo.Uid}.json";
        File.Copy(Path.Combine(other.Data, file), Path.Combine(server.Data, file));
        await server.Answer(twin, "intended", "the twin");
        var visit = await server.Visit(Ss(Tcp("")), NoDocker);
        var its = Assert.Single(Open(visit, "5432"));
        Assert.Equal("R-REACH-03", its.FindingInfo.Analytic.Uid);
        Assert.Equal([its.FindingInfo.Uid], Again(visit, twin).Unmapped.Ours.Became);
        Assert.Contains("\"the twin\"", Part(visit, Yours));
        Assert.Contains("\"the twin\"", Part(await server.Visit(Ss(Tcp("")), Db()), Yours));
    }

    /// <summary>The note says the same words of both, so there is nothing to tell and nothing to ask.</summary>
    [Fact]
    public async Task TheOtherWayToWriteEveryAddressIsNoNews()
    {
        using var server = new SeenServer();
        await server.Answer(Assert.Single((await server.Visit(SsAsRoot(Tcp("postgres")))).Records), "intended");
        (string Program, string Address)[] seen =
        [
            ("postgres", "::ffff:0.0.0.0"),
            ("postgres", "::ffff:0.0.0.0"),
            ("postgres", "0.0.0.0"),
            // Without the name, too: the last thing we knew counts.
            ("", "0.0.0.0"),
            ("", "::ffff:0.0.0.0"),
        ];
        foreach (var (program, address) in seen)
        {
            var visit = await server.Visit(Seen(program != "", [], Tcp(program, address: address)));
            Assert.Equal(FindingRecord.Answered, Assert.Single(visit.Records).StatusId);
            Assert.Contains(Counts(visit, 0, 0), Part(visit, Since));
        }
    }

    [Fact]
    public async Task WhatIsClosedIsGone()
    {
        (Observation[] Then, Observation[] Now)[] closed =
        [
            (Ss(Tcp("postgres")), Ss()),
            ([.. Ss(Tcp("")), .. Db()], [.. Ss(), .. Build.Docker()]),
            (Ss(Tcp("postgres")), Ss(Tcp("postgres", address: "127.0.0.1"))),
            (Ss(Tcp("postgres")), Ss(Tcp("postgres", address: "10.0.0.9"))),
            (Ss(Tcp("postgres")), Ss(Udp("postgres", 5432))),
            (Ss(Tcp("postgres")), Ss(Tcp("postgres", 3306))),
            // The port at the old address is closed. The answer of before is shown all the same.
            (Ss(Tcp("postgres", address: "203.0.113.9")), Ss(Tcp("postgres", address: "203.0.113.10"))),
            ([.. Ss(), .. HostPort("db", 5432, 6379)], [.. Ss(), .. HostPort("db")]),
        ];
        foreach (var (then, now) in closed)
        {
            using var server = new SeenServer();
            var first = await server.Visit(then);
            var visit = await server.Visit(now);
            Assert.Contains("gone: 1", Part(visit, Since));
            Assert.DoesNotContain("An earlier note", visit.Note);
            Assert.Null(Again(visit, Open(first, "5432")[0]).Unmapped.Ours.Became);
            Assert.Contains("## Gone", Weekly(visit, first));
        }
    }

    /// <summary>The finding of an app has all its ports. One of them is open still, and only the other one is gone.</summary>
    [Fact]
    public async Task OfSeveralPortsOnlyTheClosedOneIsGone()
    {
        using var server = new SeenServer();
        var first = await server.Visit(Ss(), HostPort("db", 5432, 6379));
        var old = Its(first, "R-REACH-04");
        await server.Answer(old, "intended", "I know it");
        var visit = await server.Visit(Ss(Tcp("postgres")), HostPort("db"));
        var its = Assert.Single(Open(visit, "5432"));
        Assert.Contains(Said(old), Part(visit, Yours));
        Assert.Contains("\"I know it\"", Part(visit, Yours));
        var since = Part(visit, Since);
        Assert.Contains("new: 1, gone: 1, ", since);
        var line = $"- Port 6379 (tcp). An earlier note said of it: \"{old.FindingInfo.Title}\".";
        Assert.Contains(line, since);
        Assert.DoesNotContain("- " + old.FindingInfo.Title, since);
        var weekly = Weekly(visit, first);
        Assert.Contains(line, weekly);
        Assert.Contains(Said(old), weekly);
        var ours = Again(visit, old).Unmapped.Ours;
        Assert.Equal([its.FindingInfo.Uid], ours.Became);
        Assert.Equal(["6379 (tcp)"], ours.ClosedPorts);
    }

    /// <summary>Two others have its two ports now, and each says so.</summary>
    [Fact]
    public async Task TwoFindingsCanTakeThePlaceOfOne()
    {
        using var server = new SeenServer();
        var old = Its(await server.Visit(Ss(), HostPort("db", 5432, 6379)), "R-REACH-04");
        await server.Answer(old, "intended", "I know it");
        var visit = await server.Visit(Ss(Tcp("postgres"), Tcp("redis", 6379)), HostPort("db"));
        Assert.Contains(Counts(visit, 2, 0), Part(visit, Since));
        var yours = Part(visit, Yours);
        foreach (var port in new[] { 5432, 6379 })
        {
            Assert.Contains($"An earlier note said of port {port} (tcp): \"{old.FindingInfo.Title}\".", yours);
        }

        Assert.Equal(2, visit.Moved.Count);
        Assert.Null(Again(visit, old).Unmapped.Ours.ClosedPorts);
    }

    /// <summary>One question can stand for several ports. Then each of the old names says whose it was.</summary>
    [Fact]
    public async Task UnderSeveralPortsTheOldNameSaysWhichOneItWas()
    {
        using var server = new SeenServer();
        var first = await server.Visit(Ss(Tcp("a", 5432), Tcp("b", 6379)));
        var visit = await server.Visit(Ss(Tcp("a", 5432, "203.0.113.9"), Tcp("b", 6379, "203.0.113.9")));
        var yours = Part(visit, Yours);
        foreach (var port in new[] { "5432", "6379" })
        {
            Assert.Contains(
                $"An earlier note said of port {port} (tcp): \"{Open(first, port)[0].FindingInfo.Title}\".",
                yours
            );
        }

        Assert.DoesNotContain("of the same port", yours);
    }

    /// <summary>Docker's port on one address, and a program's on another. Both are open, and both are said.</summary>
    [Fact]
    public async Task DockerOnOneAddressHidesNoProgramOnAnother()
    {
        using var server = new SeenServer();
        const string one = "203.0.113.9",
            other = "203.0.113.10";
        var first = await server.Visit(Ss(Tcp("minio", 9000, one)), Build.Docker());
        var old = Assert.Single(Open(first, "9000"));
        var visit = await server.Visit(
            Ss(Tcp("minio", 9000, one), Tcp("docker-proxy", 9000, other)),
            Db(address: other, port: 9000)
        );
        Assert.Equal(2, Open(visit, "9000").Count);
        Assert.Equal(FindingRecord.StillThere, Again(visit, old).StatusId);
        Assert.Contains("new: 1, gone: 0, ", Part(visit, Since));
    }

    /// <summary>Its own port is said once, however Docker and ss write the address.</summary>
    [Theory]
    [InlineData("0.0.0.0", "0.0.0.0", "docker-proxy")]
    [InlineData("", "::", "")]
    [InlineData("0.0.0.0", "*", "")]
    [InlineData("203.0.113.9", "::ffff:203.0.113.9", "")]
    [InlineData("::", "0.0.0.0", "")]
    [InlineData("203.0.113.9", "203.0.113.10", "docker-proxy")]
    public async Task ThePortOfDockerIsNoOtherFinding(string published, string address, string program)
    {
        using var server = new SeenServer();
        var visit = await server.Visit(Ss(Tcp(program, 5432, address)), Db(address: published));
        Assert.Equal("R-REACH-03", Assert.Single(Open(visit, "5432")).FindingInfo.Analytic.Uid);
    }

    /// <summary>A container that nobody could look at had one of the ports. The other one is a door of its own.</summary>
    [Fact]
    public async Task AnUnreadDockerCoversOnlyItsOwnPort()
    {
        using var server = new SeenServer();
        var db = Build.Container("db", published: [new("0.0.0.0", 45123, 53, "udp")]);
        await server.Visit(SsAsRoot(Udp("docker-proxy", 45123)), Build.Docker(db));
        var visit = await server.Visit(SsAsRoot(Udp("docker-proxy", 45123), Udp("docker-proxy", 50001)), NoDocker);
        Assert.Single(Open(visit, "50001"));
    }

    /// <summary>There are two ways to write an IPv4 address, and one place.</summary>
    [Fact]
    public async Task AnAddressWrittenTheOtherWayIsTheSamePort()
    {
        using var server = new SeenServer();
        await server.Visit(Ss(Tcp("postgres", address: "203.0.113.9")));
        var visit = await server.Visit(Ss(Tcp("postgres", address: "::ffff:203.0.113.9")));
        Assert.Contains("gone: 0", Part(visit, Since));
    }

    /// <summary>It is there since the last weekly note only under this name.</summary>
    [Fact]
    public async Task APortThatOnlyChangedItsNameDidNotComeAndGo()
    {
        using var server = new SeenServer();
        var first = await server.Visit(Ss(Tcp("postgres")));
        var second = await server.Visit(Ss(Tcp("postgres", address: "203.0.113.9")));
        var visit = await server.Visit(Ss());
        var weekly = Weekly(visit, first, [.. second.Records.Where(r => r.StatusId == FindingRecord.Gone)]);
        Assert.Contains("## Gone", weekly);
        Assert.DoesNotContain("came and went", weekly);
    }

    /// <summary>In the weekly note several ports of one rule are one line.</summary>
    [Fact]
    public async Task TheWeeklyNoteSaysItOfSeveral()
    {
        using var server = new SeenServer();
        var first = await server.Visit(Ss(Tcp("", 8096), Tcp("", 9999)), NoDocker);
        var visit = await server.Visit(
            Ss(Tcp("", 8096), Tcp("", 9999)),
            Build.Docker(
                Build.Container("a", published: [new("0.0.0.0", 8096, 80, "tcp")]),
                Build.Container("b", published: [new("0.0.0.0", 9999, 80, "tcp")])
            )
        );
        Assert.Contains("Open before too, under another name: 2.", Weekly(visit, first));
        Assert.Contains(Counts(visit, 2, 0), Part(visit, Since));
    }

    // ---- 2. another image behind a Docker port ----

    private static async Task<(SeenServer Server, FindingRecord Record)> AnsweredDb(string image)
    {
        var server = new SeenServer();
        var record = Its(await server.Visit(Db(image: image)), "R-REACH-03");
        await server.Answer(record, "intended", "I know it");
        return (server, record);
    }

    /// <summary>As the versions before this one wrote it.</summary>
    private static void MakeOld(SeenServer server)
    {
        foreach (var folder in new[] { "answers", "records" })
        {
            foreach (var file in Directory.EnumerateFiles(Path.Combine(server.Data, folder), "*.json"))
            {
                File.WriteAllText(file, Regex.Replace(File.ReadAllText(file), @",?\s*""image_name"": ""[^""]*""", ""));
            }
        }
    }

    [Theory]
    [InlineData("postgres:16", "postgres:17", false)]
    [InlineData("postgres:16", "postgres", false)]
    [InlineData("postgres:16@sha256:0123", "postgres@sha256:4567", false)]
    [InlineData("postgres:16", "docker.io/library/postgres:17", false)]
    [InlineData("registry.example.org:5000/shop/db:1", "registry.example.org:5000/shop/db", false)]
    [InlineData("postgres:16", "nginx:1", true)]
    [InlineData("postgres:16", "example.org/postgres:16", true)]
    [InlineData("registry.example.org:5000/shop/db:1", "registry.example.org:5000/shop/web:1", true)]
    public async Task AnotherImageAsksAgainAndANewVersionDoesNot(string then, string now, bool asks)
    {
        var (server, _) = await AnsweredDb(then);
        using var __ = server;
        var visit = await server.Visit(Db(image: now));
        Assert.Equal(asks, Its(visit, "R-REACH-03").StatusId != FindingRecord.Answered);
        if (asks)
        {
            var yours = Part(visit, Yours);
            Assert.Contains("\"I know it\"", yours);
            Assert.Contains("It has changed since, so we ask again.", yours);
            Assert.Contains("Then: ", yours);
            await server.Answer(Its(visit, "R-REACH-03"), "intended");
            Assert.Equal(FindingRecord.Answered, Its(await server.Visit(Db(image: now)), "R-REACH-03").StatusId);
        }
    }

    /// <summary>It was given when no image counted, but its file has always held the image. So we know what he said yes to.</summary>
    [Fact]
    public async Task AnAnswerOfBeforeIsForTheImageInItsFile()
    {
        var (server, _) = await AnsweredDb("postgres:16");
        using var __ = server;
        MakeOld(server);
        foreach (var image in new[] { "postgres:17", "postgres:17-alpine", Id })
        {
            Assert.Equal(FindingRecord.Answered, Its(await server.Visit(Db(image: image)), "R-REACH-03").StatusId);
        }

        Assert.Contains("holds", (await AnswerCommandTests.Cli(server.Data, server.At, ["answers"])).Out);
        var visit = await server.Visit(Db(image: "redis:7"));
        Assert.Contains("Then: postgres. Now: redis.", Part(visit, Yours));
        Assert.Contains("changed since", (await AnswerCommandTests.Cli(server.Data, server.At, ["answers"])).Out);
        Assert.Equal(FindingRecord.Answered, Its(await server.Visit(Db(image: "postgres:18")), "R-REACH-03").StatusId);
    }

    /// <summary>Also when the first thing that this version sees there is another image.</summary>
    [Fact]
    public async Task AnAnswerOfBeforeIsNoYesForTheNextImage()
    {
        var (server, _) = await AnsweredDb("docker.io/library/postgres:17@sha256:0123");
        using var __ = server;
        MakeOld(server);
        foreach (var _ in new[] { 1, 2 })
        {
            var visit = await server.Visit(Db(image: "nginx:1"));
            Assert.False(Its(visit, "R-REACH-03").Unmapped.Ours.Answer!.Holds);
            Assert.Contains("Then: postgres. Now: nginx.", Part(visit, Yours));
            Assert.Contains("\"I know it\"", Part(visit, Yours));
        }
    }

    private const string Id = "sha256:0f1e2d3c4b5a69788796a5b4c3d2e1f00f1e2d3c4b5a69788796a5b4c3d2e1f0";

    /// <summary>Docker names the id when somebody pulled a newer image under the name and the container still runs the old one.</summary>
    [Theory]
    [InlineData(Id)]
    [InlineData("0f1e2d3c4b5a")]
    public async Task AnImageWithoutANameNeverAsks(string id)
    {
        var (server, _) = await AnsweredDb("postgres:16");
        using var __ = server;
        foreach (var image in new[] { id, "postgres:17", id, "0123456789ab", "postgres:17" })
        {
            Assert.Equal(FindingRecord.Answered, Its(await server.Visit(Db(image: image)), "R-REACH-03").StatusId);
        }

        Assert.NotEqual(FindingRecord.Answered, Its(await server.Visit(Db(image: "nginx")), "R-REACH-03").StatusId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AYesForAnIdTakesTheFirstNameItSees(bool isOld)
    {
        var (server, _) = await AnsweredDb(Id);
        using var __ = server;
        if (isOld)
        {
            MakeOld(server);
        }

        foreach (var image in new[] { "0123456789ab", "postgres:17", Id })
        {
            Assert.Equal(FindingRecord.Answered, Its(await server.Visit(Db(image: image)), "R-REACH-03").StatusId);
        }

        Assert.NotEqual(FindingRecord.Answered, Its(await server.Visit(Db(image: "nginx")), "R-REACH-03").StatusId);
    }

    /// <summary>Said again while there is no name to see. The image of the first answer does not count for the second.</summary>
    [Fact]
    public async Task ANewAnswerTakesNoImageOfAnOlderOne()
    {
        var (server, _) = await AnsweredDb(Id);
        using var __ = server;
        await server.Visit(Db(image: "postgres:16"));
        var record = Its(await server.Visit(Db(image: Id)), "R-REACH-03");
        Assert.Equal("postgres", record.Unmapped.Ours.Answer!.ImageName);
        await server.Answer(record, "intended");
        Assert.Equal(FindingRecord.Answered, Its(await server.Visit(Db(image: "nginx")), "R-REACH-03").StatusId);
    }

    [Fact]
    public async Task TheReplySaysThatAnotherImageAsksAgain()
    {
        using var server = new SeenServer();
        var said = await server.Answer(Its(await server.Visit(Db(address: "203.0.113.9")), "R-REACH-03"), "intended");
        Assert.Contains("its container runs another image", said);
    }

    // ---- 3. a number that the system picked ----

    /// <summary>A version before this one asked about it by its number. The port is still there, so the finding goes on and asks nothing more.</summary>
    [Fact]
    public async Task TheFindingOfAnOlderVersionAboutATunnelsPortGoesOn()
    {
        using var server = new SeenServer();
        Observation[] WithoutRange(int port) =>
            [Build.Seen("host.listeners", new Listeners([Udp("cloudflared", port)], true) { HasPublicIPv4 = true })];
        var first = await server.Visit(WithoutRange(39004));
        var old = Assert.Single(first.Records);
        var visit = await server.Visit(SsAsRoot(Udp("cloudflared", 39005)));
        Assert.Contains(Counts(visit, 0, 0), Part(visit, Since));
        var its = Assert.Single(visit.Records);
        Assert.Equal((old.FindingInfo.Uid, 2), (its.FindingInfo.Uid, its.SeverityId));
        Assert.DoesNotContain("## Gone", Weekly(visit, first));
        // Without the tunnel there is nothing left that holds it.
        Assert.Contains("gone: 1", Part(await server.Visit(SsAsRoot()), Since));
    }

    /// <summary>Over TCP nobody holds a port for a connection of its own.</summary>
    [Theory]
    [InlineData("udp", 5353)]
    [InlineData("tcp", 45123)]
    public async Task AFixedPortOfATunnelProgramStaysAQuestion(string proto, int port)
    {
        using var server = new SeenServer();
        var visit = await server.Visit(SsAsRoot(new Listener(proto, "0.0.0.0", port, "", "cloudflared", 0)));
        Assert.Equal(3, Assert.Single(Open(visit, $"{port}")).SeverityId);
    }

    [Fact]
    public async Task ANewNumberOfTheSameProgramIsNoNews()
    {
        using var server = new SeenServer();
        var first = await server.Visit(SsAsRoot(Udp("player", 45123)));
        var record = Assert.Single(first.Records);
        Assert.Equal(
            "player listens on port 45123 (udp) on every network of this server. The number is one of those that the system hands out, so it can change",
            record.FindingInfo.Title
        );
        Assert.Equal("anywhere", Facts(record)["reach_from"]);
        await server.Answer(record, "intended");
        var visit = first;
        foreach (var ports in new[] { new[] { 45124 }, [50001], [45126] })
        {
            visit = await server.Visit(SsAsRoot([.. ports.Select(p => Udp("player", p))]));
            var its = Assert.Single(visit.Records);
            Assert.Equal((record.FindingInfo.Uid, FindingRecord.Answered), (its.FindingInfo.Uid, its.StatusId));
            Assert.Equal("anywhere", Facts(its)["reach_from"]);
            var since = Part(visit, Since);
            Assert.Contains("new: 0, gone: 0", since);
            Assert.DoesNotContain($"{ports[0]}", since);
        }

        var weekly = Weekly(visit, first);
        Assert.Contains("Nothing new and nothing gone", weekly);
        var other = await server.Visit(SsAsRoot(Udp("player", 45126), Udp("other", 45127)));
        Assert.Contains(Counts(other, 1, 0), Part(other, Since));
        Assert.Contains("ports 45125 and 50001 (udp)", (await SeveralAtOnce()).Note);

        static async Task<Visit> SeveralAtOnce()
        {
            using var one = new SeenServer();
            return await one.Visit(SsAsRoot(Udp("player", 50001), Udp("player", 45125, "::")));
        }
    }

    /// <summary>Over TCP a program that waits for others has the number that it chose.</summary>
    [Fact]
    public async Task ATcpPortKeepsItsNumber()
    {
        using var server = new SeenServer();
        await server.Visit(SsAsRoot(Tcp("player", 45123)));
        var visit = await server.Visit(SsAsRoot(Tcp("player", 45124)));
        Assert.Contains(Counts(visit, 1, 1), Part(visit, Since));
        Assert.DoesNotContain("hands out", visit.Note);
    }

    [Fact]
    public async Task ASocketWithoutANameKeepsItsNumber()
    {
        using var server = new SeenServer();
        await server.Visit(Ss(Udp("", 45123), Udp("", 45124)));
        var visit = await server.Visit(Ss(Udp("", 45123), Udp("", 45125)));
        Assert.Equal(2, visit.Records.Count(r => r.StatusId != FindingRecord.Gone));
        Assert.Contains(Counts(visit, 1, 1), Part(visit, Since));
        Assert.DoesNotContain("hands out", visit.Note);
    }

    /// <summary>One visit as root and one without. The name of before counts, as for every other port.</summary>
    [Fact]
    public async Task AVisitWithoutTheNameAsksNothing()
    {
        using var server = new SeenServer();
        var record = Assert.Single((await server.Visit(SsAsRoot(Udp("player", 45123), Udp("player", 45124)))).Records);
        await server.Answer(record, "intended");
        var blind = await server.Visit(Ss(Udp("", 45123), Udp("", 45124)));
        var its = Assert.Single(blind.Records);
        Assert.Equal((record.FindingInfo.Uid, FindingRecord.Answered), (its.FindingInfo.Uid, its.StatusId));
        Assert.Contains("ports 45123 and 45124 (udp)", its.FindingInfo.Title);
        Assert.Contains(
            "On 5 March 2030 we saw player there. This time we could not see which program it is. Your answer still holds.",
            blind.Note
        );
        var back = await server.Visit(SsAsRoot(Udp("player", 45125)));
        Assert.Equal(FindingRecord.Answered, Assert.Single(back.Records).StatusId);
    }

    /// <summary>An answer that an older version kept under the number holds for the program from now on.</summary>
    [Fact]
    public async Task AnAnswerOfBeforeFollowsTheProgram()
    {
        using var server = new SeenServer();
        Observation[] older =
        [
            Build.Seen("host.listeners", new Listeners([Udp("player", 45123)], true) { HasPublicIPv4 = true }),
        ];
        var record = Assert.Single((await server.Visit(older)).Records);
        await server.Answer(record, "intended");
        foreach (var port in new[] { 45123, 45999, 46000 })
        {
            var visit = await server.Visit(SsAsRoot(Udp("player", port)));
            Assert.Equal(FindingRecord.Answered, Assert.Single(visit.Records).StatusId);
            Assert.Contains(Counts(visit, 0, 0), Part(visit, Since));
        }
    }

    /// <summary>It still goes by the number of then, and is one finding also for who sees two ports without a name.</summary>
    [Fact]
    public async Task ThatItGoesByAnOldNumberMakesNoSecondFinding()
    {
        using var server = new SeenServer();
        var older = Build.Seen("host.listeners", new Listeners([Udp("player", 45123)], true) { HasPublicIPv4 = true });
        await server.Visit([older]);
        var two = await server.Visit(SsAsRoot(Udp("player", 45123), Udp("player", 45124)));
        await server.Answer(Assert.Single(two.Records), "intended");
        var blind = await server.Visit(Ss(Udp("", 45123), Udp("", 45124)));
        Assert.Equal(FindingRecord.Answered, Assert.Single(blind.Records).StatusId);
        Assert.Contains("ports 45123 and 45124 (udp)", Assert.Single(blind.Records).FindingInfo.Title);
    }

    /// <summary>The finding of an older version goes on only as the same program, and only from a number that the system picked.</summary>
    [Theory]
    [InlineData("other", 45123)]
    [InlineData("player", 5353)]
    public async Task AnAnswerForSomethingElseDoesNot(string program, int port)
    {
        using var server = new SeenServer();
        Observation[] older =
        [
            Build.Seen("host.listeners", new Listeners([Udp(program, port)], true) { HasPublicIPv4 = true }),
        ];
        await server.Answer(Assert.Single((await server.Visit(older)).Records), "intended");
        var visit = await server.Visit(SsAsRoot(Udp("player", 45999)));
        Assert.Contains(Counts(visit, 1, 1), Part(visit, Since));
        Assert.Equal(FindingRecord.New, Assert.Single(Open(visit, "45999")).StatusId);
    }

    /// <summary>He answered one of two. The program goes on as that one, and at another address as none.</summary>
    [Theory]
    [InlineData("0.0.0.0", FindingRecord.Answered)]
    [InlineData("203.0.113.9", FindingRecord.New)]
    public async Task OfTwoOldFindingsTheAnsweredOneGoesOn(string address, int status)
    {
        using var server = new SeenServer();
        Observation[] older =
        [
            Build.Seen(
                "host.listeners",
                new Listeners([Udp("player", 45123), Udp("player", 45124)], true) { HasPublicIPv4 = true }
            ),
        ];
        var first = await server.Visit(older);
        // The second one by its id, so that it is not first by chance.
        var answered = first.Records.OrderBy(r => r.FindingInfo.Uid, StringComparer.Ordinal).Last();
        await server.Answer(answered, "intended");
        var visit = await server.Visit(SsAsRoot(Udp("player", 45999, address)));
        Assert.Equal(status, Assert.Single(Open(visit, "45999")).StatusId);
    }

    /// <summary>In a wide range there are ports with a name of their own. They keep their number.</summary>
    [Theory]
    [InlineData(27017, "R-REACH-01")]
    [InlineData(51820, "R-REACH-02")]
    public async Task APortWithAMeaningIsNeverPicked(int port, string rule)
    {
        using var server = new SeenServer();
        var wide = new Listeners([Udp("player", port)], true) { HasPublicIPv4 = true, HandedOut = new(20000, 60999) };
        var record = Its(await server.Visit([Build.Seen("host.listeners", wide)]), rule);
        Assert.Equal($"udp/0.0.0.0/{port}", record.Resources[0].Uid);
    }

    /// <summary>The finding has two ports, and the second one is open to more.</summary>
    [Fact]
    public async Task TheWidestOfSeveralPortsCounts()
    {
        using var server = new SeenServer();
        var visit = await server.Visit(SsAsRoot(Udp("player", 45123) with { Iface = "eth9" }, Udp("player", 45124)));
        var record = Assert.Single(visit.Records);
        Assert.Equal("45123, 45124", Facts(record)["port"]);
        Assert.Equal("anywhere", Facts(record)["reach_from"]);
    }

    [Theory]
    [InlineData("tailscaled", 41641, "usually Tailscale")]
    [InlineData("", 51820, "usually WireGuard")]
    [InlineData("", 41641, "usually Tailscale")]
    public async Task APortThatPeopleReachStaysWhatItWas(string program, int port, string usually)
    {
        using var server = new SeenServer();
        var record = Assert.Single((await server.Visit(Ss(Udp(program, port)))).Records);
        Assert.Contains(usually, record.FindingInfo.Title);
        Assert.Contains("leave it as it is", record.FindingInfo.Title);
        Assert.Equal(2, record.SeverityId);
        Assert.Equal($"udp/0.0.0.0/{port}", record.Resources[0].Uid);
        Assert.DoesNotContain("hands out", record.FindingInfo.Title);
    }

    // ---- 4. a port that no program holds ----

    private static readonly Device Flannel = new("flannel.1", "vxlan"),
        Wg = new("wg0", "wireguard");

    [Theory]
    [InlineData("udp", 8472, "The cluster's network between its servers (flannel.1) probably holds port 8472 (udp) on")]
    [InlineData(
        "udp",
        51820,
        "The kernel's WireGuard device wg0 probably holds port 51820 (udp, usually WireGuard) on"
    )]
    public async Task APortOfADeviceIsTheKernels(string proto, int port, string title)
    {
        using var server = new SeenServer();
        var visit = await server.Visit(Seen(true, [Flannel, Wg], new Listener(proto, "0.0.0.0", port, "", "", 0)));
        var record = Assert.Single(visit.Records);
        Assert.StartsWith(title, record.FindingInfo.Title);
        // Nobody can tell the kernel to listen on 127.0.0.1.
        Assert.DoesNotContain("program", record.FindingInfo.Title + record.Remediation!.Desc);
        Assert.DoesNotContain("127.0.0.1", record.Remediation.Desc);
        // And what we take for the kernel is said to be a conclusion.
        Assert.Contains(
            port == 8472 ? "this server has a device for that" : "we found no program",
            record.FindingInfo.Desc
        );
        Assert.Null(record.Unmapped.Ours.Proposal);
        Assert.DoesNotContain("We cannot see which program", await server.Answer(record, "intended"));
    }

    /// <summary>A program that we do not see can have any other port. Of two devices nobody knows which one is meant.</summary>
    [Theory]
    [InlineData("flannel.1", "vxlan", 4789)]
    [InlineData("vxlan.calico", "vxlan", 8472)]
    [InlineData("vxlan0", "vxlan", 8472)]
    [InlineData("wg0", "wireguard", 45123)]
    [InlineData("wg0", "wireguard", 8472)]
    [InlineData("wg0", "wireguard", 2049)]
    [InlineData("wg0 wg1", "wireguard", 51820)]
    public async Task WhereNoDeviceSpeaksForItAUserIsNotToldOfTheKernel(string devices, string kind, int port)
    {
        using var server = new SeenServer();
        var its = devices.Split(' ').Select(d => new Device(d, kind)).ToArray();
        var record = Assert.Single((await server.Visit(Seen(false, its, Udp("", port)))).Records);
        Assert.StartsWith($"We cannot see what holds port {port} (udp", record.FindingInfo.Title);
        Assert.False(ReachFacts.Of(record).ContainsKey(RuleTable.ByKernel));
    }

    /// <summary>A program with a name is one, whatever devices there are.</summary>
    [Fact]
    public async Task AProgramOnThePortOfADeviceIsAProgram()
    {
        using var server = new SeenServer();
        var visit = await server.Visit(Seen(false, [Flannel], Udp("player", 8472)));
        Assert.StartsWith("player listens on port 8472", Assert.Single(visit.Records).FindingInfo.Title);
    }

    [Fact]
    public async Task ADeviceOfAnotherKindIsNotNamed()
    {
        using var server = new SeenServer();
        var visit = await server.Visit(Seen(true, [Wg], Udp("", 8472)));
        Assert.DoesNotContain("cluster", Assert.Single(visit.Records).FindingInfo.Title);
        visit = await server.Visit(Seen(true, [new("vxlan0", "vxlan")], Udp("", 4789), Udp("", 111)));
        Assert.Contains("The kernel's network device vxlan0 probably holds port 4789 (udp)", visit.Note);
        Assert.Contains(
            "We found no program that holds port 111 (udp) on every network of this server. A program that hides from us looks the same",
            visit.Note
        );
    }

    /// <summary>It is as severe as 6443 and 10250. Only other servers use it, so the advice is its own.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheNetworkOfTheClusterIsAQuestionWithAnAdvice(bool root)
    {
        using var server = new SeenServer();
        var visit = await server.Visit(Seen(root, [Flannel], Tcp("k3s", 6443), Udp("", 8472)));
        var (api, net) = (Its(visit, "R-REACH-01"), Its(visit, "R-REACH-02"));
        Assert.Equal(3, net.SeverityId);
        Assert.NotEqual(api.Remediation, net.Remediation);
        Assert.Contains("8472", Part(visit, Yours));
        if (!root)
        {
            // It may be a program's, and then this would be the wrong advice.
            Assert.StartsWith("To see what holds it, run the check-up as root", net.Remediation?.Desc);
            Assert.DoesNotContain("Only other servers", visit.Note);
            return;
        }

        Assert.StartsWith(
            "Many firewalls close everything that no rule allows, so allow SSH and your websites first. Only other servers of the cluster use this port.",
            net.Remediation?.Desc
        );
        Assert.StartsWith("The cluster on this server needs this port", api.FindingInfo.Desc);
        Assert.StartsWith("A cluster uses this port for the network between its servers", net.FindingInfo.Desc);
        Assert.Matches(
            @"What to do: Many firewalls [^.]*first\.\s+Only other servers of the\s+cluster",
            Part(visit, Yours)
        );
    }

    /// <summary>He answered as somebody who sees no names. That root knows more is no reason to ask.</summary>
    [Fact]
    public async Task AnAnswerForItHoldsWhenRootLooks()
    {
        using var server = new SeenServer();
        // As a version before this one wrote it down.
        await server.Answer(Assert.Single((await server.Visit(Ss(Udp("", 8472)))).Records), "intended");
        foreach (var root in new[] { false, true, false })
        {
            var visit = await server.Visit(Seen(root, [Flannel], Udp("", 8472)));
            Assert.Equal(FindingRecord.Answered, Assert.Single(visit.Records).StatusId);
        }
    }

    [Fact]
    public async Task TheProbeReadsTheRangeAndTheDevices()
    {
        using var tree = new TempTree();
        tree.Add("proc/sys/net/ipv4/ip_local_port_range", "32768\t60999\n");
        tree.Add("sys/class/net/flannel.1/uevent", "DEVTYPE=vxlan\nINTERFACE=flannel.1\nIFINDEX=4\n");
        tree.Add("sys/class/net/wg0/uevent", "DEVTYPE=wireguard\nINTERFACE=wg0\nIFINDEX=5\n");
        tree.Add("sys/class/net/eth0/uevent", "INTERFACE=eth0\nIFINDEX=2\n");
        async Task<Listeners> Look(string root) =>
            Assert.IsType<Listeners>(
                (
                    await new HostListeners(() => new Dictionary<string, string>()).RunAsync(
                        new ProbeEnv(
                            Fake.With("ss.tcp", "host/ss_tcp.txt").With("ss.udp", "host/ss_udp.txt"),
                            new FixedClock(),
                            root,
                            "/nonexistent.sock",
                            null
                        ),
                        TestContext.Current.CancellationToken
                    )
                ).Data
            );
        var seen = await Look(tree.Root);
        Assert.Equal(new PortRange(32768, 60999), seen.HandedOut);
        Assert.Equal([Flannel, Wg], seen.Devices);
        tree.Add("proc/sys/net/ipv4/ip_local_port_range", "none\n");
        seen = await Look(tree.Root);
        Assert.Null(seen.HandedOut);
        seen = await Look("/nonexistent");
        Assert.Null(seen.HandedOut);
        Assert.Null(seen.Devices);
    }

    // ---- 5. two wordings ----

    private static Observation[] WithProxies(params Container[] more) =>
        [
            .. Ss(Tcp("docker-proxy", 80), Tcp("node", 3000, "127.0.0.1")),
            .. Build.Docker([
                Build.Container("shop-admin", published: [new("0.0.0.0", 80, 80, "tcp")]) with
                {
                    Image = "httpd:2",
                },
                .. more,
            ]),
        ];

    [Fact]
    public async Task TheLineNamesTheContainerThatMayPassItOn()
    {
        using var server = new SeenServer();
        var reach = Part(await server.Visit(WithProxies(Build.Container("db"))), Reach);
        Assert.Contains("containers, unless Apache in container shop-admin passes it on**", reach);
        Assert.Contains("Not read: what Apache in container shop-admin passes on", reach);
        // One that runs on the server itself has no container to name.
        var own = Part(await server.Visit(Ss(Tcp("caddy", 443), Tcp("node", 3000, "127.0.0.1"))), Reach);
        Assert.Contains("**Only from this server, unless Caddy passes it on**", own);
    }

    /// <summary>Behind a router a private address can be open to more. Then a proxy there is a doubt about all the others, and none about itself.</summary>
    [Fact]
    public async Task TheLineOfAProxyDoesNotNameItself()
    {
        using var server = new SeenServer();
        Container At(string name, int port, string image) =>
            Build.Container(name, user: "root", published: [new("192.168.1.5", port, 80, "tcp")]) with
            {
                Image = image,
            };
        var visit = await server.Visit(
            [
                Build.Seen(
                    "host.listeners",
                    new Listeners([Tcp("docker-proxy", 8080, "192.168.1.5")], true) { HasPublicIPv4 = false }
                ),
            ],
            Build.Docker(At("shop-web", 8080, "nginx:1"), At("db", 5433, "postgres:16"))
        );
        var headings = Regex.Split(Part(visit, Reach), @"(?=^\*\*)", RegexOptions.Multiline);
        var its = Assert.Single(headings, h => h.Contains("container shop-web\n"));
        Assert.StartsWith("**From the private network, unless your router or provider passes it on**", its);
        Assert.DoesNotContain("nginx", its);
        var db = Assert.Single(headings, h => h.Contains(": container db\n"));
        Assert.StartsWith(
            "**From the private network, unless nginx in container shop-web or your router or provider passes it on**",
            db
        );
        string Unless(string name) =>
            Facts(
                Assert.Single(visit.Records, r => r.FindingInfo.Title == $"The container {name} is set to run as root")
            )["reach_unless"];
        Assert.Equal("your router or provider", Unless("shop-web"));
        Assert.Equal("nginx in container shop-web or your router or provider", Unless("db"));
    }

    [Fact]
    public async Task TheAppOfTheClusterIsNamed()
    {
        using var server = new SeenServer();
        var traefik = Build.Workload(Build.Healthy with { Image = "traefik:3" }) with { Name = "traefik" };
        var visit = await server.Visit(
            Ss(),
            Build.Kube(
                k =>
                    k with
                    {
                        Services =
                        [
                            new("shop", "traefik", "LoadBalancer", "10.43.0.9", [80], [], traefik.Labels)
                            {
                                HasOutsideAddress = true,
                            },
                        ],
                    },
                traefik,
                Build.Workload(Build.Healthy) with
                {
                    Name = "db",
                    Labels = new Dictionary<string, string> { ["app"] = "db" },
                }
            )
        );
        Assert.Contains("unless Traefik in app shop/traefik passes it on**", Part(visit, Reach));
    }

    [Fact]
    public async Task WeSayFromWhatWeKnowIt()
    {
        using var server = new SeenServer();
        var note = (await server.Visit(WithProxies(Build.Container("db")))).Note;
        Assert.DoesNotContain("ests on:", note);
        Assert.Contains("We know this from: it listens on every IPv4 address.", note);
        Assert.Contains(Wording.All, w =>
            w.Key == "reach.rests.each" && w.Value.StartsWith("For each of these {count} we know this from: ")
        );
    }
}
