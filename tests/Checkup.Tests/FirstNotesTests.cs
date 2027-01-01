using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Checkup.Answers;
using Checkup.Notes;
using Checkup.Probes;
using Checkup.Reach;
using Checkup.Records;
using Checkup.Redact;
using Checkup.Rules;
using Checkup.Run;
using Checkup.Tests.Support;

namespace Checkup.Tests;

/// <summary>Cases that went wrong once. Everything in here is made up.</summary>
public partial class FirstNotesTests
{
    private const string Yours = "Yours to decide",
        Blind = "What we could not see",
        New = "New since the last weekly note",
        Changed = "Changed or worse since the last weekly note";
    private const string Port = MadeUpServer.Port;
    private static readonly WeeklyMark LastWeek = new(Build.Earlier, "before");

    private static string Full(params Observation[] seen) => NoteRenderer.Render(NoteTests.VisitOf(seen));

    private static Visit VisitOf(IEnumerable<FindingRecord> records, params Observation[] seen) =>
        new(
            "v",
            "testhost",
            Build.Now,
            false,
            seen,
            [.. records.Where(r => r.StatusId != FindingRecord.Gone)],
            [],
            new ReachMap([], [], []),
            "",
            default
        );

    private static string Weekly(IReadOnlyList<FindingRecord> records, WeeklyMark? last, params Observation[] seen) =>
        WeeklyRenderer.Render(VisitOf(records, seen), records, last);

    private static FindingRecord Old(FindingRecord r) =>
        r with
        {
            FindingInfo = r.FindingInfo with { FirstSeenTime = Build.Earlier.AddDays(-1).ToUnixTimeMilliseconds() },
        };

    private static string[] BlindLines(string note) =>
        [.. CheckupTests.Section(note, Blind).Split("\n\nAnswers of yours")[0].Split('\n')[1..].Where(l => l != "")];

    // ---- an answer is always saved in a form we can read ----

    public static TheoryData<string> Secrets =>
        [
            "password=hunter2secret",
            "--token abcdefgh1234",
            "https://anna:geheim1@example.org/x",
            "\"api_key\": \"abcd1234efgh\"",
            "Authorization: Basic YW5uYTpnZWhlaW0=",
        ];

    [Theory, MemberData(nameof(Secrets))]
    public async Task AReasonWithASecretAtTheCutIsSavedSoThatWeCanReadIt(string secret)
    {
        using var server = new MadeUpServer();
        await server.Visit();
        var words = string.Concat(Enumerable.Repeat("because ", 40));
        for (var before = 150; before <= 202; before++)
        {
            var said = await AnswerCommandTests.Cli(
                server.Data,
                server.At,
                "answer",
                Port,
                "intended",
                "--why",
                words[..before].TrimEnd() + " " + secret + " and then some more words"
            );
            Assert.Equal(0, said.Code);
            var store = new RecordStore(server.Data);
            var why = store.LoadReplies()[Port].Why!;
            Assert.Equal(0, store.DamagedReplies);
            Assert.InRange(why.Length, 100, 200);
            Assert.Equal(why, Scrubber.Scrub(why).Text);
            Assert.Contains("We did not keep your reason whole. What we kept: " + why, said.Out);
        }
        Assert.DoesNotContain("9100", CheckupTests.Section(await server.Visit(), Yours));
    }

    [Fact]
    public async Task TheReplySaysWhenAReasonIsNotKeptWhole()
    {
        using var server = new MadeUpServer();
        await server.Visit();
        async Task<string> Say(string why) =>
            (await AnswerCommandTests.Cli(server.Data, server.At, "answer", Port, "intended", "--why", why)).Out;
        Assert.DoesNotContain("reason", await Say("the monitoring asks it"));
        Assert.Contains("What we kept: it has password=[removed]", await Say("it has password=hunter2secret"));
        Assert.Contains("so we kept none", await Say("\u200B"));
        Assert.Contains("not keep your reason whole", await Say(new string('y', 500)));
        Assert.Single(new RecordStore(server.Data).LoadReplies());
    }

    /// <summary>A fact is scrubbed when it is made and again when it is written. Both must give the same, or it "changes" by being saved.</summary>
    [Fact]
    public void AFactThatWasCutStaysTheSameWhenItIsWritten()
    {
        for (var before = 170; before <= 200; before++)
        {
            var fact = Evidence
                .Of(
                    "docker",
                    Sight.Seen,
                    Build.Now,
                    ("image", new string('x', before) + " password=hunter2secret and more")
                )
                .Facts["image"];
            Assert.Equal(fact, Scrubber.Scrub(fact).Text);
            Assert.InRange(fact.Length, 80, 200);
        }
    }

    // ---- headings ----

    [Fact]
    public async Task AChangeThatIsNotWorseHasAHeadingThatFits()
    {
        using var server = new MadeUpServer();
        await server.Weekly();
        var note = await server.Weekly(MadeUpServer.AnotherProgram("nc"));
        Assert.Contains("Then: node_exporter. Now: nc.", CheckupTests.Section(note, Changed));
        Assert.DoesNotContain("## Worse since", note);
    }

    [Fact]
    public async Task OnlyALaterNoteSaysStill()
    {
        using var server = new MadeUpServer();
        Assert.Contains("\n## Yours to decide\n", await server.Weekly());
        Assert.Contains("\n## Still yours to decide\n", await server.Weekly());
        File.WriteAllText(Path.Combine(server.Data, "weekly/last.json"), "{");
        Assert.Contains("\n## Still yours to decide\n", await server.Weekly()); // there was one, and we cannot read where it stood
    }

    // ---- the reply is true for the rule and for its state ----

    private const string Never = "We do not ask again about this one";

    private static readonly (string Name, Observation[] Seen, string Rule, string[] Says, string[] Not)[] Replies =
    [
        (
            "disk 85",
            Build.Basics(disks: [new("/", "ext4", 100, 85)]),
            "R-HOUSE-01",
            ["more severe", "91, 95 or 100 % full"],
            [Never]
        ),
        (
            "disk 97",
            Build.Basics(disks: [new("/", "ext4", 100, 97)]),
            "R-HOUSE-01",
            ["it is 100 % full"],
            ["91", "95", "severe", Never]
        ),
        ("disk 100", Build.Basics(disks: [new("/", "ext4", 100, 100)]), "R-HOUSE-01", [Never], ["unless"]),
        ("12 updates", Build.Updates(12, 12), "R-UPD-01", ["the security updates reach 50 or 200"], ["10", "severe"]),
        ("250 updates", Build.Updates(250, 250), "R-UPD-01", [Never], ["unless", "200"]),
        (
            "certificate, 15 days",
            Build.Web(Build.Cert(TimeSpan.FromDays(15))),
            "R-EXP-01",
            ["more severe", "it has ended"],
            []
        ),
        ("certificate, 3 days", Build.Web(Build.Cert(TimeSpan.FromDays(3))), "R-EXP-01", ["it has ended"], ["severe"]),
        ("certificate, ended", Build.Web(Build.Cert(TimeSpan.FromDays(-3))), "R-EXP-01", [Never], ["it has ended"]),
        (
            "cluster's certificate, ended",
            Build.Web(Build.CertOn(":6443", TimeSpan.FromDays(-3), "CN=k3s")),
            "R-EXP-02",
            [Never],
            ["it has ended", "severe"]
        ),
        ("set to run as root", Build.Docker(Build.Container("queue", user: "root")), "R-PRIV-02", [Never], ["unless"]),
        (
            "a known program",
            [
                Build.Seen(
                    "host.listeners",
                    new Listeners([new Listener("tcp", "0.0.0.0", 9100, "", "node_exporter", 0)], true)
                ),
            ],
            "R-REACH-02",
            ["another program"],
            ["severe"]
        ),
        (
            "a program nobody can name",
            Build.Listeners(("tcp", "0.0.0.0", 9100)),
            "R-REACH-02",
            ["we see which program listens there"],
            ["another program"]
        ),
        (
            "published everywhere",
            Build.Docker(Build.Container(published: [new("0.0.0.0", 5432, 5432, "tcp")])),
            "R-REACH-03",
            ["another image"],
            ["address"]
        ),
        (
            "published on one address",
            Build.Docker(Build.Container(published: [new("203.0.113.9", 3000, 3000, "tcp")])),
            "R-REACH-03",
            ["another address", "more severe"],
            []
        ),
        (
            "restarts in Docker",
            Build.Docker(Build.Container(restarts: 120)),
            "R-QUIET-02",
            ["its restarts reach 1000"],
            ["crash", "image", "100,"]
        ),
        (
            "restarts in the cluster",
            Build.Kube(Build.Workload(Build.KContainer(probes: true, restarts: 1200))),
            "R-QUIET-02",
            ["starts to crash"],
            ["1000"]
        ),
        (
            "secret for a group",
            Build.Basics(files: [Build.File("/srv/.env", (UnixFileMode)0b110_100_000, group: true)]),
            "R-SECRET-01",
            ["more severe"],
            []
        ),
        (
            "secret for everyone",
            Build.Basics(files: [Build.File("/srv/.env", (UnixFileMode)0b110_100_100, everyone: true)]),
            "R-SECRET-01",
            ["another owner"],
            ["severe"]
        ),
        (
            "flux paused",
            Build.Kube(s => s with { Flux = [new("flux-system", "kustomization", "shop", false, true, "")] }),
            "R-QUIET-01",
            ["not ready"],
            ["or back"]
        ),
    ];

