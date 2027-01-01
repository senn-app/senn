using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Checkup.Json;
using Checkup.Probes;
using Checkup.Tests.Support;

namespace Checkup.Tests;

public class DockerProbeTests
{
    private static Task<Observation> Run(string socket) =>
        new Docker().RunAsync(
            new ProbeEnv(new FakeRunner([]), new FixedClock(), "/nonexistent", socket, null),
            TestContext.Current.CancellationToken
        );

    internal static async Task<(Observation Seen, UnixSocketServer Server)> RunDocker(
        Dictionary<string, string>? answers = null
    )
    {
        await using var server = await UnixSocketServer.Start(answers ?? UnixSocketServer.DockerFixtures());
        return (await Run(server.SocketPath), server);
    }

    [Fact]
    public async Task DropsSecrets()
    {
        var (obs, _) = await RunDocker();
        var d = Assert.IsType<DockerState>(obs.Data);
        var app = d.Containers.Single(c => c.Name == "shop-app");
        Assert.Equal(["DB_PASSWORD", "PORT", "PLAIN"], app.EnvNames);
        Assert.Equal("shop", app.ComposeProject);
        // Not only what we write: the objects themselves hold no secret.
        Canary.AssertNone(JsonSerializer.Serialize(d), JsonSerializer.Serialize(obs, CheckupJson.Default.Observation));
    }

    [Fact]
    public async Task Facts()
    {
        var (obs, _) = await RunDocker();
        Assert.Equal((Sight.Seen, null), (obs.Sight, obs.Why));
        var d = Assert.IsType<DockerState>(obs.Data);
        var (app, db, watcher) = (
            d.Containers.Single(c => c.Name == "shop-app"),
            d.Containers.Single(c => c.Name == "db"),
            d.Containers.Single(c => c.Name == "watcher")
        );
        Assert.Equal("", db.User);
        Assert.Equal(
            [new PortBinding("0.0.0.0", 5432, 5432, "tcp"), new PortBinding("::", 5432, 5432, "tcp")],
            db.Published
        );
        Assert.Equal(["NET_ADMIN"], db.CapAdd);
        Assert.False(db.HasHealthcheck);
        Assert.True(watcher.Privileged);
        Assert.Equal(("root", "exited", "host"), (watcher.User, watcher.State, watcher.NetworkMode));
        Assert.Equal([new Mount("bind", "/var/run/docker.sock", "/var/run/docker.sock", false)], watcher.Mounts);
        Assert.False(watcher.HasHealthcheck); // ["NONE"] switches it off
        Assert.Equal([new PortBinding("127.0.0.1", 3000, 8080, "tcp")], app.Published);
        Assert.Equal(
            ["shop_default: 172.18.0.3 fd00:18::3", "shop_back: "],
            app.Networks.Select(n => $"{n.Name}: {string.Join(' ', n.Addresses)}")
        );
        Assert.Equal(["host: "], watcher.Networks.Select(n => $"{n.Name}: {string.Join(' ', n.Addresses)}"));
        Assert.Empty(db.Networks); // an answer without them is still an answer
        Assert.True(app.HasHealthcheck);
        Assert.Equal((2, "registry.example.org/shop:1.4"), (app.RestartCount, app.Image));
        Assert.Equal((-1, 381_000_000), (app.ImageSize, db.ImageSize)); // Docker says nothing about the first
        Assert.Equal(28_219_000_000, d.ReclaimableBytes);
        Assert.Equal((31_500_000_000, 2_300_000_000, 2), (d.ImagesBytes, d.BuildCacheBytes, d.DanglingVolumes));
    }

    [Fact]
    public async Task NewerDockerSaysItself()
    {
        // From API 1.52 on Docker adds up what is unused. Its sum is better than ours, which counts shared layers twice.
        var answers = UnixSocketServer.DockerFixtures();
        answers["/system/df"] = answers["/system/df"]
            .Replace(
                "{\"LayersSize\"",
                """
                {"ImageUsage":{"ActiveCount":2,"Reclaimable":5000000000,"TotalSize":10200000000,"Items":[{"Labels":{"x":"y"}}]},
                 "BuildCacheUsage":{"Reclaimable":1000000000,"TotalSize":2300000000},"LayersSize"
                """.TrimEnd()
            );
        var (obs, _) = await RunDocker(answers);
        Assert.Equal(
            (5_000_000_000, 1_000_000_000),
            (((DockerState)obs.Data!).ReclaimableBytes, ((DockerState)obs.Data).BuildCacheBytes)
        );
    }

