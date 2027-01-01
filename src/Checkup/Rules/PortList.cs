using Checkup.Records;

namespace Checkup.Rules;

/// <summary>
/// The ports of a finding: the fact "port" with all its parts. The one place that reads and writes it, because a list
/// that is cut must not be counted, held against another one, or shown to its last sign.
/// </summary>
/// <param name="IsCut">A version that kept no parts wrote it, and there were more. How many, nobody knows.</param>
internal sealed record PortList(IReadOnlyList<string> Numbers, bool IsCut)
{
    public const string Fact = "port";

    /// <summary>As many stand in a sentence. A name has 80 signs, and a longer one would be cut in the middle of a number.</summary>
    private const int MostShown = 9,
        ShownOfMore = 7;

    /// <summary>null: it is not about a port, or the record does not say.</summary>
    public static PortList? In(IReadOnlyDictionary<string, string> facts) =>
        Counted.Whole(Fact, facts) is { Length: > 0 } text ? Of(text) : null;

    public static PortList In(FindingRecord r) => In(ReachFacts.Of(r)) ?? new([], false);

    /// <param name="text">All parts in one. Half a number is none, so what the cut went through is left out.</param>
    public static PortList Of(string text)
    {
        var all = text.Split(Counted.Between, StringSplitOptions.RemoveEmptyEntries);
        var isCut = text.EndsWith('…');
        return new(isCut ? all[..^1] : all, isCut);
    }

    /// <summary>Whether these are the same ports. Of a list that is cut, nobody can say so.</summary>
    public bool IsSameAs(PortList other) => !IsCut && !other.IsCut && Numbers.ToHashSet().SetEquals(other.Numbers);

    /// <summary>Whether Name has every one of them.</summary>
    public bool IsNamedWhole => !IsCut && Numbers.Count <= MostShown;

    /// <summary>"port 45123", "ports 45123 and 50001", "ports 40000, 40001, 40002, 40003, 40004, 40005, 40006 and 33 more".</summary>
    public string Name
    {
        get
        {
            var shown = Numbers.Count <= MostShown ? Numbers : [.. Numbers.Take(ShownOfMore)];
            var list = string.Join(Counted.Between, shown);
            return shown.Count == 0 ? "a port"
                : IsCut ? $"ports {list} and more"
                : shown.Count < Numbers.Count ? $"ports {list} and {Numbers.Count - shown.Count} more"
                : shown.Count == 1 ? $"port {list}"
                : $"ports {string.Join(Counted.Between, shown.SkipLast(1))} and {shown[^1]}";
        }
    }

    /// <summary>The same facts with these ports, and nothing left of the ones that stood there.</summary>
    public IReadOnlyDictionary<string, string> InsteadOfThoseIn(IReadOnlyDictionary<string, string> facts) =>
        facts
            .Where(f => f.Key == Fact || !Counted.IsPartOf(Fact, f.Key))
            .SelectMany(f =>
                f.Key == Fact ? Counting.Parts(Fact, string.Join(Counted.Between, Numbers)) : [(f.Key, f.Value)]
            )
            .ToDictionary(f => f.Item1, f => f.Item2);
}
