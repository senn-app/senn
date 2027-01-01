using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Checkup.Answers;
using Checkup.Probes;
using Checkup.Reach;
using Checkup.Records;
using Checkup.Redact;
using Checkup.Rules;

namespace Checkup.Notes;

/// <summary>
/// The sentences that the files of a visit keep, with their marks. A record has a title without saying where a name begins
/// in it. What the visit saw is there too, so we put the same sentence together again. Only one that comes out the same,
/// sign for sign, is taken. Every other one, such as a title from an earlier visit, is one that we cannot split.
/// </summary>
internal sealed partial class MarkedTexts
{
    /// <summary>Whole sentences of ours that no name can be in.</summary>
    private static readonly Dictionary<string, string?> Ours = Wording
        .All.Values.Where(w => !w.Contains('{'))
        .SelectMany(w => new[] { w, w.TrimEnd('.') })
        .Distinct()
        .ToDictionary(w => w, string? (w) => w);

    private readonly Dictionary<string, string?> _marked = new(Ours);

    /// <param name="earlier">Records of other visits too: a title of something that is gone is from one of them.</param>
    public MarkedTexts(Visit visit, IEnumerable<FindingRecord> earlier)
    {
        foreach (var hit in RuleTable.All.SelectMany(rule => rule.Find(visit.Observations)))
        {
            Add(hit.Marked);
            if (hit.ResourceType == "container")
            {
                Add(ReachFacts.WithAWayIn(hit.Marked));
            }
        }

        foreach (var o in visit.Observations)
        {
            var title = RuleTable.ProbeTitle(o.Probe);
            Add(title, title);
            AddProbeWords(o.Why, null);
            AddProbeWords(o.Unlock, null);
            foreach (var gap in o.Gaps)
            {
                AddProbeWords(gap.What, gap.Subjects);
                AddProbeWords(gap.Why, gap.Subjects);
                AddProbeWords(gap.Unlock, gap.Subjects);
                Add($"{ProbeWords.Marked(gap.What, gap.Subjects)}: {ProbeWords.Marked(gap.Why, gap.Subjects)}");
            }
        }

        var wayTo = ReachFacts.WithMarks(visit.Reach);
        foreach (var record in visit.Records.Where(r => r.StatusId != FindingRecord.Gone))
        {
            foreach (var sentence in wayTo(record))
            {
                Add(sentence);
            }

            foreach (var change in record.Unmapped.Ours.Answer?.Changes ?? [])
            {
                AddValue(record, change.Fact, change.Then);
                AddValue(record, change.Fact, change.Now);
            }
        }

        foreach (var record in visit.Records.Concat(earlier))
        {
            if (!_marked.ContainsKey(record.FindingInfo.Title))
            {
                AddTitleWithoutName(record);
            }

            if (ReachFacts.Of(record).GetValueOrDefault(ReachFacts.RestsOn) is { } rests && IsWayWithoutName(rests))
            {
                Add(rests, rests);
            }
        }
    }

