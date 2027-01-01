using System.Text.Json;
using Checkup.Json;
using Checkup.Records;
using Json.Schema;

namespace Checkup.Tests.Support;

/// <summary>The published formats, as the files in schema/ say them.</summary>
internal static class Schema
{
    private static readonly JsonSchema Record = JsonSchema.FromText(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "record.v0.schema.json"))
    );
    private static readonly JsonSchema Reach = JsonSchema.FromText(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "reach.v0.schema.json"))
    );
    private static readonly JsonSchema View = JsonSchema.FromText(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "view.v0.schema.json"))
    );

    public static string Json(FindingRecord record) =>
        JsonSerializer.Serialize(record, CheckupJson.Default.FindingRecord);

    public static void AssertValid(FindingRecord record) => AssertValid(Json(record));

    public static void AssertValid(string json) => Assert.True(Check(json) is not { } problems, Check(json));

    public static string? Check(string json) => Check(Record, json);

    public static string? CheckReach(string json) => Check(Reach, json);

    public static string? CheckView(string json) => Check(View, json);

    public static void AssertValidView(string json) =>
        Assert.True(CheckView(json) is not { } problems, CheckView(json));

    private static string? Check(JsonSchema schema, string json)
    {
        using var doc = JsonDocument.Parse(json);
        var result = schema.Evaluate(doc.RootElement, new EvaluationOptions { OutputFormat = OutputFormat.List });
        return result.IsValid
            ? null
            : json
                + "\n"
                + string.Join(
                    "\n",
                    (result.Details ?? [])
                        .Where(d => d.Errors is not null)
                        .SelectMany(d => d.Errors!.Select(e => $"{d.InstanceLocation}: {e.Value}"))
                );
    }
}
