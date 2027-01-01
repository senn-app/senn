using Checkup.Probes;
using Checkup.Records;
using Checkup.Tests.Support;
using static Checkup.Tests.ComesAndGoesTests;
using static Checkup.Tests.SamePortTests;

namespace Checkup.Tests;

/// <summary>What the note says of a port: what was then and what is now, what we saw and what we take it for.</summary>
public class ThenAndNowTests
{
    private static readonly Device Wg = new("wg0", "wireguard"),
        Flannel = new("flannel.1", "vxlan");

    // ---- then and now ----

    [Fact]
    public async Task AnAnswerNamesThePortsItWasGivenTo()
    {
        using var server = new SeenServer();
        var two = SsAsRoot(Udp("python3", 34080), Udp("python3", 55834));
        await server.Answer(Assert.Single((await server.Visit(two)).Records), "intended");
        var yours = Part(
            await server.Visit(SsAsRoot(Udp("python3", 48132), Udp("python3", 49541), Udp("python3", 57725))),
            Yours
        );
        Assert.Contains("You answered this on 5 March 2030 for ports 34080 and 55834 (udp).", yours);
        Assert.Contains("Then: ports 34080 and 55834. Now: ports 48132, 49541 and 57725.", yours);
    }

    [Fact]
    public async Task WhatIsTrueNowIsNotWhatTheOwnerSaid()
    {
        using var server = new SeenServer();
        await server.Answer(Assert.Single((await server.Visit(SsAsRoot(Udp("python3", 34080)))).Records), "intended");
        var told = Part(await server.Visit(SsAsRoot(Udp("python3", 48132))), Told);
        Assert.Contains("48132", told);
        Assert.DoesNotContain("You said so", told);
        Assert.Contains("You answered on 5 March 2030", told);
    }

    // ---- "so we ask again" ----

    [Fact]
    public async Task WhatHadAnAnswerIsAskedHoweverItIsRated()
    {
        using var server = new SeenServer();
        await server.Answer(Assert.Single((await server.Visit(Ss(Udp("", 44640)))).Records), "intended");
        var low = await server.Visit(SsAsRoot(Udp("cloudflared", 44640)));
        Assert.Contains("It is cloudflared now, so we ask again.", Part(low, Yours));
        Assert.Contains("Rated low.", Part(low, Yours));

        using var second = new SeenServer();
        await second.Answer(Assert.Single((await second.Visit(Ss(Tcp("", 9999, "203.0.113.9")))).Records), "intended");
        var asked = await second.Visit(Ss(Tcp("nc", 9999, "203.0.113.10")));
        Assert.Contains("so we ask again", Part(asked, Yours));
    }

    // ---- what we take for the kernel's ----

    [Fact]
    public async Task ThatItIsTheKernelsIsAConclusion()
    {
        using var server = new SeenServer();
        var visit = await server.Visit(SsAsRoot(Udp("", 40000)));
        var its = Assert.Single(visit.Records).FindingInfo;
        Assert.Equal(
            "We found no program that holds port 40000 (udp) on every network of this server, so it is probably the kernel's",
            its.Title
        );
        Assert.Contains("A program can hide from us", its.Desc);
        Assert.DoesNotContain("No program holds", visit.Note);
        Assert.Contains("Ports for which we found no program: 1.", visit.Note);
    }

    /// <summary>The device is of the right kind, and the port is the usual one. We read the number of neither.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADeviceSpeaksForAPortByItsKind(bool root)
    {
        using var server = new SeenServer();
        var visit = await server.Visit(Seen(root, [Wg, Flannel], Udp("", 51820), Udp("", 8472)));
        var (wireGuard, flannel) = (Assert.Single(Open(visit, "51820")), Assert.Single(Open(visit, "8472")));
        if (!root)
        {
            // Any program can hold it, and this visit would not see that.
            Assert.DoesNotContain("probably", visit.Note);
            Assert.Equal(
                "We cannot see what holds port 51820 (udp, usually WireGuard) on every network of this server. On a server with the WireGuard device wg0, that is usually the port of that device. If you use WireGuard, leave it as it is",
                wireGuard.FindingInfo.Title
            );
            Assert.Equal(
                "We cannot see what holds port 8472 (udp) on every network of this server. On a server with the network device flannel.1, that is usually the cluster's network between its servers",
                flannel.FindingInfo.Title
            );
            Assert.Equal(
                "port 8472 (udp, usually the cluster's network between its servers)",
                flannel.Resources[0].Name
            );
            Assert.DoesNotContain("Only other servers of the cluster", visit.Note);
            return;
        }

        Assert.StartsWith(
            "The kernel's WireGuard device wg0 probably holds port 51820 (udp, usually WireGuard) on",
            wireGuard.FindingInfo.Title
        );
        Assert.StartsWith(
            "The cluster's network between its servers (flannel.1) probably holds port 8472 (udp) on",
            flannel.FindingInfo.Title
        );
        Assert.Contains(
            "Only other servers of the cluster use this port. If there are none, let a firewall close it. If there are some, let it allow only them.",
            visit.Note
        );
        Assert.DoesNotContain("only you can reach it", visit.Note);
    }

