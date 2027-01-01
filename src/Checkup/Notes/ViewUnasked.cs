using Checkup.Probes;
using Checkup.Reach;
using Checkup.Records;
using Checkup.Rules;

namespace Checkup.Notes;

/// <summary>
/// What changed among the ports and sites that raise no question. Nobody answers those, so without this list a file would
/// say "new: 0" beside a site that opened to the internet. The sentences and their order are those of the note, and here
/// none is cut off. It counts from where new and gone do, so after a weekly note not from the visit before.
/// </summary>
internal sealed class ViewUnasked
{
    /// <summary>The areas whose ports and sites are rows of the map.</summary>
    private static readonly string[] OfTheMap = ["host.listeners", "docker", "kube", "web"];

    public ViewUnasked(Visit visit, ViewReach reach)
    {
        if (visit.ComparedWith is null)
        {
            return;
        }

        var weekly = visit.SinceWeekly;
        var since = NoteRenderer.RowsSince(visit, weekly?.Visits ?? visit.Earlier);
        var morePorts = weekly is null ? visit.MorePorts : weekly.MorePorts;
        Changes =
        [
            .. (morePorts ?? []).Select(more => new ViewChange(
                Sentence.Read(NoteRenderer.OfMorePorts(more, Print.WithMarks)),
                [
                    .. visit
                        .Records.Where(r => r.StatusId != FindingRecord.Gone && Picked.HolderIn(r) == more.Program)
                        .SelectMany(reach.RowsOf)
                        .Distinct(),
                ]
            )),
            .. (since?.Changes ?? []).Select(change => new ViewChange(
                Sentence.Read(NoteRenderer.OfRow(change, Print.WithMarks)),
                reach.RowsOf(change.Nodes)
            )),
        ];
        // The note of the visit speaks of the visit before. When we count from another one, that sentence would be about the wrong one.
        Doubts =
            weekly is not null && (since is null || morePorts is null)
                ? [Wording.Say("weekly.blind.compare")]
                : [.. NoteRenderer.DoubtsAbout(since)];
        var comparedNone = since is not { Compared: > 0 };
        var mayMiss =
            Doubts.Count > 0 || visit.Observations.Any(o => OfTheMap.Contains(o.Probe) && ViewBuilder.IsNotSeen(o));
        Count = Changes.Count == 0 && comparedNone && mayMiss ? null : Changes.Count;
    }

    public IReadOnlyList<ViewChange> Changes { get; } = [];

    /// <summary>Why there may be more of them. Only our own words.</summary>
    public IReadOnlyList<string> Doubts { get; } = [];

    /// <summary>null: there is nothing to compare with, or not one of the ports and sites could be compared.</summary>
    public int? Count { get; }
}
