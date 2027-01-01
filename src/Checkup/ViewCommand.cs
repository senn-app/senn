using System.Text;
using Checkup.Json;
using Checkup.Notes;
using Checkup.Outside;
using Checkup.Plugins;
using Checkup.Records;

namespace Checkup;

/// <summary>What was typed after "view".</summary>
/// <param name="Data">null: the usual folder.</param>
internal sealed record ViewOptions(string? Data, bool AsPage)
{
    /// <summary>null when the command line is wrong.</summary>
    public static ViewOptions? Parse(ReadOnlySpan<string> args) =>
        args switch
        {
            [] => new(null, false),
            ["--html"] => new(null, true),
            ["--data", { Length: > 0 } data] => new(data, false),
            ["--html", "--data", { Length: > 0 } data] => new(data, true),
            ["--data", { Length: > 0 } data, "--html"] => new(data, true),
            _ => null,
        };

    public string Folder => Data is null ? CheckupOptions.DefaultData() : DataFolder.Typed(Data);
}

/// <summary>
/// Prints the last visit as data, or as a page with the data in it. It only reads the data folder: it starts no program, asks no
/// plugin, and writes no file, also where it could.
/// </summary>
internal static class ViewCommand
{
    /// <summary>No visit that we can show is no fault of the folder. So it is not the 1 of a file that nobody may read.</summary>
    private const int NoVisit = 2;

    /// <param name="output">For the data, when a person gets it on the screen.</param>
    /// <param name="file">Where the page goes, and the data when somebody keeps it or reads it on.</param>
    public static async Task<int> RunAsync(
        ViewOptions options,
        TextWriter output,
        TextWriter errors,
        FileOut file,
        bool asRoot,
        CancellationToken ct
    )
    {
        if (options.AsPage && file.IsTerminal)
        {
            await errors.WriteLineAsync(HowToGetThePage(options, asRoot));
            return NoVisit;
        }

        var (view, whyNot, code) = Read(options.Folder);
        if (view is null)
        {
            await errors.WriteLineAsync(whyNot);
            return code;
        }

        if (options.AsPage)
        {
            return HandOver(ServerPage.With(view), file, ct);
        }

        var json = ViewJson.Of(view, ViewJson.Types.ViewDocument);
        if (!file.IsTerminal)
        {
            return HandOver(Encoding.UTF8.GetBytes(json + "\n"), file, ct);
        }

        await output.WriteLineAsync(json);
        return 0;
    }

    /// <summary>
    /// All of it is there before the first byte goes out. When the reader goes away in the middle, a disk is full or somebody
    /// stops us, the exit code says so and nothing else: whoever reads a pipe no longer reads us either.
    /// </summary>
    private static int HandOver(byte[] all, FileOut file, CancellationToken ct)
    {
        try
        {
            file.Write(all, ct);
            return 0;
        }
        catch (Exception e) when (e is IOException or OperationCanceledException)
        {
            return Ways.DidNotArrive;
        }
    }

    /// <summary>
    /// The command is for the person's own computer. Nothing in it comes from this server: the folder that was typed is not
    /// repeated, and the place of the program is one of the two of our README. Over ssh a command starts in the home folder. A
    /// "~" would need quotes, or the own computer fills it in, and the old command window of Windows knows no single quotes.
    /// </summary>
    private static string HowToGetThePage(ViewOptions options, bool asRoot) =>
        Wording.Say(
            "view.html.terminal",
            ("account", asRoot ? "root" : "you"),
            ("path", (asRoot ? "/usr/local/bin/" : ".local/bin/") + Brand.Name),
            ("data", options.Data is null ? "" : " --data DIR"),
            ("program", Brand.Name)
        );

    /// <summary>The view, or the sentence that says why there is none.</summary>
    internal static (ViewDocument? View, string WhyNot, int Code) Read(string data)
    {
        try
        {
            var store = new RecordStore(data);
            var (state, visit) = store.ReadLastVisit();
            if (visit is null)
            {
                return (null, Wording.Say(KeyOf(state), ("program", Brand.Name), ("product", Brand.Product)), NoVisit);
            }

            return Of(visit, store) is { } view ? (view, "", 0) : (null, Wording.Say("view.too_big"), NoVisit);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (null, Shut.After(Wording.Say("view.cannot_read"), data), 1);
        }
        // Somebody changed a file of the visit by hand. Whatever that led to, it is the visit that is damaged. Nothing was
        // printed yet, and there is nothing to undo.
        catch (Exception e) when (e is not (OutOfMemoryException or OperationCanceledException))
        {
            return (null, Wording.Say("view.damaged", ("program", Brand.Name)), NoVisit);
        }
    }

    /// <summary>A visit that was read again, with what stands in the data folder now. null: it is more than a page can take.</summary>
    internal static ViewDocument? Of(Visit visit, RecordStore store)
    {
        var records = store.Load();
        var replies = store.LoadReplies();
        var (away, broken) = store.PutAway();
        return ViewBuilder.Build(
            visit,
            [.. records.Values],
            new(replies, away)
            {
                Broken = store.BrokenReplies,
                BrokenPast = broken,
                BrokenRecords = store.Damaged,
            }
        );
    }

    private static string KeyOf(LastVisitIs state) =>
        state switch
        {
            LastVisitIs.Missing => "view.no_visit",
            LastVisitIs.FromAnotherVersion => "view.other_version",
            LastVisitIs.NotWhole => "view.not_whole",
            _ => "view.damaged",
        };
}
