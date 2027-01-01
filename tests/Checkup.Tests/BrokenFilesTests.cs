using System.Text;
using System.Text.Json.Nodes;
using Checkup.Probes;
using Checkup.Reach;
using Checkup.Records;
using Checkup.Tests.Support;

namespace Checkup.Tests;

/// <summary>No content of one of our own files may end a visit. Each value in each file is broken in turn, and everything that reads it runs.</summary>
public class BrokenFilesTests
{
    private const string Port = MadeUpServer.Port;

    /// <summary>Half of a surrogate pair, as it stands in the file: it is valid JSON, and no text.</summary>
    private const string NoText = "\"\\ud800\"";

    // Every file was once tried with "", "x", "\u0000", -1, 1e400, [], {}, [null] and true as well. That takes minutes.
    public static TheoryData<string, string> Files =>
        new()
        {
            { "record", NoText },
            { "record", "null" },
            { "record", "9223372036854775807" },
            { "answer", NoText },
            { "mark", NoText },
            { "findings", NoText },
            { "observations", NoText },
            { "observations", "null" },
            { "reach", NoText },
            { "reach", "null" },
        };

    [Theory, MemberData(nameof(Files))]
    public async Task NoValueInAFileOfOursEndsAVisit(string which, string bad)
    {
        using var server = new MadeUpServer();
        await server.Weekly();
        await server.Answer(Port, "intended", "--why", "mine");
        await server.Weekly(MadeUpServer.AnotherProgram("nc")); // so the record has an answer, with what changed
        var file = which switch
        {
            "record" => Path.Combine(server.Data, "records", Port + ".json"),
            "answer" => Path.Combine(server.Data, "answers", Port + ".json"),
            "mark" => Path.Combine(server.Data, "weekly/last.json"),
            _ => Path.Combine(
                Directory.EnumerateDirectories(Path.Combine(server.Data, "visits")).Max(StringComparer.Ordinal)!,
                which + ".json"
            ),
        };
        var before = Snapshot(server.Data);
        var whole = File.ReadAllText(file);
        var ended = new List<string>();
        foreach (
            var (broken, isBlind) in Broken(whole, bad)
                // the others are like the first
                .Where(b => which != "findings" || !b.Where.StartsWith("$[") || b.Where.StartsWith("$[0]"))
                // What the last visit saw is only looked up when this one cannot read something.
                .SelectMany(b => which is "observations" or "reach" ? new[] { (b, false), (b, true) } : [(b, false)])
        )
        {
            Restore(server.Data, before);
            File.WriteAllText(file, broken.Text);
            try
            {
                if (which is "record" or "answer" or "observations" or "reach")
                {
                    await server.Visit(isBlind ? MadeUpServer.BlindToPorts() : null);
                }

                if (which is not ("observations" or "reach"))
                {
                    await server.Weekly();
                }

                if (which is "record" or "answer")
                {
                    Assert.Equal(0, (await AnswerCommandTests.Cli(server.Data, server.At, "answers")).Code);
                    Assert.InRange(
                        (await AnswerCommandTests.Cli(server.Data, server.At, "answer", Port, "wrong")).Code,
                        0,
                        2
                    );
                }
            }
            catch (Exception e)
            {
                ended.Add(
                    $"{broken.Where}{(isBlind ? ", ports not read" : "")}: {e.GetType().Name} {e.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains("Checkup."))}"
                );
            }
        }
        Assert.True(ended.Count == 0, string.Join("\n", ended));
    }

    /// <summary>The file is whole and still wrong: an entry of the map is not there, and its lines are. One entry after the other.</summary>
    [Fact]
    public async Task AMapWithoutOneOfItsEntriesEndsNoVisit()
    {
        var seen = FullServer.Seen();
        Observation[] shut =
        [
            .. seen.Select(o =>
                o.Data is WebState web
                    ? o with
                    {
                        Data = web with
                        {
                            Sites = [.. web.Sites.Skip(1)],
                            Unreadable = [.. web.Unreadable, "/etc/nginx/shut"],
                        },
                    }
                    : o
            ),
        ];
        using var server = new SeenServer();
        await server.Visit(seen);
        var before = Snapshot(server.Data);
        var file = before.Keys.Single(f => f.EndsWith("reach.json"));
        var whole = File.ReadAllText(file);
        var ended = new List<string>();
        for (var i = 0; i < JsonNode.Parse(whole)!["nodes"]!.AsArray().Count; i++)
        {
            Restore(server.Data, before);
            var map = JsonNode.Parse(whole)!;
            var id = map["nodes"]![i]!["id"]!.ToString();
            map["nodes"]!.AsArray().RemoveAt(i);
            File.WriteAllText(file, map.ToJsonString());
            try
            {
                await server.Visit(shut);
            }
            catch (Exception e)
            {
                ended.Add($"{id}: {e.GetType().Name}");
            }
        }

        Assert.True(ended.Count == 0, $"{ended.Count} ended: {string.Join("; ", ended)}");
    }

