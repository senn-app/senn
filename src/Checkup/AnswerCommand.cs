using System.Globalization;
using Checkup.Answers;
using Checkup.Notes;
using Checkup.Records;
using Checkup.Redact;
using Checkup.Rules;

namespace Checkup;

/// <summary>What was typed after "answer" or "answers". Value is null for "clear".</summary>
internal sealed record AnswerOptions(string Data, string Id, ReplyValue? Value, string? Why)
{
    /// <summary>null when the command line is wrong.</summary>
    public static AnswerOptions? Parse(string[] args)
    {
        if (args is not ["answer", var id, "intended" or "wrong" or "clear", ..])
        {
            return args is ["answers", ..]
                ? Flags(new AnswerOptions(CheckupOptions.DefaultData(), "", null, null), args.AsSpan(1), why: false)
                : null;
        }

        ReplyValue? value = args[2] switch
        {
            "intended" => ReplyValue.Intended,
            "wrong" => ReplyValue.Wrong,
            _ => null,
        };
        return Flags(
            new AnswerOptions(CheckupOptions.DefaultData(), id.ToLowerInvariant(), value, null),
            args.AsSpan(3),
            why: value is not null
        );
    }

    private static AnswerOptions? Flags(AnswerOptions options, ReadOnlySpan<string> args, bool why)
    {
        for (var i = 0; i < args.Length; i += 2)
        {
            if (i + 1 >= args.Length || args[i + 1] == "")
            {
                return null;
            }

            switch (args[i])
            {
                case "--data":
                    options = options with { Data = DataFolder.Typed(args[i + 1]) };
                    break;
                case "--why" when why:
                    options = options with { Why = args[i + 1] };
                    break;
                default:
                    return null;
            }
        }
        return options;
    }
}

/// <summary>The owner answers a finding, takes an answer back, or looks at the answers. Nobody else writes them.</summary>
internal static class AnswerCommand
{
    internal const int ShortestId = 6;

    public static async Task<int> AnswerAsync(
        AnswerOptions options,
        TextWriter output,
        TextWriter errors,
        TimeProvider clock
    )
    {
        var store = new RecordStore(options.Data);
        try
        {
            var records = store.Load();
            // An answer can be taken back even when nobody can read its record any more.
            var known = options.Value is null ? store.LoadReplies().Keys.Union(records.Keys) : records.Keys;
            var ids =
                options.Id.Length < ShortestId
                    ? []
                    : known
                        .Where(k => k.StartsWith(options.Id, StringComparison.Ordinal))
                        .Order(StringComparer.Ordinal)
                        .ToList();
            if (
                ids.Count == 0
                && options.Id.Length >= ShortestId
                && store.OtherVersions.Any(k => k.StartsWith(options.Id, StringComparison.Ordinal))
            )
            {
                await errors.WriteLineAsync(
                    $"The record of this finding is from another version of {Brand.Product}. We leave it as it is, so we cannot keep an answer to it. {NoteRenderer.WayWithVersions}"
                );
                return 2;
            }
            if (ids.Count == 0)
            {
                if (options.Id.Length >= ShortestId)
                {
                    store.MustRead(options.Id);
                }

                await errors.WriteLineAsync(
                    $"We know no finding with this id. Each line under \"{Wording.Say("section.all")}\" in the note starts with one. Its first {ShortestId} signs are enough."
                );
                return 2;
            }
            if (ids.Count > 1)
            {
                await errors.WriteLineAsync("This id fits more than one finding. Give more of it:");
                foreach (var id in ids)
                {
                    await errors.WriteLineAsync($"  {id}  {Title(records, id)}");
                }

                return 2;
            }

            var uid = ids[0];
            if (options.Value is not { } value)
            {
                if (!store.ClearReply(uid, clock.GetUtcNow()))
                {
                    store.MustRead(uid);
                    await errors.WriteLineAsync($"You had not answered this one: {Title(records, uid)}");
                    return 2;
                }
                await output.WriteLineAsync(Wording.Say("answer.cleared", ("title", Title(records, uid))));
                return 0;
            }
            var record = records[uid];
            if (record.StatusId == FindingRecord.Gone)
            {
                await errors.WriteLineAsync($"This one is gone, so there is nothing to answer: {Title(records, uid)}");
                return 2;
            }
            var said = options.Why is null ? null : PlainText.OneLine(options.Why);
            var why = said is null ? null : PlainText.Short(said, Reply.LongestWhy);
            if (why is "" or "…")
            {
                why = null;
            }

            var seen = LastSeen.Of(record);
            store.SaveReply(
                new Reply(
                    uid,
                    value,
                    clock.GetUtcNow(),
                    why,
                    record.FindingInfo.Analytic.Uid,
                    record.Resources[0].Uid,
                    seen
                )
            );
            await output.WriteLineAsync(
                Wording.Say(
                    value == ReplyValue.Intended ? "answer.saved.intended" : "answer.saved.wrong",
                    ("title", Title(records, uid)),
                    ("severity", Severities[record.SeverityId - 1])
                )
            );
            if (LastSeen.IsProgramOfBefore(record))
            {
                await output.WriteLineAsync(
                    Wording.Say(
                        value == ReplyValue.Intended ? "answer.port_last.intended" : "answer.port_last.wrong",
                        ("name", PlainText.OneLine(seen.Facts["process"]))
                    )
                );
            }
            else if (LastSeen.IsNoProgramOfBefore(record))
            {
                await output.WriteLineAsync(
                    Wording.Say(
                        value == ReplyValue.Intended ? "answer.port_none_last.intended" : "answer.port_none_last.wrong"
                    )
                );
            }
            else if (LastSeen.IsWayInOfBefore(record))
            {
                await output.WriteLineAsync(Wording.Say("answer.way_in_before"));
            }
            else if (RuleTable.IsProgramUnseen(record.FindingInfo.Analytic.Uid, ReachFacts.Of(record)))
            {
                await output.WriteLineAsync(
                    Wording.Say(value == ReplyValue.Intended ? "answer.port_only.intended" : "answer.port_only.wrong")
                );
            }

            var ahead = Changes.Ahead(record);
            await output.WriteLineAsync(
                ahead.Count == 0
                    ? Wording.Say("answer.never_again")
                    : Wording.Say("answer.asks_again", ("when", string.Join(", or ", ahead)))
            );
            if (why != said)
            {
                await output.WriteLineAsync(
                    why is null ? Wording.Say("answer.no_reason") : Wording.Say("answer.short_reason", ("why", why))
                );
            }

            return 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            await errors.WriteLineAsync(
                Shut.After(
                    $"We could not read or write the answers in {options.Data}. Nothing was changed.",
                    options.Data
                )
            );
            return 1;
        }
    }

