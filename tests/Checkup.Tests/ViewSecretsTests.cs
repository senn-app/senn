using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Checkup.Json;
using Checkup.Notes;
using Checkup.Plugins.KnownHoles;
using Checkup.Probes;
using Checkup.Reach;
using Checkup.Redact;
using Checkup.Tests.Support;
using static Checkup.Tests.SamePortTests;

namespace Checkup.Tests;

/// <summary>
/// A name can be a secret, and then no field of the file has it. The ids need more care than a sentence: two things must
/// not become one, and one thing must have one id in every place.
/// </summary>
public partial class ViewSecretsTests
{
    /// <summary>40 signs after a colon pass for a commit, and in an id every name stands after one.</summary>
    private const string Hex = "0123456789abcdef0123456789abcdef01234567",
        Token = "ghp_abcdefghijklmnopqrstuvwxyz0123";

    /// <summary>The page writes the sign in the middle as a code, and whoever reads it puts the token together again.</summary>
    private static readonly string Split = Token.Insert(10, "\u200b");

    public static TheoryData<string, string> Secrets =>
        new()
        {
            { Hex, Hex[8..] },
            { Token, "mnopqrstuvwxyz0123" },
            { Split, "mnopqrstuvwxyz0123" },
            { "Zx81kQ0pLm27vBn3RtY5uI9oPa6sDf4G", "vBn3RtY5uI9oPa6s" },
            { "db_password=Tr0ub4dor", "Tr0ub4dor" },
        };

    /// <summary>In every place of a file that can have a name, on two visits and with an answer in between.</summary>
    [Theory]
    [MemberData(nameof(Secrets))]
    public async Task NoFieldHasASecret(string secret, string part)
    {
        using var server = new SeenServer();
        var first = await server.Visit(Seen(""));
        foreach (var asked in first.Records.Where(NoteRenderer.IsToDecide))
        {
            await server.Answer(asked, "intended", "because " + secret);
        }

        await server.Visit(Seen("2"));
        var view = ReadAgain.View(server.Data);
        var json = ViewJson.Of(view, ViewJson.Types.ViewDocument);
        Schema.AssertValidView(json);
        Assert.DoesNotContain(part, Regex.Replace(json, @"\\u[0-9a-f]{4}", ""));
        Assert.Contains(Scrubber.Mark, json);

        IEnumerable<Observation>[] Seen(string more) =>
            [
                Ss(Tcp(secret + more, 9100), Tcp("nginx", 443), new Listener("tcp", "0.0.0.0", 9300, secret, "nc", 0)),
                Build.Docker(
                    Build.Container(secret, user: "root", published: [new PortBinding("0.0.0.0", 9200, 80, "tcp")]) with
                    {
                        Image = secret + more,
                        ImageDigest = "sha256:1" + more,
                    },
                    Build.Container("db" + more, project: secret, user: "root")
                ),
                Build.Holes(Build.HolesIn(secret, criticalFix: 1, highFix: 2) with { Image = secret + more }),
                Build.Kube(
                    Build.Workload(Build.Healthy) with
                    {
                        Namespace = "web",
                        Name = secret,
                        HostNetwork = true,
                    },
                    // Elsewhere: a kind can be cleaned so that the name behind it goes too, and then reads like the one above.
                    Build.Workload(Build.Healthy) with
                    {
                        Namespace = "apps",
                        Name = "shop",
                    },
                    Build.Workload(Build.Healthy) with
                    {
                        Namespace = "apps",
                        Name = "shop",
                        Kind = secret,
                    }
                ),
                Build.Basics(
                    units: [secret + more + ".service"],
                    files: [Build.File($"/srv/{secret}/.env", UnixFileMode.OtherRead, everyone: true)]
                ),
                [
                    Build.Seen(
                        "web",
                        new WebState(
                            "www-data",
                            [new Site([secret], ["443 ssl"], ["unix:/run/" + secret], false, "/etc/nginx/x")],
                            [],
                            [secret]
                        )
                    ),
                ],
            ];
    }

    private static ViewReachPart Reach(params IEnumerable<Observation>[] parts)
    {
        Observation[] seen = [.. parts.SelectMany(p => p)];
        return new ViewReach(ReachBuilder.Build(seen), seen).Part;
    }

    private static Observation[] Sites(params string[] names) =>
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

    /// <summary>
    /// They stay as many as there are, each reads well, and one that is really called like the second one keeps its name,
    /// wherever it stands in the list.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SitesWithSecretsStayApartAlsoFromOneThatReadsLikeThem(bool isLast)
    {
        const string really = "[removed] (2)";
        string[] secrets = [Hex, new string([.. Hex.Reverse()])];
        var rows = Reach(Sites(isLast ? [.. secrets, really] : [really, .. secrets])).Groups.SelectMany(g => g.Rows);
        var ids = rows.Where(r => r.Id.StartsWith("site:")).ToDictionary(r => r.Id, r => r.What);
        Assert.Equal(["site:[removed]", "site:[removed] (2)", "site:[removed] (3)"], ids.Keys.Order());
        Assert.Equal(really, ids["site:[removed] (2)"]);
    }

