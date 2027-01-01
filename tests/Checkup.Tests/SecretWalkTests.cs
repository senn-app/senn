using System.Diagnostics;
using System.Text.RegularExpressions;
using Checkup.Probes;
using Checkup.Records;
using Checkup.Tests.Support;

namespace Checkup.Tests;

/// <summary>A folder can have more names than we have memory, and it is somebody else's. One of them must not end the visit.</summary>
public class SecretWalkTests
{
    private static async Task<(string[] Files, Gap[] Gaps)> Walk(TempTree tree, SecretWalk.Limits limits)
    {
        var env = new ProbeEnv(new FakeRunner([]), new FixedClock(), tree.Root, "/nonexistent.sock", null);
        var obs = await new HostBasics(limits).RunAsync(env, TestContext.Current.CancellationToken);
        return (
            [.. ((Basics)obs.Data!).SecretLikeFiles.Select(f => f.Path)],
            [.. obs.Gaps.Where(g => g.What.Contains("secret-like"))]
        );
    }

    private static FolderNames.Entry[] OnDisk(string folder) => [.. FolderNames.In(folder)];

    /// <summary>The made-up list for this one folder. The others are listed as they are.</summary>
    private static Func<string, IEnumerable<FolderNames.Entry>> For(
        string folder,
        Func<string, IEnumerable<FolderNames.Entry>> list
    ) => path => Path.GetFileName(path) == folder ? list(path) : OnDisk(path);

    [Fact]
    public async Task TheOrderOnTheDiskChangesNothing()
    {
        using var tree = new TempTree();
        for (var i = 0; i < 20; i++)
        {
            tree.Add($"srv/b/{i:00}.key");
        }

        Func<IEnumerable<FolderNames.Entry>, IEnumerable<FolderNames.Entry>>[] orders =
        [
            all => all.OrderBy(e => e.Name, StringComparer.Ordinal),
            all => all.OrderByDescending(e => e.Name, StringComparer.Ordinal),
            all => all.OrderBy(e => (e.Name[1], e.Name[0])),
        ];
        foreach (var order in orders)
        {
            var (files, gaps) = await Walk(tree, new(Entries: 10, List: For("b", path => order(OnDisk(path)))));
            // The folder b is the first of the ten.
            Assert.Equal(Enumerable.Range(0, 9).Select(i => $"/srv/b/{i:00}.key"), files);
            Assert.Equal(["file/srv/b/*"], Assert.Single(gaps).Subjects!);
        }
    }

    /// <summary>Each name takes a moment. So a walk that asks only now and then whether its time is over goes on for too long.</summary>
    [Fact]
    public async Task AFolderThatNeverEndsIsLeftWhenTheTimeIsOver()
    {
        using var tree = new TempTree();
        tree.Add("home/a/.env");
        tree.Add("srv/endless/.env");
        using var left = new ManualResetEventSlim();
        using var enough = new CancellationTokenSource();
        IEnumerable<FolderNames.Entry> Endless(string path)
        {
            try
            {
                yield return new(".env");
                for (var i = 0; !enough.IsCancellationRequested; i++)
                {
                    Thread.Sleep(10);
                    yield return new($"{i}");
                }
            }
            finally
            {
                left.Set();
            }
        }

        var clock = Stopwatch.StartNew();
        var (files, gaps) = await Walk(tree, new(Time: TimeSpan.FromMilliseconds(500), List: For("endless", Endless)));
        var took = clock.Elapsed;
        var isLeft = left.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await enough.CancelAsync();
        left.Wait(TestContext.Current.CancellationToken); // else it would still be running when the next test begins
        Assert.True(took < TimeSpan.FromSeconds(5), $"took {took}");
        Assert.True(isLeft, "it went on reading the folder");
        Assert.Equal(["/home/a/.env"], files); // nothing of a folder that we saw only in part
        var gap = Assert.Single(gaps);
        Assert.Equal(["file/srv/endless/*"], gap.Subjects!);
        Assert.StartsWith("we stopped in /srv/endless after ", gap.Why);
        Assert.EndsWith(" seconds", gap.Why);
    }