    public static TheoryData<string> ReplyNames => [.. Replies.Select(r => r.Name)];

    private static async Task<string> Asks(Observation[] seen, string rule)
    {
        using var data = new TempTree();
        var record = Checker.Run(seen, Build.Now).Found.First(f => f.FindingInfo.Analytic.Uid == rule);
        new RecordStore(data.Root).SaveVisit(Build.Visit("one", record));
        var said = await AnswerCommandTests.Cli(data.Root, Build.Now, "answer", record.FindingInfo.Uid, "intended");
        Assert.Equal(0, said.Code);
        return Assert.Single(said.Out.Split('\n'), l => l.StartsWith("We do not ask again"));
    }

    [Theory, MemberData(nameof(ReplyNames))]
    public async Task TheReplyNamesOnlyWhatIsStillAhead(string name)
    {
        var (_, seen, rule, says, not) = Replies.Single(r => r.Name == name);
        var asks = await Asks(seen, rule);
        Assert.All(says, s => Assert.Contains(s, asks));
        Assert.All(not, s => Assert.DoesNotContain(s, asks));
    }

    /// <summary>What does bring a finding back was never answered with "we do not ask again".</summary>
    [Theory, MemberData(nameof(ChangesTests.Names), MemberType = typeof(ChangesTests))]
    public async Task WhatComesBackWasSaidToComeBack(string name)
    {
        var (_, rule, then, _, asked) = ChangesTests.Rows.Single(r => r.Name == name);
        if (asked)
        {
            Assert.Contains("unless", await Asks(then, rule));
        }
    }

    /// <summary>"It gets more severe" is said for the rules whose findings can, and for no other.</summary>
    [Fact]
    public void OnlyRulesWhoseSeverityMovesSayThatItMay()
    {
        var seen = RuleTests
            .All.Select(c => c.Seen)
            .Concat(ChangesTests.Rows.SelectMany(r => new[] { r.Then, r.Now }))
            .SelectMany(o => Checker.Run(o, Build.Now).Found)
            .Where(f => f.Unmapped.Ours.Proposal is not null || f.FindingInfo.Analytic.Uid != "R-REACH-02") // the network's own ports are low and stay low
            .ToLookup(f => f.FindingInfo.Analytic.Uid, f => f.SeverityId);
        Assert.All(RuleTable.All, r =>
            Assert.Equal(seen[r.Id].Distinct().Count() > 1 ? seen[r.Id].Max() : 0, r.Counts.Worst)
        );
    }