    /// <summary>What a port leads to has the id that it has as a row of its own.</summary>
    [Fact]
    public void OneThingHasOneIdInEveryPlace()
    {
        PortBinding At(int port) => new("0.0.0.0", port, 80, "tcp");
        var other = new string([.. Hex.Reverse()]);
        var reach = Reach(
            Build.Docker(
                Build.Container(Hex, published: [At(9200), At(9201)]),
                Build.Container(other, published: [At(9202)])
            )
        );
        string Of(int port) =>
            Assert.Single(reach.Groups.SelectMany(g => g.Rows).Single(r => r.Port?.Number == port).LeadsTo);
        Assert.Equal(Of(9200), Of(9201));
        Assert.Equal(["container:[removed]", "container:[removed] (2)"], new[] { Of(9200), Of(9202) }.Order());
    }

    /// <summary>What goes out is cleaned once more, and there no id may change: two of them could become one.</summary>
    [Theory]
    [InlineData("container:a@b.example.org")]
    [InlineData("container:bob:Tr0ub4dor@b.example.org")]
    [InlineData("process:token=x")]
    [InlineData("site:" + Hex)]
    public void AnIdStaysTheSameOnItsWayOut(string id)
    {
        var ids = new ThingIds([]);
        var (one, same, next) = (ids.Of(id), ids.Of(id), ids.Of(id + "\u200b"));
        Assert.Equal(one, same);
        Assert.NotEqual(one, next);
        Assert.All([one, next], i => Assert.Equal(i, PlainText.Clean(i)));
    }

    /// <summary>
    /// No name that Kubernetes or DNS allows has 400 signs. A longer one is cut in an id, and the page shows no more of it.
    /// The part behind the cut has to tell two of them apart, and is the same at every visit.
    /// </summary>
    [Fact]
    public void ALongNameIsCutInItsIdAndStaysOneThing()
    {
        var alike = new string('x', 399);
        var ids = new ThingIds([$"container:{alike}abc", $"container:{alike}abd", $"container:{alike}a"]);
        Assert.Equal($"container:{alike}a", ids.Of($"container:{alike}a"));
        var (one, two) = (ids.Of($"container:{alike}abc"), ids.Of($"container:{alike}abd"));
        Assert.NotEqual(one, two);
        // printf %s "$name" | sha256sum | cut -c 1-32
        Assert.Equal($"container:{alike[..365]}…551b9636-cc776c30-c27f4470-a7bdb666", one);
        Assert.Equal(two, new ThingIds([]).Of($"container:{alike}abd"));
        Assert.All([one, two], i => Assert.Equal(i, PlainText.Clean(i)));
    }

    /// <summary>
    /// Whoever sees the short form of a name can give it to something else. It is longer than a name may be, so it gets a
    /// hash of its own, and which of the two we meet first changes nothing.
    /// </summary>
    [Fact]
    public void ANameThatLooksLikeAShortFormDoesNotTakeItsPlace()
    {
        var real = "container:" + new string('x', 500);
        var shown = new ThingIds([]).Of(real);
        Assert.Equal(401, shown["container:".Length..].EnumerateRunes().Count());
        foreach (var map in new string[][] { [real, shown], [shown, real] })
        {
            var ids = new ThingIds(map);
            var other = ids.Of(shown);
            Assert.Equal(shown, ids.Of(real));
            Assert.NotEqual(shown, other);
            Assert.DoesNotContain("(2)", other);
        }
    }

    /// <summary>The page reads the namespace, the kind and the name out of the id of an app.</summary>
    [Fact]
    public void EachPartOfAnAppIsCutByItself()
    {
        var (name, kind) = (new string('x', 500), "Made/" + new string('k', 500));
        var ids = new ThingIds([]);
        var cut = ids.Of("container:" + name)["container:".Length..];
        Assert.NotEqual(name, cut);
        Assert.Equal($"workload:web/Deployment/{cut}", ids.Of($"workload:web/Deployment/{name}"));
        Assert.Equal($"workload:web/StatefulSet/{cut}", ids.Of($"workload:web/StatefulSet/{name}"));
        Assert.Equal($"workload:{cut}/Job/shop", ids.Of($"workload:{name}/Job/shop"));
        var made = ids.Of("container:" + kind)["container:".Length..];
        Assert.Equal($"workload:web/{made}/shop", ids.Of($"workload:web/{kind}/shop"));
        // Together they are longer than 400, and none of them is.
        var whole = $"workload:{new string('n', 300)}/Deployment/{new string('x', 300)}";
        Assert.Equal(whole, ids.Of(whole));
    }

