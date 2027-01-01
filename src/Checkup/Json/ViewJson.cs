using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Checkup.Notes;
using Checkup.Redact;

namespace Checkup.Json;

/// <summary>The JSON that a person sees: letters as they are, and every sign that nobody sees as its code.</summary>
internal static class ViewJson
{
    /// <summary>The usual writer of .NET also hides quotes and letters like "ü" behind codes, which matters only inside a web page.</summary>
    public static CheckupJson Types { get; } = Writer(isIndented: true);

    /// <summary>Without spaces and new lines between the values, as the page counts the signs of a file.</summary>
    public static CheckupJson Compact { get; } = Writer(isIndented: false);

    private static CheckupJson Writer(bool isIndented)
    {
        var options = new JsonSerializerOptions(CheckupJson.Default.Options)
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            NewLine = "\n",
            WriteIndented = isIndented,
        };
        options.Converters.Insert(0, new CleanString()); // before the one that every other file of ours has
        return new(options);
    }

    /// <summary>
    /// Every text of a view goes through here, so a field that nobody thought of cannot carry a secret either. Here the
    /// signs that nobody sees become codes, so one that they split has to be found too.
    /// </summary>
    private sealed class CleanString : JsonConverter<string>
    {
        public override string Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            throw new NotSupportedException("We only write views.");

        public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) =>
            writer.WriteStringValue(PlainText.Clean(value));
    }

    public static string Of<T>(T value, JsonTypeInfo<T> type) => SafeText.Of(JsonSerializer.Serialize(value, type));
}
