using Checkup.Notes;

namespace Checkup.Tests.Support;

internal static class ReachRows
{
    private const string Each = "- For each of these ";

    /// <summary>The note says once what several rows rest on. This puts it back under each of them.</summary>
    public static string Apart(string reach)
    {
        var lines = new List<string>();
        var rests = "";
        foreach (var line in reach.Split('\n'))
        {
            if (line.StartsWith(Each))
            {
                rests = "  We know this from: " + line[(line.IndexOf(" from: ", StringComparison.Ordinal) + 7)..];
                continue;
            }
            lines.Add(line.StartsWith("  - ") ? line[2..] : line);
            if (line.StartsWith("  - "))
            {
                lines.Add(rests);
            }
        }
        return string.Join("\n", lines);
    }

    /// <summary>
    /// Without the line about a tunnel that nobody can see. It stands under every list of ports on this server only.
    /// WhoHoldsItTests hold it. The tests that use this are about the other doubts.
    /// </summary>
    public static string WithoutTheUnseenTunnel(string reach) =>
        Unseen.Aggregate(reach, (text, line) => text.Replace($"{line}\n\n", "").Replace($"\n{line}", ""));

    private static readonly string[] Unseen =
    [
        Wording.Say("zone.this_server.tunnel"),
        Wording.Say("zone.this_server.tunnel.root"),
    ];
}
