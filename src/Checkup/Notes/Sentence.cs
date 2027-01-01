using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Checkup.Redact;

namespace Checkup.Notes;

/// <summary>One run of a sentence: our words, or a name from the server.</summary>
internal readonly record struct SentencePart(string Text, bool IsName)
{
    public static SentencePart Plain(string text) => new(text, false);

    public static SentencePart Name(string name) => new(name, true);
}

/// <summary>
/// A sentence of the view. Anybody who can start a container chooses its name, so a name stands apart from our words and
/// cannot read like one of them.
/// </summary>
[JsonConverter(typeof(SentenceJson))]
internal sealed record Sentence
{
    /// <summary>Every run is scrubbed by itself, and before a name is cut. So two that are written the same are the same.</summary>
    private Sentence(IEnumerable<SentencePart> parts, bool isUnsplit = false) =>
        (Parts, IsUnsplit) = (
            [.. parts.Select(p => p with { Text = p.IsName ? PlainText.EverySign(p.Text) : PlainText.Clean(p.Text) })],
            isUnsplit
        );

    /// <summary>Names and our words in turn, as they are written. No two texts follow each other.</summary>
    public IReadOnlyList<SentencePart> Parts { get; }

    /// <summary>Names are in it, and we cannot tell where.</summary>
    public bool IsUnsplit { get; }

    public static Sentence Plain(string text) => new([SentencePart.Plain(text)]);

    public static Sentence Unsplit(string text) => new([SentencePart.Plain(text)], isUnsplit: true);

    public static Sentence Of(params ReadOnlySpan<SentencePart> parts)
    {
        var merged = new List<SentencePart>();
        foreach (var part in parts)
        {
            if (part.Text == "")
            {
                continue;
            }

            if (!part.IsName && merged is [.., { IsName: false } last])
            {
                merged[^1] = SentencePart.Plain(last.Text + part.Text);
            }
            else
            {
                merged.Add(part);
            }
        }

        return new(merged);
    }

    /// <summary>From a sentence with marks.</summary>
    public static Sentence Read(string marked) =>
        Marks.IsMixed(marked) ? Unsplit(Marks.Plain(marked, name => name)) : Of([.. Marks.Pieces(marked)]);

    /// <summary>The words alone, for a comparison.</summary>
    public string Words => string.Concat(Parts.Select(p => p.Text));

    public bool Equals(Sentence? other) =>
        other is not null && IsUnsplit == other.IsUnsplit && Parts.SequenceEqual(other.Parts);

    public override int GetHashCode() => HashCode.Combine(IsUnsplit, Words);
}

/// <summary>"text", or ["text", {"name": "nc"}], or {"unsplit": "text"}.</summary>
internal sealed class SentenceJson : JsonConverter<Sentence>
{
    public override Sentence Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
        throw new NotSupportedException("We only write views.");

    public override void Write(Utf8JsonWriter writer, Sentence value, JsonSerializerOptions options)
    {
        if (value.IsUnsplit)
        {
            writer.WriteStartObject();
            writer.WriteString("unsplit", value.Words);
            writer.WriteEndObject();
            return;
        }

        if (value.Parts.All(p => !p.IsName))
        {
            writer.WriteStringValue(value.Words);
            return;
        }

        writer.WriteStartArray();
        foreach (var part in value.Parts)
        {
            if (part.IsName)
            {
                writer.WriteStartObject();
                writer.WriteString("name", part.Text);
                writer.WriteEndObject();
            }
            else
            {
                writer.WriteStringValue(part.Text);
            }
        }

        writer.WriteEndArray();
    }
}

/// <summary>
/// The last step for JSON that goes to a terminal. Whatever nobody sees, or what turns the signs around it, becomes its
/// code, such as \u202e. The page takes the same signs for unseen (portal/src/signs.ts).
/// </summary>
internal static class SafeText
{
    /// <param name="json">With every control sign in a text escaped already, as every writer of JSON does.</param>
    public static string Of(string json)
    {
        var safe = new StringBuilder(json.Length);
        for (var i = 0; i < json.Length; i++)
        {
            // An escape that is there already stays, with small letters like ours.
            if (json[i] == '\\' && i + 1 < json.Length)
            {
                var length = json[i + 1] == 'u' ? 6 : 2;
                safe.Append(json.AsSpan(i, length).ToString().ToLowerInvariant());
                i += length - 1;
                continue;
            }

            Rune.DecodeFromUtf16(json.AsSpan(i), out var rune, out var used);
            if (IsSeen(rune))
            {
                safe.Append(json, i, used);
            }
            else
            {
                foreach (var unit in json.AsSpan(i, used))
                {
                    safe.Append($"\\u{(int)unit:x4}");
                }
            }

            i += used - 1;
        }

        return safe.ToString();
    }

    /// <summary>Between two values there can be a new line. In a text there is none left.</summary>
    private static bool IsSeen(Rune rune) =>
        rune.Value is ' ' or '\n'
        || Rune.GetUnicodeCategory(rune)
            is not (
                UnicodeCategory.Control
                or UnicodeCategory.Format
                or UnicodeCategory.Surrogate
                or UnicodeCategory.PrivateUse
                or UnicodeCategory.OtherNotAssigned
                or UnicodeCategory.SpaceSeparator
                or UnicodeCategory.LineSeparator
                or UnicodeCategory.ParagraphSeparator
            )
            && !HasNoLook(rune.Value);

    /// <summary>Letters and marks that Unicode tells everybody to leave out of sight, and the blank one of Braille.</summary>
    private static bool HasNoLook(int sign) =>
        sign
            is 0x034F
                or 0x115F
                or 0x1160
                or 0x17B4
                or 0x17B5
                or (>= 0x180B and <= 0x180F)
                or 0x2800
                or 0x3164
                or (>= 0xFE00 and <= 0xFE0F)
                or 0xFFA0
                or (>= 0xE0000 and <= 0xE0FFF);
}
