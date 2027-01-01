using System.Collections.Frozen;
using System.Text.RegularExpressions;

namespace Checkup.Notes;

/// <summary>The sentences of the note, from Wording.en.txt inside the program.</summary>
internal static partial class Wording
{
    public static string RawText { get; } = Read();

    public static FrozenDictionary<string, string> All { get; } =
        RawText
            .Split('\n')
            .Where(l => l.Contains(" = ") && !l.StartsWith('#'))
            .Select(l => l.Split(" = ", 2))
            .ToFrozenDictionary(p => p[0].Trim(), p => p[1].Trim());

    /// <summary>
    /// Fills the {slots} in one pass, so that a value cannot bring a slot of its own. Values must be clean already.
    /// </summary>
    public static string Say(string key, params ReadOnlySpan<(string Slot, string Value)> values) =>
        Fill(key, All[key], values);

    /// <summary>Only the first sentence of a line, without its full stop. It is found before the slots are filled, because a name can hold a full stop too.</summary>
    public static string SayFirst(string key, params ReadOnlySpan<(string Slot, string Value)> values) =>
        Fill(key, All[key].Split(". ", 2)[0].TrimEnd('.'), values);

    /// <summary>The sentences of a line one by one. They are told apart before the slots are filled, like in SayFirst.</summary>
    public static IEnumerable<string> Pieces(string key, params ReadOnlySpan<(string Slot, string Value)> values)
    {
        var pieces = new List<string>();
        foreach (
            var part in All[key]
                .Replace("{open}", "{open}\n")
                .Replace("{came}", "{came}\n")
                .Replace(". ", ".\n")
                .Split('\n')
        )
        {
            pieces.Add(Fill(key, part, values));
        }

        return pieces;
    }

    /// <summary>What a line says after words that stand somewhere else already, as a sentence of its own.</summary>
    public static string SayAfter(string key, string words, params ReadOnlySpan<(string Slot, string Value)> values)
    {
        foreach (var joint in new[] { ", and ", ". " })
        {
            if (All[key].StartsWith(words + joint, StringComparison.Ordinal))
            {
                return Fill(key, NoteRenderer.Begin(All[key][(words.Length + joint.Length)..]), values);
            }
        }

        throw new InvalidOperationException($"Wording.en.txt: {key} says nothing after \"{words}\"");
    }

    private static string Fill(string key, string text, ReadOnlySpan<(string Slot, string Value)> values)
    {
        var known = new Dictionary<string, string>();
        foreach (var (slot, value) in values)
        {
            known[slot] = value;
        }

        return Slot()
            .Replace(text, m =>
                known.TryGetValue(m.Groups[1].Value, out var v)
                    ? v
                    : throw new InvalidOperationException($"Wording.en.txt: {key} has a slot we do not know: {m.Value}")
            );
    }

    private static string Read()
    {
        using var stream = typeof(Wording).Assembly.GetManifestResourceStream("Wording.en.txt")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().ReplaceLineEndings("\n");
    }

    [GeneratedRegex(@"\{([^}]*)\}", RegexOptions.None, 250)]
    private static partial Regex Slot();
}
