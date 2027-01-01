using Checkup.Probes;
using Checkup.Records;
using Checkup.Rules;
using Checkup.Run;
using Checkup.Tests.Support;
using static Checkup.Tests.ComesAndGoesTests;
using static Checkup.Tests.SamePortTests;
using static Checkup.Tests.WhoseProgramTests;

namespace Checkup.Tests;

/// <summary>
/// Linux gives one account a port under IPv4, and another account the same number under IPv6. The second one is a program
/// of its own, whatever it calls itself.
/// </summary>
public class OtherFamilyTests
{
    private const uint Hass = 998,
        Eve = 1001;
    private const string IPv4 = "0.0.0.0",
        IPv6 = "::";

    private static Running On(string address, uint owner, string program, int port = 8123) =>
        new(owner, Tcp(program, port, address) with { SocketAccount = NameOf(owner) });

    private static string? NameOf(uint owner) =>
        owner switch
        {
            Hass => "hass",
            Eve => "eve",
            _ => null,
        };

    private static readonly Running Its = On(IPv4, Hass, "hass"),
        Eves = On(IPv6, Eve, "hass");

    private static Observation[] ByRoot(params Running[] all) => By(Root, OnServer, all);

    private static Observation[] ByAnother(params Running[] all) => By(Tom + 1, OnServer, all);

    private static FindingRecord One(Visit visit, int port = 8123) => Assert.Single(Open(visit, $"{port}"));

    private static bool IsAnswered(FindingRecord r) => r.StatusId == FindingRecord.Answered;

