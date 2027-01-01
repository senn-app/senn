using System.Text;
using System.Text.RegularExpressions;
using Checkup.Probes;

namespace Checkup.Run;

/// <summary>
/// A kubeconfig can name a program that kubectl starts to sign in (exec, auth-provider). That would be a command
/// that is not in our table, so we refuse such a file. We have no YAML reader, so this looks for the words, and says
/// no when the file holds anything that could hide them. kubectl opens the file again after us, so we also say no when
/// somebody else could change it in between.
/// </summary>
internal static partial class KubeconfigCheck
{
    private const long MaxFile = 1 << 20;
    private const string CannotBeRead = "the kubeconfig we were given cannot be read";

    /// <param name="accounts">Who is in which group. Read from this system unless a test brings its own.</param>
    /// <returns>null: it can be used. Else why not, in plain words.</returns>
    public static string? Refusal(
        string? path,
        Accounts? accounts = null,
        Func<string, FileStat.Facts?>? look = null
    ) => Refusal(path, out _, accounts, look);

    /// <param name="file">What was checked. null when it cannot be used.</param>
    public static string? Refusal(
        string? path,
        out OnlyOurs.Held? file,
        Accounts? accounts = null,
        Func<string, FileStat.Facts?>? look = null
    )
    {
        file = null;
        if (string.IsNullOrEmpty(path))
        {
            return "we were given no kubeconfig";
        }

        if (!Path.Exists(path) && path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).Length > 1)
        {
            return "we were given several kubeconfig files, and we read one file only";
        }

        path = Path.GetFullPath(path); // as kubectl gets it
        if (OnlyOurs.IsMissing(path)) // before who could change it: there is nothing to change
        {
            return "there is no file where the kubeconfig should be";
        }

        var way = OnlyOurs.Walk(path, accounts, look);
        if (OnlyOurs.InWords(way) is { } open)
        {
            return open.What == "" ? "we cannot tell who can change the kubeconfig we were given, so we do not use it"
                : way is OnlyOurs.Way.Open { By: OnlyOurs.Changer.List }
                    ? $"{open.What} {open.Why}, which can let other accounts change this kubeconfig, so we do not use it"
                : $"this kubeconfig can be changed by others while we work ({open.What} {open.Why}), so we do not use it";
        }

        if (way is not OnlyOurs.Way.Ours(_, var it))
        {
            return CannotBeRead;
        }

        string text;
        try
        {
            text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(RegularFile.ReadBytes(path, MaxFile));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return CannotBeRead;
        }
        if (text == "")
        {
            return "the kubeconfig we were given is empty";
        }

        if (RunsAProgram().IsMatch(text))
        {
            return "this kubeconfig names a program to sign in, or uses that word (exec or auth-provider), and we start no program that is not in our list";
        }
        // "\u0065xec" is "exec" too, and so is the same word in another encoding or behind a YAML tag (!!binary).
        if (text.Any(c => c is '\\' or '!' || char.IsControl(c) && c is not ('\n' or '\r' or '\t')))
        {
            return "this kubeconfig holds signs that could hide a program to run, so we do not use it";
        }

        file = new OnlyOurs.Held(path, it);
        return null;
    }

    [GeneratedRegex(
        @"(?<![A-Za-z0-9_])exec(?![A-Za-z0-9_])|auth-provider",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        250
    )]
    private static partial Regex RunsAProgram();
}
