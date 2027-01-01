using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Checkup.Outside;
using Checkup.Run;

namespace Checkup.Judge;

/// <summary>Asks an address that speaks the chat format of OpenAI. docs/adapters/http.md says what is sent and read.</summary>
internal sealed class HttpJudge(Door door, JudgeSettings settings, Func<string, string?> env, Stream trail) : IJudge
{
    public const string Id = "http";
    public const int DefaultLimit = 300,
        LongestExtra = 4096;
    private const int AnswerCap = 1 << 20;

    public static readonly string[] Modes = ["json_schema", "json_object", "prompt"];

    /// <summary>All that an extra body may hold. Services know many other names, and some of those give the model tools or ask another one.</summary>
    internal static readonly string[] MayBeExtra =
    [
        "chat_template_kwargs",
        "reasoning_effort",
        "reasoning",
        "temperature",
        "seed",
        "max_tokens",
        "max_completion_tokens",
        "top_p",
    ];

    /// <summary>In none of the names further in, or "We gave it no tools" would not be true. What is inside those eight fields is up to the service.</summary>
    private static readonly string[] ToolWords =
    [
        "tool",
        "function",
        "mcp",
        "plugin",
        "search",
        "browser",
        "interpreter",
    ];

    private static IEnumerable<string> NamesIn(JsonElement json) =>
        json.ValueKind switch
        {
            JsonValueKind.Object => json.EnumerateObject().SelectMany(p => NamesIn(p.Value).Prepend(p.Name)),
            JsonValueKind.Array => json.EnumerateArray().SelectMany(NamesIn),
            _ => [],
        };

    public string Adapter => Id;
    public string? Model => settings.Model;
    public TrustClass Trust => TrustClass.NoTools;
    public TimeSpan Limit => TimeSpan.FromSeconds(settings.LimitSeconds);

    public static HttpJudge From(JudgeSettings settings, Stream trail) =>
        new(Door.ToWhatAPersonNamed(AddressOf(settings)), settings, Environment.GetEnvironmentVariable, trail);

    /// <summary>In plain words what is wrong with the settings, or null.</summary>
    internal static string? Problem(JudgeSettings s) =>
        Address(s.Url) is { } address ? address
        : s.Model is null ? "Name the model with --model."
        : !Modes.Contains(s.Mode) ? $"The mode must be one of these: {string.Join(", ", Modes)}."
        : s.ExtraBody is { } extra ? Extra(extra)
        : null;

    private static string? Address(string? url) =>
        !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || uri.Host == ""
            ? "Name the address with --url, like https://example.org/v1."
        : uri.UserInfo != ""
            ? "The address must not hold a user name or a password. Put the key into a variable and name it with --key-env."
        : uri.Query != "" || uri.Fragment != "" || url!.Contains('?') || url.Contains('#')
            ? "The address must end before any ? or #."
        : uri.Scheme == "http" && !Door.IsThisMachine(uri)
            ? "An address with http must be on this machine. Any other needs https, or everybody on the way could read the findings."
        : null;

