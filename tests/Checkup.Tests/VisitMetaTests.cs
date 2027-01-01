using System.Text.Json.Nodes;
using Checkup.Answers;
using Checkup.Notes;
using Checkup.Plugins;
using Checkup.Probes;
using Checkup.Records;
using Checkup.Rules;
using Checkup.Run;
using Checkup.Tests.Support;

namespace Checkup.Tests;

/// <summary>visit.json: what the note of a visit rests on and no other file of the visit says.</summary>
public class VisitMetaTests
{
    private const UnixFileMode OwnerFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private static string LastFolder(string data) =>
        Directory.EnumerateDirectories(Path.Combine(data, "visits")).Max(StringComparer.Ordinal)!;

    private static string FileOf(string data) => Path.Combine(LastFolder(data), "visit.json");

    private static LastVisitIs StateOf(string data) => new RecordStore(data).ReadLastVisit().Is;

    [Fact]
    public async Task SaveVisitWritesVisitJsonWithOwnerOnlyPermissions()
    {
        using var server = new MadeUpServer();
        await server.Visit();
        Assert.Equal(OwnerFile, File.GetUnixFileMode(FileOf(server.Data)));
        var visit = ReadAgain.Last(server.Data);
        Assert.Equal(
            ("testhost", true, null, false, server.At),
            (visit.Host, visit.First, visit.ComparedWith, visit.AsRoot, visit.At)
        );
    }

    [Fact]
    public async Task ItSaysWhoLooked()
    {
        using var server = new MadeUpServer { AsRoot = true };
        await server.Visit();
        Assert.True(ReadAgain.Last(server.Data).AsRoot);
    }

    [Fact]
    public async Task SecondCheckupAndWeeklyRecordComparedWith()
    {
        using var server = new MadeUpServer();
        await server.Weekly();
        var first = server.At;
        Assert.Null(ReadAgain.Last(server.Data).ComparedWith);
        await server.Visit();
        Assert.Equal(new ComparedBaseline("visit", first), ReadAgain.Last(server.Data).ComparedWith);
        await server.Weekly();
        Assert.Equal(
            new ComparedBaseline("weekly_note", first) { Folder = CheckupCommand.IdOf(first) },
            ReadAgain.Last(server.Data).ComparedWith
        );
        await server.Visit();
        Assert.Equal(new ComparedBaseline("visit", server.At.AddHours(-1)), ReadAgain.Last(server.Data).ComparedWith);
    }

    /// <summary>The weekly note has nothing to count from then, and the visit before is not what it counts from.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("{")]
    [InlineData("{ \"at\": \"2099-01-01T00:00:00+00:00\", \"visit\": \"x\" }")]
    public async Task AWeeklyNoteThatCountsFromNothingComparesWithNothing(string? mark)
    {
        using var server = new MadeUpServer();
        await server.Visit();
        if (mark is not null)
        {
            Directory.CreateDirectory(Path.Combine(server.Data, "weekly"));
            File.WriteAllText(Path.Combine(server.Data, "weekly/last.json"), mark);
        }

        await server.Weekly();
        Assert.Null(ReadAgain.Last(server.Data).ComparedWith);
    }

    private static OpenPath Open(string? page, string? command = null) =>
        new("/srv/my list", "plugin.open_itself")
        {
            Place = new("/srv/my list", true, OnlyOurs.Changer.Group, "staff", true, command)
            {
                Kind = OpenKind.Lists,
                Page = page,
                IsForAll = true,
                IsOfNoAccountHere = true,
            },
        };

    private static LastVisitIs Save(string data, OpenPath open)
    {
        var visit = Build.Visit(
            CheckupCommand.IdOf(Build.Now),
            Build.Record("R-REACH-02", "tcp/0.0.0.0/1", "host.listeners")
        );
        new RecordStore(data).SaveVisit(
            visit with
            {
                OpenPlugins = new Dictionary<string, OpenPath> { ["mine"] = open },
            }
        );
        return StateOf(data);
    }

    /// <summary>Somebody would paste it. So no file keeps one, and one that somebody wrote into the file is not read.</summary>
    [Fact]
    public void NoCommandComesBack()
    {
        const string command = "chmod go-w /srv/my-list";
        using var tree = new TempTree();
        Assert.Equal(LastVisitIs.Whole, Save(tree.Root, Open(null, command)));
        var file = FileOf(tree.Root);
        var text = File.ReadAllText(file);
        Assert.DoesNotContain("chmod", text);
        var meta = JsonNode.Parse(text)!;
        meta["open_plugins"]!["mine"]!["place"]!["command"] = command;
        File.WriteAllText(file, meta.ToJsonString());
        Assert.Null(ReadAgain.Last(tree.Root).OpenPlugins["mine"].Place!.Command);
    }

