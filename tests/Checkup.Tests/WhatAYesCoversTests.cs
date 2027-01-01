using System.Text.RegularExpressions;
using Checkup.Probes;
using Checkup.Records;
using Checkup.Rules;
using Checkup.Run;
using Checkup.Tests.Support;
using static Checkup.Tests.ComesAndGoesTests;
using static Checkup.Tests.SamePortTests;

namespace Checkup.Tests;

/// <summary>
/// A yes is for what was there when it was given: so many ports, this program, this number. And every number of ports in
/// a sentence is the number of ports.
/// </summary>
public class WhatAYesCoversTests
{
    private const string Record = "udp/0.0.0.0/by/python3";
    private static readonly Device Wg = new("wg0", "wireguard"),
        Flannel = new("flannel.1", "vxlan");

    private static Listener[] Many(int count, string program = "python3", int from = 52000) =>
        [.. Enumerable.Range(from, count).Select(p => Udp(program, p))];

    private static Observation[] Wide(bool root, params Listener[] items) =>
        [
            Build.Seen(
                "host.listeners",
                new Listeners(items, true)
                {
                    HasPublicIPv4 = true,
                    HandedOut = new(1024, 65535),
                    SeesEveryProgram = root,
                }
            ),
        ];

    private static string AllFiles(SeenServer server) =>
        string.Join(
            "\n",
            Directory
                .EnumerateFiles(server.Data, "*", SearchOption.AllDirectories)
                .Order(StringComparer.Ordinal)
                .Select(File.ReadAllText)
        );

    /// <summary>A number that is cut has a "…" behind it, or is none of the ports.</summary>
    private static void NoPartOfANumber(string text, IEnumerable<Listener> ports)
    {
        Assert.DoesNotMatch(@"\d…", text);
        Assert.DoesNotMatch(@", …", text);
        var all = ports.Select(p => $"{p.Port}").ToHashSet();
        foreach (Match list in Regex.Matches(text, @"\bports? (\d+(?:(?:, | and )\d+\b(?! more))*)"))
        {
            Assert.All(Regex.Matches(list.Groups[1].Value, @"\d+"), n => Assert.Contains(n.Value, all));
        }
    }

    // ---- M1. as many ports as there were ----

    [Theory]
    [InlineData(1, true)]
    [InlineData(28, true)]
    [InlineData(29, true)]
    [InlineData(40, true)]
    [InlineData(200, true)]
    [InlineData(2000, true)]
    [InlineData(1, false)]
    [InlineData(28, false)]
    [InlineData(29, false)]
    [InlineData(40, false)]
    [InlineData(200, false)]
    [InlineData(2000, false)]
    public async Task AYesIsForAsManyPortsAsThereWere(int count, bool root)
    {
        using var server = new SeenServer();
        Observation[] Of(params Listener[] items) => Seen(root, [], items);
        var ports = Many(count);
        var visit = await server.Visit(Of(ports));
        NoPartOfANumber(visit.Note, ports);
        await server.Answer(Assert.Single(visit.Records), "intended");

        // The same, as many others, and one less: no question.
        foreach (var same in new[] { ports, Many(count, from: 45000), Many(Math.Max(1, count - 1), from: 45000) })
        {
            visit = await server.Visit(Of(same));
            Assert.Equal(FindingRecord.Answered, Assert.Single(visit.Records).StatusId);
            NoPartOfANumber(visit.Note, [.. ports, .. same]);
        }

        var more = Many(count + 1, from: 45000);
        var last = visit;
        visit = await server.Visit(Of(more));
        var record = Assert.Single(visit.Records);
        Assert.False(record.Unmapped.Ours.Answer!.Holds);
        Assert.Contains("Then: port", Part(visit, Yours));
        NoPartOfANumber(visit.Note, [.. ports, .. more]);
        NoPartOfANumber(Weekly(visit, last), [.. ports, .. more]);
        NoPartOfANumber(AllFiles(server), [.. ports, .. more]);

        await server.Answer(record, "intended");
        Assert.Equal(FindingRecord.Answered, Assert.Single((await server.Visit(Of(more))).Records).StatusId);
    }

    /// <summary>The list says how many it leaves out, so then and now never read the same.</summary>
    [Fact]
    public async Task ALongListSaysHowManyMoreThereAre()
    {
        using var server = new SeenServer();
        await server.Answer(Assert.Single((await server.Visit(SsAsRoot(Many(40)))).Records), "intended");
        var yours = Part(await server.Visit(SsAsRoot(Many(200))), Yours);
        Assert.Contains(
            "Then: ports 52000, 52001, 52002, 52003, 52004, 52005, 52006 and 33 more. Now: ports 52000, 52001, 52002, 52003, 52004, 52005, 52006 and 193 more.",
            yours
        );
    }

