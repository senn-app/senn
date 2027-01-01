using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Checkup.Notes;
using Checkup.Plugins;
using Checkup.Tests.Support;

namespace Checkup.Tests.Plugins;

/// <summary>What the documents say about plugins is what is there.</summary>
public class PluginDocsTests
{
    private static string Read(string file) => File.ReadAllText(Path.Combine(ChangesTests.Repo(), file));

    private static string Part(string text, string heading)
    {
        var from = text.IndexOf($"\n## {heading}\n", StringComparison.Ordinal);
        Assert.True(from >= 0, $"there is no part \"{heading}\"");
        return text[(from + 1)..].Split("\n## ")[0];
    }

    [Fact]
    public void TheDocsNameEveryPlugin()
    {
        var page = Read("docs/plugins.md");
        Assert.NotEmpty(PluginList.All);
        Assert.All(PluginList.All, p =>
            Assert.Contains($"\n- `{p.Name}` {p.Say("what")}".Replace("--out", "`--out`"), page)
        );
        // One sketch, with its source beside it, and every link leads somewhere.
        var picture = Assert.Single(Regex.Matches(page, @"!\[[^\]]+\]\(([^)]+)\)")).Groups[1].Value;
        Assert.True(
            File.Exists(Path.Combine(ChangesTests.Repo(), "docs", Path.ChangeExtension(picture, ".excalidraw")))
        );
        Assert.All(
            Regex.Matches(page, @"\]\(([^)]+)\)").Select(m => m.Groups[1].Value.Split('#')[0]).Where(t => t != ""),
            t => Assert.True(File.Exists(Path.Combine(ChangesTests.Repo(), "docs", t)), $"{t} is not there")
        );
        Assert.Contains("(docs/plugins.md)", Read("README.md"));
    }

    /// <summary>Every details page is linked from its page, and every link between our pages leads somewhere, also after #.</summary>
    [Fact]
    public void EveryDetailsPageIsLinkedAndEveryLinkLeadsSomewhere()
    {
        var repo = Path.GetFullPath(ChangesTests.Repo());
        var docs = Path.Combine(repo, "docs");
        var pages = Directory
            .GetFiles(repo, "*.md")
            .Concat(Directory.GetFiles(docs, "*.md", SearchOption.AllDirectories))
            .Append(Path.Combine(repo, "portal", "README.md"))
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var headings = pages.ToDictionary(
            p => p,
            p => Headings(File.ReadAllText(p)).ToHashSet(StringComparer.Ordinal),
            StringComparer.Ordinal
        );
        foreach (var details in Directory.GetFiles(docs, "*-details.md"))
        {
            var name = Path.GetFileName(details)[..^"-details.md".Length];
            var main = Path.Combine(docs, name + ".md");
            Assert.True(File.Exists(main), $"docs/{name}.md is not there");
            Assert.True(
                Links(File.ReadAllText(main)).Any(t => t.Split('#')[0] == name + "-details.md"),
                $"docs/{name}.md does not link to docs/{name}-details.md"
            );
        }
        foreach (var page in pages)
        {
            foreach (var target in Links(File.ReadAllText(page)))
            {
                if (Regex.IsMatch(target, @"^(https?://|mailto:|//)"))
                {
                    continue;
                }
                var cut = target.IndexOf('#');
                var pathPart = (cut < 0 ? target : target[..cut]).Split('?')[0];
                var anchor = cut < 0 ? "" : target[(cut + 1)..];
                var found =
                    pathPart == "" ? page : Path.GetFullPath(Path.Combine(Path.GetDirectoryName(page)!, pathPart));
                Assert.True(File.Exists(found), $"{Path.GetRelativePath(repo, page)}: {target} is not there");
                if (anchor != "" && found.EndsWith(".md", StringComparison.Ordinal))
                {
                    Assert.True(
                        headings.GetValueOrDefault(found)?.Contains(anchor) == true,
                        $"{Path.GetRelativePath(repo, page)}: {target} has no heading #{anchor}"
                    );
                }
            }
        }
    }

