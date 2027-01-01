using System.Text.Json;
using Checkup.Json;
using Checkup.Probes;
using Checkup.Run;
using Checkup.Tests.Support;

namespace Checkup.Tests;

public class HostProbeTests
{
    private const UnixFileMode Mode644 = (UnixFileMode)0b110_100_100;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<Observation> Run(IProbe probe, IRunner runner, string root = "/nonexistent") =>
        probe.RunAsync(new ProbeEnv(runner, new FixedClock(), root, "/nonexistent.sock", null), Ct);

    private static HostListeners ListenerProbe(params (string Address, string Interface)[] local) =>
        new(() => local.ToDictionary(l => l.Address, l => l.Interface));

    private static string Json(Observation o) => JsonSerializer.Serialize(o, CheckupJson.Default.Observation);

    [Fact]
    public async Task ListenersParse()
    {
        var obs = await Run(
            ListenerProbe(("172.17.0.1", "docker0")),
            Fake.With("ss.tcp", "host/ss_tcp.txt").With("ss.udp", "host/ss_udp_empty.txt")
        );
        Assert.Equal(Sight.Seen, obs.Sight);
        var l = Assert.IsType<Listeners>(obs.Data);
        Assert.Equal(6, l.Items.Count);
        Assert.Equal(new Listener("tcp", "0.0.0.0", 22, "", "sshd", 812), l.Items[0]);
        Assert.Equal(new Listener("tcp", "::", 443, "", "nginx", 901), l.Items[2]);
        Assert.Equal(new Listener("tcp", "100.64.0.7", 8443, "wg0", "", 0), l.Items[3]);
        Assert.Equal(("*", 9100), (l.Items[4].Addr, l.Items[4].Port));
        Assert.Equal("docker0", l.Items[5].Iface); // ss does not say, the server's own interfaces do
        Assert.Equal("", l.Items[1].Process);
        Assert.False(l.OwnersVisible);
    }

    [Fact]
    public async Task UdpListenersAreKeptOnce()
    {
        var obs = await Run(
            ListenerProbe(),
            Fake.With("ss.tcp", "host/ss_udp_empty.txt").With("ss.udp", "host/ss_udp.txt")
        );
        Assert.Equal(
            ["udp 127.0.0.53 lo 53", "udp 0.0.0.0  51820"],
            Assert.IsType<Listeners>(obs.Data).Items.Select(i => $"{i.Proto} {i.Addr} {i.Iface} {i.Port}")
        );
    }

    [Fact]
    public async Task ListenersBlind()
    {
        var obs = await Run(ListenerProbe(), new FakeRunner([]));
        Assert.Equal(Sight.ToolMissing, obs.Sight);
        Assert.Contains("iproute2", obs.Unlock);
        Assert.Null(obs.Data);
    }

    [Fact]
    public async Task ListenersCutOffAreNotParsed()
    {
        var obs = await Run(
            ListenerProbe(),
            Fake.With("ss.tcp", FakeRunner.Result(RunOutcome.Ok, "LISTEN 0 1 0.0.0.0:1 0.0.0.0:*", truncated: true))
                .With("ss.udp", "host/ss_udp_empty.txt")
        );
        Assert.Equal(Sight.Failed, obs.Sight);
        Assert.Contains("longer than we read", obs.Why);
    }

    private static TempTree WithLists(TimeSpan age) => new TempTree().AddPackageList("archive.example.org", age: age);

    private static FakeRunner Pro() =>
        Fake.With("pro.updates", "host/pro_updates.json")
            .With("pro.reboot", "host/pro_reboot.json")
            .With("pro.unattended", "host/pro_unattended.json");

    [Fact]
    public async Task UpdatesFromPro()
    {
        using var tree = WithLists(TimeSpan.FromHours(5));
        var obs = await Run(new HostUpdates(), Pro(), tree.Root);
        Assert.Equal(Sight.Seen, obs.Sight);
        Assert.Equal(
            new Updates(
                50,
                0,
                44,
                false,
                true,
                new DateTimeOffset(2030, 3, 5, 6, 0, 0, 123, 456, TimeSpan.Zero),
                TimeSpan.FromHours(5)
            ),
            obs.Data
        );
    }