    /// <summary>The page stands in a sentence of ours: "The page docs/known-holes.md of Senn has the commands."</summary>
    [Theory]
    [InlineData(null, true)]
    [InlineData("docs/known-holes.md", true)]
    [InlineData("docs/known-holes.md\n", false)]
    [InlineData("https://example.org/docs/a.md", false)]
    [InlineData("docs/../../x.md", false)]
    [InlineData("", false)]
    public void OnlyAPageOfOursComesBack(string? page, bool isOurs)
    {
        using var tree = new TempTree();
        Assert.Equal(isOurs ? LastVisitIs.Whole : LastVisitIs.Damaged, Save(tree.Root, Open(page)));
        if (isOurs)
        {
            Assert.Equal(Open(page), ReadAgain.Last(tree.Root).OpenPlugins["mine"]);
        }
    }

    /// <summary>Two visits of one moment have two folders, and only the first has the name of the moment.</summary>
    [Fact]
    public async Task AWeeklyNoteOfTheSameMomentAsAnotherVisitIsFound()
    {
        using var server = new MadeUpServer();
        await server.Weekly();
        var first = LastFolder(server.Data);
        await server.Weekly();
        // As if the second one had begun in the millisecond of the first.
        var mark = new RecordStore(server.Data).LoadWeeklyMark()!;
        var last = Path.Combine(server.Data, "weekly/last.json");
        File.WriteAllText(
            last,
            File.ReadAllText(last)
                .Replace(
                    mark.At.ToString("yyyy-MM-dd'T'HH:mm:ss"),
                    server.At.AddHours(-1).ToString("yyyy-MM-dd'T'HH:mm:ss")
                )
        );
        Assert.NotEqual(mark.At, new RecordStore(server.Data).LoadWeeklyMark()!.At);
        await server.Weekly();
        var again = ReadAgain.Last(server.Data);
        Assert.Equal((server.At.AddHours(-2), mark.Visit), (again.ComparedWith!.At, again.ComparedWith.Folder));
        Assert.NotEqual(Path.GetFileName(first), mark.Visit);
        Assert.Equal(2, again.SinceWeekly!.Visits.Count);
    }

    /// <summary>Each field with something in it, also those that a made-up server seldom has.</summary>
    [Fact]
    public void AllThatNoOtherFileSaysComesBack()
    {
        using var tree = new TempTree();
        var store = new RecordStore(tree.Root);
        var reply = new Reply(
            "0123456789abcdef",
            ReplyValue.Intended,
            Build.Now,
            "why not",
            "R-REACH-02",
            "tcp/0.0.0.0/1",
            new(3, null, new Dictionary<string, string> { ["process"] = "nc" })
        );
        var plain = Build.Record("R-REACH-02", "tcp/0.0.0.0/1", "host.listeners");
        var ours = plain.Unmapped.Ours;
        var asked = plain with
        {
            Unmapped = new(
                ours with
                {
                    TookOver = true,
                    ReachMissing = [("web", "/etc/nginx/a")],
                    Answer = new Answer(ReplyValue.Wrong, Build.Now, null, false, Answer.SeverityRose)
                    {
                        Changes = [new Change("process", "nc", "postgres", true, false)],
                        PortsThen = "port 45123 (udp)",
                        ProgramUnseen = true,
                        WayInSince = true,
                    },
                }
            ),
        };
        var visit = Build.Visit(Build.Now.UtcDateTime.ToString("yyyyMMdd'T'HHmmss.fff'Z'"), asked) with
        {
            AsRoot = true,
            DamagedRecords = 1,
            OtherVersions = 2,
            DamagedReplies = 3,
            LastVisitUnread = true,
            LeftReplies = 4,
            UnusablePlugins = "plugin.unusable_damaged",
            OpenPlugins = new Dictionary<string, OpenPath>
            {
                ["hello"] = new("/srv/list", "plugin.open_link"),
                ["mine"] = Open("docs/known-holes.md"),
            },
            MorePorts = [("ngrok", 1, 3)],
            Moved = new Dictionary<string, IReadOnlyList<Reply>> { [plain.FindingInfo.Uid] = [reply] },
            TopLines = ["At the top."],
            LastLines = ["At the end."],
            ComparedWith = new("visit", Build.Now.AddDays(-1)),
            Observations =
            [
                new Observation("kube", Sight.Seen, null, null, Build.Now, null)
                {
                    Gaps = [new Gap("a", "told"), new Gap("b", "not told") { OnlyKeeps = true }],
                },
            ],
            Reach = new(
                [
                    new("site:a", "site", "a", Reach.Zone.ThisServer) { ContainerDoors = ["172.17.0.1:80"] },
                    new("workload:b", "workload", "b", Reach.Zone.ContainersOnly) { Done = true },
                ],
                [],
                []
            ),
        };
        Assert.True(Wording.All.ContainsKey(visit.UnusablePlugins!), "the test names no key of ours");
        store.SaveVisit(visit);

        var again = ReadAgain.Last(tree.Root);
        Assert.Equivalent(
            new
            {
                visit.Host,
                visit.At,
                visit.First,
                visit.AsRoot,
                visit.DamagedRecords,
                visit.OtherVersions,
                visit.DamagedReplies,
                visit.LastVisitUnread,
                visit.LeftReplies,
                visit.UnusablePlugins,
                visit.OpenPlugins,
                visit.TopLines,
                visit.LastLines,
                visit.ComparedWith,
                visit.Moved,
            },
            again
        );
        Assert.Equal(visit.MorePorts, again.MorePorts);
        var its = Assert.Single(again.Records).Unmapped.Ours;
        Assert.True(its.TookOver);
        Assert.Equal([("web", "/etc/nginx/a")], its.ReachMissing);
        Assert.Equal(asked.Unmapped.Ours.Answer!.Changes, its.Answer!.Changes);
        Assert.Equal(
            ("port 45123 (udp)", true, true),
            (its.Answer.PortsThen, its.Answer.ProgramUnseen, its.Answer.WayInSince)
        );
        Assert.Equal(["a"], Assert.Single(again.Observations).ToldGaps.Select(g => g.What));
        Assert.Equal(["172.17.0.1:80"], again.Reach.Nodes[0].ContainerDoors);
        Assert.True(again.Reach.Nodes[1].Done);
    }

