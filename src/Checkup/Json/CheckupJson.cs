using System.Text.Json;
using System.Text.Json.Serialization;
using Checkup.Answers;
using Checkup.Judge;
using Checkup.Notes;
using Checkup.Plugins;
using Checkup.Plugins.Hello;
using Checkup.Probes;
using Checkup.Reach;
using Checkup.Records;
using Checkup.Redact;
using Checkup.Run;

namespace Checkup.Json;

/// <summary>Every type we write has its line here and nowhere else.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    WriteIndented = true,
    Converters = [
        typeof(ScrubbedString),
        typeof(SnakeCase<Sight>),
        typeof(SnakeCase<Kind>),
        typeof(ZoneWord),
        typeof(SnakeCase<RestsOn>),
        typeof(UnreadWord),
        typeof(ReachesWord),
        typeof(SnakeCase<ReplyValue>),
        typeof(FileModeText),
        typeof(SnakeCase<Importance>),
        typeof(SnakeCase<Reason>),
        typeof(SnakeCase<TrustClass>),
        typeof(SnakeCase<OpenKind>),
        typeof(SnakeCase<OnlyOurs.Changer>),
    ]
)]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSerializable(typeof(Sight))]
[JsonSerializable(typeof(Observation))]
[JsonSerializable(typeof(IReadOnlyList<Observation>))]
[JsonSerializable(typeof(FindingRecord))]
[JsonSerializable(typeof(IReadOnlyList<FindingRecord>))]
[JsonSerializable(typeof(ReachMap))]
[JsonSerializable(typeof(Reply))]
[JsonSerializable(typeof(WeeklyMark))]
[JsonSerializable(typeof(VisitMeta))]
[JsonSerializable(typeof(Sentence))]
[JsonSerializable(typeof(ViewDocument))]
[JsonSerializable(typeof(JudgeSettings))]
[JsonSerializable(typeof(Judgement))]
[JsonSerializable(typeof(PluginSettings))]
[JsonSerializable(typeof(HelloKept))]
internal sealed partial class CheckupJson : JsonSerializerContext
{
    internal static string ZoneText(Zone zone) => JsonNamingPolicy.SnakeCaseLower.ConvertName(zone.ToString());

    internal static string WordOf<T>(T word)
        where T : struct, Enum => JsonNamingPolicy.SnakeCaseLower.ConvertName(word.ToString());

    internal static string KindText(Kind kind) => JsonNamingPolicy.SnakeCaseLower.ConvertName(kind.ToString());
}

internal sealed class SnakeCase<T>()
    : JsonStringEnumConverter<T>(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false)
    where T : struct, Enum;

/// <summary>One of the words we know. Another version may write one that we do not, and that is no reason to stop.</summary>
internal class KnownWord<T>(T other) : JsonConverter<T>
    where T : struct, Enum
{
    internal static readonly Dictionary<string, T> Words = Enum.GetValues<T>().ToDictionary(CheckupJson.WordOf);

    public override T Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
        Known(ref reader) ?? other;

    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
        writer.WriteStringValue(CheckupJson.WordOf(value));

    internal static T? Known(ref Utf8JsonReader reader)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            return Words.TryGetValue(reader.GetString()!, out var word) ? word : null;
        }

        reader.Skip();
        return null;
    }
}

internal sealed class ZoneWord() : KnownWord<Zone>(Zone.Unknown);

internal sealed class UnreadWord() : KnownWord<UnreadPart>(UnreadPart.Listeners);

internal sealed class ReachesWord() : KnownWord<Reaches>(Reaches.Everything);

internal sealed class KnownWordOrNull<T> : JsonConverter<T?>
    where T : struct, Enum
{
    public override T? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
        KnownWord<T>.Known(ref reader);

    public override void Write(Utf8JsonWriter writer, T? value, JsonSerializerOptions options)
    {
        if (value is { } word)
        {
            writer.WriteStringValue(CheckupJson.WordOf(word));
        }
        else
        {
            writer.WriteNullValue();
        }
    }
}

/// <summary>Scrubs every text on its way out, so a field nobody thought of cannot carry a secret.</summary>
internal sealed class ScrubbedString : JsonConverter<string>
{
    public override string? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
        reader.GetString();

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) =>
        writer.WriteStringValue(Scrubber.Scrub(value).Text);

    public override string ReadAsPropertyName(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
        reader.GetString()!;

    public override void WriteAsPropertyName(Utf8JsonWriter writer, string value, JsonSerializerOptions options) =>
        writer.WritePropertyName(Scrubber.Scrub(value).Text);
}

/// <summary>The way people know it: "0640".</summary>
internal sealed class FileModeText : JsonConverter<UnixFileMode>
{
    public override UnixFileMode Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
        (UnixFileMode)Convert.ToInt32(reader.GetString(), 8);

    public override void Write(Utf8JsonWriter writer, UnixFileMode value, JsonSerializerOptions options) =>
        writer.WriteStringValue(Text(value));

    public static string Text(UnixFileMode mode) => Convert.ToString((int)mode, 8).PadLeft(4, '0');
}
