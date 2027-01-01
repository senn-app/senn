using Checkup.Notes;
using Checkup.Probes;
using Checkup.Run;
using Checkup.Tests.Support;

namespace Checkup.Tests;

/// <summary>
/// Docker's archive has no part for security, so nobody can tell which of its updates close a hole. That is said when one
/// waits, and only when we know that the archive is not the system's own.
/// </summary>
public class OtherArchiveTests
{
    private const string Untold = ": it comes from another archive than the system's own, and that one does not say.";

    private const string Docker = "download.docker.com_linux_debian_dists_trixie_InRelease";

    /// <summary>The lists of the system itself, and what "beside" adds. An origin or a suite can be missing.</summary>
    private static TempTree Server(
        string id,
        string like,
        string own,
        params (string File, string? Origin, string? Suite)[] beside
    )
    {
        var tree = new TempTree().AddPackageList("deb.example.org", own);
        tree.Add("etc/os-release", $"NAME=\"Example\"\nID={id}\nID_LIKE=\"{like}\"\n");
        foreach (var (file, origin, suite) in beside)
        {
            tree.Add(
                $"var/lib/apt/lists/{file}",
                "Hash: SHA512\n\n"
                    + (origin is null ? "" : $"Origin: {origin}\n")
                    + (suite is null ? "" : $"Suite: {suite}\n")
            );
        }

        Directory.SetLastWriteTimeUtc(Path.Combine(tree.Root, "var/lib/apt/lists"), FixedClock.Now.UtcDateTime);
        return tree;
    }

    private static TempTree Debian() =>
        Server(
            "debian",
            "",
            "Debian",
            (Docker, "Docker", "trixie"),
            ("deb.example.org_debian-security_dists_trixie-security_InRelease", "Debian", "stable-security"),
            ("pkgs.example.org_core_deb_InRelease", "obs://build.example.org/core", null),
            ("other.example.org_dists_other_InRelease", "Other", "other"),
            ("other.example.org_dists_other-security_InRelease", "Other", "other-security"),
            ("mirror.example.org_dists_shared_InRelease", "Other", "shared")
        );

    private static async Task<Observation> Ask(TempTree tree, FakeRunner runner) =>
        await new HostUpdates().RunAsync(
            new ProbeEnv(runner, new FixedClock(), tree.Root, "/nonexistent.sock", null),
            TestContext.Current.CancellationToken
        );

    private static FakeRunner Apt(string blocks) =>
        Fake.With("apt.upgradable", FakeRunner.Result(RunOutcome.Ok, AptAnswer.Head + blocks));

    private static Gap? Told(Observation seen) =>
        seen.Gaps.SingleOrDefault(g => g.What.Contains("closes a known hole"));

    private static FakeRunner Pro(
        int total,
        int security,
        params (string Package, string Origin, string From)[] updates
    ) =>
        Fake.With(
            "pro.updates",
            FakeRunner.Result(
                RunOutcome.Ok,
                $$$"""{"data":{"attributes":{"summary":{"num_updates":{{{total}}},"num_standard_security_updates":{{{security}}},"num_esm_apps_updates":0,"num_esm_infra_updates":0},"updates":["""
                    + string.Join(
                        ",",
                        updates.Select(u =>
                            $$"""{"package":"{{u.Package}}","origin":"{{u.Origin}}","provided_by":"{{u.From}}","version":"2"}"""
                        )
                    )
                    + "]}}}"
            )
        );

    /// <summary>What pro answered on Ubuntu 24.04 with the archives of Docker and of Kubernetes: 21 versions of 11 packages.</summary>
    [Fact]
    public async Task ARealAnswerOfPro()
    {
        using var tree = Server(
            "ubuntu",
            "debian",
            "Ubuntu",
            ("archive.ubuntu.com_ubuntu_dists_noble_InRelease", "Ubuntu", "noble"),
            ("security.ubuntu.com_ubuntu_dists_noble-security_InRelease", "Ubuntu", "noble-security"),
            ("download.docker.com_linux_ubuntu_dists_noble_InRelease", "Docker", "noble"),
            ("pkgs.k8s.io_core:_stable:_v1.33_deb_InRelease", "obs://build.example.org/core", null)
        );
        var seen = await Ask(tree, Fake.With("pro.updates", "host/pro_updates_docker.json"));
        Assert.Equal((11, 6), (((Updates)seen.Data!).Total, ((Updates)seen.Data).Security));
        Assert.Empty(Told(seen)!.Rules); // no finding goes up or down with it
        Assert.Contains(
            "Whether an update for containerd.io, docker-buildx-plugin, docker-ce and 2 more closes a known hole"
                + Untold,
            NoteRenderer.Render(NoteTests.VisitOf([seen]))
        );
    }

    /// <summary>What apt answered on Debian 13 with the same two archives.</summary>
    [Fact]
    public async Task ARealAnswerOfApt()
    {
        using var tree = Debian();
        var seen = await Ask(tree, Fake.With("apt.upgradable", "host/apt/debian-13-docker.txt"));
        Assert.Equal((5, 0), (((Updates)seen.Data!).Total, ((Updates)seen.Data).Security));
        Assert.Contains(
            "Whether an update for containerd.io, docker-buildx-plugin, docker-ce and 2 more closes a known hole"
                + Untold,
            NoteRenderer.Render(NoteTests.VisitOf([seen]))
        );
    }

