using System.Text.RegularExpressions;
using Checkup.Json;
using Checkup.Reach;

namespace Checkup.Notes;

/// <summary>
/// What the reach of one thing rests on, as one sentence of the wording file and in the words of the reach list. It goes
/// into a record, so it is plain text here, and the note makes it safe again.
/// </summary>
/// <param name="withMarks">For the view, with the names marked. null: for a record.</param>
internal sealed partial class ReachWords(ReachMap map, Print? withMarks = null)
{
    private readonly Print _print = withMarks ?? Print.Note;
    private readonly ReachSection.Rows _rows = new(map, print: withMarks);

    /// <summary>"container proxy or the web server".</summary>
    public string Who(List<Unread> unread) => Unescaped(_rows.Who(unread));

    public string Why(Node asked, Way way)
    {
        var (from, next) = (way.Path[0].Node, way.Path[0].Next);
        var said = from.Kind switch
        {
            "listener" => Say(
                next switch
                {
                    null when from.SeenBy?.Contains("host.listeners") == true => "port",
                    null when from.SeenBy?.Contains("docker") == true => "port.docker",
                    null when from.SeenBy?.Contains("kube") == true => "port.cluster",
                    null => "port.files",
                    { Probe: "kube" } => "cluster",
                    { Kind: "published_by" } => "docker",
                    _ => "leads",
                },
                ("port", NoteRenderer.Number(WaysIn.PortOf(from)!.Value.Port)),
                ("where", Where(from))
            ),
            "site" => Say("site", ("name", _print.Name(from.Name))),
            _ when from.Id != asked.Id => Say("through", ("name", _print.Thing(from))),
            _ when from is { Done: true, RestsOn: RestsOn.NotRunning } => Wording.Say("why.rests.done"),
            _ when from.RestsOn is null => Wording.Say("why.rests.not_in_map"),
            _ when Wording.All.ContainsKey($"why.rests.{Word(from)}.{from.Kind}") => Wording.Say(
                $"why.rests.{Word(from)}.{from.Kind}"
            ),
            _ => Wording.Say($"rests.{Word(from)}", ("where", "")),
        };
        return Unescaped(said).TrimEnd('.');
    }

    private static string Word(Node n) => CheckupJson.WordOf(n.RestsOn!.Value);

    private static string Say(string key, params ReadOnlySpan<(string, string)> values) =>
        Wording.Say("why.rests." + key, values);

    /// <summary>IPv4 and IPv6 are two listeners, and one port to a person.</summary>
    private string Where(Node listener) =>
        ReachSection.Rows.Where(
            [
                .. map.Nodes.Where(n =>
                    n.Kind == "listener" && n.Zone == listener.Zone && WaysIn.PortOf(n) == WaysIn.PortOf(listener)
                ),
            ],
            _print
        );

    /// <summary>With marks nothing was escaped.</summary>
    private string Unescaped(string text) => withMarks is null ? Plain(text) : text;

    /// <summary>The way back from NoteRenderer.Escape.</summary>
    internal static string Plain(string escaped) =>
        Escaped()
            .Replace(escaped, m =>
                m.Value switch
                {
                    "&lt;" => "<",
                    "&gt;" => ">",
                    "&amp;" => "&",
                    var sign => sign[1..],
                }
            );

    [GeneratedRegex(@"&(?:lt|gt|amp);|\\.", RegexOptions.None, 250)]
    private static partial Regex Escaped();
}
