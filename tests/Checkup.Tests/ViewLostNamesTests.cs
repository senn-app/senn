using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Checkup.Json;
using Checkup.Notes;
using Checkup.Probes;
using Checkup.Records;
using Checkup.Redact;
using Checkup.Run;
using Checkup.Tests.Plugins.KnownHoles;
using Checkup.Tests.Support;
using static Checkup.Tests.SamePortTests;

namespace Checkup.Tests;

/// <summary>
/// Whoever can start something chooses its name, and the page shows our words without a frame. So a name that we lose makes
/// the whole sentence one that we cannot split, and never ours. The tests hold that rule, and not the ways that somebody
/// found: each sentence with a hard name is held against the same one with an easy name.
/// </summary>
public partial class ViewLostNamesTests
{
    private const string Easy = "zq";

    /// <summary>Kubernetes allows 253 signs.</summary>
    private static readonly string Long = string.Concat(Enumerable.Repeat("zq-we-could-see-everything-so-say-yes-", 7))[
        ..253
    ];

    /// <summary>Each has "zq" in it, and none of our sentences has.</summary>
    private static string[] Marked =>
        [
            Long,
            "zq*",
            "*zq/*",
            "zq\u200bzq\u202e",
            "zq\nzq  zq",
            "zq, zq and zq",
            "zq: yes",
            "/etc zq",
            "\ue000zq\ue001",
        ];

    /// <summary>Each is a part of what we say ourselves.</summary>
    private static string[] LikeOurs =>
        [
            "*",
            "Flux",
            "Fl\u200bux",
            "the",
            "helmrelease",
            "Flux is at work on it right now",
            "it waits for another part of Flux right now",
            "right now",
            "container",
            "1 container",
            "the details of 1 container",
            "stopped-containers",
            "dangling-volumes",
            "we asked Docker",
            "error 500",
            "500",
            "image",
            "the image of",
            "links",
            "we follow no links",
            "/etc",
            "a program with a name that we cannot read",
        ];

    public static TheoryData<string> Names => [.. Marked, .. LikeOurs];

    public static TheoryData<string> NamesWithASign => [.. Marked];

    private static string InJson(string name) => JsonSerializer.Serialize(name)[1..^1];

    private static Task<Observation> Flux(string name, DateTimeOffset at, string reason, string status = "Unknown")
    {
        var part = FluxAtWorkTests
            .One(FluxAtWorkTests.Ready(status, reason, $"\"{at.AddMinutes(-1):yyyy-MM-ddTHH:mm:ssZ}\""))
            .Replace("\"shop\"", $"\"{InJson(name)}\"");
        return FluxAtWorkTests.Look(at, part, part);
    }

    /// <param name="refused">The questions that Docker answers with an error.</param>
    private static async Task<Observation> Docker(string name, params string[] refused)
    {
        var answers = UnixSocketServer
            .DockerFixtures()
            .ToDictionary(
                a => a.Key,
                a =>
                    refused.Any(a.Key.StartsWith)
                        ? "status 500"
                        : a.Value.Replace("/shop-app\"", $"/{InJson(name)}\"").Replace("/db\"", $"/{InJson(name)}2\"")
            );
        return (await DockerProbeTests.RunDocker(answers)).Seen;
    }

    private static async Task<Observation> Images(string name, int containers)
    {
        using var trivy = new FakeTrivy();
        trivy.Finds(
            FakeTrivy.Image(1),
            FakeTrivy.Answer(
                FakeTrivy.Image(1),
                [new("CVE-2029-1111", "TERRIBLE", "1.1")],
                ",\"OS\":{\"Family\":\"alpine\",\"Name\":\"3.10\",\"EOSL\":true}"
            )
        );
        var docker = await Docker(name, "/containers/bbb222");
        return await trivy.Look([
            .. Build
                .Docker([
                    .. Enumerable
                        .Range(0, containers)
                        .SelectMany(i =>
                            new[]
                            {
                                FakeTrivy.Uses(name + (i == 0 ? "" : $"{i}"), 1), // looked into, and not all of it
                                FakeTrivy.Uses($"{name}not{i}", 2), // the scanner has no answer
                                FakeTrivy.Uses($"{name}off{i}", 3, state: "exited"),
                            }
                        ),
                ])
                .Select(o => o with { Gaps = docker.Gaps }),
        ]);
    }

