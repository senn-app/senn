using System.Text.RegularExpressions;
using Checkup.Plugins;
using Checkup.Probes;
using Checkup.Redact;

namespace Checkup.Notes;

/// <summary>
/// What a probe said and the visit saved, such as why it could not look. These are our words, and in a few of them stands a
/// name. The file does not say where, so this finds it again by the things that the same gap is about. A name that it does
/// not find makes the whole text one that we cannot split. So when we are wrong here, a sentence is not split, and a name
/// never stands there as our own words.
/// </summary>
internal static partial class ProbeWords
{
    /// <summary>With marks. When a name can be in it and it is not certain where, the whole text is one that we cannot split.</summary>
    /// <param name="subjects">What the gap is about, as in Gap.Subjects.</param>
    public static string Marked(string text, IReadOnlyList<string>? subjects = null)
    {
        // Without a place for a name in it there is none, also when a container is called like one of its words.
        if (IsFixed(text))
        {
            return text;
        }

        // We write no sign that nobody sees. So one of them came with a name, and that name is not cleaned.
        if (PlainText.OneLine(text) != text)
        {
            return Marks.Mixed(text);
        }

        if ((OfPackages(text, subjects ?? []) ?? OfPlugins(text, subjects ?? [])) is { } written)
        {
            return written;
        }

        var pieces = new List<(string Text, bool IsName)> { (text, false) };
        foreach (
            var name in (subjects ?? [])
                .Select(NameIn)
                .OfType<string>()
                .Distinct()
                // One name can be a part of another.
                .OrderByDescending(n => n.Length)
        )
        {
            var found = pieces
                .Index()
                .Where(p => !p.Item.IsName)
                .SelectMany(p => PlacesOf(name, p.Item.Text).Select(at => (p.Index, At: at)))
                .Take(2)
                .ToList();
            // Not there, or there twice: then nobody can tell which part of the text it is.
            if (found is not [var (index, start)])
            {
                return Marks.Mixed(text);
            }

            var whole = pieces[index].Text;
            pieces.RemoveAt(index);
            pieces.InsertRange(index, [(whole[..start], false), (name, true), (whole[(start + name.Length)..], false)]);
        }

        // Any other path that no gap names comes from the server or from the owner. And one of our sentences with a place for
        // a name has one, also when the gap forgot to say whose it is.
        return pieces.Any(p => !p.IsName && HasPath(p.Text)) || !pieces.Any(p => p.IsName) && HasPlaceForName(text)
            ? Marks.Mixed(text)
            : string.Concat(pieces.Select(p => p.IsName ? Marks.Of(p.Text) : p.Text));
    }

    /// <summary>The one sentence that names packages, written again. null: it is another one, or not to the letter.</summary>
    private static string? OfPackages(string text, IReadOnlyList<string> subjects)
    {
        const string package = OtherArchives.Package;
        if (subjects.Count == 0 || !subjects.All(s => s.StartsWith(package, StringComparison.Ordinal)))
        {
            return null;
        }

        string[] names = [.. subjects.Select(s => s[package.Length..])];
        return text == OtherArchives.WhatIsUntold(names) ? OtherArchives.WhatIsUntold(names.Select(Marks.Of)) : null;
    }

    /// <summary>A plugin that puts names into its sentences can write them again, and then nobody has to look for the names.</summary>
    private static string? OfPlugins(string text, IReadOnlyList<string> subjects) =>
        PluginList.All.Select(p => p.Marked?.Invoke(text, subjects)).FirstOrDefault(said => said is not null);

    /// <summary>One of our sentences that has no name in it, whatever it is about.</summary>
    internal static bool IsFixed(string text) => WithoutNames.Contains(text) || AboutThings.Contains(Shape(text));

    /// <summary>
    /// What the probes say about things without naming them, with "#" for a number and "@" for folders that we look into on
    /// every server. A new one that is not in here is shown as one that we cannot split.
    /// </summary>
    private static readonly HashSet<string> AboutThings =
    [
        "the details of # container",
        "the details of # containers",
        "which user # container runs as",
        "which user # containers run as",
        "volumes that no container uses",
        "we asked Docker for the image, and it is not there any more",
        "we asked Docker about the image, and could not read its answer",
        "we asked Docker, and it does not have it",
        "we asked Docker, and it refused our question",
        "we asked Docker, and it answered with error #",
        "the answer from Docker was longer than we read",
        "Flux is at work on it right now",
        "it waits for another part of Flux right now",
        "secret-like files behind # link",
        "secret-like files behind # links",
        "we follow no links",
        "secret-like files in # folder or file whose name we cannot read",
        "secret-like files in # folders or files whose name we cannot read",
        "its name is not valid UTF-#, and it is in @",
        "their names are not valid UTF-#, and they are in @",
        "who can read some secret-like files",
        "we asked this system who owns them, and it would not say",
        "it comes from another archive than the system's own, and that one does not say",
    ];