    private static readonly string[] Severities = ["informational", "low", "medium", "high", "critical"];

    public static async Task<int> ListAsync(AnswerOptions options, TextWriter output, TextWriter errors)
    {
        var store = new RecordStore(options.Data);
        try
        {
            var records = store.Load();
            var replies = store.LoadReplies();
            foreach (var uid in replies.Keys.Where(uid => !records.ContainsKey(uid)))
            {
                store.MustRead(uid);
            }

            var (past, broken) = store.PutAway();
            var unread = broken.Count;
            var at = past.ToLookup(p => p.At, p => p.Reply);
            // An answer that was put away with its finding, while the port is open under another one, waits like any other.
            var waiting = Replies
                .Moved([.. records.Values], records, ms => at[ms])
                .Where(m => !replies.ContainsKey(m.Key) && records[m.Key].Unmapped.Ours.Answer is null)
                .SelectMany(m => m.Value.Select(reply => (Uid: m.Key, Reply: reply)))
                .ToList();
            if (replies.Count + past.Count + unread + store.DamagedReplies == 0)
            {
                await output.WriteLineAsync("You have not answered anything yet.");
            }

            foreach (var reply in replies.Values.OrderBy(r => r.At).ThenBy(r => r.Uid, StringComparer.Ordinal))
            {
                await output.WriteLineAsync(
                    $"{reply.Uid}  {Word(reply.Value), -8}  {Day(reply.At)}  {(store.OtherVersions.Contains(reply.Uid) ? "does not count now, the record is from another version" : State(records, reply))}  {Title(records, reply.Uid, reply.Subject)}"
                );
            }

            foreach (var (uid, reply) in waiting.OrderBy(w => w.Reply.At).ThenBy(w => w.Uid, StringComparer.Ordinal))
            {
                await output.WriteLineAsync(
                    $"{uid}  {Word(reply.Value), -8}  {Day(reply.At)}  asked again, changed since  {Title(records, uid)}"
                );
            }

            if (past.Count + unread - waiting.Select(w => w.Reply).Distinct().Count() is > 0 and var away)
            {
                await output.WriteLineAsync(
                    Wording.Say("answer.put_away", ("count", away.ToString(CultureInfo.InvariantCulture)))
                );
            }

            if (replies.Keys.Any(store.OtherVersions.Contains))
            {
                await output.WriteLineAsync(NoteRenderer.WayWithVersions);
            }

            if (store.DamagedReplies > 0)
            {
                await errors.WriteLineAsync(
                    $"Answers that could not be read: {store.DamagedReplies.ToString(CultureInfo.InvariantCulture)}. They do not count until you give them again."
                );
            }

            return 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            await errors.WriteLineAsync(Shut.After($"We could not read the answers in {options.Data}.", options.Data));
            return 1;
        }
    }

    internal static string Word(ReplyValue value) => value == ReplyValue.Intended ? "intended" : "wrong";

    private static string State(IReadOnlyDictionary<string, FindingRecord> records, Reply reply) =>
        !records.TryGetValue(reply.Uid, out var record) ? "no record"
        : record.StatusId == FindingRecord.Gone ? "gone"
        : Replies.IsFromBefore(reply, record) ? "asked again, given before we first saw this"
        : Replies.Holds(reply, record, out var changedHow, out _) ? "holds"
        : changedHow == Answer.SeverityRose && LastSeen.IsWayInSince(reply.Seen, record)
            ? "asked again, more severe in between"
        : changedHow switch
        {
            Answer.SeverityRose => "asked again, more severe now",
            Answer.CaseChanged => "asked again, another case now",
            Answer.LevelRose => "asked again, worse now",
            _ => "asked again, changed since",
        };

    private static string Day(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>For a terminal: one line, and no sign that could change what is on the screen.</summary>
    private static string Title(
        IReadOnlyDictionary<string, FindingRecord> records,
        string uid,
        string? instead = null
    ) =>
        PlainText.OneLine(
            records.TryGetValue(uid, out var r) ? r.FindingInfo.Title : instead ?? "we cannot read its record"
        );
}
