using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Checkup.Json;
using Checkup.Notes;
using Checkup.Outside;
using Checkup.Records;
using Checkup.Tests.Support;
using static Checkup.Tests.SamePortTests;

namespace Checkup.Tests;

/// <summary>senn view --html: the page with the data of this server in it.</summary>
public class ViewPageTests
{
    private const string Opening = """<script type="application/json" id="files">""",
        Closing = "</script>";

    private static readonly UTF8Encoding Strict = new(false, throwOnInvalidBytes: true);

    private static string Portal(string file) => Path.Combine(ChangesTests.Repo(), "portal", file);

    /// <summary>The command with a place for the page that keeps what it gets.</summary>
    private static async Task<(int Code, byte[] Page, string Out, string Errors)> Html(
        string data,
        string[]? args = null,
        bool isTerminal = false,
        bool asRoot = false,
        Action<ReadOnlyMemory<byte>, CancellationToken>? to = null
    )
    {
        var kept = new MemoryStream();
        var (output, errors) = (new StringWriter(), new StringWriter());
        var code = await Program.RunAsync(
            ["view", .. args ?? ["--html", "--data", data]],
            output,
            errors,
            (_, _) => throw new InvalidOperationException("the view starts no program"),
            new FixedClock(FixedClock.Now),
            [],
            TestContext.Current.CancellationToken,
            asRoot: asRoot,
            page: new(isTerminal, to ?? ((file, _) => kept.Write(file.Span)))
        );
        return (code, kept.ToArray(), output.ToString(), errors.ToString());
    }

    private static string BlockIn(byte[] page)
    {
        var text = Strict.GetString(page);
        var from = text.IndexOf(Opening, StringComparison.Ordinal) + Opening.Length;
        return text[from..text.IndexOf(Closing, from, StringComparison.Ordinal)];
    }

    // ---- the block ----

    /// <summary>The page has the same file and the same test, so a browser gets from us what the page itself would write.</summary>
    [Fact]
    public void TheBlockIsTheOneThatThePageWrites()
    {
        using var file = JsonDocument.Parse(File.ReadAllText(Portal("test/block.json")));
        var cases = file.RootElement.EnumerateArray().ToList();
        Assert.True(cases.Count > 20);
        Assert.All(cases, c =>
            Assert.Equal(c.GetProperty("block").GetString(), BlockJson.Of(c.GetProperty("data").GetRawText()))
        );
    }

    [Theory]
    [InlineData(""" "\/\"\\" """, "\"/\\\"\\\\\"")]
    [InlineData(""" { "a b" : [ 1 , "c : d" ] } """, """{"a b":[1,"c : d"]}""")]
    [InlineData(""" "\u003C\u2028\uD83D\uDE00\uD83D" """, "\"\\u003c\\u2028\\ud83d\\ude00\\ud83d\"")]
    [InlineData(""" "\\u003c" """, "\"\\\\u003c\"")]
    public void HoweverItIsWrittenTheBlockIsTheSame(string json, string block) =>
        Assert.Equal(block, BlockJson.Of(json));

    // ---- the page ----

    /// <summary>What the program carries is the page that stands in the repository, to the byte.</summary>
    [Fact]
    public void TheEmptyPageIsTheOneOfThePortal() =>
        Assert.Equal(File.ReadAllBytes(Portal("built/own-server.html")), ServerPage.Empty());

    [Theory]
    [InlineData("--html", "--data", "")]
    [InlineData("--data", "", "--html")]
    public async Task ThePageHoldsWhatTheViewSaysAndNothingElseIsChanged(params string[] args)
    {
        using var server = new SeenServer();
        await ViewFilesTests.Second(server);
        var before = ViewCommandTests.Everything(server.Data);
        var (code, page, output, errors) = await Html(server.Data, [.. args.Select(a => a == "" ? server.Data : a)]);
        Assert.Equal((0, "", ""), (code, output, errors));
        Assert.Equal(before, ViewCommandTests.Everything(server.Data));

        var block = BlockIn(page);
        Assert.True(
            JsonNode.DeepEquals(JsonNode.Parse((await ViewCommandTests.View(server.Data)).Out), JsonNode.Parse(block))
        );
        Assert.Equal(
            File.ReadAllText(Portal("built/own-server.html")),
            Strict.GetString(page).Replace(Opening + block, Opening)
        );
    }