    /// <summary>We hold no more names than we look at. The others can go while we are still reading.</summary>
    [Fact]
    public async Task ANameThatWeWillNotLookAtIsLetGo()
    {
        const int early = 1_000,
            all = 300_000;
        using var tree = new TempTree();
        tree.Add("srv/big/x");
        var last = new List<WeakReference>();
        var held = -1;
        FolderNames.Entry SortsLast(int i)
        {
            var name = $"z{i}";
            last.Add(new WeakReference(name));
            return new(name);
        }
        IEnumerable<FolderNames.Entry> Big(string path)
        {
            for (var i = 0; i < early; i++)
            {
                yield return SortsLast(i);
            }

            for (var i = early; i < all; i++)
            {
                if (i == all / 2)
                {
                    GC.Collect();
                    held = last.Count(r => r.IsAlive);
                }

                yield return new($"a{i}");
            }
        }

        var (_, gaps) = await Walk(tree, new(Entries: 100, List: For("big", Big)));
        Assert.Equal(early, last.Count);
        Assert.InRange(held, 0, 1); // the last one can still lie on the stack
        Assert.Contains(gaps, g =>
            g.Subjects!.Contains("file/srv/big/*") && g.Why.StartsWith("we stopped in /srv/big after 100 files")
        );
    }

    [Theory]
    [InlineData(typeof(IOException), true)]
    [InlineData(typeof(UnauthorizedAccessException), true)]
    [InlineData(typeof(DirectoryNotFoundException), false)] // somebody deleted it while we read
    public async Task NothingIsTakenFromAFolderThatFailsOnTheWay(Type error, bool isSaid)
    {
        using var tree = new TempTree();
        tree.Add("home/a/.env");
        tree.Add("srv/half/.env");
        tree.Add("srv/half/below/.env");
        IEnumerable<FolderNames.Entry> Half(string path)
        {
            foreach (var entry in OnDisk(path))
            {
                yield return entry;
            }

            throw (Exception)Activator.CreateInstance(error)!;
        }

        var (files, gaps) = await Walk(tree, new(List: For("half", Half)));
        Assert.Equal(["/home/a/.env"], files);
        if (!isSaid)
        {
            Assert.Empty(gaps);
            return;
        }

        var gap = Assert.Single(gaps);
        Assert.Contains("it did not let us in", gap.Why);
        Assert.Equal(["file/srv/half/*"], gap.Subjects!);
    }

    [Theory]
    [InlineData(4, true)]
    [InlineData(5, false)]
    public async Task AFolderIsSeenWholeUpToTheLastOneWeMayLookAt(int inside, bool isWhole)
    {
        using var tree = new TempTree();
        for (var i = 0; i < inside; i++)
        {
            tree.Add($"srv/b/{i}.key");
        }

        var (files, gaps) = await Walk(tree, new(Entries: 5)); // the folder b, and four in it
        Assert.Equal(Enumerable.Range(0, 4).Select(i => $"/srv/b/{i}.key"), files);
        Assert.Equal(isWhole ? [] : ["file/srv/b/*"], gaps.SelectMany(g => g.Subjects!));
    }

    // ---- names that are not what they look like ----

    /// <summary>.NET cannot write such a name, so a shell does. It also takes the tree away again.</summary>
    private static void Shell(string folder, string script)
    {
        using var sh = Process.Start(new ProcessStartInfo("sh", ["-c", script]) { WorkingDirectory = folder })!;
        sh.WaitForExit();
        Assert.Equal(0, sh.ExitCode);
    }

    [Theory]
    [InlineData("n=$(printf 'M\\374ller'); mkdir $n; touch $n/.env", 1, "file/srv/M*ller")]
    [InlineData("touch $(printf 'M\\374ller.key')", 1, "file/srv/M*ller.key")]
    [InlineData("touch $(printf 'M\\374ller.jpg')", 0, null)]
    // Its name says nothing, and what it leads to would be lost without a word.
    [InlineData("mkdir ../far; touch ../far/.env; ln -s ../far $(printf 'M\\374ller')", 1, "file/srv/M*ller")]
    // Another one has the name that .NET shows, and would be looked at twice.
    [InlineData(
        "for n in $(printf 'M\\374ller') $(printf 'M\\357\\277\\275ller'); do mkdir $n; touch $n/.env; done",
        1,
        "file/srv/M*ller"
    )]
    public async Task ANameThatIsNotUtf8IsAGapOfItsOwn(string script, int count, string? subject)
    {
        using var tree = new TempTree();
        tree.Add("srv/a/.env");
        var srv = Path.Combine(tree.Root, "srv");
        Shell(srv, script);
        try
        {
            var (files, gaps) = await Walk(tree, new());
            Assert.Equal(files.Distinct(), files);
            Assert.Contains("/srv/a/.env", files);
            if (count == 0)
            {
                Assert.Empty(gaps);
                return;
            }

            var gap = Assert.Single(gaps);
            Assert.Equal("secret-like files in 1 folder or file whose name we cannot read", gap.What);
            Assert.Equal("its name is not valid UTF-8, and it is in /srv", gap.Why);
            Assert.Equal([subject!, subject + "/*"], gap.Subjects!);
        }
        finally
        {
            Shell(srv, "rm -r M*");
        }
    }

