using System.Text;
using System.Text.Json;

namespace Checkup.Judge;

/// <summary>
/// Takes the answer out of what Claude Code prints with "stream-json": one JSON document per line. The first is the
/// start-up event, the one with the type "result" has the answer. Nothing else in there is read.
/// </summary>
internal static class ClaudeAnswer
{
    public static JudgeReply Open(ReadOnlyMemory<byte> output)
    {
        ClaudeStart? start = null;
        var results = new List<ReadOnlyMemory<byte>>();
        // The runner looked at the first line while the program ran. Here it is looked at once more.
        if (
            Lines(output).Select(l => (ReadOnlyMemory<byte>?)l).FirstOrDefault() is { } first
            && ClaudeStart.Read(first) is not { IsRight: true }
        )
        {
            return JudgeReply.No(Why.WrongTools, start: ClaudeStart.Read(first));
        }

        foreach (var line in Lines(output))
        {
            try
            {
                using var json = JsonDocument.Parse(line);
                var it = json.RootElement;
                if (it.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                if (ClaudeStart.Is(it, "type", "system") && ClaudeStart.Is(it, "subtype", "init"))
                {
                    // Another one later must say the same.
                    var said = ClaudeStart.Read(line);
                    start ??= said;
                    if (said is not { IsRight: true })
                    {
                        return JudgeReply.No(Why.WrongTools, start: said);
                    }
                }
                else if (ClaudeStart.Is(it, "type", "result"))
                {
                    results.Add(line);
                }
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException)
            {
                // Not one of its events. If the result is among these, there is none.
            }
        }
        return results switch
        {
            [] => JudgeReply.No(Why.NoAnswer, start: start),
            [var one] => Result(one) with { Start = start },
            _ => JudgeReply.No(Why.WrongShape, start: start),
        };
    }

    /// <summary>The line with the type "result", as in docs/adapters/claude.md.</summary>
    internal static JudgeReply Result(ReadOnlyMemory<byte> line)
    {
        using var json = JsonDocument.Parse(line);
        var it = json.RootElement;
        var usage = UsageOf(it);
        if (ClaudeStart.Is(it, "subtype", "error_max_structured_output_retries"))
        {
            return JudgeReply.No(Why.WrongShape, usage);
        }

        if (
            !it.TryGetProperty("is_error", out var error)
            || error.ValueKind != JsonValueKind.False
            || !ClaudeStart.Is(it, "subtype", "success")
        )
        {
            return JudgeReply.No(Why.Refused, usage);
        }

        return
            it.TryGetProperty("structured_output", out var answer)
            && answer.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)
            ? new JudgeReply(true, null, Encoding.UTF8.GetBytes(answer.GetRawText()), usage)
            : JudgeReply.No(Why.NoAnswer, usage);
    }

    private static Usage? UsageOf(JsonElement it)
    {
        long? In(string name) => it.TryGetProperty("usage", out var usage) ? Number(usage, name) : null;
        long?[] read = [In("input_tokens"), In("cache_creation_input_tokens"), In("cache_read_input_tokens")];
        var cost =
            it.TryGetProperty("total_cost_usd", out var usd)
            && usd.ValueKind == JsonValueKind.Number
            && usd.TryGetDecimal(out var d)
            && d is >= 0 and < 1_000_000
                ? d
                : (decimal?)null;
        var usage = new Usage(read[0] is null ? null : read.Sum(), In("output_tokens"), cost);
        return usage == new Usage(null, null, null) ? null : usage;
    }

    /// <summary>A number of tokens, if it can be one.</summary>
    internal static long? Number(JsonElement from, string name) =>
        from.ValueKind == JsonValueKind.Object
        && from.TryGetProperty(name, out var n)
        && n.ValueKind == JsonValueKind.Number
        && n.TryGetInt64(out var value)
        && value is >= 0 and < 1L << 40
            ? value
            : null;

    private static IEnumerable<ReadOnlyMemory<byte>> Lines(ReadOnlyMemory<byte> output)
    {
        while (output.Length > 0)
        {
            var end = output.Span.IndexOf((byte)'\n');
            if (end != 0)
            {
                yield return end < 0 ? output : output[..end];
            }

            output = end < 0 ? default : output[(end + 1)..];
        }
    }
}
