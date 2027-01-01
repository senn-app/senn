using System.Globalization;
using Checkup.Plugins.KnownHoles;
using Checkup.Records;
using Checkup.Rules;

namespace Checkup.Notes;

/// <summary>
/// The order of findings, in both notes. How bad a thing is comes first. Among equals: from where it can be reached, then
/// what may be open to more than we saw, then the rules in the order of their table, then the numbers, then the name, and last the id.
/// Nothing we did not see moves a finding down.
/// </summary>
internal static class Order
{
    /// <summary>So many images have a line of their own. The others share one.</summary>
    private const int MostImages = 3;

    private static readonly Dictionary<string, int> Rules = RuleTable
        .All.Index()
        .ToDictionary(r => r.Item.Id, r => r.Index);

    /// <summary>What is worse stands first.</summary>
    private static readonly Comparer<FindingRecord> Worse = Comparer<FindingRecord>.Create(
        (a, b) =>
        {
            var by = b.SeverityId.CompareTo(a.SeverityId);
            by = by != 0 ? by : ReachFacts.Step(a).CompareTo(ReachFacts.Step(b));
            by = by != 0 ? by : ReachFacts.IsInDoubt(b).CompareTo(ReachFacts.IsInDoubt(a));
            by = by != 0 ? by : Rule(a).CompareTo(Rule(b));
            by = by != 0 ? by : Numbers(a, b);
            by = by != 0 ? by : Port(a).CompareTo(Port(b));
            by = by != 0 ? by : string.CompareOrdinal(a.Resources[0].Name, b.Resources[0].Name);
            // A port on two addresses is two findings with one name.
            return by != 0 ? by : string.CompareOrdinal(a.FindingInfo.Uid, b.FindingInfo.Uid);
        }
    );

    public static IEnumerable<FindingRecord> InOrder(this IEnumerable<FindingRecord> records) => records.Order(Worse);

    /// <summary>What one rule found is one item, so that thirty containers with the same trouble do not hide the rest.</summary>
    public static List<List<FindingRecord>> Items(
        IEnumerable<FindingRecord> records,
        Func<FindingRecord, string> key
    ) => InOrder(records.GroupBy(key).Select(g => g.InOrder().ToList()));

    /// <summary>The same, and each of the worst images has an item of its own. The other images share one.</summary>
    public static List<List<FindingRecord>> PerImage(List<List<FindingRecord>> items)
    {
        var images = InOrder(
            items.SelectMany(i => i).Where(IsOfImage).GroupBy(ImageOf).Select(g => g.InOrder().ToList())
        );
        return InOrder([
            .. items.Where(i => !IsOfImage(i[0])),
            .. images.Take(MostImages),
            .. images.Count > MostImages
                ? [images.Skip(MostImages).SelectMany(i => i).InOrder().ToList()]
                : (List<FindingRecord>[])[],
        ]);
    }

    public static bool IsOfImage(FindingRecord r) => IsOfImage(r.FindingInfo.Analytic.Uid);

    public static bool IsOfImage(string rule) => rule == KnownHoles.Rule;

    /// <summary>One name can stand for an old image and a new one. The numbers tell them apart, and the line says them.</summary>
    public static (string? Image, string? Critical, string? High) ImageOf(FindingRecord r)
    {
        var facts = ReachFacts.Of(r);
        return (
            facts.GetValueOrDefault("image"),
            facts.GetValueOrDefault("critical_fix"),
            facts.GetValueOrDefault("high_fix")
        );
    }

    private static List<List<FindingRecord>> InOrder(IEnumerable<List<FindingRecord>> items) =>
        [.. items.OrderBy(i => i[0], Worse)];

    private static int Rule(FindingRecord r) => Rules.GetValueOrDefault(r.FindingInfo.Analytic.Uid, int.MaxValue);

    /// <summary>The numbers that count for an answer to this rule, in the order of its table. Only two findings of one rule get here.</summary>
    private static int Numbers(FindingRecord a, FindingRecord b)
    {
        if (Rule(a) >= RuleTable.All.Count)
        {
            return 0;
        }

        foreach (var fact in RuleTable.All[Rule(a)].Counts.Facts.Where(f => f.Steps is not null))
        {
            var (one, other) = (Number(a, fact.Fact), Number(b, fact.Fact));
            if (one == other)
            {
                continue;
            }

            // A number we do not have moves nothing down.
            return one is null ? -1
                : other is null ? 1
                : fact.Down ? one.Value.CompareTo(other.Value)
                : other.Value.CompareTo(one.Value);
        }

        return 0;
    }

    private static int? Number(FindingRecord r, string fact) =>
        int.TryParse(
            ReachFacts.Of(r).GetValueOrDefault(fact),
            NumberStyles.AllowLeadingSign,
            CultureInfo.InvariantCulture,
            out var n
        )
            ? n
            : null;

    private static int Port(FindingRecord r) => Number(r, "port") ?? 0;
}
