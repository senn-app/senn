using System.Globalization;
using Checkup.Probes;
using Checkup.Rules;
using Checkup.Run;
using static Checkup.Plugins.KnownHoles.KnownHoles;

namespace Checkup.Plugins.KnownHoles;

/// <param name="Id">"other" when it does not look like an id.</param>
/// <param name="Installed">"" when it is left out.</param>
/// <param name="Fixed">null: no fix is known. "": there is one, and its version is left out.</param>
public sealed record Hole(string Id, string Package, string Installed, string? Fixed);

/// <summary>Different holes, and not lines: one hole can be in many packages.</summary>
/// <param name="Other">Milder ones, and those that nobody rated.</param>
public sealed record ContainerHoles(
    string Name,
    string Image,
    int CriticalFix,
    int CriticalNoFix,
    int HighFix,
    int HighNoFix,
    int Other,
    IReadOnlyList<Hole> Worst
);

/// <param name="Images">How many different images we looked into.</param>
/// <param name="ImagesWithFix">Those among them with a critical or high hole that has a fix.</param>
/// <param name="JavaListFrom">null: Java archives were not looked into.</param>
public sealed record ImageHolesData(
    string Scanner,
    string Version,
    DateTimeOffset ListFrom,
    DateTimeOffset? JavaListFrom,
    int Images,
    int ImagesWithFix,
    IReadOnlyList<ContainerHoles> Containers
) : ProbeData;

/// <summary>Asks the scanner about each image that a running container uses. Which images these are, the Docker probe said.</summary>
/// <param name="budget">For all images of one visit.</param>
internal sealed class ImageHoles(TimeSpan? budget = null) : IProbe
{
    private const long GB = 1_000_000_000,
        SizeWhenUnknown = 4 * GB;

    /// <summary>With less than that left, we do not begin with another image.</summary>
    private static readonly TimeSpan TooLittle = TimeSpan.FromSeconds(30);

    /// <summary>For all images of one visit. No image gets more than that.</summary>
    internal static readonly TimeSpan ForAll = TimeSpan.FromMinutes(8);

    private readonly TimeSpan _budget = budget ?? ForAll;

    public string Id => Probe;
    public string Title => "Known holes in the images of Docker containers";

    /// <summary>More than the budget, so that the images it reached are not lost with the others.</summary>
    public TimeSpan? Limit => TimeSpan.FromMinutes(10);

