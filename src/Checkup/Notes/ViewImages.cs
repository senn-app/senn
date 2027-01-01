using Checkup.Plugins.KnownHoles;
using Checkup.Probes;
using Checkup.Reach;
using Checkup.Rules;

namespace Checkup.Notes;

/// <summary>
/// What the scanner said about the images of containers, or why it said nothing. All that the view knows about that plugin
/// is here.
/// </summary>
internal sealed class ViewImages
{
    private readonly Observation? _seen;
    private readonly Dictionary<string, ContainerHoles> _holes;
    private readonly IReadOnlyList<Observation> _all;

    public ViewImages(IReadOnlyList<Observation> observations)
    {
        _all = observations;
        _seen = observations.FirstOrDefault(o => o.Probe == KnownHoles.Probe);
        _holes = ((_seen?.Data as ImageHolesData)?.Containers ?? [])
            .GroupBy(c => c.Name)
            .ToDictionary(same => same.Key, same => same.MaxBy(Worse)!);
    }

    private static (int, int) Worse(ContainerHoles c) => (c.CriticalFix, c.HighFix);

    /// <summary>
    /// Those of the worst image that we looked into, and beside them why there may be more. When nobody looked into any,
    /// there is no number, and the reason is said.
    /// </summary>
    public (ViewHoles? Holes, Sentence? NotChecked) Of(IReadOnlyList<(Node Container, Node? Port)> containers)
    {
        var worst = containers
            .Select(c => _holes.GetValueOrDefault(c.Container.Name))
            .OfType<ContainerHoles>()
            .MaxBy(Worse);
        return worst is null
            ? (null, WhyNot(containers[0].Container.Name))
            : (new(worst.CriticalFix, worst.HighFix), WhyMore(containers));
    }

    /// <summary>Why a number may be too small. null: we know of nothing that we missed.</summary>
    private Sentence? WhyMore(IReadOnlyList<(Node Container, Node? Port)> containers)
    {
        var looked = containers.ToLookup(c => _holes.ContainsKey(c.Container.Name));
        List<(Node, Node?)> left = [.. looked[false]];
        List<string> why =
        [
            .. _seen?.Sight == Sight.Stale ? [Wording.Say("view.holes.may.old_list")] : (string[])[],
            .. (_seen?.ToldGaps ?? []).SelectMany(g => InPart(g, [.. looked[true]])).Distinct(),
        ];
        if (left.Count > 0)
        {
            why.Insert(0, About(left));
        }

        return why.Count == 0 ? null : Sentence.Read(NoteRenderer.Begin(Together(why)) + ".");
    }

    /// <summary>With a comma before each, because one of them has a comma in it already.</summary>
    private static string Together(List<string> reasons) =>
        reasons.Count == 1 ? reasons[0] : $"{string.Join(", ", reasons.SkipLast(1))}, and {reasons[^1]}";

    /// <summary>
    /// A gap in the images that we did look into. It is kept as a text, so we know it again by its words. One that we do
    /// not know counts too: it is better to say too often that there may be more.
    /// </summary>
    private static IEnumerable<string> InPart(Gap gap, List<(Node Container, Node? Port)> looked)
    {
        var isAboutThem =
            gap.Subjects is not { } subjects || looked.Exists(c => subjects.Contains($"docker/{c.Container.Name}"));
        if (!isAboutThem || gap.What == KnownHoles.Say("cluster"))
        {
            return [];
        }

        return
        [
            gap.What == KnownHoles.Say("java") ? Wording.Say("view.holes.may.no_java")
            : gap.What == KnownHoles.Say("java.new") ? Wording.Say("view.holes.may.old_java")
            : gap.Why == KnownHoles.Say("no_updates.why") ? Wording.Say("view.holes.may.no_updates")
            : gap.Why == KnownHoles.Say("odd_word.why") ? Wording.Say("view.holes.may.odd_word")
            : Wording.Say("view.holes.may.other"),
        ];
    }

    /// <summary>Behind a site we name the port, because that is what the site leads to. Else we name the container.</summary>
    private static string About(List<(Node Container, Node? Port)> images)
    {
        var words = images
            .Select(c =>
                c.Port is { } at && WaysIn.PortOf(at) is { Port: > 0 and var port }
                    ? Wording.Say("view.holes.left.port", ("port", NoteRenderer.Number(port)))
                    : Wording.Say("view.holes.left.name", ("name", Marks.Of(c.Container.Name)))
            )
            .Distinct()
            .ToList();
        return Wording.Say(
            words.Count == 1 ? "view.holes.left" : "view.holes.left.many",
            ("which", NoteRenderer.Joined(words, and: true))
        );
    }

    private Sentence WhyNot(string container)
    {
        if (_seen is { Data: null, Why: { Length: > 0 } why })
        {
            return Sentence.Read(NoteRenderer.Begin(ProbeWords.Marked(why)) + ".");
        }

        var gap = _seen?.Gaps.FirstOrDefault(g =>
            g.Rules.Contains(KnownHoles.Rule) && g.Subjects?.Contains($"docker/{container}") == true
        );
        return Sentence.Read(
            Wording.Say(
                gap is null ? "view.holes.not_looked" : "view.holes.because",
                ("name", Marks.Of(container)),
                ("why", gap is null ? "" : ProbeWords.Marked(KnownHoles.ReasonIn(gap.Why)))
            )
        );
    }

    /// <summary>Somebody looked into at least one image.</summary>
    public bool HasOne => _seen?.Data is ImageHolesData { Containers.Count: > 0 };

    /// <summary>Why there may be more known holes than we count. null: we saw all of every image, or there is none.</summary>
    public string? NotSeen
    {
        get
        {
            var docker = _all.FirstOrDefault(o => o.Probe == "docker");
            // Nobody looks into the images of a cluster yet.
            var ofCluster = _all.Any(o => o.Probe == "kube" && IsThere(o))
                ? Wording.Say("view.tile.holes.cluster")
                : null;
            if (_seen is not { Data: ImageHolesData data })
            {
                return docker is not null && !IsThere(docker) ? ofCluster : Wording.Say("view.tile.holes.none");
            }

            var looked = data.Containers.Select(c => $"docker/{c.Name}").ToHashSet();
            var missesImages =
                _seen.ToldGaps.Any(g => g.Rules.Contains(KnownHoles.Rule) && g.Subjects?.All(looked.Contains) == false)
                || docker is not null && Checker.CouldNotSee(docker);
            return missesImages ? Wording.Say("view.tile.holes")
                : ofCluster is not null ? ofCluster
                : _seen.Sight != Sight.Seen || _seen.ToldGaps.Any() ? Wording.Say("view.tile.holes.part")
                : null;
        }
    }

    private static bool IsThere(Observation o) => (o.OwnSight ?? o.Sight) != Sight.NotPresent;
}