    [Theory]
    [InlineData(40)]
    [InlineData(200)]
    [InlineData(2000)]
    public async Task EveryPortThatClosedIsInTheRecord(int count)
    {
        using var server = new SeenServer();
        var ports = Many(count);
        await server.Visit(SsAsRoot(ports));
        var visit = await server.Visit(SsAsRoot(Udp("other", 52003), Udp("other", 52004)));
        var old = Assert.Single(visit.Records, r => r.StatusId == FindingRecord.Gone);
        Assert.Equal(
            ports.Where(p => p.Port is not (52003 or 52004)).Select(p => $"{p.Port} (udp)"),
            old.Unmapped.Ours.ClosedPorts!
        );
        NoPartOfANumber(visit.Note, ports);
        var shown = Regex.Match(visit.Note, @"(Port \d+ \(udp\)(?:, port \d+ \(udp\))*) and (\d+) more");
        Assert.Equal(count - 2, Regex.Count(shown.Groups[1].Value, @"\(udp\)") + int.Parse(shown.Groups[2].Value));
    }

    /// <summary>A visit that sees no name finds each port alone. They are the ones of before, however many.</summary>
    [Theory]
    [InlineData(40)]
    [InlineData(200)]
    public async Task ManyPortsWithoutANameAreTheOnesOfBefore(int count)
    {
        using var server = new SeenServer();
        await server.Answer(Assert.Single((await server.Visit(SsAsRoot(Many(count)))).Records), "intended");
        var visit = await server.Visit(Ss(Many(count, "")));
        Assert.Equal(FindingRecord.Answered, Assert.Single(visit.Records).StatusId);
        Assert.Equal(count, Regex.Count(AllPorts(Assert.Single(visit.Records)), @"\d+"));
        visit = await server.Visit(SsAsRoot(Many(count)));
        Assert.Equal(FindingRecord.Answered, Assert.Single(visit.Records).StatusId);
        Assert.Contains(Counts(visit, 0, 0), visit.Note);
        // One finding less, and no old part of the list stays behind.
        visit = await server.Visit(Ss(Many(20, "")));
        Assert.Equal(20, Regex.Count(AllPorts(Assert.Single(visit.Records)), @"\d+"));
    }

    private static string AllPorts(FindingRecord r) =>
        string.Join(
            ", ",
            Facts(r)
                .Where(f => f.Key == "port" || f.Key.StartsWith("port_", StringComparison.Ordinal))
                .Select(f => f.Value)
        );

    private static void CutTheLists(SeenServer server, int count)
    {
        var cut = string.Join(", ", Many(count).Select(p => p.Port))[..199] + "…";
        foreach (var file in Directory.EnumerateFiles(server.Data, "*.json", SearchOption.AllDirectories))
        {
            var text = Regex.Replace(File.ReadAllText(file), @"""port"": ""[^""]*""", $"\"port\": \"{cut}\"");
            File.WriteAllText(file, Regex.Replace(text, @",\s*""port_\d+"": ""[^""]*""", ""));
        }
    }

    /// <summary>A record and an answer that this version wrote before it kept the whole list: the end is cut off.</summary>
    [Theory]
    [InlineData(40, 29)]
    [InlineData(40, 40)]
    [InlineData(40, 200)]
    [InlineData(200, 40)]
    public async Task AnAnswerWithACutListIsAskedOnce(int then, int now)
    {
        using var server = new SeenServer();
        await server.Answer(Assert.Single((await server.Visit(SsAsRoot(Many(then)))).Records), "intended");
        CutTheLists(server, then);

        // Nobody knows how many he said yes to. So we ask, once, and never call half a number a port.
        var visit = await server.Visit(SsAsRoot(Many(now)));
        var record = Assert.Single(visit.Records);
        Assert.False(record.Unmapped.Ours.Answer!.Holds);
        NoPartOfANumber(visit.Note, Many(Math.Max(then, now)));
        Assert.Contains("Then: ports 52000, 52001, 52002, 52003, 52004, 52005, 52006 and more. Now:", visit.Note);
        await server.Answer(record, "intended");
        visit = await server.Visit(SsAsRoot(Many(now)));
        Assert.Equal(FindingRecord.Answered, Assert.Single(visit.Records).StatusId);
        Assert.False(Assert.Single((await server.Visit(SsAsRoot(Many(now + 1)))).Records).Unmapped.Ours.Answer!.Holds);
    }

