using System.Globalization;
using System.Text.Json;
using Checkup.Answers;
using Checkup.Json;
using Checkup.Plugins;
using Checkup.Probes;
using Checkup.Reach;
using Checkup.Redact;
using Checkup.Rules;

namespace Checkup.Records;

/// <summary>Whether the last visit can be read again as it was.</summary>
internal enum LastVisitIs
{
    /// <summary>There is none.</summary>
    Missing,

    /// <summary>Another version of this program made it. One from before there was visit.json is such a one too.</summary>
    FromAnotherVersion,

    /// <summary>The folder of the newest one has no findings yet: it is being saved, or somebody ended it.</summary>
    NotWhole,

    Damaged,
    Whole,
}

/// <summary>Reads a visit again as it was. Nothing in here writes, makes a folder or closes one, also not when something is wrong.</summary>
public sealed partial class RecordStore
{
    private const string MetaName = "visit.json";

    /// <summary>The only place that writes it.</summary>
    private void SaveMeta(Visit visit) =>
        Write(Path.Combine(Visits, visit.Id, MetaName), Bytes(VisitMeta.Of(visit), CheckupJson.Default.VisitMeta));

    /// <summary>For a visit that is saved already, when it turns out that its note counts from somewhere else.</summary>
    internal void SaveComparedWith(Visit visit) => SaveMeta(visit);

    /// <summary>The time of the last visit that was saved, by the name of its folder. null: there is none that we can name.</summary>
    internal DateTimeOffset? LastVisitAt() =>
        Has(Visits)
        && Directory
            .EnumerateDirectories(Visits)
            .Where(v => File.Exists(Path.Combine(v, "findings.json")))
            .Max(StringComparer.Ordinal)
            is { } last
            ? TimeIn(Path.GetFileName(last))
            : null;

    /// <summary>Whether a visit of ours can have a folder with this name.</summary>
    internal static bool IsVisit(string name) => TimeIn(name) is not null;

    /// <summary>The folder of the newest visit, whatever is in it. One that has no name of ours is no visit.</summary>
    private string? NewestVisit() =>
        Has(Visits)
            ? Directory
                .EnumerateDirectories(Visits)
                .Select(v => Path.GetFileName(v))
                .Where(IsVisit)
                .Max(StringComparer.Ordinal)
            : null;

    /// <summary>
    /// The last visit, as it was when its note was made, without what a model said about it. Throws when we may not look
    /// into the folders or read a file: then nobody knows whether anything is wrong with them.
    /// </summary>
    internal (LastVisitIs Is, Visit? Visit) ReadLastVisit()
    {
        // Asked first: a visit that gets whole between the two questions is then the last one, and not one that is missing.
        var newest = NewestVisit();
        var last = LastVisit();
        // An older one in its place would be taken for the state of today.
        if (newest is not null && string.CompareOrdinal(newest, last) > 0)
        {
            return (LastVisitIs.NotWhole, null);
        }

        if (last is not { } id)
        {
            return (LastVisitIs.Missing, null);
        }

        try
        {
            if (MetaOf(id) is not { } bytes || !IsMetaOfThisVersion(bytes))
            {
                return (LastVisitIs.FromAnotherVersion, null);
            }

            return
                JsonSerializer.Deserialize(bytes, CheckupJson.Default.VisitMeta) is { } meta
                && meta.IsWhole(id)
                && Again(meta) is { } visit
                ? (LastVisitIs.Whole, visit)
                : (LastVisitIs.Damaged, null);
        }
        // Not to be allowed to read is no damage, and whoever calls says whose the file is.
        catch (Exception e)
            when (e is not UnauthorizedAccessException && IsNotReadable(e) || e is NotSupportedException)
        {
            return (LastVisitIs.Damaged, null);
        }
    }

