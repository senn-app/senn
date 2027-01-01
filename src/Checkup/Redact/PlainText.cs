using System.Globalization;
using System.Text;

namespace Checkup.Redact;

/// <summary>Names come from the server and can hold anything. In a sentence they are one short, plain run of text.</summary>
public static class PlainText
{
    public const int MaxName = 80;

    public static string Name(string text) => Scrubber.Cut(OneLine(Scrubber.Scrub(text).Text), MaxName);

    /// <summary>
    /// A text with every sign it has, also those that nobody sees, and without a secret. Only for a place that writes such
    /// signs as codes. They can split a secret, and whoever reads the codes puts it together again. So we look a second
    /// time without them, and when there is one, the text is written like any other. It stays the same when it goes through
    /// here once more.
    /// </summary>
    public static string Clean(string text)
    {
        var clean = Scrubber.Scrub(text).Text;
        var seen = OneLine(clean);
        var again = Scrubber.Scrub(seen).Text;
        return again == seen ? clean : again;
    }

    /// <summary>A name with every sign it has, cut like any other name.</summary>
    public static string EverySign(string text) => Scrubber.Cut(Clean(text), MaxName);

    /// <summary>
    /// For a sentence that a person gave us. Scrubbed again when the signs nobody sees are out, because they can split a
    /// secret, and before it is cut, because that can split one too.
    /// </summary>
    public static string Short(string text, int max) =>
        Scrubber.Cut(Scrubber.Scrub(OneLine(Scrubber.Scrub(text).Text)).Text, max);

    /// <summary>Like Short, but never ends in half a word, unless one word alone is too long.</summary>
    public static string ShortWords(string text, int max)
    {
        var clean = Short(text, int.MaxValue);
        if (clean.Length <= max)
        {
            return clean;
        }

        var end = clean.LastIndexOf(' ', max - 1);
        return end > 0 ? clean[..end] + "…" : Scrubber.Cut(clean, max);
    }

    /// <summary>Without control characters and without the ones nobody sees (zero width, direction marks).</summary>
    public static string OneLine(string text)
    {
        var kept = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            switch (Rune.GetUnicodeCategory(rune))
            {
                case UnicodeCategory.Control or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator:
                    kept.Append(' ');
                    break;
                case UnicodeCategory.Format
                or UnicodeCategory.Surrogate
                or UnicodeCategory.PrivateUse
                or UnicodeCategory.OtherNotAssigned:
                    break;
                default:
                    kept.Append(rune);
                    break;
            }
        }
        return string.Join(' ', kept.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
}
