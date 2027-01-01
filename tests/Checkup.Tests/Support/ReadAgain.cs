using Checkup.Json;
using Checkup.Notes;
using Checkup.Records;
using Checkup.Redact;

namespace Checkup.Tests.Support;

/// <summary>
/// A visit that is read again from its files has the same note, to the byte, and the page can read its view. The
/// made-up servers ask that after each of their visits, so every test that makes one asks it too. A field that a note needs and no file keeps breaks many tests.
/// </summary>
internal static class ReadAgain
{
    public static Visit Last(string data)
    {
        var (state, visit) = new RecordStore(data).ReadLastVisit();
        Assert.Equal(LastVisitIs.Whole, state);
        return visit!;
    }

    /// <summary>The last visit as data, with the answers as they are now. The page can read it, whatever server it is.</summary>
    public static ViewDocument View(string data)
    {
        var view = ViewCommand.Of(Last(data), new RecordStore(data));
        Assert.NotNull(view);
        PageReads.Whole(ViewJson.Of(view, ViewJson.Types.ViewDocument));
        return view;
    }

    public static void HasTheSameNote(string data)
    {
        var visit = Last(data);
        var note = new RecordStore(data).NotePath(visit.Id);
        var written = File.ReadAllText(note);
        // What a model said stands in a file of its own, and a visit that is read again is without it. And two names that
        // differ only in what we take out for safety are one in every file, so the note can name one less. The visit itself
        // compares such a name with the one in the file of the visit before, and takes it for a new one.
        if (
            !File.Exists(Path.Combine(Path.GetDirectoryName(note)!, "judgement.json"))
            && !written.Contains(NoteRenderer.Escape(Scrubber.Mark))
            && !written.Contains(Scrubber.Mark)
        )
        {
            Assert.Equal(written, NoteRenderer.Render(visit));
        }

        // With something else in the place of this folder nobody knows which answers were taken back, so there is no view.
        if (!File.Exists(Path.Combine(data, "answers", "past")))
        {
            _ = View(data);
        }
    }
}
