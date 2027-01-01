using Checkup.Answers;
using Checkup.Notes;
using Checkup.Plugins;
using Checkup.Probes;
using Checkup.Reach;
using Checkup.Rules;

namespace Checkup.Records;

/// <summary>What "new" and "gone" are measured from.</summary>
/// <param name="Kind">One of the two below.</param>
public sealed record ComparedBaseline(string Kind, DateTimeOffset At)
{
    public const string Visit = "visit",
        WeeklyNote = "weekly_note";

    /// <summary>The folder of that visit, where the time does not say it: two visits of one moment have two folders.</summary>
    public string? Folder { get; init; }

    internal bool IsWhole() => Kind is Visit or WeeklyNote && (Folder is null || RecordStore.IsVisit(Folder));
}

/// <summary>
/// What the note of a visit rests on and no other file of the visit says: visits/&lt;id&gt;/visit.json. With it a visit
/// can be read again as it was, and its note comes out the same. It is ours alone, so it has no schema. It can change
/// with every version, and then it gets another Format.
/// </summary>
/// <param name="Counts">How much stands in the other files, so that one of another visit is noticed.</param>
/// <param name="Stayed">
/// The answers to what is gone, by the id of the finding, when one of them could not be put away. All others stand in
/// answers/past/ with the time of the visit.
/// </param>
/// <param name="OnlyCounted">See the same of a visit. Which files these are, no file of ours says.</param>
/// <param name="NamesAccounts">See the same of what listens.</param>
internal sealed record VisitMeta(
    string Format,
    string Id,
    string Host,
    DateTimeOffset At,
    bool First,
    VisitMeta.Count Counts,
    bool AsRoot,
    ComparedBaseline? ComparedWith,
    string? ComparedWithNothing,
    int DamagedRecords,
    int OtherVersions,
    int DamagedReplies,
    bool LastVisitUnread,
    int LeftReplies,
    string? UnusablePlugins,
    IReadOnlyDictionary<string, OpenPath> OpenPlugins,
    IReadOnlyList<VisitMeta.MorePort> MorePorts,
    IReadOnlyList<string> TopLines,
    IReadOnlyList<string> LastLines,
    IReadOnlyDictionary<string, IReadOnlyList<Reply>> Moved,
    IReadOnlyDictionary<string, Reply> Stayed,
    IReadOnlyDictionary<string, VisitMeta.OfFinding> Findings,
    IReadOnlyDictionary<string, VisitMeta.OfNode> Nodes,
    IReadOnlyDictionary<string, IReadOnlyList<int>> QuietGaps,
    int OnlyCounted,
    bool NamesAccounts
)
{
    /// <summary>In every file. One with another format is from another version of this program.</summary>
    public const string ThisFormat = "senn.visit/v0";

    public sealed record Count(int Findings, int Observations, int Nodes, int Edges)
    {
        internal static Count Of(
            IReadOnlyCollection<FindingRecord> findings,
            IReadOnlyCollection<Observation> observations,
            ReachMap map
        ) => new(findings.Count, observations.Count, map.Nodes.Count, map.Edges.Count);
    }

    public sealed record MorePort(string Program, int Then, int Now);

    public sealed record Missing(string Probe, string Part);

    /// <summary>What findings.json leaves out of a finding, by its id. Only of one that has any of it.</summary>
    public sealed record OfFinding(
        bool TookOver,
        IReadOnlyList<Missing> ReachMissing,
        IReadOnlyList<Change> Changes,
        string? PortsThen,
        bool ProgramUnseen,
        bool WayInSince
    )
    {
        internal static OfFinding Of(FindingRecord record)
        {
            var (ours, answer) = (record.Unmapped.Ours, record.Unmapped.Ours.Answer);
            return new(
                ours.TookOver,
                [.. ours.ReachMissing.Select(m => new Missing(m.Probe, m.Part))],
                answer?.Changes ?? [],
                answer?.PortsThen,
                answer?.ProgramUnseen ?? false,
                answer?.WayInSince ?? false
            );
        }

        internal bool SaysNothing =>
            this is { TookOver: false, PortsThen: null, ProgramUnseen: false, WayInSince: false }
            && ReachMissing.Count + Changes.Count == 0;

        internal bool IsWhole() =>
            ReachMissing?.All(m => m is { Probe: not null, Part: not null }) == true
            && Changes?.All(c => c is { Fact: not null, Then: not null, Now: not null }) == true;

        internal FindingRecord Into(FindingRecord record) =>
            record with
            {
                Unmapped = new(
                    record.Unmapped.Ours with
                    {
                        TookOver = TookOver,
                        ReachMissing = [.. ReachMissing.Select(m => (m.Probe, m.Part))],
                        Answer = record.Unmapped.Ours.Answer is { } answer
                            ? answer with
                            {
                                Changes = Changes,
                                PortsThen = PortsThen,
                                ProgramUnseen = ProgramUnseen,
                                WayInSince = WayInSince,
                            }
                            : null,
                    }
                ),
            };
    }

    /// <summary>What reach.json leaves out of a node, by its id. Only of one that has any of it.</summary>
    public sealed record OfNode(IReadOnlyList<string> ContainerDoors, bool Done);

    internal static VisitMeta Of(Visit visit) =>
        new(
            ThisFormat,
            visit.Id,
            visit.Host,
            visit.At,
            visit.First,
            Count.Of(visit.Records, visit.Observations, visit.Reach),
            visit.AsRoot,
            visit.ComparedWith,
            visit.ComparedWithNothing,
            visit.DamagedRecords,
            visit.OtherVersions,
            visit.DamagedReplies,
            visit.LastVisitUnread,
            visit.LeftReplies,
            visit.UnusablePlugins,
            visit.OpenPlugins,
            [.. visit.MorePorts.Select(p => new MorePort(p.Program, p.Then, p.Now))],
            visit.TopLines,
            visit.LastLines,
            visit.Moved,
            visit
                .Records.Where(r => visit.LeftReplies > 0 && r.StatusId == FindingRecord.Gone)
                .Select(visit.AnswerOfGone)
                .OfType<Reply>()
                .ToDictionary(a => a.Uid),
            visit
                .Records.Select(r => (r.FindingInfo.Uid, Its: OfFinding.Of(r)))
                .Where(r => !r.Its.SaysNothing)
                .ToDictionary(r => r.Uid, r => r.Its),
            visit
                .Reach.Nodes.Where(n => n.Done || n.ContainerDoors.Count > 0)
                .DistinctBy(n => n.Id)
                .ToDictionary(n => n.Id, n => new OfNode(n.ContainerDoors, n.Done)),
            visit
                .Observations.DistinctBy(o => o.Probe)
                .Select(o =>
                    (
                        o.Probe,
                        Quiet: (IReadOnlyList<int>)[.. o.Gaps.Index().Where(g => g.Item.OnlyKeeps).Select(g => g.Index)]
                    )
                )
                .Where(o => o.Quiet.Count > 0)
                .ToDictionary(o => o.Probe, o => o.Quiet),
            visit.OnlyCounted,
            visit.Observations.Any(o => o.Data is Listeners { NamesAccounts: true })
        );

    /// <summary>Somebody may have changed the file. What it says becomes sentences, so the words it names have to be ours.</summary>
    internal bool IsWhole(string id) =>
        Id == id
        && !string.IsNullOrEmpty(Host)
        && Counts is not null
        && ComparedWith?.IsWhole() != false
        && (ComparedWithNothing is null || WeeklyRenderer.CountsFromNothing.Contains(ComparedWithNothing))
        && (UnusablePlugins is null || Wording.All.ContainsKey(UnusablePlugins))
        && OpenPlugins?.Values.All(p => p?.IsWhole() == true) == true
        && MorePorts?.All(p => p is { Program: not null }) == true
        && TopLines?.All(l => l is not null) == true
        && LastLines?.All(l => l is not null) == true
        && Moved?.Values.All(all => all is { Count: > 0 } && all.All(r => r?.IsWhole() == true)) == true
        && Stayed?.All(a => a.Value?.IsWhole() == true && a.Value.Uid == a.Key) == true
        && Findings?.Values.All(f => f?.IsWhole() == true) == true
        && Nodes?.Values.All(n => n is { ContainerDoors: { } doors } && doors.All(d => d is not null)) == true
        && QuietGaps?.Values.All(g => g is not null) == true;

    /// <summary>The findings with what their file leaves out.</summary>
    internal IReadOnlyList<FindingRecord> Into(IReadOnlyList<FindingRecord> records) =>
        [.. records.Select(r => Findings.TryGetValue(r.FindingInfo.Uid, out var its) ? its.Into(r) : r)];

    internal ReachMap Into(ReachMap map) =>
        map with
        {
            Nodes =
            [
                .. map.Nodes.Select(n =>
                    Nodes.TryGetValue(n.Id, out var its)
                        ? n with
                        {
                            ContainerDoors = its.ContainerDoors,
                            Done = its.Done,
                        }
                        : n
                ),
            ],
        };

    internal IReadOnlyList<Observation> Into(IReadOnlyList<Observation> observations) =>
        [
            .. observations.Select(o =>
                o with
                {
                    Data = o.Data is Listeners l ? l with { NamesAccounts = NamesAccounts } : o.Data,
                    Gaps = QuietGaps.TryGetValue(o.Probe, out var quiet)
                        ? [.. o.Gaps.Select((g, i) => quiet.Contains(i) ? g with { OnlyKeeps = true } : g)]
                        : o.Gaps,
                }
            ),
        ];
}
