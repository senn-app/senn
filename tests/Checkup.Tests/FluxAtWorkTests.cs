using System.Text.Json;
using Checkup.Json;
using Checkup.Notes;
using Checkup.Probes;
using Checkup.Records;
using Checkup.Rules;
using Checkup.Run;
using Checkup.Tests.Support;

namespace Checkup.Tests;

/// <summary>While Flux is at work, that is no finding. When it takes too long, or when it only tries again what failed, it is one.</summary>
public class FluxAtWorkTests
{
    private const string Rule = "R-QUIET-01",
        NotReady = "The Flux kustomization shop is not ready",
        TooLong = "The Flux kustomization shop has been at work since 2030-03-05 11:00 UTC and is not done";

    /// <summary>When Flux began, in every answer below that does not say something else.</summary>
    private static readonly DateTimeOffset Began = new(2030, 3, 5, 11, 0, 0, TimeSpan.Zero);

    internal static async Task<Observation> Look(DateTimeOffset now, string? kustomizations, string? releases = null)
    {
        static RunResult Answer(string? items) => FakeRunner.Result(RunOutcome.Ok, items ?? """{"items":[]}""");
        var runner = KubeProbeTests
            .Cluster()
            .With("kubectl.kustomizations", Answer(kustomizations))
            .With("kubectl.helmreleases", Answer(releases));
        var env = new ProbeEnv(runner, new FixedClock(now), "/nonexistent", "/nonexistent.sock", "/some/config");
        var seen = await new Kube().RunAsync(env, TestContext.Current.CancellationToken);
        Assert.Equal(Sight.Seen, seen.Sight);
        return seen;
    }

    private static FindingRecord[] Findings(Observation seen) =>
        [.. Checker.Run([seen], seen.SeenAt).Found.Where(f => f.FindingInfo.Analytic.Uid == Rule)];

    private static async Task<string?> Title(DateTimeOffset now, string? kustomizations, string? releases = null) =>
        Findings(await Look(now, kustomizations, releases)).SingleOrDefault()?.FindingInfo.Title;

    /// <param name="status">What stands in the status beside the conditions.</param>
    /// <param name="made">When the part was made. Before its first good round that is all we know of it.</param>
    internal static string One(
        string conditions,
        string spec = "",
        string status = "",
        string made = "\"2030-03-05T10:55:00Z\""
    ) => $$"""{"items":[{{Part("shop", conditions, spec, status, made)}}]}""";

    private static string Part(
        string name,
        string conditions,
        string spec = "",
        string status = "",
        string made = "\"2030-03-05T10:55:00Z\""
    ) => $$$"""
        {"metadata":{"namespace":"flux-system","name":"{{{name}}}","creationTimestamp":{{{made}}}},"spec":{ {{{spec}}} },
         "status":{"conditions":[{{{conditions}}}]{{{status}}}}}
        """;

    /// <summary>The last round as a kustomization keeps it. The good one before it is there too.</summary>
    internal static string LastRound(string time, string word = "ReconciliationSucceeded") => $$"""
        ,"history":[{"digest":"sha256:1","lastReconciled":{{time}},"lastReconciledStatus":"{{word}}"},{"digest":"sha256:0","lastReconciled":"2030-03-01T09:00:00Z","lastReconciledStatus":"ReconciliationSucceeded"}]
        """;

    internal static string Ready(string status, string reason, string? time = "\"2030-03-05T11:00:00Z\"") =>
        $$"""{"type":"Ready","status":"{{status}}","reason":"{{reason}}"{{(
            time is null ? "" : ",\"lastTransitionTime\":" + time
        )}},"message":"Reconciliation in progress"}""";

    private static readonly string AtWork = Ready("Unknown", "Progressing");

    // ---- what a cluster really sent ----