    /// <summary>At either end. Only the line between two entries that are there stays.</summary>
    [Fact]
    public void ALineOfTheMapThatLeadsToNoEntryIsDropped()
    {
        static Node Of(string id) => new(id, "container", id, null);
        static Edge Line(string from, string to) => new(from, to, "serves", "web", FixedClock.Now);
        var whole = Line("a", "b");
        var map = new ReachMap([Of("a"), Of("b")], [Line("gone", "b"), whole, Line("a", "gone")], []);
        Assert.Equal([whole], map.Mended().Edges);
    }

    /// <summary>Such a file is damaged and not from another version: it is counted, and written again when the finding is still there.</summary>
    [Theory]
    [InlineData("\"senn.record/v0\"", "\"\\ud800\"")]
    [InlineData("\"senn.record/v0\"", "\"senn.record/v1\\udc00\"")]
    [InlineData("\"senn.record/v0\"", "\"\u00ff\"")] // one byte that is no UTF-8
    [InlineData("\"senn\": {", "\"\\ud800\": {")]
    [InlineData("\"title\": \"", "\"title\": \"\\ud800")]
    [InlineData("\"process\": \"", "\"process\": \"\\ud800")]
    [InlineData("\"process\": \"", "\"\\ud800\": \"")]
    public async Task ATextThatIsNoneMakesTheRecordADamagedOne(string was, string isNow)
    {
        using var server = new MadeUpServer();
        await server.Visit();
        var file = Path.Combine(server.Data, "records", Port + ".json");
        var text = File.ReadAllText(file);
        was = text.Contains(was) ? was : was.Replace("\": ", "\":"); // however it is indented
        isNow = text.Contains("\": ") ? isNow : isNow.Replace("\": ", "\":");
        Assert.Contains(was, text);
        File.WriteAllBytes(file, Encoding.Latin1.GetBytes(text.Replace(was, isNow)));
        Assert.Equal(2, (await AnswerCommandTests.Cli(server.Data, server.At, "answer", Port, "intended")).Code);
        var note = await server.Visit();
        Assert.Contains("records from earlier visits: 1 could not be read", note);
        Assert.DoesNotContain("from another version", note);
        Assert.Equal(FindingRecord.New, server.Record(Port).StatusId);
        Assert.DoesNotContain("could not be read", await server.Visit());
    }

    private static Dictionary<string, byte[]> Snapshot(string data) =>
        Directory.EnumerateFiles(data, "*", SearchOption.AllDirectories).ToDictionary(f => f, File.ReadAllBytes);

    private static void Restore(string data, Dictionary<string, byte[]> before)
    {
        foreach (
            var file in Directory
                .EnumerateFiles(data, "*", SearchOption.AllDirectories)
                .Where(f => !before.ContainsKey(f))
        )
        {
            File.Delete(file);
        }

        foreach (
            var folder in Directory
                .EnumerateDirectories(Path.Combine(data, "visits"))
                .Where(d => !Directory.EnumerateFiles(d).Any())
        )
        {
            Directory.Delete(folder, true);
        }

        foreach (var (file, bytes) in before)
        {
            File.WriteAllBytes(file, bytes);
        }
    }

    /// <summary>The file once for each value in it, with that value broken, and once for each name in it.</summary>
    private static IEnumerable<(string Where, string Text)> Broken(string whole, string bad)
    {
        const string here = "HERE-IT-BREAKS";
        var count = Nodes(JsonNode.Parse(whole)!).Count();
        for (var i = 0; i < count; i++)
        {
            var root = JsonNode.Parse(whole)!;
            var node = Nodes(root).ElementAt(i);
            var where = node.GetPath();
            if (node == root)
            {
                yield return ("$", bad);
                continue;
            }
            var (parent, name) = (node.Parent, node.Parent is JsonObject ? node.GetPropertyName() : "");
            node.ReplaceWith(here);
            yield return (where, root.ToJsonString().Replace($"\"{here}\"", bad));
            if (parent is JsonObject o && bad.StartsWith('"'))
            {
                o.Remove(name);
                o[here] = Nodes(JsonNode.Parse(whole)!).ElementAt(i).DeepClone();
                yield return (where + " (name)", root.ToJsonString().Replace($"\"{here}\"", bad));
            }
        }
    }

    private static IEnumerable<JsonNode> Nodes(JsonNode node) =>
        new[] { node }.Concat(
            node switch
            {
                JsonObject o => o.Select(p => p.Value).OfType<JsonNode>().SelectMany(Nodes),
                JsonArray a => a.OfType<JsonNode>().SelectMany(Nodes),
                _ => [],
            }
        );
}
