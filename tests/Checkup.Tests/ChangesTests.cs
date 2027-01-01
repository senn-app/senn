using System.Runtime.CompilerServices;
using Checkup.Answers;
using Checkup.Probes;
using Checkup.Records;
using Checkup.Rules;
using Checkup.Tests.Support;

namespace Checkup.Tests;

/// <summary>An answer was given to a finding as it was. Here the server changes, and never the answer.</summary>
public class ChangesTests
{
    private static Observation[] Port(int port, string process, string address = "0.0.0.0") =>
        [Build.Seen("host.listeners", new Listeners([new Listener("tcp", address, port, "", process, 0)], false))];

    private static Observation[] Flux(bool paused, string reason = "") =>
        Build.Kube(s => s with { Flux = [new("flux-system", "kustomization", "shop", false, paused, reason)] });

    private static Observation[] Pod(string waiting = "", int restarts = 0) =>
        Build.Kube(Build.Workload(Build.KContainer(probes: true, waiting: waiting, restarts: restarts)));

    private static Observation[] Mounts(params string[] sources) =>
        Build.Docker(Build.Container(mounts: [.. sources.Select(s => new Mount("bind", s, "/x", true))]));

    private static Observation[] Disk(int percent) => Build.Basics(disks: [new("/", "ext4", 1000, 10 * percent)]);

    internal static Observation[] HostPorts(string address, params int[] ports) =>
        Build.Kube(Build.Workload(Build.KContainer(probes: true, hostPorts: ports, hostIp: address)));

    /// <summary>All the ports that data stores and admin tools use. As one list they are longer than a fact may be.</summary>
    internal static readonly int[] DataPorts =
    [
        2375,
        2376,
        3306,
        5432,
        5984,
        6379,
        6443,
        8086,
        9000,
        9042,
        9090,
        9200,
        9300,
        10250,
        11211,
        15672,
        27017,
    ];

    private static Observation[] BothFamilies(string four, string six, bool sixFirst = false)
    {
        Listener[] two = [new("tcp", "0.0.0.0", 9100, "", four, 0), new("tcp", "::", 9100, "", six, 0)];
        return [Build.Seen("host.listeners", new Listeners(sixFirst ? [two[1], two[0]] : two, true))];
    }

    private static Observation[] Published(params string[] addresses) =>
        Build.Docker(Build.Container(published: [.. addresses.Select(a => new PortBinding(a, 3000, 3000, "tcp"))]));

    private static Observation[] Secret(string group, bool everyone = false, int daysAgo = 0) =>
        Build.Basics(
            files:
            [
                Build.File("/srv/.env", (UnixFileMode)0b110_100_000, group: true, everyone: everyone) with
                {
                    Group = group,
                    ModTime = Build.Now.AddDays(-daysAgo),
                },
            ]
        );

    private static Observation[] Claims(params string[] claims) =>
        Build.Kube(Build.Workload(Build.Healthy) with { Pvcs = claims });

    private static Observation[] StartOnly(int count, int none = 0) =>
        Build.Kube(
            Build.Workload([
                .. Enumerable
                    .Range(0, count + none)
                    .Select(i => Build.KContainer($"c{i}") with { HasStartCheck = i < count }),
            ])
        );

    private static Container[] Many(int count, Func<string, Container> one) =>
        [.. Enumerable.Range(0, count).Select(i => one($"c{i}"))];

    private static readonly Observation[] WebAsRoot = Build.WebUser("root");

    private static Observation[] WebInGroup(string user, string group) =>
        [.. Build.WebUser(user), .. Build.Basics(groups: (group, [user]))];