    [Fact]
    public async Task UpdatesStaleLists()
    {
        using var tree = WithLists(TimeSpan.FromDays(9));
        var obs = await Run(new HostUpdates(), Pro(), tree.Root);
        Assert.Equal(Sight.Stale, obs.Sight);
        Assert.Contains("package lists are 9 days old", obs.Why);
        Assert.NotNull(obs.Unlock);
    }

    [Fact]
    public async Task UpdatesFreshStampCounts()
    {
        // A refresh that brings nothing new leaves the folder's time alone, but writes the stamp.
        using var tree = WithLists(TimeSpan.FromDays(9));
        var stamp = tree.Add("var/lib/apt/periodic/update-success-stamp");
        File.SetLastWriteTimeUtc(stamp, FixedClock.Now.AddHours(-1).UtcDateTime);
        Assert.Equal(Sight.Seen, (await Run(new HostUpdates(), Pro(), tree.Root)).Sight);
    }

    [Fact]
    public async Task UpdatesNoPro()
    {
        using var tree = WithLists(TimeSpan.FromHours(5));
        tree.Add("var/run/reboot-required");
        var obs = await Run(new HostUpdates(), Fake.With("apt.upgradable", "host/apt_upgradable.txt"), tree.Root);
        Assert.Equal(Sight.Seen, obs.Sight);
        var u = Assert.IsType<Updates>(obs.Data);
        Assert.Equal((2, 1), (u.Total, u.Security));
        Assert.True(u.RebootRequired);
        Assert.Null(u.UnattendedEnabled); // not known is not "off"
        Assert.Equal(["R-UPD-04", "R-UPD-05"], obs.Gaps.SelectMany(g => g.Rules));
    }

    [Fact]
    public async Task UpdatesNoApt() =>
        Assert.Equal(Sight.NotPresent, (await Run(new HostUpdates(), new FakeRunner([]))).Sight);

    [Fact]
    public async Task UpdatesGarbage()
    {
        var obs = await Run(
            new HostUpdates(),
            Fake.With("pro.updates", FakeRunner.Result(RunOutcome.Ok, "Traceback: password={oops"))
        );
        Assert.Equal(Sight.Failed, obs.Sight);
    }

    [Fact]
    public async Task BasicsSecretLikeFiles()
    {
        using var tree = new TempTree();
        tree.Add("srv/.env", Canary.Values[0], Mode644);
        tree.Add("srv/id_ed25519", Canary.Values[3]);
        tree.Add("srv/notes.txt", Canary.Values[1], Mode644);
        tree.Add("srv/app/credentials.json", Canary.Values[2], (UnixFileMode)0b110_100_000);
        tree.Add("srv/locked.pem", Canary.Values[4], UnixFileMode.None);
        // None of these is a secret, whatever the name says.
        tree.Add("srv/.env.example", "", Mode644);
        tree.Add("srv/fullchain.pem", "", Mode644);
        tree.Add("srv/ssl-dhparams.pem", "", Mode644);
        tree.Add("srv/app/credentials.ts", "", Mode644);
        tree.Add("srv/app/node_modules/x/.env", "", Mode644);
        tree.Add("usr/.env", "", Mode644);
        File.CreateSymbolicLink(Path.Combine(tree.Root, "srv/link.pem"), "/etc/hostname");

        var obs = await Run(new HostBasics(), new FakeRunner([]), tree.Root);
        var b = Assert.IsType<Basics>(obs.Data);
        Assert.Equal(
            ["/srv/.env", "/srv/app/credentials.json", "/srv/id_ed25519", "/srv/locked.pem"],
            b.SecretLikeFiles.Select(f => f.Path)
        );
        Assert.Equal(
            [Mode644, (UnixFileMode)0b110_100_000, (UnixFileMode)0b110_000_000, UnixFileMode.None],
            b.SecretLikeFiles.Select(f => f.Mode)
        );
        Assert.Contains("\"0640\"", Json(obs));
        Canary.AssertNone(Json(obs));
    }

