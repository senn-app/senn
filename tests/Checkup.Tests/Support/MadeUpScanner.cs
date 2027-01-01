using Checkup.Records;
using Checkup.Run;

namespace Checkup.Tests.Support;

/// <summary>A row for a scanner that does not exist. No xunit in here: a Senn that a test starts uses it too.</summary>
internal static class MadeUpScanner
{
    public const string AskedOf = "SENN_TEST_SCAN";
    public static readonly string Image = "sha256:" + string.Concat(Enumerable.Repeat("0123456789abcdef", 4));

    public static readonly ScanProgram Row = new(
        "holes",
        "holes",
        ["version", "--cache-dir", "{list}"],
        ["image", "--quiet", "--cache-dir", "{list}", "{image}"],
        new Dictionary<string, string[]> { ["archives"] = ["--also", "archives"], ["more"] = ["--more=yes"] },
        new Dictionary<string, string>(),
        [0, 3],
        new Version(1, 0),
        ["db/known.db", "db/about.json", "extra/more.db"]
    )
    {
        DoesWithout = new Dictionary<string, string> { ["extra/more.db"] = "archives" },
    };

    /// <summary>
    /// No command of Senn knows this made-up scanner. So a Senn that is asked by this variable does one scan with it, and
    /// nothing else. Two more values are priorities, for its first thread and for the one that starts the scanner.
    /// </summary>
    public static void ScanIfAsked()
    {
        if (
            Environment.GetEnvironmentVariable(AskedOf)?.Split('|')
            is not [var program, var list, var data, .. var nice]
        )
        {
            return;
        }

        // Not on the first thread, so that the two can differ.
        Task.Run(() =>
            {
                if (nice is [var first, var starting])
                {
                    const int ofThread = 0; // PRIO_PROCESS
                    _ = Libc.setpriority(ofThread, (uint)Environment.ProcessId, int.Parse(first));
                    _ = Libc.setpriority(ofThread, 0, int.Parse(starting));
                }

                return new Runner(Stream.Null, new RecordStore(data), [Row]).ScanAsync(
                    Row,
                    new ScanCall(program, list, Image, [], TimeSpan.FromSeconds(30)),
                    default
                );
            })
            .GetAwaiter()
            .GetResult();
        Environment.Exit(0);
    }
}