    // name, rule, as it was when the owner answered, as it is now, asked again
    internal static readonly (string Name, string Rule, Observation[] Then, Observation[] Now, bool Asked)[] Rows =
    [
        ("flux paused, then not ready", "R-QUIET-01", Flux(paused: true), Flux(paused: false, "BuildFailed"), true),
        (
            "flux not ready for another reason",
            "R-QUIET-01",
            Flux(paused: false, "BuildFailed"),
            Flux(paused: false, "HealthCheckFailed"),
            false
        ),
        ("restarted 10 times, now crashing", "R-QUIET-02", Pod(restarts: 10), Pod("CrashLoopBackOff", 11), true),
        (
            "crashing, now without its image",
            "R-QUIET-02",
            Pod("CrashLoopBackOff", 11),
            Pod("ImagePullBackOff", 11),
            true
        ),
        (
            "without its image, now crashing",
            "R-QUIET-02",
            Pod("ImagePullBackOff", 11),
            Pod("CrashLoopBackOff", 11),
            true
        ),
        // A container that keeps crashing runs for a moment in between. Which of the two we meet is chance.
        ("crashing, met while it was up", "R-QUIET-02", Pod("CrashLoopBackOff", 11), Pod(restarts: 12), false),
        ("restarted 10, then 40 times", "R-QUIET-02", Pod(restarts: 10), Pod(restarts: 40), false),
        ("restarted 10, then 100 times", "R-QUIET-02", Pod(restarts: 10), Pod(restarts: 100), true),
        (
            "writes to /etc, now privileged",
            "R-PRIV-01",
            Mounts("/etc"),
            Build.Docker(Build.Container(privileged: true)),
            true
        ),
        ("writes to /etc, now to all", "R-PRIV-01", Mounts("/etc"), Mounts("/etc", "/"), true),
        ("two folders in another order", "R-PRIV-01", Mounts("/etc", "/run"), Mounts("/run", "/etc"), false),
        (
            "another image",
            "R-PRIV-01",
            Mounts("/etc"),
            Build.Docker(Build.Container(mounts: [new("bind", "/etc", "/x", true)]) with { Image = "shop:2" }),
            false
        ),
        ("disk 91, then 100", "R-HOUSE-01", Disk(91), Disk(100), true),
        ("disk 96, then 100", "R-HOUSE-01", Disk(96), Disk(100), true),
        ("disk 83, then 87", "R-HOUSE-01", Disk(83), Disk(87), false),
        ("disk 91, then 94", "R-HOUSE-01", Disk(91), Disk(94), false),
        ("disk 100, then 96", "R-HOUSE-01", Disk(100), Disk(96), false),
        ("1 security update, then 200", "R-UPD-01", Build.Updates(1, 1), Build.Updates(200, 200), true),
        ("1 security update, then 4", "R-UPD-01", Build.Updates(1, 1), Build.Updates(4, 4), false),
        ("20 other updates, then 100", "R-UPD-02", Build.Updates(20), Build.Updates(100), true),
        ("5 from extended support, then 100", "R-UPD-05", Build.Updates(5, esm: 5), Build.Updates(100, esm: 100), true),
        (
            "updates late, now off",
            "R-UPD-04",
            Build.Updates(lastRun: TimeSpan.FromDays(8)),
            Build.Updates(auto: false),
            true
        ),
        (
            "updates later still",
            "R-UPD-04",
            Build.Updates(lastRun: TimeSpan.FromDays(8)),
            Build.Updates(lastRun: TimeSpan.FromDays(30)),
            false
        ),
        (
            "updates off, now nobody knows",
            "R-UPD-04",
            Build.Updates(auto: false),
            Build.Updates(auto: null, lastRun: TimeSpan.FromDays(9)),
            false
        ),
        (
            "certificate ends in 3 days, now ended",
            "R-EXP-01",
            Build.Web(Build.Cert(TimeSpan.FromDays(3))),
            Build.Web(Build.Cert(TimeSpan.FromDays(-1))),
            true
        ),
        (
            "certificate ends in 3 days, now in 2",
            "R-EXP-01",
            Build.Web(Build.Cert(TimeSpan.FromDays(3))),
            Build.Web(Build.Cert(TimeSpan.FromDays(2))),
            false
        ),
        (
            "cluster's certificate ends in 3 days, now ended",
            "R-EXP-02",
            Build.Web(Build.CertOn(":6443", TimeSpan.FromDays(3), "CN=k3s")),
            Build.Web(Build.CertOn(":6443", TimeSpan.FromDays(-1), "CN=k3s")),
            true
        ),
        ("web server in group docker, now root", "R-PRIV-05", WebInGroup("anna", "docker"), WebAsRoot, true),
        ("web server in another group", "R-PRIV-05", WebInGroup("anna", "docker"), WebInGroup("anna", "sudo"), true),
        ("LXD that we could not see now", "R-PRIV-04", Build.InLxd(true, "anna"), Build.InLxd(null, "anna"), false),
        ("LXD that we see now", "R-PRIV-04", Build.InLxd(null, "anna"), Build.InLxd(true, "anna"), false),
        (
            "web server in group lxd, LXD not seen now",
            "R-PRIV-05",
            [.. Build.WebUser("www-data"), .. Build.InLxd(true, "www-data")],
            [.. Build.WebUser("www-data"), .. Build.InLxd(null, "www-data")],
            false
        ),
        ("secret for another group", "R-SECRET-01", Secret("a"), Secret("b"), true),
        (
            "secret for everyone, group changed",
            "R-SECRET-01",
            Secret("a", everyone: true),
            Secret("b", everyone: true),
            false
        ),
        ("secret with another date", "R-SECRET-01", Secret("a", daysAgo: 9), Secret("a"), false),
        ("a second host port", "R-REACH-04", HostPorts("", 5432), HostPorts("", 5432, 6379), true),
        ("host ports in another order", "R-REACH-04", HostPorts("", 6379, 5432), HostPorts("", 5432, 6379), false),
        ("host port on every network", "R-REACH-04", HostPorts("203.0.113.9", 5432), HostPorts("", 5432), true),
        (
            "a port on the server's own network",
            "R-REACH-04",
            Build.Kube(Build.Workload(Build.Healthy) with { HostNetwork = true }),
            Build.Kube(Build.Workload(Build.KContainer(probes: true, hostPorts: [6379])) with { HostNetwork = true }),
            true
        ),
        ("another program", "R-REACH-01", Port(5432, "postgres"), Port(5432, "nc"), true),
        ("another program on another port", "R-REACH-02", Port(9100, "node_exporter"), Port(9100, "nc"), true),
        ("a program nobody can name now", "R-REACH-02", Port(9100, "node_exporter"), Port(9100, ""), false),
        ("a program that has a name now", "R-REACH-02", Port(9100, ""), Port(9100, "node_exporter"), true),
        ("the same program of another account", "R-REACH-01", OpenedBy(5432, 1000), OpenedBy(5432, 0), true),
        ("a port that another account opened", "R-REACH-02", OpenedBy(9100, 1000, ""), OpenedBy(9100, 0, ""), true),
        ("an account that we could not read then", "R-REACH-02", OpenedBy(9100, null), OpenedBy(9100, 0), false),
        ("an account that we cannot read now", "R-REACH-02", OpenedBy(9100, 1000), OpenedBy(9100, null), false),
        ("the device of the port is gone", "R-REACH-02", KernelsPort("wg0"), KernelsPort(), true),
        ("another device beside it", "R-REACH-02", KernelsPort("wg0"), KernelsPort("wg0", "wg1"), false),
        ("one public address, now every network", "R-REACH-03", Published("203.0.113.9"), Published("0.0.0.0"), true),
        (
            "one public address, now two",
            "R-REACH-03",
            Published("203.0.113.9"),
            Published("203.0.113.9", "203.0.113.10"),
            true
        ),
        ("every network, as docker writes it", "R-REACH-03", Published("0.0.0.0", "::"), Published(""), false),
        ("1 claim, then 3", "R-BACK-01", Claims("a"), Claims("a", "b", "c"), true),
        ("1 claim, then 2", "R-BACK-01", Claims("a"), Claims("a", "b"), false),
        (
            "1 container without a check, then 3",
            "R-BACK-02",
            Build.Docker(Many(1, n => Build.Container(n, health: false))),
            Build.Docker(Many(3, n => Build.Container(n, health: false))),
            true
        ),
        ("1 container with a check only for its start, then 3", "R-BACK-02", StartOnly(1), StartOnly(3), true),
        ("3 containers with a check only for their start, then 30", "R-BACK-02", StartOnly(3), StartOnly(30), true),
        ("3 containers with a check only for their start, then 9", "R-BACK-02", StartOnly(3), StartOnly(9), false),
        (
            "2 containers without a check, then one with a check only for its start too",
            "R-BACK-02",
            StartOnly(0, 2),
            StartOnly(1, 2),
            true
        ),
        (
            "3 containers without a check, now with one for their start",
            "R-BACK-02",
            StartOnly(0, 3),
            StartOnly(3),
            false
        ),
        (
            "1 container without a user, then 3",
            "R-PRIV-06",
            Build.Docker(Many(1, n => Build.Container(n, user: ""))),
            Build.Docker(Many(3, n => Build.Container(n, user: ""))),
            true
        ),
        ("1 volume, then 10", "R-HOUSE-03", Build.Docker(0, 0, 1), Build.Docker(0, 0, 10), true),
        (
            "1 stopped container, then 3",
            "R-HOUSE-03",
            Build.Docker(Many(1, n => Build.Container(n, state: "exited", project: ""))),
            Build.Docker(Many(3, n => Build.Container(n, state: "exited", project: ""))),
            true
        ),
        (
            "unused images 3 GB, then 9",
            "R-HOUSE-02",
            Build.Docker(3_000_000_000, 0, 0),
            Build.Docker(9_000_000_000, 0, 0),
            false
        ),
        (
            "unused images 3 GB, then 25",
            "R-HOUSE-02",
            Build.Docker(3_000_000_000, 0, 0),
            Build.Docker(20_000_000_000, 5_000_000_000, 0),
            true
        ),
        (
            "root by another name",
            "R-PRIV-02",
            Build.Docker(Build.Container(user: "0")),
            Build.Docker(Build.Container(user: "root") with { Image = "shop:2" }),
            false
        ),
        (
            "more apps without a policy",
            "R-REACH-05",
            Build.Kube(s => s with { Policies = new Dictionary<string, int>() }, Build.Workload(Build.Healthy)),
            Build.Kube(
                s => s with { Policies = new Dictionary<string, int>() },
                Build.Workload(Build.Healthy),
                Build.Workload(Build.Healthy) with
                {
                    Name = "b",
                }
            ),
            false
        ),
        (
            "one program under IPv4, now under both",
            "R-REACH-02",
            Port(9100, "node_exporter"),
            BothFamilies("node_exporter", "node_exporter"),
            false
        ),
        (
            "two programs, met in the other order",
            "R-REACH-02",
            BothFamilies("nc", "node_exporter"),
            BothFamilies("nc", "node_exporter", sixFirst: true),
            false
        ),
        (
            "another program under IPv6 only",
            "R-REACH-02",
            BothFamilies("node_exporter", "node_exporter"),
            BothFamilies("node_exporter", "nc"),
            true
        ),
        (
            "two programs, now one of them",
            "R-REACH-02",
            BothFamilies("node_exporter", "nc"),
            BothFamilies("node_exporter", "node_exporter"),
            false
        ),
        ("a 17th host port", "R-REACH-04", HostPorts("", DataPorts[..16]), HostPorts("", DataPorts), true),
        (
            "17 host ports in another order",
            "R-REACH-04",
            HostPorts("", DataPorts),
            HostPorts("", [.. DataPorts.Reverse()]),
            false
        ),
        (
            "17 host ports, one gone and none new",
            "R-REACH-04",
            HostPorts("", DataPorts),
            HostPorts("", DataPorts[1..]),
            false
        ),
        ("one host port less", "R-REACH-04", HostPorts("", 5432, 6379), HostPorts("", 5432), false),
        (
            "no host port left",
            "R-REACH-04",
            Build.Kube(Build.Workload(Build.KContainer(probes: true, hostPorts: [6379])) with { HostNetwork = true }),
            Build.Kube(Build.Workload(Build.Healthy) with { HostNetwork = true }),
            false
        ),
        ("one right less", "R-PRIV-01", Mounts("/etc", "/run"), Mounts("/etc"), false),
        ("one right for another", "R-PRIV-01", Mounts("/etc"), Mounts("/run"), true),
        ("every network, now one address", "R-REACH-03", Published("0.0.0.0"), Published("203.0.113.9"), false),
        (
            "two addresses, now one",
            "R-REACH-03",
            Published("203.0.113.9", "203.0.113.10"),
            Published("203.0.113.9"),
            false
        ),
        ("without its image, now restarted often", "R-QUIET-02", Pod("ImagePullBackOff", 11), Pod(restarts: 12), true),
        (
            "1 critical hole, then 3",
            "R-HOLE-01",
            Build.Holes(Build.HolesIn(criticalFix: 1)),
            Build.Holes(Build.HolesIn(criticalFix: 3)),
            true
        ),
        (
            "3 critical holes, then 9",
            "R-HOLE-01",
            Build.Holes(Build.HolesIn(criticalFix: 3)),
            Build.Holes(Build.HolesIn(criticalFix: 9)),
            false
        ),
        (
            "9 high holes, then 10",
            "R-HOLE-01",
            Build.Holes(Build.HolesIn(highFix: 9)),
            Build.Holes(Build.HolesIn(highFix: 10)),
            true
        ),
        (
            "50 high holes, then 199",
            "R-HOLE-01",
            Build.Holes(Build.HolesIn(highFix: 50)),
            Build.Holes(Build.HolesIn(highFix: 199)),
            false
        ),
        (
            "many more high holes beside a critical one",
            "R-HOLE-01",
            Build.Holes(Build.HolesIn(criticalFix: 1, highFix: 1)),
            Build.Holes(Build.HolesIn(criticalFix: 1, highFix: 50)),
            true
        ),
        (
            "only high holes, now a critical one",
            "R-HOLE-01",
            Build.Holes(Build.HolesIn(highFix: 9)),
            Build.Holes(Build.HolesIn(criticalFix: 1, highFix: 9)),
            true
        ),
        (
            "the last critical hole is fixed, and high ones are left",
            "R-HOLE-01",
            Build.Holes(Build.HolesIn(criticalFix: 1, highFix: 9)),
            Build.Holes(Build.HolesIn(highFix: 9)),
            true
        ),
        (
            "one of two critical holes is fixed",
            "R-HOLE-01",
            Build.Holes(Build.HolesIn(criticalFix: 2, highFix: 9)),
            Build.Holes(Build.HolesIn(criticalFix: 1, highFix: 9)),
            false
        ),
        (
            "holes without a fix, and more of them",
            "R-HOLE-01",
            Build.Holes(Build.HolesIn(highFix: 9)),
            Build.Holes(Build.HolesIn(highFix: 9, criticalNoFix: 90, highNoFix: 90, other: 900)),
            false
        ),
        (
            "blind for another reason",
            "R-BLIND-01",
            [Build.Blind("docker", Sight.NotAllowed, "a")],
            [Build.Blind("docker", Sight.Failed, "b")],
            false
        ),
    ];