    /// <summary>
    /// A title from an earlier visit in which there is no name. The names in all others we cannot find any more: a program
    /// can be called like one of our words.
    /// </summary>
    private void AddTitleWithoutName(FindingRecord record)
    {
        var ((type, subject), facts) = ((record.Resources[0].Type, record.Resources[0].Uid), ReachFacts.Of(record));
        if (RuleTable.TypesWithoutNames.Contains(type))
        {
            Add(record.FindingInfo.Title, record.FindingInfo.Title);
        }
        else if (type == "probe")
        {
            Add(RuleTable.BlindTitle(record.Resources[0].Name, facts.GetValueOrDefault("why", "")));
        }
        // Nobody saw a program there. So the rule says the same of a port that has none, and only the numbers are from the visit.
        else if (
            type == "listener"
            && facts.GetValueOrDefault("process", "") == ""
            && subject.Split('/') is [var proto, var address, _, ..]
            && PortList.In(facts) is { Numbers: [var number, ..] } ports
            && int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var port)
            && RuleTable.All.SingleOrDefault(r => r.Id == record.FindingInfo.Analytic.Uid) is { } rule
        )
        {
            foreach (var seesAll in (bool[])[false, true])
            {
                var listeners = new Listeners([new Listener(proto, address, port, "", "", 0)], seesAll)
                {
                    SeesEveryProgram = seesAll,
                };
                foreach (var hit in rule.Find([new("host.listeners", Sight.Seen, null, null, default, listeners)]))
                {
                    Add(hit.Marked.Replace($"port {number} ", ports.Name + " ", StringComparison.Ordinal));
                }
            }
        }
    }

    /// <summary>
    /// What we went by on an earlier visit, such as "it listens on every address". It is ours when it is one of our sentences
    /// and ends with our words for a place or with addresses.
    /// </summary>
    private static bool IsWayWithoutName(string rests)
    {
        var port = PortIn().Match(rests).Value;
        return Ways.Select(way => way.Replace("{port}", port, StringComparison.Ordinal))
            .Any(way => rests.StartsWith(way, StringComparison.Ordinal) && IsPlaceWithoutName(rests[way.Length..]));
    }

    private static bool IsPlaceWithoutName(string where) =>
        Places.Any(p =>
            p.IndexOf("{addresses}", StringComparison.Ordinal) is >= 0 and var at
                ? where.StartsWith(p[..at], StringComparison.Ordinal)
                    && where[at..].Split(Counted.Between).All(a => Marks.Address(a) == a)
                : where == p
        );

    /// <summary>The sentences of a way that end with a place, up to that place.</summary>
    private static readonly string[] Ways =
    [
        .. Wording
            .All.Where(w => w.Key.StartsWith("why.rests.", StringComparison.Ordinal) && w.Value.EndsWith("{where}"))
            .Select(w => w.Value[..^"{where}".Length])
            .Where(w => !w.Contains("{name}")),
    ];

    /// <summary>The places that name no interface. An address is no name.</summary>
    private static readonly string[] Places =
    [
        "{addresses}",
        .. Wording
            .All.Where(w => w.Key.StartsWith("where.", StringComparison.Ordinal))
            .Select(w => w.Value)
            .Where(w => !w.Contains('{') || w.EndsWith(" {addresses}") && w.IndexOf('{') == w.LastIndexOf('{')),
    ];

    [GeneratedRegex("(?<=port )[0-9]+", RegexOptions.None, 250)]
    private static partial Regex PortIn();

    public string Of(string text) => _marked.GetValueOrDefault(text) ?? Marks.Mixed(text);

    /// <summary>As a title is kept, and as a fact is.</summary>
    private void Add(string marked)
    {
        var plain = Marks.Plain(marked);
        Add(Scrubber.Scrub(plain).Text, marked);
        Add(Scrubber.Short(plain), marked);
    }

    /// <summary>Two sentences can read the same with their names in other places. Then nobody knows which one it was.</summary>
    private void Add(string kept, string marked)
    {
        if (!_marked.TryAdd(kept, marked) && _marked[kept] != marked)
        {
            _marked[kept] = null;
        }
    }

    private void AddProbeWords(string? text, IReadOnlyList<string>? subjects)
    {
        if (text is not null)
        {
            Add(text, ProbeWords.Marked(text, subjects));
        }
    }

    /// <summary>What a fact was when an answer was given, or is now.</summary>
    private void AddValue(FindingRecord record, string fact, string value)
    {
        // One that we know nothing of can still read like one of our sentences.
        Add(value, ValueOf(record.FindingInfo.Analytic.Uid, fact, value) ?? Marks.Mixed(value));
        if (NoteRenderer.InShort(value) != value)
        {
            Add(NoteRenderer.InShort(value), Marks.Mixed(NoteRenderer.InShort(value)));
        }
    }

    /// <summary>null: we cannot tell which part of it is a name.</summary>
    private static string? ValueOf(string rule, string fact, string value) =>
        fact switch
        {
            "process" => value.Split(Counted.Between) is var programs
            && programs.All(p => IsProgram(p) || p == Listener.Unread)
                ? string.Join(Counted.Between, programs.Select(Marks.Program))
                : null,
            "image_name" => Marks.Of(value),
            "addresses" or "host_addresses" => value.Split(Counted.Between) is var all
            && all.All(a => a == "*" || IPAddress.TryParse(a, out _))
                ? string.Join(Counted.Between, all.Select(Marks.Address))
                : null,
            PortList.Fact or RuleTable.Case or RuleTable.SocketUid => value,
            _ => RuleTable
                .All.SingleOrDefault(r => r.Id == rule)
                ?.Counts.Facts.FirstOrDefault(f => f.Fact == fact)
                ?.Steps
                is null
                ? null
                : value,
        };

    /// <summary>Linux keeps 15 signs of the name of a program. What we say in the place of one is longer.</summary>
    internal static bool IsProgram(string text) => text.Length is > 0 and <= 15;
}
