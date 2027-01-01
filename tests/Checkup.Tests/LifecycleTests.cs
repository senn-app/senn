using Checkup.Records;
using Checkup.Tests.Support;

namespace Checkup.Tests;

public class LifecycleTests
{
    private const string Rule = "R-REACH-01",
        Subject = "tcp/0.0.0.0/5432",
        Probe = "host.listeners";
    private static readonly DateTimeOffset Now = Build.Now;
    private static readonly long Then = Build.Earlier.ToUnixTimeMilliseconds();
    private static readonly IReadOnlyList<NotChecked> NoneBlind = [];

    private static FindingRecord Rec(DateTimeOffset at) => Build.Record(Rule, Subject, Probe, at);

    private static Dictionary<string, FindingRecord> One(FindingRecord r) => new() { [r.FindingInfo.Uid] = r };

    [Fact]
    public void New()
    {
        var r = Assert.Single(Lifecycle.Merge(new Dictionary<string, FindingRecord>(), [Rec(Now)], NoneBlind, Now));
        Assert.Equal((1, 200401, 1), (r.ActivityId, r.TypeUid, r.StatusId));
        Assert.Equal(
            (Now.ToUnixTimeMilliseconds(), Now.ToUnixTimeMilliseconds()),
            (r.FindingInfo.FirstSeenTime, r.FindingInfo.LastSeenTime)
        );
    }

    [Fact]
    public void StillThere()
    {
        var r = Assert.Single(Lifecycle.Merge(One(Rec(Build.Earlier)), [Rec(Now)], NoneBlind, Now));
        Assert.Equal((2, 200402, 2), (r.ActivityId, r.TypeUid, r.StatusId));
        Assert.Equal((Then, Now.ToUnixTimeMilliseconds()), (r.FindingInfo.FirstSeenTime, r.FindingInfo.LastSeenTime));
    }

    [Fact]
    public void Gone()
    {
        var r = Assert.Single(Lifecycle.Merge(One(Rec(Build.Earlier)), [], NoneBlind, Now));
        Assert.Equal((3, 200403, 4, Now.ToUnixTimeMilliseconds()), (r.ActivityId, r.TypeUid, r.StatusId, r.Time));
        Assert.Equal(Then, r.FindingInfo.LastSeenTime);
    }

    private const string Why = "ss is not installed";

    /// <summary>What nobody looked at, and whether it covers the finding of this rule and subject.</summary>
    public static TheoryData<bool, NotChecked> Cases =>
        new()
        {
            { true, new(Probe, null, null, [], Why) }, // the whole probe was blind
            { true, new(Probe, [Rule], null, [], Why) }, // the probe saw, but not the part this rule needs
            { true, new(Probe, [Rule], ["tcp/*"], [], Why) },
            { true, new(Probe, [Rule], [Subject], ["tcp/0.0.0.0/80"], Why) },
            { false, new("docker", null, null, [], Why) },
            { false, new(Probe, ["R-REACH-02"], null, [], Why) },
            { false, new(Probe, [Rule], ["udp/*"], [], Why) },
            { false, new(Probe, [Rule], null, [Subject], Why) }, // looked at in spite of the gap
            { false, new(Probe, [Rule], ["tcp/*"], [Subject], Why) },
            { true, new(Probe, [Rule], ["tcp/*"], ["tcp/*/5432"], Why) }, // a star in what was looked at is a letter
        };

    [Theory, MemberData(nameof(Cases))]
    public void OnlyWhatWasLookedAtIsClosed(bool covers, NotChecked gap)
    {
        var r = Assert.Single(Lifecycle.Merge(One(Rec(Build.Earlier)), [], [gap], Now));
        Assert.Equal(covers ? FindingRecord.StillThere : FindingRecord.Gone, r.StatusId);
        Assert.Equal(covers ? "not checked this time: " + Why : null, r.StatusDetail);
    }

    [Theory]
    [InlineData("a", "a", true)]
    [InlineData("a", "ab", false)]
    [InlineData("a*", "ab", true)]
    [InlineData("*", "", true)]
    [InlineData("*b", "ab", true)]
    [InlineData("a*b*c", "a-b-c", true)]
    [InlineData("a*b*c", "a-c", false)]
    [InlineData("ab*b", "ab", false)] // the same letter does not count twice
    [InlineData("flux/*/kustomization/*", "flux/shop/helmrelease/web", false)]
    public void Patterns(string pattern, string text, bool match) =>
        Assert.Equal(match, NotChecked.Matches(pattern, text));

    [Fact]
    public void BlindProbeDoesNotClose()
    {
        NotChecked[] blind = [new(Probe, null, null, [], Why)];
        var r = Assert.Single(Lifecycle.Merge(One(Rec(Build.Earlier)), [], blind, Now));
        Assert.Equal((2, 2), (r.StatusId, r.ActivityId));
        Assert.Equal("not checked this time: ss is not installed", r.StatusDetail);
        Assert.Equal(Then, r.FindingInfo.LastSeenTime);

        var seenAgain = Assert.Single(Lifecycle.Merge(One(r), [Rec(Now)], NoneBlind, Now));
        Assert.Null(seenAgain.StatusDetail);
    }

    [Fact]
    public void GoneStaysGone()
    {
        var gone = Lifecycle.Merge(One(Rec(Build.Earlier)), [], NoneBlind, Now)[0];
        Assert.Empty(Lifecycle.Merge(One(gone), [], NoneBlind, Now));
        Assert.Equal(1, Assert.Single(Lifecycle.Merge(One(gone), [Rec(Now)], NoneBlind, Now)).StatusId); // back again counts as new
    }
}
