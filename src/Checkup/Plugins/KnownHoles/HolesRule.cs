using System.Globalization;
using Checkup.Notes;
using Checkup.Probes;
using Checkup.Records;
using Checkup.Redact;
using Checkup.Rules;

namespace Checkup.Plugins.KnownHoles;

/// <summary>One finding for a container whose image has holes with a fix: a fixed version of the package exists. Whether an image with it exists, the scanner does not say. A hole without a fix raises nothing: there is nothing to do about it yet.</summary>
internal static class HolesRule
{
    private const int Low = 2,
        Medium = 3,
        High = 4,
        LongestFact = 200;

    public static Rule Rule() =>
        new(
            KnownHoles.Rule,
            Kind.OutOfDate,
            null,
            "n/a",
            RuleTable.NothingToUndo,
            "you",
            "Somebody who can reach the program may be able to use one of these holes. The scanner only compares version numbers: it cannot tell whether one can be used here.",
            "If you want the fixes, look whether a newer version is out. Fixed versions of the packages exist, but we cannot see whether an image has them. If none does, build the image anew or use another one.",
            "",
            // The steps differ because the numbers do: a few critical ones are many, and a few high ones are usual.
            Counting.On(
                Steps("critical_fix", "critical", "the critical holes with a fix", 3, 10, 30),
                Steps("high_fix", "high", "the high ones with a fix", 10, 50, 200),
                new Counted(RuleTable.Case, "the last critical hole is fixed and high ones are left")
                {
                    Mildest = "high",
                    Say = v => v == "critical" ? "critical holes with a fix" : "only high holes with a fix",
                    Ahead = now =>
                        now[RuleTable.Case] == "critical"
                            ? "the last critical hole is fixed and high ones are left"
                            : null,
                }
            ) with
            {
                Worst = High,
            },
            Find
        );

    private static Counted Steps(string fact, string what, string subject, params int[] steps) =>
        new(fact, $"{subject} reach {Counted.Or(steps)}")
        {
            Steps = steps,
            Reaches = left => $"{subject} reach {left}",
            Say = v => $"{what}: {v}",
        };

    private static IEnumerable<Hit> Find(IReadOnlyList<Observation> all)
    {
        if (RuleTable.Get<ImageHolesData>(all) is not var (seen, holes))
        {
            yield break;
        }

        foreach (var c in holes.Containers.Where(c => c.CriticalFix + c.HighFix > 0))
        {
            var critical = c.CriticalFix > 0;
            string[] counts =
            [
                .. critical ? [$"{Text(c.CriticalFix)} critical"] : (string[])[],
                .. c.HighFix > 0 ? [$"{Text(c.HighFix)} high"] : (string[])[],
            ];
            yield return new Hit(
                $"docker/{c.Name}",
                "container",
                c.Name,
                null,
                $"The image of {Marks.Of(c.Name)} ({Marks.Of(c.Image)}) has known holes with a fix: {string.Join(", ", counts)}",
                critical ? Medium : Low,
                [seen],
                [
                    (RuleTable.Case, critical ? "critical" : "high"),
                    ("critical_fix", Text(c.CriticalFix)),
                    ("critical_nofix", Text(c.CriticalNoFix)),
                    ("high_fix", Text(c.HighFix)),
                    ("high_nofix", Text(c.HighNoFix)),
                    ("other", Text(c.Other)),
                    .. c.Worst.Select((h, i) => ($"worst_{Text(i + 1)}", InWords(h))),
                    ("image", c.Image),
                ]
            );
        }
    }

    /// <summary>What the title of a finding ends with then.</summary>
    internal const string AndAWayIn = ", and there is a way in from anywhere";

    /// <summary>One step more severe, because the map shows a way in from anywhere to the container.</summary>
    /// <param name="docker">Who saw the container. null when nobody could this time.</param>
    internal static FindingRecord WithAWayIn(FindingRecord r, Observation? docker)
    {
        var (ours, first) = (r.Unmapped.Ours, r.Unmapped.Ours.Evidence[0]);
        first = first with { Facts = first.Facts.Append(new(RuleTable.OpenPort, "yes")).ToDictionary() };
        return r with
        {
            SeverityId = r.SeverityId + 1,
            FindingInfo = r.FindingInfo with { Title = r.FindingInfo.Title + AndAWayIn },
            Unmapped = new Unmapped(
                ours with
                {
                    Evidence = docker is null
                        ? [first]
                        : [first, new Evidence(docker.Probe, docker.Sight, docker.SeenAt, first.Facts)],
                }
            ),
        };
    }

    /// <summary>Whole or shorter, and never cut: half a version is another version.</summary>
    private static string InWords(Hole hole)
    {
        var fix =
            hole.Fixed is null ? "no fix is known"
            : hole.Fixed == "" || hole.Installed == "" ? "a fix exists"
            : $"fixed in {hole.Fixed}";
        string[] ways =
        [
            .. hole.Installed == "" || hole.Fixed == ""
                ? (string[])[]
                : [$"{hole.Id} in {hole.Package} {hole.Installed}, {fix}"],
            $"{hole.Id} in {hole.Package}, {(hole.Fixed is null ? fix : "a fix exists")}",
        ];
        return ways.FirstOrDefault(w => w.Length <= LongestFact && Scrubber.Scrub(w).Text == w) ?? hole.Id;
    }

    private static string Text(int n) => n.ToString(CultureInfo.InvariantCulture);
}
