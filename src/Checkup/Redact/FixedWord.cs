using System.Text.RegularExpressions;

namespace Checkup.Redact;

/// <summary>
/// For fields that hold one word of a fixed set, like "CrashLoopBackOff". A sentence somebody else wrote can quote a
/// secret, so whatever does not look like such a word is not kept.
/// </summary>
internal static partial class FixedWord
{
    public const string Other = "other";

    public static string Of(string? text) =>
        string.IsNullOrEmpty(text) ? ""
        : Word().IsMatch(text) ? text
        : Other;

    [GeneratedRegex(@"^[A-Za-z][A-Za-z_]{0,63}$", RegexOptions.CultureInvariant, 250)]
    private static partial Regex Word();
}
