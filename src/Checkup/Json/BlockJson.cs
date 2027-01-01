using System.Text;

namespace Checkup.Json;

/// <summary>
/// JSON as the data block of a page holds it: what JSON.stringify of a browser writes, and in it three signs and all that is
/// not ASCII as their codes. A browser ends the block at "&lt;/script&gt;" wherever it stands, also inside a name, and
/// "&lt;!--" changes what comes after it. And a shell that writes the file in another encoding cannot change ASCII.
/// The page does the same in portal/block.ts, and portal/test/block.json holds both to the same text.
/// </summary>
internal static class BlockJson
{
    /// <summary>
    /// It goes over the signs of the text and not over its values, because .NET puts another sign in the place of half a
    /// surrogate pair. Numbers stay as they are written: ours are whole.
    /// </summary>
    /// <param name="json">Valid JSON, with or without spaces between the values.</param>
    public static string Of(string json)
    {
        var block = new StringBuilder(json.Length);
        for (var i = 0; i < json.Length; i++)
        {
            if (json[i] == '"')
            {
                Write(block, Read(json, ref i));
            }
            else if (json[i] is not (' ' or '\t' or '\r' or '\n'))
            {
                block.Append(json[i]);
            }
        }

        return block.ToString();
    }

    /// <param name="at">At the quote that opens the text, and afterwards at the one that ends it.</param>
    private static string Read(string json, ref int at)
    {
        var text = new StringBuilder();
        for (at++; json[at] != '"'; at++)
        {
            if (json[at] != '\\')
            {
                text.Append(json[at]);
                continue;
            }

            at++;
            text.Append(
                json[at] switch
                {
                    'b' => '\b',
                    't' => '\t',
                    'n' => '\n',
                    'f' => '\f',
                    'r' => '\r',
                    'u' => (char)Convert.ToUInt16(json.Substring(at + 1, 4), 16),
                    var itself => itself,
                }
            );
            at += json[at] == 'u' ? 4 : 0;
        }

        return text.ToString();
    }

    private static void Write(StringBuilder block, string text)
    {
        block.Append('"');
        foreach (var sign in text)
        {
            _ = sign switch
            {
                '"' or '\\' => block.Append('\\').Append(sign),
                '\b' => block.Append("\\b"),
                '\t' => block.Append("\\t"),
                '\n' => block.Append("\\n"),
                '\f' => block.Append("\\f"),
                '\r' => block.Append("\\r"),
                < ' ' or '<' or '>' or '&' or >= '\u007f' => block.Append($"\\u{(int)sign:x4}"),
                _ => block.Append(sign),
            };
        }

        block.Append('"');
    }
}
