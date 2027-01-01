using Checkup.Notes;
using Checkup.Outside;
using Checkup.Plugins;
using Checkup.Records;

namespace Checkup;

/// <summary>
/// After a visit: lets a plugin say something at the end of the note, or right under its opening. The visit is saved by then, and nothing in here changes
/// what it found, its order or its exit code.
/// </summary>
internal static class LastWord
{
    /// <returns>The visit with the lines in it, and what to do once its note has arrived.</returns>
    public static async Task<(Visit Visit, Action OnceShown)> AddAsync(
        RecordStore store,
        Visit visit,
        IReadOnlyList<Plugin> plugins,
        TextWriter errors,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        Action onceShown = () => { };
        foreach (var plugin in plugins.Where(p => p.After is not null))
        {
            // Whoever stopped us wants the note, and nothing new.
            if (ct.IsCancellationRequested || !store.LoadPluginSettings(plugins).Runs(plugin))
            {
                continue;
            }

            var asker = Asker.Of(plugin);
            try
            {
                var added = await asker.RunAsync(() =>
                    plugin.After!(
                        new AfterVisit(
                            Door.Of(asker),
                            clock.GetUtcNow(),
                            change => store.ChangeFileOf(plugin, plugins, change),
                            line => PluginCommand.LineWithOff(plugin.Name, store.Folder, line)
                        )
                    )
                );
                visit = visit with
                {
                    LastLines = [.. visit.LastLines, .. added.Lines],
                    TopLines = [.. visit.TopLines, .. added.AtTheTop],
                };
                if (added.OnceShown is { } its)
                {
                    onceShown += () => Guarded(plugin, its, errors);
                }
            }
            catch (Exception)
            {
                await errors.WriteLineAsync(Wording.Say("plugin.after_broke", ("name", plugin.Name))); // its message may hold anything
            }
            if (Held.Asked(asker) is { } asked)
            {
                await errors.WriteLineAsync($"{NoteRenderer.Begin(asked.What)}: {asked.Why}. {asked.Unlock}");
            }
        }
        if (visit.LastLines.Count + visit.TopLines.Count == 0)
        {
            return (visit, onceShown);
        }

        visit = visit with { Note = NoteRenderer.Render(visit) };
        try
        {
            store.SaveNote(visit);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            await errors.WriteLineAsync(
                "We could not save what a plugin had to say in the note, so the file is without it."
            );
        }
        return (visit, onceShown);
    }

    /// <summary>The note is out by then. Whatever goes wrong here, the visit ends as it would have.</summary>
    private static void Guarded(Plugin plugin, Action its, TextWriter errors)
    {
        try
        {
            its();
        }
        catch (Exception)
        {
            errors.WriteLine(Wording.Say("plugin.after_note_broke", ("name", plugin.Name))); // its message may hold anything
        }
    }
}
