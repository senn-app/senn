using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Checkup.Crypto;
using Checkup.Probes;
using Checkup.Run;
using static Checkup.Plugins.KnownHoles.KnownHoles;

namespace Checkup.Plugins.KnownHoles;

/// <summary>What can be known before a scan, for a visit and for turning it on: which scanner it is, and how old its lists are.</summary>
/// <param name="List">When the main list was made. null: there is none.</param>
/// <param name="JavaList">The same for the list for Java.</param>
internal sealed partial record Setup(string Sha, Version Version, DateTimeOffset? List, DateTimeOffset? JavaList)
{
    public const string KeptSha = "program_sha256";

    /// <summary>Why there can be no scan. Way: what would help, if we know something.</summary>
    internal sealed record Trouble(Sight Sight, string Why, string? Way = null)
    {
        /// <summary>When Why speaks of one image: the same of several.</summary>
        public string? WhyOfSeveral { get; init; }
    }

    public static ScanProgram Row => ScanTable.All.Single(r => r.Program == TrivyRow.Name);

    /// <param name="kept">What its file was when the owner turned it on. null: this is that moment.</param>
    public static async Task<(Setup? Ready, Trouble? Not)> LookAsync(
        IScanRunner runner,
        PluginChoice choice,
        string? kept,
        CancellationToken ct
    )
    {
        var program = choice.Values[KnownHoles.Program];
        var (sha, bad) = await FileAsync(program, kept, ct);
        if (sha is null)
        {
            return (null, bad);
        }

        var result = await runner.ScanAsync(
            Row,
            new ScanCall(program, choice.Values[KnownHoles.List], null, [], TimeSpan.Zero),
            ct
        );
        if (Wrong(result) is { } wrong)
        {
            return (null, wrong);
        }

        WireVersion? answer;
        try
        {
            answer = JsonSerializer.Deserialize(result.Stdout.Span, TrivyJson.Default.WireVersion);
        }
        catch (JsonException)
        {
            answer = null;
        }
        if (answer is null)
        {
            return (null, new Trouble(Sight.Failed, Say("no_form")));
        }

        if (Number().Match(answer.Version ?? "") is not { Success: true } match)
        {
            return (null, new Trouble(Sight.Failed, Say("no_version")));
        }

        int Part(int n) => int.Parse(match.Groups[n].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture);
        var version = new Version(Part(1), Part(2), Part(3));
        if (version < Row.OldestWeRead)
        {
            return (
                null,
                new Trouble(Sight.Failed, Say("too_old", ("version", Row.OldestWeRead.ToString())), Say("too_old.way"))
            );
        }

        // The answer names a list also when only the small file about it is there. So we look for the files too.
        DateTimeOffset? From(WireList? list, IEnumerable<string> files) =>
            list?.UpdatedAt is { Year: > 1 } at && files.All(f => IsThere(choice, f)) ? at : null;
        return (
            new Setup(
                sha,
                version,
                From(answer.VulnerabilityDB, Row.ListFiles.Except(Row.DoesWithout.Keys)),
                From(answer.JavaDB, Row.DoesWithout.Keys)
            ),
            null
        );
    }

    /// <summary>Which file it is, or why it must not be started. Asked again before each start, because it can change during a visit.</summary>
    internal static async Task<(string? Sha, Trouble? Not)> FileAsync(
        string program,
        string? kept,
        CancellationToken ct
    )
    {
        if (!File.Exists(program))
        {
            return (null, Gone);
        }

        try
        {
            var sha = await ShaOf(program, ct);
            return kept is null || kept == sha
                ? (sha, null)
                : (null, new Trouble(Sight.NotAllowed, Say("changed"), Say("changed.way")));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (null, new Trouble(Sight.NotAllowed, Say("unreadable")));
        }
    }

    private static Trouble Gone => new(Sight.ToolMissing, Say("gone"), Say("gone.way"));

    /// <summary>What its error output says stays unread: it is long, and it may quote what it read. Only our own runner's words are used.</summary>
    internal static Trouble? Wrong(RunResult result) =>
        result.Outcome switch
        {
            RunOutcome.Ok => result.Truncated ? new(Sight.Failed, Say("too_long"))
            : Row.DoneCodes.Contains(result.ExitCode) ? null
            : new(Sight.Failed, Say("error")),
            RunOutcome.NotAllowed => new(
                Sight.NotAllowed,
                result.StderrHead is { Length: > 0 } why ? why : Say("not_allowed")
            ),
            RunOutcome.Missing => Gone,
            RunOutcome.Timeout => new(Sight.Failed, Say("too_slow")),
            _ => new(Sight.Failed, Say("no_start")),
        };

    private static async Task<string> ShaOf(string path, CancellationToken ct)
    {
        await using var file = RegularFile.Open(path, long.MaxValue);
        return "sha256:" + Convert.ToHexStringLower(await Sha256.HashAsync(file, ct)); // with the word before it, it does not look like a secret
    }

    [GeneratedRegex(@"\Av?([0-9]{1,6})\.([0-9]{1,6})\.([0-9]{1,6})(?![0-9])", RegexOptions.CultureInvariant, 250)]
    private static partial Regex Number();
}
