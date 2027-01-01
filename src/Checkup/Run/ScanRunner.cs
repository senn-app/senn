using System.Diagnostics;
using System.Globalization;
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

    /// <summary>How many times at most we ask: the first call and three more.</summary>
    internal const int GiveWayRounds = 4;

    /// <summary>The priority of a scan. A higher number gives way to more.</summary>
    private const int Polite = 10;

    /// <summary>So many threads we look at in a round. A program can start new ones as long as we look.</summary>
    private const int MostThreads = 1000;

    /// <summary>
    /// How long we wait for the mark of a program that we have just started. The longest we saw was 15 ms on a busy server,
    /// and 60 ms with 16 busy loops on one core. Nobody waits so long for a program that has ended.
    /// </summary>
    private static readonly TimeSpan UntilItShows = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// Lowers every thread of every process in the group, and what they start later gets it from them. Before each call
    /// we read the priorities of the started process's own threads, and we ask only while one is better than it should
    /// be. We do not conclude it from ours: each of our threads has its own, and .NET starts programs from one that we do
    /// not see. We ask a few times at most: a thread that is born while the kernel walks the group can keep the old one.
    /// So it is very likely, and no promise. .NET would lower only the first thread. We do not look at all threads when
    /// there are very many. The program's children in the group are lowered by the call too, but we do not look at them.
    /// If it does not work, the scan is only less polite.
    /// </summary>
    internal static void GiveWay(int id, string call) =>
        GiveWay(
            id,
            call,
            Strays.EnvironmentOf,
            group =>
            {
                const int ofGroup = 1; // PRIO_PGRP
                _ = Libc.setpriority(ofGroup, (uint)group, Polite);
            },
            ThreadsOf,
            IsThere
        );

    /// <summary>
    /// Only for a process that shows the mark of this call, looked up right before every call. Ids below 2 and our own
    /// are refused. 0 would be our own group. When in doubt, everybody keeps the priority they have. A program that gives
    /// way as much already is left alone: for root the call would give it a better priority again.
    /// <para>
    /// A program that is just starting still shows the environment of whoever started it, which is ours, and then none for
    /// a moment. On a busy server that takes many milliseconds. So in the first round another environment is no answer
    /// yet: we look again until the mark shows, the program has ended, or the time is up. A stranger looks the same to us,
    /// and then we have only looked for longer. In a later round the mark was there before, so one look is enough.
    /// </para>
    /// <para>
    /// Each time we read the priorities, then look at the mark, then call, and wait for nothing in between. So a program
    /// that lowers itself while we wait for its mark is very likely left alone too. It is no promise: it can still do so
    /// between what we read and the call. One that lowers itself by a step after we asked, as <c>nice</c> does, ends
    /// lower than both.
    /// </para>
    /// </summary>
    internal static void GiveWay(
        int id,
        string call,
        Func<int, byte[]?> environmentOf,
        Action<int> lower,
        Func<int, IReadOnlyList<int>> threadsOf,
        Func<int, bool> isThere
    )
    {
        if (id < 2 || id == Environment.ProcessId)
        {
            return;
        }

        Answer Ask(bool first) => LowerOnce(id, call, environmentOf, lower, threadsOf, first);

        var answer = UntilTheMarkShows(() => Ask(first: true), () => isThere(id));
        for (var round = 1; round < GiveWayRounds && answer == Answer.Lowered; round++)
        {
            answer = Ask(first: false);
        }
    }

    private enum Answer
    {
        Lowered,
        GivesWayAlready,
        NoMark,
    }

    /// <summary>Reads the priorities, looks at the mark, and calls. It never waits.</summary>
    private static Answer LowerOnce(
        int id,
        string call,
        Func<int, byte[]?> environmentOf,
        Action<int> lower,
        Func<int, IReadOnlyList<int>> threadsOf,
        bool first
    )
    {
        var threads = threadsOf(id);
        var unseen = first && threads.Count == 0; // then we ask once
        if (!unseen && !threads.Any(nice => nice < Polite))
        {
            return Answer.GivesWayAlready;
        }

        if (environmentOf(id) is not { } environment || !Strays.IsOurs(id, environment, call))
        {
            return Answer.NoMark;
        }

        lower(id);
        return Answer.Lowered;
    }

    /// <summary>Asks again while there is no mark, the program is there, and the time is not up.</summary>
    private static Answer UntilTheMarkShows(Func<Answer> ask, Func<bool> isThere)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            var last = clock.Elapsed >= UntilItShows; // read before we ask: when we were held up ourselves, we still ask once more
            var answer = ask();
            if (answer != Answer.NoMark || last || !isThere())
            {
                return answer;
            }

            Thread.Sleep(1);
        }
    }

    /// <summary>Not one that has ended and only waits until somebody asks how: it never shows an environment again.</summary>
    internal static bool IsThere(int id)
    {
        try
        {
            var stat = File.ReadAllText($"/proc/{id.ToString(CultureInfo.InvariantCulture)}/stat");
            return stat.Split(") ")[^1] is not ['Z' or 'X', ..];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static IReadOnlyList<int> ThreadsOf(int id)
    {
        var priorities = new List<int>();
        try
        {
            foreach (
                var task in Directory
                    .EnumerateDirectories($"/proc/{id.ToString(CultureInfo.InvariantCulture)}/task")
                    .Take(MostThreads)
            )
            {
                try
                {
                    if (NiceOf(File.ReadAllText(task + "/stat")) is { } nice)
                    {
                        priorities.Add(nice);
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // it ended while we looked
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // the process ended, or we cannot look: there is no thread left to ask again for
        }

        return priorities;
    }

    /// <summary>The name in the line can have spaces and brackets in it, so we count from its end. null: we cannot read it.</summary>
    internal static int? NiceOf(string stat) =>
        stat.Split(") ")[^1].Split(' ') is { Length: > 16 } fields
        && int.TryParse(fields[16], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var nice)
            ? nice
            : null;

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
