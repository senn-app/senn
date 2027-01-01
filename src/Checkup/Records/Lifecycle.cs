using Checkup.Probes;
using Checkup.Redact;

namespace Checkup.Records;

/// <summary>
/// Something nobody looked at this time: all that rests on a probe (Rules is null), or only some rules and subjects.
/// </summary>
public sealed record NotChecked(
    string Probe,
    IReadOnlyList<string>? Rules,
    IReadOnlyList<string>? Subjects,
    IReadOnlyList<string> Except,
    string Why
)
{
    /// <summary>What stands before the reason in a record. When a plugin is off, the reason says all of it.</summary>
    internal const string ThisTime = "not checked this time: ";

    public static NotChecked Of(string probe, Gap gap) =>
        new(probe, gap.Rules, gap.Subjects, gap.Except, $"{gap.What}: {gap.Why}") { OnlyThese = gap.OnlyThese };

    /// <summary>The plugin is off. Then its rules count as a whole, and Why is the whole sentence.</summary>
    public bool Off { get; init; }

    /// <summary>See the same of a gap.</summary>
    internal Func<string, bool>? OnlyThese { get; init; }

    public bool Covers(FindingRecord finding)
    {
        if (Off && Rules?.Contains(finding.FindingInfo.Analytic.Uid) == true)
        {
            return true;
        }

        if (
            finding.Unmapped.Ours.Evidence.All(e => e.Probe != Probe)
            || Rules?.Contains(finding.FindingInfo.Analytic.Uid) == false
        )
        {
            return false;
        }

        var subject = finding.Resources[0].Uid;
        // A subject that was scrubbed when it was written can no longer be compared. Then it counts as not looked at.
        return Subjects is null && Except.Count == 0
            || subject.Contains(Scrubber.Mark)
            || (Subjects is null || Subjects.Any(s => Matches(s, subject)))
                && !Except.Contains(subject)
                && OnlyThese?.Invoke(subject) != false;
    }

    /// <summary>The probe saw it, and it is as it was. There only was no room for it among what it names.</summary>
    internal bool IsStillSeen(FindingRecord finding) =>
        OnlyThese is not null && !finding.Resources[0].Uid.Contains(Scrubber.Mark) && Covers(finding);

    /// <summary>A "*" stands for any text.</summary>
    internal static bool Matches(string pattern, string text)
    {
        var parts = pattern.Split('*');
        if (parts.Length == 1)
        {
            return pattern == text;
        }

        if (!text.StartsWith(parts[0], StringComparison.Ordinal))
        {
            return false;
        }

        var at = parts[0].Length;
        foreach (var part in parts[1..^1])
        {
            var next = text.IndexOf(part, at, StringComparison.Ordinal);
            if (next < 0)
            {
                return false;
            }

            at = next + part.Length;
        }
        return text.Length - at >= parts[^1].Length && text.EndsWith(parts[^1], StringComparison.Ordinal);
    }
}

/// <summary>What happens to a finding on the next visit.</summary>
public static class Lifecycle
{
    public static IReadOnlyList<FindingRecord> Merge(
        IReadOnlyDictionary<string, FindingRecord> prev,
        IReadOnlyList<FindingRecord> found,
        IReadOnlyList<NotChecked> notChecked,
        DateTimeOffset now
    )
    {
        var merged = new List<FindingRecord>();
        foreach (var f in found)
        {
            // One that was gone and is back counts as new.
            var known = prev.TryGetValue(f.FindingInfo.Uid, out var p) && p.StatusId != FindingRecord.Gone;
            merged.Add(
                f.WithActivity(
                    known ? FindingRecord.Updated : FindingRecord.Created,
                    known ? FindingRecord.StillThere : FindingRecord.New,
                    now
                ) with
                {
                    FindingInfo = f.FindingInfo with
                    {
                        FirstSeenTime = known ? p!.FindingInfo.FirstSeenTime : now.ToUnixTimeMilliseconds(),
                        LastSeenTime = now.ToUnixTimeMilliseconds(),
                    },
                }
            );
        }

        var foundIds = found.Select(f => f.FindingInfo.Uid).ToHashSet();
        foreach (var (uid, p) in prev.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (foundIds.Contains(uid) || p.StatusId == FindingRecord.Gone)
            {
                continue;
            }

            if (notChecked.Any(n => n.IsStillSeen(p)))
            {
                var seen = p.WithActivity(FindingRecord.Updated, FindingRecord.StillThere, now);
                merged.Add(
                    seen with
                    {
                        FindingInfo = seen.FindingInfo with { LastSeenTime = now.ToUnixTimeMilliseconds() },
                    }
                );
                continue;
            }

            var why = notChecked.FirstOrDefault(n => n.Covers(p)) is { } it
                ? it.Off
                    ? it.Why
                    : NotChecked.ThisTime + it.Why
                : null;
            merged.Add(
                why is null
                    ? p.WithActivity(FindingRecord.Closed, FindingRecord.Gone, now)
                    : p.WithActivity(FindingRecord.Updated, FindingRecord.StillThere, now) with
                    {
                        StatusDetail = why,
                    }
            );
        }
        return merged;
    }
}
