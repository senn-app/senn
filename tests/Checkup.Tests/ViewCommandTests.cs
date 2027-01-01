using System.Text;
using System.Text.Json.Nodes;
using Checkup.Probes;
using Checkup.Tests.Support;
using static Checkup.Tests.SamePortTests;

namespace Checkup.Tests;

/// <summary>senn view: the last visit as JSON on stdout. It reads, and does nothing else.</summary>
public class ViewCommandTests
{
    internal static async Task<(int Code, string Out, string Errors)> View(string data, params string[] args)
    {
        var (output, errors) = (new StringWriter(), new StringWriter());
        var code = await Program.RunAsync(
            ["view", .. args.Length == 0 ? ["--data", data] : args],
            output,
            errors,
            (_, _) => throw new InvalidOperationException("the view starts no program"),
            new FixedClock(FixedClock.Now),
            [new NoProbe()],
            TestContext.Current.CancellationToken,
            page: new(false, (file, _) => output.Write(Encoding.UTF8.GetString(file.Span)))
        );
        return (code, output.ToString(), errors.ToString());
    }

    private sealed class NoProbe : IProbe
    {
        public string Id => "none";
        public string Title => "none";

        public Task<Observation> RunAsync(ProbeEnv env, CancellationToken ct) =>
            throw new InvalidOperationException("the view looks at nothing");
    }

    /// <summary>Every file and folder with its rights, its time and what is in it.</summary>
    internal static string[] Everything(string data) =>
        [
            .. new DirectoryInfo(data)
                .EnumerateFileSystemInfos("*", SearchOption.AllDirectories)
                .Append(new DirectoryInfo(data))
                .Select(f =>
                    $"{f.FullName} {f.UnixFileMode} {f.LastWriteTimeUtc:O} {(f is FileInfo file ? Convert.ToHexString(File.ReadAllBytes(file.FullName)) : "")}"
                )
                .Order(StringComparer.Ordinal),
        ];

    [Fact]
    public async Task ViewPrintsValidJsonAndWritesNothing()
    {
        using var server = new SeenServer();
        var visit = await server.Visit(FullServer.Seen());
        await server.Answer(visit.Records.First(Notes.NoteRenderer.IsToDecide), "intended", "it is meant to be so");
        var before = Everything(server.Data);
        var (code, printed, errors) = await View(server.Data);
        Assert.Equal((0, ""), (code, errors));
        Schema.AssertValidView(printed);
        PageReads.Whole(printed);
        Assert.Contains("it is meant to be so", printed);
        Assert.Equal(before, Everything(server.Data));
        Assert.Equal(printed, (await View(server.Data)).Out);
    }

    [Fact]
    public async Task HostileAndReadOnlyDataFolderNeverLeaksOrWrites()
    {
        using var server = new SeenServer();
        await server.Visit(Ss(Tcp("password=hunter2hunter2", 9100)));
        var folders = Directory
            .GetDirectories(server.Data, "*", SearchOption.AllDirectories)
            .Append(server.Data)
            .ToList();
        folders.ForEach(f => File.SetUnixFileMode(f, UnixFileMode.UserRead | UnixFileMode.UserExecute));
        try
        {
            var (code, printed, errors) = await View(server.Data);
            Assert.Equal((0, ""), (code, errors));
            Assert.DoesNotContain("hunter2", printed);
        }
        finally
        {
            folders.ForEach(f =>
                File.SetUnixFileMode(f, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute)
            );
        }
    }

    /// <summary>A link in the place of one of our files can lead to anything. What is not ours there is never printed.</summary>
    [Theory]
    [InlineData("visit.json")]
    [InlineData("findings.json")]
    public async Task WhatALinkLeadsToIsNotPrintedWhenItIsNotOurs(string name)
    {
        using var server = new SeenServer();
        using var elsewhere = new TempTree();
        await server.Visit(Ss(Tcp("nc", 9100)));
        var file = FileOf(server.Data, name);
        var target = Path.Combine(elsewhere.Root, "canary");
        File.WriteAllText(target, "canary " + File.ReadAllText(file));
        File.Delete(file);
        File.CreateSymbolicLink(file, target);
        var (code, printed, errors) = await View(server.Data);
        Assert.NotEqual(0, code);
        Assert.Equal("", printed);
        Assert.Single(errors.TrimEnd('\n').Split('\n'));
        Assert.DoesNotContain("canary", errors);
        Assert.DoesNotContain("Exception", errors);
    }

