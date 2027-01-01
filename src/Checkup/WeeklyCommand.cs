using Checkup.Judge;
using Checkup.Notes;
using Checkup.Plugins;
using Checkup.Probes;
using Checkup.Records;
using Checkup.Run;

namespace Checkup;

/// <summary>A visit like any other, and the short note about it. Whoever wants it every week starts it every week.</summary>
internal static class WeeklyCommand
{
    public static async Task<int> RunAsync(
        CheckupOptions options,
        TextWriter output,
        TextWriter errors,
        Func<Stream, RunConfig, IRunner> runners,
        TimeProvider clock,
        IReadOnlyList<IProbe> probes,
        CancellationToken ct,
        Func<JudgeSettings, IJudge>? judges,
        IReadOnlyList<Plugin> plugins
    )
    {
        var (code, visit) = await CheckupCommand.VisitAsync(
            options,
            errors,
            runners,
            clock,
            probes,
            ct,
            plugins: plugins
        );
        if (visit is null)
        {
            return code;
        }

        if (code != 0)
        {
            await Ways.LastResortAsync(visit.Note, output, ct);
            return code;
        }

        var store = new RecordStore(options.Data);
        var note = visit.Note;
        Func<Visit, string> render;
        string path;
        try
        {
            var last = store.LoadWeeklyMark();
            var then = last is null ? null : store.LoadFindings(last.Visit);
            var before = last is null ? [] : store.SeenOn(last.Visit);
            var (all, lost) = (store.Load().Values.ToList(), last is null && store.HasWeekly);
            render = it =>
                WeeklyRenderer.Render(
                    it,
                    all,
                    last,
                    lost,
                    then,
                    cannotCompare: last is not null && then is null,
                    fullNote: store.NotePath(it.Id),
                    before: before
                );
            note = render(visit);
            visit = visit with
            {
                ComparedWith = WeeklyRenderer.CountsFrom(last, visit),
                ComparedWithNothing = WeeklyRenderer.WhyFromNothing(last, lost, visit),
            };
            store.SaveComparedWith(visit);
            path = store.SaveWeekly(
                note,
                new WeeklyMark(visit.At, visit.Id) { Tunnels = WeeklyRenderer.Explained(note, visit, last) }
            );
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            await Ways.LastResortAsync(note, output, ct);
            await errors.WriteLineAsync(
                Shut.After(
                    $"We could not save the weekly note in {options.Data}. The next one counts from the one before.",
                    options.Data
                )
            );
            return 1;
        }

        // Only now. Whoever ends us while we wait for a model finds a whole note.
        var with = await SecondOpinion.AddAsync(store, visit, judges, errors, clock, ct);
        if (with.Judgement is not null)
        {
            try
            {
                store.SaveWeeklyAgain(path, render(with));
                note = render(with);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                await errors.WriteLineAsync(
                    "We could not save the line about the second opinion, so the weekly note is without it."
                );
            }
        }
        (with, var onceShown) = await LastWord.AddAsync(store, with, plugins, errors, clock, ct);
        if (with.LastLines.Count + with.TopLines.Count > 0)
        {
            note = render(with); // also when we cannot save it: what was sent has to be said
            try
            {
                store.SaveWeeklyAgain(path, note);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                await errors.WriteLineAsync(
                    "We could not save what a plugin had to say in the weekly note, so the file is without it."
                );
            }
        }
        var arrived = await Ways.HandOverAsync(
            new Handover(note, NoteKind.Weekly, visit.Id, Path.GetFullPath(path), options.Data),
            options.Out,
            plugins,
            output,
            errors,
            ct
        );
        if (arrived == 0)
        {
            onceShown();
        }

        return arrived;
    }
}
