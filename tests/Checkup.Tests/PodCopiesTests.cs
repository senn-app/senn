using System.Text.Json;
using Checkup.Json;
using Checkup.Judge;
using Checkup.Probes;
using Checkup.Reach;
using Checkup.Records;
using Checkup.Rules;
using Checkup.Run;
using Checkup.Tests.Support;

namespace Checkup.Tests;

/// <summary>Many pods make one workload. Nothing that one of them has may be hidden by another one, whatever the order.</summary>
public class PodCopiesTests
{
    private const string Plain =
        """{"name":"web","image":"web:1","livenessProbe":{},"securityContext":{"runAsUser":7}}""";
    private const string Strong =
        """{"name":"web","image":"web:2","livenessProbe":{},"securityContext":{"runAsUser":7,"privileged":true},"ports":[{"hostPort":6379}],"volumeMounts":[{"name":"etc","mountPath":"/x"}]}""";
    private const string Folders = """[{"name":"etc","hostPath":{"path":"/etc"}}]""";
    private const string Running = """{"phase":"Running"}""";

    private static string Pod(
        string id,
        string containers,
        string set = "1",
        string status = Running,
        string labels = "{}",
        string? owners = null,
        string spec = ""
    )
    {
        owners ??= $$"""[{"kind":"ReplicaSet","name":"web-{{set}}","controller":true}]""";
        return $$$"""
            {"metadata":{"namespace":"shop","name":"web-{{{set}}}-{{{id}}}","labels":{{{labels}}},"ownerReferences":{{{owners}}}},
             "spec":{"containers":[{{{containers}}}],"volumes":{{{Folders}}}{{{spec}}}},"status":{{{status}}}}
            """;
    }

    private static async Task<Observation> See(params string[] pods)
    {
        var answer = $$"""{"items":[{{string.Join(",", pods)}}]}""";
        var seen = await KubeProbeTests.RunKube(
            KubeProbeTests.Cluster().With("kubectl.pods", FakeRunner.Result(RunOutcome.Ok, answer))
        );
        Assert.Equal((Sight.Seen, null), (seen.Sight, seen.Why));
        return seen;
    }

    private static IReadOnlyList<FindingRecord> Found(Observation seen) => Checker.Run([seen], Build.Now).Found;

    private static FindingRecord? Of(Observation seen, string rule) =>
        Found(seen).SingleOrDefault(r => r.FindingInfo.Analytic.Uid == rule);

    private static string? Fact(FindingRecord? record, string name) =>
        record?.Unmapped.Ours.Evidence[0].Facts.GetValueOrDefault(name);

    private static string Whole(Observation seen) => JsonSerializer.Serialize(seen, CheckupJson.Default.Observation);

    /// <summary>The same pods the other way round give the same answer, down to the last sign.</summary>
    private static async Task<Observation> SeeBothWays(params string[] pods)
    {
        var seen = await See(pods);
        Assert.Equal(Whole(seen), Whole(await See([.. pods.Reverse()])));
        return seen;
    }

    // ---- copies ----

    [Theory]
    [InlineData("1")]
    [InlineData("2")] // the change from an old version to a new one
    public async Task WhatOneCopyMayDoIsSaidOfAll(string set)
    {
        var seen = await SeeBothWays(Pod("a", Plain), Pod("b", Strong, set));
        var strong = Of(seen, "R-PRIV-01");
        Assert.NotNull(strong);
        Assert.Equal(
            ("runs as privileged, can write to /etc", "web:2"),
            (Fact(strong, "powers"), Fact(strong, "image")) // the image that the finding is about
        );
        Assert.Equal("6379 (tcp)", Fact(Of(seen, "R-REACH-04"), "host_ports"));
    }

    [Fact]
    public async Task APlainCopyDoesNotMakeAFindingGone()
    {
        using var server = new SeenServer();
        var before = await server.Visit([await See(Pod("b", Strong))]);
        var id = before.Records.Single(r => r.FindingInfo.Analytic.Uid == "R-PRIV-01").FindingInfo.Uid;
        var after = await server.Visit([await See(Pod("a", Plain), Pod("b", Strong))]);
        Assert.NotEqual(FindingRecord.Gone, after.Records.Single(r => r.FindingInfo.Uid == id).StatusId);
    }

