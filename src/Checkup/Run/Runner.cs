using System.Buffers;
using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;
using Checkup.Notes;
using Checkup.Plugins;
using Checkup.Redact;

namespace Checkup.Run;

public readonly record struct CommandId(string Value);

/// <summary>
/// Ok: the program ran to its end, read ExitCode. NotAllowed: id not in the table, or a bad placeholder.
/// Then StderrHead says why. Missing: binary not found. Timeout: killed after the limit. Failed: could not be started for another reason.
/// Stopped: its first line was not what we ask for, so we ended it. Then Stdout is that line and nothing else.
/// </summary>
public enum RunOutcome
{
    Ok,
    NotAllowed,
    Missing,
    Timeout,
    Failed,
    Stopped,
}

public sealed record RunResult(
    RunOutcome Outcome,
    ReadOnlyMemory<byte> Stdout,
    string StderrHead,
    int ExitCode,
    TimeSpan Duration,
    bool Truncated
)
{
    /// <summary>What would help, when we did not start a program because another account could change it. StderrHead says that then.</summary>
    public string? Way { get; init; }
}

/// <summary>The variable part of our commands, and what a scan needs.</summary>
public sealed record RunConfig(string? Kubeconfig)
{
    /// <summary>Where a scan gets an empty folder. null: no scan can be started.</summary>
    public IWorkFolders? Folders { get; init; }

    /// <summary>For root "pro" has one log with a fixed place, and no variable moves it.</summary>
    public bool AsRoot { get; init; } = Probes.FileStat.OwnUser() == 0;
}

public interface IRunner
{
    Task<RunResult> RunAsync(CommandId id, CancellationToken ct);

    /// <summary>The same, held to what a plugin has on its label. One that is held already stays as it is.</summary>
    internal IRunner For(Asker asker);
}

/// <summary>The only code that starts a process.</summary>
public sealed partial class Runner : IRunner, IJudgeRunner, IScanRunner
{
    private const int StdoutCap = 16 << 20;
    private const int StderrCap = 4096;

    internal static readonly string[] SearchPath =
    [
        "/usr/local/sbin",
        "/usr/local/bin",
        "/usr/sbin",
        "/usr/bin",
        "/sbin",
        "/bin",
        "/snap/bin",
    ];

    private readonly Stream _trail;
    private readonly RunConfig _config;
    private readonly IReadOnlyDictionary<CommandId, string[]> _table;
    private readonly TimeSpan _limit;

    /// <summary>The plugin that asks. null: the core, which is held by our tables alone.</summary>
    private Asker? _asker;

    public static Runner Create(Stream trail, RunConfig config) =>
        new(trail, config, CommandTable.All, TimeSpan.FromSeconds(20), ScanTable.All);

    internal Runner(
        Stream trail,
        RunConfig config,
        IReadOnlyDictionary<CommandId, string[]> table,
        TimeSpan limit,
        IReadOnlyList<ScanProgram>? scanners = null
    )
    {
        _trail = trail;
        _config = config;
        _table = table;
        _limit = limit;
        _folders = config.Folders;
        _scanners = scanners ?? [];
    }

    IRunner IRunner.For(Asker asker)
    {
        if (_asker is not null)
        {
            return this;
        }

        var held = (Runner)MemberwiseClone();
        held._asker = asker;
        return held;
    }

    public async Task<RunResult> RunAsync(CommandId id, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!_table.TryGetValue(id, out var template))
        {
            return NotRun(RunOutcome.NotAllowed);
        }

        if (Find(template[0]) is not { } path)
        {
            return NotRun(RunOutcome.Missing);
        }

        if (!IsForUs(path, out var program, out var refused))
        {
            return refused;
        }

        if (!TryFill(template, out var argv, out var held, out var why))
        {
            return NotRun(RunOutcome.NotAllowed) with { StderrHead = why };
        }

