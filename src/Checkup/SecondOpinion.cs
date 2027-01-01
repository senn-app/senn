using Checkup.Judge;
using Checkup.Notes;
using Checkup.Records;
using Checkup.Rules;
using Checkup.Run;

namespace Checkup;

/// <summary>
/// After a visit: asks for a second opinion, if the owner turned one on. The visit and its note are saved by then, and
/// nothing in here can change either of them but for the one block in the note.
/// </summary>
internal static class SecondOpinion
{
    /// <summary>The questions about a visit, from its files. What is asked and what "judge preview" shows both come from here.</summary>
    public static IReadOnlyList<Chunk> Questions(RecordStore store, string visit) =>
        JudgePrompt.Build(
            store.ReadFindings(visit),
            HostProfile.From(store.ReadObservations(visit), store.ReadReach(visit), 0)
        );

    public static async Task<Visit> AddAsync(
        RecordStore store,
        Visit visit,
        Func<JudgeSettings, IJudge>? judges,
        TextWriter errors,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        if (!store.HasJudge)
        {
            return visit;
        }

        try
        {
            if (store.LoadJudgeSettings() is not { } settings)
            {
                await errors.WriteLineAsync(
                    $"We could not use the settings of the second opinion, so we asked no model. Turn it on again with \"{Brand.Name} judge use\", or off with \"{Brand.Name} judge off\"."
                );
                return visit;
            }
            var questions = Questions(store, visit.Id);
            if (questions.Count == 0)
            {
                return visit;
            }

            using var trail = new MemoryStream();
            var round = await JudgeRound.RunAsync(
                judges?.Invoke(settings) ?? Judges.From(settings, trail, store),
                questions,
                settings.MaxCalls,
                clock,
                ct
            );
            var with = visit with { Judgement = round.Judgement };
            with = with with { Note = NoteRenderer.Render(with) };
            store.SaveJudgement(visit.Id, round, questions, trail.ToArray(), with.Note);
            return with;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            await errors.WriteLineAsync(
                Shut.After("We could not save the second opinion, so the note is without it.", store.Folder)
            );
        }
        catch (Exception)
        {
            // Whatever it was: the visit is done and saved, and its note is whole. The message may hold what was read.
            await errors.WriteLineAsync("Something went wrong with the second opinion, so the note is without it.");
        }
        return visit;
    }

    /// <summary>One finding that nobody has, for "judge try". It goes the same way as a real one.</summary>
    public static Chunk MadeUpQuestion(DateTimeOffset now)
    {
        Probes.Observation[] seen =
        [
            new(
                "host.listeners",
                Probes.Sight.Seen,
                null,
                null,
                now,
                new Probes.Listeners([new Probes.Listener("tcp", "0.0.0.0", 9100, "", "made-up-program", 0)], true)
            ),
        ];
        var (found, notChecked) = Checker.Run(seen, now);
        var records = Lifecycle.Merge(new Dictionary<string, FindingRecord>(), found, notChecked, now);
        var json = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
            records,
            Json.CheckupJson.Default.IReadOnlyListFindingRecord
        );
        return JudgePrompt.Build(json, HostProfile.From(seen, Reach.ReachBuilder.Build(seen), 0))[0];
    }
}
