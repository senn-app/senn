using System.Net.Sockets;
using Checkup.Notes;
using Checkup.Probes;
using Checkup.Records;
using Checkup.Run;
using Checkup.Tests.Support;

namespace Checkup.Tests;

/// <summary>The group lxd is as good as root where LXD is there or comes on demand. Ubuntu makes the group on servers that have neither.</summary>
public class LxdTests
{
    private const string Installer = "usr/share/lxd-installer/lxd-installer-service",
        Socket = "run/lxd-installer.socket",
        OwnSocket = "var/lib/lxd/unix.socket",
        List = "proc/net/unix";

    private static async Task<bool?> Look(TempTree tree, string members = "anna") =>
        (await Basics(tree, "", $"lxd:x:110:{members}\n")).HasLxd;

    private static async Task<Basics> Basics(TempTree tree, string accounts, string groups)
    {
        tree.Add("etc/passwd", "anna:x:1000:1000::/home/anna:/bin/bash\n" + accounts);
        tree.Add("etc/group", "anna:x:1000:\n" + groups);
        var env = new ProbeEnv(new FakeRunner([]), new FixedClock(), tree.Root, "/nonexistent.sock", null);
        return (Basics)(await new HostBasics().RunAsync(env, TestContext.Current.CancellationToken)).Data!;
    }

    // ---- the list of the kernel ----

    private const string Head = "Num       RefCount Protocol Flags    Type St Inode Path\n";

    /// <summary>A line as the kernel writes it.</summary>
    private static string Line(string path, bool listens = true) =>
        listens
            ? $"0000000000000000: 00000002 00000000 00010000 0001 01 16673 {path}\n"
            : $"0000000000000000: 00000003 00000000 00000000 0001 03 22780 {path}\n";

    /// <summary>The list of a server: its first process listens too.</summary>
    private static string OfTheServer(params string[] lines) =>
        Head
        + Line("/run/docker.sock", listens: false)
        + "0000000000000000: 00000003 00000000 00000000 0001 03   180\n" // one without a name
        + Line("/run/systemd/private")
        + string.Concat(lines);

    // ---- what we look at ----

    [Theory]
    [InlineData(false)]
    [InlineData(true, "usr/bin/lxd")] // the package of Debian
    [InlineData(true, "usr/sbin/lxd")] // other systems
    [InlineData(true, "usr/local/bin/lxd")]
    [InlineData(true, "var/lib/snapd/snap/bin/lxd")] // the snap where snapd does not use /snap
    [InlineData(null, OwnSocket)] // without the list of the kernel, nobody can say whether somebody listens
    [InlineData(null, Installer, Socket, "usr/sbin/lxd")]
    [InlineData(true, Installer, "usr/sbin/lxd", "usr/local/bin/lxd")]
    [InlineData(null, Installer, "usr/sbin/lxd")] // that lxd only asks for the real one, and nothing listens
    [InlineData(null, Installer, "usr/bin/lxd")] // the same where both folders are one
    [InlineData(null, Socket)]
    public async Task WhatWeSee(bool? expected, params string[] files)
    {
        using var tree = new TempTree();
        foreach (var file in files)
        {
            tree.Add(file);
        }

        Assert.Equal(expected, await Look(tree));
    }

    /// <summary>The file of a socket stays when its program is gone, on Debian after "apt remove lxd" for good.</summary>
    [Theory]
    [InlineData(true, true, OwnSocket)]
    [InlineData(false, false, OwnSocket)]
    [InlineData(true, true, Installer, Socket, "usr/sbin/lxd")] // Ubuntu from 24.04 on: it comes when a member asks
    [InlineData(null, false, Installer, Socket, "usr/sbin/lxd")] // its socket is switched off
    [InlineData(false, false, Socket)] // the installer is gone
    [InlineData(null, true, Socket)] // and here only a part of it
    [InlineData(true, false, OwnSocket, "usr/bin/lxd")] // an LXD that is stopped can be started
    public async Task ASocketCountsWhileSomebodyListens(bool? expected, bool listens, params string[] files)
    {
        using var tree = new TempTree();
        foreach (var file in files)
        {
            tree.Add(file);
        }

        tree.Add(List, OfTheServer([.. files.Where(f => f.EndsWith("socket")).Select(f => Line("/" + f, listens))]));
        Assert.Equal(expected, await Look(tree));
    }