    /// <summary>An intruder can look like the kernel. So that is never a reason to rate a port lower. WireGuard's own number is low for its own program and beside its device.</summary>
    [Fact]
    public async Task NoPortIsRatedLowerBecauseItLooksLikeTheKernels()
    {
        foreach (
            var (proto, port) in new[]
            {
                ("udp", 40000),
                ("udp", 8472),
                ("udp", 4789),
                ("udp", 111),
                ("udp", 51820),
                ("udp", 9999),
                ("tcp", 9999),
                ("tcp", 2049),
                ("tcp", 5432),
                ("tcp", 40000),
            }
        )
        {
            async Task<(int Severity, bool Asked)> Rated(bool root, string program, params Device[] devices)
            {
                using var server = new SeenServer();
                var visit = await server.Visit(
                    Seen(root, devices, new Listener(proto, "0.0.0.0", port, "", program, 0))
                );
                return (Assert.Single(visit.Records).SeverityId, Part(visit, Yours).Contains($"{port}"));
            }
            var program = await Rated(true, port == 51820 ? "wireguard-go" : "stranger");
            Assert.Equal(program, await Rated(false, ""));
            foreach (
                var devices in new Device[][] { [], [Wg], [Wg, new("wg1", "wireguard")], [Flannel], [Wg, Flannel] }
            )
            {
                // Without such a device nothing speaks for WireGuard, and root would have found its program.
                Assert.Equal(
                    port == 51820 && !devices.Contains(Wg) ? (3, true) : program,
                    await Rated(true, "", devices)
                );
                Assert.Equal(program, await Rated(false, "", devices));
            }
        }
    }

    // ---- a program that only has the name of a tunnel ----

    [Fact]
    public async Task ThePortOfATunnelIsSaidOnlyForWhoUsesIt()
    {
        using var server = new SeenServer();
        const string line = "If you use Cloudflare Tunnel, the UDP port of cloudflared is its own connection out.";
        var alone = await server.Visit(SsAsRoot(Udp("cloudflared", 44640)));
        Assert.Contains(line, Part(alone, Blind));
        Assert.DoesNotContain("nothing to close", alone.Note);
        // Beside a question about the same program it would say the opposite.
        var both = await server.Visit(SsAsRoot(Udp("cloudflared", 44640), Udp("cloudflared", 20999)));
        Assert.Contains("20999", Part(both, Yours));
        Assert.DoesNotContain(line, both.Note);
        // Another program's question has nothing to do with it.
        Assert.Contains(line, (await server.Visit(SsAsRoot(Udp("cloudflared", 44640), Tcp("nc", 9999)))).Note);
        // Answered, it is no question any more.
        var record = Assert.Single(
            Open(await server.Visit(SsAsRoot(Udp("cloudflared", 44640), Udp("cloudflared", 20999))), "20999")
        );
        await server.Answer(record, "intended");
        Assert.Contains(
            line,
            (await server.Visit(SsAsRoot(Udp("cloudflared", 44640), Udp("cloudflared", 20999)))).Note
        );
    }

    [Fact]
    public async Task OneMorePortUnderTheNameOfATunnelIsSaid()
    {
        using var server = new SeenServer();
        const string line =
            "- cloudflared holds 2 UDP ports now that the system picked. Before, we saw 1. Another program can have the same name.";
        await server.Visit(SsAsRoot(Udp("cloudflared", 50562)));
        // A restart is no news.
        Assert.DoesNotContain("Before, we saw", (await server.Visit(SsAsRoot(Udp("cloudflared", 50563)))).Note);
        var two = SsAsRoot(Udp("cloudflared", 50563), Udp("cloudflared", 45999));
        var visit = await server.Visit(two);
        Assert.Contains(line, Part(visit, Since));
        Assert.Contains(Counts(visit, 0, 0), Part(visit, Since));
        Assert.DoesNotContain("45999", Part(visit, Yours));
        // Once, and not when there are fewer.
        Assert.DoesNotContain("Before, we saw", (await server.Visit(two)).Note);
        Assert.DoesNotContain("Before, we saw", (await server.Visit(SsAsRoot(Udp("cloudflared", 45999)))).Note);
    }

    /// <summary>It is under "New" then, with its ports.</summary>
    [Fact]
    public async Task WhatCameBackIsNewAndNotMore()
    {
        using var server = new SeenServer();
        await server.Visit(SsAsRoot(Udp("cloudflared", 50562)));
        await server.Visit(SsAsRoot(Tcp("nc", 9999)));
        var visit = await server.Visit(SsAsRoot(Udp("cloudflared", 50562), Udp("cloudflared", 45999)));
        Assert.Contains("45999", Part(visit, Since));
        Assert.DoesNotContain("Before, we saw", visit.Note);
    }

    /// <summary>Where nobody saw the name in between, the last visit that did is the one to count from.</summary>
    [Fact]
    public async Task APortMoreThatCameWhileNobodySawTheNameIsSaidToo()
    {
        using var server = new SeenServer();
        await server.Visit(SsAsRoot(Udp("cloudflared", 50562)));
        await server.Visit(Ss(Udp("", 50562)));
        var visit = await server.Visit(SsAsRoot(Udp("cloudflared", 50562), Udp("cloudflared", 45999)));
        Assert.Contains("cloudflared holds 2 UDP ports now", Part(visit, Since));
        // Of a program that we ask about, the answer says it.
        using var other = new SeenServer();
        await other.Visit(SsAsRoot(Udp("python3", 50562)));
        var asked = await other.Visit(SsAsRoot(Udp("python3", 50562), Udp("python3", 45999)));
        Assert.DoesNotContain("Before, we saw", asked.Note);
    }
}
