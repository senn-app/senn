using System.Diagnostics;
using System.Text.RegularExpressions;
using Checkup.Notes;
using Checkup.Plugins;
using Checkup.Probes;
using Checkup.Run;
using Checkup.Tests.Support;

namespace Checkup.Tests.Plugins;

/// <summary>What a test cannot make for real. The rest is in OffIsNotGoneTests, with real files.</summary>
public class OpenPathTests
{
    /// <summary>Everything is below /, so then it is the path itself that is open, whatever it is.</summary>
    [Fact]
    public void WhenTheTopItselfIsOpenThePathIsNamed()
    {
        using var tree = TempTree.OnlyOurs();
        var file = tree.Add("list");
        FileStat.Facts? Look(string path) =>
            FileStat.Behind(path) is { } f && path == "/"
                ? f with
                {
                    Mode = f.Mode | UnixFileMode.OtherWrite,
                }
                : FileStat.Behind(path);
        Assert.Null(OpenPath.Of(file));
        Assert.StartsWith(
            "the folder / above it can be changed by everybody.",
            OpenPath.Of(file, Look)!.InWords(p => p)
        );
        Assert.StartsWith("it can be changed by everybody.", OpenPath.Of("/", Look)!.InWords(p => p));
    }

    [Fact]
    public void WhenNobodyCanSayWeSaySo()
    {
        using var tree = TempTree.OnlyOurs();
        var file = tree.Add("list");
        Assert.Equal(
            new OpenPath(file, "plugin.open_unclear"),
            OpenPath.Of(file, path => path == file ? null : FileStat.Behind(path))
        );
        Assert.Equal(new OpenPath(file, "plugin.open_unclear"), OpenPath.Of(file, _ => null));
        Assert.Null(OpenPath.Of(tree.Root + "/none/list")); // not there: whoever wants to use it says so
    }

    /// <summary>Whoever could change it may have done so. So nobody is told to keep the file, whatever the place is.</summary>
    private const string Changed = "Somebody else could have changed it until now. ",
        Anew = Changed + "Get it anew, into a folder that only you can change.",
        There =
            Changed
            + "Put it there anew as root, from where you got it. Do not copy it over the old file: then others could still change it.",
        Roots = Changed + "Put it anew into root's home folder, from where you got it.";

    /// <summary>
    /// Somebody who has the sentence, and not us, finds what is wrong. Said as root and as anna, about a file that holds what
    /// an archive brought along, and about the folders above it.
    /// </summary>
    [Theory]
    [InlineData(true, "owner", "bin/trivy", "it belongs to the account 1001, and not to root. " + There)]
    [InlineData(false, "owner", "bin/trivy", "it belongs to the account 1001, and not to you or to root. " + Anew)]
    [InlineData(
        true,
        "owner",
        "bin",
        "the folder {at} above it belongs to the account 1001, and not to root. " + Roots
    )]
    [InlineData(
        false,
        "owner",
        "bin",
        "the folder {at} above it belongs to the account 1001, and not to you or to root. " + Anew
    )]
    [InlineData(false, "group", "bin/trivy", "it can be changed by everybody in the group build. " + Anew)]
    [InlineData(true, "everybody", "bin/trivy", "it can be changed by everybody. " + There)]
    [InlineData(
        false,
        "group",
        "bin",
        "the folder {at} above it can be changed by everybody in the group build. " + Anew
    )]
    [InlineData(false, "root's, for everybody", "bin/trivy", "it can be changed by everybody. " + Anew)]
    [InlineData(false, "root's, for everybody", "bin", "the folder {at} above it can be changed by everybody. " + Anew)]
    [InlineData(
        true,
        "for everybody, like /tmp",
        "bin",
        "the folder {at} above it can be changed by everybody. " + Roots
    )]
    public void TheSentenceSaysWhatWeSaw(bool asRoot, string how, string open, string says)
    {
        using var tree = TempTree.OnlyOurs();
        var (file, at) = (tree.Add("bin/trivy"), Path.Combine(tree.Root, open));
        Assert.Equal(says.Replace("{at}", at), Of(tree, file, at, asRoot, how).InWords(p => p));
    }

    [Theory]
    [InlineData(
        "really/trivy",
        "a link on the way leads to {at}, which belongs to the account 1001, and not to root. " + There
    )]
    [InlineData(
        "really",
        "a link on the way leads to a place below {at}, which belongs to the account 1001, and not to root. " + Roots
    )]
    public void BehindALinkThePlaceIsNamed(string open, string says)
    {
        using var tree = TempTree.OnlyOurs();
        var (file, at) = (Path.Combine(tree.Root, "trivy"), Path.Combine(tree.Root, open));
        File.CreateSymbolicLink(file, tree.Add("really/trivy"));
        Assert.Equal(says.Replace("{at}", at), Of(tree, file, at, true, "owner").InWords(p => p));
    }

