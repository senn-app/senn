using System.Net;
using System.Text;
using Checkup.Probes;
using Checkup.Redact;

namespace Checkup.Notes;

/// <summary>
/// Where names from the server begin and end in a sentence, while it is being put together. So the note and the view say
/// the same sentence: the note takes the marks out, and the view keeps the names apart. The marks are signs that stand
/// for nothing in Unicode, and one that a name brings along is written in another way, so no name can end early.
/// </summary>
internal static class Marks
{
    private const char Begins = '\uE000',
        Ends = '\uE001',
        Kept = '\uE002',
        Unsure = '\uE003';

    /// <summary>A name as the server gave it, for a slot of a sentence.</summary>
    public static string Of(string name) => Begins + Escaped(name) + Ends;

    /// <summary>A program by its name. Where we could not read it, our own words stand in its place, and they are no name.</summary>
    public static string Program(string name) => name == Listener.Unread ? name : Of(name);

    /// <summary>A text that somebody wrote down before. Names can be in it, and nothing tells where. No sentence cuts it.</summary>
    public static string Mixed(string text) => Unsure + Escaped(text);

    /// <summary>An address is no name: nobody can choose one that reads like a word. What is no address, or has more after it, is one.</summary>
    public static string Address(string text) =>
        text == "*" || !text.Contains('%') && IPAddress.TryParse(text, out _) ? text : Of(text);

    private static string Escaped(string text)
    {
        if (text.AsSpan().IndexOfAnyInRange(Begins, Unsure) < 0)
        {
            return text;
        }

        var escaped = new StringBuilder(text.Length + 8);
        foreach (var sign in text)
        {
            _ = sign is >= Begins and <= Unsure
                ? escaped.Append(Kept).Append((char)('0' + (sign - Begins)))
                : escaped.Append(sign);
        }

        return escaped.ToString();
    }

    /// <summary>Where our words begin in a text that begins with them. A name keeps its first letter.</summary>
    public static int FirstOf(string text) => text.StartsWith(Unsure) ? 1 : 0;

    /// <summary>The sentence of the note, with each name on one line and cut.</summary>
    public static string Plain(string text) => Plain(text, PlainText.Name);

    /// <param name="print">How a name is written there.</param>
    public static string Plain(string text, Func<string, string> print) =>
        text.AsSpan().IndexOfAnyInRange(Begins, Unsure) < 0
            ? text
            : string.Concat(Pieces(text).Select(p => p.IsName ? print(p.Text) : p.Text));

    /// <summary>The same sentence with each of its names written anew.</summary>
    /// <param name="write">Gives a part of a sentence, with its marks.</param>
    public static string Each(string text, Func<string, string> write) =>
        string.Concat(Pieces(text).Select(p => p.IsName ? write(p.Text) : Escaped(p.Text)));

    /// <summary>One of our marks is in it. In a text from somewhere else it would be read as ours.</summary>
    public static bool Has(string text) => text.AsSpan().IndexOfAnyInRange(Begins, Unsure) >= 0;

    public static bool IsMixed(string text) => text.Contains(Unsure);

    /// <summary>Our words and the names in turn, each as it is.</summary>
    public static IEnumerable<SentencePart> Pieces(string text)
    {
        var (piece, isName) = (new StringBuilder(), false);
        for (var i = 0; i < text.Length; i++)
        {
            switch (text[i])
            {
                case Begins or Ends:
                    if (piece.Length > 0)
                    {
                        yield return new(piece.ToString(), isName);
                    }

                    piece.Clear();
                    isName = text[i] == Begins;
                    break;
                case Kept when i + 1 < text.Length:
                    piece.Append((char)(Begins + (text[++i] - '0')));
                    break;
                case Kept or Unsure:
                    break;
                default:
                    piece.Append(text[i]);
                    break;
            }
        }

        if (piece.Length > 0)
        {
            yield return new(piece.ToString(), isName);
        }
    }
}
