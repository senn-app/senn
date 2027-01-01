using Checkup.Notes;
using Checkup.Probes;
using Checkup.Reach;
using Checkup.Records;
using Checkup.Rules;
using Checkup.Tests.Support;

namespace Checkup.Tests;

/// <summary>The files of nginx stay when somebody moves to another web server. What they say is not true any more then.</summary>
public partial class HiddenWaysInTests
{
    private const string OldSite = "site old.example.org",
        IsOld =
            "1 site is in the web server's files, but nothing listens where they say, or another web server does. It is not in the lists.";

    private static Task<Observation> OldFile(string listen = "443 ssl") =>
        Nginx(Site("old.example.org", listen, "http://127.0.0.1:3000"));

    [Theory]
    [InlineData("caddy", "Caddy")]
    [InlineData("apache2", "Apache")]
    [InlineData("haproxy", "HAProxy")]
    public async Task ASiteIsOldWhenAnotherWebServerHoldsItsPort(string program, string name)
    {
        var reach = Reach(await Ss($"*:443 {program}", $"udp *:443 {program}", "127.0.0.1:3000 node"), await OldFile());
        Assert.Empty(Groups(reach, OldSite));
        Assert.Contains(IsOld, reach);
        AssertGroup(Anywhere, reach, $"port 443 (tcp): {program}");
        AssertGroup(ThisServer, reach, "port 3000");
        Assert.Contains($"**{ThisServer}, unless {name} passes it on**", reach);
    }

    /// <summary>One that we do not know or do not see may be nginx, and two are made from it.</summary>
    [Theory]
    [InlineData("0.0.0.0:443 nginx")]
    [InlineData("0.0.0.0:443 openresty")]
    [InlineData("0.0.0.0:443 angie")]
    [InlineData("0.0.0.0:443 my-web")]
    [InlineData("0.0.0.0:443")]
    [InlineData("0.0.0.0:443 docker-proxy")] // and Docker did not tell us for whom
    [InlineData("0.0.0.0:443 nginx", "[::]:443 caddy")]
    [InlineData("0.0.0.0:443 caddy", "[::]:443 nginx")]
    [InlineData("0.0.0.0:443 caddy", "[::]:443")]
    [InlineData("0.0.0.0:443 caddy", "0.0.0.0:443 nginx")]
    public async Task ASiteStaysOpenWhileNginxMayServeIt(params string[] holders)
    {
        var ss = await Ss([.. holders, "127.0.0.1:3000 node"]);
        foreach (var listen in (string[])["443 ssl", "[::]:443 ssl"])
        {
            var reach = Reach(ss, await OldFile(listen));
            AssertGroup(Anywhere, reach, OldSite);
            AssertGroup(Anywhere, reach, "port 3000");
            Assert.DoesNotContain("nothing listens where", reach);
        }
    }

    [Theory]
    [InlineData("traefik:3", true)]
    [InlineData("nginx:1", false)]
    [InlineData("shop:1", false)]
    public async Task AContainerCanBeTheOtherWebServer(string image, bool isOld)
    {
        var reach = Reach(
            await Ss("0.0.0.0:443 docker-proxy", "[::]:443 docker-proxy", "127.0.0.1:3000 node"),
            Build.Docker(
                Container("front", published: [new("0.0.0.0", 443, 443, "tcp"), new("::", 443, 443, "tcp")]) with
                {
                    Image = image,
                }
            )[0],
            await OldFile()
        );
        Assert.Equal(isOld ? [] : [Anywhere], Groups(reach, OldSite));
        Assert.Equal(isOld, reach.Contains(IsOld));
        AssertGroup(isOld ? ThisServer : Anywhere, reach, "port 3000");
    }

    /// <summary>A site with a second line that nginx does serve is no old one.</summary>
    [Fact]
    public async Task OneLineThatNginxServesIsEnough()
    {
        var ss = await Ss("0.0.0.0:443 caddy", "0.0.0.0:8080 nginx", "127.0.0.1:3000 node");
        var web = await Nginx(Site("old.example.org", "443 ssl; listen 8080", "http://127.0.0.1:3000"));
        AssertGroup(Anywhere, Reach(ss, web), OldSite);
    }

    [Theory]
    [InlineData("caddy", false)]
    [InlineData("nginx", true)]
    public async Task KnownHolesBehindAnOldSiteAreNotOpenToAnywhere(string program, bool isOpen)
    {
        Observation[] seen =
        [
            await Ss($"0.0.0.0:443 {program}", "127.0.0.1:3000 docker-proxy"),
            Build.Docker(Container("shop-app", published: Port("127.0.0.1", 3000)))[0],
            Build.Holes(Build.HolesIn(criticalFix: 1))[0],
            await OldFile(),
        ];
        Assert.Equal(isOpen ? Zone.Anywhere : Zone.ThisServer, From("container:shop-app", seen));
        var holes = Assert.Single(NoteTests.VisitOf(seen).Records, r =>
            r.FindingInfo.Title.Contains("has known holes with a fix: 1 critical")
        );
        Assert.Equal(isOpen, ReachFacts.ZoneOf(holes) == Zone.Anywhere);
    }
}