    /// <summary>No more than are whole in the cut list: no question. That it is the same list, nobody can say.</summary>
    [Fact]
    public async Task ACutListIsNeverCalledTheSame()
    {
        using var server = new SeenServer();
        await server.Answer(Assert.Single((await server.Visit(SsAsRoot(Many(40)))).Records), "intended");
        CutTheLists(server, 40);
        var visit = await server.Visit(SsAsRoot(Many(28)));
        Assert.Equal(FindingRecord.Answered, Assert.Single(visit.Records).StatusId);
        Assert.Contains("When you answered, it was ports 52000, 52001", Part(visit, Told));
        Assert.Contains("52006 and more (udp).", Part(visit, Told));
    }

    /// <summary>On another address it is another finding, and an old answer is shown when it was for the same ports.</summary>
    [Fact]
    public async Task ACutListIsNotTheSamePortsOnAnotherAddress()
    {
        static Observation[] At(string address, int count) =>
            SsAsRoot([.. Many(count).Select(p => p with { Addr = address })]);
        foreach (var isCut in new[] { false, true })
        {
            using var server = new SeenServer();
            var count = isCut ? 40 : 28;
            var first = await server.Visit(At("203.0.113.9", count));
            await server.Answer(Assert.Single(first.Records), "intended");
            if (isCut)
            {
                CutTheLists(server, count);
            }

            var visit = await server.Visit(At("203.0.113.10", 28));
            Assert.Equal(!isCut, visit.Note.Contains("It is at another address now, so we ask again."));
        }
    }

    [Fact]
    public void NothingOfAnOldListStaysBehind()
    {
        var facts = new PortList([.. Many(100).Select(p => $"{p.Port}")], IsCut: false).InsteadOfThoseIn(
            new Dictionary<string, string> { ["proto"] = "udp", ["port"] = "1" }
        );
        Assert.Equal(["proto", "port", "port_2", "port_3", "port_4"], facts.Keys);
        Assert.All(facts.Values, v => Assert.InRange(v.Length, 1, 200));
        Assert.Equal(100, PortList.In(facts)!.Numbers.Count);
        facts = new PortList(["7", "8"], IsCut: false).InsteadOfThoseIn(facts);
        Assert.Equal(["proto", "port"], facts.Keys);
        Assert.Equal("7, 8", facts["port"]);
    }

    // ---- M2. a program that is not there any more ----

    [Theory]
    [InlineData("tcp", 5432)]
    [InlineData("tcp", 9999)]
    [InlineData("udp", 9999)]
    [InlineData("tcp", 2049)]
    public async Task AYesForAProgramIsNoYesForNone(string proto, int port)
    {
        Listener By(string program) => new(proto, "0.0.0.0", port, "", program, 0);
        using var server = new SeenServer();
        await server.Answer(Assert.Single((await server.Visit(SsAsRoot(By("postgres")))).Records), "intended");
        var visit = await server.Visit(SsAsRoot(By("")));
        Assert.False(Assert.Single(visit.Records).Unmapped.Ours.Answer!.Holds);
        Assert.Contains("Then: postgres. Now: no program that we found.", Part(visit, Yours));

        // Visits that see less do not take the question away, and do not claim that they looked.
        await server.Visit(Ss(By("")));
        visit = await server.Visit(Ss(By("")));
        var record = Assert.Single(visit.Records);
        Assert.False(record.Unmapped.Ours.Answer!.Holds);
        Assert.Contains(
            "Then: postgres. On 6 March 2030 we found no program there. This time we could not see every program.",
            Part(visit, Yours)
        );

        // It is asked once. The yes is for a port without a program then, and the program is another case.
        Assert.Contains("for a port without a program", await server.Answer(record, "intended"));
        foreach (var root in new[] { false, true })
        {
            visit = await server.Visit(Seen(root, [], By("")));
            Assert.Equal(FindingRecord.Answered, Assert.Single(visit.Records).StatusId);
        }

        visit = await server.Visit(SsAsRoot(By("postgres")));
        Assert.Contains("Then: no program that we found. Now: postgres.", Part(visit, Yours));
    }

