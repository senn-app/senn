using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Checkup.Answers;
using Checkup.Json;
using Checkup.Judge;
using Checkup.Plugins;
using Checkup.Probes;
using Checkup.Reach;

namespace Checkup.Records;

public sealed record Visit(
    string Id,
    string Host,
    DateTimeOffset At,
    bool First,
    IReadOnlyList<Observation> Observations,
    IReadOnlyList<FindingRecord> Records,
    IReadOnlyList<NotChecked> NotChecked,
    ReachMap Reach,
    string Note,
    ReadOnlyMemory<byte> Trail
)
{
    /// <summary>The data folder, when it is not the usual one. Then a command that the note prints has to name it.</summary>
    internal string? Data { get; init; }

    /// <summary>
    /// How many files that others can read have no finding, because there are too many in one place. One that an earlier visit
    /// named has its finding still, so it does not count here.
    /// </summary>
    internal int OnlyCounted
    {
        get => _onlyCounted ?? Count();
        init => _onlyCounted = value;
    }

    /// <summary>null: this visit has the files itself. One that was read again has only their number.</summary>
    private readonly int? _onlyCounted;

    private int Count() =>
        Observations
            .Select(o => o.Data)
            .OfType<Basics>()
            .SelectMany(b => b.OnlyCounted)
            .Except(Records.Where(r => r.FindingInfo.Analytic.Uid == SecretWalk.Rule).Select(r => r.Resources[0].Name))
            .Count();

    /// <summary>Root made this visit.</summary>
    public bool AsRoot { get; init; }

    /// <summary>Records of earlier visits that could not be read, so nobody knows what they said.</summary>
    public int DamagedRecords { get; init; }

    /// <summary>Records that another version of this program wrote. They are not damaged, and we leave them as they are.</summary>
    public int OtherVersions { get; init; }

    /// <summary>Answers of the owner that could not be read, so we ask again.</summary>
    public int DamagedReplies { get; init; }

    /// <summary>Things of the map that have the same name in our files as another one, because a secret was taken out of it. Only a visit that was read again has any.</summary>
    internal int FellTogether { get; init; }

    /// <summary>What "new" and "gone" are measured from. null: there was nothing before.</summary>
    public ComparedBaseline? ComparedWith { get; init; }

    /// <summary>Why there is nothing to compare with, as the key of its sentence. null: there is, or this is the first visit.</summary>
    internal string? ComparedWithNothing { get; init; }

    /// <summary>What changed without a question since the last weekly note goes by this. null: it goes by the visit before.</summary>
    internal WeeklyBaseline? SinceWeekly { get; init; }

    /// <summary>We could not read what our own last visit saw.</summary>
    public bool LastVisitUnread { get; init; }

    /// <summary>Answers to findings that are gone, and that could not be moved away. They do not count.</summary>
    public int LeftReplies { get; init; }

    /// <summary>Why we may not use the settings of the plugins, as the key of its sentence. null: all is well.</summary>
    public string? UnusablePlugins { get; init; }

    /// <summary>Plugins that did not run, because we may not use the file or folder beside its name.</summary>
    public IReadOnlyDictionary<string, OpenPath> OpenPlugins { get; init; } = new Dictionary<string, OpenPath>();

    /// <summary>The second opinion, when the owner turned one on. It is saved beside the visit and changes nothing else in it.</summary>
    public Judgement? Judgement { get; init; }

    /// <summary>The visits before this one, the last one first. Not all of them: only as many as it makes sense to look back.</summary>
    internal IReadOnlyList<EarlierVisit> Earlier { get; init; } = [];

    /// <summary>By the id of a finding about a port: the answers for that port at another address, which this one took the place of.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<Reply>> Moved { get; init; } =
        new Dictionary<string, IReadOnlyList<Reply>>();

    /// <summary>The answer that was put away because this finding is gone. null: it had none.</summary>
    internal Func<FindingRecord, Reply?> AnswerOfGone { get; init; } = _ => null;

    /// <summary>Programs with the name of a tunnel that hold more ports than when we last saw them, and how many then and now.</summary>
    public IReadOnlyList<(string Program, int Then, int Now)> MorePorts { get; init; } = [];

    /// <summary>What a plugin had to say when the visit was over. It stands at the end of the note, and in no record.</summary>
    public IReadOnlyList<string> LastLines { get; init; } = [];

    /// <summary>The same, for what cannot wait until the end. It stands right under the opening.</summary>
    public IReadOnlyList<string> TopLines { get; init; } = [];
}