    /// <summary>Whoever can start a container can call it anything. No name ends the block, and none is taken for the place of it.</summary>
    [Fact]
    public async Task NoNameGetsOutOfTheBlock()
    {
        const string place = Opening + Closing;
        using var server = new SeenServer();
        await ViewFilesTests.Names(server);
        await server.Visit(
            Ss(
                Tcp(place, 9100),
                Tcp("$& $' $1 {data} {0}", 9101),
                Tcp("a\u2028b\u2029c\rd\ne\u0085f", 9102),
                Tcp("half \ud83d a pair", 9103),
                Tcp("</SCRIPT ><!--<script>", 9104)
            )
        );
        var (code, page, _, errors) = await Html(server.Data);
        Assert.Equal((0, ""), (code, errors));
        var (text, block) = (Strict.GetString(page), BlockIn(page));
        // Some shells write what they get in another encoding. ASCII is the same in all of them.
        Assert.DoesNotContain(block, sign => sign is '<' or '>' or '&' or < ' ' or >= '\u007f');
        Assert.Contains("""\u003cscript type=\"application/json\" id=\"files\"\u003e\u003c/script\u003e""", block);
        Assert.Contains("$\\u0026 $' $1 {data} {0}", block);
        Assert.Equal(2, text.Split(Opening).Length);
        Assert.Equal(File.ReadAllText(Portal("built/own-server.html")).Length + block.Length, text.Length);
        Assert.True(
            JsonNode.DeepEquals(JsonNode.Parse((await ViewCommandTests.View(server.Data)).Out), JsonNode.Parse(block))
        );
    }

    // ---- when there is no page ----

    [Theory]
    [InlineData(false, "you@your-server .local/bin/senn view --html")]
    [InlineData(true, "root@your-server /usr/local/bin/senn view --html")]
    public async Task ATerminalGetsOneSentenceAndNoPage(bool asRoot, string command)
    {
        World.Is(World.AsRoot()); // the usual folder of whoever runs the tests can lie where others may write
        var (code, page, output, errors) = await Html("", ["--html"], isTerminal: true, asRoot);
        Assert.Equal((2, ""), (code, output));
        Assert.Empty(page);
        Assert.EndsWith($": ssh {command} > senn.html\n", errors);
        Assert.Single(errors.TrimEnd('\n').Split('\n'));
    }

    /// <summary>Whoever sees one of them in place of the page looks for its words.</summary>
    [Theory]
    [InlineData("brokenWhy: {", "before")]
    [InlineData("export ", "cutOff")]
    public void ThePageOfTheDocsHasWhatStandsInPlaceOfThePage(string after, string word)
    {
        var words = File.ReadAllText(Path.Combine(ChangesTests.Repo(), "portal/src/words.ts"));
        Assert.Contains(after, words);
        words = words[words.IndexOf(after, StringComparison.Ordinal)..]; // another "before" stands above it
        var said = Regex.Match(words, $"^ *{word}: '([^']+)',$", RegexOptions.Multiline);
        Assert.True(said.Success, word);
        Assert.Contains(
            "\n> " + said.Groups[1].Value + "\n",
            File.ReadAllText(Path.Combine(ChangesTests.Repo(), "docs/page.md"))
        );
    }

    /// <summary>
    /// The page of the docs, our website and the program say the same two lines. No quotes: the old command window of Windows
    /// sends single ones to the server. No "~": one's own computer would fill it in.
    /// </summary>
    [Fact]
    public void ThePageOfTheDocsHasTheSameTwoLines() =>
        Assert.Equal(
            [
                "ssh you@your-server .local/bin/senn view --html > senn.html",
                "ssh root@your-server /usr/local/bin/senn view --html > senn.html",
            ],
            File.ReadLines(Path.Combine(ChangesTests.Repo(), "docs/page.md"))
                .Where(l => l.StartsWith("ssh ") && l.Contains("view"))
        );

    /// <summary>Somebody pastes the command. So the folder that was typed is not in it, whatever its name is.</summary>
    [Fact]
    public async Task TheCommandDoesNotRepeatWhatWasTyped()
    {
        var (_, _, _, errors) = await Html("'; touch x; '", isTerminal: true);
        Assert.EndsWith("senn view --html --data DIR > senn.html\n", errors);
        Assert.DoesNotContain("touch", errors);
    }

