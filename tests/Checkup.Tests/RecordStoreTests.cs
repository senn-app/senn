using Checkup.Records;
using Checkup.Tests.Support;

namespace Checkup.Tests;

public class RecordStoreTests
{
    private const UnixFileMode OwnerFolder = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode OwnerFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    [Fact]
    public void Modes()
    {
        using var tree = new TempTree();
        var data = Path.Combine(tree.Root, "state/data");
        var store = new RecordStore(data);
        Assert.Empty(store.Load());
        var a = Build.Record("R-REACH-01", "a", "host.listeners");
        var b = Build.Record("R-REACH-01", "b", "host.listeners");
        store.SaveVisit(Build.Visit("one", a, b));
        store.SaveVisit(Build.Visit("two", a, b with { SeverityId = 4 }));

        Assert.Equal(
            ["one", "two"],
            Directory.EnumerateDirectories(Path.Combine(data, "visits")).Select(Path.GetFileName).Order()
        );
        Assert.Equal(
            ["findings.json", "note.md", "observations.json", "reach.json", "trail.jsonl", "visit.json"],
            Directory.EnumerateFiles(Path.Combine(data, "visits/one")).Select(Path.GetFileName).Order()
        );
        Assert.Equal(2, Directory.EnumerateFiles(Path.Combine(data, "records")).Count());
        Assert.Equal(4, store.Load()[b.FindingInfo.Uid].SeverityId);

        Assert.All(Directory.EnumerateDirectories(data, "*", SearchOption.AllDirectories).Prepend(data), d =>
            Assert.Equal(OwnerFolder, File.GetUnixFileMode(d))
        );
        Assert.All(Directory.EnumerateFiles(data, "*", SearchOption.AllDirectories), f =>
            Assert.Equal(OwnerFile, File.GetUnixFileMode(f))
        );
    }

    [Fact]
    public void LoadsWhatItSaved()
    {
        using var tree = new TempTree();
        var record = Build.Record("R-REACH-01", "a", "host.listeners");
        new RecordStore(tree.Root).SaveVisit(Build.Visit("one", record));
        Assert.Equal(Schema.Json(record), Schema.Json(new RecordStore(tree.Root).Load()[record.FindingInfo.Uid]));
    }

    [Fact]
    public void NoHalfWrittenFile()
    {
        using var tree = new TempTree();
        var record = Build.Record("R-REACH-01", "a", "host.listeners");
        new RecordStore(tree.Root).SaveVisit(Build.Visit("one", record));
        var file = Path.Combine(tree.Root, "records", record.FindingInfo.Uid + ".json");
        var before = File.ReadAllText(file);

        var breaks = new RecordStore(tree.Root, beforeMove: path =>
        {
            if (path == file)
            {
                throw new IOException("disk full");
            }
        });
        Assert.Throws<IOException>(() => breaks.SaveVisit(Build.Visit("two", record with { SeverityId = 5 })));
        Assert.Equal(before, File.ReadAllText(file));
        Assert.Equal([file], Directory.EnumerateFiles(Path.Combine(tree.Root, "records")));
        Assert.Equal(3, new RecordStore(tree.Root).Load()[record.FindingInfo.Uid].SeverityId);
    }
}
