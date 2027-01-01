using Checkup.Run;
using static Checkup.Plugins.KnownHoles.KnownHoles;

namespace Checkup.Plugins.KnownHoles;

/// <summary>For "plugin on" and "plugin try": asks which version it is and how old its lists are, and looks into no image.</summary>
internal static class TurnOn
{
    public static async Task<Checked> CheckAsync(AtHand it, CancellationToken ct)
    {
        if (it.Runner is not IScanRunner runner)
        {
            return new Checked(Say("no_start"));
        }

        var (ready, not) = await Setup.LookAsync(
            runner,
            it.Choice,
            it.Choice.Kept.GetValueOrDefault(Setup.KeptSha),
            ct
        );
        if (ready is null)
        {
            return new Checked(not!.Why) { Way = not.Way };
        }

        string Days(DateTimeOffset from) => KnownHoles.Days(it.Clock.GetUtcNow() - from);
        string[] found =
        [
            Say("found", ("version", ready.Version.ToString())),
            .. ready.Version == TrivyRow.Watched
                ? []
                : (string[])[Say("found.other", ("version", TrivyRow.Watched.ToString()))],
            ready.List is { } list ? Say("found.list", ("days", Days(list))) : Say("found.no_list"),
            .. !it.Choice.Options.Contains(Java)
                ? []
                : (string[])
                    [ready.JavaList is { } java ? Say("found.java", ("days", Days(java))) : Say("found.no_java")],
        ];
        return new Checked(null, string.Join(' ', found))
        {
            Keep = new Dictionary<string, string> { [Setup.KeptSha] = ready.Sha },
        };
    }
}
