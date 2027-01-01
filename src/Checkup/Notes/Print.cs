using Checkup.Probes;
using Checkup.Reach;
using Checkup.Records;
using Checkup.Redact;

namespace Checkup.Notes;

/// <summary>
/// How what comes from the server is written into our sentences. The note makes it safe between its signs of layout, and
/// the view marks where a name begins and ends. The words around it are the same everywhere.
/// </summary>
/// <param name="Name">A name as the server gave it.</param>
/// <param name="Address">An address that something listens on.</param>
/// <param name="Ours">Our own words in the place of a name: "port 9100 (tcp)".</param>
/// <param name="Text">A sentence, or a part of one, that a file has kept. Names can be in it.</param>
/// <param name="Marked">What has its marks already.</param>
internal sealed record Print(
    Func<string, string> Name,
    Func<string, string> Address,
    Func<string, string> Ours,
    Func<string, string> Text,
    Func<string, string> Marked
)
{
    /// <summary>What tells two things of the cluster with one name apart. null: nothing does, as in the note.</summary>
    public NamedTwice? Twice { get; init; }

    public static readonly Print Note = new(
        NoteRenderer.Clean,
        NoteRenderer.Clean,
        NoteRenderer.Clean,
        NoteRenderer.Escape,
        marked => NoteRenderer.Escape(Marks.Plain(marked))
    );

    public static readonly Print WithMarks = new(Marks.Of, Marks.Address, PlainText.Name, Marks.Mixed, marked =>
        marked
    );

    /// <summary>A program by its name, or our words where we could not read it.</summary>
    public string Program(string name) => name == Listener.Unread ? Ours(name) : Name(name);

    /// <summary>What a finding is about. A port has no name of its own.</summary>
    public string Thing(FindingRecord r) =>
        r.Resources[0] is { Type: "listener", Name: var port } ? Ours(port)
        : Twice is { } twice ? twice.Marked(r)
        : Name(r.Resources[0].Name);

    /// <summary>A container, an app or a service of the map.</summary>
    public string Thing(Node n) =>
        Twice is { } twice ? twice.Marked(n)
        : n.Kind == "process" ? Program(n.Name)
        : Name(n.Name);
}
