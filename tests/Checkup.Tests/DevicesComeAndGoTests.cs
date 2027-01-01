using Checkup.Probes;
using Checkup.Records;
using Checkup.Run;
using Checkup.Tests.Support;
using static Checkup.Tests.ComesAndGoesTests;
using static Checkup.Tests.SamePortTests;

namespace Checkup.Tests;

/// <summary>
/// A yes for a port that we took for one of a device of the kernel. It is over when that device is, and for no other
/// reason: not for a new device, not for another port beside it, and not because we could not look.
/// </summary>
public class DevicesComeAndGoTests
{
    private static readonly Device Wg = new("wg0", "wireguard"),
        Wg1 = new("wg1", "wireguard"),
        Vx = new("vx0", "vxlan"),
        Flannel = new("flannel.1", "vxlan");

    public static TheoryData<bool, string, string, int> Ports
    {
        get
        {
            var all = new TheoryData<bool, string, string, int>();
            foreach (var root in new[] { true, false })
            {
                all.Add(root, "flannel.1", "vxlan", 8472);
                all.Add(root, "vxlan.calico", "vxlan", 4789);
                all.Add(root, "vx0", "vxlan", 4789);
                all.Add(root, "wg0", "wireguard", 51820);
                all.Add(root, "wg0", "wireguard", 5353);
                all.Add(root, "wg0", "wireguard", 45999);
            }

            return all;
        }
    }

