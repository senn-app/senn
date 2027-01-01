using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Reflection.Emit;
using System.Text.RegularExpressions;
using Checkup.Outside;
using Checkup.Plugins;
using Checkup.Plugins.Hello;
using Checkup.Records;
using Checkup.Tests.Support;
using Microsoft.AspNetCore.Http;

namespace Checkup.Tests.Plugins;

/// <summary>The weekly hello. The server that answers is made up, on this machine: the tests put it behind the door, and the program has no switch for that.</summary>
public sealed class HelloTests : IAsyncLifetime
{
    private static string NoticeWith(string command) =>
        "Once a week Senn asks getsenn.dev whether a newer version is out. It sends its version and a number from 1 to 4 for how long it has been since this notice. No id. It did not ask this time. To turn it off: "
        + command;

    private string Notice => NoticeWith($"`senn plugin off hello --data {Data}`");
    private const string OfThisVisit = "`senn plugin off hello`, with the `--data` of this visit";
    private const string NoAnswer = "We got no answer that we can use.",
        NotAsked = "We could not reach getsenn.dev, so it was not asked.";

    private static string Asked(int age = 1) =>
        $"Asked getsenn.dev for the newest version (sent: version 0.3.0, age {age}).";

    /// <summary>Tuesday, and the Monday after it.</summary>
    private static readonly DateTimeOffset First = FixedClock.Now,
        NextWeek = new(2030, 3, 11, 0, 0, 0, TimeSpan.Zero);

    /// <summary>Made once: a key takes longer than a test.</summary>
    private static readonly Lazy<DoorTests.Papers> Papers = new(() => new(host: "getsenn.dev"));

    private readonly TempTree _ours = TempTree.OnlyOurs(),
        _tree = CheckupTests.FullTree();
    private readonly ConcurrentQueue<string> _went = [];
    private Func<HttpContext, Task> _answer = c => c.Response.WriteAsync("""{"newest":"0.3.0","security":false}""");
    private LoopbackHttpServer _server = null!;
    private int _calls;
    private string Data => Path.Combine(_ours.Root, "data");
    private string Kept => Path.Combine(Data, "hello.json");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() =>
        _server = await LoopbackHttpServer.Start((c, _) => _answer(c), Papers.Value.Own);

    public async ValueTask DisposeAsync()
    {
        await _server.DisposeAsync();
        _ours.Dispose();
        _tree.Dispose();
    }

