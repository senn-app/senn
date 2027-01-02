using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Checkup.Records;

/// <summary>
/// Only one of us at a time changes something in a folder. The lock is on the folder itself, so there is no file for it that
/// could be left behind or taken away. The system lets go of it when the program ends, however that happens.
/// </summary>
internal static class FolderLock
{
    // LOCK_EX, LOCK_NB, LOCK_UN
    private const int ForUsAlone = 2,
        DoNotWait = 4,
        LetGo = 8;

    /// <summary>For a test: called each time that somebody has to wait here.</summary>
    internal static readonly AsyncLocal<Action?> Waiting = new();

    /// <summary>For a test: called while Works holds the folder.</summary>
    internal static readonly AsyncLocal<Action?> Holding = new();

    /// <summary>Waits for another one, which needs only a moment. Throws an IOException when it cannot be had.</summary>
    public static IDisposable Take(string folder, TimeSpan? patience = null)
    {
        var limit = patience ?? TimeSpan.FromSeconds(10);
        var waited = Stopwatch.StartNew();
        var held = Hold(folder);
        try
        {
            while (true)
            {
                if (Libc.flock(held.File, ForUsAlone | DoNotWait) == 0)
                {
                    return held;
                }

                if (Marshal.GetLastPInvokeError() != Libc.WouldBlock || waited.Elapsed > limit)
                {
                    throw new IOException("the folder cannot be locked");
                }
                Waiting.Value?.Invoke();
                Thread.Sleep(5);
            }
        }
        catch
        {
            held.Dispose();
            throw;
        }
    }

    /// <summary>For whoever cannot wait. null: another one has it.</summary>
    public static IDisposable? TakeNow(string folder)
    {
        var held = Hold(folder);
        if (Libc.flock(held.File, ForUsAlone | DoNotWait) == 0)
        {
            return held;
        }

        var isTaken = Marshal.GetLastPInvokeError() == Libc.WouldBlock;
        held.Dispose();
        return isTaken ? null : throw new IOException("the folder cannot be locked");
    }

    /// <summary>Whether it could be had. That another one has it now is no reason against it.</summary>
    public static bool Works(string folder)
    {
        using var held = Hold(folder);
        if (Libc.flock(held.File, ForUsAlone | DoNotWait) == 0)
        {
            Holding.Value?.Invoke();
            return true;
        }

        return Marshal.GetLastPInvokeError() == Libc.WouldBlock;
    }

    private static Held Hold(string folder) =>
        Libc.open(folder, Libc.ReadOnly | Libc.NotInChildren) is >= 0 and var it
            ? new Held(new SafeFileHandle(it, ownsHandle: true))
            : throw new IOException("the folder cannot be opened");

    /// <summary>
    /// One open folder that holds a lock. Letting go unlocks before it closes: the lock belongs to the open file, and a program
    /// that another thread starts has a copy of it between fork and exec. Unlocking counts for that copy too.
    /// </summary>
    private sealed class Held(SafeFileHandle folder) : IDisposable
    {
        private SafeFileHandle? _folder = folder;

        public SafeFileHandle File => _folder ?? throw new ObjectDisposedException(nameof(Held));

        public void Dispose()
        {
            var folder = Interlocked.Exchange(ref _folder, null);
            if (folder is null)
            {
                return;
            }

            // If the unlock fails, closing still lets go of it.
            _ = Libc.flock(folder, LetGo);
            folder.Dispose();
        }
    }
}