    public async Task<Observation> RunAsync(ProbeEnv env, CancellationToken ct)
    {
        var (now, start) = (env.Clock.GetUtcNow(), env.Clock.GetTimestamp());
        Observation Blind(Sight sight, string why, string? unlock = null) => new(Id, sight, why, unlock, now, null);

        var docker = env.Earlier.FirstOrDefault(o => o.Probe == "docker");
        if ((docker?.OwnSight ?? docker?.Sight) == Sight.NotPresent)
        {
            return Blind(Sight.NotPresent, Say("no_docker"));
        }

        if (docker?.Data is not DockerState state)
        {
            return Blind(docker?.Sight ?? Sight.Failed, Say("no_containers"));
        }

        if (env.Runner is not IScanRunner runner || env.Choice is not { } choice)
        {
            return Blind(Sight.Failed, NoImage(Say("no_start")));
        }

        var (ready, not) = await Setup.LookAsync(runner, choice, choice.Kept.GetValueOrDefault(Setup.KeptSha, ""), ct);
        if (ready is null)
        {
            return Blind(not!.Sight, NoImage(not.Why), not.Way);
        }

        if (ready.List is not { } list)
        {
            return Blind(Sight.Failed, NoImage(Say("no_list")), Say("no_list.way"));
        }

        var javaList = choice.Options.Contains(Java) ? ready.JavaList : null;
        var limit = TimeSpan.FromSeconds(int.Parse(choice.Values[KnownHoles.Limit], CultureInfo.InvariantCulture));
        var (answers, troubles) = (new Dictionary<string, ImageAnswer>(), new Dictionary<string, Setup.Trouble>());
        var here = state.Containers.OrderBy(c => c.Name, StringComparer.Ordinal).ToLookup(RuleTable.Runs);
        List<Container> running = [.. here[true]],
            stopped = [.. here[false]];
        // The smallest first: then a big one costs only itself.
        foreach (
            var (image, size) in running
                .GroupBy(c => c.ImageDigest)
                .Select(g => (g.Key, Size: g.Max(c => c.ImageSize) is >= 0 and var known ? known : SizeWhenUnknown))
                .OrderBy(i => i.Size)
                .ThenBy(i => i.Key, StringComparer.Ordinal)
        )
        {
            var left = _budget - env.Clock.GetElapsedTime(start);
            if (left < TooLittle)
            {
                troubles[image] = new(Sight.Failed, Say("no_time"));
            }
            else if (runner.Room < size + GB)
            {
                troubles[image] = new(Sight.Failed, Say("no_room"));
            }
            else if (await Setup.FileAsync(choice.Values[KnownHoles.Program], ready.Sha, ct) is (null, { } bad))
            {
                troubles[image] = bad;
            }
            else
            {
                var result = await runner.ScanAsync(
                    Setup.Row,
                    new ScanCall(
                        choice.Values[KnownHoles.Program],
                        choice.Values[KnownHoles.List],
                        image,
                        javaList is null ? [TrivyRow.SkipJava] : [],
                        limit < left ? limit : left
                    ),
                    ct
                );
                if (Setup.Wrong(result) is { } wrong)
                {
                    troubles[image] = wrong;
                }
                else if (ImageAnswer.Read(result.Stdout.Span, image) is { } answer)
                {
                    if (answer.NothingToSearch)
                    {
                        troubles[image] = new(Sight.Failed, Say("nothing_in_it"))
                        {
                            WhyOfSeveral = Say("nothing_in_them"),
                        };
                    }
                    else
                    {
                        answers[image] = answer;
                    }
                }
                else
                {
                    troubles[image] = new(Sight.Failed, Say("no_form"));
                }
            }
        }

        var seen = running.Where(c => answers.ContainsKey(c.ImageDigest)).ToList();
        List<Container> Those(Func<ImageAnswer, bool> which) => [.. seen.Where(c => which(answers[c.ImageDigest]))];
        List<Gap> gaps =
        [
            .. running
                .Where(c => troubles.ContainsKey(c.ImageDigest))
                .GroupBy(c => troubles[c.ImageDigest])
                .Select(g => new Gap(
                    Images([.. g]),
                    g.Count() == 1
                        ? Say("not_into_it", ("why", g.Key.Why))
                        : Say("not_into_them", ("why", g.Key.WhyOfSeveral ?? g.Key.Why)),
                    KnownHoles.Rule
                )
                {
                    Subjects = Subjects(g),
                    Unlock = g.Key.Way,
                }),
            // They are still there. So what we found in them is not gone, and neither is the answer to it. An image that we
            // looked into for a running container is seen, so nobody is told that it is not.
            .. stopped
                .GroupBy(c => answers.ContainsKey(c.ImageDigest))
                .Select(g => new Gap(Images([.. g]), Say("stopped"), KnownHoles.Rule)
                {
                    Subjects = Subjects(g),
                    OnlyPart = true,
                    Standing = true,
                    OnlyKeeps = g.Key,
                }),
            .. Those(a => a.OddWord) is { Count: > 0 } odd
                ?
                [
                    new Gap(Say("odd_word", ("images", Images(odd))), Say("odd_word.why"), KnownHoles.Rule)
                    {
                        Subjects = Subjects(odd),
                        OnlyPart = true,
                    },
                ]
                : (Gap[])[],
            .. docker
                .Gaps.Where(g => g.Rules.Contains(AboutDetails))
                .Select(g => new Gap(Say("hidden"), Say("hidden.why"), KnownHoles.Rule) { Subjects = g.Subjects }),
            .. Those(a => a.NoUpdates) is { Count: > 0 } old
                ?
                [
                    new Gap(Say("no_updates", ("images", Images(old))), Say("no_updates.why"))
                    {
                        Subjects = Subjects(old),
                        OnlyPart = true,
                        Standing = true,
                    },
                ]
                : (Gap[])[],
            .. JavaGap(choice, javaList, now) is { } java ? [java] : (Gap[])[],
            .. env.Earlier.FirstOrDefault(o => o.Probe == "kube") is { } kube
            && (kube.OwnSight ?? kube.Sight) != Sight.NotPresent
                ? [new Gap(Say("cluster"), Say("cluster.why")) { Standing = true }]
                : (Gap[])[],
        ];
        var data = new ImageHolesData(
            TrivyRow.Name,
            ready.Version.ToString(),
            list,
            javaList,
            answers.Count,
            answers.Values.Count(a => a.CriticalFix + a.HighFix > 0),
            [
                .. seen.Select(c =>
                    answers[c.ImageDigest] is var a
                        ? new ContainerHoles(
                            c.Name,
                            c.Image,
                            a.CriticalFix,
                            a.CriticalNoFix,
                            a.HighFix,
                            a.HighNoFix,
                            a.Other,
                            a.Worst
                        )
                        : null!
                ),
            ]
        );
        return now - list >= OldList
            ? new Observation(
                Id,
                Sight.Stale,
                Say("old_list", ("days", Days(now - list))),
                Say("old_list.way"),
                now,
                data
            )
            {
                Gaps = gaps,
            }
            : new Observation(Id, Sight.Seen, null, null, now, data) { Gaps = gaps };
    }

    /// <summary>What was not looked at goes first: whoever reads the note does not know the scanner.</summary>
    private static string NoImage(string why) => Say("into_none", ("why", why));

    /// <summary>What the Docker probe names when it got no details of a container, and so not its image either.</summary>
    private const string AboutDetails = "R-PRIV-01";

    /// <param name="list">null: archives were skipped, in every image of this visit.</param>
    private static Gap? JavaGap(PluginChoice choice, DateTimeOffset? list, DateTimeOffset now) =>
        !choice.Options.Contains(Java)
            ? new Gap(Say("java"), Say("java.off"))
            {
                Unlock = Say("java.off.way"),
                OnlyPart = true,
                Standing = true,
            } // no rule: the owner wants it so
        : list is not { } from
            ? new Gap(Say("java"), Say("java.no_list"), KnownHoles.Rule)
            {
                Unlock = Say("no_list.way"),
                OnlyPart = true,
            }
        : now - from >= OldList
            ? new Gap(Say("java.new"), Say("java.old_list", ("days", Days(now - from)))) { OnlyPart = true }
        : null;

    private static string Images(IReadOnlyList<Container> of) => KnownHoles.Images([.. of.Select(c => c.Name)]);

    private static List<string> Subjects(IEnumerable<Container> of) => [.. of.Select(c => $"docker/{c.Name}")];
}