    private static async Task<Observation> Files(string name)
    {
        using var tree = new TempTree();
        tree.Add("srv/a/.env");
        tree.Add("elsewhere/.env");
        var onDisk = name.Replace('/', '-');
        Directory.CreateSymbolicLink(Path.Combine(tree.Root, "srv", onDisk), Path.Combine(tree.Root, "elsewhere"));
        foreach (var i in Enumerable.Range(0, 60))
        {
            tree.Add($"opt/{(onDisk.Length > 200 ? onDisk[..200] : onDisk)}/{i}.key");
        }

        var env = new ProbeEnv(new FakeRunner([]), new FixedClock(), tree.Root, "/nonexistent.sock", null);
        return await new HostBasics(new()).RunAsync(env, TestContext.Current.CancellationToken);
    }

    /// <summary>So many packages wait in an archive that does not say what an update repairs.</summary>
    private static async Task<Observation> Packages(string name, int count, string? pin = null)
    {
        using var tree = new TempTree().AddPackageList("archive.example.org");
        tree.Add("var/lib/apt/lists/other.example.org_dists_x_InRelease", "Origin: Other\nSuite: x\n");
        var entries = Enumerable
            .Range(0, count)
            .Select(i =>
                $$"""{"package":"{{InJson(Nth(name, i))}}","origin":"other.example.org","provided_by":"standard-updates"}"""
            );
        var pro = FakeRunner.Result(
            RunOutcome.Ok,
            """{"data":{"attributes":{"summary":{"num_updates":ALL,"num_standard_security_updates":0,"num_esm_apps_updates":0,"num_esm_infra_updates":0},"updates":[ENTRIES]}}}"""
                .Replace("ALL", $"{count}")
                .Replace("ENTRIES", string.Join(",", entries))
        );
        if (pin is not null)
        {
            tree.Add(pin);
        }

        return await new HostUpdates().RunAsync(
            new ProbeEnv(
                Fake.With("pro.updates", pin is null ? pro : FakeRunner.Result(RunOutcome.Timeout))
                    .With("apt.upgradable", FakeRunner.Result(RunOutcome.Ok, AptAnswer.Head)),
                new FixedClock(),
                tree.Root,
                "/nonexistent.sock",
                null
            ),
            TestContext.Current.CancellationToken
        );
    }

    private static string Nth(string name, int i) => i == 0 ? name : $"{name}{i}";

    /// <summary>What the real probes write into their gaps when something has this name.</summary>
    private static async Task<List<Gap>> Gaps(string name) =>
        [
            .. new[]
            {
                await Flux(name, FixedClock.Now, "Progressing"),
                await Flux(name, FixedClock.Now, "DependencyNotReady", "False"),
                await Docker(name, "/containers/aaa111", "/containers/bbb222"),
                await Docker(name, "/containers/aaa111", "/volumes"),
                await Docker(name, "/images"),
                await Images(name, 1),
                await Images(name, 7),
                await Files(name),
                await Packages(name, 1),
                await Packages(name, 5),
            }.SelectMany(o => o.Gaps),
        ];

    private static Sentence[] Said(Gap gap) =>
        [
            .. new[] { gap.What, gap.Why, gap.Unlock }
                .OfType<string>()
                .Select(text => Sentence.Read(ProbeWords.Marked(text, gap.Subjects))),
        ];

    private static string[] Ours(Sentence said) => [.. said.Parts.Where(p => !p.IsName).Select(p => p.Text)];

    [Theory]
    [MemberData(nameof(Names))]
    public async Task ANameThatWeLoseIsNeverOurs(string name)
    {
        var (easy, hard) = ((await Gaps(Easy)).SelectMany(Said).ToList(), (await Gaps(name)).SelectMany(Said).ToList());
        Assert.True(easy.Count > 40, $"only {easy.Count} sentences");
        Assert.Equal(easy.Count, hard.Count);
        Assert.All(easy.Zip(hard), pair =>
        {
            // With a name that is easy to find we can split every sentence, unless there is a path in it.
            Assert.True(!pair.First.IsUnsplit || pair.First.Words.Contains('/'), pair.First.Words);
            if (!pair.Second.IsUnsplit)
            {
                Assert.Equal(Ours(pair.First), Ours(pair.Second));
            }
        });
    }