    [Fact]
    public async Task EachUserOfTheCopiesIsJudged()
    {
        static string As(string image, string security) =>
            $$$"""{"name":"web","image":"{{{image}}}","livenessProbe":{},"securityContext":{{{security}}}}""";
        var seen = await SeeBothWays(
            Pod("a", As("web:good", """{"runAsNonRoot":true}""")),
            Pod("b", As("web:root", """{"runAsUser":0}""")),
            Pod("c", As("web:none", "{}"))
        );
        // Two different things are true here, and neither may take the other one's place.
        Assert.Equal("web:root", Fact(Of(seen, "R-PRIV-02"), "image"));
        Assert.Equal("web:none", Fact(Of(seen, "R-PRIV-03"), "image"));
        var good = await SeeBothWays(
            Pod("a", As("web:good", """{"runAsNonRoot":true}""")),
            Pod("b", As("web:good", """{"runAsUser":7}"""))
        );
        Assert.Null(Of(good, "R-PRIV-02"));
        Assert.Null(Of(good, "R-PRIV-03"));
    }

    [Fact]
    public async Task ACheckCountsWhenAllCopiesHaveOne()
    {
        static string With(string check) => $$$"""{"name":"web","image":"web:1"{{{check}}}}""";
        Assert.NotNull(Of(await SeeBothWays(Pod("a", With(",\"livenessProbe\":{}")), Pod("b", With(""))), "R-BACK-02"));
        // Each has one while it runs, only not the same.
        Assert.Null(
            Of(
                await SeeBothWays(Pod("a", With(",\"livenessProbe\":{}")), Pod("b", With(",\"readinessProbe\":{}"))),
                "R-BACK-02"
            )
        );
    }

    [Fact]
    public async Task TheTroubleOfTheCopiesHasNoOrder()
    {
        static string Waits(string reason) =>
            $$$$"""{"phase":"Running","containerStatuses":[{"name":"web","restartCount":1,"imageID":"web@sha256:{{{{reason.Length}}}}","state":{"waiting":{"reason":"{{{{reason}}}}"}}}]}""";
        var seen = await SeeBothWays(
            Pod("a", Plain, status: Waits("ContainerCreating")),
            Pod("b", Plain, status: Waits("ImagePullBackOff")),
            Pod("c", Plain, status: Waits("CrashLoopBackOff"))
        );
        Assert.Equal("CrashLoopBackOff", Fact(Of(seen, "R-QUIET-02"), "waiting"));
    }

    [Fact]
    public async Task AServiceFindsTheCopyThatItSelects()
    {
        var seen = await SeeBothWays(
            Pod("a", Plain, labels: """{"app":"old"}"""),
            Pod("b", Plain, "2", labels: """{"app":"web"}""")
        );
        Assert.Contains(ReachBuilder.Build([seen]).Edges, e =>
            e is { From: "listener:tcp/0.0.0.0/30080", To: "workload:shop/Deployment/web" }
        );
    }

    [Fact]
    public async Task ThePodBelongsToWhoControlsIt()
    {
        const string owners =
            """[{"kind":"Helper","name":"other"},{"kind":"ReplicaSet","name":"web-1","controller":true}]""";
        var seen = await See(Pod("a", Plain, owners: owners));
        Assert.Equal("Deployment", Assert.Single(((KubeState)seen.Data!).Workloads).Kind);
        // Where none says so, it is the first one.
        seen = await See(Pod("a", Plain, owners: owners.Replace("true", "false")));
        Assert.Equal("Helper", Assert.Single(((KubeState)seen.Data!).Workloads).Kind);
    }

