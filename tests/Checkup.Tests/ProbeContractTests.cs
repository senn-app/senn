using System.Text.Json;
using Checkup.Json;
using Checkup.Probes;
using Checkup.Run;
using Checkup.Tests.Support;

namespace Checkup.Tests;

public class ProbeContractTests
{
    private static readonly ProbeEnv Env = new(new FakeRunner([]), new FixedClock(), "/", "/nonexistent.sock", null);

    [Theory]
    [InlineData(RunOutcome.Missing, Sight.ToolMissing, "ss is not installed")]
    [InlineData(RunOutcome.Timeout, Sight.Failed, "ss did not answer in time")]
    [InlineData(RunOutcome.NotAllowed, Sight.NotAllowed, "we may not run ss")]
    [InlineData(RunOutcome.Failed, Sight.Failed, "ss could not be started")]
    public void SightFromOutcome(RunOutcome outcome, Sight sight, string why) =>
        Assert.Equal((sight, why), SightOf.Outcome(outcome, "ss"));

    [Fact]
    public async Task ThrowingProbeBecomesFailed()
    {
        var obs = await ProbeList.RunGuarded(
            new Throws("broke on password=" + Canary.Values[0] + " " + new string('x', 500)),
            Env,
            TestContext.Current.CancellationToken
        );
        Assert.Equal(Sight.Failed, obs.Sight);
        Assert.Equal("test.throws", obs.Probe);
        Assert.Equal(FixedClock.Now, obs.SeenAt);
        Assert.Null(obs.Data);
        Assert.Equal("InvalidOperationException", obs.Fault); // the kind of error, never its text
        Assert.DoesNotContain("Exception", obs.Why);
        Assert.True(obs.Why!.Length <= 200);
        Canary.AssertNone(obs.Why);
    }

    [Fact]
    public async Task StoppingTheVisitIsNotAFailure()
    {
        using var stop = new CancellationTokenSource();
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ProbeList.RunGuarded(new Throws("x"), Env, stop.Token)
        );
    }

    [Fact]
    public void SightIsSnakeCaseInJson() =>
        Assert.Equal("\"not_allowed\"", JsonSerializer.Serialize(Sight.NotAllowed, CheckupJson.Default.Sight));

    [Fact]
    public void AnyTextWeWriteIsScrubbed()
    {
        // The last line of defence: even a string nobody thought of is scrubbed when it is written.
        Assert.Equal(
            "\"password=[removed]\"",
            JsonSerializer.Serialize("password=" + Canary.Values[0], CheckupJson.Default.String)
        );
        Canary.AssertNone(
            JsonSerializer.Serialize(
                new Dictionary<string, string> { [Canary.Values[1]] = Canary.Values[2] },
                CheckupJson.Default.DictionaryStringString
            )
        );
    }

    private sealed class Throws(string message) : IProbe
    {
        public string Id => "test.throws";
        public string Title => "Throws";

        public Task<Observation> RunAsync(ProbeEnv env, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            throw new InvalidOperationException(message);
        }
    }
}
