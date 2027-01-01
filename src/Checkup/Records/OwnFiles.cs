using System.Runtime.InteropServices;
using Checkup.Crypto;

namespace Checkup.Records;

/// <summary>In the data folder there is something else where we have a folder: a link, and what we write would end where it leads.</summary>
internal sealed class LinkInTheWayException(string path) : IOException
{
    public string Path => path;
}

/// <summary>
/// The only place that makes files and folders, but for the file that --out names: see NamedFile. What we make is new, or we
/// stop with an IOException: whatever has the name already, a file, a folder or a link, is never written through. Only their
/// owner can read them.
/// </summary>
internal static class OwnFiles
{
    public const UnixFileMode Folder = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    public const UnixFileMode OwnerFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    /// <summary>For the folders above the data folder. Nobody else may write in them, whatever the umask is.</summary>
    private const UnixFileMode FolderAbove =
        Folder
        | UnixFileMode.GroupRead
        | UnixFileMode.GroupExecute
        | UnixFileMode.OtherRead
        | UnixFileMode.OtherExecute;

    /// <summary>As much as a disk gives out at once. A file with nothing in it fits on a full one.</summary>
    public const int SmallestRoom = 4096;

    /// <summary>A folder that must not be there yet.</summary>
    public static void MakeFolder(string path)
    {
        if (!TryMakeFolder(path))
        {
            throw new IOException("something with this name is there already");
        }
    }

    /// <returns>False when something with this name is there already. Then nothing was made, and it is not ours.</returns>
    public static bool TryMakeFolder(string path) => Make(path, Folder);

    /// <summary>A folder that we go on using. It is made when it is not there, and closed to others when it is.</summary>
    public static void KeepFolder(string path)
    {
        if (Make(path, Folder))
        {
            return;
        }

        var there = new DirectoryInfo(path);
        if (there.LinkTarget is not null)
        {
            throw new LinkInTheWayException(path);
        }

        if (!there.Exists)
        {
            throw new IOException("something with this name is there already, and it is no folder");
        }

        if (!IsClosed(path))
        {
            File.SetUnixFileMode(path, Folder);
        }
    }

    internal static bool IsClosed(string folder) => File.GetUnixFileMode(folder) == Folder;

    /// <summary>The data folder itself. Somebody named it, so it may be a link, and what is there keeps its mode.</summary>
    public static void MakeDataFolder(string path)
    {
        if (Directory.Exists(path))
        {
            return;
        }

        var missing = new Stack<string>();
        for (
            var at = Path.GetDirectoryName(path);
            at is not null && !Directory.Exists(at);
            at = Path.GetDirectoryName(at)
        )
        {
            missing.Push(at);
        }

        while (missing.TryPop(out var above))
        {
            Another(above, FolderAbove);
        }

        Another(path, Folder);

        // Two of us can start at once. Then one of them finds the folder that the other one made a moment ago.
        static void Another(string folder, UnixFileMode mode)
        {
            if (!Make(folder, mode) && new DirectoryInfo(folder) is not { Exists: true, LinkTarget: null })
            {
                throw new IOException("something with this name is there already");
            }
        }
    }

    /// <returns>False when something has this name already, also when it is a link that leads nowhere.</returns>
    private static bool Make(string path, UnixFileMode mode)
    {
        if (Libc.mkdir(path, (uint)mode) == 0)
        {
            return true;
        }

        return Marshal.GetLastPInvokeError() == Libc.IsThere
            ? false
            : throw new IOException("the folder cannot be made");
    }

    /// <summary>Writes beside the file, then moves it into place, so there is never half a file under the real name. A link there is replaced and not followed.</summary>
    /// <param name="beforeMove">For a test: called when the other file is written.</param>
    public static void Write(string path, ReadOnlySpan<byte> content, Action<string>? beforeMove = null) =>
        Put(path, content, overwrite: true, beforeMove);

    /// <summary>The same, but what has the name by then stays. So it needs no lock, and nobody waits for one.</summary>
    /// <returns>False when something had the name.</returns>
    public static bool WriteFirst(string path, ReadOnlySpan<byte> content, Action<string>? beforeMove = null)
    {
        try
        {
            Put(path, content, overwrite: false, beforeMove);
            return true;
        }
        catch (IOException) when (Path.Exists(path))
        {
            return false;
        }
    }

    private static void Put(string path, ReadOnlySpan<byte> content, bool overwrite, Action<string>? beforeMove)
    {
        var temp = $"{path}.{RandomCode.Next()}.tmp";
        using var stream = New(temp);
        try
        {
            Fill(stream, content);
            beforeMove?.Invoke(path);
            File.Move(temp, path, overwrite);
        }
        catch
        {
            File.Delete(temp);
            throw;
        }
    }

    /// <summary>Down to the disk, else a power cut could leave the new name with nothing in it.</summary>
    internal static void Fill(FileStream file, ReadOnlySpan<byte> content)
    {
        try
        {
            file.Write(content);
            file.Flush(flushToDisk: true);
        }
        catch (ArgumentOutOfRangeException e)
        {
            throw new IOException("a file may not get this long here", e); // what .NET says when the system has a limit for that
        }
    }

    /// <summary>Whether something can be written in this folder now.</summary>
    /// <param name="room">How much of it, in bytes. With none it says nothing about a full disk.</param>
    public static void TryIn(string folder, int room)
    {
        var file = Path.Combine(folder, $"write-test.{RandomCode.Next()}.tmp");
        using var stream = New(file);
        try
        {
            Fill(stream, new byte[room]);
        }
        finally
        {
            File.Delete(file);
        }
    }

    /// <summary>A file that must not be there yet.</summary>
    internal static FileStream New(string path) =>
        new(
            path,
            new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                UnixCreateMode = OwnerFile,
                BufferSize = 0,
            }
        );
}