    [Fact]
    public async Task ReadOnlyLoadersWorkOnNonWritableDataFolder()
    {
        using var server = new MadeUpServer();
        await server.Visit();
        await server.Answer(MadeUpServer.Port, "intended", "--why", "it is so");
        await server.Visit();
        await server.Answer(MadeUpServer.Port, "clear");
        var folders = Directory
            .EnumerateDirectories(server.Data, "*", SearchOption.AllDirectories)
            .Append(server.Data)
            .ToList();
        var before = Snapshot(server.Data);
        void Close(UnixFileMode mode) => folders.ForEach(f => File.SetUnixFileMode(f, mode));
        Close(UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            var store = new RecordStore(server.Data);
            var (state, visit) = store.ReadLastVisit();
            Assert.Equal(LastVisitIs.Whole, state);
            Assert.NotEmpty(visit!.Records);
            Assert.Empty(store.LoadReplies());
            Assert.NotEmpty(store.PutAway().Replies);
        }
        finally
        {
            Close((UnixFileMode)0b111_000_000);
        }

        Assert.Equal(before, Snapshot(server.Data));
    }

    internal static List<(string, DateTime, long)> Snapshot(string data) =>
        [
            .. Directory
                .EnumerateFiles(data, "*", SearchOption.AllDirectories)
                .Order(StringComparer.Ordinal)
                .Select(f => (f, File.GetLastWriteTimeUtc(f), new FileInfo(f).Length)),
        ];

    [Fact]
    public async Task NoVisitIsNoVisit()
    {
        using var tree = new TempTree();
        Assert.Equal(LastVisitIs.Missing, StateOf(tree.Root));
        Assert.Equal(LastVisitIs.Missing, StateOf(Path.Combine(tree.Root, "nothing/here")));
        Assert.False(Directory.Exists(Path.Combine(tree.Root, "nothing")));
        using var server = new MadeUpServer();
        await server.Visit();
        Assert.Equal(LastVisitIs.Whole, StateOf(server.Data));
    }

    /// <summary>It is never guessed what such a visit would have said.</summary>
    [Fact]
    public async Task AVisitOfAnotherVersionIsNotGuessed()
    {
        using var server = new MadeUpServer();
        await server.Visit();
        await server.Visit();
        var file = FileOf(server.Data);
        var text = File.ReadAllText(file);
        File.Delete(file);
        Assert.Equal(LastVisitIs.FromAnotherVersion, StateOf(server.Data));
        File.WriteAllText(file, text.Replace("senn.visit/v0", "senn.visit/v9"));
        Assert.Equal(LastVisitIs.FromAnotherVersion, StateOf(server.Data));
    }