    private const string SixInUse = """
        {"Containers":1,"Id":"sha256:a1","SharedSize":0,"Size":200000000},{"Containers":1,"Id":"sha256:a2","SharedSize":0,"Size":800000000},
        {"Containers":1,"Id":"sha256:a3","SharedSize":0,"Size":500000000},{"Containers":2,"Id":"sha256:a4","SharedSize":0,"Size":500000000},
        {"Containers":1,"Id":"sha256:a5","SharedSize":0,"Size":500000000},{"Containers":1,"Id":"sha256:a6","SharedSize":0,"Size":500000000}
        """;

    private const string AllFree =
        ""","ImageUsage":{"ActiveCount":6,"TotalCount":6,"Reclaimable":3000000000,"TotalSize":3000000000}""";

    private static string Df(string images, string more, long layers = 3_000_000_000) =>
        $$"""{"LayersSize":{{layers}},"Images":[{{images}}]{{more}}}""";

    /// <summary>What Docker calls free, held against the images that no container uses. docker.io 29.1.3 calls all of it free.</summary>
    public static TheoryData<string, string, long> Sizes =>
        new()
        {
            { "all in use", Df(SixInUse, AllFree), 0 },
            {
                "one is not",
                Df(
                    SixInUse + """,{"Containers":0,"Id":"sha256:a7","SharedSize":0,"Size":3000000000}""",
                    AllFree.Replace("3000000000", "6000000000"),
                    6_000_000_000
                ),
                3_000_000_000
            },
            {
                "a sum of 0 is left out",
                Df(SixInUse, ""","ImageUsage":{"ActiveCount":6,"TotalCount":6,"TotalSize":3000000000}"""),
                0
            },
            { "nothing at all is left out", """{"ImageUsage":{}}""", 0 },
            { "an older one", Df(SixInUse, ""), 0 },
            {
                "an older one, with layers that two images share",
                Df(
                    """
                    {"Containers":1,"Id":"sha256:b1","SharedSize":2500000000,"Size":2600000000},
                    {"Containers":1,"Id":"sha256:b2","SharedSize":2500000000,"Size":2700000000}
                    """,
                    "",
                    2_800_000_000
                ),
                0
            },
            {
                "one was not counted",
                Df(SixInUse.Replace("\"Containers\":2", "\"Containers\":-1"), AllFree),
                3_000_000_000
            },
            { "one without a count", Df(SixInUse.Replace("\"Containers\":2,", ""), AllFree), 3_000_000_000 },
            { "one without a size", Df(SixInUse.Replace(",\"Size\":800000000", ""), AllFree), 3_000_000_000 },
            { "no list", """{"ImageUsage":{"Reclaimable":3000000000,"TotalSize":3000000000}}""", 3_000_000_000 },
            {
                "less than the images take",
                Df(
                    SixInUse.Replace("\"Containers\":1", "\"Containers\":0"),
                    AllFree.Replace("3000000000", "2100000000")
                ),
                2_100_000_000
            },
        };

    [Theory, MemberData(nameof(Sizes))]
    public async Task NoMoreIsFreeThanNoContainerUses(string which, string answer, long free)
    {
        var answers = UnixSocketServer.DockerFixtures();
        answers["/system/df"] = answer;
        var (obs, _) = await RunDocker(answers);
        Assert.True(free == Assert.IsType<DockerState>(obs.Data).ReclaimableBytes, which);
        Assert.DoesNotContain(obs.Gaps, g => g.Rules.Contains("R-HOUSE-02"));
        using var server = new SeenServer();
        var visit = await server.Visit([obs]);
        Assert.Equal(free > 0, visit.Records.Any(r => r.FindingInfo.Analytic.Uid == "R-HOUSE-02"));
    }

