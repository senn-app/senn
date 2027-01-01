using System.Text.Json;
using Checkup.Redact;

namespace Checkup.Judge;

/// <summary>What the program says it gave the model, in its start-up event. It is the program's own word, and all there is to check.</summary>
public sealed record ClaudeStart(IReadOnlyList<string> Tools, IReadOnlyList<string> Servers)
{
    /// <summary>The one tool there may be: the model hands its answer over through it.</summary>
    public const string AnswerTool = "StructuredOutput";

    public bool IsRight => Tools is [AnswerTool] && Servers.Count == 0;

    /// <summary>null when the line is not a start-up event that has both lists.</summary>
    public static ClaudeStart? Read(ReadOnlyMemory<byte> line)
    {
        try
        {
            using var json = JsonDocument.Parse(line, new JsonDocumentOptions { AllowDuplicateProperties = false });
            return Read(json.RootElement);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    internal static ClaudeStart? Read(JsonElement it) =>
        it.ValueKind == JsonValueKind.Object
        && Is(it, "type", "system")
        && Is(it, "subtype", "init")
        && it.TryGetProperty("tools", out var tools)
        && tools.ValueKind == JsonValueKind.Array
        && it.TryGetProperty("mcp_servers", out var servers)
        && servers.ValueKind == JsonValueKind.Array
            ? new ClaudeStart(Names(tools), Names(servers))
            : null;

    internal static bool Is(JsonElement it, string name, string value) =>
        it.TryGetProperty(name, out var found) && found.ValueKind == JsonValueKind.String && found.ValueEquals(value);

    /// <summary>Whatever stands in the list counts, also what is no name. A name with something odd in it is not the name we know.</summary>
    private static List<string> Names(JsonElement list) =>
        [
            .. list.EnumerateArray()
                .Select(n => n.ValueKind == JsonValueKind.Object && n.TryGetProperty("name", out var name) ? name : n)
                .Select(n =>
                    n.ValueKind == JsonValueKind.String && n.ValueEquals(AnswerTool)
                        ? AnswerTool
                        : "\u201c" + PlainText.Name(n.ToString()) + "\u201d"
                ),
        ];
}
