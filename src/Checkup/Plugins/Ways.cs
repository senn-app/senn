using System.Text.RegularExpressions;
using Checkup.Notes;
using Checkup.Redact;

namespace Checkup.Plugins;

internal enum NoteKind
{
    Full,
    Weekly,
}

/// <summary>What a way out gets: the note, and the few facts about it. It is saved already.</summary>
/// <param name="SavedAt">The full path of the saved note.</param>
internal sealed record Handover(string Note, NoteKind Kind, string VisitId, string SavedAt, string DataFolder);

/// <summary>
/// Whether a note arrived. Text is the one line to show then, or why it did not. {file} and {data} in it are the paths as they
/// were typed, and a way out can bring more names of its own.
/// </summary>
internal sealed record Arrival(bool Arrived, string? Text)
{
    public static Arrival Yes(string? line = null) => new(true, line);

    public static Arrival No(string why) => new(false, why);

    /// <summary>What would help, as one sentence. Only where it did not arrive.</summary>
    public string? Way { get; init; }

    /// <summary>What stands in the {slots} of Text and Way. Names come in last, so a long one cuts no sentence off.</summary>
    public IReadOnlyList<(string Slot, string Name)> Names { get; init; } = [];
}

internal interface IWayOut
{
    /// <param name="ct">When it is cancelled, nobody waits any more.</param>
    Task<Arrival> HandOverAsync(Handover it, CancellationToken ct);
}

/// <summary>What the core gives to a way out, and only as far as its label says that it sends there.</summary>
internal sealed record Given(TextWriter? Terminal, string? File)
{
    /// <summary>To the hosts on its label.</summary>
    public Outside.Door? Door { get; init; }
}

/// <summary>
/// The one door for every note. Nothing else writes one to the terminal or outside the data folder. It is called last,
/// when everything is saved, so no way out can lose a note.
/// </summary>
internal static partial class Ways
{
    /// <summary>The exit code for a note that is saved, and that did not arrive where it was to go.</summary>
    public const int DidNotArrive = 3;

    private const int LongestLine = 300;
    private static readonly TimeSpan Usual = TimeSpan.FromSeconds(10),
        Most = TimeSpan.FromSeconds(60);

    internal static TimeSpan LimitOf(Label label, TimeSpan? usual = null) =>
        label.Limit is not { } own ? usual ?? Usual
        : own < Most ? own
        : Most;

    /// <param name="to">What --out says. "-" is the terminal.</param>
    /// <param name="ct">A stop from before does not count here. One that comes now ends the waiting.</param>
    /// <param name="usual">For a test that does not want to wait as long as a way out may take.</param>
    /// <returns>0, or DidNotArrive. Nothing is thrown.</returns>
    public static async Task<int> HandOverAsync(
        Handover it,
        string to,
        IReadOnlyList<Plugin> plugins,
        TextWriter output,
        TextWriter errors,
        CancellationToken ct,
        TimeSpan? usual = null
    )
    {
        var way = plugins.First(p => p.Name == (to == "-" ? PluginList.TerminalName : PluginList.FileName));
        var toTerminal = way.Label.Sends == Place.Terminal;
        var asker = Asker.Of(way);
        var arrival = await AskAsync(
            asker,
            way,
            it,
            new Given(toTerminal ? output : null, way.Label.Sends == Place.File ? to : null),
            toTerminal ? Patience(ct, usual) : LimitOf(way.Label, usual),
            ct
        );
        string InWords(string text) => Fill(text, [.. arrival.Names, ("file", to), ("data", it.DataFolder)]);
        if (Held.Asked(asker) is { } asked)
        {
            await PutAsync(errors, $"{NoteRenderer.Begin(asked.What)}: {asked.Why}. {asked.Unlock}\n", ct, usual);
        }

        if (arrival.Arrived)
        {
            if (!string.IsNullOrWhiteSpace(arrival.Text))
            {
                await PutAsync(output, InWords(arrival.Text) + "\n", ct, usual);
            }

            return 0;
        }
        await PutAsync(
            errors,
            Wording.Say(
                toTerminal ? "plugin.not_shown" : "plugin.not_arrived",
                ("why", InWords(arrival.Text ?? "")),
                ("path", it.SavedAt)
            )
                + (arrival.Way is null ? "" : " " + InWords(arrival.Way))
                + "\n",
            ct,
            usual
        );
        if (!toTerminal)
        {
            await PutAsync(output, it.Note, ct, usual);
        }

        return DidNotArrive;
    }