    private static string? Extra(string json)
    {
        if (Encoding.UTF8.GetByteCount(json) > LongestExtra)
        {
            return $"The extra body must not be longer than {LongestExtra} bytes.";
        }

        try
        {
            using var extra = JsonDocument.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false });
            return extra.RootElement.ValueKind != JsonValueKind.Object ? "The extra body must be one JSON object."
                : extra
                    .RootElement.EnumerateObject()
                    .Select(p => p.Name)
                    .FirstOrDefault(n => !MayBeExtra.Contains(n, StringComparer.Ordinal))
                    is { } other
                    ? $"The extra body must not hold \"{Redact.PlainText.Name(other)}\". It may hold these: {string.Join(", ", MayBeExtra)}."
                : NamesIn(extra.RootElement)
                    .FirstOrDefault(n => ToolWords.Any(w => n.Contains(w, StringComparison.OrdinalIgnoreCase)))
                    is { } tool
                    ? $"The extra body must not hold \"{Redact.PlainText.Name(tool)}\", also not further in. We give the model no tools."
                : null;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            return "The extra body must be one JSON object.";
        }
    }

    public async Task<JudgeReply> AskAsync(Chunk chunk, CancellationToken ct)
    {
        var at = DateTimeOffset.UtcNow;
        var took = Stopwatch.StartNew();
        var uri = AddressOf(settings);
        var key = Key;
        var body = Body(settings, chunk);
        var brought = new Brought(Came.Broke, 0, []); // stands when somebody stops us in the middle
        try
        {
            if (key?.All(c => c is > ' ' and < '\x7f') == false)
            {
                brought = new(Came.NotAllowed, 0, []);
                return JudgeReply.No(Why.BadKey);
            }
            brought = await door.AskAsync(
                new Errand(HttpMethod.Post, uri, Limit, AnswerCap) { Body = body, Key = new("Bearer", key ?? "none") },
                ct
            );
            return brought.How switch
            {
                Came.Answered when brought.Status is < 200 or > 299 => JudgeReply.No(Why.Refused), // what it says about it may quote what we sent, so nobody reads it
                Came.Answered => KeyGuard.Without(Open(brought.Body), key),
                Came.NoLibssl => JudgeReply.No(Why.NoLibssl),
                Came.NotProven => JudgeReply.No(Why.NotProven),
                Came.TooSlow => JudgeReply.No(Why.Timeout),
                Came.TooLong => JudgeReply.No(Why.CutOff),
                _ => JudgeReply.No(Why.NoAnswer),
            };
        }
        finally
        {
            WriteTrail(
                uri,
                brought.Status,
                took.ElapsedMilliseconds,
                brought.Left ? body.Length : 0,
                brought.Body.Length,
                at
            );
        }
    }

    private string? Key => settings.KeyEnv is { } name && env(name) is { Length: > 0 } key ? key : null;

    public bool HoldsKey(string text) => KeyGuard.IsIn(text, Key);

    internal static Uri AddressOf(JudgeSettings settings) => new(settings.Url!.TrimEnd('/') + "/chat/completions");

    /// <summary>What is sent, to the byte. "judge preview" shows this.</summary>
    internal static byte[] Body(JudgeSettings settings, Chunk chunk)
    {
        var body = new MemoryStream();
        using (var json = new Utf8JsonWriter(body))
        {
            json.WriteStartObject();
            json.WriteString("model", settings.Model);
            json.WriteStartArray("messages");
            foreach (var (role, content) in new[] { ("system", JudgePrompt.Policy), ("user", chunk.Text) })
            {
                json.WriteStartObject();
                json.WriteString("role", role);
                json.WriteString("content", content);
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteBoolean("stream", false);
            if (settings.Mode != "prompt")
            {
                json.WriteStartObject("response_format");
                json.WriteString("type", settings.Mode);
                if (settings.Mode == "json_schema")
                {
                    json.WriteStartObject("json_schema");
                    json.WriteString("name", "judgements");
                    json.WriteBoolean("strict", true);
                    json.WritePropertyName("schema");
                    json.WriteRawValue(JudgePrompt.Schema);
                    json.WriteEndObject();
                }
                json.WriteEndObject();
            }
            if (settings.ExtraBody is { } extra)
            {
                using var more = JsonDocument.Parse(extra);
                foreach (var property in more.RootElement.EnumerateObject())
                {
                    property.WriteTo(json);
                }
            }
            json.WriteEndObject();
        }
        return body.ToArray();
    }

    private static JudgeReply Open(ReadOnlyMemory<byte> answer)
    {
        try
        {
            using var json = JsonDocument.Parse(answer);
            var usage = json.RootElement.TryGetProperty("usage", out var u) ? Used(u) : null;
            var choice = json.RootElement.GetProperty("choices")[0];
            if (
                choice.TryGetProperty("finish_reason", out var end)
                && end.ValueKind == JsonValueKind.String
                && end.ValueEquals("length")
            )
            {
                return JudgeReply.No(Why.CutOff, usage);
            }
            // A model that only thought has nothing in here. What it thought is not read.
            return
                choice.GetProperty("message").TryGetProperty("content", out var content)
                && content.ValueKind == JsonValueKind.String
                && content.GetString() is { } text
                && !string.IsNullOrWhiteSpace(text)
                ? new JudgeReply(true, null, Encoding.UTF8.GetBytes(text), usage)
                : JudgeReply.No(Why.NoAnswer, usage);
        }
        catch (JsonException)
        {
            return JudgeReply.No(Why.NotJson);
        }
        catch (Exception e) when (e is InvalidOperationException or KeyNotFoundException or IndexOutOfRangeException)
        {
            return JudgeReply.No(Why.WrongShape);
        }
    }

    private static Usage? Used(JsonElement usage)
    {
        var used = new Usage(
            ClaudeAnswer.Number(usage, "prompt_tokens"),
            ClaudeAnswer.Number(usage, "completion_tokens"),
            null
        );
        return used is { TokensIn: null, TokensOut: null } ? null : used;
    }

    /// <summary>The host and not the whole address, because a path can hold a code too.</summary>
    private void WriteTrail(Uri uri, int status, long ms, int sent, int read, DateTimeOffset at)
    {
        var line = new MemoryStream();
        using (var json = new Utf8JsonWriter(line))
        {
            json.WriteStartObject();
            json.WriteString("id", "judge." + Id);
            json.WriteString("host", uri.Host);
            json.WriteNumber("port", uri.Port);
            json.WriteNumber("status", status);
            json.WriteNumber("ms", ms);
            json.WriteNumber("bytes_out", sent);
            json.WriteNumber("bytes_in", read);
            json.WriteString("at", at);
            json.WriteEndObject();
        }
        line.Write("\n"u8);
        trail.Write(line.ToArray());
    }
}