    private static string Flat(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static async Task<SeenServer> WithAYes(bool root, Device[] devices, int port)
    {
        var server = new SeenServer();
        var visit = await server.Visit(Seen(root, devices, Udp("", port)));
        await server.Answer(Assert.Single(visit.Records), "intended", "my own");
        return server;
    }

    private static void Holds(Visit visit, int port, bool holds = true) =>
        Assert.True(
            holds == (Assert.Single(Open(visit, $"{port}")).StatusId == FindingRecord.Answered),
            $"{port} {(holds ? "asks" : "holds")}: {visit.Note}"
        );

    /// <summary>A program has the port now, and the device is gone too. The program is the reason, and the only one.</summary>
    [Theory]
    [InlineData(51820)]
    [InlineData(5353)]
    public async Task AProgramOnThePortIsTheReasonAndNotTheDevice(int port)
    {
        using var server = await WithAYes(true, [Wg], port);
        var visit = await server.Visit(Seen(true, [], Udp("nc", port)));
        Holds(visit, port, holds: false);
        var yours = Flat(Part(visit, Yours));
        Assert.Contains("Now: nc.", yours);
        Assert.DoesNotContain("the device wg0", yours);
        Assert.DoesNotContain("up any more", yours);
        // The same for who does not see the program and knows it from the visit before.
        yours = Flat(Part(await server.Visit(Seen(false, [], Udp("", port))), Yours));
        Assert.Contains("we saw nc there", yours);
        Assert.DoesNotContain("the device wg0", yours);
        Assert.DoesNotContain("up any more", yours);
    }

    [Theory, MemberData(nameof(Ports))]
    public async Task ItIsAskedAgainWhenItsDeviceIsGone(bool root, string name, string kind, int port)
    {
        Device[] its = [new(name, kind)];
        using var server = await WithAYes(root, its, port);
        Holds(await server.Visit(Seen(root, its, Udp("", port))), port);
        for (var i = 0; i < 2; i++)
        {
            var visit = await server.Visit(Seen(root, [], Udp("", port)));
            Holds(visit, port, holds: false);
            var yours = Flat(Part(visit, Yours));
            Assert.Contains("because \"my own\"", yours);
            Assert.Contains(
                $"Then: the device {name} was up, and it may have had this port. Now: it is not up any more.",
                yours
            );
        }

        // What we could not look at stays as it was, and we say so.
        var unread = await server.Visit(Seen(root, null, Udp("", port)));
        Holds(unread, port, holds: false);
        Assert.Contains("Now: it was not up any more when we last could look.", Flat(Part(unread, Yours)));
        // It is back, and so is the reason of his yes.
        Holds(await server.Visit(Seen(root, its, Udp("", port))), port);
        Assert.Empty(server.PutAway());
    }

    /// <summary>Whoever looks: the devices are the same for all.</summary>
    [Theory, MemberData(nameof(Ports))]
    public async Task SomebodyElseSeesThatToo(bool root, string name, string kind, int port)
    {
        using var server = await WithAYes(root, [new(name, kind)], port);
        Holds(await server.Visit(Seen(!root, [], Udp("", port))), port, holds: false);
        Holds(await server.Visit(Seen(root, [], Udp("", port))), port, holds: false);
    }

    [Theory, MemberData(nameof(Ports))]
    public async Task ThatWeCouldNotReadTheDevicesIsNoReason(bool root, string name, string kind, int port)
    {
        Device[] its = [new(name, kind)];
        using var server = await WithAYes(root, its, port);
        Holds(await server.Visit(Seen(root, null, Udp("", port))), port);
        Holds(await server.Visit(Seen(root, its, Udp("", port))), port);
        Holds(await server.Visit(Seen(!root, null, Udp("", port))), port);
    }

    /// <summary>wg0 became wg1. With both of them up, nothing is over.</summary>
    [Theory]
    [InlineData(true, 51820)]
    [InlineData(false, 51820)]
    [InlineData(true, 45999)]
    [InlineData(false, 45999)]
    public async Task AnotherDeviceIsNotTheSameOne(bool root, int port)
    {
        using var server = await WithAYes(root, [Wg], port);
        Holds(await server.Visit(Seen(root, [Wg, Wg1], Udp("", port))), port);
        Holds(await server.Visit(Seen(root, [Wg1], Udp("", port))), port, holds: false);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ANewDeviceAsksNothing(bool root)
    {
        foreach (var port in new[] { 8472, 4789, 51820, 5353, 45999 })
        {
            using var server = await WithAYes(root, [], port);
            foreach (var devices in new Device[][] { [Wg], [Wg, Vx], [Flannel], [] })
            {
                Holds(await server.Visit(Seen(root, devices, Udp("", port))), port);
            }
        }
    }

    /// <summary>The sentence is another one with a second port beside it. The yes is not.</summary>
    [Theory]
    [InlineData(true, 51820)]
    [InlineData(false, 51820)]
    [InlineData(true, 45999)]
    [InlineData(false, 45999)]
    public async Task AnotherPortBesideItAsksNothing(bool root, int port)
    {
        using var server = await WithAYes(root, [Wg], port);
        for (var i = 0; i < 2; i++)
        {
            Holds(await server.Visit(Seen(root, [Wg], Udp("", port), Udp("", 47001))), port);
            Holds(await server.Visit(Seen(root, [Wg], Udp("", port))), port);
        }

        Holds(await server.Visit(Seen(root, [], Udp("", port), Udp("", 47001))), port, holds: false);
    }

    /// <summary>These were never about a device.</summary>
    [Theory]
    [InlineData("tcp", 2049)]
    [InlineData("udp", 2049)]
    [InlineData("tcp", 40000)]
    [InlineData("udp", 111)]
    public async Task AReasonWithoutADeviceNeedsNone(string proto, int port)
    {
        foreach (var root in new[] { true, false })
        {
            Listener its = new(proto, "0.0.0.0", port, "", "", 0);
            using var server = new SeenServer();
            await server.Answer(Assert.Single((await server.Visit(Seen(root, [Wg], its))).Records), "intended");
            Holds(await server.Visit(Seen(root, [], its)), port);
        }
    }

    [Fact]
    public async Task TheReplySaysWhatEndsIt()
    {
        foreach (var root in new[] { true, false })
        {
            using var server = new SeenServer();
            var visit = await server.Visit(Seen(root, [Wg], Udp("", 51820)));
            Assert.Contains(
                "or the device it may belong to is not up any more",
                await server.Answer(Assert.Single(visit.Records), "intended")
            );
            using var second = new SeenServer();
            visit = await second.Visit(Seen(root, [], Udp("", 51820)));
            Assert.DoesNotContain("device", await second.Answer(Assert.Single(visit.Records), "intended"));
        }
    }

    /// <summary>A folder that we cannot read is not a server without devices.</summary>
    [Fact]
    public async Task TheProbeTellsNoDeviceFromNotRead()
    {
        using var tree = new TempTree();
        async Task<IReadOnlyList<Device>?> Look() =>
            Assert
                .IsType<Listeners>(
                    (
                        await new HostListeners(() => new Dictionary<string, string>()).RunAsync(
                            new ProbeEnv(
                                new FakeRunner([])
                                    .With(
                                        "ss.tcp",
                                        FakeRunner.Result(RunOutcome.Ok, "LISTEN 0 64 0.0.0.0:22 0.0.0.0:*\n")
                                    )
                                    .With("ss.udp", FakeRunner.Result(RunOutcome.Ok, "")),
                                new FixedClock(),
                                tree.Root,
                                "/nonexistent.sock",
                                null
                            ),
                            TestContext.Current.CancellationToken
                        )
                    ).Data
                )
                .Devices;
        Assert.Null(await Look());
        tree.Add("sys/class/net/eth0/uevent", "INTERFACE=eth0\n");
        Assert.Empty((await Look())!);
        // A device whose kind we cannot read may be the one.
        Directory.CreateDirectory(Path.Combine(tree.Root, "sys/class/net/wg0"));
        Assert.Null(await Look());
        // What stands there and is no device, like the list of the bonds, is none.
        Directory.Delete(Path.Combine(tree.Root, "sys/class/net/wg0"));
        tree.Add("sys/class/net/bonding_masters", "\n");
        Assert.Empty((await Look())!);
    }
}
