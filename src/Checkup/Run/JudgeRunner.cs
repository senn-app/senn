using System.Text.RegularExpressions;
using Checkup.Probes;

namespace Checkup.Run;

/// <param name="KeyEnv">The name of the one variable of ours that the program gets too.</param>
public sealed record JudgeCall(string ProgramPath, string? Model, string? KeyEnv, TimeSpan Limit);

public interface IJudgeRunner
{
    Task<RunResult> AskAsync(JudgeProgram program, JudgeCall call, ReadOnlyMemory<byte> stdin, CancellationToken ct);
}

/// <summary>An empty folder for one call, and its end. RecordStore makes them, because nobody else writes under the data folder.</summary>
public interface IWorkFolders
{
    /// <param name="inside">Empty folders to make in it.</param>
    string Make(params string[] inside);
    void Remove(string folder);

    /// <summary>How many bytes are free where they are made. 0 when nobody can say.</summary>
    long Room { get; }
}

/// <summary>The second kind of program we start: it gets a text, and only somebody who turned a second opinion on has one.</summary>
public sealed partial class Runner
{
    private const int AnswerCap = 1 << 20;
    private static readonly TimeSpan ShortestLimit = TimeSpan.FromSeconds(30),
        LongestLimit = TimeSpan.FromSeconds(600);

    private readonly IWorkFolders? _folders;
    private readonly bool _anyLimit;
    private readonly Func<string, string?> _ourEnvironment = Environment.GetEnvironmentVariable;

    /// <summary>Of the settings, but never shorter or longer than we allow.</summary>
    internal static TimeSpan Within(TimeSpan limit) =>
        TimeSpan.FromTicks(Math.Clamp(limit.Ticks, ShortestLimit.Ticks, LongestLimit.Ticks));

    public static Runner ForJudge(Stream trail, IWorkFolders folders) =>
        new(trail, folders, Environment.GetEnvironmentVariable);

    /// <param name="anyLimit">For a test that does not want to wait for the shortest limit there is.</param>
    internal Runner(Stream trail, IWorkFolders folders, Func<string, string?> environment, bool anyLimit = false)
        : this(trail, new RunConfig(null), new Dictionary<CommandId, string[]>(), ShortestLimit) =>
        (_folders, _ourEnvironment, _anyLimit) = (folders, environment, anyLimit);

    public async Task<RunResult> AskAsync(
        JudgeProgram program,
        JudgeCall call,
        ReadOnlyMemory<byte> stdin,
        CancellationToken ct
    )
    {
        ct.ThrowIfCancellationRequested();
        if (
            (
                JudgeCheck.Path(program.Program, call.ProgramPath, out var held)
                ?? JudgeCheck.Model(call.Model)
                ?? JudgeCheck.KeyEnv(program, call.KeyEnv)
            ) is
            { } why
        )
        {
            return NotRun(File.Exists(call.ProgramPath) ? RunOutcome.NotAllowed : RunOutcome.Missing) with
            {
                StderrHead = why,
            };
        }

        if (_folders is null)
        {
            return NotRun(RunOutcome.NotAllowed) with { StderrHead = "there is no folder to start it in" };
        }

        var environment = new Dictionary<string, string>(program.FixedEnv)
        {
            ["LC_ALL"] = "C",
            ["PATH"] = string.Join(':', [.. SearchPath, Path.GetDirectoryName(call.ProgramPath)!]),
            ["HOME"] = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        };
        if (call.KeyEnv is { } key && _ourEnvironment(key) is { Length: > 0 } value)
        {
            environment[key] = value;
        }

        string[] args =
        [
            .. program.Argv,
            .. call.Model is null
                ? []
                : program.ModelArgv.Select(a => a == JudgeTable.ModelPlaceholder ? call.Model : a),
        ];
        string[] written =
        [
            call.ProgramPath,
            .. args.Select(a =>
                a == Judge.JudgePrompt.Policy ? "<policy>"
                : a == Judge.JudgePrompt.Schema ? "<schema>"
                : a
            ),
        ];
        var limit = _anyLimit ? call.Limit : Within(call.Limit);

        string folder;
        try
        {
            folder = _folders.Make();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return NotRun(RunOutcome.Failed) with { StderrHead = "we could not make an empty folder to start it in" };
        }
        environment[Strays.Tag] = System.IO.Path.GetFileName(folder);
        try
        {
            return await StartAsync(
                new Start("judge." + program.Id, call.ProgramPath, args, written, environment, folder, AnswerCap, limit)
                {
                    Stdin = stdin,
                    Call = environment[Strays.Tag],
                    FirstLine = program.FirstLine,
                    Checked = [held!],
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
internal static partial class JudgeCheck
{
    private const string NoSuchProgram = "there is no such program";

    public static string? Path(JudgeProgram program, string path) => Path(program.Program, path);

    /// <param name="name">The file name the path must end in.</param>
    public static string? Path(string name, string path) => Path(name, path, out _);

    /// <param name="held">What was checked. null when it cannot be used.</param>
    public static string? Path(string name, string path, out OnlyOurs.Held? held)
    {
        held = null;
        if (path.Contains('\0') || !System.IO.Path.IsPathRooted(path) || System.IO.Path.GetFullPath(path) != path)
        {
            return "the path of the program must be a full one";
        }

        if (System.IO.Path.GetFileName(path) != name)
        {
            return $"the path must end in {name}";
        }

        if (!FileStat.IsRegular(path))
        {
            return NoSuchProgram;
        }

        var way = OnlyOurs.Walk(path);
        if (way is OnlyOurs.Way.Ours(_, { IsRegular: true } it))
        {
            held = new OnlyOurs.Held(path, it);
            return null;
        }

        return OnlyOurs.InWords(way) switch
        {
            null => NoSuchProgram, // it was there a moment ago, or it is something else by now
            ("", _) => "we cannot tell who can change this program, so we do not start it",
            var (what, why) => $"others could put another program in its place ({what} {why}), so we do not start it",
        };
    }

    public static string? Model(string? name) =>
        name is null || ModelName().IsMatch(name) ? null : "this is no name of a model";

    public static string? KeyEnv(JudgeProgram? program, string? name) =>
        name is null ? null
        : !VariableName().IsMatch(name) ? "this is no name of a variable: capital letters, digits and _"
        // These would change what is started or how, and are no place for a key.
        : name is "HOME" or "PATH" or "LC_ALL"
        || name.StartsWith("LD_", StringComparison.Ordinal)
        || program?.FixedEnv.ContainsKey(name) == true
            ? "this variable is not for a key"
        : !name.EndsWith("KEY", StringComparison.Ordinal) && !name.EndsWith("TOKEN", StringComparison.Ordinal)
            ? "the name of the variable must end in KEY or TOKEN"
        : null;

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9._:/-]{0,63}\z", RegexOptions.CultureInvariant, 250)]
    private static partial Regex ModelName();

    [GeneratedRegex(@"\A[A-Z][A-Z0-9_]{0,63}\z", RegexOptions.CultureInvariant, 250)]
    private static partial Regex VariableName();
}
