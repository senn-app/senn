using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Checkup.Judge;
using Checkup.Outside;
using Checkup.Records;
using Checkup.Run;
using Checkup.Tests.Support;
using Microsoft.AspNetCore.Http;

namespace Checkup.Tests;

public class HttpJudgeTests
{
    private const string Key = "zebra+lamp/7391-made-up";
    private static readonly Chunk One = new(1, ["00000000000000aa"], "the \"question\" <1>");
    private static readonly string Good = FakeJudge.Answer([("00000000000000aa", "normal", [], "Fine.")]);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Reply(string? content, string finish = "stop", string more = "") =>
        $$$"""{"choices":[{"index":0,"finish_reason":"{{{finish}}}","message":{"role":"assistant","content":{{{(content is null ? "null" : JsonSerializer.Serialize(content))}}}{{{more}}}}}],"usage":{"prompt_tokens":310,"completion_tokens":20}}""";

    private static JudgeSettings Settings(
        string url,
        string mode = "json_schema",
        string? extra = null,
        int limit = 30
    ) =>
        new("http", null, "made-up:8b", "A_KEY", limit, 4)
        {
            Url = url,
            Mode = mode,
            ExtraBody = extra,
        };

    private static async Task<(JudgeReply Reply, string Trail, LoopbackHttpServer.Asked[] Asked)> Ask(
        Func<HttpContext, string, Task> answer,
        Func<string, JudgeSettings>? settings = null,
        string? key = Key
    )
    {
        await using var server = await LoopbackHttpServer.Start(answer);
        var (trail, use) = (new MemoryStream(), (settings ?? (u => Settings(u)))(server.Url));
        var judge = new HttpJudge(Door.ToWhatAPersonNamed(HttpJudge.AddressOf(use)), use, _ => key, trail);
        var reply = await judge.AskAsync(One, Ct);
        return (reply, Encoding.UTF8.GetString(trail.ToArray()), [.. server.Requests]);
    }

    private static Task<(JudgeReply Reply, string Trail, LoopbackHttpServer.Asked[] Asked)> Ask(string answer) =>
        Ask((c, _) => c.Response.WriteAsync(answer));