/// <summary>The visit of the last weekly note, and those before it. A visit in between takes no news away.</summary>
/// <param name="Visits">The last one first. Empty: that visit is not there any more.</param>
/// <param name="MorePorts">As at a visit, counted from there. null: nobody can read what it found.</param>
internal sealed record WeeklyBaseline(
    IReadOnlyList<EarlierVisit> Visits,
    IReadOnlyList<(string Program, int Then, int Now)>? MorePorts
);

/// <summary>Where the last weekly note stood. The next one counts from here, however many visits there were in between.</summary>
public sealed record WeeklyMark(DateTimeOffset At, string Visit)
{
    /// <summary>The tunnel programs that this note or one before it explained. One that was away is explained again. null in a mark from before there was this list.</summary>
    public IReadOnlyList<string>? Tunnels { get; init; }
}

public interface IRecordStore
{
    IReadOnlyDictionary<string, FindingRecord> Load(); // latest state by uid
    bool SaveVisit(Visit visit); // writes visits/<id>/ and updates records/. False when there is a visit with this id
}

/// <summary>Plain files that only their owner can read. With --out, the only place this program writes to. OwnFiles makes them.</summary>
public sealed partial class RecordStore : IRecordStore
{
    private const long MaxFile = 64 << 20;

    /// <summary>Everything we ever put into the data folder. With another name in it the folder looks like somebody else's, and we do not close it.</summary>
    internal static readonly IReadOnlyList<string> KnownNames =
    [
        VisitsName,
        "records",
        "answers",
        "weekly",
        "tmp",
        "judge.json",
        "judge-try.jsonl",
        PluginsName,
        DoubtName,
        PluginTry,
        Plugins.Hello.Hello.FileName,
    ];

    internal const string VisitsName = "visits";

    private readonly string _folder;
    private readonly Action<string>? _beforeMove;
    private bool _doubtNotWritten;

    public RecordStore(string folder)
        : this(folder, null) { }

    internal RecordStore(string folder, Action<string>? beforeMove) =>
        (_folder, _beforeMove) = (Path.GetFullPath(folder), beforeMove);

    internal string Folder => _folder;

    private string Records => Path.Combine(_folder, "records");

    private string Visits => Path.Combine(_folder, VisitsName);

    private string Answers => Path.Combine(_folder, "answers");

    private string Weekly => Path.Combine(_folder, "weekly");

    private string LastWeekly => Path.Combine(Weekly, "last.json");

    private string PastAnswers => Path.Combine(Answers, "past");

    /// <summary>The folders that we write to, whether they are there or not.</summary>
    internal static IEnumerable<string> FoldersIn(string data) =>
        new[] { VisitsName, "records", "answers", "answers/past", "weekly", "tmp" }.Select(f => Path.Combine(data, f));

    /// <summary>The files beside them.</summary>
    internal static IEnumerable<string> FilesIn(string data) =>
        KnownNames.Select(n => Path.Combine(data, n)).Except(FoldersIn(data));

    /// <summary>
    /// Whether there is such a folder of ours. "No" must mean that there is nothing. When we may not look, or when
    /// something else has its name, this throws: else we would say that there is no answer while we only do not see it.
    /// </summary>
    private bool Has(string folder)
    {
        if (FileStat.IsFolder(folder) is { } isFolder)
        {
            return isFolder ? true : throw new IOException("not a folder");
        }

        MustSee();
        return false;
    }

    /// <summary>Throws when there is a data folder and we may not look inside.</summary>
    internal void MustSee()
    {
        if (!CanLookInside())
        {
            throw new UnauthorizedAccessException();
        }
    }

    /// <summary>Throws when we cannot list what is in a folder, or cannot write there. What is not there is no problem.</summary>
    private void MustBeOfUse(string folder)
    {
        if (Has(folder))
        {
            using var entries = Directory.EnumerateFileSystemEntries(folder).GetEnumerator();
            entries.MoveNext();
            OwnFiles.TryIn(folder, room: 0);
        }
    }