    /// <summary>Ubuntu's own images for the cloud bring these, for everybody to read.</summary>
    [Theory]
    [InlineData("etc/pki/fwupd/LVFS-CA.pem")]
    [InlineData("etc/pki/fwupd/LVFS-CA-2025PQ.pem")]
    [InlineData("etc/pki/fwupd-metadata/LVFS-CA.pem")]
    [InlineData("etc/pki/fwupd-metadata/LVFS-CA-2025PQ.pem")]
    [InlineData("etc/pollinate/entropy.ubuntu.com.pem")]
    public async Task BasicsPublicCertificatesOfTheSystem(string path)
    {
        using var tree = new TempTree();
        tree.Add(path, "", Mode644);
        tree.Add("etc/pki/shop.pem", "", Mode644); // beside them, and nobody knows what it is
        Assert.Equal(["/etc/pki/shop.pem"], await SecretLike(tree));
    }

    [Fact]
    public async Task BasicsNumberedCertificates()
    {
        using var tree = new TempTree();
        const string folder = "etc/letsencrypt/archive/shop.example/";
        foreach (var name in (string[])["cert1.pem", "chain12.pem", "fullchain1.pem", "fullchain3.pem"])
        {
            tree.Add(folder + name, "", Mode644);
        }

        // A number makes nothing public that is not public without it.
        foreach (var name in (string[])["ca1.key", "privkey1.pem", "shop-cert1.pem"])
        {
            tree.Add(folder + name, "", Mode644);
        }

        Assert.Equal(
            [$"/{folder}ca1.key", $"/{folder}privkey1.pem", $"/{folder}shop-cert1.pem"],
            (await SecretLike(tree)).Order(StringComparer.Ordinal)
        );
    }

    private static async Task<string[]> SecretLike(TempTree tree) =>
        [
            .. Assert
                .IsType<Basics>((await Run(new HostBasics(), new FakeRunner([]), tree.Root)).Data)
                .SecretLikeFiles.Select(f => f.Path),
        ];

    [Fact]
    public async Task BasicsSaysWhichFoldersStayedShut()
    {
        TempTree.NotAsRoot();
        using var tree = new TempTree();
        tree.Add("srv/shut/.env");
        File.SetUnixFileMode(Path.Combine(tree.Root, "srv/shut"), UnixFileMode.None);
        try
        {
            var obs = await Run(
                new HostBasics(),
                Fake.With("df.all", "host/df.txt").With("systemctl.failed", "host/failed_units.txt"),
                tree.Root
            );
            Assert.Equal(Sight.Seen, obs.Sight);
            var gap = Assert.Single(obs.Gaps, g => g.What.Contains("1 folder"));
            Assert.Equal(["R-SECRET-01"], gap.Rules);
            Assert.Equal(["file/srv/shut/*"], gap.Subjects!);
        }
        finally
        {
            File.SetUnixFileMode(Path.Combine(tree.Root, "srv/shut"), (UnixFileMode)0b111_000_000);
        }
    }

    [Fact]
    public async Task BasicsWhoCanReallyRead()
    {
        // The mode of the file alone does not say it: a closed folder above keeps others out, and a group
        // with nobody else in it opens nothing.
        using var tree = new TempTree();
        var me = Environment.UserName;
        tree.Add("srv/open/.env", "", Mode644);
        tree.Add("srv/closed/in/.env", "", Mode644);
        File.SetUnixFileMode(tree.Root, (UnixFileMode)0b111_101_101); // made for its owner only
        foreach (var d in new[] { "srv", "srv/open", "srv/closed/in" })
        {
            File.SetUnixFileMode(Path.Combine(tree.Root, d), (UnixFileMode)0b111_101_101);
        }

        File.SetUnixFileMode(Path.Combine(tree.Root, "srv/closed"), (UnixFileMode)0b111_000_000);
        Assert.True(FileStat.TryGet(tree.Root, out var uid, out var gid, out _, out _));

        async Task<FileFact[]> Look(string groupMembers)
        {
            tree.Add("etc/passwd", $"{me}:x:{uid}:{gid}::/:/bin/sh\n");
            tree.Add("etc/group", $"{me}:x:{gid}:{groupMembers}\n");
            return [.. ((Basics)(await Run(new HostBasics(), new FakeRunner([]), tree.Root)).Data!).SecretLikeFiles];
        }

        var alone = await Look("");
        Assert.Equal(
            [("/srv/closed/in/.env", false, false), ("/srv/open/.env", false, true)],
            alone.Select(f => (f.Path, f.OpenToGroup, f.OpenToEveryone))
        );
        var shared = await Look("deploy");
        Assert.Equal([false, true], shared.Select(f => f.OpenToGroup));
    }