    /// <summary>An empty file with a good exit code would look like a page. So it is all as without --html.</summary>
    [Theory]
    [InlineData("none", 2)]
    [InlineData("older", 2)]
    [InlineData("damaged", 2)]
    [InlineData("shut", 1)]
    public async Task WithoutAFileToShowThereIsNoPage(string what, int expected)
    {
        using var server = new SeenServer();
        if (what != "none")
        {
            await server.Visit(Ss(Tcp("nc", 9100)));
        }

        if (what is "older" or "damaged")
        {
            var meta = Directory.GetFiles(server.Data, "visit.json", SearchOption.AllDirectories).Single();
            File.Delete(meta);
            if (what == "damaged")
            {
                File.WriteAllText(meta, "{");
            }
        }
        else if (what == "shut")
        {
            Directory.CreateDirectory(Path.Combine(server.Data, "answers"));
            File.WriteAllText(Path.Combine(server.Data, "answers", "past"), "no folder");
        }

        var (code, page, output, errors) = await Html(server.Data);
        Assert.Equal((expected, ""), (code, output));
        Assert.Empty(page);
        Assert.Single(errors.TrimEnd('\n').Split('\n'));
        Assert.Equal((code, "", errors), await ViewCommandTests.View(server.Data));
    }

    /// <summary>Not one question may be missing in silence. So there is no file at all then, and no page around it.</summary>
    [Fact]
    public async Task QuestionsThatDoNotFitAreNoPage()
    {
        using var tree = new TempTree();
        new RecordStore(tree.Root).SaveVisit(ViewBuilderTests.Many(4000, 0, 0));
        var (code, page, output, errors) = await Html(tree.Root);
        Assert.Equal((2, "", Wording.Say("view.too_big") + "\n"), (code, output, errors));
        Assert.Empty(page);
    }

    [Theory]
    [InlineData("--html", "--html")]
    [InlineData("--html", "--data")]
    [InlineData("--html", "--data", "")]
    [InlineData("--html", "x")]
    [InlineData("--data", "--html", "--html", "x")]
    public async Task AWrongCommandLineMakesNoPage(params string[] args)
    {
        var (code, page, output, errors) = await Html("", args);
        Assert.Equal((2, ""), (code, output));
        Assert.Empty(page);
        Assert.StartsWith("Senn: looks at a server", errors);
    }

    // ---- a page that is cut off ----

    [Fact]
    public async Task APageThatDoesNotArriveIsNotCalledOne()
    {
        using var server = new SeenServer();
        await server.Visit(Ss(Tcp("nc", 9100)));
        var (code, _, output, errors) = await Html(server.Data, to: (_, _) => throw new IOException("gone"));
        Assert.Equal((3, "", ""), (code, output, errors));
    }

    /// <summary>A part of it may be there already, and a visit was saved long ago. So "Nothing was saved" would be wrong twice.</summary>
    [Theory]
    [InlineData("--html")]
    [InlineData]
    public async Task AStopWhileItGoesOutIsTheSame(params string[] args)
    {
        using var server = new SeenServer();
        await server.Visit(Ss(Tcp("nc", 9100)));
        var (code, _, output, errors) = await Html(server.Data, [.. args, "--data", server.Data], to: (_, _) =>
            throw new OperationCanceledException()
        );
        Assert.Equal((3, "", ""), (code, output, errors));
    }

    /// <summary>The console of .NET does not say when the reader has gone. So the data goes the way of the page, unless a person reads it.</summary>
    [Fact]
    public async Task TheDataGoesOutLikeThePage()
    {
        using var server = new SeenServer();
        await server.Visit(Ss(Tcp("caf\u00e9", 9100)));
        string[] args = ["--data", server.Data];
        var (code, file, output, errors) = await Html(server.Data, args);
        Assert.Equal((0, "", ""), (code, output, errors));
        Assert.Contains("caf\u00e9", Strict.GetString(file));

        var onScreen = await Html(server.Data, args, isTerminal: true);
        Assert.Equal((0, ""), (onScreen.Code, onScreen.Errors));
        Assert.Empty(onScreen.Page);
        Assert.Equal(Strict.GetString(file), onScreen.Out);

        var cut = await Html(server.Data, args, to: (_, _) => throw new IOException("gone"));
        Assert.Equal((3, "", ""), (cut.Code, cut.Out, cut.Errors));
    }