    [Theory]
    [InlineData(1, "one")]
    [InlineData(2, "one and three")]
    [InlineData(3, "one, three and two")]
    [InlineData(4, "four, one, three and 1 more")]
    public async Task UpToThreeAreNamed(int count, string names)
    {
        using var tree = Debian();
        string[] all = ["one", "three", "two", "four"];
        var seen = await Ask(
            tree,
            Apt(string.Concat(all.Take(count).Select(n => AptAnswer.Waits(n, "trixie"))) + AptAnswer.Waits("bash"))
        );
        Assert.Equal($"whether an update for {names} closes a known hole", Told(seen)!.What);
    }

    /// <summary>In doubt we say nothing: the system's own archive goes by the same name, or it has a newer version too.</summary>
    [Theory]
    [InlineData("stable", null)] // the system's own
    [InlineData("stable", "trixie")]
    [InlineData("trixie", "stable-security")]
    [InlineData("trixie,stable", null)]
    [InlineData("nobody-knows", null)]
    [InlineData("other-security", null)] // this one does say it, and so its other part is left out too
    [InlineData("other", null)]
    [InlineData("shared", null)]
    public async Task WhatIsNotSaid(string archives, string? between)
    {
        using var tree = Debian();
        Assert.Null(Told(await Ask(tree, Apt(AptAnswer.Waits("tool", archives, between)))));
    }

    /// <summary>pro does not know that the archive of somebody else has a part for security. Its address and its owner do say it.</summary>
    [Theory]
    [InlineData("other.example.org", false)]
    [InlineData("mirror.example.org", false)] // the same owner at another address
    [InlineData("download.docker.com", true)]
    public async Task AnArchiveWithAPartForSecurity(string host, bool isSaid)
    {
        using var tree = Debian();
        Assert.Equal(isSaid, Told(await Ask(tree, Pro(1, 0, ("tool", host, "standard-updates")))) is not null);
    }

    /// <summary>A newer version from the system's own archive, or a fix, tells enough about a package.</summary>
    [Theory]
    [InlineData("deb.example.org", "standard-updates")]
    [InlineData("deb.example.org", "standard-security")]
    [InlineData("download.docker.com", "standard-security")]
    [InlineData("download.docker.com", "esm-apps")]
    public async Task APackageThatWaitsInTwoArchives(string host, string from)
    {
        using var tree = Debian();
        var seen = await Ask(
            tree,
            Pro(2, 0, ("tool", "download.docker.com", "standard-updates"), ("tool", host, from))
        );
        Assert.Null(Told(seen));
    }

    /// <summary>As long as the same updates wait, the weekly note does not say it again.</summary>
    [Fact]
    public async Task ItStaysTheSameUntilSomethingChanges()
    {
        using var tree = Debian();
        Assert.True(Told(await Ask(tree, Apt(AptAnswer.Waits("tool", "trixie"))))!.Standing);
    }

    /// <summary>For two kinds of processor apt has a block each.</summary>
    [Fact]
    public async Task ANameIsThereOnce()
    {
        using var tree = Debian();
        var seen = await Ask(
            tree,
            Apt(AptAnswer.Waits("tool", "trixie") + AptAnswer.Waits("tool", "trixie", arch: "i386"))
        );
        Assert.Equal("whether an update for tool closes a known hole", Told(seen)!.What);
    }

    [Fact]
    public async Task TheExtendedSupportIsInTheTotal()
    {
        using var tree = Debian();
        var answer = """
            {"data":{"attributes":{"summary":{"num_updates":6,"num_standard_security_updates":1,"num_esm_apps_updates":2,"num_esm_infra_updates":1},"updates":[
            {"package":"a","origin":"x","provided_by":"standard-security"},{"package":"b","origin":"x","provided_by":"esm-apps"},
            {"package":"c","origin":"x","provided_by":"esm-apps"},{"package":"d","origin":"x","provided_by":"esm-infra"},
            {"package":"e","origin":"x","provided_by":"standard-updates"},{"package":"e","origin":"x","provided_by":"standard-updates"}]}}}
            """;
        var seen = (Updates)(await Ask(tree, Fake.With("pro.updates", FakeRunner.Result(RunOutcome.Ok, answer)))).Data!;
        Assert.Equal((5, 1, 3), (seen.Total, seen.Security, seen.Esm));
    }

    [Fact]
    public async Task NothingIsSaidWhenNothingWaits()
    {
        using var tree = Debian();
        Assert.Null(Told(await Ask(tree, Apt(""))));
        Assert.Null(Told(await Ask(tree, Pro(0, 0))));
    }

