using System.Text.Json;
using Checkup.Records;
using Checkup.Tests.Support;

namespace Checkup.Tests;

public class AnswerCommandTests
{
    private const string Rule = "R-REACH-02";
    private static readonly FindingRecord Port = Build.Record(
        Rule,
        "tcp/0.0.0.0/9100",
        "host.listeners",
        title: "A program listens on port 9100"
    );

    internal static async Task<(int Code, string Out, string Errors)> Cli(
        string data,
        DateTimeOffset at,
        params string[] args
    )
    {
        var (output, errors) = (new StringWriter(), new StringWriter());
        var code = await Program.RunAsync(
            [.. args, "--data", data],
            output,
            errors,
            (_, _) => throw new InvalidOperationException("an answer needs no other program"),
            new FixedClock(at),
            [],
            TestContext.Current.CancellationToken
        );
        return (code, output.ToString(), errors.ToString());
    }

    private static Task<(int Code, string Out, string Errors)> Cli(TempTree data, params string[] args) =>
        Cli(data.Root, Build.Now, args);

    private static TempTree With(params FindingRecord[] records)
    {
        var data = new TempTree();
        new RecordStore(data.Root).SaveVisit(Build.Visit("one", records));
        return data;
    }

    private static FindingRecord Named(string uid, string title) =>
        Port with
        {
            FindingInfo = Port.FindingInfo with { Uid = uid, Title = title },
        };

    private static string FileOf(TempTree data, string uid) => Path.Combine(data.Root, "answers", uid + ".json");

    private static string[] Past(TempTree data) =>
        Directory.Exists(Path.Combine(data.Root, "answers/past"))
            ? [.. Directory.EnumerateFiles(Path.Combine(data.Root, "answers/past")).Order()]
            : [];

    private static JsonElement Read(string file) => JsonDocument.Parse(File.ReadAllText(file)).RootElement;

    private static string Uid => Port.FindingInfo.Uid;

    [Fact]
    public async Task IntendedIsSaved()
    {
        using var data = With(Port);
        var r = await Cli(data, "answer", Uid, "intended", "--why", "the monitoring asks it");
        Assert.Equal((0, ""), (r.Code, r.Errors));
        Assert.Contains("A program listens on port 9100", r.Out);
        var file = FileOf(data, Uid);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
        Assert.All(["answers"], f =>
            Assert.Equal((UnixFileMode)0b111_000_000, File.GetUnixFileMode(Path.Combine(data.Root, f)))
        );
        var reply = Read(file);
        Assert.Equal(
            (Uid, "intended", "the monitoring asks it", Rule, "tcp/0.0.0.0/9100"),
            (Text("uid"), Text("value"), Text("why"), Text("rule_id"), Text("subject"))
        );
        Assert.Equal(Build.Now, reply.GetProperty("at").GetDateTimeOffset());
        Assert.Equal(3, reply.GetProperty("seen").GetProperty("severity_id").GetInt32());
        Assert.Equal("0.0.0.0", reply.GetProperty("seen").GetProperty("facts").GetProperty("address").GetString());
        string? Text(string name) => reply.GetProperty(name).GetString();
    }

    [Fact]
    public async Task ShortIdWorksWhenUnique()
    {
        using var data = With(Port);
        Assert.Equal(2, (await Cli(data, "answer", Uid[..5], "wrong")).Code);
        Assert.False(File.Exists(FileOf(data, Uid)));
        Assert.Equal(0, (await Cli(data, "answer", Uid[..6].ToUpperInvariant(), "wrong")).Code);
        Assert.Equal("wrong", Read(FileOf(data, Uid)).GetProperty("value").GetString());
    }

    [Fact]
    public async Task AmbiguousIdListsBoth()
    {
        using var data = With(Named("abcdef0000000001", "The first one"), Named("abcdef0000000002", "The second one"));
        var r = await Cli(data, "answer", "abcdef", "intended");
        Assert.Equal(2, r.Code);
        Assert.All(["abcdef0000000001", "The first one", "abcdef0000000002", "The second one"], t =>
            Assert.Contains(t, r.Errors)
        );
        Assert.False(Directory.Exists(Path.Combine(data.Root, "answers")));
    }

    [Theory]
    [InlineData("0000000000000000")]
    [InlineData("../../etc/passwd")]
    [InlineData("nothex")]
    public async Task UnknownIdSaysWhereIdsAre(string id)
    {
        using var data = With(Port);
        var r = await Cli(data, "answer", id, "intended");
        Assert.Equal(2, r.Code);
        Assert.Contains("Everything we saw", r.Errors);
        Assert.False(Directory.Exists(Path.Combine(data.Root, "answers")));
    }