    /// <summary>A port that clusters use has a sentence of its own, and the same rule.</summary>
    [Fact]
    public async Task AYesForTheClusterIsNoYesForNone()
    {
        using var server = new SeenServer();
        Observation[] By(string program) => [.. SsAsRoot(Tcp(program, 6443)), .. Build.Kube()];
        await server.Answer(Assert.Single(Open(await server.Visit(By("k3s-server")), "6443")), "intended");
        var visit = await server.Visit(By(""));
        Assert.Contains("Then: k3s-server. Now: no program that we found.", Part(visit, Yours));
        await server.Answer(Assert.Single(Open(visit, "6443")), "intended");
        visit = await server.Visit([.. SsAsRoot(Tcp("nc", 6443, "203.0.113.9")), .. Build.Kube()]);
        Assert.Contains("That was for a port without a program.", Part(visit, Yours));
    }

    /// <summary>A user is not told of every program. That we see no name is no news then.</summary>
    [Fact]
    public async Task AYesForAProgramHoldsWhenWeCannotLook()
    {
        using var server = new SeenServer();
        await server.Answer(Assert.Single((await server.Visit(SsAsRoot(Tcp("postgres")))).Records), "intended");
        var visit = await server.Visit(Ss(Tcp("")));
        Assert.Equal(FindingRecord.Answered, Assert.Single(visit.Records).StatusId);
        Assert.Contains(
            "On 5 March 2030 we saw postgres there. This time we could not see which program it is. Your answer still holds.",
            Part(visit, Told)
        );
    }

    [Fact]
    public async Task TheAnswerSaysThatNoProgramAsksAgain()
    {
        using var server = new SeenServer();
        var record = Assert.Single((await server.Visit(SsAsRoot(Tcp("postgres")))).Records);
        Assert.Contains("unless another program listens there, or none.", await server.Answer(record, "intended"));
        record = Assert.Single((await server.Visit(SsAsRoot(Tcp("")))).Records);
        Assert.Contains("unless a program listens there.", await server.Answer(record, "intended"));
    }

    /// <summary>Also for the weekly note: somebody stopped the program, and the port is open all the same.</summary>
    [Fact]
    public async Task ThatTheProgramIsGoneIsNewsForTheWeek()
    {
        using var server = new SeenServer();
        var then = await server.Visit(SsAsRoot(Tcp("postgres")));
        var now = await server.Visit(SsAsRoot(Tcp("")));
        Assert.Contains("Then: postgres. Now: no program that we found.", Weekly(now, then));
        // And the other way round.
        Assert.Contains(
            "Then: no program that we found. Now: postgres.",
            Weekly(await server.Visit(SsAsRoot(Tcp("postgres"))), now)
        );
    }

    // ---- sibling 2. there was no program then ----

    [Theory]
    [InlineData("tcp", 5432)]
    [InlineData("udp", 8472)]
    [InlineData("udp", 51820)]
    public async Task AfterAYesForTheKernelNobodySpeaksOfAProgramWeCouldNotSee(string proto, int port)
    {
        Listener By(string program) => new(proto, "0.0.0.0", port, "", program, 0);
        using var server = new SeenServer();
        var first = await server.Visit(Seen(true, [Wg, Flannel], By("")));
        await server.Answer(Assert.Single(first.Records), "intended");
        // A visit that sees neither the devices nor every program.
        var told = await server.Visit(Seen(false, null, By("")));
        Assert.Equal(FindingRecord.Answered, Assert.Single(told.Records).StatusId);
        Assert.DoesNotContain("We can no longer see which program is there", told.Note);
        var asked = await server.Visit(Seen(true, [Wg, Flannel], By("nc")));
        Assert.DoesNotContain("a program we could not see", Part(asked, All));
        Assert.Contains("Then: no program that we found. Now: nc.", asked.Note);
    }

    // ---- sibling 3. an answer that was put away, whatever is rated low ----

    [Fact]
    public async Task ATunnelThatTookThePlaceOfAnotherIsAskedUntilItIsAnswered()
    {
        using var server = new SeenServer();
        await server.Answer(
            Assert.Single((await server.Visit(SsAsRoot(Udp("cloudflared", 45999)))).Records),
            "intended"
        );
        var other = SsAsRoot(Udp("ngrok", 45999));
        await server.Visit(other);
        var visit = await server.Visit(other);
        Assert.Contains("It is ngrok now, so we ask again.", Part(visit, Yours));
        await server.Answer(Assert.Single(Open(visit, "45999")), "intended");
        Assert.DoesNotContain("we ask again", (await server.Visit(other)).Note);
    }

    // ---- M3. a number that somebody chose ----