    /// <summary>What makes such pods always says that it controls them. Whoever only claims it would get under an answer given for others.</summary>
    [Theory]
    [InlineData("ReplicaSet", "")]
    [InlineData("ReplicaSet", ",\"controller\":false")]
    [InlineData("StatefulSet", "")]
    [InlineData("DaemonSet", "")]
    [InlineData("Job", "")]
    [InlineData("ReplicationController", "")]
    public async Task APodThatOnlyClaimsAnOwnerStandsForItself(string kind, string says)
    {
        string Owned(string more) => "[{\"kind\":\"" + kind + "\",\"name\":\"web-1\"" + more + "}]";
        var real = Pod("a", Strong, owners: Owned(",\"controller\":true"));
        using var server = new SeenServer();
        var first = await server.Visit([await See(real)]);
        await server.Answer(first.Records.Single(r => r.FindingInfo.Analytic.Uid == "R-PRIV-01"), "intended");
        var second = await server.Visit([await See(real, Pod("z", Strong, owners: Owned(says)))]);
        var strong = second.Records.Where(r => r.FindingInfo.Analytic.Uid == "R-PRIV-01").ToList();
        Assert.Equal(2, strong.Count);
        Assert.Equal(
            "shop/Pod/web-1-z/web",
            Assert.Single(strong, r => r.StatusId != FindingRecord.Answered).Resources[0].Uid
        );
    }

    /// <summary>
    /// No real pod names a Deployment or a CronJob: a ReplicaSet or a Job stands between them. And a pod that names another
    /// one is not that one. So whatever such a pod says, it does not get under the answer for the real one.
    /// </summary>
    [Theory]
    [InlineData("Deployment", "web", """{"kind":"ReplicaSet","name":"web-1","controller":true}""")]
    [InlineData("CronJob", "web", """{"kind":"Job","name":"web-28911111","controller":true}""")]
    [InlineData("Pod", "web-1-a", "")]
    public async Task APodOfAnOwnerThatHasNoPodsStandsForItself(string kind, string name, string realOwner)
    {
        var real = Pod("a", Strong, owners: $"[{realOwner}]");
        foreach (var says in new[] { "", ",\"controller\":true" })
        {
            using var server = new SeenServer();
            var first = await server.Visit([await See(real)]);
            var its = first.Records.Single(r => r.FindingInfo.Analytic.Uid == "R-PRIV-01");
            Assert.Equal($"shop/{kind}/{name}/web", its.Resources[0].Uid);
            await server.Answer(its, "intended");
            var owner = "[{\"kind\":\"" + kind + "\",\"name\":\"" + name + "\"" + says + "}]";
            var second = await server.Visit([await See(real, Pod("z", Strong, owners: owner))]);
            var strong = second.Records.Where(r => r.FindingInfo.Analytic.Uid == "R-PRIV-01").ToList();
            Assert.Equal(2, strong.Count);
            Assert.Equal(
                "shop/Pod/web-1-z/web",
                Assert.Single(strong, r => r.StatusId != FindingRecord.Answered).Resources[0].Uid
            );
        }
    }

    // ---- steps before the start, and what somebody attached by hand ----

    private const string Step =
        """{"name":"step","image":"step:1","securityContext":{"privileged":true,"runAsUser":0},"ports":[{"hostPort":6379}]}""";

    private static string With(string list, string phase, string statuses, string state) =>
        Pod(
            "a",
            Plain,
            spec: $$""","{{list}}":[{{Step}}]""",
            status: $$$"""{"phase":"{{{phase}}}","{{{statuses}}}":[{"name":"step","restartCount":3,"state":{{{state}}}}]}"""
        );

    [Theory]
    [InlineData("""{"running":{}}""", true)] // it sleeps, and the app never starts
    [InlineData("""{"waiting":{"reason":"CrashLoopBackOff"}}""", true)]
    [InlineData("""{"terminated":{"exitCode":1}}""", true)] // between two tries
    [InlineData("""{"terminated":{"exitCode":0}}""", false)]
    [InlineData("""{"waiting":{"reason":"PodInitializing"}}""", false)]
    [InlineData("{}", false)]
    public async Task AStepCountsWhileItGoesOn(string state, bool counts)
    {
        var seen = await See(With("initContainers", "Pending", "initContainerStatuses", state));
        string[] rules =
        [
            .. Found(seen).Select(r => r.FindingInfo.Analytic.Uid).Where(r => r != "R-QUIET-01").Order(), // that is Flux
        ];
        // Nobody writes a health check for a step, so it is never missing one.
        Assert.Equal(counts ? ["R-PRIV-01", "R-PRIV-02", "R-REACH-04"] : [], rules);
    }

