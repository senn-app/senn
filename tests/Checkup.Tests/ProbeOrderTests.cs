using System.Text.Json;
using Checkup.Probes;
using Checkup.Tests.Support;

namespace Checkup.Tests;

/// <summary>A probe can build on what the ones before it saw, so their order is part of what a visit is.</summary>
public class ProbeOrderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Does(string id, Func<ProbeEnv, CancellationToken, Task> what, TimeSpan? limit = null) : IProbe
    {
        public string Id => id;
        public string Title => id;
        public TimeSpan? Limit => limit;

        public async Task<Observation> RunAsync(ProbeEnv env, CancellationToken ct)
        {
            await what(env, ct);
            return Build.Seen(id, new Listeners([], true));
        }
    }

    private static Does That(string id, Action<ProbeEnv> what) => new(id, (env, _) =>
        {
            what(env);
            return Task.CompletedTask;
        });

    private static async Task<IReadOnlyList<Observation>> Visit(TimeSpan? usual, params IProbe[] probes)
    {
        using var data = new TempTree();
        using var root = new TempTree();
        var (code, visit) = await CheckupCommand.VisitAsync(
            new CheckupOptions(data.Root, null, TestProbes.NoSocket, root.Root, "-"),
            new StringWriter(),
            (_, _) => new FakeRunner([]),
            new FixedClock(),
            probes,
            Ct,
            usual
        );
        Assert.Equal(0, code);
        return visit!.Observations;
    }

    [Fact]
    public async Task AProbeSeesWhatEarlierProbesSaw()
    {
        var seen = new Dictionary<string, IReadOnlyList<Observation>>();
        var all = await Visit(
            null,
            That("one", env => seen["one"] = env.Earlier),
            That("two", _ => throw new InvalidOperationException()),
            That("three", env => seen["three"] = env.Earlier),
            That("four", _ => { })
        );
        Assert.Empty(seen["one"]);
        Assert.Equal([("one", Sight.Seen), ("two", Sight.Failed)], seen["three"].Select(o => (o.Probe, o.Sight))); // also that one was blind
        Assert.Equal(all.Take(2), seen["three"]); // the same that is saved, and nothing that came later
    }

    [Fact]
    public async Task AProbeCannotChangeWhatEarlierProbesSaw()
    {
        var refused = 0;
        var all = await Visit(null, That("one", _ => { }), That("two", env =>
            {
                var list = Assert.IsType<IList<Observation>>(env.Earlier, exactMatch: false);
                foreach (
                    var change in new Action[]
                    {
                        list.Clear,
                        () => list[0] = Build.Seen("other", new Listeners([], true)),
                        () => list.Add(list[0]),
                    }
                )
                {
                    refused += Record.Exception(change) is NotSupportedException ? 1 : 0;
                }
            }), That("three", env => Assert.Equal(["one", "two"], env.Earlier.Select(o => o.Probe))));
        Assert.Equal(3, refused);
        Assert.Equal(
            [("one", Sight.Seen), ("two", Sight.Seen), ("three", Sight.Seen)],
            all.Select(o => (o.Probe, o.Sight))
        );
    }

    /// <summary>The kind of error is for us, so it is in the file of the visit. In a sentence nobody can use it.</summary>
    [Fact]
    public async Task WhatAProbeRanIntoIsSaidInPlainWords()
    {
        async Task<Observation> Ran(Exception e) => (await Visit(null, That("one", _ => throw e))).Single();
        var seen = await Ran(new InvalidOperationException("a secret"));
        Assert.Equal(
            (Sight.Failed, "our program ran into something it did not expect", "InvalidOperationException"),
            (seen.Sight, seen.Why, seen.Fault)
        );
        Assert.Equal(
            "our program ran into something it did not expect: we were not allowed to do something",
            (await Ran(new UnauthorizedAccessException("a secret"))).Why
        );
        Assert.Equal(
            "This is a fault in our program. A report with this line, and with what \"fault\" says in observations.json, helps us fix it. That file is in the data folder, under visits and the time of this visit.",
            seen.Unlock
        );
        Assert.Contains("\"fault\"", JsonSerializer.Serialize(seen, Json.CheckupJson.Default.Observation));

        var fine = (await Visit(null, That("one", _ => { }))).Single();
        Assert.Null(fine.Fault);
        Assert.DoesNotContain("fault", JsonSerializer.Serialize(fine, Json.CheckupJson.Default.Observation));
    }

    [Fact]
    public async Task AProbeMayAskForMoreTimeAndOthersKeepTheirs()
    {
        // Two never end, and one ends long after the usual time. So a slow machine changes nothing.
        var usual = TimeSpan.FromMilliseconds(200);
        Func<ProbeEnv, CancellationToken, Task> never = (_, ct) => Task.Delay(Timeout.Infinite, ct);
        var all = await Visit(
            usual,
            new Does("before", never),
            new Does("patient", (_, ct) => Task.Delay(600, ct), TimeSpan.FromMinutes(5)),
            new Does("after", never)
        );
        Assert.Equal([Sight.Failed, Sight.Seen, Sight.Failed], all.Select(o => o.Sight));
        Assert.Equal(usual, ProbeList.LimitOf(new Does("asks for less", never, TimeSpan.FromMilliseconds(1)), usual));

        Assert.All(ProbeList.All, p =>
            Assert.Equal(TimeSpan.FromMinutes(p.Id == "docker.holes" ? 10 : 3), ProbeList.LimitOf(p))
        );
        Assert.Equal(TimeSpan.FromMinutes(10), ProbeList.LimitOf(new Does("patient", never, TimeSpan.FromMinutes(10))));
    }

    [Fact]
    public void TheOrderOfProbesIsPinned()
    {
        string[] order = ["host.listeners", "host.updates", "host.basics", "docker", "kube", "docker.holes", "web"];
        Assert.Equal(order, ProbeList.All.Select(p => p.Id));
        Assert.Equal(order, TestProbes.With(TestProbes.NoDial).Select(p => p.Id)); // or our tests visit in another order than the product
    }
}
