using Checkup.Notes;
using Checkup.Probes;
using Checkup.Redact;
using Checkup.Run;

namespace Checkup.Records;

/// <summary>
/// Why the data folder could not be read or written. The error of .NET is not shown, because it may quote what we read, and
/// says nothing about whose a file is. So we look for the place ourselves, by trying: that is also right where the disk is
/// full or nobody may write on it. Only asked when something went wrong.
/// </summary>
internal static class Shut
{
    private enum Why
    {
        CannotRead,
        CannotWrite,
        NoRoom,
        Open,
        NotAFolder,
        NotAFile,
        Link,
    }

    /// <summary>What went wrong, in the words of who tried, and after it which place it was, as far as we can tell.</summary>
    internal static string After(string what, string data) => Say(data) is { } place ? $"{what} {place}" : what;

    /// <summary>The same for one file, when we know which one it is. Nothing is added when we can read it, or when it is a link: who asks says so.</summary>
    internal static string After(string what, string data, string file) =>
        Path.Exists(file) && new FileInfo(file).LinkTarget is null && OfFile(file) is { } place
            ? $"{what} {Tell(place, Path.GetFullPath(data))}"
            : what;

    internal static bool CannotRead(string file) => OfFile(file) is not null;

    /// <summary>null: we found no place that we cannot use.</summary>
    internal static string? Say(string data)
    {
        var top = Path.GetFullPath(data);
        (string, Why)? found;
        try
        {
            found = First(top);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            found = null; // it changes while we look
        }

        return found is { } place ? Tell(place, top) : null;
    }

    private static string Tell((string Path, Why Why) place, string top)
    {
        var (path, why) = place;
        var accounts = Accounts.Read("/", []);
        var we = accounts.User(FileStat.OwnUser());
        // Of a place that we may not even look at we do not know the owner.
        var owner = FileStat.TryGet(path, out var uid, out _, out _, out _) ? accounts.User(uid) : null;
        List<string> said =
        [
            Wording.Say(
                "shut."
                    + why switch
                    {
                        Why.CannotRead => "read",
                        Why.CannotWrite => "write",
                        Why.NoRoom => "no_room",
                        Why.Open => "open",
                        Why.NotAFolder => "no_folder",
                        Why.NotAFile => "no_file",
                        _ => "link",
                    },
                ("path", PlainText.OneLine(path))
            ),
        ];
        if (owner is not null && why is Why.CannotRead or Why.CannotWrite or Why.Open)
        {
            said.Add(
                Wording.Say(
                    owner == we ? "shut.ours" : "shut.others",
                    ("owner", PlainText.Name(owner)),
                    ("account", PlainText.Name(we))
                )
            );
        }

        if (why != Why.NoRoom && (path == top || path.StartsWith(top + "/", StringComparison.Ordinal)))
        {
            said.Add(Wording.Say("shut.always", ("product", Brand.Product)));
        }

        return string.Join(" ", said);
    }

    /// <summary>The folders first, because without one of them nothing in it works. Then what is in them.</summary>
    private static (string Path, Why Why)? First(string top)
    {
        if (!Path.Exists(top))
        {
            // It cannot be made, or we may not look where it is.
            var above = top;
            while (!Path.Exists(above) && Path.GetDirectoryName(above) is { } next)
            {
                above = next;
            }

            return OfFolder(above, write: true, mayBeLink: true);
        }

        if (OfFolder(top, write: true, mayBeLink: true) is { } itself)
        {
            return itself;
        }

        var folders = RecordStore.FoldersIn(top).Where(f => FileStat.TryGet(f, out _, out _, out _, out _)).ToList();
        return folders.Select(f => OfFolder(f, write: true)).FirstOrDefault(f => f is not null)
            ?? RecordStore
                .FilesIn(top)
                .Where(f => FileStat.TryGet(f, out _, out _, out _, out _))
                .Select(OfFile)
                .FirstOrDefault(f => f is not null)
            ?? folders.SelectMany(Inside).FirstOrDefault(f => f is not null)
            ?? folders
                .Concat(RecordStore.IsOnlyOurs(top) ? [top] : [])
                .Order(StringComparer.Ordinal)
                .Select(OfModes)
                .FirstOrDefault(f => f is not null);
    }

    /// <summary>We can use it, and others too. Only its owner and root can change that.</summary>
    private static (string, Why)? OfModes(string folder) =>
        FileStat.OwnUser() != 0
        && FileStat.Behind(folder) is { } its
        && its.Uid != FileStat.OwnUser()
        && !OwnFiles.IsClosed(folder)
            ? (folder, Why.Open)
            : null;

    /// <summary>What we keep in one of our folders. A visit has a folder of its own, the last one first.</summary>
    private static IEnumerable<(string Path, Why Why)?> Inside(string folder)
    {
        var isOfVisits = Path.GetFileName(folder) == RecordStore.VisitsName;
        foreach (var path in Directory.EnumerateFileSystemEntries(folder).OrderDescending(StringComparer.Ordinal))
        {
            if (!isOfVisits)
            {
                if (path.EndsWith(".json", StringComparison.Ordinal))
                {
                    yield return OfFile(path);
                }

                continue;
            }

            var its = OfFolder(path, write: false);
            yield return its;
            if (its is null)
            {
                foreach (var file in Directory.EnumerateFileSystemEntries(path, "*.json").Order(StringComparer.Ordinal))
                {
                    yield return OfFile(file);
                }
            }
        }
    }

    private static (string, Why)? OfFolder(string path, bool write, bool mayBeLink = false)
    {
        if (!mayBeLink && new DirectoryInfo(path).LinkTarget is not null)
        {
            return (path, Why.Link);
        }

        if (FileStat.IsFolder(path) is false)
        {
            return (path, Why.NotAFolder);
        }

        try
        {
            using var entries = Directory.EnumerateFileSystemEntries(path).GetEnumerator();
            entries.MoveNext();
            if (!FileStat.CanEnter(path))
            {
                return (path, Why.CannotRead);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (path, Why.CannotRead);
        }

        try
        {
            if (write)
            {
                OwnFiles.TryIn(path, OwnFiles.SmallestRoom);
            }

            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return (path, Why.CannotWrite);
        }
        catch (IOException)
        {
            return (path, Why.NoRoom);
        }
    }

    private static (string Path, Why Why)? OfFile(string path)
    {
        if (!FileStat.IsRegular(path))
        {
            return (path, Why.NotAFile);
        }

        try
        {
            using var file = File.OpenRead(path);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (path, Why.CannotRead);
        }
    }
}