    /// <summary>Throws when there is a record or an answer whose name begins like this and we cannot read it. Else we would say that there is none.</summary>
    internal void MustRead(string id)
    {
        foreach (var folder in new[] { Records, Answers }.Where(Has))
        {
            if (
                Directory
                    .EnumerateFileSystemEntries(folder, "*.json")
                    .Any(f => Path.GetFileName(f).StartsWith(id, StringComparison.Ordinal) && Shut.CannotRead(f))
            )
            {
                throw new UnauthorizedAccessException();
            }
        }
    }

    internal bool HasVisits => Has(Visits) && Directory.EnumerateDirectories(Visits).Any();

    /// <summary>How many files in records/ the last Load could not use.</summary>
    internal int Damaged { get; private set; }

    /// <summary>The names of the files in records/ that another version wrote, by the last Load.</summary>
    internal IReadOnlyList<string> OtherVersions { get; private set; } = [];

    /// <summary>There was a visit before, and the last LastAnswers could not read what it saw.</summary>
    internal bool IsLastVisitUnread { get; private set; }

    internal enum LastTime
    {
        Seen,
        NotSeen,
        NotPresent,
    }

    /// <param name="Away">The parts that were not here, by their name.</param>
    internal sealed record LastAnswer(LastTime Sight, IReadOnlyList<string> Away);

    /// <summary>
    /// What each probe itself answered on the last visit. A probe that is missing in it did not say. When we cannot read
    /// our own record of that visit, all are missing. null when there was no visit.
    /// </summary>
    internal IReadOnlyDictionary<string, LastAnswer>? LastAnswers()
    {
        IsLastVisitUnread = false;
        try
        {
            if (
                !Directory.Exists(Visits)
                || Directory.EnumerateDirectories(Visits).Max(StringComparer.Ordinal) is not { } last
            )
            {
                return null;
            }

            using var observations = JsonDocument.Parse(
                RegularFile.ReadBytes(Path.Combine(last, "observations.json"), MaxFile)
            );
            return observations
                .RootElement.EnumerateArray()
                .ToDictionary(
                    o => o.GetProperty("probe").GetString()!,
                    o => new LastAnswer(
                        (
                                o.TryGetProperty("own_sight", out var own) && own.ValueKind == JsonValueKind.String
                                    ? own
                                    : o.GetProperty("sight")
                            ).GetString() == "not_present"
                                ? LastTime.NotPresent
                            : o.GetProperty("data").ValueKind == JsonValueKind.Object ? LastTime.Seen
                            : LastTime.NotSeen,
                        o.TryGetProperty("away", out var away) && away.ValueKind == JsonValueKind.Array
                            ? [.. away.EnumerateArray().Select(g => g.GetProperty("what").GetString()!)]
                            : []
                    )
                );
        }
        catch (Exception e) when (IsNotReadable(e) || e is KeyNotFoundException or ArgumentException)
        {
            IsLastVisitUnread = true;
            return new Dictionary<string, LastAnswer>();
        }
    }