        var environment = new Dictionary<string, string> { ["LC_ALL"] = "C", ["PATH"] = string.Join(':', SearchPath) };
        var home = KeepsALog(id) && !_config.AsRoot ? WorkFolder() : null;
        if (home is not null)
        {
            environment["XDG_CACHE_HOME"] = home;
        }

        try
        {
            return await StartAsync(
                new Start(id.Value, path, argv[1..], argv, environment, "/", StdoutCap, _limit)
                {
                    Checked = [.. program, .. held],
                },
                ct
            );
        }
        finally
        {
            if (home is not null)
            {
                _folders!.Remove(home);
            }
        }
    }

    /// <summary>
    /// Nobody named this program, so nobody was asked whose it is. Root starts only what is root's alone. We do not look for
    /// another one in the next folder: the note would speak of a program that is not the one root types.
    /// </summary>
    private static bool IsForUs(
        string path,
        out IReadOnlyList<OnlyOurs.Held> held,
        [NotNullWhen(false)] out RunResult? refused
    )
    {
        (held, refused) = ([], null);
        if (!OnlyOurs.AsRoot)
        {
            return true;
        }

        var way = OnlyOurs.Walk(path);
        if (way is OnlyOurs.Way.Ours(_, var it))
        {
            held = [new OnlyOurs.Held(path, it)];
            return true;
        }

        if (OpenPath.Of(path, way, kind: OpenKind.Installed) is not { } open)
        {
            refused = NotRun(RunOutcome.Missing); // it was there a moment ago
            return false;
        }

        refused = NotRun(RunOutcome.NotAllowed) with
        {
            StderrHead = $"we do not start {PlainText.OneLine(path)}, because {open.Saw(PlainText.OneLine)}",
            Way = open.Place?.Way() ?? Wording.Say("open_way.install"),
        };
        return false;
    }

    /// <summary>Ubuntu's "pro" writes a line for each call to a log in the home folder of whoever runs it.</summary>
    private static bool KeepsALog(CommandId id) => id.Value.StartsWith("pro.", StringComparison.Ordinal);

    /// <summary>null when there is none to be had. Then the program writes where it always does, and we still get its answer.</summary>
    private string? WorkFolder()
    {
        try
        {
            return _folders?.Make();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <param name="Written">The command as it goes into the trail.</param>
    private sealed record Start(
        string Id,
        string Path,
        string[] Args,
        string[] Written,
        IReadOnlyDictionary<string, string> Environment,
        string Folder,
        int Cap,
        TimeSpan Limit
    )
    {
        /// <summary>What the program reads. null: nothing.</summary>
        public ReadOnlyMemory<byte>? Stdin { get; init; }

        /// <summary>Asked as soon as the first line is there. No: the program is ended at once.</summary>
        public Func<ReadOnlyMemory<byte>, bool>? FirstLine { get; init; }

        /// <summary>
        /// Started in a session of its own, and nothing that carries this tag may be there when we are done with it, however
        /// it ended. It is in Environment too. The system ends the program when we are killed ourselves.
        /// </summary>
        public string? Call { get; init; }

        /// <summary>
        /// What somebody named, and what we checked about it: the program, or what it reads. It must still be the same right
        /// before the start. Another account cannot change it any more, but an update by root or by us could be under way.
        /// </summary>
        public IReadOnlyList<OnlyOurs.Held> Checked { get; init; } = [];

        /// <summary>It has a lower priority than everybody else. Only for one with a tag.</summary>
        public bool GivesWay { get; init; }
    }

    private async Task<RunResult> StartAsync(Start it, CancellationToken ct)
    {
        if (Asker.Current is { } plugin && plugin != _asker)
        {
            plugin.RefuseOwn(it.Id);
            return NotRun(RunOutcome.NotAllowed) with
            {
                StderrHead = "a plugin has only the runner that we gave to it",
            };
        }
        if (_asker?.May(it.Id) == false)
        {
            return NotRun(RunOutcome.NotAllowed) with { StderrHead = "it is not on the label of the plugin that asks" };
        }

        var start = new ProcessStartInfo
        {
            FileName = it.Path,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = it.Folder,
            StartDetached = it.Call is not null,
            KillOnParentExit = it.Call is not null,
        };
        foreach (var arg in it.Args)
        {
            start.ArgumentList.Add(arg);
        }

        start.Environment.Clear();
        foreach (var (name, value) in it.Environment)
        {
            start.Environment[name] = value;
        }

        OnlyOurs.ForATest.Value?.BeforeStart?.Invoke();
        if (!it.Checked.All(c => c.IsStill))
        {
            return NotRun(RunOutcome.NotAllowed) with
            {
                StderrHead = "a file changed between our check and the start, so we did not start it",
            };
        }

        var at = DateTimeOffset.UtcNow;
        var clock = Stopwatch.StartNew();
        using var process = new Process { StartInfo = start };
        try
        {
            process.Start();
        }
        catch (Win32Exception e)
        {
            return NotRun(RunOutcome.Failed) with { StderrHead = Scrubber.Scrub(e.Message).Text };
        }

        if (it.GivesWay && it.Call is { } its)
        {
            GiveWay(process.Id, its);
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(it.Limit);
        ReadOnlyMemory<byte>? refused = null;
        Task others = Task.CompletedTask;
        bool Go(ReadOnlyMemory<byte> line)
        {
            if (it.FirstLine is null || it.FirstLine(line))
            {
                return true;
            }

            refused = line.ToArray();
            OnlyOurs.ForATest.Value?.BeforeStop?.Invoke(others);
            limit.Cancel();
            return false;
        }
        var stderr = ReadHead(process.StandardError.BaseStream, StderrCap, limit.Token);
        async Task Ended()
        {
            await process.WaitForExitAsync(limit.Token);
            if (it.Call is { } call)
            {
                Strays.End(call); // else one of them could hold the output open, and we would wait for it
            }
        }
        var stdin = Hand(process, it.Stdin, limit.Token); // while we read, or both could wait for each other
        others = Task.WhenAll(stdin, stderr, Ended());
        var stdout = ReadHead(process.StandardOutput.BaseStream, it.Cap, limit.Token, Go);

        RunResult result;
        RunResult End()
        {
            // .NET would read all of /proc once for each child, and with many of them we would be gone before it is done.
            Kill(process, withChildren: it.Call is null);
            if (it.Call is { } call)
            {
                Strays.End(call);
            }

            // Asked once, and only now: the end of the program can be what shows us the first line.
            var line = refused;
            return NotRun(line is null ? RunOutcome.Timeout : RunOutcome.Stopped) with
            {
                Stdout = line ?? default,
                Duration = clock.Elapsed,
            };
        }
        try
        {
            var all = Task.WhenAll(stdout, others);
            if (OnlyOurs.ForATest.Value?.BeforeAwait is { } beforeAwait)
            {
                await beforeAwait(all);
            }

            // WaitAsync: a child that escaped the kill could keep a pipe open, and we do not wait for it.
            await all.WaitAsync(limit.Token);
            if (refused is not null)
            {
                result = End();
            }
            else
            {
                var (body, cut) = await stdout;
                // It never read the whole question, so what it printed is no answer to it.
                result = new RunResult(
                    await stdin ? RunOutcome.Ok : RunOutcome.Failed,
                    body,
                    Scrubber.Scrub(Encoding.UTF8.GetString((await stderr).Head.Span)).Text,
                    process.ExitCode,
                    clock.Elapsed,
                    cut
                );
            }
        }
        catch (OperationCanceledException)
        {
            result = End();
        }

        // Also when we were stopped from outside: it was started, so it is written down.
        WriteTrail(it, result, at);
        if (result.Outcome == RunOutcome.Timeout)
        {
            ct.ThrowIfCancellationRequested();
        }

        return result;
    }

    /// <summary>Writes what the program is to read, and closes it: nothing we run may wait for more. False when it did not take all of it.</summary>
    private static async Task<bool> Hand(Process process, ReadOnlyMemory<byte>? text, CancellationToken ct)
    {
        try
        {
            if (text is { } bytes)
            {
                await process.StandardInput.BaseStream.WriteAsync(bytes, ct);
            }

            process.StandardInput.Close();
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private bool TryFill(string[] template, out string[] argv, out IReadOnlyList<OnlyOurs.Held> held, out string why)
    {
        (held, why) = ([], "");
        argv = [.. template];
        for (var i = 0; i < argv.Length; i++)
        {
            if (!argv[i].Contains('{'))
            {
                continue;
            }

            if (argv[i] != CommandTable.KubeconfigPlaceholder)
            {
                return false;
            }

            if (KubeconfigCheck.Refusal(_config.Kubeconfig, out var file) is { } refusal)
            {
                why = refusal;
                return false;
            }
            held = [file!];
            argv[i] = file!.Path;
        }
        return true;
    }

    private static string? Find(string name)
    {
        const UnixFileMode anyExecute =
            UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
        if (name.Contains('/'))
        {
            return null;
        }

        foreach (var dir in SearchPath)
        {
            var path = $"{dir}/{name}";
            if (File.Exists(path) && (File.GetUnixFileMode(path) & anyExecute) != 0)
            {
                return path;
            }
        }
        return null;
    }

    /// <summary>Keeps the first <paramref name="cap"/> bytes and reads the rest away, so the program can finish.</summary>
    private static async Task<(ReadOnlyMemory<byte> Head, bool Cut)> ReadHead(
        Stream from,
        int cap,
        CancellationToken ct,
        Func<ReadOnlyMemory<byte>, bool>? firstLine = null
    )
    {
        var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            var kept = new MemoryStream();
            var cut = false;
            int n;
            while ((n = await from.ReadAsync(buffer, ct)) > 0)
            {
                var take = (int)Math.Min(n, cap - kept.Length);
                var before = (int)kept.Length;
                kept.Write(buffer, 0, take);
                cut |= take < n;
                // Only in what is new: an answer of 64 MB can be one line, and it comes in thousands of parts.
                if (firstLine is null || buffer.AsSpan(0, take).IndexOf((byte)'\n') is var end && end < 0 && !cut)
                {
                    continue;
                }

                var go = firstLine(kept.GetBuffer().AsMemory(0, end < 0 ? (int)kept.Length : before + end));
                firstLine = null; // asked once
                if (!go)
                {
                    break;
                }
            }
            if (firstLine is not null && kept.Length > 0)
            {
                firstLine(kept.GetBuffer().AsMemory(0, (int)kept.Length)); // one line without an end
            }

            return (kept.GetBuffer().AsMemory(0, (int)kept.Length), cut);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static void Kill(Process process, bool withChildren)
    {
        try
        {
            process.Kill(entireProcessTree: withChildren);
            process.WaitForExit(500); // the system needs a moment, and we may be about to end ourselves
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception or AggregateException)
        {
            // Already gone, or not ours to stop. Either way we stop waiting for it.
        }
    }

    private static RunResult NotRun(RunOutcome outcome) => new(outcome, default, "", -1, TimeSpan.Zero, false);

    private void WriteTrail(Start it, RunResult result, DateTimeOffset at)
    {
        var line = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(line))
        {
            json.WriteStartObject();
            json.WriteString("id", it.Id);
            json.WriteStartArray("argv");
            foreach (var arg in it.Written)
            {
                json.WriteStringValue(Scrubber.Scrub(arg).Text);
            }

            json.WriteEndArray();
            json.WriteNumber("exit", result.ExitCode);
            json.WriteNumber("ms", (long)result.Duration.TotalMilliseconds);
            json.WriteNumber("bytes", result.Stdout.Length);
            if (it.Stdin is { } stdin)
            {
                json.WriteNumber("stdin_bytes", stdin.Length);
            }

            json.WriteString("at", at);
            json.WriteEndObject();
        }
        line.Write("\n"u8);
        lock (_trail)
        {
            _trail.Write(line.WrittenSpan);
        }
    }
}