    private static IEnumerable<string> Links(string text)
    {
        var inFence = false;
        foreach (var line in text.Split('\n'))
        {
            if (Regex.IsMatch(line, @"^\s*(```|~~~)"))
            {
                inFence = !inFence;
                continue;
            }
            if (inFence)
            {
                continue;
            }
            foreach (
                Match m in Regex.Matches(
                    line,
                    @"\]\(\s*<?([^)\s>]+)|^ {0,3}\[[^\]]+\]:\s*<?([^\s>]+)|(?:href|src)=[""']([^""']+)"
                )
            )
            {
                yield return m.Groups.Values.Skip(1).First(g => g.Success).Value;
            }
        }
    }

    private static List<string> Headings(string text)
    {
        var anchors = new List<string>();
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        var inFence = false;
        foreach (var line in text.Split('\n'))
        {
            if (Regex.IsMatch(line, @"^\s*(```|~~~)"))
            {
                inFence = !inFence;
                continue;
            }
            if (inFence)
            {
                continue;
            }
            var m = Regex.Match(line, @"^ {0,3}#{1,6}\s+(.*?)\s*#*\s*$");
            if (m.Success)
            {
                var heading = Regex.Replace(m.Groups[1].Value, "<[^>]+>", "").Replace("`", "");
                var slug = new string(
                    heading
                        .Trim()
                        .ToLowerInvariant()
                        .Where(c => char.IsLetterOrDigit(c) || c is ' ' or '_' or '-')
                        .ToArray()
                ).Replace(' ', '-');
                seen.TryGetValue(slug, out var n);
                seen[slug] = n + 1;
                anchors.Add(n == 0 ? slug : $"{slug}-{n}");
            }
            foreach (Match id in Regex.Matches(line, """id=["']([^"']+)["']"""))
            {
                anchors.Add(id.Groups[1].Value);
            }
        }
        return anchors;
    }