    public static TheoryData<string> Names => [.. Rows.Select(r => r.Name)];

    /// <summary>Root looks, and finds no program.</summary>
    private static Observation[] OpenedBy(int port, uint? account, string process = "game") =>
        SamePortTests.Ss(SamePortTests.Tcp(process, port) with { SocketUid = account });

    private static Observation[] KernelsPort(params string[] devices) =>
        SamePortTests.Seen(true, [.. devices.Select(d => new Device(d, "wireguard"))], SamePortTests.Udp("", 51820));

    private static FindingRecord Find(Observation[] seen, string rule) =>
        Assert.Single(Checker.Run(seen, Build.Now).Found, f => f.FindingInfo.Analytic.Uid == rule);

    [Theory, MemberData(nameof(Names))]
    public void AskedAgainWhenWhatCountsChanged(string name)
    {
        var (_, rule, then, now, asked) = Rows.Single(r => r.Name == name);
        var (before, after) = (Find(then, rule), Find(now, rule));
        Assert.Equal(before.FindingInfo.Uid, after.FindingInfo.Uid); // the same finding, or this shows nothing
        var reply = new Reply(
            before.FindingInfo.Uid,
            ReplyValue.Intended,
            Build.Now,
            null,
            rule,
            before.Resources[0].Uid,
            Seen.Of(before)
        );
        var record = Assert.Single(
            Replies
                .Apply(
                    [after],
                    new Dictionary<string, Reply> { [reply.Uid] = reply },
                    new Dictionary<string, FindingRecord> { [reply.Uid] = before },
                    Build.Now
                )
                .Records
        );
        Assert.Equal(!asked, record.Unmapped.Ours.Answer!.Holds);
        Schema.AssertValid(record);
        Assert.True(record.IsWhole());
    }