    /// <summary>A sign above U+FFFF is two chars and counts as one. Half of it would be no text.</summary>
    [Fact]
    public void SignsAreCountedAndNotCutInHalf()
    {
        const string sign = "\U0001F600";
        var ids = new ThingIds([]);
        var fits = "container:" + string.Concat(Enumerable.Repeat(sign, 400));
        Assert.Equal(fits, ids.Of(fits));
        var kept = "container:" + string.Concat(Enumerable.Repeat(sign, 365));
        Assert.StartsWith(kept + "…", ids.Of(fits + "x"));
    }

    /// <summary>The page knows a shortened name by exactly this shape. Nobody changes it here alone.</summary>
    [Theory]
    [InlineData(500, "")]
    [InlineData(355, " password=hunter2hunter2 ")]
    [InlineData(350, " password=hunter2hunter2 ")]
    [InlineData(362, " password=hunter2hunter2 ")]
    [InlineData(357, " --token hunter2hunter2 ")]
    [InlineData(360, "\n\U0001F600\U0001F600\U0001F600\U0001F600\U0001F600")]
    public void AShortFormHasOneShape(int before, string then)
    {
        var name = new string('x', before) + then + new string('y', 300);
        foreach (var kind in new[] { "container:", "workload:web/Deployment/" })
        {
            var id = new ThingIds([]).Of(kind + name);
            Assert.StartsWith(kind, id);
            var cut = id[kind.Length..];
            Assert.Matches(ShortForm(), cut);
            Assert.Equal(401, cut.EnumerateRunes().Count());
            Assert.DoesNotContain("hunter2", id);
            Assert.Equal(id, PlainText.Clean(id));
        }
    }

    [GeneratedRegex(@"\A[\s\S]+…[0-9a-f]{8}(?:-[0-9a-f]{8}){3}\z", RegexOptions.None, 1000)]
    private static partial Regex ShortForm();

    /// <summary>A hash of the whole name would let somebody guess a short secret in it. So it is one of what the file may show.</summary>
    [Fact]
    public void ALongNameGivesNothingAwayOfItsSecret()
    {
        string Name(string secret) => $"container:{new string('x', 300)} password={secret} {new string('y', 300)}";
        var (one, two) = (new ThingIds([]).Of(Name("Tr0ub4dor")), new ThingIds([]).Of(Name("hunter2hunter2")));
        Assert.Equal(one, two);
        var ids = new ThingIds([]);
        Assert.NotEqual(ids.Of(Name("Tr0ub4dor")), ids.Of(Name("hunter2hunter2")));
    }

    /// <summary>As a row, behind a port, and at the finding that is about it.</summary>
    [Fact]
    public async Task ALongNameHasOneIdInTheWholeFile()
    {
        using var server = new SeenServer();
        await ViewFilesTests.Names(server);
        var file = (await ViewCommandTests.View(server.Data)).Out;
        var ids = LongIds().Matches(file).Select(m => m.Value).ToList();
        Assert.NotEmpty(ids);
        Assert.All(ids, id => Assert.InRange(id.Length, 401, 450));
        Assert.True(ids.Count > ids.Distinct().Count(), "no id is there twice");
    }

    [GeneratedRegex(
        "(?<=\")(?:container|workload|process|listener|site):[^\"]*very-long-x[^\"]*",
        RegexOptions.None,
        1000
    )]
    private static partial Regex LongIds();

    [Theory]
    [InlineData("shop", "shop")]
    [InlineData("a\u200bb  c", "a\u200bb  c")]
    [InlineData(" (Deployment) ", " (Deployment) ")]
    [InlineData("for ghp_abcdef\u200bghijklmnopqrstuvwxyz0123. It", "for [removed]. It")]
    public void ATextKeepsItsSignsUnlessTheyHideASecret(string text, string clean) =>
        Assert.Equal(clean, PlainText.Clean(text));

    // ---- a name in our own words ----

    /// <summary>Every sentence of a plugin with a place for a name, as a gap has it that forgot to say whose name it is.</summary>
    [Fact]
    public void ANameThatNoGapClaimsMakesTheSentenceUnsplit()
    {
        string[] slots = ["{name}", "{names}", "{images}"];
        var keys = Wording
            .All.Where(w => w.Key.StartsWith("plugin.known-holes.") && slots.Any(w.Value.Contains))
            .Select(w => w.Key["plugin.known-holes.".Length..])
            .ToList();
        Assert.True(keys.Count >= 4, string.Join(' ', keys));
        Assert.All(keys, key =>
        {
            var text = KnownHoles.Say(
                key,
                ("name", "shop"),
                ("names", "shop"),
                ("images", KnownHoles.Say("image", ("name", "shop"))),
                ("count", "2")
            );
            Assert.True(Sentence.Read(ProbeWords.Marked(text)).IsUnsplit, text);
            Assert.Contains(SentencePart.Name("shop"), Sentence.Read(ProbeWords.Marked(text, ["docker/shop"])).Parts);
        });
        // The others have no name in them, and stay ours.
        Assert.All(["hidden", "cluster", "java", "no_updates.why"], key =>
            Assert.False(Sentence.Read(ProbeWords.Marked(KnownHoles.Say(key))).IsUnsplit, key)
        );
    }
}
