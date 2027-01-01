using System.Text.RegularExpressions;

namespace Checkup.Redact;

/// <summary>
/// The last line of defence for anything that leaves the process. The first is that the types we decode into
/// have no property for secret values.
/// </summary>
public static partial class Scrubber
{
    public const string Mark = "[removed]";
    private const int Slow = 250;
    private const int ShortestSecret = 6;

    /// <summary>A pattern that has a group named "keep" keeps that part and removes the rest.</summary>
    private static readonly Regex[] Patterns =
    [
        PrivateKey(),
        WebToken(),
        CloudKeyId(),
        HostToken(),
        AddressSignIn(),
        NameSignIn(),
        AddressQuery(),
        PasswordHash(),
        AuthHeader(),
        NamedValue(),
        NamedFlag(),
        LongToken(),
    ];

    public static (string Text, int Removed) Scrub(string text)
    {
        if (text.Length < ShortestSecret)
        {
            return (text, 0);
        }

        var removed = 0;
        try
        {
            foreach (var pattern in Patterns)
            {
                text = pattern.Replace(text, m =>
                {
                    removed++;
                    return m.Groups["keep"].Value + Mark;
                });
            }
            return (text, removed);
        }
        catch (RegexMatchTimeoutException)
        {
            return (Mark, 1); // we could not check it in time, so none of it goes out
        }
    }

    /// <summary>Scrubbed first, then cut: a cut could split a secret so that it is no longer recognised.</summary>
    public static string Short(string text, int max = 200)
    {
        return Cut(Scrub(text).Text.Trim(), max);
    }

    /// <summary>
    /// Cut so that nothing changes when the text is scrubbed once more, as every text is on its way into a file. Half of
    /// our own mark after "password=" would look like a secret again, and the text would grow.
    /// </summary>
    internal static string Cut(string clean, int max)
    {
        var kept = clean.Length <= max ? clean : End(clean, max - 1);
        while (Scrub(kept).Text != kept)
        {
            kept = End(kept, kept.LastIndexOf(' ') is > 0 and var space ? space : kept.Length / 2);
        }

        return kept;
    }

    private static string End(string text, int at)
    {
        if (
            text.IndexOf(Mark, Math.Max(0, at - Mark.Length + 1), StringComparison.Ordinal) is >= 0 and var mark
            && mark < at
        )
        {
            at = mark;
        }

        if (at > 0 && char.IsHighSurrogate(text[at - 1]))
        {
            at--;
        }

        return text[..at] + "…";
    }

    [GeneratedRegex(
        @"-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----.*?(?:-----END [A-Z0-9 ]*PRIVATE KEY-----|\z)",
        RegexOptions.Singleline,
        Slow
    )]
    private static partial Regex PrivateKey();

    [GeneratedRegex(@"eyJ[\w-]+\.[\w-]+\.[\w-]*", RegexOptions.None, Slow)]
    private static partial Regex WebToken();

    [GeneratedRegex(@"(?<![A-Za-z0-9])(?:AKIA|ASIA)[0-9A-Z]{16}(?![A-Za-z0-9])", RegexOptions.None, Slow)]
    private static partial Regex CloudKeyId();

    [GeneratedRegex(
        @"(?<![A-Za-z0-9])(?:gh[pousr]_|github_pat_|glpat-|xox[abeprs]-|sk-|dckr_pat_|npm_)[\w-]{20,}",
        RegexOptions.None,
        Slow
    )]
    private static partial Regex HostToken();

    // Everything up to the last "@": a password may hold "/", ":" or "@" itself.
    [GeneratedRegex(@"(?<keep>://)(?!\[removed\]@[^\s@]*(?!\S))\S+(?=@)", RegexOptions.None, Slow)]
    private static partial Regex AddressSignIn();

    // The same without "://", as in the name of an image: name:password@registry. A tag and a digest look alike:
    // shop:1.4@sha256:0123.
    [GeneratedRegex(
        @"(?<![\w/:.@-])(?<keep>(?!mailto:)[\w.-]+:)(?!//|\[removed\]@)[^\s""',]+(?=@(?!sha\d+:)[A-Za-z0-9\[])",
        RegexOptions.None,
        Slow
    )]
    private static partial Regex NameSignIn();

    [GeneratedRegex(@"(?<keep>[?&][\w.-]+=)(?!\[removed\])[^\s&""']+", RegexOptions.None, Slow)]
    private static partial Regex AddressQuery();

    [GeneratedRegex(@"\$(?:apr1|2[abxy]|[156y])\$[^\s""']+", RegexOptions.None, Slow)]
    private static partial Regex PasswordHash();

    [GeneratedRegex(
        @"(?<keep>\bbearer\s+|authorization[""']?\s*[:=]\s*[""']?basic\s+|\bbasic\s+(?=\S*[0-9=]))[\w.~+/=-]{8,}",
        RegexOptions.IgnoreCase,
        Slow
    )]
    private static partial Regex AuthHeader();

    // password=..., "API_KEY": "...", DB_TOKEN_2: ... The word has to end the name (or go on with _x),
    // so that "token-service:8080" stays as it is. "credential_file:/path" is an id of the reach map.
    [GeneratedRegex(
        @"(?<keep>(?:password|passwd|pwd|passphrase|secret|token|api[_-]?key|access[_-]?key|private[_-]?key|credentials?)(?:_\w+)?[""']?\s*[=:]\s*)(?!\[removed\]|(?<=credential_file:)/|(?:bearer|basic)\s)(?:""[^""]+""|'[^']+'|[^\s""',]+)",
        RegexOptions.IgnoreCase,
        Slow
    )]
    private static partial Regex NamedValue();

    [GeneratedRegex(
        @"(?<keep>(?<![\w-])--?[\w-]*(?:password|passwd|secret|token|key)\s+)(?!\[removed\]|-)\S+",
        RegexOptions.IgnoreCase,
        Slow
    )]
    private static partial Regex NamedFlag();

    // 32 or more letters and digits in one run, with both in it. Image digests, commit ids after a ":" and
    // UUIDs (dashes split them) are ordinary.
    [GeneratedRegex(
        @"(?<![A-Za-z0-9+])(?!(?<=sha256:)[0-9a-f]{64}(?![A-Za-z0-9]))(?!(?<=:|sha-)[0-9a-f]{40}(?![A-Za-z0-9]))(?=[A-Za-z+]*[0-9])(?=[0-9+]*[A-Za-z])[A-Za-z0-9+]{32,}={0,2}(?![A-Za-z0-9])",
        RegexOptions.None,
        Slow
    )]
    private static partial Regex LongToken();
}
