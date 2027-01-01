using System.Diagnostics;
using System.Text;
using Checkup.Notes;
using Checkup.Probes;
using Checkup.Run;
using Checkup.Tests.Support;

namespace Checkup.Tests;

/// <summary>
/// apt prints every version of a package that waits. What is newer than the installed one is what the update brings, and
/// only the newest has a mark.
/// </summary>
public class AptListTests
{
    private const string Part = "Some updates: ";

    private static async Task<Observation> Ask(string answer, bool isCut = false)
    {
        using var tree = new TempTree().AddPackageList("archive.example.org", "Debian");
        tree.Add("etc/os-release", "NAME=\"Debian GNU/Linux\"\nID=debian\n");
        return await new HostUpdates().RunAsync(
            new ProbeEnv(
                Fake.With("apt.upgradable", FakeRunner.Result(RunOutcome.Ok, answer) with { Truncated = isCut }),
                new FixedClock(),
                tree.Root,
                "/nonexistent.sock",
                null
            ),
            TestContext.Current.CancellationToken
        );
    }

    /// <summary>How many wait, how many of them are for security, and how many lines we could not read.</summary>
    private static async Task<(int Total, int Security, int Unread)> Count(string blocks)
    {
        var seen = await Ask(AptAnswer.Head + blocks);
        Assert.Equal(Sight.Seen, seen.Sight);
        var gap = seen.Gaps.SingleOrDefault(g => g.What == "some updates");
        var data = (Updates)seen.Data!;
        return (
            data.Total,
            data.Security,
            gap is null ? 0 : int.Parse(gap.Why.Split(' ').First(w => int.TryParse(w, out _)))
        );
    }

    /// <summary>A server with Debian 13 where everything else was installed. The note said nothing about them.</summary>
    [Fact]
    public async Task FixesThatANewerOrdinaryVersionHides()
    {
        const string five = """
            Listing...
            docker.io/stable,stable 26.1.5+dfsg1-9+deb13u1+b1 amd64 [upgradable from: 26.1.5+dfsg1-9+b11]
            docker.io/stable-security,stable-security 26.1.5+dfsg1-9+deb13u1 amd64
            docker.io/now 26.1.5+dfsg1-9+b11 amd64 [installed,upgradable to: 26.1.5+dfsg1-9+deb13u1+b1]

            libfreetype6/stable,stable 2.13.3+dfsg-1+deb13u2 amd64 [upgradable from: 2.13.3+dfsg-1]
            libfreetype6/stable-security,stable-security 2.13.3+dfsg-1+deb13u1 amd64
            libfreetype6/now 2.13.3+dfsg-1 amd64 [installed,upgradable to: 2.13.3+dfsg-1+deb13u2]

            libnghttp2-14/stable,stable 1.64.0-1.1+deb13u2 amd64 [upgradable from: 1.64.0-1.1]
            libnghttp2-14/stable-security,stable-security 1.64.0-1.1+deb13u1 amd64
            libnghttp2-14/now 1.64.0-1.1 amd64 [installed,upgradable to: 1.64.0-1.1+deb13u2]

            libssh2-1t64/stable,stable 1.11.1-1+deb13u2 amd64 [upgradable from: 1.11.1-1]
            libssh2-1t64/stable-security,stable-security 1.11.1-1+deb13u1 amd64
            libssh2-1t64/now 1.11.1-1 amd64 [installed,upgradable to: 1.11.1-1+deb13u2]

            rsync/stable,stable 3.5.0+ds1-0+deb13u2 amd64 [upgradable from: 3.4.1+ds1-5+deb13u1]
            rsync/stable-security,stable-security 3.5.0+ds1-0+deb13u1 amd64
            rsync/now 3.4.1+ds1-5+deb13u1 amd64 [installed,upgradable to: 3.5.0+ds1-0+deb13u2]


            """;
        var seen = await Ask(five);
        Assert.Equal((5, 5), (((Updates)seen.Data!).Total, ((Updates)seen.Data).Security));
        Assert.Contains(
            "5 security updates wait to be installed. They close holes that are publicly known.",
            NoteRenderer.Render(NoteTests.VisitOf([seen]))
        );
    }

