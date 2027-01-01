using Checkup.Notes;
using Checkup.Redact;
using Checkup.Run;

namespace Checkup.Plugins.KnownHoles;

/// <summary>Known holes in the images of the containers, from a scanner that the owner put on the server. Off until it is turned on.</summary>
internal static class KnownHoles
{
    public const string Name = "known-holes",
        Probe = "docker.holes",
        Rule = "R-HOLE-01";
    public const string Program = "program",
        List = "list",
        Limit = "limit",
        Java = "java";

    /// <summary>Older than this, a list is said to be old. A new main list appears every day, and one for Java every three days.</summary>
    public static readonly TimeSpan OldList = TimeSpan.FromDays(8);

    public static Plugin Plugin() =>
        new(
            Name,
            PluginKind.Look,
            new Label
            {
                Needs =
                [
                    new("docker", _ => Path.Exists(CheckupOptions.UsualDockerSocket)),
                    new("scanner", c => c.Values.TryGetValue(Program, out var file) && File.Exists(file))
                    {
                        NamedBy = Program,
                    },
                    new("list", c => IsThere(c, TrivyRow.MainList)) { NamedBy = List },
                    new("java", c => !c.Options.Contains(Java) || IsThere(c, TrivyRow.JavaList)) { NamedBy = List },
                ],
                Starts = [new("trivy", "scan.trivy")],
                Says = new Says
                {
                    Probes = [Probe],
                    Rules = [Rule],
                    Data = [typeof(ImageHolesData)],
                },
                Options = [Java],
                Asks =
                [
                    new(Program, AskKind.File) { Called = TrivyRow.Name, Page = "docs/known-holes.md" },
                    new(List, AskKind.Folder) { Within = TrivyRow.Files },
                    new(Limit, AskKind.Seconds)
                    {
                        Least = 30,
                        Most = (int)ImageHoles.ForAll.TotalSeconds,
                        Usual = 120,
                    },
                ],
            }
        )
        {
            Check = TurnOn.CheckAsync,
            Marked = Marked,
        };

    /// <summary>The version call names a list also when only the small file about it is there. So we look for the list itself.</summary>
    internal static bool IsThere(PluginChoice choice, string file) =>
        choice.Values.TryGetValue(List, out var folder) && File.Exists(Path.Combine(folder, file));

    internal static string Say(string key, params ReadOnlySpan<(string, string)> slots) =>
        Wording.Say($"plugin.{Name}.{key}", slots);

    /// <summary>Why we did not look into an image, out of what the gap about it says. All of it, when there is no more in it.</summary>
    internal static string ReasonIn(string why) =>
        new[] { "not_into_it", "not_into_them" }
            .Select(key => Say(key, ("why", "")))
            .FirstOrDefault(said => why.StartsWith(said, StringComparison.Ordinal))
            is { } before
            ? why[before.Length..]
            : why;

    private const int MaxNames = 5;

    /// <param name="mark">What to put around each name. null: nothing.</param>
    internal static string Images(IReadOnlyList<string> containers, Func<string, string>? mark = null)
    {
        string Name(string name) => PlainText.Name(name) is var plain && mark is not null ? mark(plain) : plain;
        if (containers.Count == 1)
        {
            return Say("image", ("name", Name(containers[0])));
        }

        var names =
            string.Join(", ", containers.Take(MaxNames).Select(Name))
            + (
                containers.Count > MaxNames
                    ? " " + Wording.Say("since.more", ("count", NoteRenderer.Number(containers.Count - MaxNames)))
                    : ""
            );
        return Say("images", ("count", NoteRenderer.Number(containers.Count)), ("names", names));
    }

    /// <summary>
    /// What a gap about images says, with marks around the names. A container can be called like one of our words, so we do
    /// not look for its name: we write the sentence again. null: it is none of these, or not to the letter.
    /// </summary>
    internal static string? Marked(string text, IReadOnlyList<string> subjects)
    {
        const string docker = "docker/";
        if (subjects.Count == 0 || !subjects.All(s => s.StartsWith(docker, StringComparison.Ordinal)))
        {
            return null;
        }

        string[] names = [.. subjects.Select(s => s[docker.Length..])];
        var (plain, marked) = (Images(names), Images(names, Marks.Of));
        return text == plain ? marked
            // Why we did not look into them. A reason of ours has no name in it, and any other one is not split.
            : ReasonIn(text) is var why && why != text && ProbeWords.IsFixed(why) ? text
            : new[] { "no_updates", "odd_word" }.FirstOrDefault(key => text == Say(key, ("images", plain))) is { } its
                ? Say(its, ("images", marked))
            : null;
    }

    /// <summary>A list from tomorrow is from today: some clock is wrong, and not by much.</summary>
    internal static string Days(TimeSpan age) =>
        (int)age.TotalDays switch
        {
            <= 0 => "less than a day",
            1 => "1 day",
            var days => $"{NoteRenderer.Number(days)} days",
        };

    /// <summary>The slots of its sentences.</summary>
    internal static string[] SlotsFor(string key) =>
        key[$"plugin.{Name}.".Length..] switch
        {
            "found" or "found.other" or "too_old" => ["version"],
            "found.list" or "found.java" or "old_list" or "java.old_list" => ["days"],
            "into_none" or "not_into_it" or "not_into_them" => ["why"],
            "image" => ["name"],
            "images" => ["count", "names"],
            "odd_word" or "no_updates" => ["images"],
            _ => [],
        };
}