    [Fact]
    public void WhenTheNewAnswerCannotBeWrittenTheOldOneComesBack()
    {
        using var data = new TempTree();
        var record = Build.Record("R-REACH-02", "x", "host.listeners");
        Reply Say(ReplyValue value) =>
            new(record.FindingInfo.Uid, value, Build.Now, null, "R-REACH-02", "x", Seen.Of(record));
        new RecordStore(data.Root).SaveReply(Say(ReplyValue.Intended));
        var breaks = new RecordStore(data.Root, beforeMove: _ => throw new IOException("disk full"));
        Assert.Throws<IOException>(() => breaks.SaveReply(Say(ReplyValue.Wrong)));
        Assert.Equal(ReplyValue.Intended, Assert.Single(new RecordStore(data.Root).LoadReplies()).Value.Value);
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(data.Root, "answers/past")));
    }

    [Fact]
    public void WhatIsBetterIsNotUnderChangedOrWorse()
    {
        var (off, late) = (
            Checker.Run(Build.Updates(auto: false), Build.Now).Found,
            Checker.Run(Build.Updates(lastRun: TimeSpan.FromDays(9)), Build.Now).Found
        );
        string Note(IReadOnlyList<FindingRecord> then, IReadOnlyList<FindingRecord> now) =>
            WeeklyRenderer.Render(VisitOf(now.Select(Old)), [.. now.Select(Old)], LastWeek, then: then);
        Assert.DoesNotContain(Changed, Note(off, late));
        Assert.Contains("Then: switched on. Now: switched off.", CheckupTests.Section(Note(late, off), Changed));
    }

    [Fact]
    public void ANameUnderChangedOrWorseStaysPlain()
    {
        FindingRecord Secret(bool everyone) =>
            Old(
                Checker
                    .Run(
                        Build.Basics(
                            files:
                            [
                                Build.File(
                                    "/srv/<img src=x>](http://evil.example)",
                                    (UnixFileMode)0b110_100_000,
                                    group: true,
                                    everyone: everyone
                                ),
                            ]
                        ),
                        Build.Now
                    )
                    .Found.Single()
            );
        var section = CheckupTests.Section(
            WeeklyRenderer.Render(VisitOf([Secret(true)]), [Secret(true)], LastWeek, then: [Secret(false)]),
            Changed
        );
        Assert.All(["<img", "](http", "http://evil"], bad => Assert.DoesNotContain(bad, section));
    }

    // ---- small notes. The rows are in ChangesTests ----

    [Fact]
    public void ALongListSaysWhatIsNewInIt()
    {
        var (then, now) = (
            ChangesTests.HostPorts("", ChangesTests.DataPorts[..16]),
            ChangesTests.HostPorts("", ChangesTests.DataPorts)
        );
        var (was, isNow) = (
            Checker.Run(then, Build.Now).Found.Single(f => f.FindingInfo.Analytic.Uid == "R-REACH-04"),
            Checker.Run(now, Build.Now).Found.Single(f => f.FindingInfo.Analytic.Uid == "R-REACH-04")
        );
        var said = NoteRenderer.ThenAndNow(
            isNow,
            Changes.Between("R-REACH-04", Seen.Of(was).Facts, Seen.Of(isNow).Facts)
        );
        Assert.Contains(ChangesTests.DataPorts[^1].ToString(), said[said.IndexOf("Now:", StringComparison.Ordinal)..]);
        Assert.Contains("16", said);
        Assert.Contains("17", said);
    }

    // ---- records of another version ----

    public static TheoryData<string, string> OtherVersions =>
        new()
        {
            { "\"senn.record/v0\"", "\"senn.record/v1\"" },
            { "\"senn.record/v0\"", "\"something.else/v9\"" },
            { "\"senn.record/v0\"", "\"\"" },
            { "\"senn\": {", "\"other\": {" },
        };

    [Theory, MemberData(nameof(OtherVersions))]
    public async Task ARecordOfAnotherVersionIsLeftAloneAndSaid(string ours, string theirs)
    {
        using var server = new MadeUpServer();
        await server.Visit();
        await server.Answer(Port, "intended");
        var file = Path.Combine(server.Data, "records", Port + ".json");
        var text = File.ReadAllText(file)
            .Replace(ours, theirs)
            .Replace("senn.record/v0", ours.StartsWith("\"senn\"") ? "other.record/v0" : "senn.record/v0");
        Assert.Contains(theirs, text);
        File.WriteAllText(file, text);
        for (var i = 0; i < 2; i++)
        {
            var blind = CheckupTests.Section(await server.Visit(), Blind);
            Assert.Contains("from another version", blind);
            Assert.Contains("1", blind.Split('\n').Single(l => l.Contains("from another version")));
            Assert.Contains("not damaged", blind);
            Assert.DoesNotContain("could not be read", blind);
            Assert.Equal(text, File.ReadAllText(file));
        }
        const string way =
            "This happens when an older Senn runs after a newer one. If you want them to count again, use the newer one.";
        Assert.Contains(way, CheckupTests.Section(await server.Visit(), Blind));
        Assert.Contains(way, CheckupTests.Section(await server.Weekly(), Blind));
        var listed = await AnswerCommandTests.Cli(server.Data, server.At, "answers");
        Assert.Equal(0, listed.Code);
        var line = Assert.Single(listed.Out.TrimEnd().Split('\n'), l => l.StartsWith(Port));
        Assert.Contains("the record is from another version", line);
        Assert.DoesNotContain("no record", line);
        Assert.Contains(way, listed.Out);
        await server.Visit(MadeUpServer.NoPort()); // the finding is gone, and the file is still not ours
        Assert.Equal(text, File.ReadAllText(file));
        Assert.True(File.Exists(Path.Combine(server.Data, "answers", Port + ".json")));
        Assert.False(Directory.Exists(Path.Combine(server.Data, "answers/past")));
        var again = await AnswerCommandTests.Cli(server.Data, server.At, "answer", Port, "wrong");
        Assert.Equal(2, again.Code);
        Assert.Contains("another version", again.Errors);
        Assert.Contains(way, again.Errors);
    }

    [Fact]
    public async Task WithoutSuchARecordNobodySpeaksOfAnOlderOne()
    {
        using var server = new MadeUpServer();
        await server.Visit();
        await server.Answer(Port, "intended");
        Assert.DoesNotContain("older Senn", (await AnswerCommandTests.Cli(server.Data, server.At, "answers")).Out);
        File.Delete(Path.Combine(server.Data, "records", Port + ".json"));
        Assert.Contains("no record", (await AnswerCommandTests.Cli(server.Data, server.At, "answers")).Out);
    }

    // ---- we only looked ----

    [Fact]
    public async Task TheNoteAndTheHelpSayThatWeOnlyLooked()
    {
        var one = Build.Seen("host.listeners", new Listeners([], false));
        Assert.Contains("\nWe looked at 1 area of this server. We only looked.\n", Full(one));
        Assert.Contains(
            "\nWe looked at 2 areas of this server. We only looked.\n",
            Full([one, .. Build.Updates(total: 12, security: 12)])
        );
        using var errors = new StringWriter();
        Assert.Equal(
            2,
            await Program.RunAsync(
                ["help"],
                TextWriter.Null,
                errors,
                (_, _) => new FakeRunner([]),
                new FixedClock(),
                [],
                TestContext.Current.CancellationToken
            )
        );
        Assert.StartsWith("Senn: looks at a server and writes down what it saw. It only looks.\n", errors.ToString());
    }

    // ---- the front page ----

    [Fact]
    public void TheFrontPageStartsWithTheOwnersLine()
    {
        var readme = File.ReadAllText(Path.Combine(ChangesTests.Repo(), "README.md"));
        Assert.StartsWith(
            "# Senn\n\n**A free checkup for your Linux server**\n\nSenn is a small program for the server your apps run on. You run it, and it tells you which system updates are waiting, which ports are open and what it couldn't check. It only looks, it doesn't fix anything yet.\n",
            readme
        );
        Assert.Contains(
            "looks-after.png)\n\nThe dashed arrow doesn't exist yet.\n\nAbout the name: in Swiss German, a Senn spends the summer on the alp looking after other people's cows. Here, your apps are the \"herd\".\n",
            readme
        );
        Assert.DoesNotContain("You deploy", readme);
        Assert.Contains("\nLater, Senn should also fix things, but only what you allow.", readme);
        Assert.Contains(
            "\n- Senn itself writes only its own files, and it restarts, deletes and pulls nothing. Some programs that it starts or asks write to files of their own, as they do whenever somebody uses them.",
            File.ReadAllText(Path.Combine(ChangesTests.Repo(), "docs/what-it-never-does.md"))
        );
        // The front page makes the same promise, sign for sign.
        Assert.Contains(
            "\n\nSenn itself writes only its own files, and it restarts, deletes and pulls nothing. Some programs that it starts or asks write to files of their own, as they do whenever somebody uses them. There is a short list of [what it never does]",
            readme
        );
        Assert.DoesNotContain("OWNER", readme);
        // The two sketches, and no badges.
        Assert.Equal(2, Regex.Count(readme, @"!\[|<img", RegexOptions.IgnoreCase));
        Assert.Equal(
            ["docs/sketches/looks-after.png", "docs/sketches/dimmer.png"],
            Regex.Matches(readme, @"!\[[^\]]*\]\(([^)]+)\)").Select(m => m.Groups[1].Value)
        );
        var headings = readme
            .Split('\n')
            .Where(l => l.StartsWith("## ") || l.StartsWith("### "))
            .Select(l => "#" + l.TrimStart('#', ' ').ToLowerInvariant().Replace(' ', '-'))
            .ToArray();
        // However a link is written, and also when it goes the long way over our own page on GitHub.
        var targets = Regex
            .Matches(
                readme,
                @"\]\(\s*<?([^)\s>]+)|^ {0,3}\[[^\]]+\]:\s*<?([^\s>]+)|(?:href|src)=[""']([^""']+)",
                RegexOptions.Multiline
            )
            .Select(m => m.Groups.Values.Skip(1).First(g => g.Success).Value)
            .Select(t => Regex.Replace(t, "^https://github.com/senn-app/senn/(blob|tree|raw)/[^/]+/", ""))
            .Where(t => !t.StartsWith("https://"))
            .ToArray();
        Assert.NotEmpty(targets);
        Assert.All(targets, t =>
            Assert.True(
                t.StartsWith('#') ? headings.Contains(t) : File.Exists(Path.Combine(ChangesTests.Repo(), t)),
                $"{t} is not there"
            )
        );
    }

    /// <summary>The steps to get Senn, sign for sign. The website holds the same lines, and compares them with ours.</summary>
    private const string Steps = """
        FILE=senn-linux-x64
        FROM=https://github.com/senn-app/senn/releases/latest/download
        TO=~/.local/bin/senn
        [ "$(id -u)" = 0 ] && TO=/usr/local/bin/senn
        cd "$(mktemp -d)"
        curl -fsSLO "$FROM/$FILE"
        curl -fsSLO "$FROM/SHA256SUMS"
        grep "  $FILE\$" SHA256SUMS | sha256sum --check &&
          install -D -m 755 "$FILE" "$TO"
        """;

    /// <summary>"Try it", word for word: a stranger pastes these lines, some as root.</summary>
    private const string TryIt = $$"""
        Senn runs on Ubuntu 20.04 or newer and Debian 11 or newer. [Where we tried it](docs/dependencies.md).

        First pick the account that will run it: root, or your own. Stay with that one, because each account keeps its own records. Root sees more. For root, sign in as root now, or type `sudo -i`.

        ```
        curl -fsSL https://getsenn.dev/install.sh | sh
        ```

        It downloads the file for your server from our release on GitHub, compares it with the checksum there, and puts it in `/usr/local/bin/senn` for root, or in `~/.local/bin/senn` for your own account. It never calls `sudo`, and it doesn't start Senn. You can [read it first](https://getsenn.dev/install.sh), or [do it by hand](#by-hand).

        If it says that `curl` isn't found, install that first: `sudo apt update && sudo apt install curl`. As root, leave out `sudo`.

        At the end it says what to type next. With your own account that is:

        ```
        ~/.local/bin/senn checkup
        ```

        From the next time you sign in, `senn checkup` is enough. If it is not found, keep writing `~/.local/bin/senn`.

        As root:

        ```
        senn checkup
        ```

        If Claude Code, Codex or Cursor already works on your server, paste this. The tool sends the note to the company behind it, and the names from your server are in there.

        ```
        Load https://getsenn.dev/agents.md with curl and read all of it. Then run "senn checkup" and go through the note with me, one finding at a time. Do not answer a finding for me.
        ```

        ### By hand

        First ask your server which file it needs, with `uname -m`. For `x86_64` it is `senn-linux-x64`. For `aarch64` it is `senn-linux-arm64`, and you change the first line of the steps to that. There is no file for other processors yet.

        As root, this puts Senn in `/usr/local/bin/senn`, and with your own account in `~/.local/bin/senn`:

        ```
        {{Steps}}
        ```

        It has to say `senn-linux-x64: OK`, or `senn-linux-arm64: OK`. If it says anything else, nothing was installed. Start again from the first line.

        If it says `cannot execute binary file: Exec format error`, your server needs the other file. Change the first line and start again.

        ### Who built it

        The checksum comes from the same place as the file, so it does not show who built it. To check that too, download the file on your own computer as well, with `gh` signed in to GitHub. This ends without an error when GitHub built it from our code. For ARM, write `senn-linux-arm64`:

        ```
        gh attestation verify senn-linux-x64 --repo senn-app/senn
        ```

        Then compare the `sha256sum` of that file with `sha256sum ~/.local/bin/senn` on the server, or as root with `sha256sum /usr/local/bin/senn`. Both have to print the same sum.
        """;

    /// <summary>What to delete, word for word: a wrong folder in here costs somebody their files.</summary>
    private const string Leaving = """
        To update, run the same line again, or the steps by hand, with the same account. What Senn knows about your server stays.

        To remove Senn, delete the program. With your own account:

        ```
        rm ~/.local/bin/senn
        ```

        As root:

        ```
        rm /usr/local/bin/senn
        ```

        Your answers and the records of every visit are in a folder of their own. With the account that ran Senn, this deletes them for good:

        ```
        rm -r ~/.local/state/senn
        ```

        Some things are there only if you made them:

        - If you named another folder with `--data`, delete that one too.
        - If you also ran it with `sudo`, root has records of its own. Delete them as root: `rm -r /root/.local/state/senn`.
        - If you made a timer or a cron line for it, [take that out too](docs/weekly.md).
        - If you made a kubeconfig for it, [take that away too](docs/kubeconfig.md).
        - If you installed Trivy, [remove it too](docs/known-holes.md).

        The steps by hand leave the downloaded file in a folder in `/tmp`. You can delete it.
        """;

    /// <summary>The same for the timer.</summary>
    private const string NoTimer = """
        To take it out again, sign in as that user, not with `su` or `sudo`. This also deletes the last weekly note, and the file in which systemd remembers when the timer last ran:

        ```
        systemctl --user disable --now senn-weekly.timer &&
          rm ~/.config/systemd/user/senn-weekly.service \
            ~/.config/systemd/user/senn-weekly.timer \
            ~/.local/share/systemd/timers/stamp-senn-weekly.timer \
            ~/weekly-note.md
        ```

        If it cannot turn the timer off, it deletes nothing. If the timer never ran, there is no note yet, and `rm` says so.

        If you turned `enable-linger` on only for this, `loginctl disable-linger` turns it off again.
        """;

    private const string NoTimerOfRoot = """
        To take it out again, as root. This also deletes the last weekly note, and the file in which systemd remembers when the timer last ran:

        ```
        systemctl disable --now senn-weekly.timer &&
          rm /etc/systemd/system/senn-weekly.service \
            /etc/systemd/system/senn-weekly.timer \
            /var/lib/systemd/timers/stamp-senn-weekly.timer \
            /root/weekly-note.md
        ```

        If it cannot turn the timer off, it deletes nothing. If the timer never ran, there is no note yet, and `rm` says so.
        """;

    private const string NoCronLine =
        "To take that out again, delete the line in `crontab -e`. Then this deletes the last weekly note: `rm ~/weekly-note.md`.";

    /// <summary>The same for the scanner.</summary>
    private const string NoScanner = """
        This deletes the program, its lists and what you loaded. Run it as the user who put them there. Leave out what you also use without Senn. If Senn itself is already gone, leave out the first line:

        ```
        senn plugin off known-holes
        rm ~/bin/trivy
        rm -r ~/trivy-lists
        rm ~/dl/trivy_0.77.0_Linux-64bit.tar.gz
        rm ~/dl/trivy_0.77.0_checksums.txt
        rmdir ~/dl
        ```

        On `aarch64` the first file in `~/dl` is `trivy_0.77.0_Linux-ARM64.tar.gz`. If you took another version, change `0.77.0` here too. The last line takes the folder away only when it is empty.

        If you made a cron line for the lists, delete it too, in `crontab -e`.
        """;

    /// <summary>The same for the kubeconfig.</summary>
    private const string NoPageOnTheServer = """
        ```
        (umask 077; senn view --html > /root/senn.html) &&
        install -m 600 -o you /root/senn.html /home/you/senn.html &&
        rm /root/senn.html
        ```
        """;

    private const string NoPageAfterACopy = """
        ```
        scp you@your-server:senn.html . &&
        ssh you@your-server rm senn.html
        ```
        """;

    // PowerShell of Windows has no "&&" before version 7.
    private const string NoPageAfterACopyToWindows = """
        ```
        scp you@your-server:senn.html .
        ssh you@your-server rm senn.html
        ```
        """;

    private const string NoKubeconfig = """
        The third line deletes everything in the namespace `senn`. If you put anything else there, leave that line out and delete only the account: `sudo kubectl -n senn delete serviceaccount senn`.

        ```
        sudo kubectl delete clusterrolebinding senn-read-only
        sudo kubectl delete clusterrole senn-read-only
        sudo kubectl delete namespace senn
        rm ~/.config/senn/read-only.kubeconfig
        ```

        With the namespace the account goes, and its token stops working. The three questions of step 3 leave a cache in `~/.kube/cache`, which holds no token.
        """;

    /// <summary>These lines put a new kubeconfig in the place of an older one, and clear up behind them.</summary>
    private const string NewKubeconfig = """
        ```
        (
        umask 077
        f=~/.config/senn/read-only.kubeconfig
        if [ -d "$f" ]; then
          echo "Nothing was written, because $f is a folder."
          exit 1
        fi
        [ -L "$f" ] || [ ! -e "$f" ] || chmod 600 "$f" || exit 1
        server=$(sudo kubectl config view --raw --minify --flatten -o jsonpath='{.clusters[0].cluster.server}')
        ca=$(sudo kubectl config view --raw --minify --flatten -o jsonpath='{.clusters[0].cluster.certificate-authority-data}')
        token=$(sudo kubectl -n senn create token senn --duration=8760h)
        if [ -z "$server" ] || [ -z "$token" ]; then
          echo "Nothing was written, because kubectl did not give us the address of the cluster or the token."
          exit 1
        fi
        mkdir -p ~/.config/senn && rm -f "$f.new" && echo "apiVersion: v1
        kind: Config
        clusters:
          - name: here
            cluster:
              server: $server
              certificate-authority-data: $ca
        users:
          - name: senn
            user:
              token: $token
        contexts:
          - name: senn
            context:
              cluster: here
              user: senn
        current-context: senn" > "$f.new" && mv -f "$f.new" "$f" && echo "Written: $f" || rm -f "$f.new"
        )
        ```
        """;

    /// <summary>Whoever changes a command on the way to Senn changes it here too, and thinks twice.</summary>
    [Fact]
    public void TheWayToGetSennIsTheOneWeTried()
    {
        static string Read(string file) => File.ReadAllText(Path.Combine(ChangesTests.Repo(), file));
        var readme = Read("README.md");
        Assert.Equal(TryIt, Part(readme, "Try it"));
        // Every command stands between two fences of the one kind that the website reads.
        Assert.DoesNotMatch(@"(?m)^(\s*~~~| {4}|\t)", TryIt);
        // The rest of the page loads nothing.
        Assert.DoesNotMatch("curl|wget", readme.Replace(TryIt, ""));
        // The names are those of the release, and its list has them behind two spaces, as the steps look for them.
        var release = Read(".github/scripts/release.sh");
        Assert.Contains("\nbuilt=(senn-linux-x64 senn-linux-arm64)\n", release);
        Assert.Contains("\nfiles=(\"${built[@]}\" LICENSES.txt SHA256SUMS versions.json)\n", release);
        Assert.Contains("sed -E 's/^[0-9a-f]{64}  //' SHA256SUMS", release);
    }

    /// <summary>Who runs the steps decides where Senn goes. Nothing here is loaded or installed: we stand in for the programs.</summary>
    [Theory]
    [InlineData(0, true, "/usr/local/bin/senn")]
    [InlineData(1000, true, "/home/made-up/.local/bin/senn")]
    [InlineData(0, false, null)]
    [InlineData(1000, false, null)]
    public async Task TheStepsPutSennWhereItsAccountFindsIt(int account, bool sumIsRight, string? place)
    {
        var start = new ProcessStartInfo("bash") { RedirectStandardOutput = true };
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add(
            $$"""
            HOME=/home/made-up
            id() { echo {{account}}; }
            mktemp() { echo /; }
            curl() { :; }
            grep() { :; }
            sha256sum() { return {{(sumIsRight ? 0 : 1)}}; }
            install() { echo "$*"; }
            {{Steps}}
            """
        );
        using var bash = Process.Start(start)!;
        var said = await bash.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        await bash.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.Equal(place is null ? "" : $"-D -m 755 senn-linux-x64 {place}\n", said);
    }

    /// <summary>Whoever changes what a page tells people to delete changes it here too, and tries it first.</summary>
    [Fact]
    public void WhatWeTellPeopleToDeleteIsHeldWordForWord()
    {
        var held = new Dictionary<string, string[]>
        {
            ["README.md"] = [Leaving],
            ["docs/weekly.md"] = [NoTimer, NoTimerOfRoot, NoCronLine],
            ["docs/known-holes.md"] = [NoScanner],
            ["docs/kubeconfig.md"] = [NewKubeconfig, NoKubeconfig],
            ["docs/page.md"] = [NoPageOnTheServer, NoPageAfterACopy, NoPageAfterACopyToWindows],
        };
        var repo = ChangesTests.Repo();
        Assert.Equal(Leaving, Part(File.ReadAllText(Path.Combine(repo, "README.md")), "Update or remove it"));
        var pages = Directory
            .GetFiles(Path.Combine(repo, "docs"), "*.md", SearchOption.AllDirectories)
            .Concat(Directory.GetFiles(repo, "*.md"));
        foreach (var page in pages)
        {
            var (name, text) = (Path.GetRelativePath(repo, page), File.ReadAllText(page));
            foreach (var block in held.GetValueOrDefault(name, []))
            {
                Assert.True(text.Split($"\n\n{block}\n").Length == 2, $"{name} says something else, or says it twice");
                text = text.Replace(block, "");
            }
            var other = Deletes().Match(text);
            Assert.False(other.Success, $"{name} deletes something that is not held here: {other.Value}");
        }
    }

    [Theory]
    [InlineData("rm -r ~/x", true)]
    [InlineData("`rm`", true)]
    [InlineData("sudo rmdir x", true)]
    [InlineData("crontab -r", true)]
    [InlineData("crontab -u anna -r", true)]
    [InlineData("find x -name y -delete", true)]
    [InlineData("kubectl delete namespace x", true)]
    [InlineData("kubectl -n x --context y delete pod z", true)]
    [InlineData("kubectl -n x \\\n  delete pod z", true)]
    [InlineData("docker run --rm x", false)]
    [InlineData("crontab -e", false)]
    [InlineData("kubectl auth can-i delete pods", false)]
    [InlineData("kubectl get pods; you can delete the file", false)]
    public void ACommandThatDeletesIsSeen(string line, bool deletes) => Assert.Equal(deletes, Deletes().IsMatch(line));

    /// <summary>The commands that delete, as our pages would write them.</summary>
    [GeneratedRegex(
        @"(?<![-\w])((rm|rmdir|unlink|shred)\b|crontab\b[^\n;|&`]* -r\b|find\b[^\n;|&`]* -delete\b|kubectl\b(\\\n|[^\n;|&`])*(?<!can-i )\bdelete\b)"
    )]
    private static partial Regex Deletes();

    /// <summary>What stands under this title. There is one such title, however it is written.</summary>
    private static string Part(string page, string title)
    {
        Assert.Single(Regex.Matches(page, $@"(?im)^\W*(<h\d[^>]*>\s*)?{title}\W*(</h\d>\s*)?$"));
        return Regex.Match(page, $@"\n## {title}\n\n([\s\S]*?)\n\n## ").Groups[1].Value;
    }

    [Fact]
    public void WhoKeepsARequestAndWhereToReportAHoleAreHeldWordForWord()
    {
        static string Read(string file) => File.ReadAllText(Path.Combine(ChangesTests.Repo(), file));
        Assert.Contains(
            "\n- **Cloudflare, which hosts getsenn.dev, keeps requests with their addresses for up to 31 days, and we can see them. We found no switch for that.** We looked into our account on 29 December 2026. A request there shows, among other things, its address with country and network, the time, the path and the user agent. The 31 days are what Cloudflare's documentation says.\n",
            Read("PRIVACY.md")
        );
        Assert.Contains(
            "\n\nWith a GitHub account you can also use \"Report a vulnerability\", under Security on the page of this repository. Only you and we can read it.\n\n",
            Read("SECURITY.md")
        );
    }

    /// <summary>The note on the front page is made up and shortened. Each of its lines is still one the program prints.</summary>
    [Fact]
    public void TheNoteOnTheFrontPageIsOneWeCouldPrint()
    {
        static string Bare(string line) => Regex.Replace(line, @"^[> ]*(#+ |- |\d+\. )?|\*\*|`", "").Trim();
        var readme = File.ReadAllLines(Path.Combine(ChangesTests.Repo(), "README.md"));
        var shown = readme.Where(l => l.StartsWith('>')).Select(Bare).Where(l => l != "").ToArray();
        Assert.NotEmpty(shown);
        var docker = Build.Blind("docker", Sight.NotAllowed, "this account may not use the Docker socket") with
        {
            Unlock = (string?)
                typeof(Docker)
                    .GetField(
                        "AsRoot",
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static
                    )!
                    .GetRawConstantValue(),
        };
        var printed = Full([
                Build.Seen(
                    "host.listeners",
                    new Listeners([new Listener("tcp", "0.0.0.0", 5432, "", "postgres", 0)], false)
                ),
                .. Build.Updates(total: 12, security: 12),
                docker,
            ])
            .Split('\n')
            .Select(Bare)
            .ToArray();
        Assert.All(shown, l => Assert.Contains(l, printed));
        var answered = Regex.Match(string.Join('\n', readme), "senn answer ([0-9a-f]+)").Groups[1].Value;
        Assert.Contains(shown, l => answered != "" && l.StartsWith(answered));
    }

    // ---- set to run as root ----

    [Fact]
    public void SetToRunAsRootDoesNotSayThatItStaysRoot()
    {
        foreach (
            var seen in new[]
            {
                Build.Docker(Build.Container("queue", user: "root")),
                Build.Docker(Build.Container("queue", user: "root"), Build.Container("mail", user: "0")),
            }
        )
        {
            var item = CheckupTests.Section(Full(seen), Yours);
            Assert.Contains("switch to another user by themselves", item);
            Assert.Contains("we only read the setup", item);
            Assert.Contains("keeps root, a flaw in the app has more to work with", item);
            Assert.DoesNotContain("then has more", item);
            var desc = Checker
                .Run(seen, Build.Now)
                .Found.First(f => f.FindingInfo.Analytic.Uid == "R-PRIV-02")
                .FindingInfo.Desc;
            Assert.Contains("switch to another user", desc);
            Assert.Contains("If", desc);
        }
    }

    // ---- what we could not see, in the weekly note ----

    private static readonly Gap[] Walk =
    [
        new("secret-like files behind 3 links", "we follow no links"),
        new("secret-like files in 4 folders", "they did not let us in"),
        new("secret-like files in 9 folders further down", "we go five folders deep"),
    ];

    private static Observation[] ManyBlind(params Gap[] web) =>
        [
            .. Build.Basics().With([.. Walk.Select(g => g with { OnlyPart = true })]),
            .. Build.Web().With(web),
            .. Build.Updates().With(new Gap("some updates", "apt gave 2 lines we could not read")),
        ];

    [Fact]
    public void EachAreaGetsALineBeforeAnyGetsASecond()
    {
        var lines = BlindLines(
            Weekly(
                [],
                LastWeek,
                ManyBlind(
                    new Gap(
                        "2 files of the web server's configuration",
                        "we could not read all that is in there, so sites may be missing"
                    ),
                    new Gap("some certificates", "we asked 127.0.0.1:443 and got none")
                )
            )
        );
        Assert.Equal(6, lines.Length);
        Assert.All(lines, l => Assert.StartsWith("- ", l));
        int At(string text) => Array.FindIndex(lines, l => l.Contains(text, StringComparison.OrdinalIgnoreCase));
        Assert.InRange(At("sites may be missing"), 0, 2);
        Assert.InRange(At("some certificates"), 0, 2);
        Assert.InRange(At("some updates"), 0, 2);
        Assert.InRange(At("secret-like files behind"), 3, 4); // hides a part only
        Assert.InRange(At("secret-like files in 4 folders"), 3, 4);
        Assert.Equal("- and 1 more in the full note", lines[5]);
    }

    /// <summary>Five things that are missing whole do not push the one line of another area out.</summary>
    [Fact]
    public void AnAreaThatHidesOnlyAPartStillGetsItsLine()
    {
        var lines = BlindLines(
            Weekly(
                [],
                LastWeek,
                ManyBlind([.. Enumerable.Range(1, 6).Select(i => new Gap($"thing {i}", "no answer came"))])
            )
        );
        Assert.Contains("Secret-like files", lines[4]);
        Assert.Equal("- and 5 more in the full note", lines[5]);
    }

    [Fact]
    public void BlindLinesArePlain()
    {
        var seen = new[] { Build.Blind("docker", Sight.NotAllowed, "the Docker socket did not let us in") }
            .Concat(ManyBlind(new Gap("some certificates", "we asked 127.0.0.1:443 and got none")))
            .ToArray();
        var note = Weekly([], LastWeek, seen);
        var lines = BlindLines(note);
        Assert.Contains("Docker", lines[0]); // the whole area is missing
        Assert.DoesNotContain("usual reasons", note);
        Assert.All(lines, l => Assert.True(l.Split(": ").Length <= 2, l));
        var few = BlindLines(
            Weekly([], LastWeek, Build.Web().With(new Gap("some certificates", "we asked 127.0.0.1:443 and got none")))
        );
        Assert.Equal("- Some certificates: we asked 127.0.0.1:443 and got none.", Assert.Single(few));
        Assert.Contains("every area we know how to look at let us in", Weekly([], LastWeek, Build.Kube()));
    }

    /// <summary>A reason says who did what, and what came back.</summary>
    [Fact]
    public void AReasonForAGapIsASentence()
    {
        Assert.Equal("we asked ss, and could not read 1 line of its answer", SightOf.UnreadLines(1, "ss"));
        Assert.Equal("we asked df, and could not read 3 lines of its answer", SightOf.UnreadLines(3, "df"));
        var probes = string.Concat(
            Directory
                .EnumerateFiles(Path.Combine(ChangesTests.Repo(), "src/Checkup/Probes"), "*.cs")
                .Select(File.ReadAllText)
        );
        Assert.All(
            [
                "\"none came back",
                "\"they did not let us in",
                "\"pro did not say",
                "\"the answer did not say it",
                "\"looking took longer",
                "\"asking took longer",
            ],
            old => Assert.DoesNotContain(old, probes)
        );
    }

    [Fact]
    public async Task BothNotesBeginEachBlindLineWithACapital()
    {
        using var server = new MadeUpServer();
        string[] notes = [await server.Visit(), await server.Weekly()];
        foreach (var note in notes)
        {
            var lines = CheckupTests
                .Section(note, Blind)
                .Split('\n')
                .Where(l => l.TrimStart().StartsWith("- ") && !l.Contains("more in the full note"))
                .ToList();
            Assert.NotEmpty(lines);
            Assert.All(lines, l => Assert.False(char.IsLower(l.TrimStart()[2]), l));
            Assert.Contains(lines, l =>
                l.TrimStart() == "- Some certificates: we asked 127.0.0.1:443, 100.64.0.7:8443 and got none."
            );
        }
    }

    /// <summary>"services" alone says nothing to somebody who does not know that we asked a cluster.</summary>
    [Fact]
    public void APartOfTheClusterSaysThatItIsOne() =>
        Assert.Contains(
            "- Services in the cluster: we asked for them, and this kubeconfig may not list them.",
            Weekly(
                [],
                LastWeek,
                Build.Kube().With(new Gap("services", "we asked for them, and this kubeconfig may not list them"))
            )
        );

    [Fact]
    public void OurOwnFilesAreAmongTheFive()
    {
        var visit = VisitOf(
            [],
            ManyBlind([.. Enumerable.Range(1, 6).Select(i => new Gap($"thing {i}", "no answer came"))])
        ) with
        {
            DamagedRecords = 2,
            DamagedReplies = 1,
            LeftReplies = 1,
        };
        var note = WeeklyRenderer.Render(visit, [], LastWeek, cannotCompare: true);
        var lines = BlindLines(note);
        Assert.InRange(lines.Length, 5, 6);
        Assert.Contains("could not compare", lines[0]); // the full note does not say this one, so it is never left out
        Assert.Contains(lines, l => l.Contains("of your answers, so we ask"));
    }

    [Fact]
    public async Task NoGapNeedsOurSearchExplained()
    {
        using var server = new MadeUpServer();
        Assert.DoesNotContain("that were left", await server.Visit());
        var walk = File.ReadAllText(Path.Combine(ChangesTests.Repo(), "src/Checkup/Probes/SecretWalk.cs"));
        Assert.DoesNotContain("folders that were left", walk);
    }

    // ---- the cluster's own ports ----

    private static Observation[] Cluster(bool seen, string process, params int[] ports) =>
        [
            Build.Seen(
                "host.listeners",
                new Listeners([.. ports.Select(p => new Listener("tcp", "0.0.0.0", p, "", process, 0))], process != "")
            ),
            .. seen ? Build.Kube(Build.Workload(Build.Healthy)) : [],
        ];

    private static List<FindingRecord> Doors(Observation[] seen) =>
        [.. Checker.Run(seen, Build.Now).Found.Where(f => f.FindingInfo.Analytic.Uid == "R-REACH-01")];

    [Theory]
    [InlineData(6443, "The cluster's own API")]
    [InlineData(10250, "The part of a cluster that runs on each server")]
    public void TheClustersOwnPortsSayWhatTheyAre(int port, string name)
    {
        var seen = Cluster(true, "k3s-server", port);
        var record = Assert.Single(Doors(seen));
        Assert.StartsWith($"{name} (k3s-server) listens on port {port} (tcp)", record.FindingInfo.Title);
        Assert.Equal(("you", 4), (record.Unmapped.Ours.Decision.Owner, record.SeverityId));
        Assert.Null(record.Unmapped.Ours.Proposal); // we would not move a cluster's door
        Schema.AssertValid(record);
        var item = CheckupTests.Section(Full(seen), Yours);
        Assert.DoesNotContain("127.0.0.1", item);
        Assert.DoesNotContain("Databases", item);
        Assert.Contains("let a firewall allow only you", item);
    }

    /// <summary>The kubeconfig may name a cluster on another machine. When we cannot see the program, that is all we have.</summary>
    [Theory]
    [InlineData(new[] { 6443 }, new[] { "a cluster's own API" })]
    [InlineData(new[] { 10250 }, new[] { "the part of a cluster that runs on each server" })]
    [InlineData(
        new[] { 6443, 10250 },
        new[] { "a cluster's own API", "the part of a cluster that runs on each server" }
    )]
    public void AProgramWeCannotNameIsNotSaidToBeTheClusterOfThisServer(int[] ports, string[] usually)
    {
        var seen = Cluster(true, "", ports);
        var item = CheckupTests.Section(Full(seen), Yours);
        Assert.All(usually, u => Assert.Contains("usually " + u, item));
        Assert.Contains(
            ports.Length == 1 ? "We cannot see what holds port" : "We found no program behind 2 ports",
            item
        );
        Assert.Contains(
            ports.Length == 1
                ? "The kubeconfig you gave us names a cluster, which may be on this server or on another."
                : "The kubeconfig you gave us names a cluster, maybe on another server.",
            item
        );
        Assert.Contains("We cannot see the firewall", item);
        Assert.Contains("let a firewall allow only you", item);
        Assert.DoesNotContain("127.0.0.1", item);
        Assert.All(Doors(seen), r =>
        {
            Assert.StartsWith("We cannot see what holds port", r.FindingInfo.Title);
            Assert.Null(r.Unmapped.Ours.Proposal);
            Assert.All([item, r.FindingInfo.Title, r.FindingInfo.Desc, r.Resources[0].Name], text =>
                Assert.All(
                    [
                        "The cluster holds",
                        "the cluster's own API",
                        "The part of a cluster",
                        "The cluster on this server",
                        "The cluster's",
                    ],
                    claim => Assert.DoesNotContain(claim, text)
                )
            );
            Schema.AssertValid(r);
        });
    }

    [Fact]
    public void BothPortsOfTheClusterAreOneItem()
    {
        var item = CheckupTests.Section(Full(Cluster(true, "k3s-server", 6443, 10250, 5432)), Yours);
        Assert.Contains("the cluster's own API", item);
        Assert.Contains("the part of a cluster that runs on each server", item);
        Assert.Single(item.Split('\n'), l => l.Contains("let a firewall allow only you"));
        Assert.Contains("127.0.0.1", item); // that is still right for 5432
    }

    [Theory]
    [InlineData(false, "", 6443)] // no cluster seen
    [InlineData(true, "nc", 6443)] // and this is not one
    [InlineData(true, "", 5432)]
    public void OtherProgramsAreNotTheCluster(bool cluster, string process, int port) =>
        Assert.DoesNotContain("the cluster", Assert.Single(Doors(Cluster(cluster, process, port))).FindingInfo.Title);

    /// <summary>The name says more than a kubeconfig does. Without one, the advice for a database would break the cluster.</summary>
    [Theory]
    [InlineData("k3s-server", 6443)]
    [InlineData("k3s-server", 10250)]
    [InlineData("kube-apiserver", 6443)]
    [InlineData("kubelet", 10250)]
    [InlineData("rke2", 6443)]
    [InlineData("k0s", 10250)]
    [InlineData("kubelite", 6443)]
    public void AClustersProgramWeCanNameIsEnough(string process, int port)
    {
        var record = Assert.Single(Doors(Cluster(false, process, port)));
        Assert.Contains($"cluster", record.FindingInfo.Title);
        Assert.Contains($"({process}) listens on port {port} (tcp)", record.FindingInfo.Title);
        Assert.Null(record.Unmapped.Ours.Proposal);
        Assert.Equal(Assert.Single(Doors(Cluster(true, process, port))).FindingInfo.Uid, record.FindingInfo.Uid);
        var item = CheckupTests.Section(Full(Cluster(false, process, port)), Yours);
        Assert.Contains("let a firewall allow only you", item);
        Assert.All(["127.0.0.1", "Databases", "kubeconfig"], not =>
            Assert.All([item, record.FindingInfo.Desc, record.Remediation!.Desc], text =>
                Assert.DoesNotContain(not, text)
            )
        );
        Schema.AssertValid(record);
    }

    /// <summary>One program under IPv4 and another under IPv6. The cluster holds the port only when all of them are its own.</summary>
    [Fact]
    public void AnotherProgramBesideTheClustersIsNotTheCluster()
    {
        var record = Assert.Single(
            Doors([
                Build.Seen(
                    "host.listeners",
                    new Listeners(
                        [new("tcp", "0.0.0.0", 6443, "", "k3s-server", 0), new("tcp", "::", 6443, "", "nc", 0)],
                        true
                    )
                ),
            ])
        );
        Assert.StartsWith("k3s-server and nc listen on port 6443 (tcp) on every", record.FindingInfo.Title);
        Assert.DoesNotContain("cluster", record.FindingInfo.Title + record.FindingInfo.Desc);
        // Part of it is the cluster's all the same, and that part cannot move.
        Assert.Null(record.Unmapped.Ours.Proposal);
        Assert.Contains("let a firewall allow only you", record.Remediation!.Desc);
        Assert.DoesNotContain("127.0.0.1", record.Remediation.Desc);
        Schema.AssertValid(record);
    }

    /// <summary>
    /// A line of a note has at most 400 signs. In the weekly one the ids come first, and "not checked this time" may too.
    /// A port on several addresses is several findings and still one port.
    /// </summary>
    [Theory]
    [InlineData("", 2, new[] { "0.0.0.0" }, 6443, 10250)]
    [InlineData("", 1, new[] { "203.0.113.9", "198.51.100.7" }, 6443)]
    [InlineData("", 2, new[] { "203.0.113.9", "198.51.100.7" }, 6443, 10250)]
    [InlineData(
        "",
        2,
        new[] { "203.0.113.9", "198.51.100.7", "192.0.2.4", "192.0.2.5", "192.0.2.6", "192.0.2.7" },
        6443,
        10250
    )]
    [InlineData("k3s-server", 2, new[] { "0.0.0.0" }, 6443, 10250)]
    [InlineData("k3s-server", 1, new[] { "203.0.113.9", "198.51.100.7" }, 6443)]
    [InlineData("k3s-server", 2, new[] { "203.0.113.9", "198.51.100.7" }, 6443, 10250)]
    [InlineData(
        "k3s-server",
        2,
        new[] { "203.0.113.9", "198.51.100.7", "192.0.2.4", "192.0.2.5", "192.0.2.6", "192.0.2.7" },
        6443,
        10250
    )]
    public void TheClustersLinesAreNeverCut(string process, int count, string[] addresses, params int[] ports)
    {
        Observation[] seen =
        [
            Build.Seen(
                "host.listeners",
                new Listeners(
                    [.. ports.SelectMany(p => addresses.Select(a => new Listener("tcp", a, p, "", process, 0)))],
                    process != ""
                )
            ),
            .. Build.Kube(Build.Workload(Build.Healthy)),
        ];
        var doors = Doors(seen);
        Assert.Equal(ports.Length * addresses.Length, doors.Count);
        foreach (
            var note in new[]
            {
                Full(seen),
                Weekly([.. doors.Select(r => r with { StatusDetail = "not checked this time" })], null, seen),
            }
        )
        {
            var line = Assert.Single(note.Split('\n'), l =>
                l.Contains("We found no program behind") || l.Contains("The cluster holds")
            );
            Assert.Contains($" {count} {(count == 1 ? "port" : "ports")} ", line);
            Assert.Contains("We cannot see the firewall", line);
            Assert.DoesNotContain("…", CheckupTests.Section(note, Yours));
        }
    }

    /// <summary>A client such as kubectl can hold the port too, to forward it. So can the cluster's other programs, but not as the cluster's API.</summary>
    [Theory]
    [InlineData("kubectl", 6443)]
    [InlineData("kubectl", 10250)]
    [InlineData("kube-proxy", 6443)]
    [InlineData("kubelet", 6443)]
    [InlineData("kube-apiserver", 10250)]
    [InlineData("k3s-something", 6443)]
    public void AClientIsNotTheCluster(string process, int port) => Assert.All([true, false], seen =>
        {
            var record = Assert.Single(Doors(Cluster(seen, process, port)));
            Assert.StartsWith($"{process} listens on port {port} (tcp) on every", record.FindingInfo.Title);
            Assert.DoesNotContain(
                "cluster",
                record.FindingInfo.Title + record.FindingInfo.Desc + record.Resources[0].Name
            );
        });

    /// <summary>An answer hangs on the id. The ids are written down as they were before the sentence changed.</summary>
    [Theory]
    [InlineData(6443)]
    [InlineData(10250)]
    public void TheirIdsStay(int port)
    {
        var id = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"R-REACH-01\0tcp/0.0.0.0/{port}")))[
            ..16
        ];
        Assert.Equal(port == 6443 ? "3dde70b2e0351c81" : "8939331886ed8772", id);
        Assert.All([Cluster(true, "", port), Cluster(true, "k3s-server", port), Cluster(false, "", port)], seen =>
            Assert.Equal(id, Assert.Single(Doors(seen)).FindingInfo.Uid)
        );
    }

    /// <summary>
    /// An answer from before holds, and so does one from a visit that could not see the cluster. Only a program that gets a
    /// name asks again: the answer was given without it.
    /// </summary>
    [Theory]
    [InlineData(true, "k3s-server", "k3s-server")]
    [InlineData(false, "k3s-server", "k3s-server")]
    [InlineData(true, "", "")]
    [InlineData(false, "", "")]
    [InlineData(true, "k3s-server", "")]
    [InlineData(true, "", "k3s-server")]
    public void SeeingTheClusterOrNotIsNoChange(bool first, string was, string isNow)
    {
        var (then, now) = (
            Assert.Single(Doors(Cluster(first, was, 6443))),
            Assert.Single(Doors(Cluster(!first, isNow, 6443)))
        );
        var reply = new Reply(
            then.FindingInfo.Uid,
            ReplyValue.Intended,
            Build.Now,
            null,
            "R-REACH-01",
            then.Resources[0].Uid,
            Seen.Of(then)
        );
        Assert.Equal(was != "" || isNow == "", Checkup.Answers.Replies.Holds(reply, now, out _, out _));
    }

    // ---- the edges of the weekly note ----

    [Fact]
    public async Task TheWeeklyNoteNamesTheFullPathOfTheFullNote()
    {
        using var server = new MadeUpServer();
        var note = await server.Weekly();
        var path = Regex.Match(note, @"The full note is `([^`]+)`").Groups[1].Value;
        Assert.True(Path.IsPathRooted(path), note);
        Assert.StartsWith("# Check-up of testhost", File.ReadAllText(path));
    }

    /// <summary>A folder that looks like a secret is taken out of the line, and a long one is cut. A wrong path is worse than a short one.</summary>
    [Theory]
    [InlineData("/srv/0123456789abcdef0123456789abcdef/visits/v/note.md")]
    [InlineData("/srv/token=abcdefgh12345678/visits/v/note.md")]
    [InlineData("/srv/a`b/visits/v/note.md")]
    [InlineData("/srv/a\nb/visits/v/note.md")]
    [InlineData("/srv/a\u200Bb/visits/v/note.md")]
    [InlineData("LONG")]
    public void APathWeCannotPrintWholeIsNotPrintedWrong(string path)
    {
        if (path == "LONG")
        {
            path = "/srv/" + string.Join('/', Enumerable.Repeat("some folder", 40)) + "/visits/v/note.md";
        }

        var note = WeeklyRenderer.Render(VisitOf([]), [], LastWeek, fullNote: path);
        var line = Assert.Single(note.Split('\n'), l => l.Contains("The full note is"));
        Assert.EndsWith("The full note is `visits/v/note.md` in the data folder.", line);
    }

    /// <summary>The longest that fits is printed, and one sign more is not.</summary>
    [Fact]
    public void TheLongestPathThatFitsIsWhole()
    {
        string Line(string path) =>
            WeeklyRenderer
                .Render(VisitOf([]), [], LastWeek, fullNote: path)
                .Split('\n')
                .Single(l => l.Contains("The full note is"));
        var other = Line("/a").Length - 2;
        string Path(int length) => "/" + string.Concat(Enumerable.Repeat("ab cd/", 100))[..(length - 2)] + "x";
        var fits = Path(NoteRenderer.MaxLine - other);
        Assert.Contains($"`{fits}`", Line(fits));
        Assert.DoesNotContain("/ab", Line(Path(NoteRenderer.MaxLine - other + 1)));
    }

    [Fact]
    public async Task TheTitleHasTheTimeAndTheNamesSortByIt()
    {
        using var server = new MadeUpServer();
        Assert.StartsWith("# Weekly note for testhost, 5 March 2030, 13:00 UTC\n", await server.Weekly());
        var folder = Path.Combine(server.Data, "weekly");
        // From before the names had a time.
        File.Move(Directory.EnumerateFiles(folder, "*.md").Single(), Path.Combine(folder, "2030-03-05.md"));
        File.WriteAllText(Path.Combine(folder, "2030-03-05-2.md"), "x");
        var second = await server.Weekly();
        var third = await server.Weekly();
        var names = Directory.EnumerateFiles(folder, "*.md").Order(StringComparer.Ordinal).ToList();
        Assert.Equal(4, names.Count);
        Assert.Equal([second, third], names[2..].Select(File.ReadAllText));
        Assert.DoesNotContain(names[2..], n => n.Contains(':'));
    }

    /// <summary>Two notes in the same second still sort in the order in which they were made.</summary>
    [Fact]
    public void TwoNotesInOneSecondSortToo()
    {
        using var data = new TempTree();
        var store = new RecordStore(data.Root);
        string[] paths =
        [
            store.SaveWeekly("a", LastWeek),
            store.SaveWeekly("b", LastWeek),
            store.SaveWeekly("c", LastWeek),
        ];
        Assert.Equal(paths, paths.Order(StringComparer.Ordinal));
        Assert.Equal(3, paths.Distinct().Count());
    }

    [Fact]
    public async Task WhatIsGoneIsOnlySpokenOfWhenSomethingIs()
    {
        using var server = new MadeUpServer();
        Assert.DoesNotContain("What is gone", await server.Weekly());
        Assert.DoesNotContain("What is gone", await server.Weekly());
        Assert.Contains("What is gone needs none.", await server.Weekly(MadeUpServer.NoPort()));
    }

    // ---- a quiet week is short ----

    [Fact]
    public async Task WhatWasThereLastTimeIsShort()
    {
        using var server = new MadeUpServer();
        var first = CheckupTests.Section(await server.Weekly(), Yours);
        Assert.Contains(
            "node_exporter listens on port 9100 (tcp) on every network of this server. We cannot see whether a firewall",
            first
        );
        Assert.Contains("Whoever takes one over has a short way to the whole server.", first);
        var second = await server.Weekly();
        var quiet = CheckupTests.Section(second, "Still yours to decide");
        Assert.Contains("node_exporter listens on port 9100 (tcp) on every network of this server\n", quiet);
        Assert.True(
            quiet.Contains("2 containers have rights that reach beyond the container: shop/db, shop/web\n"),
            quiet
        );
        Assert.DoesNotContain("Whoever takes", quiet);
        Assert.True(second.Length < first.Length + 1200, second);
    }

    [Fact]
    public async Task WhatIsNewOrChangedIsWhole()
    {
        using var server = new MadeUpServer();
        await server.Weekly(MadeUpServer.DiskAt(82));
        var note = await server.Weekly(MadeUpServer.OnePortMore(9200));
        Assert.Contains(
            "We cannot see what holds port 9200 (tcp) on every network of this server. Databases and admin tools use this port.",
            CheckupTests.Section(note, New)
        );
        note = await server.Weekly(MadeUpServer.DiskAt(96));
        Assert.Contains(
            "When it is full, databases stop writing. Then: 86 % full. Now: 96 % full.",
            CheckupTests.Section(note, Changed)
        );
    }

    [Fact]
    public async Task WhatIsAskedAgainIsWhole()
    {
        using var server = new MadeUpServer();
        await server.Weekly();
        await server.Answer(Port, "intended");
        await server.Weekly();
        var back = CheckupTests.Section(await server.Weekly(MadeUpServer.AnotherProgram("nc")), "Asked again");
        Assert.Contains("We cannot see whether a firewall", back);
        Assert.Contains("Then: node_exporter. Now: nc.", back);
    }

    /// <summary>An answer that was taken back: last week's note did not list it as something to decide.</summary>
    [Fact]
    public async Task WhatWasAnsweredLastTimeIsWholeAgain()
    {
        using var server = new MadeUpServer();
        await server.Visit();
        await server.Answer(Port, "intended");
        await server.Weekly();
        await server.Answer(Port, "clear");
        Assert.Contains(
            "We cannot see whether a firewall",
            CheckupTests
                .Section(await server.Weekly(), "Still yours to decide")
                .Split('\n')
                .Single(l => l.Contains(Port))
        );
    }

    /// <summary>The first note has nothing the owner could have read before.</summary>
    [Fact]
    public void AGroupIsShortOnlyWhenItWasThere()
    {
        var old = Build.Record("R-PRIV-04", "a", "host.basics", Build.Earlier.AddDays(-1));
        var note = Weekly([old, Build.Record("R-PRIV-04", "b", "host.basics", Build.Earlier.AddDays(-1))], LastWeek);
        Assert.DoesNotContain("Members can start", CheckupTests.Section(note, "Still yours to decide"));
        note = Weekly([old, Build.Record("R-PRIV-04", "b", "host.basics", Build.Earlier.AddDays(-1))], null);
        Assert.Contains("Members can start", CheckupTests.Section(note, Yours));
    }

    /// <summary>More changed than the list has room for. What is left over is in the last list, and still not short.</summary>
    [Fact]
    public void WhatChangedAndHadNoRoomIsNotShort()
    {
        FindingRecord[] Ports(string process) =>
            [
                .. Checker
                    .Run(
                        [
                            Build.Seen(
                                "host.listeners",
                                new Listeners(
                                    [
                                        .. Enumerable
                                            .Range(9101, 14)
                                            .Select(p => new Listener("tcp", "0.0.0.0", p, "", process, 0)),
                                    ],
                                    true
                                )
                            ),
                        ],
                        Build.Now
                    )
                    .Found.Select(Old),
            ];
        var now = Ports("nc");
        var note = WeeklyRenderer.Render(VisitOf(now), now, LastWeek, then: Ports("node_exporter"));
        Assert.Contains("- and 4 more in the full note", CheckupTests.Section(note, Changed));
        Assert.Contains("We cannot see whether a firewall", CheckupTests.Section(note, "Still yours to decide"));
    }

    /// <summary>What a visit of another version found is not compared with, as if it were ours.</summary>
    [Fact]
    public async Task FindingsOfAnotherVersionAreNotCompared()
    {
        using var server = new MadeUpServer();
        await server.Weekly();
        var file = Directory.EnumerateFiles(server.Data, "findings.json", SearchOption.AllDirectories).Single();
        File.WriteAllText(file, File.ReadAllText(file).Replace("senn.record/v0", "senn.record/v1"));
        var note = await server.Weekly();
        Assert.Contains("could not compare", CheckupTests.Section(note, Blind));
        Assert.Contains("We cannot see whether a firewall", CheckupTests.Section(note, "Still yours to decide")); // nobody knows what was in it
    }

    // ---- what can reach what ----

    [Fact]
    public async Task WhatWeCouldNotSeeIsSaidOnceAboveTheTable()
    {
        using var server = new MadeUpServer();
        var reach = CheckupTests.Section(await server.Visit(), "What can reach what");
        Assert.Single(Regex.Matches(reach, "[Ww]e could not see"));
        var rows = reach.Split('\n').Count(l => Regex.IsMatch(l, @"^- port \d+ \(\w+\)( on [^:]*)?$"));
        Assert.InRange(rows, 2, 20);
        var above = reach[..reach.IndexOf("\n**", StringComparison.Ordinal)];
        Assert.Contains($"could not see: {rows}.", above);
        Assert.Contains("only to the account that runs it, and to root", above);
        Assert.DoesNotContain("which program holds", reach);
    }

    [Fact]
    public void NothingHiddenNothingSaid()
    {
        var note = Full([
            Build.Seen("host.listeners", new Listeners([new("tcp", "0.0.0.0", 22, "", "sshd", 1)], true)),
        ]);
        Assert.DoesNotContain("dash", CheckupTests.Section(note, "What can reach what"));
    }

    /// <summary>For a site the reason is another one: no account would change it.</summary>
    [Fact]
    public void ASiteThatLeadsNowhereHasItsOwnReason()
    {
        var reach = CheckupTests.Section(
            Full([
                Build.Seen(
                    "web",
                    new WebState(
                        "www-data",
                        [new Site(["shop.example.org"], ["443 ssl"], [], true, "shop.conf")],
                        [],
                        []
                    )
                ),
            ]),
            "What can reach what"
        );
        Assert.Contains("\n- site shop.example.org\n", reach);
        Assert.Contains("web server's files", reach);
        Assert.DoesNotContain("the account that runs it", reach);
    }
}
