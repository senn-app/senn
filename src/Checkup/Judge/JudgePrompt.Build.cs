using System.Globalization;
using System.Text;
using System.Text.Json;
using Checkup.Json;
using Checkup.Notes;
using Checkup.Probes;
using Checkup.Reach;
using Checkup.Records;
using Checkup.Redact;

namespace Checkup.Judge;

/// <summary>What kind of server it is: numbers and fixed words, and no name.</summary>
/// <param name="Docker">"seen", "not_present" or "blind". Kube and Web too.</param>
public sealed record HostProfile(
    string Docker,
    string Kube,
    string Web,
    int Containers,
    int Workloads,
    int Sites,
    int OpenToAnywhere,
    int Findings
)
{
    public static HostProfile From(IReadOnlyList<Observation> observations, ReachMap reach, int findings)
    {
        string Saw(string probe) =>
            observations.FirstOrDefault(o => o.Probe == probe)?.Sight switch
            {
                Sight.Seen or Sight.Stale => "seen",
                Sight.NotPresent => "not_present",
                _ => "blind",
            };
        T? Data<T>()
            where T : ProbeData => observations.Select(o => o.Data).OfType<T>().FirstOrDefault();
        return new HostProfile(
            Saw("docker"),
            Saw("kube"),
            Saw("web"),
            Data<DockerState>()?.Containers.Count ?? 0,
            Data<KubeState>()?.Workloads.Count ?? 0,
            Data<WebState>()?.Sites.Count ?? 0,
            reach.Nodes.Count(n => n.Kind == "listener" && n.Zone == Zone.Anywhere),
            findings
        );
    }
}

public static partial class JudgePrompt
{
    /// <summary>
    /// The questions, from the JSON we wrote to disk. Between the marker lines each finding is one line of JSON in which
    /// "&lt;", "&gt;" and line breaks are written as codes, so no name can look like the end of the data.
    /// </summary>
    public static IReadOnlyList<Chunk> Build(
        ReadOnlyMemory<byte> findingsJson,
        HostProfile profile,
        int perChunk = PerQuestion
    )
    {
        var open = (
            JsonSerializer.Deserialize(findingsJson.Span, CheckupJson.Default.IReadOnlyListFindingRecord)
            ?? throw new JsonException()
        )
            .Where(r => r.StatusId != FindingRecord.Gone)
            .ToList();
        var about = profile with { Findings = open.Count };
        // As the note lists them. So when there are more than we may ask about, the most severe were asked about.
        return
        [
            .. NoteRenderer
                .Items(open)
                .SelectMany(item => item)
                .Chunk(perChunk)
                .Select(
                    (some, i) =>
                        new Chunk(i + 1, [.. some.Select(r => r.FindingInfo.Uid)], Text(some, about))
                        {
                            Answered =
                            [
                                .. some.Where(r => r.StatusId == FindingRecord.Answered).Select(r => r.FindingInfo.Uid),
                            ],
                        }
                ),
        ];
    }

    private static string Text(FindingRecord[] findings, HostProfile about)
    {
        var nonce = Crypto.RandomCode.Next();
        var text = new StringBuilder();
        text.Append("About the server:\n")
            .Append(Line(json => Profile(json, about)))
            .Append('\n')
            .Append("The schema of your answer:\n")
            .Append(Schema)
            .Append('\n')
            .Append("The findings, one per line:\n<<<DATA ")
            .Append(nonce)
            .Append('\n');
        foreach (var finding in findings)
        {
            text.Append(Line(json => Finding(json, finding))).Append('\n');
        }

        return text.Append("DATA ").Append(nonce).Append(">>>\n").ToString();
    }

    private static string Line(Action<Utf8JsonWriter> write)
    {
        var line = new MemoryStream();
        using (var json = new Utf8JsonWriter(line)) // its usual encoder writes everything but plain letters, digits and signs as codes
        {
            json.WriteStartObject();
            write(json);
            json.WriteEndObject();
        }
        return Encoding.UTF8.GetString(line.ToArray());
    }

    private static void Profile(Utf8JsonWriter json, HostProfile p)
    {
        json.WriteString("docker", p.Docker);
        json.WriteString("kube", p.Kube);
        json.WriteString("web", p.Web);
        json.WriteNumber("containers", p.Containers);
        json.WriteNumber("workloads", p.Workloads);
        json.WriteNumber("sites", p.Sites);
        json.WriteNumber("open_to_anywhere", p.OpenToAnywhere);
        json.WriteNumber("findings", p.Findings);
    }

    internal static readonly string[] Severities = ["informational", "low", "medium", "high", "critical"];

    /// <summary>What is sent about one finding, and nothing else. docs/second-opinion-details.md lists the same.</summary>
    private static void Finding(Utf8JsonWriter json, FindingRecord r)
    {
        void Say(string name, string? value)
        {
            if (value is null)
            {
                json.WriteNull(name);
            }
            else
            {
                json.WriteString(name, Scrubber.Scrub(value).Text);
            }
        }
        var ours = r.Unmapped.Ours;
        Say("id", r.FindingInfo.Uid);
        Say("rule", r.FindingInfo.Analytic.Uid);
        Say("kind", CheckupJson.KindText(ours.Kind));
        Say("severity", Severities[r.SeverityId - 1]);
        Say(
            "status",
            r.StatusId switch
            {
                FindingRecord.New => "new",
                FindingRecord.Answered => "answered",
                _ => "still_there",
            }
        );
        Say("owner", ours.Decision.Owner);
        Say("action", ours.Proposal?.Action);
        Say("undo", ours.Undo.Possible);
        Say("subject_type", r.Resources[0].Type);
        Say("subject", r.Resources[0].Uid);
        Say("title", r.FindingInfo.Title);
        json.WriteStartObject("facts");
        foreach (var (name, value) in ours.Evidence.SelectMany(e => e.Facts).DistinctBy(f => f.Key))
        {
            Say(Scrubber.Scrub(name).Text, value);
        }

        json.WriteEndObject();
        Say("answer", ours.Answer is { } answer ? AnswerCommand.Word(answer.Value) : null);
        Say("first_seen", Day(r.FindingInfo.FirstSeenTime));
    }

    private static string? Day(long ms)
    {
        try
        {
            return DateTimeOffset.FromUnixTimeMilliseconds(ms).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }
}