    /// <summary>Docker's archive for Ubuntu goes by the name of Ubuntu's own, so apt's answer does not tell them apart.</summary>
    [Fact]
    public async Task TwoArchivesWithOneName()
    {
        using var tree = Server(
            "ubuntu",
            "debian",
            "Ubuntu",
            ("archive.example.org_ubuntu_dists_noble_InRelease", "Ubuntu", "noble"),
            ("download.docker.com_linux_ubuntu_dists_noble_InRelease", "Docker", "noble")
        );
        Assert.Null(Told(await Ask(tree, Apt(AptAnswer.Waits("docker-ce", "noble")))));
        Assert.NotNull(Told(await Ask(tree, Pro(1, 0, ("docker-ce", "download.docker.com", "standard-updates")))));
    }

    /// <summary>One address can hold the archives of many, and the extended support of Ubuntu is Ubuntu's.</summary>
    [Theory]
    [InlineData("mirror.example.org", "standard-updates", false)]
    [InlineData("esm.example.org", "standard-updates", false)]
    [InlineData("nobody.example.org", "standard-updates", false)]
    [InlineData("", "standard-updates", false)]
    [InlineData("docker.example.org", "standard-security", false)]
    [InlineData("docker.example.org", "standard-updates", true)]
    [InlineData("port.example.org", "standard-updates", true)]
    [InlineData("nameless.example.org", "standard-updates", true)]
    public async Task TheAddressSaysWhose(string host, string from, bool isSaid)
    {
        using var tree = Server(
            "ubuntu",
            "debian",
            "Ubuntu",
            ("mirror.example.org_ubuntu_dists_noble_InRelease", "Ubuntu", "noble"),
            ("mirror.example.org_docker_dists_noble_InRelease", "Docker", "noble"),
            ("esm.example.org_infra_ubuntu_dists_noble-infra-updates_InRelease", "UbuntuESM", "noble-infra-updates"),
            ("docker.example.org_dists_noble_Release", "Docker", "noble"),
            ("port.example.org:8080_dists_noble_InRelease", "Other", "noble"),
            ("nameless.example.org_dists_noble_InRelease", null, null),
            ("_srv_own_Release", "Mine", "own")
        );
        var seen = await Ask(tree, Pro(1, from == "standard-updates" ? 0 : 1, ("tool", host, from)));
        Assert.Equal(isSaid, Told(seen) is not null);
    }

    /// <summary>
    /// Linux Mint has an archive of its own and Ubuntu's. A system that calls its archive something else would have its own
    /// updates named as those of somebody else.
    /// </summary>
    [Theory]
    [InlineData("linuxmint", "ubuntu debian", "linuxmint", true)]
    [InlineData("pop", "ubuntu debian", "Ubuntu", false)]
    public async Task ASystemMadeFromAnother(string id, string like, string own, bool isSaid)
    {
        using var tree = Server(
            id,
            like,
            own,
            ("archive.example.org_dists_noble_InRelease", "Ubuntu", "noble"),
            ("apt.example.org_dists_x_InRelease", "Somebody", "special")
        );
        Assert.Null(
            Told(await Ask(tree, Apt(AptAnswer.Waits("bash", "noble") + AptAnswer.Waits("mintapps", "stable"))))
        );
        Assert.Equal(isSaid, Told(await Ask(tree, Apt(AptAnswer.Waits("tool", "special")))) is not null);
    }

    [Fact]
    public async Task AFileThatWeCannotReadLeavesItOpen()
    {
        using var tree = Debian();
        File.CreateSymbolicLink(Path.Combine(tree.Root, "var/lib/apt/lists/z_Release"), "/nonexistent");
        Assert.Null(Told(await Ask(tree, Apt(AptAnswer.Waits("docker-ce", "trixie")))));
    }

    /// <summary>pro has an entry for each version. A package counts once, and a fix for two kinds of processor as pro counts it.</summary>
    [Fact]
    public async Task APackageCountsOnce()
    {
        using var tree = Debian();
        (string, string, string)[] all =
        [
            ("docker-ce", "download.docker.com", "standard-updates"),
            ("docker-ce", "download.docker.com", "standard-updates"),
            ("docker-ce", "download.docker.com", "standard-updates"),
            ("libssl3", "deb.example.org", "standard-security"),
            ("libssl3", "deb.example.org", "standard-security"),
            ("rsync", "deb.example.org", "standard-security"),
            ("rsync", "deb.example.org", "standard-updates"),
        ];
        var seen = (Updates)(await Ask(tree, Pro(7, 3, all))).Data!;
        Assert.Equal((4, 3), (seen.Total, seen.Security));
        // A list that does not fit its own summary is not counted.
        Assert.Equal(9, ((Updates)(await Ask(tree, Pro(9, 3, all))).Data!).Total);
    }

    /// <summary>The name of a package comes from the archive.</summary>
    [Fact]
    public async Task ANameIsPlain()
    {
        using var tree = Debian();
        var name = "a\\u001b[31m\\u202e\\n" + new string('b', 300);
        var note = NoteRenderer.Render(
            NoteTests.VisitOf([await Ask(tree, Pro(1, 0, (name, "download.docker.com", "standard-updates")))])
        );
        Assert.Contains("closes a known hole", note);
        Assert.DoesNotContain('\u001b', note);
        Assert.DoesNotContain('\u202e', note);
        Assert.DoesNotContain(new string('b', 100), note);
    }
}