    [Theory]
    [InlineData("json_schema", null)]
    [InlineData("json_object", null)]
    [InlineData("prompt", null)]
    [InlineData("prompt", """{"chat_template_kwargs":{"enable_thinking":false},"seed":1}""")]
    public async Task BodyPerMode(string mode, string? extra)
    {
        var r = await Ask((c, _) => c.Response.WriteAsync(Reply(Good)), u => Settings(u, mode, extra));
        var expected = new JsonObject
        {
            ["model"] = "made-up:8b",
            ["messages"] = new JsonArray(
                new JsonObject { ["role"] = "system", ["content"] = JudgePrompt.Policy },
                new JsonObject { ["role"] = "user", ["content"] = One.Text }
            ),
            ["stream"] = false,
        };
        if (mode == "json_schema")
        {
            expected["response_format"] = new JsonObject
            {
                ["type"] = "json_schema",
                ["json_schema"] = new JsonObject
                {
                    ["name"] = "judgements",
                    ["strict"] = true,
                    ["schema"] = JsonNode.Parse(JudgePrompt.Schema),
                },
            };
        }

        if (mode == "json_object")
        {
            expected["response_format"] = new JsonObject { ["type"] = "json_object" };
        }

        if (extra is not null)
        {
            (expected["chat_template_kwargs"], expected["seed"]) = (new JsonObject { ["enable_thinking"] = false }, 1);
        }

        var asked = Assert.Single(r.Asked);
        Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(asked.Body)), asked.Body);
        Assert.Equal(("POST", "/v1/chat/completions", "Bearer " + Key), (asked.Method, asked.Path, asked.Key));
        Assert.True(JudgeAnswer.Read(One, r.Reply.Json, 1).Judged);
        Assert.Equal(new Usage(310, 20, null), r.Reply.Usage);
    }

    [Fact]
    public async Task WithoutAKeyTheHeaderSaysNone() =>
        Assert.Equal("Bearer none", (await Ask((c, _) => c.Response.WriteAsync(Reply(Good)), key: null)).Asked[0].Key);

    [Fact]
    public async Task LengthIsCutOff()
    {
        Assert.Equal(Why.CutOff, (await Ask(Reply(Good, "length"))).Reply.Why);
        var r = await Ask(Reply(Good + new string(' ', 1 << 20)));
        Assert.Equal((Why.CutOff, 0), (r.Reply.Why, r.Reply.Json.Length));
    }

    [Fact]
    public async Task OnlyThinkingIsNoAnswer()
    {
        foreach (var content in new[] { null, "", " \n" })
        {
            Assert.Equal(
                Why.NoAnswer,
                (await Ask(Reply(content, more: $",\"reasoning_content\":{JsonSerializer.Serialize(Good)}"))).Reply.Why
            );
        }
    }

    [Theory]
    [InlineData("", Why.NotJson)]
    [InlineData("<html>", Why.NotJson)]
    [InlineData("[]", Why.WrongShape)]
    [InlineData("null", Why.WrongShape)]
    [InlineData("{}", Why.WrongShape)]
    [InlineData("""{"choices":[]}""", Why.WrongShape)]
    [InlineData("""{"choices":[{"message":null}]}""", Why.WrongShape)]
    [InlineData("""{"choices":[{"message":{"content":["x"]}}]}""", Why.NoAnswer)]
    [InlineData("""{"choices":[{"message":{"content":"\ud800"}}]}""", Why.WrongShape)]
    public async Task OddRepliesAreFixedWords(string reply, string why) =>
        Assert.Equal((false, why), ((await Ask(reply)).Reply is var r && r.Ok, r.Why));

    [Theory]
    [InlineData(400)]
    [InlineData(401)]
    [InlineData(500)]
    public async Task ErrorStatusIsRefusedAndItsBodyIsNotKept(int status)
    {
        var r = await Ask(
            (c, body) =>
            {
                c.Response.StatusCode = status;
                return c.Response.WriteAsync(Reply(Good) + body);
            }
        );
        Assert.Equal((false, Why.Refused, 0), (r.Reply.Ok, r.Reply.Why, r.Reply.Json.Length));
        Assert.Contains($"\"status\":{status}", r.Trail);
        Assert.Contains("\"bytes_in\":0", r.Trail);
    }

    [Fact]
    public async Task RedirectIsNotFollowed()
    {
        await using var other = await LoopbackHttpServer.Start((c, _) => c.Response.WriteAsync(Reply(Good)));
        await using var server = await LoopbackHttpServer.Start(
            (c, _) =>
            {
                c.Response.StatusCode = 307;
                c.Response.Headers.Location = other.Url + "/chat/completions";
                return Task.CompletedTask;
            }
        );
        // The one that is really used, not one made for the test.
        Assert.Equal(
            Why.Refused,
            (await HttpJudge.From(Settings(server.Url), new MemoryStream()).AskAsync(One, Ct)).Why
        );
        Assert.Single(server.Requests);
        Assert.Empty(other.Requests);
    }

    [Fact]
    public async Task SlowOrNotThere()
    {
        var r = await Ask(
            (c, _) =>
                Task.Delay(TimeSpan.FromSeconds(20), c.RequestAborted).ContinueWith(_ => { }, TaskScheduler.Default),
            u => Settings(u, limit: 1)
        );
        Assert.Equal(Why.Timeout, r.Reply.Why);
        string gone;
        await using (var server = await LoopbackHttpServer.Start((_, _) => Task.CompletedTask))
        {
            gone = server.Url;
        }

        Assert.Equal(Why.NoAnswer, (await HttpJudge.From(Settings(gone), new MemoryStream()).AskAsync(One, Ct)).Why);
    }

    private static async Task<(int Code, string Out, string Errors)> Cli(string data, params string[] args)
    {
        var (output, errors) = (new StringWriter(), new StringWriter());
        var code = await Program.RunAsync(
            [.. args, "--data", data],
            output,
            errors,
            (_, _) => throw new InvalidOperationException("this needs no visit"),
            new FixedClock(FixedClock.Now),
            [],
            Ct
        );
        return (code, output.ToString(), errors.ToString());
    }

    private static async Task Use(bool taken, string because, params string[] args)
    {
        using var data = TempTree.OnlyOurs();
        var r = await Cli(data.Root, ["judge", "use", "http", .. args]);
        Assert.Equal((taken ? 0 : 2, taken), (r.Code, File.Exists(Path.Combine(data.Root, "judge.json"))));
        Assert.Contains(because, taken ? r.Out : r.Errors);
    }

    [Theory]
    [InlineData("http://127.0.0.1:11434/v1", true)]
    [InlineData("http://127.8.8.8/v1", true)]
    [InlineData("http://localhost:11434/v1", true)]
    [InlineData("http://[::1]:11434/v1", true)]
    [InlineData("https://example.org/v1", true)]
    [InlineData("http://192.168.1.5:11434/v1", false)]
    [InlineData("http://example.org/v1", false)]
    [InlineData("http://localhost.example.org/v1", false)]
    [InlineData("http://127.0.0.1.example.org/v1", false)]
    public Task PlainHttpOnlyToThisMachine(string url, bool taken) =>
        Use(taken, taken ? url : "must be on this machine", "--url", url, "--model", "m");

    [Theory]
    [InlineData("https://anna:secret@example.org/v1", "must not hold a user name")]
    [InlineData("https://anna@example.org/v1", "must not hold a user name")]
    [InlineData("https://example.org/v1?key=abc", "before any ? or #")]
    [InlineData("https://example.org/v1?", "before any ? or #")]
    [InlineData("https://example.org/v1#x", "before any ? or #")]
    [InlineData("file:///etc/passwd", "--url")]
    [InlineData("example.org", "--url")]
    public Task UrlWithAPasswordIsRefused(string url, string because) =>
        Use(false, because, "--url", url, "--model", "m");

    [Fact]
    public async Task UseNeedsWhatItNeeds()
    {
        await Use(false, "--url", "--model", "m");
        await Use(false, "--model", "--url", "https://example.org/v1");
        await Use(
            false,
            "json_schema, json_object, prompt",
            "--url",
            "https://example.org/v1",
            "--model",
            "m",
            "--mode",
            "x"
        );
        await Use(false, "Usage:", "--url", "https://example.org/v1", "--model", "m", "--program", "/bin/sh");
        await Use(
            false,
            "could not read",
            "--url",
            "https://example.org/v1",
            "--model",
            "m",
            "--extra-body",
            "/nowhere"
        );
        await Use(false, "Nothing was changed", "--url", "https://example.org/v1", "--model", "m", "--limit", "1");
        await Use(true, "300 seconds", "--url", "https://example.org/v1", "--model", "m");
    }

    [Theory]
    [InlineData("""{"tools":[]}""", "\"tools\"")]
    [InlineData("""{"Tools":[]}""", "\"Tools\"")]
    [InlineData("""{"seed":1,"tool_choice":"auto"}""", "tool_choice")]
    [InlineData("""{"functions":[]}""", "functions")]
    [InlineData("""{"messages":[]}""", "messages")]
    [InlineData("""{"model":"x"}""", "model")]
    [InlineData("""{"stream":true}""", "stream")]
    [InlineData("""{"response_format":null}""", "response_format")]
    [InlineData("""{"\u0074ools":[]}""", "tools")]
    [InlineData("[]", "one JSON object")]
    [InlineData("""{"a":1,"a":2}""", "one JSON object")]
    [InlineData("""{"a":1} x""", "one JSON object")]
    [InlineData("""{"reasoning":"sk-abcdefghijklmnopqrstuvwxyz0123456789"}""", "looks like a secret")]
    [InlineData("""{"api_key":"x"}""", "\"api_key\"")]
    [InlineData("""{"web_search_options":{}}""", "\"web_search_options\"")]
    [InlineData("""{"plugins":[]}""", "\"plugins\"")]
    [InlineData("""{"models":[]}""", "\"models\"")]
    [InlineData("""{"provider":{}}""", "\"provider\"")]
    [InlineData("""{"route":"x"}""", "\"route\"")]
    [InlineData("""{"function_call":"auto"}""", "\"function_call\"")]
    [InlineData("""{"mcp_servers":[]}""", "\"mcp_servers\"")]
    [InlineData("""{"store":true}""", "\"store\"")]
    [InlineData("""{"n":2}""", "\"n\"")]
    [InlineData("""{"reasoning":{"tools":[]}}""", "\"tools\"")]
    [InlineData("""{"chat_template_kwargs":{"tool_choice":"auto"}}""", "\"tool_choice\"")]
    [InlineData("""{"chat_template_kwargs":{"a":{"b":[1,{"functions":[]}]}}}""", "\"functions\"")]
    [InlineData("""{"reasoning":{"function_call":"auto"}}""", "\"function_call\"")]
    [InlineData("""{"chat_template_kwargs":{"builtin_tools":["python"]}}""", "\"builtin_tools\"")]
    [InlineData("""{"chat_template_kwargs":{"Tools":[]}}""", "\"Tools\"")]
    [InlineData("""{"chat_template_kwargs":{"\u0074ools":[]}}""", "\"tools\"")]
    [InlineData("""{"reasoning":{"mcp_servers":[]}}""", "\"mcp_servers\"")]
    [InlineData("""{"reasoning":{"web_search":true}}""", "\"web_search\"")]
    [InlineData("""{"chat_template_kwargs":{"browser":true}}""", "\"browser\"")]
    [InlineData("""{"reasoning":{"code_interpreter":{}}}""", "\"code_interpreter\"")]
    [InlineData("""{"seed":1,"Temperature":0}""", "\"Temperature\"")]
    public async Task ExtraBodyCannotAddTools(string extra, string because)
    {
        using var file = new TempTree();
        await Use(
            false,
            because,
            "--url",
            "https://example.org/v1",
            "--model",
            "m",
            "--extra-body",
            file.Add("extra.json", extra)
        );
        await Use(
            false,
            "at most 4096 bytes",
            "--url",
            "https://example.org/v1",
            "--model",
            "m",
            "--extra-body",
            file.Add("long.json", $"{{\"a\":\"{new string('a', 4096)}\"}}")
        );
        await Use(
            true,
            "with an extra body",
            "--url",
            "https://example.org/v1",
            "--model",
            "m",
            "--extra-body",
            file.Add(
                "good.json",
                """{"chat_template_kwargs":{"enable_thinking":false},"reasoning_effort":"none","reasoning":{"enabled":false},"temperature":0,"seed":1,"max_tokens":4000,"max_completion_tokens":4000,"top_p":1}"""
            )
        );
    }

    /// <summary>A key read from a file often ends with the line. Nothing is sent then.</summary>
    [Theory]
    [InlineData("made-up\n")]
    [InlineData("made\r\nX-Other: 1")]
    [InlineData("m\u00e4de-up")]
    public async Task AKeyThatCannotBeSentIsSaid(string key)
    {
        var r = await Ask((c, _) => c.Response.WriteAsync(Reply(Good)), key: key);
        Assert.Equal((false, Why.BadKey), (r.Reply.Ok, r.Reply.Why));
        Assert.Empty(r.Asked);
        Assert.Contains("\"bytes_out\":0", r.Trail);
        Assert.Equal("the key in the variable cannot be used", Notes.Wording.All["opinion.why." + Why.BadKey]);
    }

    [Fact]
    public async Task WhereNobodyAnswersNothingWasSent()
    {
        string gone;
        await using (var server = await LoopbackHttpServer.Start((_, _) => Task.CompletedTask))
        {
            gone = server.Url;
        }

        var trail = new MemoryStream();
        await HttpJudge.From(Settings(gone), trail).AskAsync(One, Ct);
        Assert.Contains("\"bytes_out\":0", Encoding.UTF8.GetString(trail.ToArray()));
    }

    /// <summary>The whole program, started where a proxy is named.</summary>
    [Fact]
    public async Task AProxyInTheEnvironmentIsNotUsed()
    {
        await using var proxy = await LoopbackHttpServer.Start((c, _) => c.Response.WriteAsync(Reply(Good)));
        await using var server = await LoopbackHttpServer.Start((c, _) => c.Response.WriteAsync(Reply(Good)));
        using var data = TempTree.OnlyOurs();
        Assert.Equal(0, (await Cli(data.Root, "judge", "use", "http", "--url", server.Url, "--model", "m")).Code);
        var at = proxy.Url[..^3];
        using var senn = OpinionTests.Senn(
            $"export http_proxy={at} HTTP_PROXY={at} all_proxy={at} ALL_PROXY={at} https_proxy={at} no_proxy= NO_PROXY=; exec \"$@\"",
            "judge",
            "try",
            "--data",
            data.Root
        );
        await senn.WaitForExitAsync(Ct);
        Assert.Empty(proxy.Requests);
        Assert.NotEmpty(server.Requests);
    }

    /// <summary>Some local servers want any key at all, and people take the name of the server.</summary>
    [Theory]
    [InlineData("ollama", "Ollama is a server for models.")] // in its sentence, in another way of writing
    [InlineData("judgements", "Fine.")] // a word of the form itself
    [InlineData("look_first", "Fine.")]
    public async Task AKeyThatIsAWordIsNamedAsTheCause(string key, string note)
    {
        await using var server = await LoopbackHttpServer.Start(
            (c, _) => c.Response.WriteAsync(Reply(FakeJudge.Answer([("0000000000000001", "look_first", [], note)])))
        );
        var chunk = new Chunk(1, ["0000000000000001"], "x");
        var settings = Settings(server.Url) with { KeyEnv = "ANY_KEY" };
        var round = await JudgeRound.RunAsync(
            new HttpJudge(
                Door.ToWhatAPersonNamed(HttpJudge.AddressOf(settings)),
                settings,
                _ => key,
                new MemoryStream()
            ),
            [chunk, chunk],
            4,
            new FixedClock(),
            Ct
        );
        Assert.All(round.Judgement.Chunks, c => Assert.Equal((false, Why.HoldsKey), (c.Judged, c.Why)));
        Assert.Single(server.Requests); // the next one would end the same way
        Assert.Equal(
            "the text of your key was in the answer, so we did not use it",
            Checkup.Notes.Wording.Say("opinion.why.holds_key")
        );
        Assert.DoesNotContain(
            key,
            string.Concat(round.Answers.Select(a => a.Text)),
            StringComparison.OrdinalIgnoreCase
        );
    }

    /// <summary>The key comes back with something in it that the cleaning would take out.</summary>
    [Theory]
    [InlineData("zebra\u200blamp7391")]
    [InlineData("zebra\u200elamp7391")]
    [InlineData("zebra\u26a0lamp7391")]
    [InlineData("zebra lamp 7391")]
    public async Task AKeyInPiecesIsNowhere(string echoed)
    {
        var variable = "SENN_TEST_" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant() + "_KEY";
        Environment.SetEnvironmentVariable(variable, "zebralamp7391");
        await using var server = await LoopbackHttpServer.Start(
            (c, body) =>
                c.Response.WriteAsync(
                    Reply(
                        FakeJudge.Answer(
                            JudgePromptTests
                                .Findings(JsonNode.Parse(body)!["messages"]![1]!["content"]!.GetValue<string>())
                                .Select(f =>
                                    (
                                        f.GetProperty("id").GetString()!,
                                        "look_first",
                                        Array.Empty<string>(),
                                        "It is " + echoed
                                    )
                                )
                        )
                    )
                )
        );
        using var data = TempTree.OnlyOurs();
        var used = await Cli(
            data.Root,
            "judge",
            "use",
            "http",
            "--url",
            server.Url,
            "--model",
            "m",
            "--key-env",
            variable
        );
        Assert.True(used.Code == 0, used.Errors);
        var tried = await Cli(data.Root, "judge", "try");
        Environment.SetEnvironmentVariable(variable, null);
        Assert.True(server.Requests.Count > 0, tried.Out + tried.Errors);
        static string Squeezed(string text) => string.Concat(text.Where(char.IsAsciiLetterOrDigit));
        Assert.DoesNotContain("zebralamp7391", Squeezed(tried.Out + tried.Errors));
    }

    /// <summary>What is printed is what is sent, with the model, the mode and the extra body, and nothing that is not in it.</summary>
    [Fact]
    public async Task PreviewShowsTheBody()
    {
        await using var server = await LoopbackHttpServer.Start((c, _) => c.Response.WriteAsync(Reply(Good)));
        using var tree = CheckupTests.FullTree();
        using var data = TempTree.OnlyOurs();
        using var extra = new TempTree();
        await Cli(
            data.Root,
            "judge",
            "use",
            "http",
            "--url",
            server.Url,
            "--model",
            "made-up:8b",
            "--extra-body",
            extra.Add("extra.json", """{"seed":17}""")
        );
        await Program.RunAsync(
            ["checkup", "--data", data.Root, "--root", tree.Root, "--docker-socket", TestProbes.NoSocket],
            new StringWriter(),
            new StringWriter(),
            (_, _) => CheckupTests.FullRunner(),
            new FixedClock(FixedClock.Now),
            TestProbes.With(TestProbes.NoDial),
            Ct
        );
        var asked = server.Requests.Count;
        var preview = (await Cli(data.Root, "judge", "preview")).Out;
        Assert.Equal(asked, server.Requests.Count);
        static string SameCode(string text) =>
            System.Text.RegularExpressions.Regex.Replace(text, "DATA [0-9a-f]{16}", "DATA X");
        Assert.Contains("\n" + SameCode(server.Requests.First().Body) + "\n", SameCode(preview));
        Assert.Contains("\"seed\":17", preview);
        Assert.Contains(server.Url + "/chat/completions", preview);
        Assert.DoesNotContain(JudgePrompt.Request, preview);
    }

    [Fact]
    public async Task WeSayOnlyWhatWeKnowAboutTools()
    {
        using var data = TempTree.OnlyOurs();
        var use = await Cli(data.Root, "judge", "use", "http", "--url", "https://example.org/v1", "--model", "m");
        var show = await Cli(data.Root, "judge", "show");
        foreach (var text in new[] { use.Out, show.Out })
        {
            Assert.Contains("We give it no tools. Whether the server gives it any, we cannot see.", text);
            Assert.DoesNotContain("nothing. We", text);
        }
    }

    /// <summary>A whole visit against a server that sends the key back in every way it can.</summary>
    [Fact]
    public async Task EndToEndAndTheKeyIsNowhere()
    {
        const string variable = "SENN_TEST_OF_HTTP_KEY";
        Environment.SetEnvironmentVariable(variable, Key);
        await using var server = await LoopbackHttpServer.Start(
            (c, body) =>
            {
                var question = JsonNode.Parse(body)!["messages"]![1]!["content"]!.GetValue<string>();
                var ids = JudgePromptTests.Findings(question).Select(f => f.GetProperty("id").GetString()!);
                return c.Response.WriteAsync(
                    Reply(
                        FakeJudge.Answer(
                            ids.Select(id => (id, "look_first", new[] { "holds_data" }, "You sent " + Key))
                        )
                    )
                );
            }
        );
        using var tree = CheckupTests.FullTree();
        using var data = TempTree.OnlyOurs();
        var used = await Cli(
            data.Root,
            "judge",
            "use",
            "http",
            "--url",
            server.Url,
            "--model",
            "made-up:8b",
            "--key-env",
            variable
        );
        Assert.Equal((0, ""), (used.Code, used.Errors));
        var tried = await Cli(data.Root, "judge", "try");
        Assert.Equal((0, ""), (tried.Code, tried.Errors));
        Assert.DoesNotContain("The program", tried.Out);
        var (output, errors) = (new StringWriter(), new StringWriter());
        Assert.Equal(
            0,
            await Program.RunAsync(
                ["checkup", "--data", data.Root, "--root", tree.Root, "--docker-socket", TestProbes.NoSocket],
                output,
                errors,
                (_, _) => CheckupTests.FullRunner(),
                new FixedClock(FixedClock.Now),
                TestProbes.With(TestProbes.NoDial),
                Ct
            )
        );
        var show = await Cli(data.Root, "judge", "show");
        Environment.SetEnvironmentVariable(variable, null);

        Assert.Contains(
            "This part is from the model made-up:8b, asked at the address you named, and you set it up. It read the findings we sent it. We gave it no tools. It is one opinion and can be wrong.",
            output.ToString()
        );
        Assert.DoesNotContain("cannot change anything", output.ToString());
        Assert.DoesNotContain("In its own words", output.ToString());
        Assert.All(server.Requests, r => Assert.Equal("Bearer " + Key, r.Key));
        var visit = Assert.Single(Directory.EnumerateDirectories(Path.Combine(data.Root, "visits")));
        Assert.Contains(
            "\"id\":\"judge.http\",\"host\":\"127.0.0.1\"",
            File.ReadAllText(Path.Combine(visit, "judge/trail.jsonl"))
        );
        Assert.False(Directory.Exists(Path.Combine(data.Root, "tmp")));
        var texts = Directory
            .EnumerateFiles(data.Root, "*", SearchOption.AllDirectories)
            .Select(File.ReadAllText)
            .Concat([output.ToString(), errors.ToString(), used.Out, tried.Out, show.Out]);
        Assert.All(texts, t => Assert.DoesNotMatch("zebra|lamp/7391", t));
        Assert.Contains(server.Url, show.Out);
    }
}