    /// <summary>A link among the answers that leads to something else is no answer. The view stands without it.</summary>
    [Fact]
    public async Task ALinkToSomethingElseIsNoAnswer()
    {
        using var server = new SeenServer();
        using var elsewhere = new TempTree();
        var visit = await server.Visit(Ss(Tcp("nc", 9100)));
        await server.Answer(visit.Records[0], "intended");
        var file = Path.Combine(server.Data, "answers", visit.Records[0].FindingInfo.Uid + ".json");
        var target = Path.Combine(elsewhere.Root, "answer");
        File.Delete(file);
        File.WriteAllText(target, """{ "password": "canary" }""");
        File.CreateSymbolicLink(file, target);
        var (code, printed, errors) = await View(server.Data);
        Assert.Equal((0, ""), (code, errors));
        Assert.DoesNotContain("canary", printed);
    }

    /// <summary>Then nobody knows which answers were taken back, and we do not print one that may not stand any more.</summary>
    [Fact]
    public async Task WithoutTheAnswersThatWerePutAwayThereIsNoView()
    {
        using var server = new SeenServer();
        var visit = await server.Visit(Ss(Tcp("nc", 9100)));
        await server.Answer(visit.Records[0], "intended");
        File.WriteAllText(Path.Combine(server.Data, "answers", "past"), "no folder");
        var (code, printed, errors) = await View(server.Data);
        Assert.Equal((1, ""), (code, printed));
        Assert.StartsWith("We could not read the last visit.", errors);
        Assert.DoesNotContain("Exception", errors);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NoVisitsReturnsExit2(bool isThere)
    {
        using var tree = new TempTree();
        var data = isThere ? tree.Root : Path.Combine(tree.Root, "none");
        Assert.Equal((2, "", "There is no visit yet. Run \"senn checkup\" first.\n"), await View(data));
        Assert.Equal(isThere, Directory.Exists(data));
        Assert.Empty(Directory.EnumerateFileSystemEntries(tree.Root));
    }

    private static string FileOf(string data, string name) =>
        Path.Combine(Directory.GetDirectories(Path.Combine(data, "visits")).Max(StringComparer.Ordinal)!, name);

    [Fact]
    public async Task OlderVisitWithoutVisitJsonReturnsPlainSentence()
    {
        using var server = new SeenServer();
        await server.Visit(Ss(Tcp("nc", 9100)));
        File.Delete(FileOf(server.Data, "visit.json"));
        Assert.Equal(
            (
                2,
                "",
                "Another version of Senn made the last visit, so we cannot show it as data. Run \"senn checkup\" for a new one.\n"
            ),
            await View(server.Data)
        );
    }

    [Theory]
    [InlineData("visit.json", "{")]
    [InlineData("findings.json", "[null]")]
    [InlineData("observations.json", "")]
    [InlineData("reach.json", null)]
    [InlineData("reach.json", """{ "nodes": [null] }""")]
    public async Task CorruptVisitFilesReturnOneSentence(string name, string? text)
    {
        using var server = new SeenServer();
        await server.Visit(Ss(Tcp("nc", 9100)));
        if (text is null)
        {
            File.Delete(FileOf(server.Data, name));
        }
        else
        {
            File.WriteAllText(FileOf(server.Data, name), text);
        }

        Assert.Equal(
            (2, "", "We cannot read the last visit: a file of it is damaged. Run \"senn checkup\" for a new one.\n"),
            await View(server.Data)
        );
    }

    [Theory]
    [InlineData("--data")]
    [InlineData("--data", "")]
    [InlineData("--data", "x", "y")]
    [InlineData("now")]
    public async Task UnknownFlagReturnsExit2(params string[] args)
    {
        var (code, printed, errors) = await View("", args);
        Assert.Equal((2, ""), (code, printed));
        Assert.StartsWith("Senn: looks at a server", errors);
        Assert.Contains("senn view", errors);
    }

    /// <summary>The page has a button only for the answers of this list, and Senn has to take each of them.</summary>
    [Fact]
    public async Task ItNamesTheAnswersThatThereAre()
    {
        using var server = new SeenServer();
        await server.Visit(Ss(Tcp("nc", 9100)));
        var view = JsonNode.Parse((await View(server.Data)).Out)!;
        Assert.Equal(Enum.GetValues<Answers.ReplyValue>().Length, view["answers"]!.AsArray().Count);
    }
}