    [Fact]
    public void EveryRuleSaysWhatCounts() => Assert.All(RuleTable.All, rule =>
        {
            // One or the other, never neither: a new rule cannot forget it.
            Assert.True(rule.Counts.Facts.Count > 0 ^ rule.Counts.NothingBecause is { Length: > 0 }, rule.Id);
            // A name that no finding of the rule has would count for nothing.
            var has = Rows.Where(r => r.Rule == rule.Id)
                .SelectMany(r => new[] { r.Then, r.Now })
                .SelectMany(o => Seen.Of(Find(o, rule.Id)).Facts.Keys)
                .ToHashSet();
            Assert.All(rule.Counts.Facts, f => Assert.Contains(f.Fact, has));
            Assert.All(rule.Counts.Facts, f =>
                Assert.True(
                    f.Steps is null || f.Steps.Count is > 0 and <= 3 && f.Steps.SequenceEqual(f.Steps.Order()),
                    f.Fact
                )
            );
            Assert.All(rule.Counts.Facts, f =>
                Assert.True(f.Steps is null || f.Down || f.Steps.All(s => f.When.Contains(s.ToString())), f.When)
            );
        });

    internal static string Repo() => Path.Combine(Path.GetDirectoryName(ThisFile())!, "../..");

    private static string ThisFile([CallerFilePath] string path = "") => path;

