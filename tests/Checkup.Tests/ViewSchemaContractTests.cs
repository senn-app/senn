using System.Text.Json.Nodes;
using Checkup.Tests.Support;

namespace Checkup.Tests;

/// <summary>
/// The format that Senn writes and the page reads: schema/view.v0.schema.json. The made-up files here show all that may
/// stand in it. The page holds its own examples with its own checks, and here they are held against the same schema.
/// </summary>
public class ViewSchemaContractTests
{
    private static JsonNode Full() => JsonNode.Parse(Fixture.Text("view/full.json"))!;

    [Theory]
    [InlineData("full")]
    [InlineData("least")]
    public void OurMadeUpFilesFit(string name)
    {
        var file = Fixture.Text($"view/{name}.json");

        Schema.AssertValidView(file);
        PageReads.Whole(file);
    }

    /// <summary>
    /// They count from the day on which the page knows the newest field that was agreed. Its types say whether it does, so
    /// nobody has to remember to switch this test on.
    /// </summary>
    [Fact]
    public void PortalExamplesMatchViewSchema()
    {
        var portal = Path.Combine(ChangesTests.Repo(), "portal");
        string[] files =
        [
            .. Directory.EnumerateFiles(Path.Combine(portal, "data"), "*.json"),
            .. Directory.EnumerateFiles(Path.Combine(portal, "test/data"), "*.json"),
        ];
        Assert.True(files.Length >= 8, $"only {files.Length} examples");
        Assert.All(files, f => Assert.Null(Schema.CheckView(File.ReadAllText(f))));
    }

    /// <summary>Each of these is one step away from a right file, and says what a reader must never get.</summary>
    public static TheoryData<string, string, string?> Wrong =>
        new()
        {
            { "a field that nobody knows", "extra", "1" },
            { "another format", "format", "\"senn.view/v1\"" },
            { "no word about what was seen in part", "visit.partly", null },
            { "no list of what was seen in part", "seen_in_part", null },
            { "no list of the answers that this Senn takes", "answers", null },
            { "an answer that nobody knows", "answers", "[\"maybe\"]" },
            { "a server without a name", "server", "\"\"" },
            { "a day that is none", "visit.at", "\"5 March 2030\"" },
            { "a severity that nobody knows", "questions.0.severity", "\"huge\"" },
            { "a kind that nobody knows", "questions.0.kind", "\"other\"" },
            { "somebody else who decides", "questions.0.decides", "\"machine\"" },
            { "a finding without a heading", "questions.0.says", "[]" },
            { "an empty sentence", "questions.0.says.1", "\" \"" },
            { "a list of nothing but texts", "questions.0.says.0", "[\"a \", \"b\"]" },
            { "a name without signs", "questions.0.says.0", "[{\"name\": \"\"}]" },
            { "a name with something beside it", "questions.0.says.0", "[{\"name\": \"a\", \"to\": \"b\"}]" },
            { "a name in what to do", "questions.0.what_to_do", "[{\"name\": \"nc\"}, \" has to go.\"]" },
            { "a proposal, which reads like an order", "questions.0.proposal", "{}" },
            { "no word about whether it was checked", "questions.0.not_checked", null },
            { "a later without an answer or a null", "questions.0.later", "{\"at\": \"2030-03-05\"}" },
            {
                "an answer beside the ones of its containers",
                "everything.0.answer",
                "{\"says\": \"intended\", \"at\": \"2030-03-05\"}"
            },
            {
                "a later beside the ones of its containers",
                "everything.0.later",
                "{\"at\": \"2030-03-05\", \"answer\": null}"
            },
            { "rows beside the ones of its containers", "everything.0.rows", "[\"container:shop\"]" },
            { "a group without a heading", "reach.groups.0.titles", "[]" },
            { "two headings and no row", "reach.groups.3.rows", "[]" },
            { "one heading as in the first draft", "reach.groups.0.title", "\"From anywhere\"" },
            { "a row that does not say its heading", "reach.groups.0.rows.0.title", null },
            { "a protocol that nobody knows", "reach.groups.0.rows.1.port.protocol", "\"icmp\"" },
            { "a port that there is not", "reach.groups.0.rows.1.port.number", "65536" },
            { "a port without a number", "reach.groups.0.rows.1.port.number", "0" },
            { "a kind of thing that the map does not have", "reach.groups.0.rows.0.id", "\"port:tcp/0.0.0.0/22\"" },
            { "less than no holes", "reach.groups.0.rows.1.known_holes.high", "-1" },
            { "groups in another order", "reach.groups.0.key", "\"private\"" },
            { "a tile twice", "tiles.0.key", "\"known_holes\"" },
            { "findings behind the tile of what we could not see", "tiles.2.leads_to", "[\"8b17492e006d7944\"]" },
            { "a tile that counts nothing", "tiles.0.count", null },
            { "questions, and a number that is not known", "tiles.0.count", "null" },
            { "answers whose number is not known", "tiles.3.count", "null" },
            { "a number of what we could not see that is not known", "tiles.2.count", "null" },
            { "new ones, and a number that is not known", "tiles.4.new", "null" },
            { "no list of what changed without a question", "changed_without_question", null },
            { "a change without a sentence", "changed_without_question.0.says", null },
            { "a change that does not say its rows", "changed_without_question.0.rows", null },
            { "a row of a change twice", "changed_without_question.0.rows", "[\"site:a\", \"site:a\"]" },
            { "a change with something beside it", "changed_without_question.0.since", "\"new\"" },
            { "a tile without the number of what changed without a question", "tiles.4.without_question", null },
            { "such a number that is not known, and no reason", "tiles.4.without_question", "null" },
            { "numbers, and nothing to compare with", "visit.compared_with", "null" },
        };