    /// <summary>What apt answered on real servers, cut down to some packages.</summary>
    [Theory]
    [InlineData("debian-11", 4, 3)]
    [InlineData("debian-12", 4, 3)] // libssl3 for two kinds of processor
    [InlineData("debian-13", 2, 1)] // curl is on hold: apt lists it as any other, and its fix waits
    [InlineData("ubuntu-20.04", 4, 4)]
    [InlineData("ubuntu-24.04", 3, 1)] // with the archives of Docker and of Kubernetes, which has no name
    [InlineData("ubuntu-26.04", 4, 2)]
    public async Task RealAnswers(string system, int total, int security)
    {
        var seen = await Ask(Fixture.Text($"host/apt/{system}.txt"));
        Assert.Equal((total, security), (((Updates)seen.Data!).Total, ((Updates)seen.Data).Security));
        Assert.DoesNotContain(seen.Gaps, g => g.What == "some updates");
    }

    public static TheoryData<string, string, int, int> Blocks { get; } =
        new()
        {
            { "an ordinary one", AptAnswer.Waits("bash"), 1, 0 },
            { "only the version for security", AptAnswer.Waits("bash", "stable-security"), 1, 1 },
            { "the same version in both archives", AptAnswer.Waits("bash", "stable,stable-security"), 1, 1 },
            { "the fix is older than what is installed", AptAnswer.Waits("bash", older: "stable-security"), 1, 0 },
            {
                "one fix waits, and an older one is installed",
                AptAnswer.Waits("bash", between: "stable-security", older: "stable-security"),
                1,
                1
            },
            {
                "what is installed is from the archive for security",
                """
                apt/resolute-updates 3.2.2ubuntu0.1 amd64 [upgradable from: 3.2.1ubuntu0.1]
                apt/resolute-security,now 3.2.1ubuntu0.1 amd64 [installed,upgradable to: 3.2.2ubuntu0.1]
                apt/resolute 3.2.0 amd64


                """,
                1,
                0
            },
            {
                "two kinds of processor",
                AptAnswer.Waits("libssl3", between: "stable-security")
                    + AptAnswer.Waits("libssl3", between: "stable-security", arch: "i386"),
                2,
                2
            },
            {
                "it came by itself, for another one",
                """
                libzstd1/stable-security 1.5.8 amd64 [upgradable from: 1.5.7]
                libzstd1/now 1.5.7 amd64 [installed,upgradable to: 1.5.8]


                """,
                1,
                1
            },
            {
                "an archive without a name, one we do not know, and one with a space in it",
                AptAnswer.Waits("one", "") + AptAnswer.Waits("two", "unknown") + AptAnswer.Waits("three", "my own"),
                3,
                0
            },
            { "names that only sound like it", AptAnswer.Waits("x-security", "stable-security-tests"), 1, 0 },
            {
                "the archive for security does not stand last",
                AptAnswer.Waits("bash", "noble-security,noble-updates"),
                1,
                1
            },
            {
                "the fix is installed, and apt has it once more as it was built again",
                """
                b/stable 2 amd64 [upgradable from: 1]
                b/stable-security 1 amd64
                b/now 1 amd64 [installed,upgradable to: 2]


                """,
                1,
                0
            },
            {
                "a fix above the version that apt would take",
                """
                b/stable-security 3 amd64
                b/stable 2 amd64 [upgradable from: 1]
                b/now 1 amd64 [installed,upgradable to: 2]


                """,
                1,
                1
            },
            {
                "a mark that says no more than installed",
                """
                b/stable-security 2 amd64 [upgradable from: 1]
                b/now 1 amd64 [installed]


                """,
                1,
                1
            },
            { "apt has something to add", AptAnswer.Waits("bash") + "N: There are 2 additional versions.\n", 1, 0 },
            { "nothing", "", 0, 0 },
        };

    [Theory]
    [MemberData(nameof(Blocks))]
    public async Task WhatWaits(string what, string blocks, int total, int security)
    {
        Assert.NotEmpty(what);
        Assert.Equal((total, security, 0), await Count(blocks));
        // Beside others, before and behind, it counts the same.
        Assert.Equal(
            (total + 2, security + 1, 0),
            await Count(AptAnswer.Waits("a", "stable-security") + blocks + AptAnswer.Waits("z"))
        );
    }