    /// <summary>The table for people says what the program does.</summary>
    [Fact]
    public void TheTableInTheDocsIsTheSame()
    {
        var rows = File.ReadAllLines(Path.Combine(Repo(), "docs/answers-details.md"))
            .Where(l => l.StartsWith("| R-"))
            .ToDictionary(l => l.Split(' ')[1]);
        Assert.Equal(RuleTable.All.Select(r => r.Id), rows.Keys);
        Assert.All(RuleTable.All, r =>
            Assert.Contains(
                r.Counts.NothingBecause is { } because
                    ? $"| Nothing. {because} |"
                    : $"| {string.Join("; ", r.Counts.Facts.Select(f => f.When))} |",
                rows[r.Id]
            )
        );
    }

    [Theory]
    // A list that was cut at its end: what is missing there is not known.
    [InlineData("R-PRIV-01", "powers", "a, b, c…", "a, b, d", false)]
    [InlineData("R-PRIV-01", "powers", "a, b, c", "a, b…", false)]
    [InlineData("R-PRIV-01", "powers", "a, b", "a, b, c, d…", true)]
    [InlineData("R-HOUSE-01", "used_percent", "91", "?", false)]
    public void WhatNobodyKnowsIsNoChange(string rule, string fact, string then, string now, bool changed) =>
        Assert.Equal(
            changed,
            Changes
                .Between(
                    rule,
                    new Dictionary<string, string> { [fact] = then },
                    new Dictionary<string, string> { [fact] = now }
                )
                .Count > 0
        );