    /// <summary>
    /// Who takes a folder away from its owner can lock them out of their server, and we cannot tell which folders are like
    /// that. So we say whose it is, and there is no command for it.
    /// </summary>
    [Theory]
    [InlineData("home/anna/bin/trivy", "home/anna", "owner")] // a home folder: its owner could not log in any more
    [InlineData("home/anna/bin/trivy", "", "owner")]
    [InlineData("var/lib/trivy", "var/lib/trivy", "owner")] // the folder of an account that a service runs as
    [InlineData("var/lib/trivy", "var/lib/trivy", "everybody")]
    [InlineData("var/log/list", "var/log", "group")] // open to a group on purpose
    [InlineData("var/log", "var/log", "group")]
    [InlineData("srv/bob/trivy", "srv/bob", "owner")] // a link to its own folder, see below
    [InlineData("srv/bob/trivy", "srv/bob", "everybody")]
    public void ThereIsNoCommandForAFolder(string named, string open, string how)
    {
        using var tree = TempTree.OnlyOurs();
        var (path, at) = (Path.Combine(tree.Root, named), Path.Combine(tree.Root, open).TrimEnd('/'));
        if (named == "srv/bob/trivy")
        {
            Directory.CreateDirectory(at);
            File.CreateSymbolicLink(path, "."); // so the folder above it is "it"
        }
        else if (named == open)
        {
            tree.Add(named + "/db");
        }
        else
        {
            tree.Add(named);
        }

        foreach (var asRoot in new[] { false, true })
        {
            var words = Of(tree, path, at, asRoot, how).InWords(p => p);
            Assert.DoesNotContain("`", words);
            Assert.EndsWith(
                !asRoot ? Anew
                    : named == open ? There
                    : Roots,
                words
            );
            Assert.True(named == open || words.Contains($" {at}"), words);
            Assert.Contains(
                how switch
                {
                    "owner" => "belongs to the account 1001",
                    "group" => "can be changed by everybody in the group build",
                    _ => "can be changed by everybody",
                },
                words
            );
        }
    }

    /// <summary>The top of the system is a folder too.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ThereIsNoCommandForTheTop(bool asRoot)
    {
        using var tree = TempTree.OnlyOurs();
        var file = tree.Add("list");
        foreach (var how in new[] { "owner", "group", "everybody" })
        {
            Assert.DoesNotContain("`", Of(tree, file, "/", asRoot, how).InWords(p => p));
            Assert.DoesNotContain("`", Of(tree, "/", "/", asRoot, how).InWords(p => p));
        }
    }

    /// <summary>
    /// Goes through every sentence of this kind. Somebody else could have changed a program, and a command that only gives it
    /// another owner would let Senn start it. What we wrote ourselves is only read, so there can be one, for one file.
    /// </summary>
    [Fact]
    public void OnlyWhatWeWroteHasACommand()
    {
        using var tree = TempTree.OnlyOurs();
        var file = tree.Add("a/b/trivy");
        var link = Path.Combine(Directory.CreateDirectory(Path.Combine(tree.Root, "bin")).FullName, "trivy");
        File.CreateSymbolicLink(link, file);
        var (seen, commands) = (0, 0);
        foreach (var path in new[] { file, link, Path.Combine(tree.Root, "a/b"), Path.Combine(tree.Root, "a") })
        {
            for (var at = path == link ? file : path; at is not null; at = Path.GetDirectoryName(at))
            {
                foreach (var how in new[] { "owner", "group", "everybody", "root's, for everybody", "like /tmp" })
                {
                    foreach (var kind in Enum.GetValues<OpenKind>())
                    {
                        foreach (var asRoot in new[] { false, true })
                        {
                            seen++;
                            var open = Of(tree, path, at, asRoot, how, kind: kind);
                            Assert.DoesNotMatch("`|chown|chmod|If you trust", open.InWords(p => p));
                            if (open.Place!.Command is { } command)
                            {
                                commands++;
                                Assert.Equal((OpenKind.Ours, file, file), (kind, path, at));
                                Assert.Matches(@"\A(chown root:root|chmod go-w) /", command);
                                Assert.EndsWith(" " + file, command);
                            }
                        }
                    }
                }
            }
        }
        Assert.True(seen > 400 && commands > 4, $"{seen} sentences, {commands} commands");
        // And no other sentence of ours brings one along.
        Assert.All(Wording.All, s => Assert.DoesNotMatch(@"\b(chown|chmod)\b", s.Value));
    }

    private static string? CommandFor(TempTree tree, string file, string how) =>
        Of(tree, file, file, true, how, kind: OpenKind.Ours).Place!.Command;

    /// <summary>Somebody types what stands there. So a name cannot bring a command of its own.</summary>
    [Fact]
    public void ANameIsNoCommand()
    {
        using var tree = TempTree.OnlyOurs();
        var odd = tree.Add("a b;reboot");
        Assert.Equal($"chown root:root '{odd}'", CommandFor(tree, odd, "owner"));
        var log = tree.Add("--reference=x");
        Assert.Equal($"chown root:root {log}", CommandFor(tree, log, "owner")); // a full path, so no switch
    }

