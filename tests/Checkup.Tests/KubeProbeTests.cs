using System.Text.Json;
using Checkup.Json;
using Checkup.Probes;
using Checkup.Run;
using Checkup.Tests.Support;

namespace Checkup.Tests;

public class KubeProbeTests
{
    private const string NoSuchType = "error: the server doesn't have a resource type \"helmreleases\"";
    private const string Forbidden =
        "Error from server (Forbidden): the list is forbidden: User \"viewer\" cannot list resource";

    internal static FakeRunner Cluster() =>
        Fake.With("kubectl.pods", "kube/pods.json")
            .With("kubectl.services", "kube/services.json")
            .With("kubectl.ingresses", "kube/ingresses.json")
            .With("kubectl.networkpolicies", "kube/networkpolicies.json")
            .With("kubectl.cronjobs", "kube/cronjobs.json")
            .With("kubectl.pvcs", "kube/pvcs.json")
            .With("kubectl.kustomizations", "kube/kustomizations.json")
            .With("kubectl.helmreleases", FakeRunner.Result(RunOutcome.Ok, exit: 1, stderr: NoSuchType));

    internal static Task<Observation> RunKube(IRunner runner, string? config = "/some/config") =>
        new Kube().RunAsync(
            new ProbeEnv(runner, new FixedClock(), "/nonexistent", "/nonexistent.sock", config),
            TestContext.Current.CancellationToken
        );

    [Fact]
    public async Task DropsSecrets()
    {
        var obs = await RunKube(Cluster());
        var k = Assert.IsType<KubeState>(obs.Data);
        Canary.AssertNone(JsonSerializer.Serialize(k), JsonSerializer.Serialize(obs, CheckupJson.Default.Observation));
        var web = k.Workloads.Single(w => w.Name == "web").Containers[0];
        Assert.Equal(["API_KEY", "PLAIN"], web.EnvNames);
        Assert.Equal(["shop-db"], web.SecretRefs);
    }

    [Fact]
    public async Task Facts()
    {
        var obs = await RunKube(Cluster());
        Assert.Equal((Sight.Seen, null), (obs.Sight, obs.Why));
        var k = Assert.IsType<KubeState>(obs.Data);
        Assert.Equal(
            ["shop/CronJob/db-backup", "shop/Deployment/web", "shop/StatefulSet/db"],
            k.Workloads.Select(w => $"{w.Namespace}/{w.Kind}/{w.Name}")
        );

        var web = k.Workloads.Single(w => w.Name == "web");
        var c = Assert.Single(web.Containers); // two copies of the same pod are one workload
        Assert.Null(c.RunAsUser);
        Assert.Null(c.RunAsNonRoot);
        Assert.Equal([new HostPort("", 8080, "tcp")], c.HostPorts);
        Assert.Equal(("CrashLoopBackOff", 12), (c.Waiting, c.Restarts)); // the worst of the copies
        Assert.True(c.HasLiveness);
        Assert.False(c.HasReadiness);
        Assert.StartsWith("sha256:3123", c.ImageDigest);
        Assert.Equal([new Mount("hostPath", "/var/run/docker.sock", "/sock", true)], c.HostMounts);
        Assert.Equal(["web-data"], web.Pvcs); // a claim that does not exist holds no data
        Assert.Equal(["app"], web.Labels.Keys); // only what a service selects by

        var db = k.Workloads.Single(w => w.Name == "db");
        Assert.True(db.HostNetwork);
        Assert.Equal(["db", "side"], db.Containers.Select(x => x.Name)); // a sidecar counts, a one-time step does not
        Assert.Equal(
            (0L, true, true),
            (db.Containers[0].RunAsUser, db.Containers[0].RunAsNonRoot, db.Containers[0].Privileged)
        );
        Assert.Equal(999L, db.Containers[1].RunAsUser); // from the pod
        Assert.Equal(["db-login"], db.Containers[0].SecretRefs);

        var s = Assert.Single(k.Services);
        Assert.Equal(
            ("NodePort", "10.43.0.9", 80, 30080, "web"),
            (s.Type, s.ClusterIp, s.Ports[0], s.NodePorts[0].Port, s.Selector["app"])
        );
        var i = Assert.Single(k.Ingresses);
        Assert.Equal(("shop.example.org", "web", true), (i.Hosts[0], i.Backends[0], i.Tls));
        Assert.Equal(
            new KCronJob(
                "shop",
                "db-backup",
                "17 22 * * 6",
                new DateTimeOffset(2030, 3, 2, 22, 18, 41, TimeSpan.Zero),
                false
            ),
            Assert.Single(k.CronJobs)
        );
        Assert.Equal(2, k.Policies["shop"]);
        Assert.False(k.Flux[0].Ready);
        Assert.Equal(("kustomization", "shop"), (k.Flux[0].Kind, k.Flux[0].Name));
        Assert.True(k.Flux[1] is { Ready: true, Suspended: true });
        Assert.Empty(k.Denied); // a type the cluster does not know is not a refusal
    }

