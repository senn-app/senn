using System.Text;
using System.Text.Json;
using Checkup.Json;
using Checkup.Judge;
using Checkup.Probes;
using Checkup.Reach;
using Checkup.Redact;
using Checkup.Run;

namespace Checkup.Records;

/// <summary>What a second opinion needs in the data folder. Without one, none of it is there.</summary>
public sealed partial class RecordStore : IWorkFolders
{
    private const string WorkFolder = "judge-";

    /// <summary>Longer than any call may take.</summary>
    private static readonly TimeSpan LongestUse = TimeSpan.FromHours(1);

    private string Work => Path.Combine(_folder, "tmp");

    internal string JudgeFile => Path.Combine(_folder, "judge.json");

    /// <summary>Whether a second opinion was turned on, even when nobody can read how.</summary>
    public bool HasJudge => Path.Exists(JudgeFile);

    /// <summary>null when there are none, or none we can use. Settings that others can write are none: they say which program we start.</summary>
    public JudgeSettings? LoadJudgeSettings()
    {
        try
        {
            return
                HasJudge
                && OnlyOurs.Walk(JudgeFile) is OnlyOurs.Way.Ours
                && JsonSerializer.Deserialize(RegularFile.ReadBytes(JudgeFile), CheckupJson.Default.JudgeSettings)
                    is { } settings
                && settings.Problem() is null
                ? settings
                : null;
        }
        catch (Exception e) when (IsNotReadable(e))
        {
            return null;
        }
    }

    public void SaveJudgeSettings(JudgeSettings settings)
    {
        OwnFiles.MakeDataFolder(_folder);
        BeginSettings();
        Write(JudgeFile, Bytes(settings, CheckupJson.Default.JudgeSettings));
    }

    /// <summary>False when there were none.</summary>
    public bool RemoveJudgeSettings()
    {
        var there = HasJudge;
        File.Delete(JudgeFile);
        return there;
    }

    /// <summary>The last visit that has findings. Throws when we may not look into a later one: else we would take an older one for the last.</summary>
    internal string? LastVisit()
    {
        if (!Has(Visits))
        {
            return null;
        }

        foreach (var visit in Directory.GetDirectories(Visits).OrderDescending(StringComparer.Ordinal))
        {
            if (!FileStat.CanEnter(visit))
            {
                throw new UnauthorizedAccessException();
            }

            if (File.Exists(Path.Combine(visit, "findings.json")))
            {
                return Path.GetFileName(visit);
            }
        }

        return null;
    }

    /// <summary>As they are on the disk. A second opinion sees nothing else about the findings.</summary>
    public ReadOnlyMemory<byte> ReadFindings(string visitId) => ReadOf(visitId, "findings.json");

    internal IReadOnlyList<Observation> ReadObservations(string visitId) =>
        JsonSerializer.Deserialize(ReadOf(visitId, "observations.json"), CheckupJson.Default.IReadOnlyListObservation)
        ?? throw new JsonException();

    /// <summary>The same for a visit that may be gone, or that nobody can read any more: then nothing.</summary>
    internal IReadOnlyList<Observation> SeenOn(string visitId)
    {
        try
        {
            return ReadObservations(visitId);
        }
        catch (Exception e) when (IsNotReadable(e) || e is NotSupportedException)
        {
            return [];
        }
    }

    internal ReachMap ReadReach(string visitId) =>
        JsonSerializer.Deserialize(ReadOf(visitId, "reach.json"), CheckupJson.Default.ReachMap)?.Mended()
        ?? throw new JsonException();

    private byte[] ReadOf(string visitId, string file) =>
        RegularFile.ReadBytes(Path.Combine(Visits, visitId, file), MaxFile);