    /// <summary>What cannot be read is told with its number of lines, and the rest still counts.</summary>
    [Theory]
    [InlineData("something else\n\n", 1, 1, 1)]
    // no installed version: an answer that ends too soon, for example
    [InlineData("b/stable 2 amd64 [upgradable from: 1]\nb/stable-security 1.5 amd64\n", 1, 1, 2)]
    [InlineData("b/stable 2 amd64 [upgradable from: 1]\nb/now 1 amd64 [installed,upgr", 1, 1, 2)]
    // nothing that apt would take
    [InlineData("b/stable-security 2 amd64\nb/now 1 amd64 [installed]\n\n", 1, 1, 2)]
    // a line between good ones may be the one with the fix
    [InlineData("b/stable 2 amd64 [upgradable from: 1]\n???\nb/now 1 amd64 [installed,upgradable to: 2]\n\n", 2, 1, 1)]
    [InlineData("b/stable 2 amd64 [upgradable from: 1]\nb/now 1 amd64 [installed,upgradable to: 2]\n???\n\n", 2, 1, 1)]
    // no empty line between two packages
    [InlineData(
        "b/stable 2 amd64 [upgradable from: 1]\nb/now 1 amd64 [installed,upgradable to: 2]\nc/stable-security 2 amd64 [upgradable from: 1]\nc/now 1 amd64 [installed,upgradable to: 2]\n\n",
        2,
        1,
        2
    )]
    // the line of another package is not a version of this one
    [InlineData(
        "b/stable 2 amd64 [upgradable from: 1]\nc/stable-security 2 amd64\nb/now 1 amd64 [installed,upgradable to: 2]\n\n",
        2,
        1,
        1
    )]
    [InlineData(
        "b/stable 2 amd64 [upgradable from: 1]\nb/now 1 amd64 [installed,upgradable to: 2]\nc/stable-security 2 amd64\n\n",
        2,
        1,
        1
    )]
    [InlineData("b/stable 2 amd64 extra words here [upgradable from\nb 1\n/ 1 2\n\n", 1, 1, 3)]
    public async Task WhatWeCannotRead(string blocks, int total, int security, int unread) =>
        Assert.Equal((total, security, unread), await Count(AptAnswer.Waits("a", "stable-security") + blocks));

    [Theory]
    [InlineData("", "apt gave an empty answer")]
    [InlineData("\n\n", "apt gave an empty answer")]
    [InlineData("Listing...\nsomething else\n", "apt gave an answer we could not read")]
    [InlineData("Listing...\nb/stable-security 2 amd64 [upgradable from: 1]\n", "apt gave an answer we could not read")]
    public async Task AnAnswerWithoutAnything(string answer, string why)
    {
        var seen = await Ask(answer);
        Assert.Equal((Sight.Failed, why, null), (seen.Sight, seen.Why, seen.Data));
    }

    /// <summary>Two thousand packages that wait, with the versions of a long life. That is less than we read of an answer.</summary>
    [Fact]
    public async Task AVeryLongList()
    {
        var name = new string('n', 60);
        var older = string.Concat(
            Enumerable.Range(0, 6).Select(i => $"{name}/stable-security 1.0.{i}-1+deb13u1 amd64\n")
        );
        var answer =
            AptAnswer.Head
            + string.Concat(
                Enumerable
                    .Range(0, 2000)
                    .Select(i =>
                        AptAnswer.Waits(name, "stable,stable", i < 700 ? "stable-security" : null).TrimEnd('\n')
                        + "\n"
                        + older
                        + "\n"
                    )
            );
        Assert.InRange(Encoding.UTF8.GetByteCount(answer), 1 << 20, 16 << 20);
        var clock = Stopwatch.StartNew();
        var seen = await Ask(answer);
        Assert.InRange(clock.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(5));
        Assert.Equal((2000, 700), (((Updates)seen.Data!).Total, ((Updates)seen.Data).Security));
        Assert.DoesNotContain(Part, NoteRenderer.Render(NoteTests.VisitOf([seen])));

        // An answer longer than that is not counted in part.
        var cut = await Ask(answer, isCut: true);
        Assert.Equal((Sight.Failed, "the list from apt was longer than we read"), (cut.Sight, cut.Why));
    }

    /// <summary>A line that is as long as an answer can be costs no more than its length.</summary>
    [Theory]
    [InlineData("a b ")]
    [InlineData("/ ")]
    [InlineData("[")]
    public async Task AVeryLongLine(string piece)
    {
        var line = "x/" + string.Concat(Enumerable.Repeat(piece, (8 << 20) / piece.Length));
        var clock = Stopwatch.StartNew();
        Assert.Equal((1, 0, 1), await Count(AptAnswer.Waits("a") + line + "\n\n"));
        Assert.InRange(clock.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(10));
    }
}