    private static byte[] Much { get; } = [.. Enumerable.Range(0, 600_000).Select(i => (byte)i)];

    private static CancellationToken Now => TestContext.Current.CancellationToken;

    [Fact]
    public async Task EveryByteGoesThroughAPipe()
    {
        using var ours = new AnonymousPipeServerStream(PipeDirection.In);
        var got = new MemoryStream();
        var reading = ours.CopyToAsync(got, Now);
        Stdout.Write((int)ours.ClientSafePipeHandle.DangerousGetHandle(), Much, Now);
        ours.DisposeLocalCopyOfClientHandle();
        await reading.WaitAsync(TimeSpan.FromSeconds(20), Now);
        Assert.Equal(Much, got.ToArray());
    }

    [Fact]
    public void AReaderThatIsGoneIsNoticed()
    {
        using var ours = new AnonymousPipeServerStream(PipeDirection.Out);
        ours.ClientSafePipeHandle.Dispose();
        Assert.Throws<IOException>(() => Stdout.Write((int)ours.SafePipeHandle.DangerousGetHandle(), Much, Now));
    }

    [Fact]
    public void AFullDiskIsNoticed()
    {
        using var full = File.OpenHandle("/dev/full", FileMode.Open, FileAccess.Write);
        Assert.Throws<IOException>(() => Stdout.Write((int)full.DangerousGetHandle(), Much, Now));
    }

    /// <summary>Somebody holds the pipe open and does not read. A stop has to end us then too.</summary>
    [Fact]
    public async Task AStopEndsTheWaitingForAReader()
    {
        using var ours = new AnonymousPipeServerStream(PipeDirection.Out);
        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        var to = (int)ours.SafePipeHandle.DangerousGetHandle();
        var since = Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Task.Run(() => Stdout.Write(to, Much, stop.Token), Now).WaitAsync(TimeSpan.FromSeconds(20), Now)
        );
        Assert.InRange(since.Elapsed.TotalSeconds, 0, 15);
    }

    /// <summary>With stdout shut, its number is one that .NET took for itself. Nothing goes there, and nobody waits.</summary>
    [Theory]
    [InlineData(HandleInheritability.None, false)]
    [InlineData(HandleInheritability.Inheritable, true)]
    public async Task OnlyWhatWeWereHandedGetsThePage(HandleInheritability how, bool arrives)
    {
        using var pipe = new AnonymousPipeServerStream(PipeDirection.In, how);
        var number = (int)pipe.ClientSafePipeHandle.DangerousGetHandle();
        var writing = Task.Run(() => Stdout.WriteAsHanded(number, "page"u8, Now), Now);
        if (arrives)
        {
            await writing.WaitAsync(TimeSpan.FromSeconds(20), Now);
            pipe.DisposeLocalCopyOfClientHandle();
            var got = new MemoryStream();
            await pipe.CopyToAsync(got, Now).WaitAsync(TimeSpan.FromSeconds(20), Now);
            Assert.Equal("page"u8.ToArray(), got.ToArray());
        }
        else
        {
            await Assert.ThrowsAnyAsync<IOException>(() => writing.WaitAsync(TimeSpan.FromSeconds(20), Now));
        }
    }

    /// <summary>What stands before it in the file and what comes after stays there, as with any program behind "&gt;".</summary>
    [Fact]
    public void ItGoesOnWhereTheFileIs()
    {
        using var tree = new TempTree();
        var path = Path.Combine(tree.Root, "out");
        using (var file = File.OpenHandle(path, FileMode.Create, FileAccess.Write))
        {
            var to = (int)file.DangerousGetHandle();
            Stdout.Write(to, "one "u8, Now);
            Stdout.Write(to, "two "u8, Now);
            Stdout.Write(to, default, Now);
            Stdout.Write(to, "three"u8, Now);
        }

        Assert.Equal("one two three", File.ReadAllText(path));
    }
}