    /// <summary>None of these lists says that nobody listens.</summary>
    [Theory]
    [InlineData("")]
    [InlineData(Head)]
    [InlineData("something else\n\n   \n")]
    [InlineData(Head + "0000000000000000: 00000002 00000000 00010000 0001 01 7 /run/other.sock\n")] // of a container
    [InlineData(Head + "0000000000000000: 00000003 00000000 00000000 0001 03 7 /run/systemd/private\n")]
    public async Task AListThatIsNotOfThisServerSaysNothing(string list)
    {
        using var tree = new TempTree();
        tree.Add(OwnSocket);
        tree.Add(List, list);
        Assert.Null(await Look(tree));
    }

    [Fact]
    public async Task AListThatWeCannotReadSaysNothing()
    {
        using var tree = new TempTree();
        tree.Add(OwnSocket);
        tree.AddUnreadable(List);
        Assert.Null(await Look(tree));
    }

    /// <summary>Any account can give its socket a name that looks like one of ours.</summary>
    [Theory]
    [InlineData("@/var/lib/lxd/unix.socket")] // a name without a file
    [InlineData("/var/lib/lxd/unix.socket.old")]
    [InlineData("/tmp/a /var/lib/lxd/unix.socket")]
    [InlineData(" /var/lib/lxd/unix.socket")]
    [InlineData("/tmp/a\n/var/lib/lxd/unix.socket")]
    [InlineData("/VAR/LIB/LXD/UNIX.SOCKET")]
    [InlineData("/tmp/\u001b[31m\u0000\r")]
    public async Task OnlyTheExactNameCounts(string path)
    {
        using var tree = new TempTree();
        tree.Add(OwnSocket);
        tree.Add(List, OfTheServer(Line(path), Line("/var/lib/lxd/unix.socket", listens: false)));
        Assert.False(await Look(tree));
        tree.Add(List, OfTheServer(Line(path), Line("/var/lib/lxd/unix.socket")));
        Assert.True(await Look(tree)); // and it hides no line behind it
    }

    /// <summary>A program in a container can use the same name. Then there is no such file here.</summary>
    [Fact]
    public async Task AListenerWithoutItsFileIsNotHere()
    {
        using var tree = new TempTree();
        tree.Add(List, OfTheServer(Line("/var/lib/lxd/unix.socket")));
        Assert.False(await Look(tree));
    }