    /// <summary>Between the list and the look somebody took it away. That is no link.</summary>
    [Fact]
    public async Task WhatVanishesBeforeTheLookIsNoLink()
    {
        using var tree = new TempTree();
        tree.Add("srv/b/.env");
        FolderNames.Entry[] Vanishing(string path) => [.. OnDisk(path), new("gone"), new("gone.key", MayHold: false)];
        var (files, gaps) = await Walk(tree, new(List: For("b", Vanishing)));
        Assert.Equal(["/srv/b/.env"], files);
        Assert.Empty(gaps);
    }

    /// <summary>The names tell which of them we look at. The system is asked about these alone, however many others there are.</summary>
    [Fact]
    public async Task NobodyIsAskedAboutANameThatWeWillNotLookAt()
    {
        using var tree = new TempTree();
        for (var i = 0; i < 300; i++)
        {
            tree.Add($"srv/b/{i:000}.key");
        }

        var asked = new List<string>();
        var (files, _) = await Walk(tree, new(Entries: 40, Asked: asked.Add));
        Assert.Equal(39, files.Length);
        Assert.Equal(files, asked.Select(p => "/" + Path.GetRelativePath(tree.Root, p)).Where(p => p != "/srv/b"));
    }

    /// <summary>Who may read a folder and not enter it sees the names, and nothing else about them.</summary>
    [Fact]
    public async Task AFolderThatTellsOnlyItsNamesIsShut()
    {
        TempTree.NotAsRoot();
        using var tree = new TempTree();
        var folder = Path.GetDirectoryName(tree.Add("srv/b/.env"))!;
        tree.Add("srv/c/.env");
        File.SetUnixFileMode(folder, UnixFileMode.UserRead);
        var (files, gaps) = await Walk(tree, new());
        File.SetUnixFileMode(folder, Enter);
        Assert.Contains("/srv/c/.env", files);
        var gap = Assert.Single(gaps);
        Assert.Contains("did not let us in", gap.Why);
        Assert.Equal(["file/srv/b/*"], gap.Subjects!);
    }

    /// <summary>Ubuntu itself has one: /etc/xdg/systemd/user leads to /etc/systemd/user.</summary>
    [Theory]
    [InlineData("etc/xdg/user", "../systemd/user", false)]
    [InlineData("etc/xdg/user", "../../opt/twice", false)] // over a second link
    [InlineData("srv/live.key", "../etc/systemd/user/a.key", false)]
    [InlineData("srv/live.key", "../etc/systemd/user/plain", true)] // its own name says nothing, so nobody would see it there
    [InlineData("srv/code", "../opt/app/node_modules", true)] // there we do not look
    [InlineData("srv/data", "../data", true)]
    [InlineData("srv/data", "../opt/out", true)] // a link into /opt, and from there out again
    [InlineData("srv/data", "../opt/none", true)]
    public async Task ALinkToWhereWeLookAnywayHidesNothing(string link, string to, bool isSaid)
    {
        using var tree = new TempTree();
        tree.Add("etc/systemd/user/a.key");
        tree.Add("etc/systemd/user/plain");
        tree.Add("opt/app/node_modules/x");
        tree.Add("data/x");
        tree.Link("opt/twice", "../etc/systemd/user");
        tree.Link("opt/out", "../data");
        tree.Link(link, to);
        var subjects = (await Walk(tree, new())).Gaps.SelectMany(g => g.Subjects!).ToList();
        Assert.Equal(isSaid, subjects.Contains("file/" + link));
        Assert.Contains("file/opt/out", subjects);
        Assert.DoesNotContain("file/opt/twice", subjects);
    }

    // ---- one account cannot decide how much a visit writes ----

    private const UnixFileMode ForAll = (UnixFileMode)0b110_100_100,
        Enter = (UnixFileMode)0b111_101_101;

    /// <summary>Six signs in JSON for each one here, and as long as a name can be.</summary>
    private static string Long(int number) => new string('"', 240) + $"{number:00000}";

    private static void Everybody(TempTree tree, params string[] folders)
    {
        foreach (var folder in folders)
        {
            Directory.CreateDirectory(Path.Combine(tree.Root, folder));
            File.SetUnixFileMode(Path.Combine(tree.Root, folder), Enter);
        }
    }