    [Fact]
    public async Task OnlyGets()
    {
        var (_, server) = await RunDocker();
        Assert.Equal(["GET"], server.Methods.Distinct());
        Assert.Equal(7, server.Methods.Count); // the list, three containers, one image, sizes and volumes
    }

    [Fact]
    public async Task ContainerGoneMeanwhileIsLeftOut()
    {
        var answers = UnixSocketServer.DockerFixtures();
        answers.Remove("/containers/ccc333/json");
        var (obs, _) = await RunDocker(answers);
        Assert.Equal(["db", "shop-app"], Assert.IsType<DockerState>(obs.Data).Containers.Select(c => c.Name).Order());
    }

    [Fact]
    public async Task SizesMissingIsSaid()
    {
        var answers = UnixSocketServer.DockerFixtures();
        answers.Remove("/system/df");
        answers.Remove("/volumes");
        var (obs, _) = await RunDocker(answers);
        Assert.Equal(Sight.Seen, obs.Sight);
        Assert.Equal(["R-HOUSE-02", "R-HOUSE-03"], obs.Gaps.SelectMany(g => g.Rules));
        Assert.Equal((-1, -1), (((DockerState)obs.Data!).ReclaimableBytes, ((DockerState)obs.Data).DanglingVolumes));
    }

    /// <summary>A proxy in front of Docker may speak HTTP/1.0: it closes after each answer, a moment later, and does not say so before.</summary>
    [Fact]
    public async Task ClosedAfterEachAnswer()
    {
        var folder = Directory.CreateTempSubdirectory("checkup-sock-");
        try
        {
            var path = Path.Combine(folder.FullName, "d.sock");
            using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            listener.Bind(new UnixDomainSocketEndPoint(path));
            listener.Listen();
            var serving = Serve(listener);
            var obs = await Run(path);
            listener.Close();
            await serving;
            Assert.Equal((Sight.Seen, null), (obs.Sight, obs.Why));
            Assert.Equal(3, Assert.IsType<DockerState>(obs.Data).Containers.Count);
        }
        finally
        {
            folder.Delete(recursive: true);
        }

        static async Task Serve(Socket listener)
        {
            var answers = UnixSocketServer.DockerFixtures();
            var buffer = new byte[8192];
            try
            {
                while (true)
                {
                    using var asked = await listener.AcceptAsync();
                    var path = Encoding.ASCII.GetString(buffer, 0, await asked.ReceiveAsync(buffer)).Split(' ', '?')[1];
                    var body = Encoding.UTF8.GetBytes(answers.GetValueOrDefault(Uri.UnescapeDataString(path), ""));
                    await asked.SendAsync(
                        Encoding.ASCII.GetBytes(
                            $"HTTP/1.0 {(body.Length > 0 ? 200 : 404)} x\r\nContent-Length: {body.Length}\r\n\r\n"
                        )
                    );
                    await asked.SendAsync(body);
                    asked.Poll(TimeSpan.FromMilliseconds(500), SelectMode.SelectRead); // until the other side closes, or asks the next thing here: that stays unread
                }
            }
            catch (SocketException)
            {
                // The listener was closed: the visit is over.
            }
            catch (ObjectDisposedException) { }
        }
    }

    [Fact]
    public async Task Garbage()
    {
        var (obs, _) = await RunDocker(new() { ["/containers/json"] = "<html>" + Canary.Values[0] });
        Assert.Equal(Sight.Failed, obs.Sight);
        Canary.AssertNone(obs.Why!);
    }

    [Fact]
    public async Task NoSocket() => Assert.Equal(Sight.NotPresent, (await Run("/nonexistent/docker.sock")).Sight);

    [Fact]
    public async Task Denied()
    {
        TempTree.NotAsRoot();
        await using var server = await UnixSocketServer.Start(UnixSocketServer.DockerFixtures(), UnixFileMode.None);
        var obs = await Run(server.SocketPath);
        Assert.Equal(Sight.NotAllowed, obs.Sight);
        Assert.Contains("run the check-up as root, and then always as root", obs.Unlock);
    }
}
