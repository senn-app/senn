using System.Text.RegularExpressions;
using Checkup.Probes;

namespace Checkup.Run;

/// <param name="ListFolder">Where the owner keeps the lists of known holes. We never write there.</param>
/// <param name="ImageId">null: only ask which version it is.</param>
/// <param name="Extras">Words that the program's row names.</param>
/// <param name="Limit">For a scan. Asking for the version has a limit of its own.</param>
public sealed record ScanCall(
    string ProgramPath,
    string ListFolder,
    string? ImageId,
    IReadOnlyList<string> Extras,
    TimeSpan Limit
);

public interface IScanRunner
{
    Task<RunResult> ScanAsync(ScanProgram program, ScanCall call, CancellationToken ct);

    /// <summary>How many bytes are free where a scan keeps its copy of the image.</summary>
    long Room { get; }
}

/// <summary>The third kind of program we start: it looks into one image, and only somebody who set one up has one.</summary>
public sealed partial class Runner
{
    /// <summary>What it says about one usual image can be 19 MB. No other program prints as much.</summary>
    private const int ScanCap = 64 << 20;

    private const string Home = "home",
        Temporary = "tmp";
    private static readonly TimeSpan VersionLimit = TimeSpan.FromSeconds(20);

    private readonly IReadOnlyList<ScanProgram> _scanners = [];

    /// <param name="anyLimit">For a test that does not want to wait for the shortest limit there is.</param>
    internal Runner(Stream trail, IWorkFolders folders, IReadOnlyList<ScanProgram> scanners, bool anyLimit = false)
        : this(trail, new RunConfig(null), new Dictionary<CommandId, string[]>(), ShortestLimit) =>
        (_folders, _scanners, _anyLimit) = (folders, ScanTable.Of(scanners), anyLimit);

    /// <summary>
    /// Lowers every thread of every process in the group, and what they start later gets it from them. .NET would lower only
    /// the first thread. If it does not work, the scan is only less polite.
    /// </summary>
    internal static void GiveWay(int id, string call) => GiveWay(id, call, Strays.EnvironmentOf, group =>
        {
            const int ofGroup = 1; // PRIO_PGRP
            _ = Libc.setpriority(ofGroup, (uint)group, 10);
        });

    /// <summary>
    /// Only for a process that shows the mark of this call, looked up right before. 0 would be our own group. When in
    /// doubt, everybody keeps the priority they have.
    /// </summary>
    internal static void GiveWay(int id, string call, Func<int, byte[]?> environmentOf, Action<int> lower)
    {
        if (id < 2)
        {
            return;
        }

        for (var look = 0; look < 20; look++)
        {
            if (environmentOf(id) is { Length: > 0 } environment)
            {
                if (Strays.IsOurs(id, environment, call))
                {
                    lower(id);
                }

                return;
            }
            Thread.Sleep(1); // one that is just starting another program shows none for a moment
        }
    }

    public long Room => _folders?.Room ?? 0;

    internal static TimeSpan LimitOf(ScanCall call) => call.ImageId is null ? VersionLimit : Within(call.Limit);

    public async Task<RunResult> ScanAsync(ScanProgram program, ScanCall call, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_folders is null || !_scanners.Any(s => ReferenceEquals(s, program)))
        {
            return NotRun(RunOutcome.NotAllowed) with { StderrHead = "this program is not in our list" };
        }

        if (JudgeCheck.Path(program.Program, call.ProgramPath, out var held) is { } path)
        {
            return NotRun(File.Exists(call.ProgramPath) ? RunOutcome.NotAllowed : RunOutcome.Missing) with
            {
                StderrHead = path,
            };
        }

        IReadOnlyList<OnlyOurs.Held> lists = [];
        if (
            (
                ScanCheck.Image(call.ImageId)
                ?? ScanCheck.Extras(program, call)
                ?? ScanCheck.Lists(program, call, out lists)
            ) is
            { } why
        )
        {
            return NotRun(RunOutcome.NotAllowed) with { StderrHead = why };
        }

        string[] written = call.ImageId is { } image
            ? [.. program.ScanArgv[..^1], .. call.Extras.SelectMany(e => program.Extras[e]), image]
            : program.VersionArgv;
        string[] args = [.. written.Select(a => a == ScanTable.ListPlaceholder ? call.ListFolder : a)];