    [Theory]
    [InlineData("tailscaled", 41641, true)]
    [InlineData("tailscaled", 41641, false)]
    [InlineData("wireguard-go", 51820, true)]
    [InlineData("wireguard-go", 51820, false)]
    public async Task APortWithANumberOfItsOwnIsNotThePickedOne(string program, int port, bool root)
    {
        using var server = new SeenServer();
        await server.Answer(
            Assert.Single((await server.Visit(Seen(root, [], Udp(program, port)))).Records),
            "intended"
        );
        var visit = await server.Visit(Seen(root, [], Udp(program, 35967)));
        Assert.DoesNotContain("more severe", visit.Note);
        Assert.DoesNotContain("You answered this", visit.Note);
        Assert.Contains(Counts(visit, 1, 1), visit.Note);
        Assert.Equal($"udp/0.0.0.0/by/{program}", Assert.Single(Open(visit, "35967")).Resources[0].Uid);
        // Beside each other they are two.
        visit = await server.Visit(Seen(root, [], Udp(program, 35967), Udp(program, port)));
        Assert.Equal(FindingRecord.StillThere, Assert.Single(Open(visit, "35967")).StatusId);
    }

    /// <summary>With a wide range the system may pick them too. Below 32768 people choose the numbers.</summary>
    [Theory]
    [InlineData(11211)]
    [InlineData(5060)]
    [InlineData(1900)]
    [InlineData(27017)]
    [InlineData(20000)]
    [InlineData(32767)]
    public async Task AYesForANumberThatPeopleChooseIsForThatNumber(int port)
    {
        foreach (var root in new[] { false, true })
        {
            using var server = new SeenServer();
            var first = await server.Visit(Wide(root, Udp("python3", port)));
            await server.Answer(Assert.Single(first.Records), "intended");
            var visit = await server.Visit(Wide(root, Udp("python3", 54001)));
            Assert.Equal(FindingRecord.New, Assert.Single(Open(visit, "54001")).StatusId);
            Assert.Contains("54001", Part(visit, Yours));

            // The other way round: a yes for a picked one covers none of them.
            using var second = new SeenServer();
            var picked = Assert.Single((await second.Visit(Wide(root, Udp("python3", 45000)))).Records);
            Assert.Equal(Record, picked.Resources[0].Uid);
            await second.Answer(picked, "intended");
            visit = await second.Visit(Wide(root, Udp("python3", port)));
            Assert.Equal(FindingRecord.New, Assert.Single(Open(visit, $"{port}")).StatusId);
        }
    }

    // ---- M4. the number of ports ----

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ASentenceWithANumberOfPortsCountsPorts(bool root)
    {
        using var server = new SeenServer();
        var visit = await server.Visit(
            Seen(root, [], [.. Many(2, "one"), .. Many(3, "two", 41000), Udp("three", 42000)])
        );
        Assert.Contains("Programs listen on 6 ports, on addresses", Part(visit, Yours));
        // A port on two addresses is one.
        visit = await server.Visit(Seen(root, [], Tcp("one", 9999, "203.0.113.9"), Tcp("one", 9999, "203.0.113.10")));
        Assert.Contains("Programs listen on 1 port, on addresses", Part(visit, Yours));
        visit = await server.Visit(
            Seen(root, [], Tcp("one", 5432, "203.0.113.9"), Tcp("one", 5432, "203.0.113.10"), Tcp("two", 6379))
        );
        Assert.Contains("Programs listen on 2 ports that databases", Part(visit, Yours));
    }

    [Fact]
    public async Task ThePortsOfTheKernelAreCountedTheSameWay()
    {
        using var server = new SeenServer();
        var visit = await server.Visit(Seen(true, [], Udp("", 40000), Udp("", 40001), Udp("", 40002), Tcp("", 2049)));
        Assert.Contains("The kernel probably holds 4 ports beyond", Part(visit, Yours));
    }

    /// <summary>What does not fit on the line is counted too, and those are ports as well.</summary>
    [Fact]
    public async Task WhatTheLineLeavesOutIsCountedInPorts()
    {
        using var server = new SeenServer();
        var programs = Enumerable.Range(0, 12).SelectMany(i => Many(5, $"game{i}", 40000 + 100 * i)).ToArray();
        var line = Part(await server.Visit(SsAsRoot(programs)), Yours)
            .Split('\n')
            .Single(l => l.Contains("Programs listen on"));
        Assert.Contains("on 60 ports", line);
        var names = Regex.Match(line, @"private network: (.*) and (\d+) more\.");
        Assert.Equal(60, Regex.Count(names.Groups[1].Value, @"\b4\d{4}\b") + int.Parse(names.Groups[2].Value));
    }
}