    /// <summary>Makes the folders, closes them to others, and tries each one that a visit needs. Throws when that does not work.</summary>
    internal void Prepare(IReadOnlyList<Plugin>? plugins = null)
    {
        plugins ??= PluginList.All;
        // Where we could not keep an off, somebody may have given one, and nobody can tell after we repaired the folder.
        // The same goes for settings that were there once: every first visit writes them.
        var inDoubt = Directory.Exists(_folder) && (!CanKeep() || HasLostSettings);
        // The folder itself may be one that somebody uses for more. Then only what is in it and ours is closed.
        var ours = !Directory.Exists(_folder) || IsOnlyOurs(_folder);
        OwnFiles.MakeDataFolder(_folder);
        var mode = File.GetUnixFileMode(_folder);
        if (ours && mode != OwnFiles.Folder)
        {
            File.SetUnixFileMode(_folder, OwnFiles.Folder);
        }

        ILookup<bool, string> folders;
        try
        {
            // These have a folder only when there is something to keep. If there is one, it is closed like the others.
            // Where something else has the name of the past answers, the visit goes on, and the note says that one could not be put away.
            string[] answers = [.. new[] { Answers }.Where(Has), .. new[] { PastAnswers }.Where(Directory.Exists)];
            folders = new[] { Visits, Records }.Concat(answers).ToLookup(Has);
            // What is there first. When we cannot use it, we leave nothing new beside it.
            foreach (var folder in folders[true])
            {
                OwnFiles.KeepFolder(folder);
                MustBeOfUse(folder);
            }
        }
        catch (Exception e) when (inDoubt && ours && e is (IOException or UnauthorizedAccessException))
        {
            File.SetUnixFileMode(_folder, mode); // the doubt is written down nowhere yet, and the next visit has to see it too
            throw;
        }

        try
        {
            if (inDoubt)
            {
                WriteDoubt(plugins);
            }
            else
            {
                WriteFirstSettings();
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The disk may be full, and that is just what the note has to tell. So we go on, and remember it for this visit.
            _doubtNotWritten = true;
            if (!MarkDoubt() && ours && mode != OwnFiles.Folder)
            {
                File.SetUnixFileMode(_folder, mode); // as it was, so that the next visit can still tell
            }
        }

        // Where the weekly note cannot be saved, there is still a visit worth having. The weekly command says it at its end.
        if (Directory.Exists(Weekly))
        {
            OwnFiles.KeepFolder(Weekly);
        }

        OwnFiles.TryIn(_folder, room: 0); // on a full disk the visit goes on, and its note tells of the disk
        foreach (var folder in folders[false])
        {
            OwnFiles.KeepFolder(folder);
        }
    }

    /// <summary>Nothing else is in it, so nobody uses it for more, and we close it to others.</summary>
    internal static bool IsOnlyOurs(string data) =>
        Directory.EnumerateFileSystemEntries(data).All(e => KnownNames.Contains(Path.GetFileName(e)));

    public IReadOnlyDictionary<string, FindingRecord> Load()
    {
        Damaged = 0;
        var others = new List<string>();
        OtherVersions = others;
        var found = new Dictionary<string, FindingRecord>();
        if (!Has(Records))
        {
            return found;
        }

        foreach (var file in Directory.EnumerateFiles(Records, "*.json"))
        {
            try
            {
                var bytes = RegularFile.ReadBytes(file, MaxFile);
                if (IsFromAnotherVersion(bytes))
                {
                    others.Add(Path.GetFileNameWithoutExtension(file));
                    continue;
                }
                if (
                    JsonSerializer.Deserialize(bytes, CheckupJson.Default.FindingRecord) is { } record
                    && record.IsWhole()
                    && record.FindingInfo.Uid == Path.GetFileNameWithoutExtension(file)
                )
                {
                    found[record.FindingInfo.Uid] = record;
                    continue;
                }
            }
            catch (Exception e) when (IsNotReadable(e))
            {
                // Counted below.
            }
            // Not ours, or damaged. The note says so. The finding, if it is still there, is written again as new.
            Damaged++;
        }
        return found;
    }

    /// <summary>
    /// What reading one of our own files may throw. InvalidOperationException is a text that is none, such as half of a
    /// surrogate pair: that is valid JSON, and only asking for the text says so.
    /// </summary>
    private static bool IsNotReadable(Exception e) =>
        e is JsonException or InvalidOperationException or IOException or UnauthorizedAccessException;

    /// <summary>Whether a record names a format we do not know. Asked before anything else, because the rest of it may look like ours.</summary>
    private static bool IsFromAnotherVersion(byte[] bytes)
    {
        using var record = JsonDocument.Parse(bytes);
        if (
            record.RootElement.ValueKind != JsonValueKind.Object
            || !record.RootElement.TryGetProperty("unmapped", out var unmapped)
            || unmapped.ValueKind != JsonValueKind.Object
        )
        {
            return false;
        }

        var formats = unmapped
            .EnumerateObject()
            .Where(p => p.Value.ValueKind == JsonValueKind.Object)
            .Select(p =>
                (
                    p.Name,
                    Format: p.Value.TryGetProperty("format", out var f) && f.ValueKind == JsonValueKind.String
                        ? f.GetString()
                        : null
                )
            )
            .Where(p => p.Format is not null)
            .ToList();
        return formats.Count > 0 && !formats.Contains((Brand.Key, Brand.RecordFormat));
    }

    private static bool BelongsToAnotherVersion(string file)
    {
        try
        {
            return File.Exists(file) && IsFromAnotherVersion(RegularFile.ReadBytes(file, MaxFile));
        }
        catch (Exception e) when (IsNotReadable(e))
        {
            return false; // damaged: then it is written again
        }
    }

    /// <summary>How many files in answers/ the last LoadReplies could not use.</summary>
    public int DamagedReplies => BrokenReplies.Count;

    /// <summary>The same files, by the id of the finding, with the time when each was changed last.</summary>
    internal IReadOnlyDictionary<string, DateTimeOffset> BrokenReplies { get; private set; } =
        new Dictionary<string, DateTimeOffset>();

    /// <summary>The owner's answers by the id of the finding. In code they are replies; LastAnswers is what the probes said.</summary>
    public IReadOnlyDictionary<string, Reply> LoadReplies()
    {
        var broken = new Dictionary<string, DateTimeOffset>();
        BrokenReplies = broken;
        var replies = new Dictionary<string, Reply>();
        if (!Has(Answers))
        {
            return replies;
        }

        foreach (
            var file in Directory
                .EnumerateFiles(Answers, "*.json")
                .Where(f => RecordId.IsOne(Path.GetFileNameWithoutExtension(f)))
        )
        {
            try
            {
                if (
                    JsonSerializer.Deserialize(RegularFile.ReadBytes(file), CheckupJson.Default.Reply) is { } reply
                    && reply.IsWhole()
                    && reply.Uid == Path.GetFileNameWithoutExtension(file)
                )
                {
                    replies[reply.Uid] = reply;
                    continue;
                }
            }
            catch (Exception e) when (IsNotReadable(e))
            {
                // Counted below.
            }
            broken[Path.GetFileNameWithoutExtension(file)] = File.GetLastWriteTimeUtc(file);
        }
        return replies;
    }

    /// <summary>
    /// An answer that was there already goes to answers/past/ first. It is moved and not copied, because nobody may be
    /// able to read it. When the new one cannot be written, it comes back.
    /// </summary>
    public void SaveReply(Reply reply)
    {
        OwnFiles.KeepFolder(Answers);
        var file = ReplyFile(reply.Uid);
        var past = File.Exists(file) ? PastFile(reply.Uid, reply.At) : null;
        if (past is not null)
        {
            File.Move(file, past);
        }

        try
        {
            Write(file, Bytes(reply, CheckupJson.Default.Reply));
        }
        catch when (past is not null)
        {
            File.Move(past, file);
            throw;
        }
    }

    /// <summary>Moves an answer to answers/past/. False when there was none.</summary>
    public bool ClearReply(string uid, DateTimeOffset at)
    {
        var file = ReplyFile(uid);
        if (!File.Exists(file))
        {
            return false;
        }

        OwnFiles.KeepFolder(Answers);
        File.Move(file, PastFile(uid, at));
        return true;
    }

    /// <summary>The answers to findings that are gone. If one comes back, the owner is asked again. Returns how many had to stay.</summary>
    public int RetireReplies(IEnumerable<string> uids, DateTimeOffset at)
    {
        var left = 0;
        foreach (var uid in uids)
        {
            try
            {
                ClearReply(uid, at);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                left++;
            }
        }
        return left;
    }

    /// <summary>The answers that were put away on the visit of this time, in ms. One that cannot be read is left out: it counts for nothing any more.</summary>
    public IEnumerable<Reply> PutAwayAt(long ms)
    {
        if (FindingRecord.TimeOf(ms) is not { } at)
        {
            yield break;
        }

        string[] files;
        try
        {
            files = Has(PastAnswers) ? Directory.GetFiles(PastAnswers, $"*.{Time(at)}*.json") : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            yield break; // shut while we looked at the server. The visit says so when it cannot be saved, and has a note to show
        }

        foreach (var file in files.Order(StringComparer.Ordinal))
        {
            Reply? reply = null;
            try
            {
                reply = JsonSerializer.Deserialize(RegularFile.ReadBytes(file), CheckupJson.Default.Reply);
            }
            catch (Exception e) when (IsNotReadable(e))
            {
                // Left out.
            }

            if (reply?.IsWhole() == true)
            {
                yield return reply;
            }
        }
    }

    /// <summary>
    /// Every answer that was put away, with the time of that in ms, and the files that nobody could read. The name of such
    /// a file still says whose answer it was, and mostly when it was put away. Throws when we may not look into the folder:
    /// else we would say that there is none.
    /// </summary>
    internal (IReadOnlyList<(long At, Reply Reply)> Replies, IReadOnlyList<(long? At, string Uid)> Broken) PutAway()
    {
        var (replies, broken) = (new List<(long, Reply)>(), new List<(long?, string)>());
        if (!Has(PastAnswers))
        {
            return (replies, broken);
        }

        foreach (var file in Directory.GetFiles(PastAnswers, "*.json").Order(StringComparer.Ordinal))
        {
            var name = Path.GetFileName(file).Split('.', 2);
            if (!RecordId.IsOne(name[0]))
            {
                continue;
            }

            var at =
                name[1].Length >= TimeFormatLength
                    ? TimeIn(name[1][..TimeFormatLength])?.ToUnixTimeMilliseconds()
                    : null;
            try
            {
                if (
                    at is { } then
                    && JsonSerializer.Deserialize(RegularFile.ReadBytes(file), CheckupJson.Default.Reply) is { } reply
                    && reply.IsWhole()
                )
                {
                    replies.Add((then, reply));
                    continue;
                }
            }
            catch (Exception e) when (IsNotReadable(e))
            {
                // Counted below.
            }
            broken.Add((at, name[0]));
        }
        return (replies, broken);
    }

    /// <summary>With one visit a day this is a month. What nobody could look at for so long, we no longer compare.</summary>
    private const int MostEarlier = 30;

    /// <summary>The visits there are now, the last one first. Which ones is settled here, and each is read when somebody asks for it.</summary>
    /// <param name="before">Only those before the visit with this id.</param>
    internal IReadOnlyList<EarlierVisit> Earlier(string? before = null) =>
        EarlierVisits(id => before is null || string.CompareOrdinal(id, before) < 0);

    /// <summary>The visit with this id, and those before it. Empty when it is not there.</summary>
    private IReadOnlyList<EarlierVisit> UpTo(string id) =>
        Directory.Exists(Path.Combine(Visits, id)) ? EarlierVisits(v => string.CompareOrdinal(v, id) <= 0) : [];

    private IReadOnlyList<EarlierVisit> EarlierVisits(Func<string, bool> isOne) =>
        Has(Visits)
            ?
            [
                .. Directory
                    .EnumerateDirectories(Visits)
                    .Where(v => isOne(Path.GetFileName(v)))
                    .OrderDescending(StringComparer.Ordinal)
                    .Take(MostEarlier)
                    .Select(folder => new EarlierVisit(
                        () => FileOf(folder, "reach.json", CheckupJson.Default.ReachMap)?.Mended(),
                        map => new Hidden(
                            FileOf(folder, "observations.json", CheckupJson.Default.IReadOnlyListObservation),
                            map
                        )
                    )),
            ]
            : [];

    /// <summary>null when nobody can read it.</summary>
    private static T? FileOf<T>(string folder, string name, JsonTypeInfo<T> type)
        where T : class
    {
        try
        {
            return JsonSerializer.Deserialize(RegularFile.ReadBytes(Path.Combine(folder, name), MaxFile), type);
        }
        // NotSupportedException: what a probe says has a name that this version does not know.
        catch (Exception e) when (IsNotReadable(e) || e is NotSupportedException)
        {
            return null;
        }
    }

    private const string TimeFormat = "yyyyMMdd'T'HHmmss.fff'Z'";
    private const int TimeFormatLength = 20;

    private static string Time(DateTimeOffset at) => at.UtcDateTime.ToString(TimeFormat, CultureInfo.InvariantCulture);

    /// <summary>The other way round. null: the text is no such time.</summary>
    private static DateTimeOffset? TimeIn(string text) =>
        DateTimeOffset.TryParseExact(
            text,
            TimeFormat,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal,
            out var at
        )
            ? at
            : null;

    private string ReplyFile(string uid) =>
        RecordId.IsOne(uid)
            ? Path.Combine(Answers, uid + ".json")
            : throw new ArgumentException("not an id", nameof(uid));

    private string PastFile(string uid, DateTimeOffset at)
    {
        OwnFiles.KeepFolder(PastAnswers);
        return Free(PastAnswers, $"{uid}.{Time(at)}", ".json");
    }

    /// <summary>A name that nothing has yet: the second one gets "-2", or "_2".</summary>
    private static string Free(string folder, string name, string ending, char before = '-')
    {
        var path = Path.Combine(folder, name + ending);
        for (var i = 2; Path.Exists(path); i++)
        {
            path = Path.Combine(folder, $"{name}{before}{i.ToString(CultureInfo.InvariantCulture)}{ending}");
        }

        return path;
    }

    /// <summary>Whether there was a weekly note before, even when nobody can tell where it stood.</summary>
    public bool HasWeekly =>
        Path.Exists(LastWeekly) || Directory.Exists(Weekly) && Directory.EnumerateFiles(Weekly, "*.md").Any();

    /// <summary>What a visit found, or null when nobody can read it any more. The id comes from a file, so it must be one of ours.</summary>
    public IReadOnlyList<FindingRecord>? LoadFindings(string visit)
    {
        if (visit is "" or "." or ".." || !visit.All(c => char.IsAsciiLetterOrDigit(c) || c == '.'))
        {
            return null;
        }

        try
        {
            return
                JsonSerializer.Deserialize(
                    RegularFile.ReadBytes(Path.Combine(Visits, visit, "findings.json"), MaxFile),
                    CheckupJson.Default.IReadOnlyListFindingRecord
                )
                    is { } found
                && found.All(r => r?.IsWhole() == true)
                ? found
                : null;
        }
        catch (Exception e) when (IsNotReadable(e))
        {
            return null;
        }
    }

    /// <summary>null when there was no weekly note yet, or when nobody can read where it stood.</summary>
    public WeeklyMark? LoadWeeklyMark()
    {
        try
        {
            return
                JsonSerializer.Deserialize(RegularFile.ReadBytes(LastWeekly), CheckupJson.Default.WeeklyMark)
                    is { Visit: not null } mark
                && mark.At != default
                ? mark
                : null;
        }
        catch (Exception e) when (IsNotReadable(e))
        {
            return null;
        }
    }

    /// <summary>
    /// Keeps the note under its time, and only then moves the mark. Returns where the note is. Sorted by name, the notes
    /// are in the order of time, after those from before the names had a time. For that "_" and not "-", which sorts
    /// before the dot.
    /// </summary>
    public string SaveWeekly(string note, WeeklyMark mark)
    {
        OwnFiles.KeepFolder(Weekly);
        var path = Free(
            Weekly,
            mark.At.UtcDateTime.ToString("yyyy-MM-dd'T'HHmmss'Z'", CultureInfo.InvariantCulture),
            ".md",
            '_'
        );
        Write(path, Encoding.UTF8.GetBytes(note));
        Write(LastWeekly, Bytes(mark, CheckupJson.Default.WeeklyMark));
        return path;
    }

    /// <summary>The note that SaveWeekly just saved, when there is more to say in it. The mark stays where it is.</summary>
    internal void SaveWeeklyAgain(string path, string note) => Write(path, Encoding.UTF8.GetBytes(note));

    /// <summary>Where the full note of a visit is, for a person who wants to open it.</summary>
    internal string NotePath(string visit) => Path.GetFullPath(Path.Combine(Visits, visit, "note.md"));

    /// <summary>The note of a visit that is saved already, when there is more to say in it.</summary>
    internal void SaveNote(Visit visit)
    {
        SaveMeta(visit);
        Write(Path.Combine(Visits, visit.Id, "note.md"), Encoding.UTF8.GetBytes(visit.Note));
    }

    public bool SaveVisit(Visit visit)
    {
        Prepare();
        var visitFolder = Path.Combine(Visits, visit.Id);
        if (!OwnFiles.TryMakeFolder(visitFolder))
        {
            return false;
        }

        Write(
            Path.Combine(visitFolder, "observations.json"),
            Bytes(visit.Observations, CheckupJson.Default.IReadOnlyListObservation)
        );
        SaveMeta(visit);
        Write(Path.Combine(visitFolder, "reach.json"), Bytes(visit.Reach, CheckupJson.Default.ReachMap));
        Write(Path.Combine(visitFolder, "note.md"), Encoding.UTF8.GetBytes(visit.Note));
        Write(Path.Combine(visitFolder, "trail.jsonl"), visit.Trail.Span);
        // The last file of the folder: with the findings there is a last visit, and it has to be whole.
        Write(
            Path.Combine(visitFolder, "findings.json"),
            Bytes(visit.Records, CheckupJson.Default.IReadOnlyListFindingRecord)
        );
        foreach (var record in visit.Records)
        {
            var file = Path.Combine(Records, record.FindingInfo.Uid + ".json");
            if (!BelongsToAnotherVersion(file))
            {
                Write(file, Bytes(record, CheckupJson.Default.FindingRecord));
            }
        }

        return true;
    }

    private static byte[] Bytes<T>(T value, JsonTypeInfo<T> type) => JsonSerializer.SerializeToUtf8Bytes(value, type);

    private void Write(string path, ReadOnlySpan<byte> content) => OwnFiles.Write(path, content, _beforeMove);
}