    [Theory]
    [InlineData("""{"running":{}}""", "Running", true)]
    [InlineData("""{"terminated":{"exitCode":130}}""", "Running", false)] // nobody starts it again
    [InlineData("""{"running":{}}""", "Failed", false)]
    public async Task OneAttachedByHandCountsWhileItRuns(string state, string phase, bool counts)
    {
        var seen = await See(With("ephemeralContainers", phase, "ephemeralContainerStatuses", state));
        Assert.Equal(counts, Of(seen, "R-PRIV-01") is not null);
        Assert.Equal(counts, Of(seen, "R-PRIV-02") is not null);
        Assert.Null(Of(seen, "R-BACK-02"));
    }

    // ---- folders of the server ----

    [Theory]
    [InlineData("/etc/", "/etc")]
    [InlineData("//etc", "/etc")]
    [InlineData("/./etc/.", "/etc")]
    [InlineData("/run/", "/run")]
    [InlineData("/var//run/", "/var/run")]
    [InlineData("//", "/")]
    public async Task AFolderIsTheSameInEverySpelling(string written, string folder)
    {
        var pod = Pod("a", Strong.Replace("\"privileged\":true", "\"privileged\":false"));
        var seen = await See(pod.Replace("\"path\":\"/etc\"", $"\"path\":\"{written}\""));
        Assert.Equal(
            folder,
            Assert.Single(Assert.Single(Assert.Single(((KubeState)seen.Data!).Workloads).Containers).HostMounts).Source
        );
        Assert.Equal("can write to " + folder, Fact(Of(seen, "R-PRIV-01"), "powers"));
    }

    [Fact]
    public async Task TheDockerSocketIsFoundInEverySpelling()
    {
        var pod = Pod("a", Strong.Replace("\"privileged\":true", "\"privileged\":false"));
        var seen = await See(pod.Replace("\"path\":\"/etc\"", "\"path\":\"/run/./docker.sock/\""));
        Assert.Equal("can use the Docker socket", Fact(Of(seen, "R-PRIV-01"), "powers"));
    }

    // ---- the name of the server ----

    private static string Static(string pod, string node) => $$$"""
        {"metadata":{"namespace":"kube-system","name":"{{{pod}}}","ownerReferences":[{"kind":"Node","name":"{{{node}}}","controller":true}]},
         "spec":{"nodeName":"{{{node}}}","containers":[{{{Strong}}}],"volumes":{{{Folders}}}},"status":{{{Running}}}}
        """;

    [Fact]
    public async Task TheNameOfTheServerIsNotInAPodsName()
    {
        var seen = await See(Static("proxy-made-up-host", "made-up-host"), Static("proxy-other-host", "other-host"));
        // The same pod on two servers of the cluster is one thing with two copies.
        var workload = Assert.Single(((KubeState)seen.Data!).Workloads);
        Assert.Equal(("Pod", "proxy"), (workload.Kind, workload.Name));
        var records = Found(seen);
        Assert.NotEmpty(records);
        var question = Assert.Single(
            JudgePrompt.Build(
                JsonSerializer.SerializeToUtf8Bytes(records, CheckupJson.Default.IReadOnlyListFindingRecord),
                new("not_present", "seen", "seen", 0, 0, 0, 0, 0)
            )
        );
        Assert.DoesNotContain("made-up-host", question.Text);
        Assert.DoesNotContain("made-up-host", Whole(seen));
    }

    [Theory]
    [InlineData("proxy", "made-up-host", "proxy")] // the name is not in it
    [InlineData("-made-up-host", "made-up-host", "-made-up-host")] // nothing would be left
    [InlineData("proxy-xmade-up-host", "made-up-host", "proxy-xmade-up-host")]
    public async Task ANameThatDoesNotEndWithTheServersStays(string pod, string node, string name) =>
        Assert.Equal(name, Assert.Single(((KubeState)(await See(Static(pod, node))).Data!).Workloads).Name);
}