    /// <summary>Any account can open very many sockets. We stop, and do not say that the rest is not there.</summary>
    [Fact]
    public void ALongListIsNotReadToItsEnd()
    {
        const string lxd = "/var/lib/lxd/unix.socket";
        var many = string.Concat(Enumerable.Repeat(Line("/tmp/" + new string('a', 90)), 200));
        Assert.True(Sockets(OfTheServer(Line(lxd), many), 5000).Listens(lxd));
        Assert.Null(Sockets(OfTheServer(many, Line(lxd)), 5000).Listens(lxd));
        Assert.True(Sockets(OfTheServer(many, Line(lxd)), 1 << 20).Listens(lxd));
        Assert.Null(Sockets(OfTheServer(new string('a', 9000)), 5000).Listens(lxd));

        // A name that we have only a part of is another name.
        var cut = OfTheServer(Line(lxd));
        Assert.Null(Sockets(cut + Line(lxd + ".old"), cut.Length + Line(lxd + ".ol").Length - 1).Listens(lxd + ".ol"));

        static UnixSockets Sockets(string list, int most) =>
            UnixSockets.From(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(list)), most);
    }

    /// <summary>The list of the kernel that these tests run on.</summary>
    [Fact]
    public void TheKernelSaysWhoListens()
    {
        using var tree = new TempTree();
        var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            using (var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified))
            {
                socket.Bind(new UnixDomainSocketEndPoint(path));
                Assert.NotEqual(true, UnixSockets.Read("/").Listens(path));
                socket.Listen();
                Assert.True(UnixSockets.Read("/").Listens(path));
            }

            Assert.NotEqual(true, UnixSockets.Read("/").Listens(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>In /snap/bin there are links, and they lead to snap and not to the program.</summary>
    [Fact]
    public async Task ASnapIsALink()
    {
        using var tree = new TempTree();
        tree.Link("snap/bin/lxd", "/usr/bin/nothing-here");
        Assert.True(await Look(tree));
    }

    [Fact]
    public async Task AFileWhereTheFolderWouldBeIsNoLxd()
    {
        using var tree = new TempTree();
        tree.Add("snap");
        Assert.False(await Look(tree));
    }

    [Fact]
    public async Task WhatNobodyCanFollowIsNotNothingThere()
    {
        using var tree = new TempTree();
        tree.Link("snap", "snap"); // leads to itself
        Assert.Null(await Look(tree));
        tree.Add("usr/bin/lxd");
        Assert.True(await Look(tree)); // one that we see is enough
    }

    [Fact]
    public async Task AShutFolderIsNotNothingThere()
    {
        TempTree.NotAsRoot();
        using var tree = new TempTree();
        var shut = Directory.CreateDirectory(Path.Combine(tree.Root, "var/lib/lxd")).FullName;
        File.SetUnixFileMode(shut, UnixFileMode.None);
        try
        {
            Assert.Null(await Look(tree));
        }
        finally
        {
            File.SetUnixFileMode(shut, (UnixFileMode)0b111_000_000);
        }
    }

    [Fact]
    public async Task WithNobodyInTheGroupWeDoNotLook()
    {
        using var tree = new TempTree();
        tree.Add("usr/bin/lxd");
        Assert.Null(await Look(tree, ""));
    }

    // ---- whose group it is ----

    /// <summary>LXD makes an account for itself, and the group is its main group. Nobody can sign in with it.</summary>
    [Theory]
    [InlineData("lxd:x:998:110::/var/snap/lxd/common/lxd:/bin/false", false)] // Ubuntu
    [InlineData("_lxd:x:104:110::/var/lib/lxd/:/usr/sbin/nologin", false)] // Debian
    [InlineData("lxd:x:998:110::/home/lxd:/bin/bash", true)]
    [InlineData("lxd:x:998:110::/home/lxd:", true)] // without a shell it gets the usual one
    [InlineData("lxd:x:998:110", true)]
    [InlineData("lxd:x:998:110::/:/bin/false\nlxd:x:1005:110::/home/lxd:/bin/bash", true)] // two lines, one of them open
    [InlineData("lxdadm:x:998:110::/nonexistent:/usr/sbin/nologin", true)] // another program that has the group
    public async Task TheAccountOfLxdItselfIsNoFinding(string account, bool isFound)
    {
        using var tree = new TempTree();
        tree.Add("usr/bin/lxd");
        var basics = await Basics(tree, account + "\n", "lxd:x:110:\n");
        Assert.Equal(isFound, basics.RootEquivalent.ContainsKey("lxd"));
        Assert.Equal(isFound ? true : null, basics.HasLxd);
        // Beside a person, the person is found.
        basics = await Basics(tree, account + "\n", "lxd:x:110:anna\n");
        Assert.Equal(isFound ? 2 : 1, basics.RootEquivalent["lxd"].Count);
        Assert.Contains("anna", basics.RootEquivalent["lxd"]);
        Assert.Equal(isFound, basics.ByMainGroup.ContainsKey("lxd"));
    }

    /// <summary>Somebody put this account into the group, or into another one that counts. Then it is not only LXD's own.</summary>
    [Fact]
    public async Task ThatAccountInAnotherPlaceIsAFinding()
    {
        using var tree = new TempTree();
        tree.Add("usr/bin/lxd");
        const string other = "lxd:x:998:998::/nonexistent:/bin/false\n";
        Assert.Equal(["lxd"], (await Basics(tree, other, "lxd:x:110:lxd\n")).RootEquivalent["lxd"]);
        const string own = "lxd:x:998:110::/nonexistent:/bin/false\n";
        var basics = await Basics(tree, own, "lxd:x:110:\ndocker:x:999:lxd\n");
        Assert.Equal(["docker"], basics.RootEquivalent.Keys);
        Assert.Equal(["lxd"], basics.RootEquivalent["docker"]);
    }

    /// <summary>A directory service can have the account, or its line is broken. We see nothing that makes it LXD's own.</summary>
    [Fact]
    public async Task AnAccountWithoutALineIsAFinding()
    {
        using var tree = new TempTree();
        tree.Add("usr/bin/lxd");
        var basics = await Basics(tree, "", "lxd:x:911:lxd\n");
        Assert.Equal(["lxd"], basics.RootEquivalent["lxd"]);
        Assert.Contains(
            "The account lxd is in the group lxd, which is as good as root.",
            Yours(Visit([Build.Seen("host.basics", basics)]))
        );
    }

    /// <summary>Nobody can be taken out of a main group, so we do not say that.</summary>
    [Theory]
    [InlineData("docker")]
    [InlineData("lxd")]
    public async Task AMainGroupNeedsAnotherOne(string group)
    {
        const string leave =
                "If this account should not be as powerful as root, take it out of the group. What it does with Docker or LXD then needs sudo.",
            main =
                "This group is the main group of the account. If the account should not be as powerful as root, give it another main group, and see that it is no longer in this one. What it does with Docker or LXD then needs sudo.";
        using var tree = new TempTree();
        tree.Add("usr/bin/lxd");
        const string carl = "carl:x:1002:110::/home/carl:/bin/bash\n",
            dora = "dora:x:1003:110::/home/dora:/bin/bash\n";
        async Task<Visit> See(string accounts, string members) =>
            Visit([Build.Seen("host.basics", await Basics(tree, accounts, $"{group}:x:110:{members}\n"))]);

        Assert.Equal(leave, Assert.Single((await See("", "anna")).Records).Remediation?.Desc);
        Assert.Equal(main, Assert.Single((await See(carl, "")).Records).Remediation?.Desc);
        Assert.Equal(main, Assert.Single((await See(carl, "carl")).Records).Remediation?.Desc);
        Assert.Contains(main, Yours(await See(carl, "")));

        const string severalLeave =
                "If one of these accounts should not be as powerful as root, take it out of the group.",
            severalMain =
                "If this group is the main group of an account that should not be as powerful as root, give it another main group, and see that it is no longer in this one.",
            sudo = "What it does with Docker or LXD then needs sudo.";
        var both = Yours(await See(carl, "anna"));
        Assert.Contains(severalLeave, both);
        Assert.Contains(severalMain, both);
        Assert.Equal(2, both.Split(sudo).Length);
        both = Yours(await See(carl + dora, ""));
        Assert.DoesNotContain("take it out", both);
        Assert.Contains(severalMain + " " + sudo, both);
    }

    // ---- what we say ----

    private static Visit Visit(Observation[] seen, Visit? before = null) =>
        NoteTests.VisitOf(
            seen,
            before?.Records.ToDictionary(r => r.FindingInfo.Uid),
            before is null ? Build.Earlier : Build.Now
        );

    private static string Yours(Visit visit) =>
        NoteTests.WithoutIds(CheckupTests.Section(NoteRenderer.Render(visit), "Yours to decide"));

    [Fact]
    public void WithLxdTheGroupIsAsGoodAsRoot() =>
        Assert.Contains(
            "The account anna is in the group lxd, which is as good as root. Members of that group can start a container that has the whole disk.",
            Yours(Visit(Build.InLxd(true, "anna")))
        );

    [Fact]
    public void WithoutLxdThereIsNothingToSay() => Assert.Empty(Visit(Build.InLxd(false, "anna", "ben")).Records);

    [Fact]
    public void WhenWeCannotTellWeSaySo()
    {
        Assert.Contains(
            "The account anna is in the group lxd, which is as good as root if LXD is there. We could not see whether it is. If so, members of that group can start a container that has the whole disk.",
            Yours(Visit(Build.InLxd(null, "anna")))
        );
        var both = Yours(Visit(Build.InLxd(null, "anna", "ben")));
        Assert.Contains("2 accounts are in the group lxd, which is as good as root if LXD is there: ", both);
        Assert.Contains(
            "We could not see whether it is. If so, members can start a container that has the whole disk.",
            both
        );
    }

    /// <summary>What a finding means is in its record, and there it is no firmer than in the note.</summary>
    [Fact]
    public void WhatItMeansSaysWhatWeCouldNotSee()
    {
        static string Means(bool? hasLxd, string rule) =>
            Assert
                .Single(Visit([.. Build.WebUser("www-data"), .. Build.InLxd(hasLxd, "www-data")]).Records, r =>
                    r.FindingInfo.Analytic.Uid == rule
                )
                .FindingInfo.Desc;

        Assert.Equal(
            "Where LXD is there, members of this group can start a container that has the whole disk, so they are as powerful as root. We could not see whether it is there.",
            Means(null, "R-PRIV-04")
        );
        Assert.Equal(
            "Where LXD is there, the part of the web server that talks to the internet has the rights of an admin. We could not see whether it is there.",
            Means(null, "R-PRIV-05")
        );
        Assert.Equal(
            "Members of this group can start a container that has the whole disk, so they are as powerful as root.",
            Means(true, "R-PRIV-04")
        );
        Assert.Equal(
            "The part of the web server that talks to the internet has the rights of an admin.",
            Means(true, "R-PRIV-05")
        );
    }

    /// <summary>What we know about Docker stays said, beside what we do not know about LXD.</summary>
    [Fact]
    public void DockerIsNotInDoubtBecauseOfLxd()
    {
        var yours = Yours(Visit(Build.InLxd(null, [("docker", ["anna"])], "anna")));
        Assert.Contains("The account anna is in the group docker, which is as good as root. Members", yours);
        Assert.Contains("The account anna is in the group lxd, which is as good as root if LXD is there.", yours);
        Assert.Contains(
            "The account anna is in the group docker, which is as good as root. Members",
            Yours(Visit(Build.InLxd(false, [("docker", ["anna"])], "anna")))
        );
    }

    /// <summary>The web server's account is measured the same way.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(null, true)]
    [InlineData(false, false)]
    public void TheAccountOfTheWebServer(bool? hasLxd, bool isFound)
    {
        var visit = Visit([.. Build.WebUser("www-data"), .. Build.InLxd(hasLxd, "www-data")]);
        var found = visit.Records.Where(r => r.FindingInfo.Analytic.Uid == "R-PRIV-05").ToList();
        Assert.Equal(isFound, found.Count == 1);
        Assert.Equal(
            isFound && hasLxd is null,
            NoteRenderer
                .Render(visit)
                .Contains(
                    "The web server works as www-data, an account in the group lxd. That is as good as root if LXD is there, and we could not see whether it is."
                )
        );
    }

    /// <summary>Another group that counts is not hidden behind lxd.</summary>
    [Fact]
    public void AnotherGroupOfTheWebServerIsStillFound() =>
        Assert.Contains(
            "The web server works as www-data, an account in the group sudo.",
            NoteRenderer.Render(
                Visit([.. Build.WebUser("www-data"), .. Build.InLxd(false, [("sudo", ["www-data"])], "www-data")])
            )
        );

    // ---- over several visits ----

    [Fact]
    public void AnOpenFindingGoesOnlyWhenWeSeeThatLxdIsNotThere()
    {
        var first = Visit(Build.InLxd(true, "anna"));
        var before = Assert.Single(first.Records);
        var unseen = Assert.Single(Visit(Build.InLxd(null, "anna"), first).Records);
        Assert.Equal(
            (before.FindingInfo.Uid, before.SeverityId, FindingRecord.StillThere),
            (unseen.FindingInfo.Uid, unseen.SeverityId, unseen.StatusId)
        );
        Assert.Equal(FindingRecord.Gone, Assert.Single(Visit(Build.InLxd(false, "anna"), first).Records).StatusId);
    }
}