    [Fact]
    public async Task GoneFindingCannotBeAnswered()
    {
        using var data = With(Port with { StatusId = FindingRecord.Gone });
        var r = await Cli(data, "answer", Uid, "intended");
        Assert.Equal(2, r.Code);
        Assert.Contains("gone", r.Errors);
        Assert.False(File.Exists(FileOf(data, Uid)));
    }

    [Fact]
    public async Task ClearMovesItToPast()
    {
        using var data = With(Port);
        await Cli(data, "answer", Uid, "intended");
        Assert.Equal(0, (await Cli(data, "answer", Uid[..6], "clear")).Code);
        Assert.False(File.Exists(FileOf(data, Uid)));
        Assert.StartsWith(Uid + ".", Path.GetFileName(Assert.Single(Past(data))));
        var again = await Cli(data, "answer", Uid, "clear");
        Assert.Equal(2, again.Code);
        Assert.NotEmpty(again.Errors);
    }

    /// <summary>The way back must not depend on a record that can be damaged or gone.</summary>
    [Fact]
    public async Task ClearNeedsNoRecord()
    {
        using var data = With(Port);
        await Cli(data, "answer", Uid, "intended");
        File.Delete(Path.Combine(data.Root, "records", Uid + ".json"));
        Assert.Equal(0, (await Cli(data, "answer", Uid[..6], "clear")).Code);
        Assert.Single(Past(data));
    }

    [Fact]
    public async Task AnsweringAgainReplaces()
    {
        using var data = With(Port);
        foreach (var word in new[] { "intended", "wrong", "intended" }) // all at the same moment by the clock
        {
            Assert.Equal(0, (await Cli(data, "answer", Uid, word)).Code);
        }

        Assert.Equal("intended", Read(FileOf(data, Uid)).GetProperty("value").GetString());
        Assert.Equal(["intended", "wrong"], Past(data).Select(f => Read(f).GetProperty("value").GetString()).Order());
    }

    [Fact]
    public async Task WhyIsCleaned()
    {
        using var data = With(Port);
        var why =
            "# **mine** [x](http://evil.example)\nnext \u202E"
            + Canary.Values[0]
            + " and "
            + Canary.Values[0].Insert(4, "\u200B")
            + " "
            + new string('y', 500);
        Assert.Equal(0, (await Cli(data, "answer", Uid, "intended", "--why", why)).Code);
        var kept = Read(FileOf(data, Uid)).GetProperty("why").GetString()!;
        Assert.InRange(kept.Length, 100, 200);
        Assert.DoesNotContain('\n', kept);
        Assert.DoesNotContain('\u202E', kept);
        Canary.AssertNone([
            .. Directory.EnumerateFiles(data.Root, "*", SearchOption.AllDirectories).Select(File.ReadAllText),
        ]);
    }

    [Fact]
    public async Task AnswersListsThem()
    {
        var other = Build.Record(Rule, "tcp/0.0.0.0/9200", "host.listeners", title: "Another one\u001b[31m");
        using var data = With(Port, other);
        Assert.Contains("not answered", (await Cli(data, "answers")).Out);
        await Cli(data, "answer", Uid, "intended");
        await Cli(data, "answer", other.FindingInfo.Uid, "wrong");
        var r = await Cli(data, "answers");
        Assert.Equal(0, r.Code);
        var line = Assert.Single(r.Out.Split('\n'), l => l.Contains(Uid));
        Assert.All(["A program listens on port 9100", "intended", "2030-03-05"], t => Assert.Contains(t, line));
        Assert.Contains("wrong", Assert.Single(r.Out.Split('\n'), l => l.Contains(other.FindingInfo.Uid)));
        Assert.DoesNotContain('\u001b', r.Out);
    }

    [Fact]
    public async Task ADamagedAnswerIsCountedAndNotLost()
    {
        using var data = With(Port);
        await Cli(data, "answer", Uid, "intended");
        File.WriteAllText(FileOf(data, Uid), "{ \"uid\": ");
        Assert.Contains("1", (await Cli(data, "answers")).Errors);
        Assert.Equal(0, (await Cli(data, "answer", Uid, "wrong")).Code);
        Assert.Equal("{ \"uid\": ", File.ReadAllText(Assert.Single(Past(data))));
    }