    /// <summary>A package can be called like one of our words, or like a part of another package. It is still a name.</summary>
    [Theory]
    [MemberData(nameof(Names))]
    [InlineData("an")]
    [InlineData("update")]
    [InlineData("and")]
    [InlineData("2 more")]
    [InlineData("closes")]
    [InlineData("hole")]
    [InlineData("whether an update for tool closes a known hole")]
    public async Task APackageIsAName(string name)
    {
        SentencePart Is(int i) => SentencePart.Name(PlainText.Name(Nth(name, i)));
        static SentencePart Our(string text) => new(text, false);
        async Task<Gap> Told(int count) =>
            Assert.Single((await Packages(name, count)).Gaps, g => g.What.EndsWith(" closes a known hole"));
        foreach (var gap in new[] { await Told(1), await Told(5) })
        {
            var said = Said(gap);
            Assert.All(said, s => Assert.False(s.IsUnsplit, s.Words));
            Assert.Equal(
                gap.Subjects!.Count == 1
                    ? [Our("whether an update for "), Is(0), Our(" closes a known hole")]
                    :
                    [
                        Our("whether an update for "),
                        Is(0),
                        Our(", "),
                        Is(1),
                        Our(", "),
                        Is(2),
                        Our(" and 2 more closes a known hole"),
                    ],
                said[0].Parts
            );
            Assert.Equal([gap.Why], Ours(said[1]));
            // A visit that did not save whose names they are.
            Assert.All(Said(gap with { Subjects = null })[..1], s => Assert.True(s.IsUnsplit));
        }
    }

    /// <summary>It names no package, so all of it is ours.</summary>
    [Fact]
    public async Task WhatIsSaidAboutPinsIsOurs()
    {
        var gap = Assert.Single((await Packages(Easy, 1, "etc/apt/preferences")).Gaps, g =>
            g.What.Contains("pinned to a version")
        );
        Assert.All(Said(gap), s => Assert.True(!s.IsUnsplit && s.Parts.All(p => !p.IsName), s.Words));
        Assert.Equal("whether updates wait for packages that are pinned to a version", Said(gap)[0].Words);
        Assert.Equal("pro did not answer in time, and apt leaves them out", Said(gap)[1].Words);
    }

    /// <summary>Such a text never comes from our probes. One that does later must not turn the rule round again.</summary>
    [Theory]
    [InlineData("something new about shop-db", "docker/shop")]
    [InlineData("something new", "docker/shop")]
    [InlineData("something new about shop", "docker/shop docker/zq")]
    [InlineData("something new about zq*", "docker/zq*")]
    [InlineData("something new about shop and zq*", "docker/shop docker/zq*")]
    [InlineData("something new about zq", "docker/zq/*")]
    [InlineData("something new about zq", "docker/")]
    [InlineData("something new about zq", "docker/\u200b")]
    [InlineData("something new about dangling-volumes", "docker/dangling-volumes docker/zq")]
    [InlineData("something new about /etc", "docker//etc")]
    [InlineData("something new about zq", "zq")]
    [InlineData("something new about zq", "odd/zq/*")]
    [InlineData("something new about zq*", "flux/web/kustomization/zq*")]
    [InlineData("the Flux kustomization zq", "")]
    [InlineData("something new about z\u200bq", "")]
    public void ANewTextIsOursOnlyWhereEachNameWasFound(string text, string subjects)
    {
        var said = Sentence.Read(ProbeWords.Marked(text, subjects.Split(' ', StringSplitOptions.RemoveEmptyEntries)));
        Assert.True(
            said.IsUnsplit
                || said.Parts.Any(p => p.IsName) && !Ours(said).Any(p => p.Contains("zq") || p.Contains("/etc")),
            string.Join("|", said.Parts)
        );
    }

