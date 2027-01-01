using Checkup.Notes;
using Checkup.Probes;
using Checkup.Records;
using Checkup.Run;
using Checkup.Tests.Support;

namespace Checkup.Tests;

/// <summary>
/// One made-up server where two accounts share a port, a program has a name that we cannot read, and apt alone tells of
/// security updates. The answers of its programs go through the real probes. The view says what the note says, and only
/// what the server named is a name.
/// </summary>
public class ViewWhoOpenedItTests
{
    private const string Unread = "a program with a name that we cannot read",
        Every = "on every network of this server",
        Everywhere = "00000000000000000000000000000000";

    private const int Shared = 8123,
        Hidden = 44444;

    private static string Line(int port, string address, string program) =>
        $"LISTEN 0      5      {address}:{port} {address}:* users:((\"{program}\",pid=33,fd=3))\n";

    private static async Task<Observation[]> Look(string hidden, bool asRoot = true)
    {
        using var tree = new TempTree()
            .AddServersRoot(
                rights: asRoot ? "000001ffffffffff" : "0000000000000000",
                first: asRoot ? "pid:[4026531836]" : null
            )
            .AddPackageList("archive.example.org", "Debian");
        tree.Add("etc/os-release", "NAME=\"Debian GNU/Linux\"\nID=debian\n");
        tree.Add("etc/passwd", "root:x:0:0::/root:/bin/sh\nhass:x:998:998::/:/bin/sh\neve:x:1000:1000::/:/bin/sh\n");
        tree.Add("proc/sys/net/ipv4/ip_local_port_range", "32768\t60999\n");
        tree.Add(
            "proc/net/tcp",
            "sl local rem st\n" + Socket("00000000", Shared, 998) + Socket("00000000", Hidden, 1000)
        );
        tree.Add("proc/net/tcp6", "sl local rem st\n" + Socket(Everywhere, Shared, 1000));
        var env = new ProbeEnv(
            new FakeRunner([])
                .With(
                    "ss.tcp",
                    FakeRunner.Result(
                        RunOutcome.Ok,
                        Line(Shared, "0.0.0.0", "hass") + Line(Shared, "[::]", "hass") + Line(Hidden, "0.0.0.0", hidden)
                    )
                )
                .With("ss.udp", FakeRunner.Result(RunOutcome.Ok, ""))
                .With(
                    "apt.upgradable",
                    FakeRunner.Result(
                        RunOutcome.Ok,
                        AptAnswer.Head + AptAnswer.Waits("apt", "stable,stable-security") + AptAnswer.Waits("bash")
                    )
                ),
            new FixedClock(),
            tree.Root,
            "/nonexistent.sock",
            null
        );
        var ct = TestContext.Current.CancellationToken;
        return
        [
            await new HostListeners(() => new Dictionary<string, string>()).RunAsync(env, ct),
            await new HostUpdates().RunAsync(env, ct),
        ];

        static string Socket(string address, int port, int account) =>
            $" 0: {address}:{port:X4} {address}:0000 0A 0:0 00:0 0 {account} 0 1 1\n";
    }

    private static ViewFinding About(ViewDocument view, Visit visit, Func<FindingRecord, bool> which) =>
        view
            .Questions.Concat(view.Everything)
            .First(f => f.Id == Assert.Single(visit.Records, r => which(r)).FindingInfo.Uid);

    private static ViewFinding OnPort(ViewDocument view, Visit visit, int port) =>
        About(view, visit, r => r.Resources[0].Type == "listener" && r.FindingInfo.Title.Contains($"port {port} "));

    private static SentencePart Ours(string text) => SentencePart.Plain(text);

    private static SentencePart Name(string text) => SentencePart.Name(text);

    /// <summary>Who may see no program of another account reads who opened the port all the same.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EachNameIsSetApartAndNoWordOfOurs(bool asRoot)
    {
        using var server = new SeenServer();
        var visit = await server.Visit(await Look("a\"b", asRoot));
        var view = ReadAgain.View(server.Data);

        Assert.Equal(
            Sentence.Of(
                Name("hass"),
                Ours($" listens on port {Shared} (tcp) {Every}. Two accounts opened it: "),
                Name("hass"),
                Ours(" and "),
                Name("eve"),
                Ours(".")
            ),
            Whole(OnPort(view, visit, Shared))
        );
        Assert.Equal(
            Sentence.Of(
                Ours($"A program with a name that we cannot read listens on port {Hidden} (tcp) {Every}. The account "),
                Name("eve"),
                Ours(" opened it. Programs rarely have such a name, so find out what it is.")
            ),
            Whole(OnPort(view, visit, Hidden))
        );
        Assert.Equal(
            "1 security update waits to be installed.",
            About(view, visit, r => r.FindingInfo.Analytic.Uid == "R-UPD-01").Says[0].Words
        );
        Assert.Contains(view.CouldNotSee.Concat(view.SeenInPart), s => s.Words.Contains("automatic updates are on"));
    }

    /// <summary>The first sentences of a finding, up to where the rule says what it means.</summary>
    private static Sentence Whole(ViewFinding finding) =>
        Sentence.Of([
            .. finding
                .Says.TakeWhile(s => !s.Words.StartsWith("We cannot see whether", StringComparison.Ordinal))
                .SelectMany((s, i) => i == 0 ? s.Parts : [Ours(" "), .. s.Parts]),
        ]);

    /// <summary>A yes for a program with a name is none for one without. What was there and what is there is said.</summary>
    [Fact]
    public async Task WhatChangedNamesOnlyTheProgramThatHadAName()
    {
        using var server = new SeenServer();
        var first = await server.Visit(await Look("node"));
        await server.Answer(
            Assert.Single(first.Records, r => r.FindingInfo.Title.Contains($"port {Hidden} ")),
            "intended"
        );
        var visit = await server.Visit(await Look("a\"b"));
        var view = ReadAgain.View(server.Data);
        var finding = OnPort(view, visit, Hidden);
        Assert.NotNull(finding.EarlierAnswer);
        var changed = finding.EarlierAnswer.Changed;
        Assert.False(changed.IsUnsplit, changed.Words);
        Assert.Contains(Name("node"), changed.Parts);
        Assert.Contains(changed.Parts, p => !p.IsName && p.Text.Contains(Unread));
        Assert.DoesNotContain(changed.Parts, p => p.IsName && p.Text.Contains(Unread));
    }
}