    [Fact]
    public async Task AnAnswerNobodyCanReadIsReplaced()
    {
        using var data = With(Port);
        await Cli(data, "answer", Uid, "intended");
        File.WriteAllBytes(FileOf(data, Uid), new byte[5 << 20]); // more than we read
        Assert.Equal(0, (await Cli(data, "answer", Uid, "wrong")).Code);
        Assert.Equal("wrong", Read(FileOf(data, Uid)).GetProperty("value").GetString());
        Assert.Equal(5 << 20, new FileInfo(Assert.Single(Past(data))).Length);
    }

    [Fact]
    public async Task OtherFilesAreNotAnswers()
    {
        using var data = With(Port);
        await Cli(data, "answer", Uid, "intended");
        File.Copy(FileOf(data, Uid), FileOf(data, "copy"));
        Assert.Equal("", (await Cli(data, "answers")).Errors);
    }

    [Fact]
    public async Task AReasonWeWouldNotHaveWrittenIsDamage()
    {
        foreach (var why in new[] { new string('x', 201), "a\\u001b[31mb" })
        {
            using var data = With(Port);
            await Cli(data, "answer", Uid, "intended", "--why", "mine");
            File.WriteAllText(FileOf(data, Uid), File.ReadAllText(FileOf(data, Uid)).Replace("\"mine\"", $"\"{why}\""));
            Assert.Contains("could not be read: 1", (await Cli(data, "answers")).Errors);
        }
    }

    [Fact]
    public async Task ItSaysWhatWasAccepted()
    {
        var known = Build.Record(Rule, "tcp/0.0.0.0/9100", "host.listeners", title: "A program listens on port 9100");
        known = known with
        {
            Unmapped = new Unmapped(
                known.Unmapped.Ours with
                {
                    Evidence =
                    [
                        Evidence.Of("host.listeners", Probes.Sight.Seen, Build.Now, ("process", "node_exporter")),
                    ],
                }
            ),
        };
        using var data = With(known);
        var r = await Cli(data, "answer", Uid, "intended", "--why", "\u200B");
        Assert.Contains("A program listens on port 9100 (severity: medium)", r.Out);
        Assert.Contains("another program listens there", r.Out); // what we ask again about, for this rule
        Assert.Contains("so we kept none", r.Out);
        Assert.DoesNotContain("reason", (await Cli(data, "answer", Uid, "intended", "--why", "mine")).Out);
    }

    [Theory]
    [InlineData("answer")]
    [InlineData("answer", "8b1749")]
    [InlineData("answer", "8b1749", "maybe")]
    [InlineData("answer", "8b1749", "intended", "--why")]
    [InlineData("answer", "8b1749", "clear", "--why", "x")]
    [InlineData("answer", "8b1749", "intended", "--root", "/")]
    [InlineData("answers", "all")]
    public async Task WrongCommandLineIsUsage(params string[] args)
    {
        using var data = With(Port);
        var errors = new StringWriter();
        Assert.Equal(
            2,
            await Program.RunAsync(
                args,
                new StringWriter(),
                errors,
                (_, _) => new FakeRunner([]),
                new FixedClock(),
                [],
                TestContext.Current.CancellationToken
            )
        );
        Assert.Contains("Usage:", errors.ToString());
        Assert.Contains("answer ID", errors.ToString());
    }

    [Fact]
    public async Task AFolderThatCannotBeWrittenSaysSo()
    {
        using var data = With(Port);
        data.Add("answers"); // a file where the folder should be
        var r = await Cli(data, "answer", Uid, "intended");
        Assert.Equal(1, r.Code);
        Assert.Contains(data.Root, r.Errors);
        Assert.Equal("", r.Out);
    }

    /// <summary>A link could make us write somewhere else.</summary>
    [Fact]
    public async Task AnswersBehindALinkAreRefused()
    {
        using var data = With(Port);
        using var elsewhere = new TempTree();
        Directory.CreateSymbolicLink(Path.Combine(data.Root, "answers"), elsewhere.Root);
        Assert.Equal(1, (await Cli(data, "answer", Uid, "intended")).Code);
        Assert.Empty(Directory.EnumerateFileSystemEntries(elsewhere.Root));
    }

    [Fact]
    public async Task NothingIsMadeWhereNothingWas()
    {
        using var place = new TempTree();
        var data = Path.Combine(place.Root, "none");
        Assert.Equal(2, (await Cli(data, Build.Now, "answer", Uid, "intended")).Code);
        Assert.Equal(0, (await Cli(data, Build.Now, "answers")).Code);
        Assert.False(Directory.Exists(data));
    }
}