    private static long Size(string folder) =>
        new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);

    [Fact]
    public async Task ManyFilesOfOneAccountDoNotMakeALargeVisit()
    {
        const int files = 5_000,
            others = 200;
        const long most = 6 << 20;
        using var tree = CheckupTests.FullTree();
        tree.Add("srv/app/.env", "", ForAll);
        Everybody(tree, "srv/app", "home", "home/eve");
        string Fill(int week)
        {
            var (inner, folders) = ($"home/eve/{week}", new List<string> { $"home/eve/{week}" });
            for (var i = 0; i < 3; i++)
            {
                folders.Add(inner = $"{inner}/{Long(i)}");
            }

            Everybody(tree, [.. folders]);
            for (var i = 0; i < files; i++)
            {
                tree.Add($"{inner}/{Long(i)}.key", "", ForAll);
            }

            return $"home/eve/{week}";
        }

        for (var i = 0; i < others; i++)
        {
            tree.Link($"home/eve/links/{Long(i)}", "/nonexistent/disk");
            Everybody(tree, $"home/eve/2/3/4/5/6/7/{Long(i)}");
            var shut = Path.Combine(tree.Root, $"home/eve/shut/{Long(i)}");
            Directory.CreateDirectory(shut);
            File.SetUnixFileMode(shut, UnixFileMode.None);
        }

        var folder = Fill(1);
        string? data = null;
        var open = new List<int>();
        try
        {
            for (var week = 1; week <= 4; week++)
            {
                var visit = await CheckupTests.Run(
                    CheckupTests.FullRunner(),
                    tree,
                    data: data,
                    at: FixedClock.Now.AddDays(7 * week)
                );
                Assert.Equal(0, visit.Code);
                data = visit.Data;
                var saved = new DirectoryInfo(Path.Combine(data, "visits")).GetDirectories().MaxBy(d => d.Name)!;
                Assert.InRange(Size(saved.FullName), 1, most);
                Assert.InRange(Size(Path.Combine(data, "records")), 1, week * most);
                Assert.Contains("/srv/app/.env can be read by every account", visit.Note);
                Assert.Contains("4950 more secret-like files in /home/eve", visit.Note);
                var store = new RecordStore(data);
                Assert.NotNull(store.LastAnswers());
                var found = store.LoadFindings(saved.Name)!.Where(f => f.Resources[0].Name.StartsWith("/home/eve/"));
                Assert.DoesNotContain(found, f => f.StatusId == FindingRecord.Gone);
                open.Add(found.Count());
                TestContext.Current.SendDiagnosticMessage(
                    $"week {week}: visit {Size(saved.FullName)}, records {Size(Path.Combine(data, "records"))}, open {open[^1]}"
                );

                Directory.Move(Path.Combine(tree.Root, folder), Path.Combine(tree.Root, $"away{week}"));
                tree.Link(folder, $"/nonexistent/{week}");
                folder = Fill(week + 1);
            }
        }
        finally
        {
            foreach (var shut in Directory.GetDirectories(Path.Combine(tree.Root, "home/eve/shut")))
            {
                File.SetUnixFileMode(shut, Enter); // else nobody could delete the tree
            }

            if (data is not null)
            {
                Directory.Delete(data, recursive: true);
            }
        }

        // The 50 of this week, and the first 50 that nobody could look at again.
        Assert.Equal([50, 100, 100, 100], open);
    }

    [Fact]
    public async Task WhoeverHasFewFilesIsNamedBesideWhoeverHasMany()
    {
        using var tree = new TempTree();
        Everybody(tree, "home", "home/anna", "home/eve", "srv");
        File.SetUnixFileMode(tree.Root, Enter);
        for (var i = 0; i < 60; i++)
        {
            tree.Add($"home/eve/a{i:00}.key", "", ForAll);
            tree.Add($"home/eve/b{i:00}.key");
        }

        tree.Add("home/anna/.env", "", ForAll);
        tree.Add("srv/z.key", "", ForAll);
        var (files, gaps) = await Walk(tree, new());
        Assert.Equal(
            [
                "/home/anna/.env",
                .. Enumerable.Range(0, 50).Select(i => $"/home/eve/a{i:00}.key"),
                .. Enumerable.Range(0, 50).Select(i => $"/home/eve/b{i:00}.key"),
                "/srv/z.key",
            ],
            files
        );
        var gap = Assert.Single(gaps);
        Assert.Equal("20 more secret-like files in /home/eve", gap.What);
        Assert.Contains("others can read 10 of them", gap.Why);
        Assert.Equal(["file/home/eve/*"], gap.Subjects!);
        Assert.Equal(100, gap.Except.Count);
        Assert.Equal(["R-SECRET-01"], gap.Rules);
    }

    /// <summary>One more file that sorts first pushes the last one out. It is still there, and nobody fixed it.</summary>
    [Fact]
    public async Task AFileThatIsNoLongerAmongTheNamedOnesIsNotGone()
    {
        using var tree = CheckupTests.FullTree();
        Everybody(tree, "home", "home/eve");
        for (var i = 0; i < 50; i++)
        {
            tree.Add($"home/eve/b{i:00}.key", "", ForAll);
        }

        using var one = await CheckupTests.Run(CheckupTests.FullRunner(), tree);
        Assert.DoesNotContain("more secret-like files", one.Note);
        tree.Add("home/eve/a.key", "", ForAll);
        File.Delete(Path.Combine(tree.Root, "home/eve/b07.key"));
        tree.Add("home/eve/a2.key", "", ForAll);
        using var two = await CheckupTests.Run(
            CheckupTests.FullRunner(),
            tree,
            data: one.Data,
            at: FixedClock.Now.AddHours(1)
        );
        Assert.Contains("1 more secret-like files in /home/eve", two.Note);
        Assert.DoesNotContain("Gone:", CheckupTests.Section(two.Note, "Since the last visit"));
        var last = new RecordStore(one.Data).Load().Values.Single(r => r.Resources[0].Name == "/home/eve/b49.key");
        Assert.Equal(FindingRecord.StillThere, last.StatusId);
        // We saw it, and only have no room for its name. So nobody is told that we could not look.
        Assert.Null(last.StatusDetail);
        Assert.Equal(FixedClock.Now.AddHours(1).ToUnixTimeMilliseconds(), last.FindingInfo.LastSeenTime);
        Assert.DoesNotContain("We could not check", two.Note);
    }

    [Theory]
    [InlineData(50)]
    [InlineData(51)]
    public async Task ManyLinksOfOnePlaceAreOneSubject(int count)
    {
        using var tree = new TempTree();
        tree.Link("srv/one", "/nonexistent/disk");
        for (var i = 0; i < count; i++)
        {
            tree.Link($"home/eve/{i:00}", "/nonexistent/disk");
        }

        var gap = Assert.Single((await Walk(tree, new())).Gaps);
        Assert.Contains($"behind {count + 1} links", gap.What);
        Assert.Equal(count == 50 ? 2 * 50 + 2 : 1 + 2, gap.Subjects!.Count);
        Assert.Equal(count == 51, gap.Subjects!.Contains("file/home/eve/*"));
        Assert.Contains("file/srv/one", gap.Subjects!);
    }

    /// <summary>Where a place has too many folders further down, their depth says which files we did not look at.</summary>
    [Fact]
    public async Task ManyFoldersFurtherDownCoverNothingThatWeLookedAt()
    {
        using var tree = new TempTree();
        for (var i = 0; i < 51; i++)
        {
            Directory.CreateDirectory(Path.Combine(tree.Root, $"home/eve/3/4/5/6/7/8/{i}"));
            Directory.CreateDirectory(Path.Combine(tree.Root, $"var/www/2/3/4/5/{i}"));
        }

        var gap = Assert.Single((await Walk(tree, new())).Gaps);
        bool Covers(string path) => gap.Subjects!.Any(s => NotChecked.Matches(s, "file" + path));
        Assert.Equal(2, gap.Subjects!.Count);
        Assert.True(Covers("/home/eve/3/4/5/6/7/8/0/.env"));
        Assert.True(Covers("/home/eve/3/4/5/6/7/8/0/1/.env"));
        Assert.True(Covers("/var/www/2/3/4/5/0/.env"));
        Assert.False(Covers("/home/eve/3/4/5/6/7/8/.env"));
        Assert.False(Covers("/home/eve/.env"));
        Assert.False(Covers("/home/anna/3/4/5/6/7/8/0/.env"));
        Assert.False(Covers("/var/www/2/3/4/5/.env"));
    }

    /// <summary>
    /// The first account has more folders than a visit looks at. What was looked at before the end is above those that wait,
    /// and whoever deletes a file there sees that it is gone.
    /// </summary>
    [Fact]
    public async Task ManyFoldersThatWaitKeepNoFindingFurtherUpOpen()
    {
        using var tree = CheckupTests.FullTree();
        Everybody(tree, "home", "home/eve");
        var file = tree.Add("home/eve/.env", "", ForAll);
        using var one = await CheckupTests.Run(CheckupTests.FullRunner(), tree);
        Assert.Contains("/home/eve/.env can be read by every account", one.Note);
        File.Delete(file);
        for (var i = 0; i < 600; i++)
        {
            tree.Add($"home/eve/{i:000}/deep/x");
        }

        using var two = await CheckupTests.Run(
            CheckupTests.FullRunner(),
            tree,
            data: one.Data,
            at: FixedClock.Now.AddDays(7),
            walk: new(Entries: 800)
        );
        Assert.Contains("we stopped in /home/eve/", two.Note);
        Assert.Contains("/home/eve/.env", CheckupTests.Section(two.Note, "Since the last visit"));
        var record = new RecordStore(one.Data).Load().Values.Single(r => r.Resources[0].Name == "/home/eve/.env");
        Assert.Equal(FindingRecord.Gone, record.StatusId);
        var gap = Assert.Single((await Walk(tree, new(Entries: 800))).Gaps);
        bool Covers(string path) => gap.Subjects!.Any(s => NotChecked.Matches(s, "file" + path));
        Assert.True(Covers("/home/eve/599/.env"));
        Assert.True(Covers("/home/eve/599/deep/.env"));
        Assert.InRange(gap.Subjects!.Count, 1, 50);
    }

    /// <summary>Each site under /srv can have an account of its own, and one of them must not push the file of another out.</summary>
    [Theory]
    [InlineData("srv")]
    [InlineData("opt")]
    [InlineData("var/www")]
    public async Task WhoeverHasASiteOfTheirOwnIsNamedToo(string start)
    {
        using var tree = new TempTree();
        World.Is(World.AsRoot());
        Everybody(tree, "", "var", start, $"{start}/a", $"{start}/shop");
        for (var i = 0; i < 51; i++)
        {
            tree.Add($"{start}/a/{i:00}.key", "", ForAll);
        }

        tree.Add($"{start}/shop/.env", "", ForAll);
        tree.Add($"{start}/z.key", "", ForAll);
        var (files, gaps) = await Walk(tree, new());
        Assert.Equal(52, files.Length);
        Assert.Contains($"/{start}/shop/.env", files);
        Assert.Contains($"/{start}/z.key", files);
        Assert.Equal($"1 more secret-like files in /{start}/a", Assert.Single(gaps).What);
    }

    /// <summary>Where anybody can make folders, a folder is no sign of another owner.</summary>
    [Fact]
    public async Task ManyFoldersOfOneAccountAreOnePlace()
    {
        using var tree = new TempTree();
        World.Is(World.AsRoot(Path.Combine(tree.Root, "srv"), "open to all"));
        Everybody(tree, "", "srv");
        for (var i = 0; i < 200; i++)
        {
            Everybody(tree, $"srv/{i:000}");
            for (var j = 0; j < 50; j++)
            {
                tree.Add($"srv/{i:000}/{j:00}.key", "", ForAll);
            }
        }

        var (files, gaps) = await Walk(tree, new());
        Assert.Equal(50, files.Length);
        Assert.Equal("9950 more secret-like files in /srv", Assert.Single(gaps).What);
    }

    [Theory]
    [InlineData("/home/eve/a/.env", "/home/eve")]
    [InlineData("/srv/a/b/.env", "/srv/a")]
    [InlineData("/srv/.env", "/srv")]
    [InlineData("/var/www/a/.env", "/var/www/a")]
    [InlineData("/opt/a/.env", "/opt")] // others can make folders there
    [InlineData("/etc/a/b/.env", "/etc")]
    public void EachPlaceHasAName(string path, string place) =>
        Assert.Equal(place, SecretWalk.PlaceOf(path, new HashSet<string> { "/srv", "/var/www" }));

    /// <summary>One account can use up what a visit looks at. Then the note says whose folders it did not get to.</summary>
    [Theory]
    [InlineData(2, "secret-like files in some folders of /home/aaa and /home/b0")]
    [InlineData(3, "secret-like files in some folders of /home/aaa, /home/b0 and /home/b1")]
    [InlineData(7, "secret-like files in some folders of /home/aaa, /home/b0, /home/b1 and 4 more")]
    public async Task TheNoteSaysWhoseFoldersAreMissing(int homes, string what)
    {
        using var tree = new TempTree();
        for (var i = 0; i < 100; i++)
        {
            tree.Add($"home/aaa/many/{i}");
        }

        for (var i = 1; i < homes; i++)
        {
            tree.Add($"home/b{i - 1}/app/.env");
        }

        var (files, gaps) = await Walk(tree, new(Entries: 60));
        Assert.Empty(files);
        var gap = Assert.Single(gaps, g => g.Why.StartsWith("we stopped"));
        Assert.Equal(what, gap.What);
        Assert.Equal(
            "we stopped in /home/aaa/many after 60 files and folders, which is the most that one visit looks at",
            gap.Why
        );
        Assert.Contains("file/home/b0/app/*", gap.Subjects!);
    }

    /// <summary>
    /// The first line says how many there are, and not how many of them have a finding. A weekly note says what is new, and of
    /// those without a finding nobody knows that.
    /// </summary>
    [Fact]
    public async Task TheLineSaysHowManyThereReallyAre()
    {
        static (string Count, int Shown, int More) Line(string note)
        {
            var line = Regex.Match(
                note,
                "((?:At least )?[0-9]+) files that by their names hold secrets can be read by more accounts than their owner: (.*) and ([0-9]+) more"
            );
            Assert.True(line.Success, note);
            return (line.Groups[1].Value, line.Groups[2].Value.Split(", ").Length, int.Parse(line.Groups[3].Value));
        }
        using var server = new MadeUpServer();
        Everybody(server.Tree, "", "home", "home/eve");
        await server.Weekly();
        int Open() =>
            new RecordStore(server.Data)
                .Load()
                .Values.Count(r => r.FindingInfo.Analytic.Uid == SecretWalk.Rule && r.StatusId != FindingRecord.Gone);
        var before = Open();
        for (var i = 0; i < 70; i++)
        {
            server.Tree.Add($"home/eve/a{i:00}.key", "", ForAll);
        }

        var weekly = Line(await server.Weekly());
        Assert.Equal(("At least 50", 50), (weekly.Count, weekly.Shown + weekly.More));
        var full = Line(await server.Visit());
        Assert.Equal(before + 50, Open());
        Assert.Equal(($"{before + 70}", before + 70), (full.Count, full.Shown + full.More));

        // One that is named no more has its finding still, and is not counted twice.
        server.Tree.Add("home/eve/0.key", "", ForAll);
        full = Line(await server.Visit());
        Assert.Equal(before + 51, Open());
        Assert.Equal(($"{before + 71}", before + 71), (full.Count, full.Shown + full.More));
    }

    // ---- whoever does what the note says ----

    private const UnixFileMode Closed = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private static string OnServer(MadeUpServer server, string folder, int i) =>
        Path.Combine(server.Tree.Root, folder, $"{i:000}.key");

    private static void Open(MadeUpServer server, string folder, int count)
    {
        Everybody(server.Tree, folder);
        for (var i = 0; i < count; i++)
        {
            server.Tree.Add($"{folder}/{i:000}.key", "", ForAll);
        }
    }

    /// <summary>The number in the first line. The made-up server has one such file of its own, and it is not counted here.</summary>
    private static int OthersIn(string note)
    {
        var line = Regex.Match(note, "([0-9]+) files that by their names hold secrets can be read by more accounts");
        Assert.True(line.Success || note.Contains("/srv/shop/.env"), note);
        return line.Success ? int.Parse(line.Groups[1].Value) - 1 : 0;
    }

    private static List<FindingRecord> Under(MadeUpServer server, string folder) =>
        [
            .. new RecordStore(server.Data)
                .Load()
                .Values.Where(r =>
                    r.FindingInfo.Analytic.Uid == SecretWalk.Rule
                    && r.StatusId != FindingRecord.Gone
                    && r.Resources[0].Name.StartsWith($"/{folder}/", StringComparison.Ordinal)
                ),
        ];

    /// <summary>There are more of them than we name. What was done counts all the same, on the next visit and on each one after.</summary>
    [Theory]
    [InlineData(true, 50, 100, 150, 200)]
    [InlineData(false, 50, 100, 150, 200)]
    [InlineData(true, 200)]
    [InlineData(false, 100)]
    [InlineData(false, 200)]
    public async Task WhatIsDoneCountsAsDone(bool delete, params int[] afterEach)
    {
        const string Eve = "home/eve";
        using var server = new MadeUpServer();
        Everybody(server.Tree, "", "home");
        Open(server, Eve, 200);
        Assert.Equal(200, OthersIn(await server.Visit()));
        Assert.Equal(50, Under(server, Eve).Count);
        var before = 0;
        foreach (var done in afterEach.Append(afterEach[^1])) // and once more, when nothing was done since
        {
            for (var i = before; i < done; i++)
            {
                if (delete)
                {
                    File.Delete(OnServer(server, Eve, i));
                }
                else
                {
                    File.SetUnixFileMode(OnServer(server, Eve, i), Closed);
                }
            }

            before = done;
            var note = await server.Visit();
            Assert.Equal(200 - done, OthersIn(note));
            Assert.Equal(
                Enumerable.Range(done, Math.Min(50, 200 - done)).Select(i => $"/{Eve}/{i:000}.key"),
                Under(server, Eve).Select(r => r.Resources[0].Name).Order(StringComparer.Ordinal)
            );
            var isNoneOpen = !delete && done >= 150;
            Assert.Equal(isNoneOpen, note.Contains("others can read none of them"));
            Assert.DoesNotContain("others can read 0 of them", note);
        }
    }

    /// <summary>The visit stops at its limit and does not come to the folder. Whatever was done there, nobody has seen it.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WhatNobodyLookedAtIsNotDone(bool delete)
    {
        const string Eve = "home/eve",
            Keys = "home/eve/0";
        using var server = new MadeUpServer();
        Everybody(server.Tree, "", "home");
        Open(server, Eve, 60);
        Open(server, Keys, 200);
        Assert.Equal(260, OthersIn(await server.Visit()));
        var named = Under(server, Eve).Select(r => r.FindingInfo.Uid).ToHashSet();
        Assert.Equal((50, 50), (named.Count, Under(server, Keys).Count));
        for (var i = 0; i < 100; i++)
        {
            if (delete)
            {
                File.Delete(OnServer(server, Keys, i));
            }
            else
            {
                File.SetUnixFileMode(OnServer(server, Keys, i), Closed);
            }
        }

        // As many as there are in the folders where it starts, and in the one of eve. It does not look into the one with the keys.
        var entries = new[] { "home", "srv", "opt", "etc", "var/www", Eve }
            .Select(f => Path.Combine(server.Tree.Root, f))
            .Where(Directory.Exists)
            .Sum(f => Directory.GetFileSystemEntries(f).Length);
        var stopped = await server.Visit(walk: new(Entries: entries));
        Assert.Contains("which is the most that one visit looks at", stopped);
        Assert.Contains("10 more secret-like files in /home/eve", stopped);
        Assert.Equal(60 + 50, OthersIn(stopped));
        Assert.Superset(named, Under(server, Eve).Select(r => r.FindingInfo.Uid).ToHashSet());

        Assert.Equal(160, OthersIn(await server.Visit()));
        Assert.DoesNotContain(Under(server, Eve), r => named.Contains(r.FindingInfo.Uid));
    }

    /// <summary>A file that is only counted now keeps its answer, until it is closed. It is no question, so the first line leaves it out.</summary>
    [Fact]
    public async Task AnAnswerForAFileThatIsOnlyCountedHolds()
    {
        const string Eve = "home/eve";
        using var server = new MadeUpServer();
        Everybody(server.Tree, "", "home");
        Open(server, Eve, 70);
        await server.Visit();
        var last = Under(server, Eve).Single(r => r.Resources[0].Name.EndsWith("/049.key")).FindingInfo.Uid;
        await server.Answer(last, "intended");
        server.Tree.Add($"{Eve}/0.key", "", ForAll);
        for (var visit = 0; visit < 2; visit++)
        {
            Assert.Equal(70, OthersIn(await server.Visit()));
            Assert.Equal(FindingRecord.Answered, server.Record(last).StatusId);
            Assert.NotNull(server.Record(last).Unmapped.Ours.Answer);
        }

        File.SetUnixFileMode(OnServer(server, Eve, 49), Closed);
        Assert.Equal(70, OthersIn(await server.Visit()));
        Assert.Equal(FindingRecord.Gone, server.Record(last).StatusId);
    }

    /// <summary>
    /// Whoever makes 60 new files each week pushes the old ones out of the names. We see all of them, so the note does not
    /// say that we could not look, and a visit still carries only 50 of them.
    /// </summary>
    [Fact]
    public async Task OldOnesThatWeStillSeeDoNotAddUp()
    {
        const string Eve = "home/eve";
        using var server = new MadeUpServer();
        Everybody(server.Tree, "", "home");
        var store = new RecordStore(server.Data);
        for (var week = 1; week <= 4; week++)
        {
            Everybody(server.Tree, Eve);
            for (var i = 0; i < 60; i++)
            {
                server.Tree.Add($"{Eve}/{9 - week}{i:00}.key", "", ForAll);
            }

            var note = await server.Visit();
            Assert.Equal(60 * week, OthersIn(note));
            Assert.DoesNotContain("We could not check", note);
            Assert.DoesNotContain("on an earlier visit", note);
            var last = new DirectoryInfo(Path.Combine(server.Data, "visits")).GetDirectories().MaxBy(d => d.Name)!;
            var carried = store.LoadFindings(last.Name)!.Count(f => f.Resources[0].Name.StartsWith($"/{Eve}/"));
            Assert.Equal(week == 1 ? 50 : 100, carried);
        }
    }
}