    [Fact]
    public async Task WhatTheClusterSentWhileFluxWasAtWork()
    {
        var sent = Fixture.Text("kube/kustomizations-at-work.json");
        var seen = await Look(new DateTimeOffset(2030, 3, 5, 11, 0, 1, TimeSpan.Zero), sent);
        var flux = Assert.IsType<KubeState>(seen.Data).Flux;
        Assert.Equal(("shop", false, "Progressing"), (flux[0].Name, flux[0].Ready, flux[0].Reason));
        Assert.True(flux[1].Ready);
        Assert.Empty(Findings(seen));

        // The same answer, when Flux never comes to an end.
        Assert.Equal(TooLong, await Title(Began.AddHours(1), sent));
    }

    // ---- at work, and for how long ----

    [Theory]
    [InlineData("Unknown")]
    [InlineData("False")]
    public async Task AtWorkIsNoFindingUntilItTakesTooLong(string status)
    {
        var said = One(Ready(status, "Progressing"));
        Assert.Null(await Title(Began, said));
        Assert.Null(await Title(Began.AddMinutes(15).AddSeconds(-1), said));
        Assert.Equal(TooLong, await Title(Began.AddMinutes(15), said));
        Assert.Equal(TooLong, await Title(Began.AddDays(3), said));
    }

    [Fact]
    public async Task AReleaseOfHelmIsHeldAgainstTheSame()
    {
        var said = One(AtWork);
        Assert.Null(await Title(Began.AddMinutes(14), null, said));
        Assert.Equal(TooLong.Replace("kustomization", "helmrelease"), await Title(Began.AddMinutes(16), null, said));
    }

    [Theory]
    [InlineData("30m", 30)]
    [InlineData("1h30m0s", 90)]
    [InlineData("0.5h", 30)]
    [InlineData("1800000ms", 30)]
    [InlineData("5m0s", 15)] // a shorter one does not make the 15 minutes shorter
    [InlineData("", 15)]
    [InlineData("soon", 15)]
    [InlineData("30", 15)]
    [InlineData("-30m", 15)]
    [InlineData("99999999999999999999h", 15)]
    [InlineData("23h", 23 * 60)]
    [InlineData("24h", 24 * 60)]
    [InlineData("25h", 24 * 60)] // no part is quiet for longer than a day
    [InlineData("10000h", 24 * 60)]
    public async Task ALongerLimitOfItsOwnCounts(string timeout, int minutes)
    {
        var said = One(AtWork, $"\"timeout\":\"{timeout}\"");
        Assert.Null(await Title(Began.AddMinutes(minutes).AddSeconds(-1), said));
        Assert.Equal(TooLong, await Title(Began.AddMinutes(minutes), said));
    }

    // ---- a time that we cannot use hides nothing ----

    [Theory]
    [InlineData(null)]
    [InlineData("null")]
    [InlineData("\"\"")]
    [InlineData("\"this morning\"")]
    [InlineData("1898938800")]
    [InlineData("{}")]
    [InlineData("\"2030-03-05T11:00:00\"")] // without a zone it could be hours off
    [InlineData("\"2030-03-05\"")]
    [InlineData("\"0001-01-01T00:00:00Z\"")] // how Flux's language writes "no time"
    public async Task WithoutATimeItIsAFindingAtOnce(string? time)
    {
        var said = One(Ready("Unknown", "Progressing", time));
        Assert.Equal(NotReady, await Title(Began, said));
        Assert.Equal(NotReady.Replace("kustomization", "helmrelease"), await Title(Began, null, said));
    }

    [Theory]
    [InlineData(5 * 60, null)] // the clocks of two machines are never quite the same
    [InlineData(5 * 60 + 1, NotReady)]
    [InlineData(60 * 60 * 24 * 365, NotReady)]
    public async Task ATimeAheadOfOurs(int seconds, string? title) =>
        Assert.Equal(title, await Title(Began.AddSeconds(-seconds), One(AtWork)));

