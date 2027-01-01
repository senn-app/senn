using System.Runtime.InteropServices;
using Checkup.Records;
using Microsoft.Win32.SafeHandles;

namespace Checkup.Outside;

/// <summary>Where a file goes that we print. For a test: somewhere else.</summary>
/// <param name="IsTerminal">Then a person would get all of the file on the screen.</param>
/// <param name="Write">Writes all of it, or throws an IOException.</param>
internal sealed record FileOut(bool IsTerminal, Action<ReadOnlyMemory<byte>, CancellationToken> Write)
{
    public static FileOut OfProcess() =>
        new(!Console.IsOutputRedirected, (file, ct) => Stdout.WriteAsHanded(1, file.Span, ct));
}

/// <summary>
/// Stdout for a file and not for lines. The console of .NET writes in the encoding that LANG names, and when the reader of a pipe
/// has gone away it says nothing and goes on. Here every byte arrives as it is, or we know that it did not.
/// </summary>
internal static class Stdout
{
    /// <summary>A pipe that says it can take something takes this much without making us wait.</summary>
    private const int AtOnce = 4096;

    /// <summary>In milliseconds. So long can a stop wait when nobody reads.</summary>
    private const int LookAgain = 200;

    /// <summary>
    /// Only to what we were handed when we started. When stdout was shut then, .NET has something of its own under this
    /// number, and we would wait for it for ever, or write into it.
    /// </summary>
    public static void WriteAsHanded(int number, ReadOnlySpan<byte> file, CancellationToken ct)
    {
        using var copy = NamedFile.CopyOf(number);
        Write((int)copy.DangerousGetHandle(), file, ct);
    }

    public static void Write(int to, ReadOnlySpan<byte> file, CancellationToken ct)
    {
        using var open = new SafeFileHandle(to, ownsHandle: false);
        while (file.Length > 0)
        {
            ct.ThrowIfCancellationRequested();
            var wait = new Libc.Wait { File = to, For = Libc.CanWrite };
            var ready = Libc.poll(ref wait, 1, LookAgain);
            if (ready == 0)
            {
                continue;
            }

            var part = file[..Math.Min(file.Length, AtOnce)];
            var written = ready < 0 ? -1 : Libc.write(open, part, part.Length);
            if (written >= 0)
            {
                file = file[(int)written..];
            }
            else if (Marshal.GetLastPInvokeError() is not (Libc.Interrupted or Libc.WouldBlock))
            {
                throw new IOException("the file did not arrive");
            }
        }
    }
}
