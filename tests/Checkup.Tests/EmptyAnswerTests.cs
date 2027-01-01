using System.Text.Json;
using Checkup.Notes;
using Checkup.Plugins.KnownHoles;
using Checkup.Probes;
using Checkup.Records;
using Checkup.Run;
using Checkup.Tests.Plugins.KnownHoles;
using Checkup.Tests.Support;

namespace Checkup.Tests;

/// <summary>A program that ends well and names nothing has not said that nothing is there.</summary>
public class EmptyAnswerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static RunResult Says(string output, string error = "", int exit = 0) =>
        FakeRunner.Result(RunOutcome.Ok, output, exit, stderr: error);

    /// <summary>The same probe on two visits, the first of them a good one.</summary>
    private static (Visit First, Visit Second, string Note) Twice(Observation before, Observation now)
    {
        var first = NoteTests.VisitOf([before], at: Build.Earlier);
        var second = NoteTests.VisitOf([now], first.Records.ToDictionary(r => r.FindingInfo.Uid));
        return (first, second, NoteRenderer.Render(second));
    }

    private static string[] Rules(IEnumerable<FindingRecord> records) =>
        [.. records.Select(r => r.FindingInfo.Analytic.Uid).Distinct().Order(StringComparer.Ordinal)];

    private static Task<Observation> Ask(IProbe probe, IRunner runner, string root = "/nonexistent") =>
        probe.RunAsync(new ProbeEnv(runner, new FixedClock(), root, "/nonexistent.sock", "/some/config"), Ct);

    // ---- ss ----

    private const string Web = "LISTEN 0 1 0.0.0.0:9100 0.0.0.0:*\n",
        Dns = "UNCONN 0 0 0.0.0.0:5300 0.0.0.0:*\n",
        Nothing = "ss named nothing that listens, and we cannot tell whether that is so",
        Complained = "ss complained while it answered, so something may be missing";

    private static Task<Observation> Ss(RunResult tcp, RunResult udp) =>
        Ask(new HostListeners(() => new Dictionary<string, string>()), Fake.With("ss.tcp", tcp).With("ss.udp", udp));

    [Theory]
    [InlineData("", "", "", null, 2)]
    [InlineData("", "Cannot open netlink socket", "", null, 2)]
    [InlineData("", "", Dns, "what listens with tcp: " + Nothing, 1)]
    [InlineData(Web, "Cannot open netlink socket", Dns, "what listens with tcp: " + Complained, 0)]
    public async Task SsThatNamesNothing(string tcp, string error, string udp, string? gap, int kept)
    {
        var good = await Ss(Says(Web), Says(Dns));
        Assert.Empty(good.Gaps);
        var seen = await Ss(Says(tcp, error), Says(udp));
        if (gap is null)
        {
            Assert.Equal((Sight.Failed, Nothing), (seen.Sight, seen.Why));
        }
        else
        {
            var one = Assert.Single(seen.Gaps);
            Assert.Equal(gap, $"{one.What}: {one.Why}");
        }

        var (first, second, note) = Twice(good, seen);
        Assert.Equal(2, first.Records.Count);
        Assert.Equal(kept, second.Records.Count(r => r.StatusDetail is not null));
        Assert.DoesNotContain(second.Records, r => r.StatusId == FindingRecord.Gone);
        Assert.DoesNotContain("let us in", note);
        Assert.DoesNotContain("We saw nothing that answers on the network.\n", note);
        Assert.Contains("run ss -Htlnp by hand", note);
    }

    /// <summary>A server without a udp port is nothing odd, and ss has just shown that it works.</summary>
    [Fact]
    public async Task NoUdpPortIsAnAnswer() => Assert.Empty((await Ss(Says(Web), Says(""))).Gaps);

    // ---- kubectl ----

    private static RunResult NotKnown(string kind) =>
        Says("", $"error: the server doesn't have a resource type \"{kind}\"", 1);

    [Theory]
    [InlineData("services")]
    [InlineData("ingresses")]
    [InlineData("networkpolicies")]
    [InlineData("cronjobs")]
    [InlineData("pvcs")]
    public async Task AKindThatEveryClusterHas(string kind)
    {
        var good = await Ask(new Kube(), KubeProbeTests.Cluster());
        var seen = await Ask(new Kube(), KubeProbeTests.Cluster().With("kubectl." + kind, NotKnown(kind)));
        var gap = Assert.Single(seen.Gaps);
        Assert.Equal(
            (kind, "kubectl says that the cluster does not know them, and every cluster does"),
            (gap.What, gap.Why)
        );
        Assert.Contains("run kubectl get " + (kind == "pvcs" ? "pvc" : kind), gap.Unlock);
        Assert.Contains(kind, ((KubeState)seen.Data!).Denied);
        var (first, second, _) = Twice(good, seen);
        Assert.DoesNotContain(second.Records, r => r.StatusId == FindingRecord.Gone);
        // And nothing false is new, such as "we saw no sign of a backup" or "has no network policy".
        Assert.Equal(Rules(first.Records), Rules(second.Records));
    }

    /// <summary>Flux may have been removed, or the cluster only did not know it for a moment. As with Docker, one visit says so first.</summary>
    [Fact]
    public async Task FluxThatWasThereIsGuardedOnce()
    {
        using var data = new TempTree();
        var day = 0;
        async Task<Visit> Visit(bool flux, bool signedIn = true)
        {
            var cluster = signedIn
                ? KubeProbeTests.Cluster()
                : KubeProbeTests
                    .Cluster()
                    .With("kubectl.pods", Says("", "error: You must be logged in to the server", 1));
            var (code, visit) = await CheckupCommand.VisitAsync(
                new CheckupOptions(data.Root, "/some/config", TestProbes.NoSocket, "/nonexistent", "-"),
                TextWriter.Null,
                (_, _) => flux ? cluster : cluster.With("kubectl.kustomizations", NotKnown("kustomizations")),
                new FixedClock(FixedClock.Now.AddDays(day++)),
                [new Kube()],
                Ct,
                plugins: []
            );
            Assert.Equal(0, code);
            return visit!;
        }
        static List<FindingRecord> Flux(Visit visit) =>
            [.. visit.Records.Where(r => r.FindingInfo.Analytic.Uid == "R-QUIET-01")];

        const string away = "we saw them before, and now the cluster does not know them";
        Assert.All(Flux(await Visit(true)), r => Assert.Equal(FindingRecord.New, r.StatusId));
        var once = await Visit(false);
        Assert.NotEmpty(Flux(once));
        Assert.All(Flux(once), r => Assert.Equal(FindingRecord.StillThere, r.StatusId));
        const string promise =
            "If you removed Flux, there is nothing to do: if the next visit can read the cluster, it takes these findings as gone. If you did not remove it, look why the cluster no longer knows it.";
        Assert.Contains($"Kustomizations of Flux: {away}. {promise}", once.Note);
        // Under the question itself it is read once and understood.
        Assert.Contains(
            Flux(once).Count == 1
                ? $"   We could not check this one again, so it may have changed. Kustomizations of Flux: {away}.\n"
                : $"   We could not check these again, so they may have changed. Kustomizations of Flux: {away}.\n",
            once.Note
        );
        // The cluster never knew the other kind, and nobody is told about that.
        Assert.DoesNotContain("elmreleases", once.Note);
        var twice = await Visit(false);
        Assert.All(Flux(twice), r => Assert.Equal(FindingRecord.Gone, r.StatusId));
        Assert.DoesNotContain(away, twice.Note);
        // It came back, and goes once more: guarded again.
        await Visit(true);
        Assert.All(Flux(await Visit(false)), r => Assert.Equal(FindingRecord.StillThere, r.StatusId));
        // The next visit cannot read the cluster. Then it takes nothing as gone, and the one after it begins again.
        var blind = await Visit(false, signedIn: false);
        Assert.All(Flux(blind), r => Assert.Equal(FindingRecord.StillThere, r.StatusId));
        Assert.DoesNotContain("If you removed Flux", blind.Note);
        var again = await Visit(false);
        Assert.All(Flux(again), r => Assert.Equal(FindingRecord.StillThere, r.StatusId));
        Assert.Contains(promise, again.Note);
        Assert.All(Flux(await Visit(false)), r => Assert.Equal(FindingRecord.Gone, r.StatusId));
    }

    /// <summary>What is saved says only what is so: that findings are left about a part stands where there are some.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task APartThatIsAwaySaysNothingAboutFindings(bool fluxWasThere, bool asRoot)
    {
        using var data = new TempTree();
        for (var day = 0; day < 3; day++)
        {
            var cluster = KubeProbeTests.Cluster();
            var isThere = fluxWasThere && day == 0;
            var (code, visit) = await CheckupCommand.VisitAsync(
                new CheckupOptions(data.Root, "/some/config", TestProbes.NoSocket, "/nonexistent", "-")
                {
                    AsRoot = asRoot,
                },
                TextWriter.Null,
                (_, _) => isThere ? cluster : cluster.With("kubectl.kustomizations", NotKnown("kustomizations")),
                new FixedClock(FixedClock.Now.AddDays(day)),
                [new Kube()],
                Ct,
                plugins: []
            );
            Assert.Equal(0, code);
            var last = Directory.GetDirectories(Path.Combine(data.Root, "visits")).Max(StringComparer.Ordinal)!;
            using var saved = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(last, "observations.json")));
            var kube = Assert.Single(saved.RootElement.EnumerateArray());
            var away = kube.GetProperty("away").EnumerateArray().ToList();
            Assert.Equal(isThere ? 1 : 2, away.Count);
            Assert.All(away, a => Assert.Equal("the cluster does not know them", a.GetProperty("why").GetString()));
            Assert.DoesNotContain("finding", kube.GetProperty("away").GetRawText());
            // Only on the visit after it was there are findings left, and only then it is a gap.
            var isLeft = fluxWasThere && day == 1;
            Assert.Equal(isLeft, kube.GetProperty("gaps").GetRawText().Contains("we saw them before"));
            Assert.Equal(isLeft, visit!.Note.Contains("we saw them before"));
        }
    }

    [Fact]
    public async Task WhereFluxNeverWasNobodyMissesIt()
    {
        var never = await Ask(
            new Kube(),
            KubeProbeTests.Cluster().With("kubectl.kustomizations", NotKnown("kustomizations"))
        );
        Assert.Empty(never.Gaps);
        Assert.Empty(((KubeState)never.Data!).Denied);
    }

    // ---- the files and programs of the system ----

    [Theory]
    [InlineData("group")]
    [InlineData("passwd")]
    public async Task AnAccountFileThatNamesNobody(string file)
    {
        using var good = new TempTree().AddFixtures("host/etc", "etc");
        using var bad = new TempTree().AddFixtures("host/etc", "etc");
        bad.Add("etc/" + file, "\n");
        var runner = Fake.With("df.all", "host/df.txt").With("systemctl.failed", "host/failed_units.txt");
        var seen = await Ask(new HostBasics(), runner, bad.Root);
        Assert.Equal($"/etc/{file} names nobody", Assert.Single(seen.Gaps).Why);
        var (first, second, _) = Twice(await Ask(new HostBasics(), runner, good.Root), seen);
        Assert.Contains("R-PRIV-04", Rules(first.Records));
        Assert.DoesNotContain(second.Records, r => r.StatusId == FindingRecord.Gone);
    }

    [Fact]
    public async Task DfThatNamesNoDisk()
    {
        const string head = "Filesystem Type 1024-blocks Used Available Capacity Mounted on\n";
        using var tree = new TempTree().AddFixtures("host/etc", "etc");
        Task<Observation> Df(string disks) =>
            Ask(
                new HostBasics(),
                Fake.With("df.all", Says(head + disks)).With("systemctl.failed", Says("")),
                tree.Root
            );
        var seen = await Df("");
        Assert.Equal("we asked df, and it named no disk", Assert.Single(seen.Gaps).Why);
        var (first, second, _) = Twice(await Df("/dev/sda1 ext4 100000 97000 3000 97% /\n"), seen);
        Assert.Contains("R-HOUSE-01", Rules(first.Records));
        Assert.DoesNotContain(second.Records, r => r.StatusId == FindingRecord.Gone);
    }

    // ---- the package lists ----

    private static RunResult Upgradable(int waiting) => Says(AptAnswer.Head + AptAnswer.Many(waiting));

    [Fact]
    public async Task AptThatSaysNothingAtAll()
    {
        using var tree = new TempTree().AddPackageList("archive.example.org");
        var good = await Ask(new HostUpdates(), Fake.With("apt.upgradable", Upgradable(30)), tree.Root);
        var seen = await Ask(new HostUpdates(), Fake.With("apt.upgradable", Says("\n")), tree.Root);
        Assert.Equal((Sight.Failed, "apt gave an empty answer"), (seen.Sight, seen.Why));
        Assert.DoesNotContain(Twice(good, seen).Second.Records, r => r.StatusId == FindingRecord.Gone);
        var nothingWaits = await Ask(new HostUpdates(), Fake.With("apt.upgradable", Upgradable(0)), tree.Root);
        Assert.Equal(Sight.Seen, nothingWaits.Sight);
    }

    private const string None = "the package lists are missing, so nobody can tell",
        OnlyOthers = "we found no package list of the system's own archive, so nobody can tell",
        Shut = "we could not read the package lists, so we cannot tell";

    /// <summary>What counts is the archive that the system itself comes from.</summary>
    [Theory]
    [InlineData("all", null)]
    [InlineData("a copy", null)] // at another address, and it still says whose it is
    [InlineData("older form", null)] // apt keeps the word whose it is in another file then
    [InlineData("made from it", null)]
    [InlineData("only others", OnlyOthers)]
    [InlineData("no word whose", OnlyOthers)]
    [InlineData("no list beside it", OnlyOthers)]
    [InlineData("no name of the system", OnlyOthers)]
    [InlineData("none", None)]
    [InlineData("no folder", None)]
    [InlineData("shut", Shut)]
    public async Task ListsThatDoNotCount(string which, string? why)
    {
        using var before = new TempTree().AddPackageList("archive.example.org");
        using var after = new TempTree().AddPackageList("download.docker.example", "Docker");
        var lists = Path.Combine(after.Root, "var/lib/apt/lists");
        void Remove(string end) =>
            Directory.EnumerateFiles(lists).Where(f => f.Contains(end)).ToList().ForEach(File.Delete);
        switch (which)
        {
            case "all":
                after.AddPackageList("archive.example.org");
                break;
            case "a copy":
                after.AddPackageList("mirror.example.net_some_where");
                break;
            case "older form":
                after.AddPackageList("archive.example.org");
                var release = Path.Combine(lists, "archive.example.org_dists_stable_");
                File.WriteAllText(release + "Release", "Origin: Ubuntu\nLabel: Ubuntu\nSuite: stable\n");
                File.Delete(release + "InRelease");
                Directory.SetLastWriteTimeUtc(lists, FixedClock.Now.UtcDateTime);
                break;
            case "made from it":
                after.AddPackageList("archive.example.org");
                after.Add("etc/os-release", "ID=linuxmint\nID_LIKE='ubuntu debian'\n");
                break;
            case "no word whose":
                after.AddPackageList("archive.example.org");
                Remove("InRelease");
                break;
            case "no list beside it":
                after.AddPackageList("archive.example.org");
                File.Delete(Path.Combine(lists, "archive.example.org_dists_stable_main_binary-amd64_Packages.lz4"));
                break;
            case "no name of the system":
                after.AddPackageList("archive.example.org");
                File.Delete(Path.Combine(after.Root, "etc/os-release"));
                break;
            case "none":
                Remove("");
                break;
            case "no folder":
                Directory.Delete(lists, true);
                break;
            case "shut": // no folder can be read there, by nobody. So root sees the same.
                Directory.Delete(lists, true);
                File.CreateSymbolicLink(lists, lists);
                break;
        }
        static FakeRunner Pro(int normal, int esm) =>
            Fake.With(
                    "pro.updates",
                    Says(
                        """{"data": {"attributes": {"summary": {"num_esm_apps_updates": ESM, "num_esm_infra_updates": 0, "num_standard_security_updates": SECURITY, "num_updates": ALL}}}}"""
                            .Replace("ESM", $"{esm}")
                            .Replace("SECURITY", $"{normal}")
                            .Replace("ALL", $"{normal + esm}")
                    )
                )
                .With("pro.reboot", "host/pro_reboot.json")
                .With("pro.unattended", "host/pro_unattended.json");
        var good = await Ask(new HostUpdates(), Pro(3, 2), before.Root);
        var seen = await Ask(new HostUpdates(), Pro(0, 0), after.Root);
        var (first, second, note) = Twice(good, seen);
        Assert.Equal(["R-UPD-01", "R-UPD-05"], Rules(first.Records));
        if (why is null)
        {
            Assert.Empty(seen.Gaps);
            Assert.All(second.Records, r => Assert.Equal(FindingRecord.Gone, r.StatusId));
            return;
        }

        Assert.Equal(why, Assert.Single(seen.Gaps).Why);
        Assert.All(second.Records, r => Assert.Equal(FindingRecord.StillThere, r.StatusId));
        Assert.Contains(why == Shut ? "look who may read the folder /var/lib/apt/lists" : "run apt update", note);
        Assert.DoesNotContain("let us in", note);
    }

    /// <summary>Only pro knows the updates from the extended support, so without it nobody can tell that they are gone.</summary>
    [Fact]
    public async Task WithoutProTheUpdatesOfTheExtendedSupportStay()
    {
        using var tree = new TempTree().AddPackageList("archive.example.org");
        var seen = await Ask(new HostUpdates(), Fake.With("apt.upgradable", Upgradable(0)), tree.Root);
        var second = Twice(Build.Updates(2, 0, esm: 2)[0], seen).Second;
        Assert.Equal(
            FindingRecord.StillThere,
            Assert.Single(second.Records, r => r.FindingInfo.Analytic.Uid == "R-UPD-05").StatusId
        );
    }

    // ---- Trivy ----

    /// <summary>It leaves the list of results out, or gives an empty one, when it found nothing that it knows how to search.</summary>
    [Theory]
    [InlineData(",\"Results\":[{\"Vulnerabilities\":[]}]", true)]
    [InlineData(",\"Results\":[{}]", true)]
    [InlineData(",\"Results\":[]", false)]
    [InlineData(",\"Results\":[null]", false)]
    [InlineData(",\"Results\":null", false)]
    [InlineData("", false)]
    public async Task AnImageInWhichNothingCouldBeSearched(string results, bool isAnswer)
    {
        using var trivy = new FakeTrivy();
        var image = FakeTrivy.Image(1);
        trivy.Finds(image, new FakeTrivy.Line("CVE-2030-1", "CRITICAL", "1.1"));
        var good = await trivy.Look(FakeTrivy.Uses("shop", 1));
        trivy.Finds(image, $"{{\"SchemaVersion\":2,\"Metadata\":{{\"ImageID\":\"{image}\"}}{results}}}");
        var seen = await trivy.Look(FakeTrivy.Uses("shop", 1));
        Assert.Equal(isAnswer ? 1 : 0, ((ImageHolesData)seen.Data!).Images);
        var second = Twice(good, seen).Second;
        var hole = Assert.Single(second.Records, r => r.FindingInfo.Analytic.Uid == "R-HOLE-01");
        Assert.Equal(isAnswer ? FindingRecord.Gone : FindingRecord.StillThere, hole.StatusId);
        const string why =
            "we did not look into it, because the scanner for known holes (trivy) found nothing in it that it knows how to search";
        Assert.Equal(isAnswer ? 0 : 1, seen.Gaps.Count(g => (g.What, g.Why) == ("the image of shop", why)));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task NothingToSearchInOneOrInSeveral(int images)
    {
        using var trivy = new FakeTrivy();
        var uses = Enumerable.Range(1, images).Select(n => FakeTrivy.Uses($"shop-{n}", n)).ToArray();
        foreach (var image in Enumerable.Range(1, images).Select(FakeTrivy.Image))
        {
            trivy.Finds(image, $"{{\"SchemaVersion\":2,\"Metadata\":{{\"ImageID\":\"{image}\"}}}}");
        }

        var seen = await trivy.Look(uses);
        var gap = Assert.Single(seen.Gaps, g => g.Why.Contains("knows how to search"));
        Assert.Contains($"did not look into {(images == 1 ? "it" : "them")}, ", gap.Why);
        Assert.EndsWith($" found nothing in {(images == 1 ? "it" : "them")} that it knows how to search", gap.Why);
        Assert.Equal(images, gap.Subjects!.Count);
    }
}