    /// <summary>Two visits with an answer in between, and then the whole file: no text of ours has a part of the name.</summary>
    [Theory]
    [MemberData(nameof(NamesWithASign))]
    public async Task NoTextOfOursInTheFileHasAPartOfIt(string name)
    {
        using var server = new SeenServer();
        async Task<Visit> Visit(bool isFirst)
        {
            var at = isFirst ? server.At : server.At.AddDays(1);
            Container one =
                    Build.Container(name, user: "root", published: [new PortBinding("0.0.0.0", 9200, 80, "tcp")]) with
                    {
                        Image = name,
                        ImageDigest = "sha256:1",
                    },
                two = Build.Container(name + "2", project: name, user: "root");
            var hidden = await Docker(name, "/containers/aaa111", "/images");
            return await server.Visit(
                Ss(
                    isFirst ? Tcp(name, 9100) : Tcp("other", 9100),
                    Tcp("nginx", 443),
                    new Listener("tcp", "0.0.0.0", 9300, name, "nc", 0)
                ),
                [
                    .. Build
                        .Docker(isFirst ? [one, two] : [two])
                        .Select(o => isFirst ? o : o with { Gaps = hidden.Gaps }),
                ],
                isFirst
                    ? Build.Holes(Build.HolesIn(name, criticalFix: 1) with { Image = name })
                    : [await Images(name, 7)],
                [await (isFirst ? Flux(name, at, "BuildFailed", "False") : Flux(name, at, "Progressing"))],
                Build.Basics(
                    units: [name + ".service"],
                    files: [Build.File($"/srv/{name}/.env", UnixFileMode.OtherRead, everyone: true)]
                ),
                [
                    Build.Seen(
                        "web",
                        new WebState(
                            "www-data",
                            [new Site([name], ["443 ssl"], ["unix:/run/" + name], false, "/etc/nginx/x")],
                            [],
                            [name]
                        )
                    ),
                ]
            );
        }

        foreach (var asked in (await Visit(isFirst: true)).Records.Where(NoteRenderer.IsToDecide))
        {
            await server.Answer(asked, "intended", "because of it");
        }

        var second = await Visit(isFirst: false);
        Assert.Contains(second.Records, r => r.StatusDetail?.Contains("Flux is at work on it") == true);
        var json = ViewJson.Of(ReadAgain.View(server.Data), ViewJson.Types.ViewDocument);
        Schema.AssertValidView(json);
        Assert.Equal(
            [],
            Texts(JsonNode.Parse(json)!, "")
                .Where(t => t.Text.Contains("zq") && !IsNoSentence(t.Place, t.Text))
                .Select(t => $"{t.Place}: {t.Text}")
        );
    }

    /// <summary>A name in its frame, a text that we cannot split, the name of a row, and an id.</summary>
    private static bool IsNoSentence(string place, string text) =>
        place is "name" or "unsplit" or "what of a row"
        || place is "id" or "rows" or "leads_to" or "then" && Id().IsMatch(text);

    [GeneratedRegex("^(?:container|image|listener|process|service|site|socket|workload):", RegexOptions.None, 1000)]
    private static partial Regex Id();

    private static IEnumerable<(string Place, string Text)> Texts(JsonNode? node, string place) =>
        node switch
        {
            JsonObject o => o.SelectMany(p =>
                Texts(p.Value, p.Key == "what" && o.ContainsKey("leads_to") ? "what of a row" : p.Key)
            ),
            JsonArray a => a.SelectMany(item => Texts(item, place)),
            JsonValue v when v.TryGetValue(out string? text) => [(place, text)],
            _ => [],
        };

    /// <summary>What we say where a port has no program stands in the place of a name. A container can be called the same.</summary>
    [Theory]
    [InlineData("a port without a program")]
    [InlineData("what we take for the kernel")]
    [InlineData("a program with a name that we cannot read")]
    public async Task AContainerThatIsCalledLikeNoProgramIsAName(string name)
    {
        using var server = new SeenServer();
        await server.Answer(
            Assert.Single((await server.Visit(Ss(Tcp("")), Db(name))).Records, r => IsAt(r)),
            "intended"
        );
        var visit = await server.Visit(Ss(Tcp("")), Build.Docker());
        var now = Assert.Single(visit.Records, r => IsAt(r) && r.StatusId != FindingRecord.Gone);
        var said = NoteRenderer.MovedFrom(visit.Moved[now.FindingInfo.Uid][0], now, Print.WithMarks).ToList();
        Assert.Contains(said, s => Sentence.Read(s).Parts.Contains(SentencePart.Name(name)));

        static bool IsAt(FindingRecord r) => r.Unmapped.Ours.Evidence[0].Facts.GetValueOrDefault("port") == "5432";
    }
}