    [Theory]
    [MemberData(nameof(Wrong))]
    public void AFileWithAFaultIsRefused(string what, string path, string? value)
    {
        var file = Full();
        var steps = path.Split('.');
        var at = steps
            .SkipLast(1)
            .Aggregate(file, (node, step) => int.TryParse(step, out var i) ? node[i]! : node[step]!);
        if (value is null)
        {
            Assert.True(at.AsObject().Remove(steps[^1]), $"{path} is not in the file");
        }
        else if (int.TryParse(steps[^1], out var last))
        {
            at[last] = JsonNode.Parse(value);
        }
        else
        {
            at[steps[^1]] = JsonNode.Parse(value);
        }

        Assert.True(Schema.CheckView(file.ToJsonString()) is not null, $"{what} passes");
    }

    /// <summary>Not known: nothing was found, and the reason stands beside it.</summary>
    [Theory]
    [InlineData("open_questions", "Why.", "count", true)]
    [InlineData("known_holes", "Why.", "count", true)]
    [InlineData("since_last_visit", "Why.", "new gone", true)]
    [InlineData("open_questions", null, "count", false)]
    [InlineData("known_holes", null, "count", false)]
    [InlineData("since_last_visit", null, "new gone", false)]
    [InlineData("since_last_visit", "Why.", "new", false)]
    [InlineData("since_last_visit", "Why.", "gone", false)]
    [InlineData("since_last_visit", "Why.", "without_question", true)]
    [InlineData("since_last_visit", null, "without_question", false)]
    [InlineData("since_last_visit", "Why.", "new gone without_question", true)]
    [InlineData("answered", "Why.", "count", false)]
    [InlineData("could_not_see", null, "count", false)]
    public void ANumberThatIsNotKnownSaysWhy(string key, string? why, string numbers, bool isRight)
    {
        var file = JsonNode.Parse(Fixture.Text("view/least.json"))!;
        var tile = file["tiles"]!.AsArray().Single(t => (string?)t!["key"] == key)!;
        if (key == "since_last_visit")
        {
            file["visit"]!["compared_with"] = new JsonObject { ["kind"] = "visit", ["at"] = "2030-03-04" };
            (tile["new"], tile["gone"], tile["without_question"]) = (0, 0, 0);
        }

        tile["could_not_see"] = why;
        foreach (var number in numbers.Split(' '))
        {
            tile[number] = null;
        }

        Assert.Equal(isRight, Schema.CheckView(file.ToJsonString()) is null);
    }

    /// <summary>A 0 with nothing to compare with is no count. Then there may be a reason, and there need not be one.</summary>
    [Theory]
    [InlineData("new")]
    [InlineData("gone")]
    [InlineData("without_question")]
    public void WithNothingToCompareWithThereIsNoNumber(string number)
    {
        var file = JsonNode.Parse(Fixture.Text("view/least.json"))!;
        var tile = file["tiles"]!.AsArray().Single(t => (string?)t!["key"] == "since_last_visit")!;
        Assert.Null(Schema.CheckView(file.ToJsonString()));
        tile["could_not_see"] = "Why.";
        Assert.Null(Schema.CheckView(file.ToJsonString()));
        tile[number] = 0;
        Assert.NotNull(Schema.CheckView(file.ToJsonString()));
    }

    /// <summary>What no schema can say, and both sides hold: no heading without a row, and the rows in the order of theirs.</summary>
    [Theory]
    [InlineData("full")]
    [InlineData("least")]
    public void EveryRowStandsUnderItsHeading(string name) =>
        Assert.All(JsonNode.Parse(Fixture.Text($"view/{name}.json"))!["reach"]!["groups"]!.AsArray(), g =>
        {
            int[] of = [.. g!["rows"]!.AsArray().Select(r => (int)r!["title"]!)];
            Assert.Equal(of.Order(), of);
            Assert.Equal(Enumerable.Range(0, of.Length == 0 ? 0 : g["titles"]!.AsArray().Count), of.Distinct());
        });

    [Fact]
    public void ItSaysTheFormatThatSennWrites() => Assert.Equal(Brand.ViewFormat, (string?)Full()["format"]);
}
