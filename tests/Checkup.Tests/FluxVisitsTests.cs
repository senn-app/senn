using Checkup.Probes;
using Checkup.Records;
using Checkup.Run;
using Checkup.Tests.Support;
using static Checkup.Tests.FluxAtWorkTests;

namespace Checkup.Tests;

/// <summary>
/// Visits one after the other to a part of Flux. What an earlier visit read is never said as if it were so now, and an answer
/// holds for what its owner knew.
/// </summary>
public sealed class FluxVisitsTests : IDisposable
{
    private readonly TempTree _data = new();

    public void Dispose() => _data.Dispose();

    /// <summary>A moment of the day on which all of this happens.</summary>
    private static DateTimeOffset At(string time) => DateTimeOffset.Parse($"2030-03-05T{time}Z");

    private static string Said(string time) => $"\"2030-03-05T{time}Z\"";

    /// <param name="good">When its last good round ended.</param>
    private static string AtWork(string since, string good, string reason = "Progressing") =>
        One(
            Ready(reason == "Progressing" ? "Unknown" : "False", reason, Said(since)),
            "\"interval\":\"10m\"",
            LastRound(Said(good)),
            "\"2030-01-01T00:00:00Z\""
        );

    private static string Failed(string since, string good, string? word = null) =>
        One(
            Ready("False", word ?? "ArtifactFailed", Said(since)),
            "\"interval\":\"10m\"",
            word is null ? LastRound(Said(good)) : LastRound(Said(since), word),
            "\"2030-01-01T00:00:00Z\""
        );

    private const string Nothing = """{"items":[]}""";

    /// <param name="deployed">When Helm last began a version that then worked.</param>
    private static string ReleaseAtWork(string since, string deployed, string conditions = Released) =>
        One(Ready("Unknown", "Progressing", Said(since)) + conditions, status: Helm(time: Said(deployed)));