    private static string Shape(string text) =>
        Several().Replace(Digits().Replace(Folder().Replace(text, m => IsOurs(m.Value) ? "@" : m.Value), "#"), "@");

    [GeneratedRegex("[0-9]+", RegexOptions.None, 250)]
    private static partial Regex Digits();

    /// <summary>"/etc, /opt, /root and 2 more"</summary>
    [GeneratedRegex("@(?:, @)*(?: and (?:@|# more))?$", RegexOptions.None, 250)]
    private static partial Regex Several();

    /// <summary>What a plugin says as a whole, with nothing to fill in. One word alone could also be a name.</summary>
    private static readonly HashSet<string> WithoutNames =
    [
        .. Wording
            .All.Where(w =>
                w.Key.StartsWith("plugin.", StringComparison.Ordinal) && !w.Value.Contains('{') && w.Value.Contains(' ')
            )
            .Select(w => w.Value),
    ];

    /// <summary>What a plugin says of a thing of the server, as our words before, between and after what is filled in.</summary>
    private static readonly string[][] WithNames =
    [
        ["the Flux ", " ", ""],
        ["whether an update for ", " closes a known hole"],
        .. Wording
            .All.Where(w =>
                w.Key.StartsWith("plugin.", StringComparison.Ordinal)
                // "plugin.its-name.image". With two parts, "plugin.is_on", the name is the one of the plugin.
                && w.Key.Split('.').Length > 2
                && new[] { "{name}", "{names}", "{images}" }.Any(w.Value.Contains)
            )
            .Select(w => Slot().Split(w.Value)),
    ];

    [GeneratedRegex(@"\{[^}]*\}", RegexOptions.None, 250)]
    private static partial Regex Slot();

    private static bool HasPlaceForName(string text) => WithNames.Any(words => IsMadeOf(text, words));

    /// <summary>All of the words stand in it in this order, the first at its beginning and the last at its end.</summary>
    private static bool IsMadeOf(string text, string[] words)
    {
        var at = 0;
        foreach (var piece in words.SkipLast(1))
        {
            var found = text.IndexOf(piece, at, StringComparison.Ordinal);
            if (found < 0 || at == 0 && found > 0)
            {
                return false;
            }

            at = found + piece.Length;
        }

        return text.Length >= at + words[^1].Length && text.EndsWith(words[^1], StringComparison.Ordinal);
    }

    /// <summary>A folder that we look into on every server is a word of ours, and not a path from there.</summary>
    private static bool HasPath(string text) =>
        text.Contains('/') && Folder().Replace(text, m => IsOurs(m.Value) ? "" : m.Value).Contains('/');

    private static bool IsOurs(string folder) => SecretWalk.Folders.Contains(folder);

    /// <summary>A path that stands between spaces, or before a comma or a colon.</summary>
    [GeneratedRegex(@"(?<!\S)/[^\s,:]+(?![^\s,:])", RegexOptions.None, 250)]
    private static partial Regex Folder();

    /// <summary>
    /// As a probe writes it, and empty when nothing of it can be seen. null: a pattern of ours, or a folder of ours. Any
    /// other "*" is a sign of a name.
    /// </summary>
    private static string? NameIn(string subject)
    {
        var at = subject.IndexOf('/');
        var (kind, rest) = at < 0 ? ("", subject) : (subject[..at], subject[(at + 1)..]);
        var name = (kind, rest) switch
        {
            ("", "*") or ("tcp" or "udp", "*") => null,
            ("certificate", _) when rest.EndsWith("/*", StringComparison.Ordinal) => null, // an address is no name
            ("flux", "*/kustomization/*" or "*/helmrelease/*") => null,
            // The folder in it is a path, and any path that is not ours is looked for by itself.
            ("file", _) when rest.EndsWith("/*", StringComparison.Ordinal) || IsOurs("/" + rest) => null,
            ("file", _) => "/" + rest,
            ("flux", _) => rest[(rest.LastIndexOf('/') + 1)..],
            // All that belongs to this one container.
            ("docker", _) when rest.EndsWith("/*", StringComparison.Ordinal) => rest[..^2],
            _ => rest,
        };
        return name is null ? null : PlainText.Name(name);
    }

    /// <summary>Where it stands as a word of its own.</summary>
    private static IEnumerable<int> PlacesOf(string name, string text)
    {
        if (name == "")
        {
            yield break;
        }

        for (
            var at = text.IndexOf(name, StringComparison.Ordinal);
            at >= 0;
            at = text.IndexOf(name, at + 1, StringComparison.Ordinal)
        )
        {
            var end = at + name.Length;
            if (
                (at == 0 || !char.IsLetterOrDigit(text[at - 1]))
                && (end == text.Length || !char.IsLetterOrDigit(text[end]))
            )
            {
                yield return at;
            }
        }
    }
}