    /// <summary>An earlier version counted the checks only for the start among the others. What was answered then comes back at the same steps.</summary>
    [Fact]
    public void AnAnswerToTheOlderCountStillComesBack()
    {
        var before = new Dictionary<string, string>
        {
            ["without"] = "1",
            ["of"] = "30",
            ["containers"] = "web (c0)",
        };
        Assert.Empty(Changes.Between("R-BACK-02", before, Seen.Of(Find(StartOnly(1), "R-BACK-02")).Facts));
        Assert.NotEmpty(Changes.Between("R-BACK-02", before, Seen.Of(Find(StartOnly(30), "R-BACK-02")).Facts));
    }

    /// <summary>Records from before a fact was written do not have it.</summary>
    [Fact]
    public void AMissingFactIsNoChange()
    {
        var facts = new Dictionary<string, string> { ["process"] = "a" };
        Assert.Empty(Changes.Between("R-REACH-02", new Dictionary<string, string>(), facts));
        Assert.Empty(Changes.Between("R-REACH-02", facts, new Dictionary<string, string>()));
    }

    [Fact]
    public void EveryRowIsHere() =>
        Assert.Equal(
            RuleTable.All.Count - 3, // the web's own state, and two that are only there or not
            Rows.Select(r => r.Rule).Distinct().Count()
        );
}