    private async Task<(FindingRecord? It, string Note)> Visit(
        string at,
        string kustomizations,
        string releases = Nothing
    )
    {
        var cluster = KubeProbeTests
            .Cluster()
            .With("kubectl.kustomizations", FakeRunner.Result(RunOutcome.Ok, kustomizations))
            .With("kubectl.helmreleases", FakeRunner.Result(RunOutcome.Ok, releases));
        var (code, visit) = await CheckupCommand.VisitAsync(
            new CheckupOptions(_data.Root, "/some/config", TestProbes.NoSocket, "/nonexistent", "-"),
            TextWriter.Null,
            (_, _) => cluster,
            new FixedClock(At(at)),
            [new Kube()],
            TestContext.Current.CancellationToken,
            plugins: []
        );
        Assert.Equal(0, code);
        return (
            visit!.Records.SingleOrDefault(r => r.Resources[0].Uid.StartsWith("flux/", StringComparison.Ordinal)),
            string.Join(' ', visit.Note.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        );
    }

    private async Task<string> Answer(string at, FindingRecord it)
    {
        var r = await AnswerCommandTests.Cli(_data.Root, At(at), ["answer", it.FindingInfo.Uid, "intended"]);
        Assert.Equal(0, r.Code);
        return r.Out;
    }

    private const string Shop = "The Flux kustomization shop ",
        TooLongBefore = Shop + "took too long before, and is not ready now";

    // ---- a round that ended while we were not looking ----

    /// <summary>
    /// The controller had stopped in a round, ran again and ended it well at 08:46:01. The next round began
    /// 13 seconds later, and the note still said "at work since 08:29 and not done".
    /// </summary>
    [Fact]
    public async Task ARoundThatEndedWellInBetweenIsOver()
    {
        var (first, _) = await Visit("08:45:00", AtWork("08:29:11", good: "08:19:00"));
        Assert.Equal(Shop + "has been at work since 2030-03-05 08:29 UTC and is not done", first!.FindingInfo.Title);
        var (then, note) = await Visit("08:46:18", AtWork("08:46:14", good: "08:46:01"));
        Assert.Equal(FindingRecord.Gone, then!.StatusId);
        // The old words stand only where the note says that it is gone, and that they are from the last note.
        Assert.DoesNotContain("08:29", note.Split("Gone. This is what the last note said about it:")[0]);
        Assert.Contains("08:29", note);
        Assert.Null((await Visit("08:46:28", AtWork("08:46:14", good: "08:46:01"))).It);
    }

    /// <summary>The time is newer, and no good round ended since. It may be the same trouble: a controller that starts again and again.</summary>
    [Theory]
    [InlineData("Progressing", "Flux is at work on it right now")]
    [InlineData("DependencyNotReady", "it waits for another part of Flux right now")]
    public async Task WhereNobodyCanTellItIsKeptInWordsThatAreTrueNow(string reason, string why)
    {
        await Visit("08:45:00", AtWork("08:29:11", good: "08:19:00"));
        foreach (var at in new[] { "08:50:05", "08:50:15" })
        {
            var (it, note) = await Visit(at, AtWork("08:50:00", good: "08:19:00", reason));
            Assert.Equal(
                (FindingRecord.StillThere, TooLongBefore, $"not checked this time: the Flux kustomization shop: {why}"),
                (it!.StatusId, it.FindingInfo.Title, it.StatusDetail)
            );
            Assert.DoesNotContain("08:29", note);
            Assert.Contains(TooLongBefore, note);
        }
        // It is still held against the time of the trouble, and not against that of the last visit.
        Assert.Equal(FindingRecord.Gone, (await Visit("08:52:00", AtWork("08:51:30", good: "08:51:00"))).It!.StatusId);
    }

    [Fact]
    public async Task ARoundThatEndedBadlyInBetweenIsNotReady()
    {
        await Visit("08:45:00", AtWork("08:29:11", good: "08:19:00"));
        var (it, note) = await Visit(
            "08:50:05",
            One(
                Ready("Unknown", "Progressing", Said("08:50:00")),
                "\"interval\":\"10m\"",
                LastRound(Said("08:49:00"), "HealthCheckFailed")
            )
        );
        Assert.Equal((Shop + "is not ready", null), (it!.FindingInfo.Title, it.StatusDetail));
        Assert.DoesNotContain("08:29", note);
    }

    [Theory]
    [InlineData("08:50:00", FindingRecord.Gone)] // repaired, and the next round began
    [InlineData("08:30:00", FindingRecord.StillThere)] // only the next try
    public async Task WhatWasNotReadyIsGoneOnlyAfterAGoodRound(string good, int status)
    {
        await Visit("08:45:00", Failed("08:40:00", good: "08:30:00"));
        var (it, _) = await Visit("08:51:05", AtWork("08:51:00", good));
        Assert.Equal((status, Shop + "is not ready"), (it!.StatusId, it.FindingInfo.Title));
    }

    /// <summary>When Flux did not say since when it is broken, no good round can be held against it.</summary>
    [Fact]
    public async Task WithoutATimeOfTheTroubleItIsKept()
    {
        await Visit("08:45:00", One(Ready("False", "BuildFailed", null)));
        Assert.Equal(
            FindingRecord.StillThere,
            (await Visit("08:51:05", AtWork("08:51:00", good: "08:50:00"))).It!.StatusId
        );
    }

    // ---- a release of Helm that ended while we were not looking ----

    private const string Release = "The Flux helmrelease shop ";

    /// <summary>It hung, was then installed well, and the next version began. The note said "still not ready".</summary>
    [Fact]
    public async Task AReleaseThatWentWellInBetweenIsOver()
    {
        var (first, _) = await Visit("08:45:00", Nothing, ReleaseAtWork("08:29:11", deployed: "08:19:00"));
        Assert.Equal(Release + "has been at work since 2030-03-05 08:29 UTC and is not done", first!.FindingInfo.Title);
        var (then, note) = await Visit("08:51:05", Nothing, ReleaseAtWork("08:51:00", deployed: "08:46:00"));
        Assert.Equal(FindingRecord.Gone, then!.StatusId);
        Assert.DoesNotContain("08:29", note.Split("Gone. This is what the last note said about it:")[0]);
    }

    [Theory]
    [InlineData("08:19:00", Released)] // the same version as before the trouble
    [InlineData("08:29:11", Released)]
    [InlineData("08:46:00", "")] // whether it went well is not said
    [InlineData("08:46:00", """,{"type":"Released","status":"False","reason":"UpgradeFailed"}""")]
    [InlineData("08:46:00", Released + """,{"type":"Remediated","status":"True","reason":"RollbackSucceeded"}""")] // back to the version before
    public async Task AReleaseOfWhichNobodyCanTellIsKept(string deployed, string conditions)
    {
        await Visit("08:45:00", Nothing, ReleaseAtWork("08:29:11", deployed: "08:19:00"));
        var (it, _) = await Visit("08:51:05", Nothing, ReleaseAtWork("08:51:00", deployed, conditions));
        Assert.Equal(
            (FindingRecord.StillThere, Release + "took too long before, and is not ready now"),
            (it!.StatusId, it.FindingInfo.Title)
        );
    }

    // ---- what to do about it ----

    private const string LookAtApps = "Look at what Flux waits for. Often it is an app that does not start",
        LookAtOther = "Look at the part that it waits for, and at the reason that Flux gives there.";

    /// <summary>The advice is for what Flux does now, and not for what it did when an earlier visit looked.</summary>
    [Theory]
    [InlineData("Progressing", "DependencyNotReady", LookAtOther, LookAtApps)]
    [InlineData("DependencyNotReady", "Progressing", LookAtApps, LookAtOther)]
    public async Task TheAdviceIsForWhatFluxDoesNow(string before, string now, string advice, string old)
    {
        Assert.Contains(old, (await Visit("08:45:00", AtWork("08:29:11", good: "08:19:00", before))).Note);
        var (it, note) = await Visit("08:50:05", AtWork("08:50:00", good: "08:19:00", now));
        Assert.Equal(TooLongBefore, it!.FindingInfo.Title);
        Assert.StartsWith(advice, it.Remediation!.Desc);
        Assert.Contains(advice, note);
        Assert.DoesNotContain(old, note);
    }

    /// <summary>What was not ready has the advice for that, whatever Flux does at the moment.</summary>
    [Fact]
    public async Task WhatWasNotReadyKeepsItsAdvice()
    {
        var (then, _) = await Visit("08:45:00", Failed("08:40:00", good: "08:30:00"));
        var (it, _) = await Visit("08:51:05", AtWork("08:51:00", good: "08:30:00"));
        Assert.StartsWith("If it was paused on purpose, remember to switch it on again.", then!.Remediation!.Desc);
        Assert.Equal(then.Remediation, it!.Remediation);
    }

    // ---- paused ----

    /// <summary>Flux still says "at work" about a part that was paused in the middle of it. This visit reads the pause itself.</summary>
    [Fact]
    public async Task PausedInTheMiddleOfItsWorkStaysPaused()
    {
        var paused = AtWork("08:44:00", good: "08:40:00").Replace("\"interval\"", "\"suspend\":true,\"interval\"");
        foreach (var at in new[] { "08:45:00", "08:46:00", "08:47:00" })
        {
            var (it, _) = await Visit(at, paused);
            Assert.Equal(
                (FindingRecord.StillThere, Shop + "is paused"),
                (it!.StatusId == FindingRecord.Gone ? it.StatusId : FindingRecord.StillThere, it.FindingInfo.Title)
            );
        }
    }

    /// <summary>The finding was the pause, and this visit reads that it is over.</summary>
    [Fact]
    public async Task APauseThatIsOverIsNotSaid()
    {
        var paused = AtWork("08:29:11", good: "08:19:00").Replace("\"interval\"", "\"suspend\":true,\"interval\"");
        Assert.Equal(Shop + "is paused", (await Visit("08:45:00", paused)).It!.FindingInfo.Title);
        var (it, note) = await Visit("08:46:00", AtWork("08:45:50", good: "08:19:00"));
        Assert.Equal(FindingRecord.Gone, it!.StatusId);
        Assert.DoesNotContain(Shop + "is paused. Until", note);
    }

    /// <summary>One part is at work. What we know of the other one has nothing to do with that.</summary>
    [Fact]
    public async Task TheGapIsOnlyForThePartThatIsAtWork()
    {
        static string With(string shop) => shop[..^"]}".Length] + "," + Base + "]}";
        // The part "shop" is repaired while "base" is at work.
        await Visit("08:45:00", With(Failed("08:40:00", good: "08:30:00")));
        var ready = One(Ready("True", "ReconciliationSucceeded", Said("08:50:00")));
        Assert.Equal(FindingRecord.Gone, (await Visit("08:51:00", With(ready))).It!.StatusId);
    }

    private const string Base =
        """{"metadata":{"namespace":"flux-system","name":"base","creationTimestamp":"2030-03-05T08:40:00Z"},"status":{"conditions":[{"type":"Ready","status":"Unknown","reason":"Progressing","lastTransitionTime":"2030-03-05T08:44:00Z"}]}}""";

    // ---- answers ----

    /// <summary>Somebody says that this one may take long. Then it fails, and nobody told them.</summary>
    [Theory]
    [InlineData("Progressing")]
    [InlineData("DependencyNotReady")]
    public async Task AnAnswerForTooLongDoesNotCoverThatItFailed(string reason)
    {
        var (it, _) = await Visit("08:45:00", AtWork("08:29:11", good: "08:19:00", reason));
        Assert.Contains("We do not ask again, unless it fails, or it is paused.", await Answer("08:46:00", it!));
        (it, _) = await Visit("08:47:00", AtWork("08:29:11", good: "08:19:00", reason));
        Assert.Equal(FindingRecord.Answered, it!.StatusId);

        (it, var note) = await Visit("08:50:00", Failed("08:49:00", good: "08:19:00", "HealthCheckFailed"));
        Assert.Equal((FindingRecord.StillThere, false), (it!.StatusId, it.Unmapped.Ours.Answer!.Holds));
        Assert.DoesNotContain("is not ready. You answered on", note);
        Assert.Contains(
            "You answered this on 5 March 2030 for shop. It has changed since, so we ask again. Your answer was: intended. Then: takes too long. Now: is not ready.",
            note
        );
    }

    [Fact]
    public async Task AnAnswerForNotReadyCoversThatItTakesTooLong()
    {
        var (it, _) = await Visit("08:45:00", Failed("08:40:00", good: "08:30:00"));
        Assert.Contains("We do not ask again, unless it is paused.", await Answer("08:46:00", it!));
        foreach (var reason in new[] { "Progressing", "DependencyNotReady" })
        {
            (it, _) = await Visit("09:10:00", AtWork("08:50:00", good: "08:30:00", reason));
            Assert.Equal(FindingRecord.Answered, it!.StatusId);
        }
    }

    /// <summary>While Flux is at work again nobody can check it. The answer stays, and stands beside words that it was given to.</summary>
    [Fact]
    public async Task AnAnswerForTooLongHoldsWhileFluxIsAtWorkAgain()
    {
        var (it, _) = await Visit("08:45:00", AtWork("08:29:11", good: "08:19:00"));
        await Answer("08:46:00", it!);
        (it, var note) = await Visit("08:50:05", AtWork("08:50:00", good: "08:19:00"));
        Assert.Equal(FindingRecord.Answered, it!.StatusId);
        Assert.Contains(TooLongBefore + ". You answered on 5 March 2030.", note);
    }
}