    /// <summary>What would not arrive as it is has no command.</summary>
    [Theory]
    [InlineData("a`reboot`")]
    [InlineData("a\nreboot")]
    [InlineData("a\treboot")]
    [InlineData("a\u202ereboot")] // turns the writing around
    [InlineData("a\u200breboot")] // has no width
    [InlineData("ghp_CANARY0123456789abcdefghijklmnopqrst")]
    [InlineData("password=hunter2hunter2")]
    [InlineData(null)] // too long
    public void APathThatWouldNotArriveWholeHasNoCommand(string? name)
    {
        using var tree = TempTree.OnlyOurs();
        name ??= "a/" + new string('b', 200 - tree.Root.Length - "/a/".Length + 1);
        var file = tree.Add(name);
        foreach (var how in new[] { "owner", "everybody" })
        {
            Assert.Null(CommandFor(tree, file, how));
        }

        if (name.StartsWith("a/")) // one sign less fits
        {
            var fits = tree.Add(name[..^1]);
            Assert.Equal($"chown root:root {fits}", CommandFor(tree, fits, "owner"));
        }
    }

    /// <summary>One file can have a second name, in the folder of somebody who needs it.</summary>
    [Fact]
    public void AFileWithASecondNameHasNoCommand()
    {
        using var tree = TempTree.OnlyOurs();
        var file = tree.Add("trivy");
        Assert.NotNull(CommandFor(tree, file, "owner"));
        using var ln = Process.Start("ln", [file, Path.Combine(tree.Root, "other")]);
        ln.WaitForExit();
        Assert.Equal(0, ln.ExitCode);
        Assert.All(["owner", "group", "everybody"], how => Assert.Null(CommandFor(tree, file, how)));
    }

    /// <summary>A line of a note has an end. The weekly note has room for one line, so long names are cut there, and not what to do.</summary>
    [Theory]
    [InlineData(1, false)]
    [InlineData(7, false)]
    [InlineData(12, false)]
    [InlineData(1, true)]
    [InlineData(12, true)]
    public void ANoteNeverCutsWhatToDo(int folders, bool asRoot)
    {
        var at = "/srv/" + string.Join('/', Enumerable.Repeat("a long name", folders));
        foreach (var isEnd in new[] { true, false })
        {
            var visit = NoteTests.VisitOf([Build.Seen("host.listeners", new Listeners([], true))]) with
            {
                OpenPlugins = new Dictionary<string, OpenPath>
                {
                    ["known-holes"] = new(at + "/trivy", "plugin.open_link")
                    {
                        Place = new(at, isEnd, OnlyOurs.Changer.Owner, new string('b', 32), asRoot, null)
                        {
                            Page = "docs/known-holes.md",
                        },
                    },
                },
            };
            var line = Assert.Single(WeeklyRenderer.Render(visit, [], null).Split('\n'), l =>
                l.Contains("did not run. We cannot use")
            );
            Assert.EndsWith("To use another file or folder, turn the plugin on again with that one.", line);
            var way =
                !asRoot ? Anew
                : isEnd ? There
                : Roots;
            Assert.Contains(way, line);
            // The full note has room, and says too which page has the commands.
            Assert.Contains(
                way + " The page docs/known-holes.md of Senn has the commands.",
                NoteRenderer.Render(visit).ReplaceLineEndings(" ")
            );
        }
    }

    /// <summary>What is really ours belongs to the account that a test plays, and one place is open.</summary>
    private static OpenPath Of(
        TempTree tree,
        string path,
        string at,
        bool asRoot,
        string how,
        OpenKind kind = OpenKind.Named
    )
    {
        using var who = new TempTree();
        who.Add("etc/passwd", "root:x:0:0::/root:/bin/sh\nanna:x:1000:1000::/home/anna:/bin/sh\n");
        who.Add("etc/group", "root:x:0:\nanna:x:1000:\nbuild:x:2000:anna,ben\n");
        var we = asRoot ? 0u : 1000u;
        const UnixFileMode closed = (UnixFileMode)0b111_101_101;
        FileStat.Facts? Look(string p)
        {
            if (FileStat.Behind(p) is not { } f)
            {
                return null;
            }

            // No list either: where the tests run, a folder above them can carry one, as /home does on GitHub.
            f = f with { Uid = we, Gid = we, Mode = closed, HasList = false };
            return p != at
                ? f
                : how switch
                {
                    "owner" => f with { Uid = 1001, Gid = 1001 },
                    "group" => f with { Gid = 2000, Mode = closed | UnixFileMode.GroupWrite },
                    "everybody" => f with { Mode = closed | UnixFileMode.OtherWrite },
                    "root's, for everybody" => f with { Uid = 0, Gid = 0, Mode = closed | UnixFileMode.OtherWrite },
                    _ => f with { Uid = 0, Mode = closed | UnixFileMode.OtherWrite | UnixFileMode.StickyBit },
                };
        }
        return OpenPath.Of(path, Look, Accounts.Read(who.Root, []), we, kind)!;
    }
}