    /// <summary>null: there is no such file. Nobody asks for it before, because it can be gone a moment later.</summary>
    private byte[]? MetaOf(string id)
    {
        try
        {
            return RegularFile.ReadBytes(Path.Combine(Visits, id, MetaName), MaxFile);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }

    private Visit? Again(VisitMeta meta)
    {
        // LoadFindings takes a file that we may not read for one that is damaged.
        var findings = JsonSerializer.Deserialize(
            ReadOf(meta.Id, "findings.json"),
            CheckupJson.Default.IReadOnlyListFindingRecord
        );
        var observations = ReadObservations(meta.Id);
        if (
            findings?.All(r => r?.IsWhole() == true) != true
            || !observations.All(IsWhole)
            || ReadWholeReach(meta.Id) is not var (reach, asSaved, fellTogether)
            || meta.Counts != VisitMeta.Count.Of(findings, observations, asSaved)
            // Each finding of a visit has its time. Those of another visit have another one, also when they are as many.
            || findings.Any(r => r.Time != meta.At.ToUnixTimeMilliseconds())
        )
        {
            return null;
        }

        return new(
            meta.Id,
            meta.Host,
            meta.At,
            meta.First,
            meta.Into(observations),
            meta.Into(findings),
            [],
            meta.Into(reach),
            "",
            default
        )
        {
            Data = PluginCommand.IsUsual(_folder) ? null : _folder,
            AsRoot = meta.AsRoot,
            OnlyCounted = meta.OnlyCounted,
            ComparedWith = meta.ComparedWith,
            ComparedWithNothing = meta.ComparedWithNothing,
            SinceWeekly = meta.ComparedWith is { Kind: ComparedBaseline.WeeklyNote } weekly
                ? SinceWeekly(weekly.Folder ?? Time(weekly.At), findings)
                : null,
            DamagedRecords = meta.DamagedRecords,
            OtherVersions = meta.OtherVersions,
            DamagedReplies = meta.DamagedReplies,
            LastVisitUnread = meta.LastVisitUnread,
            LeftReplies = meta.LeftReplies,
            FellTogether = fellTogether,
            UnusablePlugins = meta.UnusablePlugins,
            OpenPlugins = meta.OpenPlugins,
            Earlier = Earlier(before: meta.Id),
            Moved = meta.Moved,
            AnswerOfGone = gone =>
                meta.Stayed.GetValueOrDefault(gone.FindingInfo.Uid)
                ?? PutAwayAt(gone.Time).FirstOrDefault(a => a.Uid == gone.FindingInfo.Uid),
            MorePorts = [.. meta.MorePorts.Select(p => (p.Program, p.Then, p.Now))],
            TopLines = meta.TopLines,
            LastLines = meta.LastLines,
        };
    }

    private WeeklyBaseline SinceWeekly(string id, IReadOnlyList<FindingRecord> now) =>
        new(
            UpTo(id),
            LoadFindings(id) is { } then
                ? Picked.MoreThan(then.DistinctBy(r => r.FindingInfo.Uid).ToDictionary(r => r.FindingInfo.Uid), now)
                : null
        );

    /// <summary>
    /// A map of an older version is mended by leaving out what makes no sense. This one is our own, so when something would
    /// be left out it is damaged: rows would be missing, and nobody would say so. Two names that differ only in what we take
    /// out for safety are one in every file of ours. They do not count as something that is left out, or a server with two
    /// such names would have a damaged visit after each check-up.
    /// </summary>
    private (ReachMap Map, ReachMap AsSaved, int FellTogether)? ReadWholeReach(string id) =>
        JsonSerializer.Deserialize(ReadOf(id, "reach.json"), CheckupJson.Default.ReachMap)
            is { Nodes: { } nodes, Edges: { } edges } map
        && FellTogether(nodes) is var same
        && map.Mended() is var mended
        && mended.Nodes.Count == nodes.Count - same
        && mended.Edges.Count == edges.Count
            ? (mended, map, same)
            : null;

    private static int FellTogether(IEnumerable<Node?> nodes) =>
        nodes
            .Select(n => n?.Id)
            .Where(id => id?.Contains(Scrubber.Mark, StringComparison.Ordinal) == true)
            .GroupBy(id => id)
            .Sum(same => same.Count() - 1);

    private static bool IsWhole(Observation? o) =>
        o is { Probe: not null, Gaps: not null } && o.Gaps.All(g => g is { What: not null, Why: not null });

    /// <summary>Asked before anything else, because the rest of it may look like ours.</summary>
    private static bool IsMetaOfThisVersion(byte[] bytes)
    {
        using var meta = JsonDocument.Parse(bytes);
        // One that is no object, or names no format, is damaged and not from another version.
        return meta.RootElement.ValueKind != JsonValueKind.Object
            || !meta.RootElement.TryGetProperty("format", out var format)
            || format.ValueKind != JsonValueKind.String
            || format.GetString() == VisitMeta.ThisFormat;
    }
}
