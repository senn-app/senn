using System.Diagnostics;
using System.Text;
using Checkup.Run;
using Checkup.Tests.Support;

namespace Checkup.Tests;

/// <summary>What may be ended, with made-up processes. Nothing in the first part sends a signal.</summary>
public class StraysTests
{
    private const string Call = "judge-0123456789abcdef";

    private static byte[] Env(params string[] entries) =>
        Encoding.UTF8.GetBytes(string.Concat(entries.Select(e => e + "\0")));

    [Fact]
    public void OnlyWhatCarriesTheTagIsChosen()
    {
        (int, byte[]?)[] seen =
        [
            (10, Env("SENN_CALL=" + Call)),
            (11, Env("HOME=/home/anna", "SENN_CALL=" + Call, "PATH=/bin")),
            (12, Env("HOME=/home/anna", "SENN_CALL=" + Call)),
            (20, null), // we may not read it
            (21, []),
            (22, Env("HOME=/home/anna")),
            (23, Env("SENN_CALL=judge-fedcba9876543210")),
            (24, Env("NOTE=SENN_CALL=" + Call)),
            (25, Env("MY_SENN_CALL=" + Call)),
            (26, Env("SENN_CALL=" + Call + "0")),
            (27, Env("SENN_CALL=" + Call[..^1])),
            (28, Env("SENN_CALL=")),
            (29, Env("SENN_CALL")),
            (30, Env("senn_call=" + Call)),
            (31, Env("SENN_CALL= " + Call)),
            (32, Env("SENN_CALL=" + Call + "/x")),
            (33, Env("PWD=/data/tmp/" + Call, "OLDPWD=" + Call)),
            (34, Encoding.UTF8.GetBytes("HOME=/\0SENN_CALL=" + Call)), // cut off, so there may have been more
            (35, Env("NOTE=a\nSENN_CALL=" + Call)),
            (99, Env("SENN_CALL=" + Call)), // ourselves
        ];
        Assert.Equal([10, 11, 12], Strays.Choose(seen, Call, 99));
    }

    [Theory]
    [InlineData("")]
    [InlineData("*")]
    [InlineData("judge-")]
    public void ANameThatIsNoneChoosesNothing(string call) =>
        Assert.Empty(
            Strays.Choose(
                [(10, Env("SENN_CALL=" + Call)), (11, Env("SENN_CALL=")), (12, Env("HOME=/")), (13, [])],
                call,
                99
            )
        );

    [Fact]
    public void ItLooksUntilNothingIsLeft()
    {
        var looks = new Queue<int[]>([
            [1, 2],
            [3],
            [3, 4],
            [],
            [],
        ]);
        var ended = new List<int>();
        Strays.Until(looks.Dequeue, ended.Add, TimeSpan.FromSeconds(20));
        Assert.Equal([1, 2, 3, 3, 4], ended);
        Assert.Empty(looks);
    }

    /// <summary>A process that is just starting another program shows no environment for a moment. So one look that finds nothing is not enough.</summary>
    [Fact]
    public void AfterALookThatFindsNothingItLooksOnceMore()
    {
        var looks = new Queue<int[]>([
            [],
            [7],
            [],
            [8],
            [],
            [],
            [9],
        ]);
        var (ended, times) = (new List<int>(), new List<TimeSpan>());
        var clock = Stopwatch.StartNew();
        Strays.Until(
            () =>
            {
                times.Add(clock.Elapsed);
                return looks.Dequeue();
            },
            ended.Add,
            TimeSpan.FromSeconds(20)
        );
        Assert.Equal([7, 8], ended);
        Assert.Equal([9], Assert.Single(looks)); // twice nothing is the end
        Assert.All(times.Zip(times.Skip(1)), t => Assert.True(t.Second - t.First >= TimeSpan.FromMilliseconds(4)));
    }

    [Fact]
    public void ItDoesNotTryForEver()
    {
        var clock = Stopwatch.StartNew();
        Strays.Until(() => [1], _ => { }, TimeSpan.FromMilliseconds(100));
        Assert.InRange(clock.ElapsedMilliseconds, 100, 2000);
    }

    /// <summary>The number may have been given out again since we chose it. So it is asked about once more when we hold it.</summary>
    [Fact]
    public void WhatWeHoldIsAskedAboutOnceMore()
    {
        var mark = $"{Fence.Name}={Fence.Run}"; // the fence has nothing against any of these
        string Steps(byte[]? environment, int id = 10, nint held = 7)
        {
            var steps = new List<string>();
            Strays.EndOne(
                id,
                Call,
                () =>
                {
                    steps.Add("hold");
                    return held;
                },
                i =>
                {
                    steps.Add($"look {i}");
                    return environment;
                },
                h => steps.Add($"let go {h}"),
                h => steps.Add($"send {h}")
            );
            return string.Join(", ", steps);
        }
        Assert.Equal("hold, look 10, send 7, let go 7", Steps(Env(mark, "SENN_CALL=" + Call)));
        Assert.Equal("hold, look 10, let go 7", Steps(Env(mark, "HOME=/home/anna")));
        Assert.Equal("hold, look 10, let go 7", Steps(Env(mark, "SENN_CALL=judge-fedcba9876543210")));
        Assert.Equal("hold, look 10, let go 7", Steps([]));
        Assert.Equal("hold, look 10, let go 7", Steps(null));
        Assert.Equal(
            $"hold, look {Environment.ProcessId}, let go 7",
            Steps(Env(mark, "SENN_CALL=" + Call), Environment.ProcessId)
        );
        Assert.Equal("hold", Steps(Env(mark, "SENN_CALL=" + Call), held: -1)); // it is gone, or the system cannot do this
    }

    // ---- real signals, behind the fence

    private static Process Sleeper(string call, bool marked)
    {
        var start = new ProcessStartInfo("sleep", ["30"]);
        start.Environment["SENN_CALL"] = call;
        if (!marked)
        {
            start.Environment.Remove(Fence.Name);
        }

        return Process.Start(start)!;
    }

    [Fact]
    public void TheTaggedOneEnds()
    {
        var call = "judge-" + Guid.NewGuid().ToString("N")[..16];
        using var process = Sleeper(call, marked: true);
        Strays.End(call);
        Assert.True(process.WaitForExit(1000));
    }

    /// <summary>As a rule that is too wide would: the rule says yes to a process that this test run did not start.</summary>
    [Fact]
    public void WhatTheTestRunDidNotStartGetsNoSignal()
    {
        var call = "judge-" + Guid.NewGuid().ToString("N")[..16];
        using var process = Sleeper(call, marked: false);
        try
        {
            Strays.End(call);
            Assert.False(process.WaitForExit(100));
            Assert.Contains($"process {process.Id} was to be ended", Fence.Refused(Fence.Test));
        }
        finally
        {
            process.Kill();
        }
    }

    /// <summary>If a test does not expect it, this is what makes it red.</summary>
    [Fact]
    public void ARefusalMakesTheTestRed()
    {
        File.AppendAllText(Path.Combine(Fence.Run, Fence.Test), "process 1 was to be ended\n");
        var red = Assert.ThrowsAny<Exception>(() =>
            new FencedAttribute().After(null!, (Xunit.v3.IXunitTest)TestContext.Current.Test!)
        );
        Assert.Contains("process 1 was to be ended", red.Message);
    }
}