        string folder;
        try
        {
            folder = _folders.Make(Home, Temporary);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return NotRun(RunOutcome.Failed) with { StderrHead = "we could not make an empty folder to start it in" };
        }
        var environment = new Dictionary<string, string>(program.FixedEnv)
        {
            ["LC_ALL"] = "C",
            ["PATH"] = string.Join(':', SearchPath),
            ["HOME"] = Path.Combine(folder, Home),
            ["TMPDIR"] = Path.Combine(folder, Temporary),
            [Strays.Tag] = Path.GetFileName(folder),
        };
        try
        {
            return await StartAsync(
                new Start(
                    "scan." + program.Id,
                    call.ProgramPath,
                    args,
                    [call.ProgramPath, .. written],
                    environment,
                    folder,
                    ScanCap,
                    _anyLimit ? call.Limit : LimitOf(call)
                )
                {
                    Call = environment[Strays.Tag],
                    GivesWay = true,
                    Checked = [held!, .. lists],
                },
                ct
            );
        }
        finally
        {
            _folders.Remove(folder);
        }
    }
}

/// <summary>What must hold before we start such a program. Each says in plain words why not, or null.</summary>
internal static partial class ScanCheck
{
    public static string? Image(string? id) => id is null || ImageId().IsMatch(id) ? null : "this is no id of an image";

    public static string? Extras(ScanProgram program, ScanCall call) =>
        call.Extras.Any(e => !program.Extras.ContainsKey(e)) ? $"{program.Program} does not know one of the extras"
        : call.ImageId is null && call.Extras.Count > 0 ? "extras are only for a scan"
        : null;

    /// <summary>
    /// The version may be asked for without a list: then the program tells which one is missing. A scan may not. It could
    /// find nothing, and that would look like no holes.
    /// </summary>
    /// <param name="held">What was checked: the folder, and each file in it that is there.</param>
    public static string? Lists(ScanProgram program, ScanCall call, out IReadOnlyList<OnlyOurs.Held> held)
    {
        held = [];
        var folder = call.ListFolder;
        if (folder.Contains('\0') || !Path.IsPathRooted(folder) || Path.GetFullPath(folder) != folder)
        {
            return "the path of the lists must be a full one";
        }

        const string noFolder = "there is no such folder with lists";
        if (FileStat.IsFolder(folder) is not true)
        {
            return noFolder;
        }

        var way = OnlyOurs.Walk(folder);
        if (OnlyOurs.InWords(way) is { } open)
        {
            return Lists((open.What.Replace("the file", "the folder"), open.Why), "these lists");
        }

        if (way is not OnlyOurs.Way.Ours(var top, { IsFolder: true } it))
        {
            return noFolder;
        }

        var all = new List<OnlyOurs.Held> { new(folder, it) };
        foreach (var file in program.ListFiles)
        {
            var path = Path.Combine(folder, file);
            var there = OnlyOurs.Walk(path);
            // For a file that is not there it is about whether somebody else could put one there.
            if (there is OnlyOurs.Way.NotThere && HasLink(folder, file))
            {
                return $"{file} leads out of the folder with the lists, so we do not use them";
            }

            if (Lists(OnlyOurs.InWords(there), file) is { } why)
            {
                return why;
            }

            if (there is OnlyOurs.Way.Ours(var end, var facts))
            {
                if (!(end + "/").StartsWith(top + "/", StringComparison.Ordinal))
                {
                    return $"{file} leads out of the folder with the lists, so we do not use them";
                }

                if (!facts.IsRegular)
                {
                    return $"{file} is no file, so we do not use these lists";
                }

                all.Add(new(path, facts));
            }
            else if (
                call.ImageId is not null
                && !(program.DoesWithout.TryGetValue(file, out var extra) && call.Extras.Contains(extra))
            )
            {
                return $"there is no {file} in the folder with the lists";
            }
        }
        held = all;
        return null;
    }

    internal static string? Lists((string What, string Why)? refusal, string of) =>
        refusal switch
        {
            null => null,
            ("", _) => $"we cannot tell who can change {of}, so we do not use the lists",
            var (what, why) => $"others could change {of} ({what} {why}), so we do not use the lists",
        };

    /// <summary>For a file that is not there: whether a link stands on the way to it.</summary>
    private static bool HasLink(string folder, string file)
    {
        var at = folder;
        return file.Split('/').Any(part => new FileInfo(at = Path.Combine(at, part)).LinkTarget is not null);
    }

    [GeneratedRegex(@"\Asha256:[0-9a-f]{64}\z", RegexOptions.CultureInvariant, 250)]
    private static partial Regex ImageId();
}