    /// <summary>
    /// Everything about a second opinion, in the folder of its visit, and the note last. If anything before it cannot be
    /// written, the plain note stays. What the visit itself wrote is not touched.
    /// </summary>
    public void SaveJudgement(
        string visitId,
        Round round,
        IReadOnlyList<Chunk> questions,
        ReadOnlyMemory<byte> trail,
        string note
    )
    {
        var visit = Path.Combine(Visits, visitId);
        var folder = Path.Combine(visit, "judge");
        OwnFiles.KeepFolder(folder);
        foreach (
            var question in questions.Where(q => round.Judgement.Chunks.Any(c => c.Index == q.Index && c.Tries > 0))
        )
        {
            Write(Path.Combine(folder, $"prompt-{question.Index}.txt"), Encoding.UTF8.GetBytes(question.Text));
        }

        foreach (var answer in round.Answers)
        {
            Write(
                Path.Combine(folder, $"answer-{answer.Chunk}-{answer.Try}.txt"),
                Encoding.UTF8.GetBytes(Scrubber.Scrub(answer.Text).Text)
            );
        }

        Write(Path.Combine(folder, "trail.jsonl"), trail.Span);
        Write(Path.Combine(visit, "judgement.json"), Bytes(round.Judgement, CheckupJson.Default.Judgement));
        Write(Path.Combine(visit, "note.md"), Encoding.UTF8.GetBytes(note));
    }

    /// <summary>What the last "judge try" started. It belongs to no visit.</summary>
    public void SaveTryTrail(ReadOnlyMemory<byte> trail) => Write(Path.Combine(_folder, "judge-try.jsonl"), trail.Span);

    /// <summary>The newest second opinion that can be read, or null.</summary>
    public Judgement? LastJudgement()
    {
        if (!Has(Visits))
        {
            return null;
        }

        foreach (
            var file in Directory
                .EnumerateDirectories(Visits)
                .OrderDescending(StringComparer.Ordinal)
                .Select(v => Path.Combine(v, "judgement.json"))
                .Where(File.Exists)
        )
        {
            try
            {
                if (
                    JsonSerializer.Deserialize(RegularFile.ReadBytes(file, MaxFile), CheckupJson.Default.Judgement)
                        is { Total: not null, Chunks: { } chunks } it
                    && !chunks.Contains(null!)
                )
                {
                    return it;
                }
            }
            catch (Exception e) when (IsNotReadable(e))
            {
                // Then the one before.
            }
        }
        return null;
    }

    /// <summary>A new empty folder for one call. What an earlier call had to leave behind goes first, but not the folder of another run that is going on.</summary>
    string IWorkFolders.Make(params string[] inside)
    {
        OwnFiles.MakeDataFolder(_folder);
        BeginSettings();
        OwnFiles.KeepFolder(Work);
        foreach (var left in Directory.EnumerateDirectories(Work, WorkFolder + "*"))
        {
            if (Directory.GetLastWriteTimeUtc(left) < DateTime.UtcNow - LongestUse)
            {
                RemoveWork(left);
            }
        }
        // A full path: the program starts in there, and what is told to it must lead there too.
        var folder = Path.Combine(Path.GetFullPath(Work), WorkFolder + Crypto.RandomCode.Next());
        OwnFiles.MakeFolder(folder);
        foreach (var name in inside)
        {
            OwnFiles.MakeFolder(Path.Combine(folder, name));
        }

        return folder;
    }

    long IWorkFolders.Room => RoomIn(_folder);

    /// <summary>0 when nobody can say.</summary>
    private static long RoomIn(string folder)
    {
        try
        {
            return new DriveInfo(folder).AvailableFreeSpace;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return 0;
        }
    }

    void IWorkFolders.Remove(string folder) => RemoveWork(folder);

    private static void RemoveWork(string folder)
    {
        if (Removed(folder))
        {
            return;
        }

        OpenToUs(folder);
        Removed(folder); // if not, it is tried again before the next call
    }

    private static bool Removed(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true); // a link in it is removed, not followed
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) // the last one for folders nested too deep
        {
            return false;
        }
    }

    /// <summary>A program can close a folder that it made, and then we cannot empty it. Goes through no link.</summary>
    private static void OpenToUs(string folder)
    {
        var left = new Stack<DirectoryInfo>([new DirectoryInfo(folder)]);
        while (left.TryPop(out var next))
        {
            try
            {
                if (next.LinkTarget is not null)
                {
                    continue;
                }

                next.UnixFileMode = OwnFiles.Folder;
                foreach (var inside in next.EnumerateDirectories())
                {
                    left.Push(inside);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Then this one stays closed, and we go on with the others.
            }
        }
    }
}
