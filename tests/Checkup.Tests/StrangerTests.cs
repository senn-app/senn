using System.Text;
using Checkup.Notes;
using Checkup.Probes;
using Checkup.Records;
using Checkup.Run;
using Checkup.Tests.Support;

namespace Checkup.Tests;

/// <summary>What somebody who did not know Senn read wrong on a server of their own.</summary>
public class StrangerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Waits = """
        {"data": {"attributes": {"summary": {"num_esm_apps_updates": 0, "num_esm_infra_updates": 0, "num_standard_security_updates": NUMBER, "num_updates": NUMBER}}}}
        """;

    private static FakeRunner Pro(int waiting) =>
        Fake.With("pro.updates", FakeRunner.Result(RunOutcome.Ok, Waits.Replace("NUMBER", waiting.ToString())))
            .With("pro.reboot", "host/pro_reboot.json")
            .With("pro.unattended", "host/pro_unattended.json");

    private static FakeRunner Apt(int waiting) =>
        Fake.With("apt.upgradable", FakeRunner.Result(RunOutcome.Ok, AptAnswer.Head + AptAnswer.Many(waiting)));

    private static TempTree Lists(bool there, int days = 0)
    {
        var tree = new TempTree();
        tree.Add("var/lib/apt/lists/lock");
        Directory.CreateDirectory(Path.Combine(tree.Root, "var/lib/apt/lists/partial"));
        if (there)
        {
            tree.AddPackageList("archive.example.org");
        }

        Directory.SetLastWriteTimeUtc(
            Path.Combine(tree.Root, "var/lib/apt/lists"),
            FixedClock.Now.AddDays(-days).UtcDateTime
        );
        return tree;
    }

    private static Task<Observation> Look(IRunner runner, TempTree tree) =>
        new HostUpdates().RunAsync(new ProbeEnv(runner, new FixedClock(), tree.Root, "/nonexistent.sock", null), Ct);

    /// <summary>With pro, a security update. With apt alone, many from an ordinary archive.</summary>
    [Theory]
    [InlineData(true, 0)]
    [InlineData(true, 14)]
    [InlineData(false, 0)]
    [InlineData(false, 14)]
    public async Task WithoutListsNothingIsGone(bool pro, int days)
    {
        using var before = Lists(there: true);
        using var after = Lists(there: false, days);
        var first = NoteTests.VisitOf([await Look(pro ? Pro(1) : Apt(30), before)], at: Build.Earlier);
        var second = NoteTests.VisitOf(
            [await Look(pro ? Pro(0) : Apt(0), after)],
            first.Records.ToDictionary(r => r.FindingInfo.Uid)
        );
        var waits = Assert.Single(second.Records, r => r.FindingInfo.Analytic.Uid == (pro ? "R-UPD-01" : "R-UPD-02"));
        Assert.Equal(FindingRecord.StillThere, waits.StatusId);
        Assert.Contains("the package lists are missing", waits.StatusDetail);
        var note = NoteRenderer.Render(second);
        Assert.Contains("the package lists are missing", note);
        Assert.Contains("apt update", note);
        Assert.DoesNotContain("days old", note);
        Assert.DoesNotContain("Gone. This is", note);
    }

    /// <summary>Debian has no pro, and nobody can run by hand what is not there.</summary>
    [Fact]
    public async Task TheAdviceNamesAProgramThatIsThere()
    {
        using var tree = Lists(there: true);
        var failed = FakeRunner.Result(RunOutcome.Failed);
        var debian = await Look(Fake.With("apt.upgradable", failed), tree);
        Assert.StartsWith("apt ", debian.Why);
        Assert.Equal("To find out why, run apt list --upgradable by hand and see what it answers.", debian.Unlock);
        Assert.Equal(Sight.Failed, debian.Sight);
        var ubuntu = await Look(Fake.With("apt.upgradable", failed).With("pro.updates", failed), tree);
        Assert.Contains("run pro api u.pro.packages.updates.v1 by hand", ubuntu.Unlock);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProKeepsItsLogInOurWorkFolder(bool asRoot)
    {
        using var data = new TempTree();
        var id = new CommandId("pro.updates");
        var runner = new Runner(
            new MemoryStream(),
            new RunConfig(null) { Folders = new RecordStore(data.Root), AsRoot = asRoot },
            new Dictionary<CommandId, string[]> { [id] = ["env"], [new("df.all")] = ["env"] },
            TimeSpan.FromSeconds(10)
        );
        async Task<string?> Cache(CommandId of) =>
            Encoding
                .UTF8.GetString((await runner.RunAsync(of, Ct)).Stdout.Span)
                .Split('\n')
                .SingleOrDefault(l => l.StartsWith("XDG_CACHE_HOME="));
        var cache = await Cache(id);
        if (asRoot)
        {
            Assert.Null(cache);
            return;
        }

        Assert.StartsWith($"XDG_CACHE_HOME={data.Root}/tmp/", cache);
        Assert.False(Directory.Exists(cache!.Split('=')[1]));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(data.Root, "tmp")));
        Assert.Null(await Cache(new("df.all")));
    }

    [Fact]
    public void AptKeepsNoCache() =>
        Assert.Equal(
            ["apt", "-o", "Dir::Cache::pkgcache=", "-o", "Dir::Cache::srcpkgcache=", "list", "-a", "--upgradable"],
            CommandTable.All[new("apt.upgradable")]
        );

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnlyRootIsNoReasonForRoot(bool asRoot)
    {
        var visit = NoteTests.VisitOf(Build.Listeners(("tcp", "0.0.0.0", 8000))) with { AsRoot = asRoot };
        var note = NoteRenderer.Render(visit);
        // Senn reads the firewall for nobody, so nobody is sent to root for it.
        Assert.DoesNotContain("only root can read", note);
        Assert.Contains("the firewall of this server, which Senn does not read yet", note);
        // Root in a container does not see every program. What root on the server itself reads is in WhoHoldsItTests.
        Assert.Equal(!asRoot, note.Contains("and to root"));
        Assert.Equal(asRoot, note.Contains("We run here without the right to see every program."));
        Assert.Contains("Ports whose program we could not see: 1.", note);
    }

    [Fact]
    public void NobodyLookedIsNotNothingThere()
    {
        var note = NoteRenderer.Render(
            NoteTests.VisitOf([Build.Blind("host.listeners", Sight.ToolMissing, "ss is not installed")])
        );
        Assert.DoesNotContain("We saw nothing that answers on the network.", note);
        Assert.Contains(
            "We could not see everything that listens on this server, so we do not know what answers on the network.",
            note
        );
        Assert.DoesNotContain("Nothing this time.", note);
        Assert.Contains(
            "We saw nothing that answers on the network.",
            NoteRenderer.Render(NoteTests.VisitOf(Build.Listeners()))
        );
    }

    private static string NoteOf(params Observation[] seen) => NoteRenderer.Render(NoteTests.VisitOf(seen));

    private static Workload App(string space, string name, KContainer container) =>
        Build.Workload(container) with
        {
            Namespace = space,
            Name = name,
        };

    [Fact]
    public void TheLineSaysWhichAppsCameWithTheCluster()
    {
        var mine = App("shop", "web", Build.KContainer(runAsUser: null, probes: true));
        var its = App("kube-system", "dns", Build.KContainer(runAsUser: null, probes: true));
        const string some = "Those in kube-system came with the cluster.";
        var both = NoteOf(Build.Kube(mine, its));
        Assert.Contains(some + " They may already run as another user", both);
        Assert.Contains("Try it on one app first: an image that needs root will not start with it.", both);
        Assert.Contains("It came with the cluster. It may already", NoteOf(Build.Kube(its)));
        Assert.DoesNotContain("came with the cluster", NoteOf(Build.Kube(mine, mine with { Name = "api" })));
        // The same findings with the same ids, whatever the line says.
        Assert.Equal(
            2,
            NoteTests.VisitOf(Build.Kube(mine, its)).Records.Count(r => r.FindingInfo.Analytic.Uid == "R-PRIV-03")
        );
    }

    [Fact]
    public void WhatIsCountedIsNamed()
    {
        var bare = Build.KContainer(probes: false);
        var note = NoteOf(Build.Kube(App("shop", "web", bare), App("blog", "web", bare)));
        Assert.Contains("Containers without a health check while they run are in 2 namespaces: ", note);
        Assert.DoesNotContain("2 apps have", note);
    }

    [Fact]
    public void AJobThatIsDoneIsNotDown()
    {
        var done = App("kube-system", "install", Build.Healthy with { Runs = false }) with { Done = true };
        var note = NoteOf(Build.Kube(done));
        Assert.Contains("Jobs that did their work and ended: kube-system/install.", note);
        Assert.DoesNotContain("did not see running", note);
    }

    [Fact]
    public void SennOnlyReadsWithTheKubeconfig()
    {
        const string only = "Senn only reads with the kubeconfig you gave it, even if it allows more.";
        Assert.Contains(only, NoteOf(Build.Kube(Build.Workload(Build.Healthy))));
        Assert.DoesNotContain(only, NoteOf(Build.Docker(Build.Container())));
    }

    /// <summary>With one, the line speaks of one.</summary>
    [Fact]
    public void OneUpdateIsOne()
    {
        var note = NoteOf(Build.Updates(1, 1));
        Assert.Contains("1 security update waits to be installed. It closes holes that are publicly known.", note);
        Assert.Contains(
            "2 security updates wait to be installed. They close holes that are publicly known.",
            NoteOf(Build.Updates(2, 2))
        );
    }

    [Fact]
    public void EachQuestionHasItsIdAndTheCommandIsReal()
    {
        var visit = NoteTests.VisitOf(Build.Listeners(("tcp", "0.0.0.0", 5432), ("tcp", "0.0.0.0", 6379)));
        var note = NoteRenderer.Render(visit);
        var yours = CheckupTests.Section(note, "Yours to decide");
        Assert.All(visit.Records, r => Assert.Contains($"`{r.FindingInfo.Uid[..6]}`", yours));
        Assert.Contains(visit.Records, r =>
            yours.Contains($"type this on the server: `senn answer {r.FindingInfo.Uid[..6]} intended`")
        );
        Assert.DoesNotContain("type this on the server", NoteOf(Build.Listeners())); // no question, no command
    }

    private const string NotSignedIn = "the cluster did not accept the sign-in in this kubeconfig",
        NotAllowedToList = "this kubeconfig may not list pods";

    /// <summary>Not signed in is one thing, and signed in without the right to list is another.</summary>
    [Theory]
    [InlineData(
        "error: You must be logged in to the server (the server has asked for the client to provide credentials)",
        NotSignedIn
    )]
    [InlineData("error: You must be logged in to the server (Unauthorized)", NotSignedIn)]
    // What kubectl says first, when the end does not fit in what we keep.
    [InlineData(
        "E1228 21:00:00.000000 1 memcache.go:265] \"Unhandled Error\" err=\"couldn't get current server API group list: the server has asked for the client to provide credentials\"",
        NotSignedIn
    )]
    [InlineData(
        "Error from server (Forbidden): pods is forbidden: User \"system:serviceaccount:senn:senn\" cannot list resource \"pods\" in API group \"\" at the cluster scope",
        NotAllowedToList
    )]
    public async Task AnEndedTokenIsNotAMissingRight(string answer, string why)
    {
        var no = FakeRunner.Result(RunOutcome.Ok, exit: 1, stderr: answer);
        async Task<Observation> Ask(FakeRunner runner) =>
            await new Kube().RunAsync(
                new ProbeEnv(runner, new FixedClock(), "/nonexistent", "/nonexistent.sock", "/some/config"),
                Ct
            );
        var first = NoteTests.VisitOf([await Ask(KubeProbeTests.Cluster())], at: Build.Earlier);
        Assert.NotEmpty(first.Records);
        var seen = await Ask(KubeProbeTests.Cluster().With("kubectl.pods", no));
        Assert.Equal((Sight.NotAllowed, why), (seen.Sight, seen.Why));
        Assert.Equal(
            why == NotSignedIn
                ? "If you made it with the page docs/kubeconfig.md of Senn, its token has probably ended, or its account is gone. Step 2 of that page makes a new token, and when it says \"Nothing was written\", begin with step 1."
                : "To see it, let the account in the kubeconfig list what Senn asks for. The page docs/kubeconfig.md of Senn shows how.",
            seen.Unlock
        );

        // Nobody looked, so nothing about the cluster is gone.
        var second = NoteTests.VisitOf([seen], first.Records.ToDictionary(r => r.FindingInfo.Uid));
        Assert.All(first.Records, was =>
            Assert.Equal(
                FindingRecord.StillThere,
                Assert.Single(second.Records, r => r.FindingInfo.Uid == was.FindingInfo.Uid).StatusId
            )
        );
        Assert.Contains("gone: 0", NoteRenderer.Render(second));

        // The token can end while we ask. Then the rest is a gap with the same reason.
        var half = await Ask(KubeProbeTests.Cluster().With("kubectl.networkpolicies", no));
        Assert.Equal(
            why == NotSignedIn ? why : "we asked for them, and this kubeconfig may not list them",
            Assert.Single(half.Gaps).Why
        );
        Assert.Equal(why == NotSignedIn, half.Gaps[0].Unlock!.Contains("token has probably ended"));
    }
}