    /// <summary>For a note that could not be saved. It goes to the terminal, whatever --out says.</summary>
    public static Task LastResortAsync(string note, TextWriter output, CancellationToken ct) =>
        PutAsync(output, note, ct, null);

    /// <summary>
    /// Runs one way out and stops waiting by itself, because it may hang where nobody can stop it: a file can be a pipe that
    /// nobody reads. Then it is left behind.
    /// </summary>
    private static async Task<Arrival> AskAsync(
        Asker asker,
        Plugin way,
        Handover it,
        Given given,
        TimeSpan limit,
        CancellationToken ct
    )
    {
        var before = ct.IsCancellationRequested;
        // Not disposed: a way out that we left behind may still look at it.
        var stop = before ? new CancellationTokenSource() : CancellationTokenSource.CreateLinkedTokenSource(ct);
        var running = Task.Run(
            () =>
                asker.RunAsync(() =>
                    way.WayOut!(given with { Door = way.Label.Sends == Place.Address ? Outside.Door.Of(asker) : null })
                        .HandOverAsync(it, stop.Token)
                ),
            CancellationToken.None
        );
        await Task.WhenAny(running, Task.Delay(limit, stop.Token));
        var stopped = !before && ct.IsCancellationRequested;
        if (!running.IsCompleted)
        {
            await stop.CancelAsync();
            return Arrival.No(
                stopped
                    ? Wording.Say("plugin.stopped", ("name", way.Name))
                    : Wording.Say(
                        "plugin.too_slow",
                        ("name", way.Name),
                        ("count", NoteRenderer.Number((int)Math.Ceiling(limit.TotalSeconds)))
                    )
            );
        }
        try
        {
            return await running ?? throw new InvalidOperationException();
        }
        catch (OperationCanceledException) when (stopped)
        {
            return Arrival.No(Wording.Say("plugin.stopped", ("name", way.Name)));
        }
        catch (Exception e)
        {
            // Its message may hold anything, so it stays here.
            return Arrival.No(
                Wording.Say("plugin.broke", ("name", way.Name), ("why", Fault.InWords(e) ?? Wording.Say("fault.other")))
            );
        }
    }

    /// <summary>Somebody may read page by page, so the terminal has no limit. After a stop nobody can stop us again: then it has one.</summary>
    private static TimeSpan Patience(CancellationToken ct, TimeSpan? usual) =>
        ct.IsCancellationRequested ? usual ?? Usual : Timeout.InfiniteTimeSpan;

    /// <summary>The console writes while we wait and cannot be stopped. So this does it beside us, and says nothing when it fails: there is nobody left to say it to.</summary>
    private static async Task PutAsync(TextWriter where, string text, CancellationToken ct, TimeSpan? usual)
    {
        var writing = Task.Run(() => where.WriteAsync(text), CancellationToken.None);
        await Task.WhenAny(
            writing,
            Task.Delay(Patience(ct, usual), ct.IsCancellationRequested ? CancellationToken.None : ct)
        );
        _ = writing.Exception;
    }

    /// <summary>One line, clean and not too long. The names come in last and as they are: nobody else can say them.</summary>
    private static string Fill(string text, IReadOnlyList<(string Slot, string Name)> names)
    {
        static string AsItIs(string name) => new([.. name.Select(c => char.IsControl(c) ? ' ' : c)]);
        // In one pass, so a name cannot bring a slot of its own.
        return Slot()
            .Replace(PlainText.ShortWords(text, LongestLine), m =>
                names.Where(n => n.Slot == m.Groups[1].Value).Select(n => AsItIs(n.Name)).FirstOrDefault(m.Value)
            );
    }

    [GeneratedRegex(@"\{([a-z]+)\}", RegexOptions.CultureInvariant, 250)]
    private static partial Regex Slot();
}
