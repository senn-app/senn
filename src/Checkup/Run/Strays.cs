using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Checkup.Run;

/// <summary>
/// Ends what a program left behind. For a second opinion this is the one place where we end anything but the program itself, so
/// it ends only what it can show to be ours: a process whose environment has the tag of this one call. We gave that tag
/// to the program, and a child gets it from its parent. When in doubt, it lives.
/// </summary>
internal static class Strays
{
    /// <summary>The variable that a program gets. Its value is the name of the folder of the call, which no other call has.</summary>
    public const string Tag = "SENN_CALL";

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Only our tests set this. It is asked about each process after the rule has said yes, and it can only say no: it
    /// makes the rule narrower and never wider.
    /// </summary>
    internal static Func<int, byte[], bool>? Fence { get; set; }

    /// <param name="call">The value of the tag.</param>
    public static void End(string call) =>
        Until(() => Choose(Running(), call, Environment.ProcessId), id => EndOne(id, call), Patience);

    /// <summary>The rule, and nothing but the rule: it reads nothing and sends nothing.</summary>
    /// <param name="seen">Each process with its environment as the system has it: entries that end in a zero. null: we may not read it.</param>
    internal static IReadOnlyList<int> Choose(
        IEnumerable<(int Id, byte[]? Environment)> seen,
        string call,
        int ourselves
    )
    {
        var tag = Encoding.UTF8.GetBytes($"{Tag}={call}");
        return call == ""
            ? []
            :
            [
                .. seen.Where(p => p.Id != ourselves && p.Environment is not null && Has(p.Environment, tag))
                    .Select(p => p.Id),
            ];
    }

    /// <summary>The rule for one process that we have just looked at.</summary>
    internal static bool IsOurs(int id, byte[] environment, string call) =>
        Choose([(id, environment)], call, Environment.ProcessId).Count == 1;

    private static bool Has(ReadOnlySpan<byte> environment, ReadOnlySpan<byte> entry)
    {
        while (environment.IndexOf((byte)0) is >= 0 and var end)
        {
            if (environment[..end].SequenceEqual(entry))
            {
                return true;
            }

            environment = environment[(end + 1)..];
        }
        return false;
    }

    /// <summary>
    /// Again until none is found twice in a row: one of them may have started another while we looked, and one that is just
    /// starting another program shows no environment for a moment. What does not show the tag in either look lives.
    /// </summary>
    internal static void Until(Func<IReadOnlyList<int>> find, Action<int> end, TimeSpan patience)
    {
        var clock = Stopwatch.StartNew();
        for (var nothing = 0; ; )
        {
            var found = find();
            nothing = found.Count == 0 ? nothing + 1 : 0;
            foreach (var id in found)
            {
                end(id);
            }

            if (nothing == 2 || clock.Elapsed >= patience)
            {
                return;
            }

            Thread.Sleep(5);
        }
    }

    private static IEnumerable<(int Id, byte[]? Environment)> Running()
    {
        foreach (var entry in Directory.EnumerateDirectories("/proc"))
        {
            if (int.TryParse(Path.GetFileName(entry), NumberStyles.None, CultureInfo.InvariantCulture, out var id))
            {
                yield return (id, EnvironmentOf(id));
            }
        }
    }

    internal static byte[]? EnvironmentOf(int id)
    {
        try
        {
            return File.ReadAllBytes($"/proc/{id.ToString(CultureInfo.InvariantCulture)}/environ");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null; // it ended while we looked, or it is somebody else's
        }
    }

    /// <summary>
    /// The number of a process can be given out again. So we first take hold of the process itself, then ask the rule about
    /// it once more, and send the signal through what we hold: it reaches that one, or nobody.
    /// </summary>
    private static void EndOne(int id, string call)
    {
        // the same numbers on every kind of processor
        const int openProcess = 434,
            signalProcess = 424,
            kill = 9;
        EndOne(
            id,
            call,
            () => Libc.syscall(openProcess, id, 0, 0, 0),
            EnvironmentOf,
            held =>
            {
                using var closes = new SafeFileHandle(held, ownsHandle: true);
            },
            held => Libc.syscall(signalProcess, held, kill, 0, 0)
        );
    }

    /// <summary>The steps and their order, apart from the system, so that a test can walk through them.</summary>
    internal static void EndOne(
        int id,
        string call,
        Func<nint> hold,
        Func<int, byte[]?> environmentOf,
        Action<nint> letGo,
        Action<nint> send
    )
    {
        var held = hold();
        if (held < 0)
        {
            return;
        }

        try
        {
            if (environmentOf(id) is not { } environment || !IsOurs(id, environment, call))
            {
                return;
            }

            if (Fence is { } fence && !fence(id, environment))
            {
                return;
            }

            send(held);
        }
        finally
        {
            letGo(held);
        }
    }
}