    [Fact]
    public async Task BasicsRootEquivalent()
    {
        using var tree = new TempTree().AddFixtures("host/etc", "etc");
        var b = Assert.IsType<Basics>((await Run(new HostBasics(), new FakeRunner([]), tree.Root)).Data);
        Assert.Equal(["docker", "sudo"], b.RootEquivalent.Keys.Order());
        Assert.Equal(["anna"], b.RootEquivalent["sudo"]);
        Assert.Equal(["anna", "deploy"], b.RootEquivalent["docker"]);
    }

    [Fact]
    public async Task BasicsDisksAndUnits()
    {
        using var tree = new TempTree();
        var obs = await Run(
            new HostBasics(),
            Fake.With("df.all", "host/df.txt").With("systemctl.failed", "host/failed_units.txt"),
            tree.Root
        );
        var b = Assert.IsType<Basics>(obs.Data);
        Assert.DoesNotContain(obs.Gaps, g => g.Rules.Any(r => r is "R-HOUSE-01" or "R-QUIET-03"));
        Assert.Equal(
            [
                new Disk("/", "ext4", 98_000_000L * 1024, 84_000_000L * 1024),
                new Disk("/srv/more space", "xfs", 50_000_000L * 1024, 10_000_000L * 1024),
            ],
            b.Disks
        );
        Assert.Equal(["nightly-report.service"], b.FailedUnits);
    }

    /// <summary>What the kernel shows as files is no disk. A name that only begins the same is one.</summary>
    [Theory]
    [InlineData("/sys/firmware/other", false)]
    [InlineData("/proc/fs/other", false)]
    [InlineData("/dev/other", false)]
    [InlineData("/dev", false)]
    [InlineData("/system", true)]
    [InlineData("/devel/data", true)]
    [InlineData("/srv/sys/data", true)]
    public async Task BasicsNoDiskBelowTheFoldersOfTheKernel(string mount, bool isDisk)
    {
        using var tree = new TempTree();
        var df =
            "Filesystem Type 1024-blocks Used Available Capacity Mounted on\n"
            + $"/dev/sda1 ext4 100000 10000 90000 10% /\nsome ext4 100000 97000 3000 97% {mount}\n";
        var obs = await Run(
            new HostBasics(),
            Fake.With("df.all", FakeRunner.Result(RunOutcome.Ok, df)).With("systemctl.failed", "host/failed_units.txt"),
            tree.Root
        );
        string[] wanted = isDisk ? ["/", mount] : ["/"];
        Assert.Equal(wanted, Assert.IsType<Basics>(obs.Data).Disks.Select(d => d.Mount));
        Assert.DoesNotContain(obs.Gaps, g => g.Rules.Contains("R-HOUSE-01"));
    }

    [Fact]
    public async Task BasicsWithoutToolsSaysSo()
    {
        using var tree = new TempTree();
        var obs = await Run(new HostBasics(), new FakeRunner([]), tree.Root);
        Assert.Null(Assert.IsType<Basics>(obs.Data).FailedUnits);
        Assert.Contains(obs.Gaps, g => g.Why == "df is not installed" && g.Rules.Contains("R-HOUSE-01"));
        Assert.Contains(obs.Gaps, g => g.Why == "systemctl is not installed" && g.Rules.Contains("R-QUIET-03"));
    }
}