    private Door Here(Door door) =>
        door with
        {
            Trusted = Papers.Value.Root,
            Connect = async (at, ct) =>
            {
                _went.Enqueue($"{at.Host}:{at.Port}");
                var client = new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback, new Uri(_server.Url).Port, ct);
                return client.GetStream();
            },
        };

    private Plugin Ours(string version = "0.3.0", Func<string, string?>? variable = null, Func<Door, Door>? way = null)
    {
        var real = Hello.Plugin(version);
        return real with
        {
            After = visit => real.After!(visit with { Door = (way ?? Here)(visit.Door) }),
            Label = variable is null
                ? real.Label
                : real.Label with
                {
                    OffWhen =
                    [
                        .. real.Label.OffWhen.Select(o =>
                            o with
                            {
                                IsSo = a => o.IsSo(a with { Variable = variable }),
                            }
                        ),
                    ],
                },
        };
    }

    private static readonly IReadOnlyList<Plugin> Older = [.. PluginList.All.Where(p => p.Name != "hello")];

    private static IReadOnlyList<Plugin> With(Plugin hello) => [.. Older, hello];

    private async Task<(int Code, string Out, string Errors)> Senn(
        DateTimeOffset at,
        IReadOnlyList<Plugin> plugins,
        params string[] args
    )
    {
        var (output, errors) = (new StringWriter(), new StringWriter());
        string[] look = args[0] is "checkup" or "weekly"
            ? ["--root", _tree.Root, "--docker-socket", TestProbes.NoSocket]
            : [];
        var code = await Program.RunAsync(
            [
                .. args.Take(args[0] == "plugin" ? 3 : 1),
                .. args.Contains("--data") ? Array.Empty<string>() : ["--data", Data],
                .. look,
                .. args.Skip(args[0] == "plugin" ? 3 : 1),
            ],
            output,
            errors,
            (_, _) => CheckupTests.FullRunner(),
            new FixedClock(at.AddMilliseconds(_calls++)), // no two visits at the same moment
            TestProbes.With(TestProbes.NoDial),
            Ct,
            plugins: plugins
        );
        return (code, output.ToString(), errors.ToString());
    }

    private async Task<string> Visit(DateTimeOffset at, Plugin? hello = null, string what = "checkup")
    {
        var r = await Senn(at, With(hello ?? Ours()), what);
        Assert.Equal((0, ""), (r.Code, r.Errors));
        return r.Out;
    }

    /// <summary>The line about a security release, when it stands right under the opening. "" when there is none anywhere.</summary>
    private static string Top(string note)
    {
        if (!note.Contains("security bug"))
        {
            return "";
        }

        var line = Assert.Single(note.Split('\n'), l => l.Contains("security bug"));
        var opening = note[..note.IndexOf("\n## ", StringComparison.Ordinal)];
        Assert.True(
            note.StartsWith("# Weekly") ? opening.Split('\n')[3] == line : opening.EndsWith($"\n\n{line}\n"),
            opening
        );
        return line;
    }

    /// <summary>What the hello said at the end. Everything before that is as in a note without it, but for the line of Top.</summary>
    private static string Said(string note)
    {
        Assert.EndsWith("\n", note);
        if (Top(note) is { Length: > 0 } top)
        {
            note = note.Replace("\n" + top, "");
        }

        var at = new[]
        {
            "Once a week Senn",
            "Asked getsenn.dev",
            "We could not reach getsenn.dev",
            "We did not ask getsenn.dev",
            "Senn 0",
            "Senn 1",
        }
            .Select(s => note.IndexOf("\n" + s, StringComparison.Ordinal))
            .Where(i => i >= 0)
            .ToArray();
        if (at.Length == 0)
        {
            Assert.DoesNotContain("getsenn", note);
            return "";
        }
        return note[(at.Min() + 1)..^1];
    }

    private void NothingWasSent()
    {
        Assert.Empty(_went);
        Assert.Empty(_server.Requests);
    }

    /// <summary>Everything that leaves this server. Whoever adds a field, a header or a word changes this test.</summary>
    [Fact]
    public async Task TheRequestHasTwoFieldsAndTheUserAgentAndNothingElse()
    {
        await Visit(First);
        NothingWasSent();
        await Visit(NextWeek);
        Assert.Equal(["getsenn.dev:443"], _went);
        var it = Assert.Single(_server.Requests);
        Assert.Equal(("GET", "/hello", "?v=0.3.0&age=1", "", ""), (it.Method, it.Path, it.Query, it.Body, it.Key));
        Assert.Equal(["Host: getsenn.dev", "User-Agent: senn/0.3.0"], it.Headers.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("checkup")]
    [InlineData("weekly")]
    public async Task TheFirstNoteOnlySaysSo(string what)
    {
        var note = await Visit(First, what: what);
        Assert.Equal(Notice, Said(note));
        NothingWasSent();
        Assert.Equal(
            """{"since":"2030-03-05","asked":null}""",
            File.ReadAllText(Kept).Replace(" ", "").Replace("\n", "")
        );
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Kept));
        // The file in the data folder says it too.
        Assert.Equal(
            Notice,
            Said(
                File.ReadAllText(
                    Directory.GetFiles(Path.Combine(Data, "visits"), "note.md", SearchOption.AllDirectories).Single()
                )
            )
        );
        if (what == "weekly")
        {
            Assert.Equal(note, File.ReadAllText(Directory.GetFiles(Path.Combine(Data, "weekly"), "*.md").Single()));
        }
    }

    [Fact]
    public async Task OncePerCalendarWeekAndNotInTheWeekOfTheNotice()
    {
        Assert.Equal(Notice, Said(await Visit(First)));
        async Task Quiet(DateTimeOffset at, int sent)
        {
            Assert.Equal("", Said(await Visit(at)));
            Assert.Equal(sent, _server.Requests.Count);
        }
        await Quiet(First.AddMinutes(1), 0);
        await Quiet(NextWeek.AddSeconds(-1), 0); // Sunday
        Assert.Equal(Asked(), Said(await Visit(NextWeek)));
        Assert.Single(_server.Requests);
        await Quiet(NextWeek.AddMinutes(1), 1);
        await Quiet(NextWeek.AddDays(7).AddSeconds(-1), 1);
        // By the week in UTC, wherever the server is.
        Assert.Equal(
            Asked(),
            Said(await Visit(new DateTimeOffset(2030, 3, 17, 23, 0, 0, TimeSpan.FromHours(-5)), what: "weekly"))
        );
        await Quiet(new DateTimeOffset(2030, 3, 19, 0, 0, 0, TimeSpan.FromHours(5)), 2);
    }

    /// <summary>A week has a year too. The same Monday to Sunday comes again after 52 of them.</summary>
    [Fact]
    public void TheSameWeekOfAnotherYearIsAnotherWeek()
    {
        var kept = new HelloKept(new(2030, 3, 5), new(2030, 3, 11));
        Assert.False(kept.MayAsk(new(2030, 3, 17)));
        Assert.True(kept.MayAsk(new(2031, 3, 10))); // week 11, as before
        Assert.True((kept with { Asked = new(2030, 12, 29) }).MayAsk(new(2031, 1, 1)));
        Assert.False((kept with { Asked = new(2030, 12, 31) }).MayAsk(new(2031, 1, 5))); // one week in two years
    }

    /// <summary>Somebody had Senn for months. For the hello it is the first time all the same.</summary>
    [Fact]
    public async Task AFolderFromAnOlderSennGetsTheNoticeFirst()
    {
        for (var i = 3; i > 0; i--)
        {
            Assert.Equal(
                (0, ""),
                await Senn(First.AddDays(-30 * i), Older, "weekly") is var r ? (r.Code, r.Errors) : default
            );
        }

        Assert.False(File.Exists(Kept));
        Assert.Equal(Notice, Said(await Visit(First, what: "weekly")));
        NothingWasSent();
        Assert.Equal(Asked(), Said(await Visit(NextWeek, what: "weekly")));
    }

    /// <summary>We cannot tell when we asked. So it is as on the first day, and nothing goes out this week.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"since": "soon", "asked": null}""")]
    [InlineData("""{"since": "2030-02-05", "asked": 7}""")]
    [InlineData("""{"since": "1970-01-01", "asked": null}""")]
    [InlineData("""{"since": "2030-02-05", "asked": "2030-02-04"}""")]
    public async Task AFileThatSaysNothingStartsOver(string? text)
    {
        await Visit(First);
        if (text is null)
        {
            File.Delete(Kept);
        }
        else
        {
            File.WriteAllText(Kept, text);
        }

        Assert.Equal(Notice, Said(await Visit(NextWeek)));
        Assert.Equal("", Said(await Visit(NextWeek.AddDays(1))));
        NothingWasSent();
        Assert.Equal(Asked(), Said(await Visit(NextWeek.AddDays(7))));
    }

    [Fact]
    public async Task AFileThatNobodyMayReadStartsOver()
    {
        TempTree.NotAsRoot();
        await Visit(First);
        File.SetUnixFileMode(Kept, UnixFileMode.None);
        Assert.Equal(Notice, Said(await Visit(NextWeek)));
        NothingWasSent();
    }

    /// <summary>A clock was wrong, then or now. We ask nobody, and leave the file as it is: a new date could let us ask twice in one real week.</summary>
    [Theory]
    [InlineData("""{"since": "2031-01-01", "asked": null}""")]
    [InlineData("""{"since": "2030-01-01", "asked": "2031-01-01"}""")]
    [InlineData("""{"since": "2030-01-01", "asked": "2030-03-18"}""")]
    public async Task ADayThatIsStillToComeMeansNothingIsSent(string text)
    {
        await Visit(First);
        File.WriteAllText(Kept, text);
        Assert.Equal("", Said(await Visit(NextWeek)));
        NothingWasSent();
        Assert.Equal(text, File.ReadAllText(Kept));
    }

    [Fact]
    public async Task AClockFromLongAgoWritesNothing()
    {
        var before = new DateTimeOffset(1970, 1, 1, 0, 0, 9, TimeSpan.Zero);
        Assert.Equal("", Said(await Visit(before)));
        Assert.False(File.Exists(Kept));
        await Visit(First);
        Assert.Equal("", Said(await Visit(before)));
        NothingWasSent();
    }

    [Fact]
    public async Task OfManyVisitsAtOnceOneAsks()
    {
        await Visit(First);
        var (hello, store) = (Ours(), new RecordStore(Data));
        var all = await Task.WhenAll(
            Enumerable
                .Range(0, 12)
                .Select(_ =>
                    Task.Run(
                        () =>
                            hello.After!(
                                new AfterVisit(
                                    Door.Of(Asker.Of(hello)),
                                    NextWeek,
                                    change => store.ChangeFileOf(hello, With(hello), change),
                                    _ => ""
                                )
                            ),
                        Ct
                    )
                )
        );
        Assert.Single(all, a => a.Lines.Count > 0);
        Assert.Single(_server.Requests);
    }

    /// <summary>While one of us has the folder, the second sees the file as it is, writes nothing and does not wait.</summary>
    [Fact]
    public async Task OnlyOneAtATimeChangesTheFile()
    {
        await Visit(First);
        var (hello, before, seen) = (Ours(), File.ReadAllText(Kept), "");
        Assert.True(new RecordStore(Data).ChangeFileOf(hello, With(hello), _ =>
            {
                Assert.False(new RecordStore(Data).ChangeFileOf(hello, With(hello), file =>
                    {
                        seen = System.Text.Encoding.UTF8.GetString(file!);
                        return "of the second"u8.ToArray();
                    }));
                return "of the first"u8.ToArray();
            }));
        Assert.Equal((before, "of the first"), (seen, File.ReadAllText(Kept)));
    }

    /// <summary>Another program has the folder and does not let go. The visit does not wait, asks nobody and writes nothing.</summary>
    [Theory]
    [InlineData("checkup")]
    [InlineData("weekly")]
    public async Task WhereTheFolderIsTakenNobodyWaits(string what)
    {
        async Task<string> Taken(DateTimeOffset at)
        {
            using var other = FolderLock.Take(Data);
            var waited = 0;
            FolderLock.Waiting.Value = () => waited++; // not by a clock: a slow machine is no wait
            var note = await Visit(at, what: what);
            Assert.Equal(0, waited);
            return note;
        }
        Directory.CreateDirectory(Data, (UnixFileMode)0b111_000_000);
        Assert.Equal(Notice, Said(await Taken(First)));
        Assert.False(File.Exists(Kept));
        Assert.Equal(Notice, Said(await Visit(First, what: what)));
        var before = File.ReadAllText(Kept);
        Assert.Equal("", Said(await Taken(NextWeek)));
        NothingWasSent();
        Assert.Equal(before, File.ReadAllText(Kept));
        // Nothing is lost by it: the next visit asks. And what we know is said then too.
        Answers("0.3.1", security: true);
        Assert.Equal(Fixes, Top(await Visit(NextWeek.AddMinutes(1), what: what)));
        Assert.Equal((Fixes, ""), await Taken(NextWeek.AddDays(7)) is var note ? (Top(note), Said(note)) : default);
        Assert.Single(_server.Requests);
    }

    /// <summary>A disk that says yes and keeps something else. What we cannot read again is not written down, so nobody is asked.</summary>
    [Fact]
    public async Task WhatIsNotThereAfterWritingDoesNotCount()
    {
        await Visit(First);
        var hello = Ours();
        var store = new RecordStore(Data, path =>
            File.WriteAllText(Assert.Single(Directory.GetFiles(Data, $"{Path.GetFileName(path)}.*.tmp")), "{}")
        );
        Assert.False(store.ChangeFileOf(hello, With(hello), _ => "of ours"u8.ToArray()));
        Assert.Equal("{}", File.ReadAllText(Kept));
    }

    /// <summary>What a plugin does once its note has arrived is its own trouble. The visit ends as it would without it.</summary>
    [Theory]
    [InlineData("checkup")]
    [InlineData("weekly")]
    public async Task AnErrorAfterTheNoteChangesNothing(string what)
    {
        var broken = Ours() with
        {
            After = _ =>
                Task.FromResult(
                    new Added(["Senn 0 made this up."], () => throw new InvalidOperationException("made up"))
                ),
        };
        var r = await Senn(First, With(broken), what);
        Assert.Equal(
            (
                0,
                "Something went wrong with the plugin hello after the note was done. The visit and the note are saved.\n"
            ),
            (r.Code, r.Errors)
        );
        Assert.Equal("Senn 0 made this up.", Said(r.Out));
    }

    [Fact]
    public async Task WhileItIsOffNothingOfItRuns()
    {
        await Senn(First, With(Ours()), "plugin", "off", "hello");
        await Visit(First, Ours() with { After = _ => throw new InvalidOperationException("it ran") }); // that would be said on the error output
    }

    /// <summary>It is written down before the request goes. Else a visit that ends hard in between asks again.</summary>
    [Fact]
    public async Task TheWeekIsWrittenDownBeforeAnybodyIsAsked()
    {
        await Visit(First);
        var then = "";
        _answer = c =>
        {
            then = File.ReadAllText(Kept);
            c.Abort();
            return Task.CompletedTask;
        };
        Assert.Equal(Asked() + "\n" + NoAnswer, Said(await Visit(NextWeek)));
        Assert.Contains("\"asked\": \"2030-03-11\"", then);
        Assert.Equal("", Said(await Visit(NextWeek.AddDays(1))));
        Assert.Single(_server.Requests); // one try
    }

    /// <summary>The note did not get where it was to go, so maybe nobody read the notice.</summary>
    [Theory]
    [InlineData("checkup")]
    [InlineData("weekly")]
    public async Task ANoticeThatDidNotArriveIsShownAgain(string what)
    {
        var gone = Path.Combine(_ours.Root, "gone", "note.md");
        for (var i = 0; i < 2; i++)
        {
            var r = await Senn(First.AddDays(7 * i), With(Ours()), what, "--out", gone);
            Assert.Equal((Ways.DidNotArrive, Notice), (r.Code, Said(r.Out)));
            Assert.False(File.Exists(Kept));
        }
        Assert.Equal(Notice, Said(await Visit(First.AddDays(14))));
        NothingWasSent();
        Assert.Equal(Asked(), Said(await Visit(First.AddDays(21))));
    }

    [Fact]
    public async Task OffIsKeptAndTheNoteSaysNothing()
    {
        await Visit(First);
        Assert.Equal(
            (0, $"hello is off, and stays off until you turn it on. {TestProbes.CountsFor(Data)}\n", ""),
            await Senn(First, With(Ours()), "plugin", "off", "hello")
        );
        Assert.Equal("", Said(await Visit(NextWeek)));
        Assert.Equal("", Said(await Visit(NextWeek.AddDays(7), Ours("0.4.0"), "weekly"))); // a newer Senn
        NothingWasSent();
        Assert.StartsWith(
            "hello is off. It asks once a week",
            (await Senn(NextWeek, With(Ours()), "plugin", "show", "hello")).Out
        );
        await Senn(NextWeek, With(Ours()), "plugin", "on", "hello");
        Assert.Equal(Asked(), Said(await Visit(NextWeek.AddDays(14))));
    }

    /// <summary>
    /// The notice prints a command, and that command turns it off where the visit was. A shell reads it here, as it would for a
    /// person. Where the folder cannot be printed whole, the notice says so. There is no third way.
    /// </summary>
    private async Task WhatTheNoticePrintsIsTrue(string what, string data, bool whole)
    {
        var said = Said((await Senn(First, With(Ours()), what, "--data", data)).Out);
        if (!whole)
        {
            Assert.Equal(NoticeWith(OfThisVisit), said);
            return;
        }
        var typed = Assert.Single(Regex.Matches(said, "To turn it off: `([^`]+)`$")).Groups[1].Value;
        using var shell = Process.Start(
            new ProcessStartInfo("/bin/sh", ["-c", "senn() { printf '%s\\n' \"$@\"; }\n" + typed])
            {
                RedirectStandardOutput = true,
            }
        )!;
        var words = (await shell.StandardOutput.ReadToEndAsync(Ct)).TrimEnd('\n').Split('\n');
        Assert.Equal(["plugin", "off", "hello", "--data", data], words);
        var output = new StringWriter();
        Assert.Equal(
            0,
            await Program.RunAsync(
                words,
                output,
                TextWriter.Null,
                (_, _) => CheckupTests.FullRunner(),
                new FixedClock(First),
                [],
                Ct,
                plugins: With(Ours())
            )
        );
        Assert.Equal(
            $"hello is off, and stays off until you turn it on. {TestProbes.CountsFor(data)}\n",
            output.ToString()
        );
        Assert.Equal("", Said((await Senn(NextWeek, With(Ours()), what, "--data", data)).Out));
        NothingWasSent();
    }

    [Theory]
    [InlineData("checkup", "data")]
    [InlineData("weekly", "data")]
    [InlineData("checkup", "a folder")]
    [InlineData("weekly", "it's $HOME; \"y\" \\ über")]
    [InlineData("checkup", "a$b")]
    [InlineData("checkup", "a;b")]
    [InlineData("checkup", "a&b")]
    [InlineData("weekly", "my_app *data_x*")]
    [InlineData("weekly", "a`b", false)]
    public Task TheCommandInTheNoticeTurnsItOffThere(string what, string folder, bool whole = true) =>
        WhatTheNoticePrintsIsTrue(what, Path.Combine(_ours.Root, folder), whole);

    /// <summary>A line of a note ends after 400 signs. A command that was cut there would turn it off in another folder.</summary>
    [Theory]
    [InlineData("checkup", 150)]
    [InlineData("weekly", 160)]
    [InlineData("checkup", 165)]
    [InlineData("weekly", 170)]
    [InlineData("checkup", 400)]
    [InlineData("weekly", 4000)]
    public async Task ACommandIsNeverCut(string what, int length)
    {
        var data = _ours.Root;
        while (length - data.Length > 14)
        {
            data += "/folder";
        }

        data += "/" + new string('x', Math.Max(1, length - data.Length - 1));
        await WhatTheNoticePrintsIsTrue(
            what,
            data,
            whole: NoticeWith($"`senn plugin off hello --data {data}`").Length <= 400
        );
    }

    /// <summary>In a shell each apostrophe takes four signs, so it is the line that counts and not the name.</summary>
    [Fact]
    public Task ManyApostrophesMakeItTooLong() =>
        WhatTheNoticePrintsIsTrue("checkup", Path.Combine(_ours.Root, new string('\'', 60)), whole: false);

    /// <summary>The usual folder needs no name. One that cannot stand in a note as it is gets words in its place.</summary>
    [Fact]
    public void TheCommandNamesTheFolderWhenItIsNotTheUsualOne()
    {
        static string Line(string data) => PluginCommand.LineWithOff("hello", data, command => $"Type {command}");
        var usual = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local/state/senn");
        Assert.Equal("Type `senn plugin off hello`", Line(usual));
        Assert.Equal("Type `senn plugin off hello`", Line(usual + "/"));
        Assert.Equal($"Type `senn plugin off hello --data {Path.GetFullPath("here")}`", Line("here"));
        Assert.Equal("Type `senn plugin off hello --data '/made up'`", Line("/made up"));
        // Up to the last sign that a line can have.
        Assert.Equal($"Type `senn plugin off hello --data {Folder(400)}`", Line(Folder(400)));
        foreach (
            var odd in new[]
            {
                Folder(401),
                "/made`up",
                "/made\nup",
                "/made\u200bup",
                "/made  up",
                "/token=" + "ghp_" + new string('a', 20) + new string('7', 16),
            }
        )
        {
            Assert.Equal("Type " + OfThisVisit, Line(odd));
        }

        static string Folder(int line) =>
            string.Concat(Enumerable.Repeat("/up", 200))[..(line - "Type `senn plugin off hello --data `".Length - 1)]
            + "x";
    }

    /// <summary>Turned off before the first visit: then there is not even a notice, nor a file.</summary>
    [Fact]
    public async Task OffBeforeTheFirstVisit()
    {
        await Senn(First, With(Ours()), "plugin", "off", "hello");
        Assert.Equal("", Said(await Visit(First)));
        Assert.Equal("", Said(await Visit(NextWeek)));
        NothingWasSent();
        Assert.False(File.Exists(Kept));
    }

    /// <summary>Somebody types it while the visit is running, up to the last moment.</summary>
    [Fact]
    public async Task AnOffDuringTheVisitCounts()
    {
        await Visit(First);
        var hello = Ours();
        var late = hello with
        {
            After = async visit =>
            {
                await Senn(NextWeek, With(hello), "plugin", "off", "hello");
                return await hello.After!(visit);
            },
        };
        Assert.Equal("", Said(await Visit(NextWeek, late)));
        NothingWasSent();
    }

    [Theory]
    [InlineData("SENN_HELLO", "off", "the variable SENN_HELLO is set, and not to on")]
    [InlineData("SENN_HELLO", " OFF ", "the variable SENN_HELLO is set, and not to on")]
    [InlineData("SENN_HELLO", "0", "the variable SENN_HELLO is set, and not to on")]
    [InlineData("SENN_HELLO", "1", "the variable SENN_HELLO is set, and not to on")]
    [InlineData("SENN_HELLO", "yes", "the variable SENN_HELLO is set, and not to on")]
    [InlineData("DO_NOT_TRACK", "1", "the variable DO_NOT_TRACK is set, and not to 0 or false")]
    [InlineData("DO_NOT_TRACK", "true", "the variable DO_NOT_TRACK is set, and not to 0 or false")]
    [InlineData("DO_NOT_TRACK", "True", "the variable DO_NOT_TRACK is set, and not to 0 or false")]
    [InlineData("DO_NOT_TRACK", "yes", "the variable DO_NOT_TRACK is set, and not to 0 or false")]
    [InlineData("CI", "true", "a variable of a build server is set (CI, TF_BUILD, JENKINS_URL or TEAMCITY_VERSION)")]
    [InlineData("CI", "1", "a variable of a build server is set (CI, TF_BUILD, JENKINS_URL or TEAMCITY_VERSION)")]
    [InlineData("CI", "false", "a variable of a build server is set (CI, TF_BUILD, JENKINS_URL or TEAMCITY_VERSION)")]
    [InlineData(
        "TF_BUILD",
        "True",
        "a variable of a build server is set (CI, TF_BUILD, JENKINS_URL or TEAMCITY_VERSION)"
    )]
    [InlineData(
        "JENKINS_URL",
        "https://builds.example.org/",
        "a variable of a build server is set (CI, TF_BUILD, JENKINS_URL or TEAMCITY_VERSION)"
    )]
    [InlineData(
        "TEAMCITY_VERSION",
        "2030.1",
        "a variable of a build server is set (CI, TF_BUILD, JENKINS_URL or TEAMCITY_VERSION)"
    )]
    public async Task AVariableTurnsItOff(string name, string value, string why)
    {
        var off = Ours(variable: n => n == name ? value : null);
        Assert.Equal("", Said(await Visit(First, off)));
        Assert.False(File.Exists(Kept));
        await Visit(First);
        Assert.Equal("", Said(await Visit(NextWeek, off)));
        NothingWasSent();
        Assert.StartsWith(
            $"hello is off, because {why}. It asks",
            (await Senn(NextWeek, With(off), "plugin", "show", "hello")).Out
        );
        Assert.EndsWith(
            $"It is off because {why}.",
            (await Senn(NextWeek, With(off), "plugins")).Out.Split('\n').Single(l => l.StartsWith("hello "))
        );
        // It counts only where it is set. The next visit without it is on.
        Assert.Equal(Asked(), Said(await Visit(NextWeek)));
    }

    [Theory]
    [InlineData("SENN_HELLO", "on")]
    [InlineData("SENN_HELLO", "")]
    [InlineData("DO_NOT_TRACK", "0")]
    [InlineData("DO_NOT_TRACK", "false")]
    [InlineData("CI", "")]
    public async Task AVariableThatDoesNotSayOffChangesNothing(string name, string value) =>
        Assert.Equal(Notice, Said(await Visit(First, Ours(variable: n => n == name ? value : null))));

    [Theory]
    [InlineData("0.0.0")]
    [InlineData("0")]
    [InlineData("0.3.0-rc1")]
    public async Task ABuildThatIsNoReleaseNeverAsks(string version)
    {
        await Visit(First);
        Assert.Equal("", Said(await Visit(NextWeek, Ours(version))));
        NothingWasSent();
        Assert.StartsWith(
            "hello is off, because this is not a release (its version is 0.0.0, or not just three numbers). It asks",
            (await Senn(NextWeek, With(Ours(version)), "plugin", "show", "hello")).Out
        );
    }

    /// <summary>Somebody builds one with an ending. It says its whole version, and that is no release, so it asks nobody.</summary>
    [Theory]
    [InlineData("0.3.0", true)]
    [InlineData("0.3.0-rc.1", false)]
    [InlineData("0.3.0+made.up", false)]
    [InlineData("0.3.0.1", false)]
    public async Task AVersionWithAnEndingIsNoRelease(string version, bool isRelease)
    {
        var build = AssemblyBuilder.DefineDynamicAssembly(
            new AssemblyName("made-up") { Version = new Version(0, 3, 0, 0) },
            AssemblyBuilderAccess.Run,
            [
                new CustomAttributeBuilder(
                    typeof(AssemblyInformationalVersionAttribute).GetConstructor([typeof(string)])!,
                    [version]
                ),
            ]
        );
        Assert.Equal(version, Program.VersionOf(build));
        await Visit(First);
        Assert.Equal(isRelease ? Asked() : "", Said(await Visit(NextWeek, Ours(Program.VersionOf(build)))));
        Assert.Equal(isRelease ? 1 : 0, _server.Requests.Count);
    }

    /// <summary>What we build here is none, so no other test can send anything either.</summary>
    [Fact]
    public void ThisBuildIsNoRelease()
    {
        Assert.Equal("0.0.0", Program.Version);
        using var ours = TempTree.OnlyOurs();
        var switches = new RecordStore(Path.Combine(ours.Root, "data")).LoadPluginSettings(PluginList.All, _ => null);
        Assert.Equal(
            "this is not a release (its version is 0.0.0, or not just three numbers)",
            switches.OffNow["hello"]
        );
    }

    /// <summary>Everybody may write in /tmp, so somebody else could take an off away.</summary>
    [Fact]
    public async Task WhereAnOffCannotBeKeptNothingIsSent()
    {
        TempTree.OnlyAsANormalUser();
        using var open = TempTree.Open();
        var data = Path.Combine(open.Root, "data");
        foreach (var at in new[] { First, NextWeek, NextWeek.AddDays(7) })
        {
            var (output, errors) = (new StringWriter(), new StringWriter());
            Assert.Equal(
                0,
                await Program.RunAsync(
                    ["checkup", "--data", data, "--root", _tree.Root, "--docker-socket", TestProbes.NoSocket],
                    output,
                    errors,
                    (_, _) => CheckupTests.FullRunner(),
                    new FixedClock(at),
                    TestProbes.With(TestProbes.NoDial),
                    Ct,
                    plugins: With(Ours())
                )
            );
            Assert.Equal("", Said(output.ToString()));
        }
        NothingWasSent();
        Assert.False(File.Exists(Path.Combine(data, "hello.json")));
    }

    /// <summary>The place of its file is taken by something that nobody can replace. So it never gets past the notice.</summary>
    [Fact]
    public async Task WhereItsFileCannotBeKeptNothingIsSent()
    {
        Directory.CreateDirectory(Path.Combine(Data, "hello.json", "in the way"));
        File.SetUnixFileMode(Data, (UnixFileMode)0b111_000_000);
        new RecordStore(Data).SavePluginSettings(PluginSettings.None); // else it is off: what is ours without settings has lost them
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(Notice, Said(await Visit(First.AddDays(7 * i))));
        }

        NothingWasSent();
    }

    [Theory]
    [InlineData("""{"newest":"0.3.0","security":false}""", null)]
    [InlineData("""{"newest":"0.2.9","security":true}""", null)]
    [InlineData("""{"security":false,"newest":"0.10.0"}""", "Senn 0.10.0 is out. You run 0.3.0.")]
    [InlineData("""{"newest":"1.0.0","security":false}""", "Senn 1.0.0 is out. You run 0.3.0.")]
    [InlineData("""{"newest":null,"security":false}""", NoAnswer)]
    [InlineData("null", NoAnswer)]
    [InlineData("", NoAnswer)]
    [InlineData("<html>made up</html>", NoAnswer)]
    [InlineData("""["0.3.1",true]""", NoAnswer)]
    [InlineData("""{"newest":"0.3.1"}""", NoAnswer)]
    [InlineData("""{"newest":"0.3.1","security":"true"}""", NoAnswer)]
    [InlineData("""{"newest":"0.3.1","security":1}""", NoAnswer)]
    [InlineData(
        """{"newest":"0.3.1","security":false,"say":"made up","more":[{"newest":"9.9.9"}],"Security":true}""",
        "Senn 0.3.1 is out. You run 0.3.0."
    )]
    [InlineData("""{"more":"\ud800","newest":"0.3.1","security":false}""", "Senn 0.3.1 is out. You run 0.3.0.")]
    [InlineData("""{"\ud800":1,"newest":"0.3.1","security":false}""", NoAnswer)]
    [InlineData("""{"new":"0.3.1","security":true}""", NoAnswer)]
    [InlineData("""{"newest":"0.3.1","more":{"security":true}}""", NoAnswer)]
    [InlineData("""{"newest":"0.3.1","newest":"0.3.2","security":true}""", NoAnswer)]
    [InlineData("""{"newest":"0.3.1","security":true} made up""", NoAnswer)]
    [InlineData("""{"newest":"0.3.1 made up","security":true}""", NoAnswer)]
    [InlineData("""{"newest":"0.3.1\n","security":true}""", NoAnswer)]
    [InlineData("""{"newest":"0.3","security":true}""", NoAnswer)]
    [InlineData("""{"newest":"0.3.1.1","security":true}""", NoAnswer)]
    [InlineData("""{"newest":"v0.3.1","security":true}""", NoAnswer)]
    [InlineData("""{"newest":"0.03.1","security":true}""", NoAnswer)]
    [InlineData("""{"newest":"0.3.٣","security":true}""", NoAnswer)]
    [InlineData("""{"newest":"0.3.123456","security":true}""", NoAnswer)]
    [InlineData("""{"newest":"0.3.99999999999999999999","security":true}""", NoAnswer)]
    [InlineData("""{"newest":"\ud800","security":true}""", NoAnswer)]
    [InlineData("""{"newest":0.4,"security":true}""", NoAnswer)]
    public async Task OnlyThreeNumbersAndAYesOrNoCountOfTheAnswer(string answer, string? said)
    {
        await Visit(First);
        _answer = c => c.Response.WriteAsync(answer);
        foreach (var (week, what, between) in new[] { (0, "checkup", "\n"), (1, "weekly", " ") })
        {
            var note = await Visit(NextWeek.AddDays(7 * week), what: what);
            Assert.Equal(Asked() + (said is null ? "" : between + said), Said(note));
            Assert.DoesNotContain("made up", note);
        }
        Assert.DoesNotMatch("made up|more|say|9\\.9\\.9", File.ReadAllText(Kept));
    }

    private const string Fixes = "Senn 0.3.1 is out. It fixes a security bug. You run 0.3.0.",
        New = "Senn 0.3.1 is out. You run 0.3.0.";

    private void Answers(string newest, bool security) =>
        _answer = c =>
            c.Response.WriteAsync($$"""{"newest":"{{newest}}","security":{{(security ? "true" : "false")}}}""");

    /// <summary>A security release stands right under the opening. That we asked stays at the end.</summary>
    [Theory]
    [InlineData("checkup")]
    [InlineData("weekly")]
    public async Task ASecurityReleaseStandsAtTheTop(string what)
    {
        await Visit(First, what: what);
        Answers("0.3.1", security: true);
        var note = await Visit(NextWeek, what: what);
        Assert.Equal((Fixes, Asked()), (Top(note), Said(note)));
        Assert.Equal(
            note,
            File.ReadAllText(
                Directory
                    .GetFiles(
                        Path.Combine(Data, what == "weekly" ? "weekly" : "visits"),
                        what == "weekly" ? "*.md" : "note.md",
                        SearchOption.AllDirectories
                    )
                    .Max(StringComparer.Ordinal)!
            )
        );
        // And without asking again.
        note = await Visit(NextWeek.AddDays(1), what: what);
        Assert.Equal((Fixes, ""), (Top(note), Said(note)));
        Assert.Single(_server.Requests);
    }

    /// <summary>Whoever reads only one of the notes learns it too. It ends when a Senn runs that is at least that new.</summary>
    [Fact]
    public async Task EveryNoteNamesTheNewerVersionUntilItRuns()
    {
        await Visit(First);
        Answers("0.3.1", security: false);
        Assert.Equal(Asked() + "\n" + New, Said(await Visit(NextWeek)));
        foreach (var (day, what) in new[] { (1, "checkup"), (2, "weekly"), (6, "checkup") })
        {
            Assert.Equal(New, Said(await Visit(NextWeek.AddDays(day), what: what)));
        }

        Assert.Single(_server.Requests);
        Assert.Equal("", Said(await Visit(NextWeek.AddDays(6), Ours("0.3.1"))));
        Assert.Equal("", Said(await Visit(NextWeek.AddDays(6), Ours("0.10.0"))));
        Assert.Equal("Senn 0.3.1 is out. You run 0.2.9.", Said(await Visit(NextWeek.AddDays(6), Ours("0.2.9"))));

        // A week without an answer, and one where nobody is there, take nothing away. The next answer does.
        _answer = c => c.Response.WriteAsync("null");
        Assert.Equal(Asked() + "\n" + NoAnswer + "\n" + New, Said(await Visit(NextWeek.AddDays(7))));
        Assert.Equal(
            NotAsked + "\n" + New,
            Said(
                await Visit(
                    NextWeek.AddDays(14),
                    Ours(way: door => door with { Connect = (_, _) => throw new SocketException() })
                )
            )
        );
        Assert.Equal(New, Said(await Visit(NextWeek.AddDays(15))));
        Answers("0.4.0", security: true);
        var note = await Visit(NextWeek.AddDays(21), what: "weekly");
        Assert.Equal(("Senn 0.4.0 is out. It fixes a security bug. You run 0.3.0.", Asked()), (Top(note), Said(note)));
        Answers("0.3.0", security: false);
        Assert.Equal(("", Asked(2)), await Visit(NextWeek.AddDays(28)) is var last ? (Top(last), Said(last)) : default);
        Assert.Equal("", Said(await Visit(NextWeek.AddDays(29))));
    }

    [Fact]
    public async Task OnlyThreeNumbersAndAYesOrNoAreKept()
    {
        await Visit(First);
        _answer = c => c.Response.WriteAsync("""{"newest":"0.3.1","security":true,"say":"made up"}""");
        await Visit(NextWeek);
        Assert.Equal(
            """{"since":"2030-03-05","asked":"2030-03-11","answer":{"newest":"0.3.1","security":true}}""",
            File.ReadAllText(Kept).Replace(" ", "").Replace("\n", "")
        );
    }

    /// <summary>Off, by a command or a variable: then the note says nothing, whatever we still know.</summary>
    [Fact]
    public async Task WhileItIsOffWhatWasKeptIsNotUsed()
    {
        await Visit(First);
        Answers("0.3.1", security: true);
        await Visit(NextWeek);
        var note = await Visit(NextWeek.AddDays(1), Ours(variable: n => n == "SENN_HELLO" ? "off" : null));
        Assert.Equal(("", ""), (Top(note), Said(note)));
        await Senn(NextWeek, With(Ours()), "plugin", "off", "hello");
        foreach (var what in new[] { "checkup", "weekly" })
        {
            note = await Visit(NextWeek.AddDays(8), what: what);
            Assert.Equal(("", ""), (Top(note), Said(note)));
        }
        Assert.Single(_server.Requests);
    }

    /// <summary>Somebody wrote into the file. What stands there goes the same way as an answer, so no text of it gets into a note.</summary>
    [Theory]
    [InlineData("""{"newest": "made up", "security": true}""")]
    [InlineData("""{"newest": "0.3.1 made up", "security": true}""")]
    [InlineData("""{"newest": null, "security": true}""")]
    public async Task AKeptAnswerThatIsNoneStartsOver(string answer)
    {
        await Visit(First);
        File.WriteAllText(Kept, $$"""{"since": "2030-02-05", "asked": "2030-03-04", "answer": {{answer}}}""");
        var note = await Visit(NextWeek);
        Assert.Equal(("", Notice), (Top(note), Said(note)));
        NothingWasSent();
    }

    [Theory]
    [InlineData(201)]
    [InlineData(204)]
    [InlineData(301)]
    [InlineData(302)]
    [InlineData(403)]
    [InlineData(404)]
    [InlineData(500)]
    public async Task AnythingButA200IsNoAnswer(int status)
    {
        await Visit(First);
        _answer = async c =>
        {
            c.Response.StatusCode = status;
            c.Response.Headers.Location = "https://getsenn.dev/other";
            if (status != 204)
            {
                await c.Response.WriteAsync("""{"newest":"0.3.1","security":true}""");
            }
        };
        Assert.Equal(Asked() + "\n" + NoAnswer, Said(await Visit(NextWeek)));
        Assert.Single(_server.Requests); // a redirect is not followed
    }

    [Fact]
    public async Task ALongAnswerIsNoAnswer()
    {
        await Visit(First);
        _answer = c => c.Response.WriteAsync("""{"newest":"0.3.1","security":true}""" + new string(' ', 300));
        Assert.Equal(Asked() + "\n" + NoAnswer, Said(await Visit(NextWeek)));
    }

    /// <summary>It says "sent" only when there was somebody to send it to.</summary>
    [Fact]
    public async Task WhatDidNotLeaveIsNotCalledSent()
    {
        await Visit(First);
        using var other = new DoorTests.Papers(host: "getsenn.dev");
        Func<Door, Door>[] ways =
        [
            door => door with { Connect = (_, _) => throw new SocketException() },
            door => Here(door) with { Trusted = other.Root }, // somebody else answers in its place
            door =>
                door with
                {
                    Connect = async (_, ct) =>
                    {
                        await Task.Delay(Timeout.Infinite, ct);
                        throw new UnreachableException();
                    },
                }, // nobody says no either
        ];
        for (var i = 0; i < ways.Length; i++)
        {
            Assert.Equal(NotAsked, Said(await Visit(NextWeek.AddDays(7 * i), Ours(way: ways[i]))));
            Assert.Equal("", Said(await Visit(NextWeek.AddDays(7 * i + 1)))); // one try a week, also then
        }
        Assert.Empty(_server.Requests);
    }

    /// <summary>docs/dependencies.md promises that the note says so.</summary>
    [Fact]
    public async Task WithoutLibsslTheNoteSaysThatItIsMissing()
    {
        await Visit(First);
        Assert.Equal(
            "We did not ask getsenn.dev for a newer version. That needs OpenSSL (libssl), and we found none here that works.",
            Said(await Visit(NextWeek, Ours(way: door => Here(door) with { HasTls = () => false })))
        );
        Assert.Equal("", Said(await Visit(NextWeek.AddDays(1)))); // one try a week, also then
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task ASlowAnswerIsNotWaitedFor()
    {
        await Visit(First);
        var held = new TaskCompletionSource<TimeSpan>();
        _answer = async c =>
        {
            var since = Stopwatch.StartNew();
            await Task.Delay(Timeout.Infinite, c.RequestAborted).ContinueWith(_ => { }, TaskScheduler.Default);
            held.SetResult(since.Elapsed);
        };
        var took = Stopwatch.StartNew();
        Assert.Equal(Asked() + "\n" + NoAnswer, Said(await Visit(NextWeek)));
        Assert.InRange(took.Elapsed, TimeSpan.FromSeconds(2.9), TimeSpan.FromSeconds(12));
        // The server sees only the request, and not the rest of the visit.
        Assert.InRange(
            await held.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct),
            TimeSpan.FromSeconds(1),
            TimeSpan.FromSeconds(5)
        );
    }

    [Fact]
    public void TheNumberFrom1To4()
    {
        var kept = new HelloKept(new(2030, 3, 5), null);
        Assert.Equal(
            [1, 1, 1, 2, 2, 3, 3, 4, 4],
            new[] { 0, 6, 28, 29, 84, 85, 364, 365, 4000 }.Select(d => kept.Age(kept.Since.AddDays(d)))
        );
    }

    [Fact]
    public async Task TheAgeGoesOutAndIntoTheNote()
    {
        await Visit(First);
        foreach (var (days, age) in new[] { (28, 1), (35, 2), (91, 3), (371, 4) })
        {
            Assert.Equal(Asked(age), Said(await Visit(First.AddDays(days))));
        }

        Assert.Equal(
            ["?v=0.3.0&age=1", "?v=0.3.0&age=2", "?v=0.3.0&age=3", "?v=0.3.0&age=4"],
            _server.Requests.Select(r => r.Query)
        );
    }

    /// <summary>The visit is the same with it, without it and when it breaks: what was found, in which order, and the exit code.</summary>
    [Theory]
    [InlineData("checkup")]
    [InlineData("weekly")]
    public async Task ItChangesNothingElse(string what)
    {
        _answer = c => c.Response.WriteAsync("""{"newest":"0.3.1","security":true}""");
        var broken = Ours() with { After = _ => throw new InvalidOperationException("made up") };
        var seen = new List<(int, string, string)>();
        foreach (var plugins in new[] { Older, With(Ours()), With(broken) })
        {
            if (Directory.Exists(Data))
            {
                Directory.Delete(Data, true);
            }

            _calls = 0; // the same moments each time
            await Senn(First, plugins, what);
            var r = await Senn(NextWeek, plugins, what);
            Assert.Equal(
                plugins[^1] == broken
                    ? "Something went wrong with the plugin hello. The visit is saved, and the note is without what it had to say.\n"
                    : "",
                r.Errors
            );
            var note = Said(r.Out) is { Length: > 0 } said
                ? r.Out[..^(said.Length + (what == "weekly" ? 1 : 2))]
                : r.Out;
            if (plugins[^1].Name == "hello" && plugins[^1] != broken)
            {
                note = note.Replace((what == "weekly" ? "" : "\n") + Top(r.Out) + "\n", "");
            }

            var visit = Directory.GetDirectories(Path.Combine(Data, "visits")).Max(StringComparer.Ordinal)!;
            seen.Add(
                (
                    r.Code,
                    note,
                    string.Concat(
                        new[] { "findings.json", "observations.json", "reach.json" }.Select(f =>
                            File.ReadAllText(Path.Combine(visit, f))
                        )
                    )
                )
            );
        }
        Assert.Single(_server.Requests);
        Assert.Equal([seen[0], seen[0]], seen[1..]);
    }

    [Fact]
    public async Task ShowPrintsTheRequestAndSendsNothing()
    {
        async Task<string> Show(DateTimeOffset at, string version = "0.3.0") =>
            (await Senn(at, With(Ours(version)), "plugin", "show", "hello")).Out;
        Assert.Equal(
            """
            hello is on, because nobody turned it off. It asks once a week whether a newer version is out.
            Needs:     nothing
            Starts:    nothing
            Sends:     one request a week to getsenn.dev, with the version and a number from 1 to 4
            Request:   GET https://getsenn.dev/hello?v=0.3.0&age=1
                       User-Agent: senn/0.3.0
            Off when:  a variable of a build server is set (CI, TF_BUILD, JENKINS_URL or TEAMCITY_VERSION); the variable SENN_HELLO is set, and not to on; the variable DO_NOT_TRACK is set, and not to 0 or false; this is not a release (its version is 0.0.0, or not just three numbers)
            Senn starts nothing for it that is not on this label.

            """,
            await Show(First)
        );
        Assert.False(Path.Exists(Data));
        await Visit(First);
        NothingWasSent();
        var later = First.AddDays(98);
        var shown = await Show(later);
        NothingWasSent();
        // What it says is what then goes out.
        await Visit(later);
        var it = Assert.Single(_server.Requests);
        Assert.Contains($"{it.Method} https://getsenn.dev{it.Path}{it.Query}\n", shown);
        Assert.Contains("age=3\n", shown);
        Assert.All(it.Headers.Where(h => !h.StartsWith("Host:")), h => Assert.Contains($" {h}\n", shown));
    }

    /// <summary>Whoever stops us wants the note, and no new request.</summary>
    [Fact]
    public async Task AfterAStopNobodyIsAsked()
    {
        await Visit(First);
        var (store, hello) = (new RecordStore(Data), Ours());
        var visit = new Visit(
            "20300311T000000.000Z",
            "testhost",
            NextWeek,
            false,
            [],
            [],
            [],
            Checkup.Reach.ReachBuilder.Build([]),
            "as it was",
            default
        );
        var (after, _) = await LastWord.AddAsync(
            store,
            visit,
            With(hello),
            TextWriter.Null,
            new FixedClock(NextWeek),
            new CancellationToken(true)
        );
        Assert.Equal("as it was", after.Note);
        NothingWasSent();
    }

    [Fact]
    public async Task ItCannotBeTried() =>
        Assert.Equal(
            (2, "", "The plugin hello has nothing to try. Nothing was changed.\n"),
            await Senn(First, With(Ours()), "plugin", "try", "hello")
        );
}
