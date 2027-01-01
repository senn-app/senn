using System.Text.Json;
using Checkup.Notes;
using Checkup.Outside;

namespace Checkup.Plugins.Hello;

/// <summary>
/// Once a week it asks getsenn.dev whether a newer version is out. It is on unless somebody turns it off. The first note
/// only says so, and nothing is sent before a later week.
/// </summary>
internal static class Hello
{
    public const string Name = "hello",
        FileName = "hello.json";
    private const string Host = "getsenn.dev";

    /// <summary>What a build has that nobody released. A release gets its numbers from its tag.</summary>
    private const string NoRelease = "0.0.0";

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(3);
    private const int MostRead = 300;

    /// <param name="version">Three numbers.</param>
    public static Plugin Plugin(string version) =>
        new(
            Name,
            PluginKind.After,
            new Label
            {
                Sends = Place.Address,
                Hosts = [Host],
                Says = new Says { Files = [FileName] },
                OffWhen =
                [
                    new("ci", a => Build.Any(name => !string.IsNullOrWhiteSpace(a.Variable(name)))),
                    new("variable", a => Says(a, "SENN_HELLO") is not ("" or "on")), // whatever else somebody writes there, they hardly want it on
                    new("do_not_track", a => Says(a, "DO_NOT_TRACK") is not ("" or "0" or "false")),
                    new("no_release", _ => version == NoRelease || HelloAnswer.Numbers(version) is null),
                ],
            }
        )
        {
            OnUnlessOff = true,
            After = visit => AfterAsync(visit, version),
            WouldSend = (file, now) =>
                InWords(Request(version, (file is null ? null : HelloKept.From(file))?.Age(Day(now)) ?? 1)),
        };

    private static readonly string[] Build = ["CI", "TF_BUILD", "JENKINS_URL", "TEAMCITY_VERSION"];

    private static string Says(Around around, string variable) =>
        around.Variable(variable)?.Trim().ToLowerInvariant() ?? "";

    private static DateOnly Day(DateTimeOffset at) => DateOnly.FromDateTime(at.UtcDateTime);

    /// <summary>All that is ever sent. A test names each part of it, and is red when there is one more.</summary>
    private static Errand Request(string version, int age) =>
        new(
            HttpMethod.Get,
            new Uri($"https://{Host}/hello?v={version}&age={NoteRenderer.Number(age)}"),
            Limit,
            MostRead
        )
        {
            UserAgent = $"{Brand.Name}/{version}",
        };

    private static IReadOnlyList<string> InWords(Errand it) => [$"{it.Method} {it.To}", $"User-Agent: {it.UserAgent}"];

    private static async Task<Added> AfterAsync(AfterVisit visit, string version)
    {
        var today = Day(visit.Now);
        var (isFirst, age) = (false, 0);
        HelloAnswer? known = null;
        // When another program has the folder, this says no: then nobody is asked, and what we know is still said.
        // Written down before anything goes out. Whatever happens after this, nobody asks twice in one week.
        var mayAsk = visit.ChangeFile(file =>
        {
            var kept = file is null ? null : HelloKept.From(file);
            known = kept?.Answer;
            isFirst = kept is null && HelloKept.IsPossible(today);
            if (kept?.MayAsk(today) != true)
            {
                return null;
            }

            age = kept.Age(today);
            return (kept with { Asked = today }).ToFile();
        });
        if (isFirst)
        {
            return new([visit.TurnsOff(command => Say("first", ("command", command)))], () =>
                visit.ChangeFile(file =>
                    file is not null && HelloKept.From(file) is not null ? null : new HelloKept(today, null).ToFile()
                )
            );
        }

        if (!mayAsk)
        {
            return WithNewer([], known, version);
        }

        // Without a way to stop it, because then nobody could say whether it left. It has its own 3 seconds.
        var brought = await visit.Door.AskAsync(Request(version, age), CancellationToken.None);
        if (!brought.Left)
        {
            return WithNewer([Say(brought.How == Came.NoLibssl ? "no_libssl" : "not_asked")], known, version);
        }

        var asked = Say("asked", ("version", version), ("age", NoteRenderer.Number(age)));
        if (Read(brought) is not { } answer)
        {
            return WithNewer([asked, Say("no_answer")], known, version);
        }

        visit.ChangeFile(file =>
            file is not null && HelloKept.From(file) is { } kept ? (kept with { Answer = answer }).ToFile() : null
        );
        return WithNewer([asked], answer, version);
    }

    /// <summary>Every note names a newer version, until one runs that is at least as new. A security release cannot wait until the end of the note.</summary>
    private static Added WithNewer(IReadOnlyList<string> lines, HelloAnswer? answer, string version)
    {
        if (HelloAnswer.Numbers(answer?.Newest) is not { } newest || newest <= HelloAnswer.Numbers(version))
        {
            return new(lines);
        }

        var newer = Say(
            answer!.Security ? "newer.security" : "newer",
            ("newest", newest.ToString(3)),
            ("version", version)
        );
        return answer.Security ? new(lines) { AtTheTop = [newer] } : new([.. lines, newer]);
    }

    private static string Say(string key, params (string, string)[] slots) =>
        Wording.Say($"plugin.{Name}.{key}", slots);

    /// <summary>
    /// Three numbers and a yes or no. No text of the answer gets any further than here. What else is in it, a later site may
    /// have added: we do not look at it. null: one of the two is not there once, or not as it should be.
    /// </summary>
    private static HelloAnswer? Read(Brought brought)
    {
        if (brought is not { How: Came.Answered, Status: 200 })
        {
            return null;
        }

        try
        {
            using var json = JsonDocument.Parse(brought.Body);
            if (json.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            JsonElement? Only(string name) =>
                json.RootElement.EnumerateObject().Where(p => p.NameEquals(name)).Select(p => p.Value).ToArray()
                    is [var one]
                    ? one
                    : null;
            return
                Only("newest") is { ValueKind: JsonValueKind.String } newest
                && Only("security") is { ValueKind: JsonValueKind.True or JsonValueKind.False } security
                && HelloAnswer.Numbers(newest.GetString()) is { } numbers
                ? new HelloAnswer(numbers.ToString(3), security.GetBoolean())
                : null;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) // the second is half a letter
        {
            return null;
        }
    }
}