    /// <summary>No file of ours can tell two such names apart. That is no damage: every check-up would end with it.</summary>
    [Fact]
    public async Task TwoNamesThatDifferOnlyInASecretAreNoDamage()
    {
        string[] names = ["ghp_0123456789abcdefghij0123456789abcdef", "ghp_9876543210abcdefghij0123456789abcdef"];
        using var server = new SeenServer();
        await server.Visit(
            Build.Docker([.. names.Select(n => Build.Container(n, user: "root"))]),
            Build.Holes([.. names.Select(n => Build.HolesIn(n, criticalFix: 1))]),
            [
                Build.Seen(
                    "web",
                    new WebState(
                        "www-data",
                        [.. names.Select(n => new Site([n + ".example.org"], ["443 ssl"], ["127.0.0.1:1"], true, n))],
                        [],
                        []
                    )
                ),
            ]
        );
        Assert.Equal(LastVisitIs.Whole, StateOf(server.Data));
        var file = Path.Combine(LastFolder(server.Data), "reach.json");
        var reach = JsonNode.Parse(File.ReadAllText(file))!;
        var nodes = reach["nodes"]!.AsArray();
        Assert.Equal(2, nodes.Count(n => (string?)n!["id"] == "container:[removed]"));
        // Any other thing that stands there twice is.
        nodes.Add(JsonNode.Parse("""{ "id": "site:a", "kind": "site", "name": "a", "zone": "anywhere" }"""));
        nodes.Add(JsonNode.Parse("""{ "id": "site:a", "kind": "site", "name": "a", "zone": "anywhere" }"""));
        File.WriteAllText(file, reach.ToJsonString());
        Assert.Equal(LastVisitIs.Damaged, StateOf(server.Data));
    }

    [Theory]
    [InlineData("visit.json", "")]
    [InlineData("visit.json", "{")]
    [InlineData("visit.json", "[]")]
    [InlineData("visit.json", "null")]
    [InlineData("visit.json", "{ \"format\": 7 }")]
    [InlineData("visit.json", "{ \"format\": \"senn.visit/v0\" }")]
    [InlineData("findings.json", "{")]
    [InlineData("findings.json", "[null]")]
    [InlineData("observations.json", "{")]
    [InlineData("observations.json", "[null]")]
    [InlineData("reach.json", "[]")]
    [InlineData("reach.json", null)]
    [InlineData("reach.json", "{ \"nodes\": [null], \"edges\": [], \"caveats\": [] }")]
    public async Task ADamagedVisitSaysSo(string name, string? text)
    {
        using var server = new MadeUpServer();
        await server.Visit();
        var file = Path.Combine(LastFolder(server.Data), name);
        if (text is null)
        {
            File.Delete(file);
        }
        else
        {
            File.WriteAllText(file, text);
        }

        Assert.Equal(LastVisitIs.Damaged, StateOf(server.Data));
    }

    /// <summary>What stands in it becomes sentences. A key that is none of ours would end the program with an error.</summary>
    [Theory]
    [InlineData("host", "null")]
    [InlineData("host", "\"\"")]
    [InlineData("id", "\"20300305T170000.000Z.\"")]
    [InlineData("unusable_plugins", "\"no.such.key\"")]
    [InlineData("open_plugins", "{ \"a\": { \"path\": \"/x\", \"why\": \"no.such.key\" } }")]
    [InlineData("open_plugins", "{ \"a\": null }")]
    [InlineData("compared_with", "{ \"kind\": \"month\", \"at\": \"2030-01-01T00:00:00+00:00\" }")]
    [InlineData("top_lines", "[null]")]
    [InlineData("last_lines", "null")]
    [InlineData("more_ports", "[null]")]
    [InlineData("moved", "{ \"0123456789abcdef\": [] }")]
    [InlineData("moved", "{ \"0123456789abcdef\": [null] }")]
    [InlineData("stayed", "null")]
    [InlineData("stayed", "{ \"0123456789abcdef\": null }")]
    [InlineData("findings", "{ \"0123456789abcdef\": null }")]
    [InlineData("nodes", "{ \"site:a\": { \"container_doors\": null, \"done\": false } }")]
    [InlineData("quiet_gaps", "{ \"kube\": null }")]
    public async Task ChangedByHandItIsDamaged(string field, string value)
    {
        using var server = new MadeUpServer();
        await server.Visit();
        var file = FileOf(server.Data);
        var meta = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
        Assert.True(meta.ContainsKey(field), field);
        meta[field] = JsonNode.Parse(value);
        File.WriteAllText(file, meta.ToJsonString());
        Assert.Equal(LastVisitIs.Damaged, StateOf(server.Data));
    }

    /// <summary>A second save of the note comes with what the note says now, so the two never say different things.</summary>
    [Fact]
    public void WhatThePluginsSaidAfterTheVisitIsKeptWithTheNote()
    {
        using var tree = new TempTree();
        var store = new RecordStore(tree.Root);
        var visit = Build.Visit(Build.Now.UtcDateTime.ToString("yyyyMMdd'T'HHmmss.fff'Z'"));
        store.SaveVisit(visit);
        store.SaveNote(visit with { LastLines = ["One more thing."] });
        Assert.Equal(["One more thing."], ReadAgain.Last(tree.Root).LastLines);
    }
}
