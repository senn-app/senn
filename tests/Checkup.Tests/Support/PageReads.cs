using System.Text.Json;
using System.Text.Json.Nodes;
using Checkup.Notes;
using Checkup.Redact;

namespace Checkup.Tests.Support;

/// <summary>
/// What the page asks of a file beyond its schema, as portal/src/read.ts does. It refuses the whole file for one of these.
/// </summary>
internal static class PageReads
{
    /// <summary>How the page counts: an object with one text in it, as a name in a sentence is, counts as that text.</summary>
    public static int Values(JsonNode? value) =>
        value switch
        {
            JsonObject { Count: 1 } one
                when one.Single().Value is JsonValue text && text.GetValueKind() == JsonValueKind.String => 1,
            JsonObject several => 1 + several.Sum(p => Values(p.Value)),
            JsonArray list => 1 + list.Sum(Values),
            _ => 1,
        };

    public static void Whole(string json)
    {
        var view = JsonNode.Parse(json)!.AsObject();
        Assert.Equal(Values(view), ViewBuilder.ValuesIn(json));
        JsonObject[] questions = All(view["questions"]),
            findings = [.. questions, .. All(view["everything"])],
            groups = All(view["reach"]!["groups"]),
            rows = [.. groups.SelectMany(g => All(g["rows"]))],
            tiles = All(view["tiles"]);
        Once(findings.Select(f => Text(f["id"])));
        Once(rows.Select(r => Text(r["id"])));
        var onMap = rows.Select(r => Text(r["id"])).ToHashSet();
        Assert.All(findings, f =>
        {
            JsonObject[] parts = f["each"] is null ? [f] : All(f["each"]);
            Once(parts.Select(p => Text(p["id"])));
            Assert.All(parts, p =>
            {
                Once(Texts(p["rows"]));
                Assert.All(Texts(p["rows"]), row => Assert.Contains(row, onMap));
            });
            Assert.NotEmpty(f["says"]!.AsArray());
        });

        Assert.All(groups, g =>
        {
            string[] titles = [.. g["titles"]!.AsArray().Select(Json)],
                ofGroup = [.. g["not_read"]!.AsArray().Select(Json)];
            Once(titles);
            var at = All(g["rows"]).Select(r => r["title"]!.GetValue<int>()).ToList();
            Assert.Equal(at.Order(), at);
            Assert.Equal(at.Count == 0 ? [0] : Enumerable.Range(0, titles.Length), at.Count == 0 ? [0] : at.Distinct());
            Assert.True(at.Count > 0 || titles.Length == 1);
            Assert.All(All(g["rows"]), r =>
            {
                Assert.Empty(r["not_read"]!.AsArray().Select(Json).Intersect(ofGroup));
            });
        });

        var blind = view["could_not_see"]!.AsArray().Count + view["seen_in_part"]!.AsArray().Count;
        Assert.True(view["visit"]!["partly"] is null || view["seen_in_part"]!.AsArray().Count > 0);
        Assert.True(blind > 0 || groups.All(g => g["could_not_see"] is null));

        JsonObject Tile(string key) => tiles.Single(t => Text(t["key"]) == key);
        JsonObject[] Lines(string key) =>
            [.. Texts(Tile(key)["leads_to"]).Select(id => findings.Single(f => Text(f["id"]) == id))];
        static bool Has(JsonObject f, Func<JsonObject, bool> part) =>
            (f["each"] is null ? [f] : All(f["each"])).Any(part);
        Assert.Equal(questions.Where(q => Has(q, p => p["answer"] is null)), Lines("open_questions"));
        Assert.Equal(findings.Where(f => Has(f, p => p["answer"] is not null)), Lines("answered"));
        Assert.Equal(blind, Tile("could_not_see")["count"]!.GetValue<int>());
        Assert.All(tiles.Where(t => Text(t["key"]) != "could_not_see"), t =>
        {
            var lines = Lines(Text(t["key"]));
            Assert.Equal(lines.Count(l => l["not_checked"] is not null), t["not_checked"]!.GetValue<int>());
            Assert.True(t["count"] is null || t["count"]!.GetValue<int>() == lines.Length);
            string[] numbers = Text(t["key"]) == "since_last_visit" ? ["new", "gone"] : ["count"];
            Assert.All(numbers, n => Assert.True(t.ContainsKey(n), n));
            var hasBaseline = view["visit"]!["compared_with"] is not null;
            // Not known: then nothing was found, and the reason is there.
            if (numbers.Any(n => t[n] is null))
            {
                Assert.All(numbers, n => Assert.Null(t[n]));
                Assert.Empty(lines);
                Assert.True(t["could_not_see"] is not null || numbers.Length == 2 && !hasBaseline);
            }
        });

        // It has a number of its own: all of the list, or null with a reason.
        var ofChanges = Tile("since_last_visit");
        JsonObject[] unasked = All(view["changed_without_question"]);
        Assert.True(ofChanges.ContainsKey("without_question"));
        Assert.Equal(unasked.Length, ofChanges["without_question"]?.GetValue<int>() ?? 0);
        Assert.All(unasked, u =>
        {
            Once(Texts(u["rows"]));
            Assert.All(Texts(u["rows"]), row => Assert.Contains(row, onMap));
        });
        if (view["visit"]!["compared_with"] is null)
        {
            Assert.All(new[] { "new", "gone", "without_question" }, n => Assert.Null(ofChanges[n]));
        }
        else
        {
            Assert.True(ofChanges["without_question"] is not null || ofChanges["could_not_see"] is not null);
        }

        var changed = Lines("since_last_visit");
        Assert.All(changed, f => Assert.True(f["since"] is not null || f["not_checked"] is not null));
        Assert.All(findings.Where(f => f["since"] is not null), f => Assert.Contains(f, changed));
        Assert.True(view["visit"]!["compared_with"] is not null || findings.All(f => f["since"] is null));
        foreach (var word in new[] { "new", "gone" })
        {
            Assert.Equal(
                changed.Count(f => f["since"] is { } since && Text(since) == word),
                Tile("since_last_visit")[word]?.GetValue<int>() ?? 0
            );
        }

        // Two ids of the file with one short name: then the kind stands behind the name. With a very long name it is cut off,
        // and the page takes it from the id.
        static string Short(string id) =>
            id.StartsWith("workload:") && id.Split('/') is [var space, _, .., var app]
                ? $"{space["workload:".Length..]}/{app}"
                : id[(id.IndexOf(':') + 1)..];
        var twice = rows.SelectMany(r => Texts(r["leads_to"]).Append(Text(r["id"])))
            .Distinct()
            .GroupBy(Short)
            .Where(same => same.Count() > 1)
            .Select(same => same.Key)
            .ToHashSet();
        Assert.All(rows.Where(r => Text(r["id"]).StartsWith("workload:") && twice.Contains(Short(Text(r["id"])))), r =>
            Assert.Equal(
                PlainText.EverySign($"{Short(Text(r["id"]))} ({string.Join('/', Text(r["id"]).Split('/')[1..^1])})"),
                Text(r["what"])
            )
        );

        // The page takes the word of the tile for that of the rows.
        Assert.True(
            Tile("known_holes")["could_not_see"] is not null || rows.All(r => r["known_holes_not_checked"] is null)
        );

        // What it does not know about a target is there once, or the field is not there.
        Assert.All(rows.Where(r => r.ContainsKey("about_targets")), r =>
        {
            string[] said = [.. r["about_targets"]!.AsArray().Select(Json)];
            Assert.NotEmpty(said);
            Once(said);
        });

        // Every row with known holes has a finding that says so, unless one did not fit.
        var ofHoles = Lines("known_holes")
            .SelectMany(f => All(f["each"]))
            .SelectMany(p => Texts(p["rows"]))
            .ToHashSet();
        Assert.All(
            rows.Where(r =>
                r["known_holes"] is { } h && h["critical"]!.GetValue<int>() + h["high"]!.GetValue<int>() > 0
            ),
            r => Assert.True(ofHoles.Contains(Text(r["id"])) || view["left_out"]!.GetValue<int>() > 0, Text(r["id"]))
        );
        Assert.InRange(json.Length, 0, ViewBuilder.MostCharacters);
        Assert.InRange(ViewBuilder.ValuesIn(json), 0, ViewBuilder.MostValues);
    }

    private static JsonObject[] All(JsonNode? list) => [.. list!.AsArray().Select(o => o!.AsObject())];

    private static string[] Texts(JsonNode? list) => [.. (list?.AsArray() ?? []).Select(Text)];

    private static string Text(JsonNode? text) => text!.GetValue<string>();

    private static string Json(JsonNode? node) => node!.ToJsonString();

    private static void Once(IEnumerable<string> all) =>
        Assert.Empty(all.GroupBy(one => one).Where(same => same.Count() > 1).Select(same => same.Key));
}