    /// <summary>Who pastes a whole block ends where the text says. A list of all commands has NAME in it.</summary>
    [Fact]
    public void NoBlockTurnsAPluginOnAndOffAgain()
    {
        var blocks = Directory
            .GetFiles(Path.Combine(ChangesTests.Repo(), "docs"), "*.md")
            .Append(Path.Combine(ChangesTests.Repo(), "README.md"))
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), @"(?ms)^```[a-z]*\n(.*?)^```").Select(m => m.Value))
            .Where(b => !b.Contains(" NAME"))
            .ToList();
        Assert.Contains(blocks, b => b.Contains("senn plugin on known-holes"));
        Assert.Contains(blocks, b => b.Contains("senn plugin off known-holes"));
        Assert.All(blocks, b => Assert.False(b.Contains("plugin on ") && b.Contains("plugin off "), b));
    }

    /// <summary>The line of the page itself, in a shell. It says OK for the file that was loaded, and for no other.</summary>
    [Theory]
    [InlineData("as it should be", true)]
    [InlineData("a changed byte", false)]
    [InlineData("another file of that name", false)]
    [InlineData("the list does not name it", false)]
    [InlineData("the list names another one that is there", false)]
    [InlineData("the list is cut off", false)]
    [InlineData("there is no list", false)]
    [InlineData("a new login, which does not know the name", false)]
    public async Task TheChecksumIsThatOfTheLoadedFile(string which, bool isOk)
    {
        const string name = "trivy_0.77.0_Linux-64bit.tar.gz";
        var page = Read("docs/known-holes.md");
        var line = Assert.Single(page.Split('\n'), l => l.Contains("sha256sum --check"));
        Assert.Contains($"\nF={name}\n", page);
        Assert.Contains($"\n```\n{line}\n```\n\nIt has to say `{name}: OK`", page);

        using var tree = new TempTree();
        static string Sum(string file) =>
            Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file))) + "  " + Path.GetFileName(file) + "\n";
        var (file, other) = (tree.Add(name, "made up"), tree.Add("trivy_0.77.0_Linux-ARM64.tar.gz", "made up too"));
        var (ours, others) = (Sum(file), Sum(other));
        var list = tree.Add(
            "trivy_0.77.0_checksums.txt",
            which switch
            {
                "the list does not name it" or "the list names another one that is there" => others,
                "the list is cut off" => others + ours[..80],
                _ => others + ours,
            }
        );
        switch (which)
        {
            case "a changed byte":
                File.WriteAllText(file, "made uq");
                break;
            case "another file of that name":
                File.Copy(other, file, true);
                break;
            case "the list does not name it":
                File.Delete(other);
                break;
            case "there is no list":
                File.Delete(list);
                break;
        }

        var start = new ProcessStartInfo("/bin/sh", ["-c", line])
        {
            WorkingDirectory = tree.Root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.Environment["LC_ALL"] = "C";
        start.Environment["F"] = which.StartsWith("a new login") ? "" : name;
        using var shell = Process.Start(start)!;
        var errors = shell.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        var said = await shell.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        await errors;
        await shell.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.Equal((isOk, isOk), (shell.ExitCode == 0, said == name + ": OK\n"));
        Assert.Equal(isOk, said.Contains("OK"));
    }

    /// <summary>The picture promises only what is held, and what is not held stands beside it.</summary>
    [Fact]
    public void TheSketchSaysWhatIsHeldAndThePageWhatIsNot()
    {
        var page = Read("docs/plugins.md");
        var under = page[page.IndexOf("](sketches/label.png)", StringComparison.Ordinal)..].Split("\n\n")[1];
        Assert.Equal(
            "Senn starts only what is on the label, and takes only findings that are on it. A plugin may ask only the hosts on it. Senn does not hold what a plugin reads, its words, or what a program does once it runs.",
            under
        );
        var sketch = Read("docs/sketches/label.excalidraw");
        Assert.All(new[] { "starts what is on it", "refuses other starts\\nand findings" }, t =>
            Assert.Contains($"\"text\": \"{t}\"", sketch)
        );
        Assert.DoesNotContain("leaves out the rest", sketch + page);
    }

    [Fact]
    public void TheDocsNameTheFiveCommands()
    {
        foreach (var file in new[] { "docs/plugins.md", "docs/commands.md", "AGENTS.md" })
        {
            Assert.All(
                new[] { "senn plugins", "senn plugin show", "senn plugin on", "senn plugin off", "senn plugin try" },
                c => Assert.Contains(c, Read(file))
            );
        }

        Assert.Contains("Never turn a plugin on for the owner", Part(Read("AGENTS.md"), "Four rules"));
    }

    /// <summary>The page about the scanner against its label and its row, and the promise about secrets wherever we make one.</summary>
    [Fact]
    public void TheDocsSayWhatTheScannerNeedsAndDoes()
    {
        var page = Read("docs/known-holes.md");
        var plugin = PluginList.All.Single(p => p.Name == "known-holes");
        Assert.All(plugin.Label.Options.Concat(plugin.Label.Asks.Select(a => a.Id)), o =>
            Assert.Contains($"--{o}", page)
        );
        var limit = plugin.Label.Asks.Single(a => a.Kind == AskKind.Seconds);
        Assert.Contains(
            $"{limit.Usual}, or from {limit.Least} to {limit.Most}. All images together get {limit.Most / 60} minutes",
            page
        );
        Assert.Contains($"We watched {Checkup.Plugins.KnownHoles.TrivyRow.Watched} at work", page);
        Assert.Contains("\"With a fix\" means that a fixed version of the package exists", page);
        Assert.Contains($"`trivy`, {Checkup.Run.ScanTable.All.Single().OldestWeRead} or newer", page);
        Assert.Contains($"{(int)Checkup.Plugins.KnownHoles.KnownHoles.OldList.TotalDays} days old", page);
        Assert.True(File.Exists(Path.Combine(ChangesTests.Repo(), "docs/sketches/known-holes.excalidraw")));
        Assert.Contains("(docs/known-holes.md)", Read("README.md"));
        foreach (var file in new[] { "docs/known-holes.md", "docs/what-it-never-does.md" })
        {
            Assert.Matches(
                "runs its rules for secrets over the settings stored in an image[^|]*Senn reads only the part about known holes",
                Read(file)
            );
        }
        Assert.DoesNotContain("runs its rules for secrets", Read("README.md"));
        Assert.DoesNotContain("Senn reads only the part about known holes", Read("README.md"));
        Assert.Contains("| A critical hole with a fix | medium |", Read("docs/known-holes-details.md"));

        Assert.Contains("we cannot switch that off", plugin.Say("starts.trivy"));
        Assert.Matches(
            @"known-holes`\]\(known-holes.md\) turned on, counts of holes, package names and versions are in there too",
            Read("docs/second-opinion.md")
        );
    }

    /// <summary>The five colours of the style page.</summary>
    [Fact]
    public void EverySketchHasOurColours()
    {
        var sketches = Directory.GetFiles(Path.Combine(ChangesTests.Repo(), "docs/sketches"), "*.excalidraw");
        Assert.True(sketches.Length >= 4);
        Assert.All(sketches, s =>
            Assert.Empty(
                Regex
                    .Matches(File.ReadAllText(s), "\"(#[0-9A-Fa-f]{3,8})\"")
                    .Select(m => m.Groups[1].Value)
                    .Distinct()
                    .Except(["#7CCFC8", "#17191A", "#5B6265", "#F4F5F5", "#FFFFFF"])
            )
        );
    }

    [Fact]
    public void TheCommandsPageAndAgentsNameExitCode3()
    {
        Assert.Equal(3, Ways.DidNotArrive);
        Assert.Contains("3 when the note did not arrive where it was to go", Read("docs/commands.md"));
        Assert.Contains("\n- 3: the note did not arrive where it was to go", Part(Read("AGENTS.md"), "Exit codes"));
    }

    /// <summary>The lists are read from the test itself, so that a new check there asks for its word here.</summary>
    [Fact]
    public void HowToAddOneNamesEveryListTheLabelTestChecks()
    {
        var test = Read("tests/Checkup.Tests/Plugins/LabelTests.cs");
        var lists = Regex
            .Matches(
                test[..test.IndexOf("private static Plugin With(", StringComparison.Ordinal)],
                @"\b(\w+Table|ProbeList|ProbeData|RecordStore\.KnownNames|Wording\.en\.txt)\b"
            )
            .Select(m => m.Value)
            .Distinct()
            .ToArray();
        Assert.Equal(
            [
                "CommandTable",
                "JudgeTable",
                "ProbeData",
                "ProbeList",
                "RecordStore.KnownNames",
                "RuleTable",
                "ScanTable",
                "Wording.en.txt",
            ],
            lists.Order(StringComparer.Ordinal)
        );
        var how = Part(Read("docs/plugins.md"), "How to add one");
        Assert.All(lists.Append("PluginList").Append("src/Checkup/Plugins/"), l => Assert.Contains($"`{l}`", how));
        // And what other tests ask for, which no label names.
        Assert.All(
            new[]
            {
                "docs/answers.md",
                "RuleTests",
                "ChangesTests",
                "ProbeOrderTests",
                "TestProbes",
                "RunnerTests",
                "docs/record-format.md",
                "docs/plugins.md",
                "tests/built/plugins.txt",
                "rule.",
                "MaySend",
                "LabelTests",
            },
            l => Assert.Contains($"`{l}`", how)
        );
    }

    [Fact]
    public void TheRecordFormatNamesEveryFileInTheDataFolder()
    {
        var page = Read("docs/record-format.md");
        var files = Part(page, "Where records are");
        Assert.All(Checkup.Records.RecordStore.KnownNames, n =>
            Assert.Matches($@"(?m)(^|  ){Regex.Escape(n)}(/| |$)", files)
        );
        Assert.Contains("`off`", page);
        Assert.Contains("`" + Wording.Say("plugin.why_off", ("name", "<name>")) + "`", page);
    }

    /// <summary>With the variable that GitHub sets. It is the first reason, so a release says there what every other build says.</summary>
    private static IReadOnlyList<Plugin> OnABuildServer(string version) =>
        [
            .. PluginList.All.Select(p =>
                p.Name != Checkup.Plugins.Hello.Hello.Name ? p
                : Checkup.Plugins.Hello.Hello.Plugin(version) is var it
                    ? it with
                    {
                        Label = it.Label with
                        {
                            OffWhen =
                            [
                                .. it.Label.OffWhen.Select(o =>
                                    o with
                                    {
                                        IsSo = a => o.IsSo(a with { Variable = n => n == "CI" ? "true" : null }),
                                    }
                                ),
                            ],
                        },
                    }
                : p
            ),
        ];

    /// <summary>What leaves a server is told in the same words wherever we promise something.</summary>
    [Fact]
    public void ThePromisesSayWhatTheHelloDoes()
    {
        Assert.Contains(
            "\n- Once a week it asks getsenn.dev whether a newer Senn is out. It sends its version and a number from 1 to 4, and you can turn that off. It sends nothing else to anybody outside, unless you turn something on. ",
            Read("docs/what-it-never-does.md")
        );
        Assert.All(new[] { "README.md", "PRIVACY.md", "docs/plugins.md" }, f =>
            Assert.Matches(@"getsenn\.dev[\s\S]*from 1 to 4[\s\S]*`senn plugin off hello`", Read(f))
        );
        Assert.All(new[] { "PRIVACY.md", "docs/plugins.md" }, f =>
            Assert.All(new[] { "`SENN_HELLO=off`", "`DO_NOT_TRACK=1`" }, v => Assert.Contains(v, Read(f)))
        );
        Assert.All(new[] { "PRIVACY.md", "docs/plugins.md" }, f =>
            Assert.Contains(
                "for this account and this data folder, and two data folders on one server ask twice.",
                Read(f)
            )
        );
        // What Senn starts is not Senn, and may ask somebody all the same.
        Assert.All(new[] { "PRIVACY.md", "docs/what-it-never-does.md" }, f =>
            Assert.Matches("`kubectl` asks the cluster [\\s\\S]*`pro` may ask Canonical's servers", Read(f))
        );
        var hello = PluginList.All.Single(p => p.Name == "hello");
        Assert.All(hello.WouldSend!(null, FixedClock.Now), line =>
            Assert.Contains(line.Replace("0.0.0", "0.3.0"), Read("PRIVACY.md"))
        );
        Assert.All(new[] { "CI", "TF_BUILD", "JENKINS_URL", "TEAMCITY_VERSION" }, v =>
            Assert.Contains($"`{v}`", Read("docs/plugins.md"))
        );
    }

    /// <summary>The check on GitHub starts the built file and compares what it prints with the same text.</summary>
    [Theory]
    [InlineData("0.0.0")]
    [InlineData("0.3.0")]
    public async Task TheTextForTheBuiltFileIsWhatWePrint(string version)
    {
        using var tree = new TempTree();
        var output = new StringWriter();
        Assert.Equal(
            0,
            await Program.RunAsync(
                ["plugins", "--data", tree.Root],
                output,
                TextWriter.Null,
                (_, _) => throw new InvalidOperationException(),
                TimeProvider.System,
                [],
                TestContext.Current.CancellationToken,
                plugins: OnABuildServer(version)
            )
        );
        Assert.Equal(Read("tests/built/plugins.txt"), output.ToString());
        var checks = Read(".github/workflows/build.yml");
        Assert.All(
            new[] { "senn plugins ", "tests/built/plugins.txt", "senn plugin show terminal", "senn probes" },
            c => Assert.Contains(c, checks)
        );
    }
}