    /// <summary>The sentence says UTC, whatever zone the cluster writes.</summary>
    [Fact]
    public async Task ATimeOfAnotherZoneIsSaidInUtc()
    {
        var said = One(Ready("Unknown", "Progressing", "\"2030-03-05T13:00:00+02:00\""));
        Assert.Null(await Title(Began.AddMinutes(14), said));
        Assert.Equal(TooLong, await Title(Began.AddMinutes(15), said));
    }

    // ---- what is not at work ----

    [Theory]
    [InlineData("False", "BuildFailed")]
    [InlineData("False", "HealthCheckFailed")]
    [InlineData("False", "ProgressingWithRetry")]
    [InlineData("Unknown", "ProgressingWithRetry")]
    [InlineData("Unknown", "")]
    public async Task EveryOtherReasonIsAFindingAtOnce(string status, string reason) =>
        Assert.Equal(
            NotReady,
            await Title(
                Began,
                One("""{"type":"Reconciling","status":"True","reason":"Progressing"},""" + Ready(status, reason))
            )
        );

    [Fact]
    public async Task WhatNobodyLookedAtYetIsAFindingAsBefore() => Assert.Equal(NotReady, await Title(Began, One("")));

    [Fact]
    public async Task WhatFluxGaveUpIsNotAtWork()
    {
        foreach (var said in new[] { AtWork, Waits })
        {
            Assert.Equal(
                NotReady,
                await Title(Began, One(said + """,{"type":"Stalled","status":"True","reason":"RetriesExceeded"}"""))
            );
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(60)]
    public async Task PausedStaysPaused(int minutes)
    {
        var seen = await Look(Began.AddMinutes(minutes), One(AtWork, "\"suspend\":true"));
        Assert.Equal("The Flux kustomization shop is paused", Assert.Single(Findings(seen)).FindingInfo.Title);
        Assert.Empty(seen.Gaps);
    }

    // ---- rounds that do not end well ----

    /// <summary>
    /// A round that fails before its build is done leaves no word. So the last good one must not be older than the rhythm of
    /// the part allows: twice its interval, and 15 minutes.
    /// </summary>
    [Theory]
    [InlineData("10m", 35)]
    [InlineData("1h", 135)]
    [InlineData("1m0s", 17)]
    [InlineData("often", 15)]
    [InlineData("", 15)]
    public async Task AGoodRoundLongAgoIsAFindingAtOnce(string interval, int minutes)
    {
        foreach (var said in new[] { AtWork, Waits })
        {
            string After(TimeSpan good) =>
                One(
                    said,
                    $"\"interval\":\"{interval}\"",
                    LastRound($"\"{Began - good:yyyy-MM-ddTHH:mm:ssZ}\""),
                    "\"2030-01-01T00:00:00Z\""
                );
            Assert.Null(await Title(Began.AddMinutes(1), After(TimeSpan.FromMinutes(minutes))));
            Assert.Equal(
                NotReady,
                await Title(Began.AddMinutes(1), After(TimeSpan.FromMinutes(minutes) + TimeSpan.FromSeconds(1)))
            );
        }
    }

    /// <summary>
    /// Flux cannot load the source. It tries for 215 seconds, says so for a minute, and tries again. No
    /// round of these is in the history.
    /// </summary>
    [Fact]
    public async Task ASourceThatCannotBeLoadedIsSaidOnEveryVisit()
    {
        const int tries = 215,
            round = 275;
        for (var at = 0; at < 3 * round; at += 7)
        {
            var (began, within) = (Began.AddSeconds(at / round * round), at % round);
            string Time(int more) => $"\"{began.AddSeconds(more):yyyy-MM-ddTHH:mm:ssZ}\"";
            var said = One(
                within < tries
                    ? Ready("Unknown", "Progressing", Time(0))
                    : Ready("False", "ArtifactFailed", Time(tries)),
                "\"interval\":\"10m\",\"retryInterval\":\"1m\"",
                LastRound("\"2030-03-01T10:00:00Z\""),
                "\"2030-01-01T00:00:00Z\""
            );
            Assert.Equal(NotReady, await Title(Began.AddSeconds(at), said));
        }
    }

    /// <summary>A part without a history has the time since it was made. An older controller keeps none: there it reads as before.</summary>
    [Theory]
    [InlineData("\"2030-03-05T10:25:00Z\"", null)]
    [InlineData("\"2030-03-05T10:24:59Z\"", NotReady)]
    [InlineData("\"2029-01-01T00:00:00Z\"", NotReady)]
    [InlineData("null", NotReady)]
    [InlineData("7", NotReady)]
    [InlineData("\"2030-03-05T12:00:00Z\"", NotReady)] // made after its round began: one of the two times is wrong
    public async Task WithoutAGoodRoundItsAgeCounts(string made, string? title) =>
        Assert.Equal(title, await Title(Began, One(AtWork, "\"interval\":\"10m\"", made: made)));

    /// <summary>The two times come from two moments of one round, and may be a little the wrong way round.</summary>
    [Theory]
    [InlineData("\"2030-03-05T11:05:00Z\"", null)]
    [InlineData("\"2030-03-05T11:05:01Z\"", NotReady)]
    public async Task AGoodRoundThatEndedAfterThisOneBegan(string good, string? title) =>
        Assert.Equal(
            title,
            await Title(
                Began.AddMinutes(6),
                One(AtWork, "\"interval\":\"10m\"", LastRound(good), "\"2030-01-01T00:00:00Z\"")
            )
        );

    [Theory]
    [InlineData("null")]
    [InlineData("\"soon\"")]
    [InlineData("\"2030-03-05T10:59:00\"")]
    [InlineData("\"2030-03-05T12:00:00Z\"")]
    public async Task AGoodRoundWithoutAUsableTimeIsNoGoodRound(string time) =>
        Assert.Equal(
            NotReady,
            await Title(Began, One(AtWork, "\"interval\":\"10m\"", LastRound(time), "\"2030-01-01T00:00:00Z\""))
        );

    /// <summary>Helm is at work only when it changes something, and counts what failed. So its last good round may be months ago.</summary>
    [Fact]
    public async Task AReleaseHasNoRhythm()
    {
        foreach (var said in new[] { AtWork, Waits })
        {
            Assert.Null(
                await Title(
                    Began,
                    null,
                    One(said, "\"interval\":\"10m\"", ",\"failures\":0", "\"2029-01-01T00:00:00Z\"")
                )
            );
        }
    }

    // ---- waiting for another part ----

    private const string WaitsTooLong =
        "The Flux kustomization shop has been waiting for another part of Flux since 2030-03-05 11:00 UTC";

    private static readonly string Waits = Ready("False", "DependencyNotReady");

    /// <summary>The part it depends on works for a moment, and nothing is wrong.</summary>
    [Fact]
    public async Task WaitingForAnotherPartIsNoFindingUntilItTakesTooLong()
    {
        var said = One(Waits);
        Assert.Null(await Title(Began, said));
        Assert.Null(await Title(Began.AddMinutes(15).AddSeconds(-1), said));
        Assert.Equal(WaitsTooLong, await Title(Began.AddMinutes(15), said));
        Assert.Equal(
            WaitsTooLong.Replace("kustomization", "helmrelease"),
            await Title(Began.AddMinutes(15), null, said)
        );
    }

    /// <summary>Its own limit is for its own work. A part that it waits for and that is not there would be hidden for a day.</summary>
    [Theory]
    [InlineData("30m")]
    [InlineData("24h")]
    public async Task ALongerLimitOfItsOwnIsNotForWaiting(string timeout)
    {
        var said = One(Waits, $"\"timeout\":\"{timeout}\"");
        Assert.Null(await Title(Began.AddMinutes(15).AddSeconds(-1), said));
        Assert.Equal(WaitsTooLong, await Title(Began.AddMinutes(15), said));
    }

    /// <summary>The part it waits for is broken and says so itself. The one that waits has nothing to add, until it takes too long.</summary>
    [Fact]
    public async Task ThePartThatIsBrokenIsSaidByItsOwnWord()
    {
        var both = $$"""{"items":[{{Part("base", Ready("False", "BuildFailed"))}},{{Part("shop", Waits)}}]}""";
        Assert.Equal("The Flux kustomization base is not ready", await Title(Began, both));
    }

    [Fact]
    public async Task WhatFailedAndNowWaitsIsAFindingAtOnce()
    {
        var failed = LastRound("\"2030-03-05T10:58:00Z\"", "HealthCheckFailed");
        Assert.Equal(NotReady, await Title(Began, One(Waits, status: failed)));
        Assert.Equal(
            NotReady.Replace("kustomization", "helmrelease"),
            await Title(Began, null, One(Waits, status: ",\"failures\":1"))
        );
    }

    // ---- a new try of what failed ----

    [Theory]
    [InlineData("HealthCheckFailed")]
    [InlineData("ReconciliationFailed")]
    public async Task ANewTryAfterAFailedRoundIsAFindingAtOnce(string last)
    {
        var history = LastRound("\"2030-03-05T10:58:00Z\"", last);
        var found = Assert.Single(Findings(await Look(Began, One(AtWork, status: history))));
        Assert.Equal(NotReady, found.FindingInfo.Title);
        Assert.Equal(last, ReachFacts.Of(found)["reason"]); // why, and not only that it tries again
    }

    [Theory]
    [InlineData(
        """{"digest":"sha256:1","lastReconciledStatus":"ReconciliationSucceeded"},{"digest":"sha256:0","lastReconciledStatus":"HealthCheckFailed"}"""
    )]
    [InlineData("""{"name":"shop","status":"deployed","version":3}""")] // helmreleases keep something else there
    [InlineData("")]
    [InlineData("7")]
    public async Task AHistoryWithoutAFailedLastRoundChangesNothing(string history) =>
        Assert.Null(await Title(Began, One(AtWork, status: $",\"history\":[{history}]")));

    [Fact]
    public async Task TheReasonOfNowGoesBeforeTheOneOfTheLastRound()
    {
        var said = One(
            Ready("False", "BuildFailed"),
            status: ""","history":[{"digest":"sha256:1","lastReconciledStatus":"HealthCheckFailed"}]"""
        );
        Assert.Equal("BuildFailed", ReachFacts.Of(Assert.Single(Findings(await Look(Began, said))))["reason"]);
    }

    [Theory]
    [InlineData("0", null)]
    [InlineData("1", "The Flux helmrelease shop is not ready")]
    [InlineData("2", "The Flux helmrelease shop is not ready")]
    public async Task AReleaseThatFailedBeforeIsAFindingAtOnce(string failures, string? title) =>
        Assert.Equal(title, await Title(Began, null, One(AtWork, status: ",\"failures\":" + failures)));

    /// <summary>
    /// Helm mostly keeps the count of what failed, also when the next try went well. So a release that failed once long ago
    /// and works since would be "not ready" on each visit that meets Flux busy with it.
    /// </summary>
    [Fact]
    public async Task AnOldFailureOfAReleaseThatWorksIsNoFinding()
    {
        foreach (var said in new[] { AtWork, Waits })
        {
            Assert.Null(await Title(Began, null, One(said + Released, status: Helm() + Failures)));
            Assert.Null(await Title(Began, null, One(said + Released + Tests("True"), status: Helm() + Failures)));
        }
    }

    /// <summary>
    /// "deployed" alone does not say that the last try went well. After a failed one Helm goes back to the version before,
    /// and that is "deployed" too. When a chart cannot even be built, nothing new is written down at all.
    /// </summary>
    [Fact]
    public async Task AReleaseThatIsDeployedAndFailedAllTheSameIsAFindingAtOnce()
    {
        foreach (var said in new[] { AtWork, Waits })
        {
            foreach (
                var (conditions, status) in new[]
                {
                    (NotReleased, Helm()),
                    (NotReleased + WentBack, Helm()),
                    (Released + WentBack, Helm()), // the tests failed, not the release
                    (Released + WentBack.Replace("True", "False"), Helm()), // it could not even go back
                    (Released + Tests("False"), Helm()),
                    (Released + Tests("Unknown"), Helm()), // the second try, and its tests still run
                    ("", Helm()),
                    (Released, Helm("failed")),
                    (Released, Helm("superseded")),
                    (Released, ",\"history\":[]"),
                    (Released, ",\"history\":{}"),
                    (Released, ",\"history\":[\"deployed\"]"),
                    (Released, ",\"history\":[{\"status\":7}]"),
                    (Released, ""),
                }
            )
            {
                Assert.Equal(
                    "The Flux helmrelease shop is not ready",
                    await Title(Began, null, One(said + conditions, status: status + Failures))
                );
            }
        }
    }

    private const string Failures = ",\"failures\":1",
        NotReleased = """,{"type":"Released","status":"False","reason":"UpgradeFailed"}""",
        WentBack = """,{"type":"Remediated","status":"True","reason":"RollbackSucceeded"}""";

    internal const string Released = """,{"type":"Released","status":"True","reason":"UpgradeSucceeded"}""";

    private static string Tests(string status) =>
        $$""",{"type":"TestSuccess","status":"{{status}}","reason":"Tests"}""";

    /// <summary>The versions of a release as Helm keeps them, the newest first.</summary>
    internal static string Helm(string status = "deployed", string time = "\"2030-03-01T09:00:00Z\"") => $$"""
        ,"history":[{"name":"shop","version":2,"status":"{{status}}","lastDeployed":{{time}}},{"name":"shop","version":1,"status":"superseded","lastDeployed":"2030-02-01T09:00:00Z"}]
        """;

    [Theory]
    [InlineData("\"timeout\":7", "")]
    [InlineData("", ",\"history\":{\"current\":{}},\"failures\":\"many\"")]
    public async Task AFieldOfAnotherShapeDoesNotBlindTheProbe(string spec, string status) =>
        Assert.Null(await Title(Began, One(AtWork, spec, status)));

    // ---- a finding from before ----

    private static async Task<FindingRecord> Next(string before, string now, DateTimeOffset at)
    {
        var then = Assert.Single(Findings(await Look(Began.AddDays(-1), before)));
        var seen = await Look(at, now);
        var (found, notChecked) = Checker.Run([seen], at);
        var prev = new Dictionary<string, FindingRecord> { [then.FindingInfo.Uid] = then };
        return Lifecycle.Merge(prev, found, notChecked, at).Single(r => r.FindingInfo.Uid == then.FindingInfo.Uid);
    }

    [Fact]
    public async Task WhatWasBrokenIsNotGoneWhileFluxIsAtWork()
    {
        var broken = One(Ready("False", "BuildFailed"));
        var kept = await Next(broken, One(AtWork), Began);
        Assert.Equal(FindingRecord.StillThere, kept.StatusId);
        Assert.Equal(
            "not checked this time: the Flux kustomization shop: Flux is at work on it right now",
            kept.StatusDetail
        );

        var done = await Next(broken, One(Ready("True", "ReconciliationSucceeded")), Began);
        Assert.Equal(FindingRecord.Gone, done.StatusId);
    }

    [Fact]
    public async Task ItKeepsItsIdAndItsAnswer()
    {
        var before = Assert.Single(Findings(await Look(Began, One(Ready("False", "BuildFailed")))));
        var now = Assert.Single(Findings(await Look(Began.AddHours(1), One(AtWork))));
        Assert.Equal("386b415a1cfd8752", now.FindingInfo.Uid);
        Assert.Equal(before.FindingInfo.Uid, now.FindingInfo.Uid);
        Assert.Equal(before.SeverityId, now.SeverityId);
        // An answer to "not ready" knows the worse of the two. One to "too long" does not know that it failed.
        IReadOnlyList<Change> Between(FindingRecord then, FindingRecord later) =>
            Changes.Between(Rule, ReachFacts.Of(then), ReachFacts.Of(later));
        Assert.Empty(Between(before, now));
        Assert.Equal(
            ("takes too long", "is not ready"),
            Assert.Single(Between(now, before)) is var c ? (c.Then, c.Now) : default
        );
    }

    // ---- what a person reads ----

    [Fact]
    public async Task TheNoteSaysSinceWhenAndWhatToDo()
    {
        var seen = await Look(Began.AddHours(1), One(AtWork));
        var note = NoteRenderer.Render(Build.Visit("one", Findings(seen)) with { Observations = [seen] });
        var line = string.Join(' ', note.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains(TooLong + ". Until that changes, new versions may not arrive.", line);
        Assert.Contains(
            "Look at what Flux waits for. Often it is an app that does not start: fix that in the deploy repository. If every app runs, look whether Flux's own controllers do.",
            line
        );
        Assert.DoesNotContain("paused", line);
    }

    [Fact]
    public async Task TheNoteSaysThatItWaitsAndWhatToDo()
    {
        var seen = await Look(Began.AddHours(1), One(Waits));
        var note = NoteRenderer.Render(Build.Visit("one", Findings(seen)) with { Observations = [seen] });
        var line = string.Join(' ', note.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains(WaitsTooLong + ". Until that changes, new versions may not arrive.", line);
        Assert.Contains(
            "Look at the part that it waits for, and at the reason that Flux gives there. If that part is fine, look whether Flux's own controllers run.",
            line
        );
    }

    [Fact]
    public async Task TheLineForSeveralNamesAllThree()
    {
        var seen = await Look(Began.AddHours(1), $$"""{"items":[{{Part("base", AtWork)}},{{Part("shop", AtWork)}}]}""");
        var note = NoteRenderer.Render(Build.Visit("one", Findings(seen)) with { Observations = [seen] });
        var line = string.Join(' ', note.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains("2 parts of Flux are paused, are not ready or take too long: ", line);
        Assert.Contains(
            "Look at what Flux waits for. Often it is an app that does not start: fix that in the deploy repository.",
            line
        );
    }

    [Fact]
    public async Task ANoteSaysNothingOfFluxThatIsAtWork()
    {
        var seen = await Look(Began, One(AtWork));
        Assert.Empty(seen.ToldGaps);
        var note = NoteRenderer.Render(Build.Visit("one") with { Observations = [seen] });
        Assert.DoesNotContain("at work", note);
    }

    [Fact]
    public async Task WhatIsSavedCanBeReadAgain()
    {
        var seen = await Look(Began.AddHours(1), One(AtWork, "\"timeout\":\"5m0s\""));
        var saved = JsonSerializer.Serialize(seen, CheckupJson.Default.Observation);
        Assert.Contains("\"busy_with\": \"at_work\"", saved);
        Assert.DoesNotContain("Reconciliation in progress", saved); // never the message
        var back = JsonSerializer.Deserialize(saved, CheckupJson.Default.Observation)!;
        Assert.Equal(TooLong, Assert.Single(Findings(back)).FindingInfo.Title);

        // A word of another version is no reason to stop, and hides nothing.
        back = JsonSerializer.Deserialize(saved.Replace("\"at_work\"", "\"asleep\""), CheckupJson.Default.Observation)!;
        Assert.Equal(NotReady, Assert.Single(Findings(back)).FindingInfo.Title);
    }
}
