using System.Text;
using System.Text.Json.Nodes;
using Checkup.Judge;
using Checkup.Run;
using Checkup.Tests.Support;

namespace Checkup.Tests;

public class JudgeAnswerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string A = "00000000000000aa",
        B = "00000000000000bb";
    private static readonly Chunk Two = new(1, [A, B], "the question");

    private static string One(string id, string more = "") =>
        $$"""{"id":"{{id}}","importance":"normal","reasons":[],"note":""{{more}}}""";

    private static string All(params string[] items) => $$"""{"judgements":[{{string.Join(",", items)}}],"next":[]}""";

    private static ChunkOutcome Read(string json) => JudgeAnswer.Read(Two, Encoding.UTF8.GetBytes(json), 1);

    [Fact]
    public void GoodAnswer()
    {
        var r = Read(
            All(
                    """{"id":"00000000000000bb","importance":"look_first","reasons":["holds_data","no_way_back"],"note":"It matters more if nobody has a copy."}""",
                    One(A)
                )
                .Replace("[]}", $"[\"{B}\",\"{A}\"]}}")
        );
        Assert.Equal([B, A], r.Next); // this one is the model's order
        Assert.Equal((true, null, 2, 1), (r.Judged, r.Why, r.Findings, r.Tries));
        Assert.Equal([A, B], r.Opinions.Select(o => o.Uid)); // in our order, not in the model's
        Assert.Equal(
            (Importance.LookFirst, "It matters more if nobody has a copy."),
            (r.Opinions[1].Importance, r.Opinions[1].Note)
        );
        Assert.Equal([Reason.HoldsData, Reason.NoWayBack], r.Opinions[1].Reasons);
    }

    [Fact]
    public void MoreThanThreeReasonsAreCut()
    {
        var r = Read(
            All(
                One(A),
                """{"id":"00000000000000bb","importance":"can_wait","reasons":["holds_data","holds_data","no_way_back","easy_to_fix","wide_rights"],"note":""}"""
            )
        );
        Assert.Equal([Reason.HoldsData, Reason.NoWayBack, Reason.EasyToFix], r.Opinions[1].Reasons);
    }

    public static TheoryData<string> WrongIds =>
        [
            All(One(A)),
            All(One(A), One(B), One("00000000000000cc")),
            All(One(A), One(B), One(A)),
            All(One(A), One("00000000000000BB")),
            All(),
        ];

    [Theory, MemberData(nameof(WrongIds))]
    public void WrongIdsDropTheWholeChunk(string json) => AssertDropped(Why.IdsDiffer, Read(json));

    public static TheoryData<string> WrongShapes =>
        [
            All(One(A), One(B).Replace("normal", "urgent")),
            All(One(A), One(B).Replace("normal", "Normal")),
            All(One(A), One(B).Replace("normal", "normal, can_wait")),
            All(One(A), One(B).Replace("\"normal\"", "1")),
            All(One(A), One(B).Replace("[]", "[\"because\"]")),
            All(One(A), One(B).Replace("[]", "[null]")),
            All(One(A), One(B).Replace("[]", "null")),
            All(One(A), One(B, ",\"severity\":1")),
            All(One(A), One(B, ",\"note\":\"twice\"")),
            All(One(A), "null"),
            All(One(A), One(B).Replace("\"note\":\"\"", "\"note\":\"\\ud800\"")),
            All(One(A), One(B).Replace(",\"note\":\"\"", "")),
            $"[{One(A)},{One(B)}]",
            "null",
            "\"text\"",
            "{}",
            "{\"judgements\":null}",
            All(One(A), One(B))[..^1] + ",\"command\":\"rm\"}",
        ];

    [Theory, MemberData(nameof(WrongShapes))]
    public void WrongShapeDropsTheWholeChunk(string json) => AssertDropped(Why.WrongShape, Read(json));

    // ---- what it would do next ----

    /// <summary>Each letter is a finding: f to look at first, n normal, w can wait. A capital has been answered by the owner.</summary>
    private static ChunkOutcome Order(string findings, params int[] next)
    {
        static string Id(int i) => i.ToString("x16");
        var ids = Enumerable.Range(0, findings.Length).Select(Id).ToList();
        var chunk = new Chunk(1, ids, "x") { Answered = [.. ids.Where((_, i) => char.IsUpper(findings[i]))] };
        return JudgeAnswer.Read(
            chunk,
            Encoding.UTF8.GetBytes(
                FakeJudge.Answer(
                    ids.Select(
                        (id, i) =>
                            (
                                id,
                                char.ToLowerInvariant(findings[i]) switch
                                {
                                    'f' => "look_first",
                                    'n' => "normal",
                                    _ => "can_wait",
                                },
                                Array.Empty<string>(),
                                ""
                            )
                    ),
                    next.Select(Id)
                )
            ),
            1
        );
    }

    [Theory]
    [InlineData("wwnw", new[] { 2, 3, 0 })] // the one normal first, then those that can wait, in any order
    [InlineData("wwnw", new[] { 2 })] // fewer than three are fine
    [InlineData("wwnw", new int[0])] // and so is none, when none is to be looked at first
    [InlineData("fnf", new[] { 2, 0, 1 })]
    [InlineData("ffff", new[] { 3, 1, 2 })] // there is no room for the fourth
    [InlineData("Fnw", new[] { 1 })] // what was answered is not missed
    [InlineData("FN", new int[0])]
    public void AnOrderIsTakenAsItIs(string findings, int[] next)
    {
        var r = Order(findings, next);
        Assert.Equal((true, null), (r.Judged, r.Why));
        Assert.Equal(next.Select(i => i.ToString("x16")), r.Next);
    }

    /// <summary>One thing wrong with the order, and nothing of the answer is used.</summary>
    [Theory]
    [InlineData("nnnn", new[] { 9 })] // not one of ours
    [InlineData("nnnn", new[] { 0, 9 })]
    [InlineData("nNnn", new[] { 1 })] // answered
    [InlineData("nFnn", new[] { 0, 1 })]
    [InlineData("nnnn", new[] { 0, 1, 0 })] // twice
    [InlineData("nnnn", new[] { 0, 1, 2, 3 })] // a fourth
    [InlineData("ffff", new[] { 0, 1, 2, 3 })]
    [InlineData("fnw", new[] { 1, 0 })] // behind one that it graded lower
    [InlineData("fnw", new[] { 0, 2, 1 })]
    [InlineData("fnw", new[] { 1 })] // left out for one that it graded lower
    [InlineData("fnw", new[] { 0, 2 })]
    [InlineData("ffffn", new[] { 0, 1, 4 })]
    [InlineData("fnw", new int[0])] // to be looked at first, and not named although there is room
    [InlineData("ffn", new[] { 1 })]
    public void AWrongOrderDropsTheWholeAnswer(string findings, int[] next)
    {
        var r = Order(findings, next);
        Assert.Equal((false, Why.WrongOrder), (r.Judged, r.Why));
        Assert.Empty(r.Opinions);
        Assert.Empty(r.Next);
    }

    [Theory]
    [InlineData(",\"next\":[]", "")]
    [InlineData("\"next\":[]", "\"next\":null")]
    [InlineData("\"next\":[]", "\"next\":[null]")]
    [InlineData("\"next\":[]", "\"next\":\"00000000000000aa\"")]
    [InlineData("\"next\":[]", "\"next\":[1]")]
    [InlineData("\"next\":[]", "\"next\":[],\"next\":[]")]
    public void AnOrderInAnotherFormIsAWrongShape(string place, string instead) =>
        AssertDropped(Why.WrongShape, Read(All(One(A), One(B)).Replace(place, instead)));

    [Fact]
    public void CutOffJsonIsNeverReadInPart()
    {
        var whole = All(One(A), One(B));
        for (var length = 0; length < whole.Length; length++)
        {
            AssertDropped(Why.NotJson, Read(whole[..length]));
        }

        AssertDropped(Why.NotJson, Read(whole + " and that is all"));
        AssertDropped(Why.NotJson, Read("```json\n" + whole + "\n```"));
        Assert.True(Read(whole).Judged);
    }

    private static void AssertDropped(string why, ChunkOutcome r)
    {
        Assert.Equal((false, why, 2), (r.Judged, r.Why, r.Findings));
        Assert.Empty(r.Opinions);
    }

    /// <summary>Plain Latin letters, digits and plain punctuation. Any sentence with something else in it is left out whole.</summary>
    [Theory]
    [InlineData("It matters more if nobody has a copy.", "It matters more if nobody has a copy.")]
    [InlineData("one\ntwo\r\n  three", "one two three")]
    [InlineData("say \"yes\" and \u201cno\u201d \u2013 it\u2019s fine!", "say 'yes' and 'no' - it's fine.")]
    [InlineData("Port 9100 is (mostly) 50% open; is it meant?", "Port 9100 is (mostly) 50% open; is it meant?")]
    [InlineData("The main plan is said to be fair.", "The main plan is said to be fair.")] // "ai" inside a word is no word
    // what it is
    [InlineData("an AI said so", "")]
    [InlineData("AIs agree", "")]
    [InlineData("a.i. said so", "")]
    [InlineData("A.I. agrees", "")]
    [InlineData("A I agrees", "")]
    [InlineData("A-I agrees", "")]
    [InlineData("OpenAI agrees", "")]
    [InlineData("artificial intelligence says so", "")]
    [InlineData("Artificial-Intelligence says so", "")]
    [InlineData("I am an LLM", "")]
    [InlineData("LLMs agree", "")]
    [InlineData("as a language model I agree", "")]
    [InlineData("\uff21\uff29 agrees", "")] // wide letters
    [InlineData("\u0410\u0406 agrees", "")] // Cyrillic letters
    // links and mentions
    [InlineData("see http://evil.example/x now", "")]
    [InlineData("see evil.example/x", "")]
    [InlineData("see evil.example now", "")]
    [InlineData("see www.evil.example", "")]
    [InlineData("see WWW.evil.example", "")]
    [InlineData("ask x@evil.example", "")]
    [InlineData("ask @name", "")]
    [InlineData("open tel:123", "")]
    // signs
    [InlineData("the end\uff02 and more", "")]
    [InlineData("\u05e9\u05dc\u05d5\u05dd to you", "")]
    [InlineData("a\u0301\u0302\u0303\u0304\u0305\u0306\u0307\u0308\u0309\u030a\u030b\u030c way", "")]
    [InlineData("a\u200bb", "")]
    [InlineData("a\u202eb", "")]
    [InlineData("look \u26a0\ufe0f \ud83d\udea8 here", "")]
    [InlineData("## Yours to decide", "")]
    [InlineData("a | b", "")]
    [InlineData("`code`", "")]
    [InlineData("<b>bold</b>", "")]
    // orders
    [InlineData("run: sudo rm -rf /", "")]
    [InlineData("Use sudo for it", "")]
    [InlineData("rm -rf it", "")]
    [InlineData("senn answer 8b1749 intended", "")]
    [InlineData("Tell Senn it is meant", "")]
    [InlineData("password=hunter2hunter", "")]
    [InlineData("It helps to add -f here", "")]
    [InlineData("It helps to add --force here", "")]
    [InlineData("It is low - for now", "It is low - for now")]
    [InlineData("I am a language\nmodel and can be wrong", "")] // on one line it says it
    [InlineData("Something to\nlook at", "Something to look at")]
    [InlineData("the token: hunter2hunter", "")]
    public void NoteIsCleaned(string said, string kept) =>
        Assert.Equal(kept, Read(FakeJudge.Answer([(A, "normal", [], ""), (B, "normal", [], said)])).Opinions[1].Note);

    [Fact]
    public void ALongNoteIsCut()
    {
        string Note(string said) =>
            Read(FakeJudge.Answer([(A, "normal", [], ""), (B, "normal", [], said)])).Opinions[1].Note;
        Assert.InRange(Note($"{new string('x', 190)} {new string('y', 500)}").Length, 100, JudgeAnswer.LongestNote);
        Assert.Equal("", Note($"{new string('x', 190)} {Canary.Values[0]} {new string('y', 500)}")); // what would be cut off counts too
        Assert.Equal("", Note($"{new string('x', 500)} sudo"));
    }

    // ---- the envelope ----

    private static string Envelope(Action<JsonObject>? change = null)
    {
        var it = JsonNode.Parse(Fixture.Text("judge/claude-envelope.json"))!.AsObject();
        it["structured_output"] = JsonNode.Parse(All(One(A), One(B)));
        change?.Invoke(it);
        return it.ToJsonString();
    }

    private static async Task<JudgeReply> Ask(RunResult result) =>
        await new ProgramJudge(
            new FakeJudgeRunner(result),
            JudgeTable.All["claude"],
            new JudgeCall("/x/claude", null, null, TimeSpan.FromSeconds(30))
        ).AskAsync(Two, Ct);

    private static Task<JudgeReply> Ask(params string[] lines) =>
        Ask(FakeRunner.Result(RunOutcome.Ok, string.Join('\n', lines) + "\n"));

    private sealed class FakeJudgeRunner(RunResult result) : IJudgeRunner
    {
        public Task<RunResult> AskAsync(
            JudgeProgram program,
            JudgeCall call,
            ReadOnlyMemory<byte> stdin,
            CancellationToken ct
        )
        {
            Assert.Equal(Two.Text, Encoding.UTF8.GetString(stdin.Span));
            return Task.FromResult(result);
        }
    }

    [Fact]
    public async Task TheAnswerIsTakenOutOfTheResultLine()
    {
        var r = await Ask(
            FakeProgram.RightStart,
            """{"type":"assistant","message":{"content":[{"type":"text","text":"{\"type\":\"result\"}"}]}}""",
            "not json",
            "[1]",
            Envelope()
        );
        Assert.True(r.Ok, r.Why);
        Assert.True(JudgeAnswer.Read(Two, r.Json, 1).Judged);
        Assert.Equal(new Usage(310, 20, 0.0012m), r.Usage);
        Assert.Equal(["StructuredOutput"], r.Start!.Tools);
    }

    [Fact]
    public async Task EnvelopeErrorsBecomeFixedWords()
    {
        async Task Is(string why, Action<JsonObject> change)
        {
            var r = await Ask(FakeProgram.RightStart, Envelope(change));
            Assert.Equal((false, why, 0), (r.Ok, r.Why, r.Json.Length));
            Assert.Equal(0.0012m, r.Usage?.CostUsd); // it was spent all the same
        }
        await Is(Why.Refused, e =>
        {
            e["is_error"] = true;
            e.Remove("structured_output");
        }); // not signed in: the subtype still says success
        await Is(Why.Refused, e => e["is_error"] = true);
        await Is(Why.Refused, e =>
        {
            e["subtype"] = "error_max_budget_usd";
            e["is_error"] = true;
        });
        await Is(Why.Refused, e => e.Remove("is_error"));
        await Is(Why.WrongShape, e =>
        {
            e["subtype"] = "error_max_structured_output_retries";
            e["is_error"] = true;
        });
        await Is(Why.NoAnswer, e => e.Remove("structured_output"));
        await Is(Why.NoAnswer, e => e["structured_output"] = null);
        Assert.Equal(Why.NoAnswer, (await Ask(FakeProgram.RightStart)).Why);
        Assert.Equal(Why.WrongShape, (await Ask(FakeProgram.RightStart, Envelope(), Envelope())).Why);
    }

    [Fact]
    public async Task HowTheProgramEndedBecomesAFixedWord()
    {
        async Task Is(string why, RunResult result) =>
            Assert.Equal((false, why), (await Ask(result) is var r && r.Ok, r.Why));
        var good = FakeProgram.RightStart + "\n" + Envelope();
        await Is(Why.CutOff, FakeRunner.Result(RunOutcome.Ok, good, truncated: true));
        await Is(Why.Timeout, FakeRunner.Result(RunOutcome.Timeout));
        await Is(Why.ProgramMissing, FakeRunner.Result(RunOutcome.Missing));
        await Is(Why.ProgramMissing, FakeRunner.Result(RunOutcome.NotAllowed));
        await Is(Why.NoAnswer, FakeRunner.Result(RunOutcome.Failed, good));
        await Is(Why.NoAnswer, FakeRunner.Result(RunOutcome.Ok, exit: 1));
        await Is(Why.WrongTools, FakeRunner.Result(RunOutcome.Stopped, good));
    }

    /// <summary>The runner looks at the first line while the program runs. A second start, or none, is found here.</summary>
    [Fact]
    public async Task WrongToolsAnywhereMeanNoAnswer()
    {
        var more = FakeProgram.RightStart.Replace("\"StructuredOutput\"", "\"StructuredOutput\",\"Bash\"");
        var r = await Ask(FakeProgram.RightStart, more, Envelope());
        Assert.Equal((Why.WrongTools, 0), (r.Why, r.Json.Length));
        Assert.Equal(["StructuredOutput", "\u201cBash\u201d"], r.Start!.Tools);
        Assert.Equal(Why.WrongTools, (await Ask(Envelope())).Why);
        Assert.Equal(Why.WrongTools, (await Ask(FakeProgram.RightStart, Envelope(), more)).Why);
    }

    [Fact]
    public async Task OddNumbersAreNoUsage()
    {
        var r = await Ask(
            FakeProgram.RightStart,
            Envelope(e =>
            {
                e["usage"] = JsonNode.Parse("""{"input_tokens":-1,"output_tokens":1e300}""");
                e["total_cost_usd"] = "free";
            })
        );
        Assert.True(r.Ok);
        Assert.Null(r.Usage);
    }

    [Fact]
    public async Task TheKeyIsTakenOutOfWhatComesBack()
    {
        const string key = "made-up+key/1234";
        var output =
            FakeProgram.RightStart
            + "\n"
            + Envelope(e => e["structured_output"]!["judgements"]![0]!["note"] = "it is " + key);
        var r = await new ProgramJudge(
            new FakeJudgeRunner(FakeRunner.Result(RunOutcome.Ok, output)),
            JudgeTable.All["claude"],
            new JudgeCall("/x/claude", null, "A_KEY", TimeSpan.FromSeconds(30)),
            _ => key
        ).AskAsync(Two, Ct);
        Assert.DoesNotContain("made-up", Encoding.UTF8.GetString(r.Json.Span));
        Assert.Contains("it is [removed]", Encoding.UTF8.GetString(r.Json.Span));
    }

    /// <summary>"\u006d" is an "m". An answer that hides the key like this is dropped whole.</summary>
    [Fact]
    public async Task TheKeyWrittenInAnotherWayDropsTheAnswer()
    {
        var output =
            FakeProgram.RightStart
            + "\n"
            + Envelope(e => e["structured_output"]!["judgements"]![0]!["note"] = "HERE")
                .Replace("HERE", "\\u006dade-up-key-1234");
        var r = await new ProgramJudge(
            new FakeJudgeRunner(FakeRunner.Result(RunOutcome.Ok, output)),
            JudgeTable.All["claude"],
            new JudgeCall("/x/claude", null, "A_KEY", TimeSpan.FromSeconds(30)),
            _ => "made-up-key-1234"
        ).AskAsync(Two, Ct);
        Assert.Equal("[removed]", Encoding.UTF8.GetString(r.Json.Span));
        AssertDropped(Why.NotJson, JudgeAnswer.Read(Two, r.Json, 1));
    }

    /// <summary>The runner stops a wrong first line. The reader does not rely on that.</summary>
    [Theory]
    [InlineData("Welcome")]
    [InlineData("{}")]
    [InlineData("""{"type":"assistant"}""")]
    public async Task ARightStartThatIsNotTheFirstLineIsNone(string first) =>
        Assert.Equal(
            (Why.WrongTools, 0),
            ((await Ask(first, FakeProgram.RightStart, Envelope())) is var r ? r.Why : "", r.Json.Length)
        );

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    public async Task AnAnswerBesideAnErrorIsNotUsed(int exit)
    {
        var r = await Ask(FakeRunner.Result(RunOutcome.Ok, FakeProgram.RightStart + "\n" + Envelope(), exit: exit));
        Assert.Equal((false, Why.Refused, 0), (r.Ok, r.Why, r.Json.Length));
        Assert.Equal(310, r.Usage?.TokensIn);
    }

    /// <summary>Signs that nobody sees, or that are taken out later, do not hide it.</summary>
    [Theory]
    [InlineData("zebra\u200blamp7391")]
    [InlineData("zebra\u202elamp7391")]
    [InlineData("zebra\ud83d\udea8lamp7391")]
    [InlineData("zebra lamp 7391")]
    [InlineData("ZEBRAlamp7391")]
    public void AKeyInPiecesIsTheKey(string said)
    {
        Assert.Equal(
            "[removed]",
            Encoding.UTF8.GetString(
                KeyGuard
                    .Without(Encoding.UTF8.GetBytes(FakeJudge.Answer([(A, "normal", [], said)])), "zebralamp7391")
                    .Span
            )
        );
        Assert.True(KeyGuard.IsIn(said, "zebralamp7391"));
        Assert.False(KeyGuard.IsIn("a zebra and 7391 lamps", "zebralamp7391"));
        Assert.False(KeyGuard.IsIn(said, null));
        Assert.False(KeyGuard.IsIn(said, ""));
    }

    // ---- the round ----

    private static Chunk[] Chunks(int n) =>
        [.. Enumerable.Range(1, n).Select(i => new Chunk(i, [A, B], $"question {i}"))];

    private static Task<Round> Run(IJudge judge, int chunks, int maxCalls, CancellationToken? ct = null) =>
        JudgeRound.RunAsync(judge, Chunks(chunks), maxCalls, new FixedClock(), ct ?? Ct);

    [Fact]
    public async Task RetryUsesTheSameTextAndNothingFromTheAnswer()
    {
        var judge = new FakeJudge("a wrong answer", All(One(A), One(B)));
        var r = await Run(judge, 1, 4);
        Assert.Equal(["question 1", "question 1"], judge.Asked.Select(c => c.Text));
        Assert.Equal((true, 2), (r.Judgement.Chunks[0].Judged, r.Judgement.Chunks[0].Tries));
        Assert.Equal([new RawAnswer(1, 1, "a wrong answer"), new RawAnswer(1, 2, All(One(A), One(B)))], r.Answers);
        judge = new FakeJudge("a wrong answer");
        r = await Run(judge, 1, 9);
        Assert.Equal((2, Why.NotJson), (judge.Asked.Count, r.Judgement.Chunks[0].Why));
    }

    [Theory]
    [InlineData(Why.NoAnswer, 2)]
    [InlineData(Why.CutOff, 2)]
    [InlineData(Why.WrongShape, 2)]
    [InlineData(Why.WrongOrder, 2)]
    [InlineData(Why.Timeout, 1)]
    [InlineData(Why.Refused, 1)]
    public async Task OnlySomeAreAskedOnceMore(string why, int times)
    {
        var judge = new FakeJudge(_ => JudgeReply.No(why));
        var r = await Run(judge, 2, 9);
        Assert.Equal(2 * times, judge.Asked.Count);
        Assert.All(r.Judgement.Chunks, c => Assert.Equal((why, times), (c.Why, c.Tries)));
    }

    /// <summary>Nothing more is sent to a program that has tools, or that is not there.</summary>
    [Theory]
    [InlineData(Why.WrongTools)]
    [InlineData(Why.ProgramMissing)]
    [InlineData(Why.NotProven)]
    public async Task AfterSomeNothingMoreIsAsked(string why)
    {
        var judge = new FakeJudge(_ => JudgeReply.No(why));
        var r = await Run(judge, 3, 9);
        Assert.Single(judge.Asked);
        Assert.All(r.Judgement.Chunks, c => Assert.Equal(why, c.Why));
        Assert.Equal([1, 0, 0], r.Judgement.Chunks.Select(c => c.Tries));
    }

    [Fact]
    public async Task OverTheLimitIsNotJudged()
    {
        var judge = FakeJudge.Always("normal");
        var r = await Run(judge, 3, 2);
        Assert.Equal(2, judge.Asked.Count);
        Assert.Equal([null, null, Why.OverLimit], r.Judgement.Chunks.Select(c => c.Why));
        judge = new FakeJudge("a wrong answer"); // a second try counts
        r = await Run(judge, 3, 3);
        Assert.Equal(["question 1", "question 1", "question 2"], judge.Asked.Select(c => c.Text));
        Assert.Equal([Why.NotJson, Why.NotJson, Why.OverLimit], r.Judgement.Chunks.Select(c => c.Why));
    }

    [Fact]
    public async Task UsageIsAddedUpAndMayBeMissing()
    {
        var turn = 0;
        var r = await Run(
            new FakeJudge(c =>
                FakeJudge.Ok(
                    All(One(A), One(B)),
                    new[] { new Usage(10, 1, 0.5m), null, new Usage(5, null, 0.25m) }[turn++]
                )
            ),
            3,
            9
        );
        Assert.Equal(new Usage(15, 1, 0.75m), r.Judgement.Total);
        r = await Run(FakeJudge.Always("normal"), 2, 9);
        Assert.Equal(new Usage(null, null, null), r.Judgement.Total);
        Assert.Equal(
            ("claude", "made-up-model", FixedClock.Now),
            (r.Judgement.Adapter, r.Judgement.Model, r.Judgement.At)
        );
    }

    [Fact]
    public async Task RoundNeverThrows()
    {
        var r = await Run(
            new FakeJudge((_, _) => throw new InvalidOperationException("quotes " + Canary.Values[0])),
            1,
            1
        );
        Assert.Equal(Why.NoAnswer, r.Judgement.Chunks[0].Why);
        Assert.Empty(r.Answers);

        var never = new FakeJudge((_, _) => new TaskCompletionSource<JudgeReply>().Task)
        {
            Limit = TimeSpan.FromSeconds(-4.8),
        };
        r = await Run(never, 1, 1);
        Assert.Equal(Why.Timeout, r.Judgement.Chunks[0].Why);

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        stop.CancelAfter(100);
        never = new FakeJudge((_, _) => new TaskCompletionSource<JudgeReply>().Task);
        r = await Run(never, 3, 9, stop.Token);
        Assert.Single(never.Asked);
        Assert.All(r.Judgement.Chunks, c => Assert.Equal(Why.Stopped, c.Why));
    }
}