    [Fact]
    public async Task FinishedPodsDoNotSpeakForTheRunningOne()
    {
        // A pod that was thrown out stays in the list, with the setup and the restarts it had.
        static string Pod(string id, string phase, string extra, int restarts) => $$$"""
            {"metadata":{"namespace":"shop","name":"web-{{{id}}}-x","ownerReferences":[{"kind":"ReplicaSet","name":"web-{{{id}}}","controller":true}]},
             "spec":{"containers":[{"name":"web","image":"web:{{{id}}}"{{{extra}}}}]},
             "status":{"phase":"{{{phase}}}","containerStatuses":[{"name":"web","restartCount":{{{restarts}}}}]}}
            """;
        var pods =
            $$"""{"items":[{{Pod("1", "Failed", "", 40)}},{{Pod("2", "Running", ",\"livenessProbe\":{}", 1)}}]}""";
        var obs = await RunKube(Cluster().With("kubectl.pods", FakeRunner.Result(RunOutcome.Ok, pods)));
        var c = Assert.Single(Assert.Single(((KubeState)obs.Data!).Workloads).Containers);
        Assert.Equal(("web:2", true, 1), (c.Image, c.HasLiveness, c.Restarts));
    }

    [Fact]
    public async Task ACheckAtTheStartIsKeptApart()
    {
        const string pods = """
            {"items":[{"metadata":{"namespace":"shop","name":"web"},"spec":{
                "containers":[{"name":"web","image":"web:1","livenessProbe":{},"startupProbe":{"httpGet":{"path":"/x"}}},{"name":"plain","image":"web:1"}],
                "initContainers":[{"name":"join","image":"web:1","restartPolicy":"Always","startupProbe":{"exec":{"command":["x"]}}}]},
             "status":{"phase":"Running"}}]}
            """;
        var obs = await RunKube(Cluster().With("kubectl.pods", FakeRunner.Result(RunOutcome.Ok, pods)));
        Assert.Equal(
            [("web", true, true), ("plain", false, false), ("join", false, true)],
            Assert
                .Single(((KubeState)obs.Data!).Workloads)
                .Containers.Select(c => (c.Name, c.HasLiveness || c.HasReadiness, c.HasStartCheck))
        );
    }

    [Fact]
    public async Task PartlyDenied()
    {
        var obs = await RunKube(
            Cluster().With("kubectl.helmreleases", FakeRunner.Result(RunOutcome.Ok, exit: 1, stderr: Forbidden))
        );
        Assert.Equal(Sight.Seen, obs.Sight);
        Assert.Equal(["helmreleases"], Assert.IsType<KubeState>(obs.Data).Denied);
        var gap = Assert.Single(obs.Gaps);
        Assert.Equal("helmreleases", gap.What);
        Assert.Equal(["R-QUIET-01"], gap.Rules);
        Assert.Equal(["flux/*/helmrelease/*"], gap.Subjects!); // the kustomizations were looked at
        Assert.NotNull(gap.Unlock);
    }

    [Fact]
    public async Task ClaimsStayWhenTheirListIsDenied()
    {
        var obs = await RunKube(
            Cluster().With("kubectl.pvcs", FakeRunner.Result(RunOutcome.Ok, exit: 1, stderr: Forbidden))
        );
        Assert.Equal(["no-such-claim", "web-data"], ((KubeState)obs.Data!).Workloads.Single(w => w.Name == "web").Pvcs);
    }

    [Fact]
    public async Task AllDenied()
    {
        var obs = await RunKube(
            Cluster().With("kubectl.pods", FakeRunner.Result(RunOutcome.Ok, exit: 1, stderr: Forbidden))
        );
        Assert.Equal(Sight.NotAllowed, obs.Sight);
        Assert.Null(obs.Data);
    }

    [Fact]
    public async Task CutOffList()
    {
        var obs = await RunKube(
            Cluster().With("kubectl.pods", FakeRunner.Result(RunOutcome.Ok, "{\"items\":[", truncated: true))
        );
        Assert.Equal(Sight.Failed, obs.Sight);
        Assert.Contains("longer than we read", obs.Why);
    }

    [Fact]
    public async Task Garbage()
    {
        var obs = await RunKube(
            Cluster().With("kubectl.pods", FakeRunner.Result(RunOutcome.Ok, "not json " + Canary.Values[0]))
        );
        Assert.Equal(Sight.Failed, obs.Sight);
        Canary.AssertNone(obs.Why!);
    }

    [Fact]
    public async Task NotPresent() =>
        Assert.Equal(Sight.NotPresent, (await RunKube(new FakeRunner([]), config: null)).Sight);

    [Fact]
    public async Task ToolMissing() => Assert.Equal(Sight.ToolMissing, (await RunKube(new FakeRunner([]))).Sight);

    [Fact]
    public async Task NoKubeconfigGiven()
    {
        // kubectl is there, so there may well be a cluster. We say that we were not let in.
        var obs = await RunKube(
            new FakeRunner([]).With("kubectl.pods", FakeRunner.Result(RunOutcome.NotAllowed)),
            config: null
        );
        Assert.Equal(Sight.NotAllowed, obs.Sight);
        Assert.Contains("--kubeconfig", obs.Unlock);
    }
}