    private static string Flat(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    // ---- beside an ordinary program ----

    /// <summary>The yes was for hass. Eve gives a program of theirs the same name, and takes the number under IPv6.</summary>
    [Fact]
    public async Task AYesForOneAccountIsNoneForTheOtherBesideIt()
    {
        using var server = new SeenServer();
        await server.Answer(One(await server.Visit(ByRoot(Its))), "intended", "my home");
        var before = await server.Visit(ByRoot(Its));
        Assert.True(IsAnswered(One(before)));

        var both = await server.Visit(ByRoot(Its, Eves));
        var its = One(both);
        Assert.False(IsAnswered(its), both.Note);
        Assert.Equal(
            "hass listens on port 8123 (tcp) on every network of this server. Two accounts opened it: hass and eve",
            its.FindingInfo.Title
        );
        Assert.Equal("998, 1001", ReachFacts.Of(its)[RuleTable.SocketUid]);
        const string change = "Now: the account with the number 998 and the account with the number 1001 opened it.";
        Assert.Contains(change, Flat(Part(both, Yours)));
        var weekly = Flat(Weekly(both, before));
        Assert.Contains("Two accounts opened it: hass and eve", weekly);
        Assert.DoesNotContain("Nothing new and nothing gone", weekly);

        // It asks until somebody answers, or eve's is gone. Then the yes for hass holds as before.
        Assert.False(IsAnswered(One(await server.Visit(ByRoot(Eves, Its)))));
        var after = await server.Visit(ByRoot(Its));
        Assert.True(IsAnswered(One(after)), after.Note);
        Assert.DoesNotContain("Two accounts", after.Note);
        Assert.Empty(server.PutAway());
    }

    /// <summary>Who said yes to both is not asked again when one of them goes, and neither when it comes back.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AYesForBothAsksNothingWhenOneGoes(bool isEvesLeft)
    {
        using var server = new SeenServer();
        await server.Answer(One(await server.Visit(ByRoot(Its, Eves))), "intended");
        foreach (var seen in new[] { ByRoot(isEvesLeft ? Eves : Its), ByRoot(Its, Eves) })
        {
            var visit = await server.Visit(seen);
            Assert.True(IsAnswered(One(visit)), visit.Note);
        }

        Assert.False(IsAnswered(One(await server.Visit(ByRoot(On(IPv4, Tom + 5, "hass"))))));
    }

    /// <summary>Who does not see the programs reads the accounts all the same.</summary>
    [Fact]
    public async Task WhoSeesNoNameAsksToo()
    {
        using var server = new SeenServer();
        await server.Answer(One(await server.Visit(ByAnother(Its))), "intended");
        Assert.True(IsAnswered(One(await server.Visit(ByAnother(Its)))));
        var visit = await server.Visit(ByAnother(Its, Eves));
        Assert.False(IsAnswered(One(visit)), visit.Note);
        Assert.Contains("Two accounts opened it: hass and eve", One(visit).FindingInfo.Title);
        Assert.True(IsAnswered(One(await server.Visit(ByAnother(Its)))));
    }

    /// <summary>For UDP they can share one and the same port.</summary>
    [Fact]
    public async Task AYesForOneAccountIsNoneForBothOnOnePort()
    {
        using var server = new SeenServer();
        var port = Udp("hass", 8123);
        await server.Answer(One(await server.Visit(ByRoot(new Running(Hass, port)))), "intended");
        var shared = port with { SharedBy = [new(Hass, "hass"), new(Eve, "eve")] };
        var visit = await server.Visit(Seen(true, [], shared));
        Assert.False(IsAnswered(One(visit)), visit.Note);
        Assert.Contains("Two accounts opened it: hass and eve", One(visit).FindingInfo.Title);
        Assert.True(IsAnswered(One(await server.Visit(ByRoot(new Running(Hass, port))))));
    }

    /// <summary>One of the two we could not read. That says nothing against an answer.</summary>
    [Fact]
    public async Task AnAccountThatWeCouldNotReadAsksNothing()
    {
        using var server = new SeenServer();
        await server.Answer(One(await server.Visit(ByRoot(Its))), "intended");
        var seen = Seen(true, [], Its.Port with { SocketUid = Hass }, Eves.Port with { SocketAccount = null });
        var visit = await server.Visit(seen);
        Assert.True(IsAnswered(One(visit)), visit.Note);
        Assert.DoesNotContain("Two accounts", visit.Note);
    }

    /// <summary>Root goes by its name, and an account without a name by its number.</summary>
    [Theory]
    [InlineData(Root, Eve, "root and eve")]
    [InlineData(Eve, Root, "root and eve")]
    [InlineData(Eve, 61234u, "eve and number 61234")]
    public async Task BothAreNamedInOneOrder(uint first, uint second, string names)
    {
        foreach (var program in new[] { "hass", "" })
        {
            using var server = new SeenServer();
            var visit = await server.Visit(ByRoot(On(IPv4, first, program), On(IPv6, second, program)));
            Assert.EndsWith($"Two accounts opened it: {names}", One(visit).FindingInfo.Title);
        }
    }

    // ---- beside a port of Docker ----

    /// <summary>Docker publishes under IPv4 only. What has the number under IPv6 is a finding of its own, whatever its name.</summary>
    [Theory]
    [InlineData("evil", Eve)]
    [InlineData("docker-proxy", Eve)]
    [InlineData("dockerd", Eve)]
    [InlineData("", Eve)]
    [InlineData("evil", Root)]
    public async Task WhatDockerDoesNotPublishIsNotDockers(string program, uint owner)
    {
        using var server = new SeenServer();
        var dockers = On(IPv4, Root, "docker-proxy", 5432);
        var before = await server.Visit(ByRoot(dockers), Db());
        var docker = One(before, 5432);
        Assert.Equal("R-REACH-03", docker.FindingInfo.Analytic.Uid);
        await server.Answer(docker, "intended");

        var visit = await server.Visit(ByRoot(dockers, On(IPv6, owner, program, 5432)), Db());
        var its = Assert.Single(Open(visit, "5432"), r => r.FindingInfo.Uid != docker.FindingInfo.Uid);
        Assert.Contains(its.FindingInfo.Analytic.Uid, new[] { "R-REACH-01", "R-REACH-02" });
        Assert.Contains(program == "" ? "We found no program that holds port 5432" : program, its.FindingInfo.Title);
        Assert.Contains(its.FindingInfo.Title, Flat(Part(visit, Yours)));
        Assert.Contains(its.FindingInfo.Title, Flat(Weekly(visit, before)));
        Assert.True(IsAnswered(Assert.Single(Open(visit, "5432"), r => r.FindingInfo.Uid == docker.FindingInfo.Uid)));
    }

    /// <summary>Docker is silent on this visit. Its own port is no news then, and what eve opened beside it is.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ASilentDockerDoesNotHideAnotherAccount(bool asRoot)
    {
        Observation[] Look(params Running[] all) => asRoot ? ByRoot(all) : ByAnother(all);
        using var server = new SeenServer();
        var dockers = On(IPv4, Root, "docker-proxy", 5432);
        await server.Answer(One(await server.Visit(Look(dockers), Db()), 5432), "intended");
        var alone = await server.Visit(Look(dockers), NoDocker);
        var old = One(alone, 5432);
        Assert.Equal("R-REACH-03", old.FindingInfo.Analytic.Uid);

        var visit = await server.Visit(Look(dockers, On(IPv6, Eve, "docker-proxy", 5432)), NoDocker);
        var its = Assert.Single(Open(visit, "5432"), r => r.FindingInfo.Uid != old.FindingInfo.Uid);
        Assert.Contains("Two accounts opened it: root and eve", its.FindingInfo.Title);
        Assert.Contains(its.FindingInfo.Title, Flat(Part(visit, Yours)));
        Assert.Contains($"`{its.FindingInfo.Uid}`", Weekly(visit, alone));

        // As with any other program on a port of Docker's, this one has the place of Docker's finding until Docker answers.
        Assert.Contains("You answered port 5432 (tcp) for every address on 5 March 2030: intended.", visit.Note);
        var back = await server.Visit(Look(dockers, On(IPv6, Eve, "docker-proxy", 5432)), Db());
        Assert.Equal(
            new[] { its.FindingInfo.Uid, old.FindingInfo.Uid }.Order(),
            Open(back, "5432").Select(r => r.FindingInfo.Uid).Order()
        );
    }

    /// <summary>
    /// An older Docker names 0.0.0.0 and listens under both, by its helper or, without one, by itself. Root opened it, or we
    /// could not read who did.
    /// </summary>
    [Theory]
    [InlineData(IPv6)]
    [InlineData("*")]
    public async Task AnOlderDockerHasBothAndNamesOne(string address)
    {
        foreach (var program in new[] { "docker-proxy", "dockerd", "" })
        {
            foreach (var place in new[] { OnServer, WithOwnNumbers })
            {
                using var server = new SeenServer();
                var visit = await server.Visit(By(Root, place, On(address, Root, program, 5432)), Db());
                Assert.Equal("R-REACH-03", One(visit, 5432).FindingInfo.Analytic.Uid);
            }
        }
    }

    /// <summary>
    /// Rootless Docker. We assume that its program is called rootlesskit, that the account of its owner opened the port, and
    /// that Docker names each address on which it listens. We did not run one here.
    /// </summary>
    [Fact]
    public async Task RootlessDockerHasWhatItPublishes()
    {
        using var server = new SeenServer();
        var visit = await server.Visit(
            ByRoot(On(IPv4, Mia, "rootlesskit", 5432), On(IPv6, Mia, "rootlesskit", 5432)),
            Build.Docker(
                Build.Container("shop-db", published: [new(IPv4, 5432, 5432, "tcp"), new(IPv6, 5432, 5432, "tcp")])
            )
        );
        Assert.Equal("R-REACH-03", One(visit, 5432).FindingInfo.Analytic.Uid);
    }
}
