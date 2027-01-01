using System.Globalization;
using Checkup.Notes;
using Checkup.Probes;
using Checkup.Redact;
using Checkup.Run;

namespace Checkup.Plugins;

/// <summary>WayOut: where a note goes. Look: probes of its own. Opinion: kept for the second opinion, which is no plugin yet. After: has something to say when a visit is over.</summary>
internal enum PluginKind
{
    WayOut,
    Look,
    Opinion,
    After,
}

/// <summary>
/// A part of Senn with a label. It is built in, on or off: its probes, rules, commands and sentences stand in the same
/// lists as everybody else's, and the label names them. Nothing of it runs while it is off.
/// </summary>
internal sealed record Plugin(string Name, PluginKind Kind, Label Label)
{
    /// <summary>Nobody has to turn it on, and nobody can turn it off.</summary>
    public bool AlwaysThere { get; init; }

    /// <summary>Nobody has to turn it on, and "plugin off" is kept as a decision. Not for one that needs a file or a folder named.</summary>
    public bool OnUnlessOff { get; init; }

    /// <summary>Only for a way out. Made anew for each note.</summary>
    public Func<Given, IWayOut>? WayOut { get; init; }

    /// <summary>Looks at what the owner named, when it is turned on and for "plugin try". null: there is nothing to try.</summary>
    public Func<AtHand, CancellationToken, Task<Checked>>? Check { get; init; }

    /// <summary>Only for Kind After. Runs when a visit is saved, and may add lines to the quiet end of its note. Nothing else changes.</summary>
    public Func<AfterVisit, Task<Added>>? After { get; init; }

    /// <summary>For one that sends: exactly what it would send now, for "plugin show". It gets what is in its file. It sends nothing.</summary>
    public Func<byte[]?, DateTimeOffset, IReadOnlyList<string>>? WouldSend { get; init; }

    /// <summary>
    /// What a gap of its own says, with marks around the names of what the gap is about. null: the text is not one of its own,
    /// or it never puts a name into one.
    /// </summary>
    public Func<string, IReadOnlyList<string>, string?>? Marked { get; init; }

    /// <summary>For a plugin that only a test has. Its sentences are not in the file.</summary>
    internal Func<string, string?> Words { get; init; } = key => Wording.All.GetValueOrDefault(key);

    /// <summary>One of its own sentences. They stand under its name.</summary>
    public string Say(string key) =>
        Words(Key(key)) ?? throw new InvalidOperationException($"there is no sentence {Key(key)}");

    internal string Key(string key) => $"plugin.{Name}.{key}";
}

/// <summary>
/// What a plugin needs, starts, says and sends. Only fixed text, numbers and small functions: a label that read one of our
/// lists while the program starts could find it empty. Each sentence is in Wording.en.txt, under the name of the plugin.
/// </summary>
internal sealed record Label
{
    /// <summary>What must be on the server. The sentence is under "needs.".</summary>
    public IReadOnlyList<Need> Needs { get; init; } = [];

    public IReadOnlyList<Start> Starts { get; init; } = [];

    public Says Says { get; init; } = new();

    /// <summary>The sentence is under "sends", if it is anywhere but Nowhere.</summary>
    public Place Sends { get; init; } = Place.Nowhere;

    /// <summary>The only hosts it may ask, when it sends to an address. No setting adds one. The sentence under "sends" names each.</summary>
    public IReadOnlyList<string> Hosts { get; init; } = [];

    /// <summary>What turns it off by itself, whatever anybody chose. The sentence is under "off_when.".</summary>
    public IReadOnlyList<OffWhen> OffWhen { get; init; } = [];

    /// <summary>What you name when you turn it on. The sentence is under "asks.".</summary>
    public IReadOnlyList<Ask> Asks { get; init; } = [];

    /// <summary>Switches, off unless you name them. The sentence is under "options.".</summary>
    public IReadOnlyList<string> Options { get; init; } = [];

    /// <summary>null: Senn holds it to this label. Else the key of the sentence that says why it cannot.</summary>
    public string? NotHeld { get; init; }

    /// <summary>For a way out, when it needs another than the usual one.</summary>
    public TimeSpan? Limit { get; init; }
}

/// <param name="IsThere">Asked by the core, with what the owner chose.</param>
internal sealed record Need(string Key, Func<PluginChoice, bool> IsThere)
{
    /// <summary>The id of what the owner names for it. Until then it is not missing: nobody told us where it is. null: nobody has to name it.</summary>
    public string? NamedBy { get; init; }
}

/// <summary>Asked by the core. When it throws, that counts as yes.</summary>
internal sealed record OffWhen(string Key, Func<Around, bool> IsSo);

/// <summary>What a plugin may look at to turn itself off.</summary>
/// <param name="Variable">One of the environment.</param>
/// <param name="Keeps">Whether we can keep a file in the data folder that nobody else can change. It is tried when somebody asks.</param>
internal sealed record Around(Func<string, string?> Variable, Lazy<bool> Keeps)
{
    public bool CanKeep => Keeps.Value;
}

/// <summary>A program. The sentence under "starts." says what Senn cannot keep it from.</summary>
/// <param name="Rows">Which commands of our tables, by their ids.</param>
internal sealed record Start(string Key, params IReadOnlyList<string> Rows);

/// <summary>What it may say: which probes, rules, types of data and files in the data folder are its own.</summary>
internal sealed record Says
{
    public IReadOnlyList<string> Probes { get; init; } = [];
    public IReadOnlyList<string> Rules { get; init; } = [];
    public IReadOnlyList<Type> Data { get; init; } = [];
    public IReadOnlyList<string> Files { get; init; } = [];
}

/// <summary>Where something goes. Address: to the hosts on the label, through the door in Outside/Door.cs.</summary>
internal enum Place
{
    Nowhere,
    Terminal,
    File,
    Address,
}

internal enum AskKind
{
    File,
    Folder,
    Seconds,
}

/// <summary>A value. A file or a folder must be named. Seconds have a range and a usual number.</summary>
internal sealed record Ask(string Id, AskKind Kind)
{
    public int Least { get; init; }
    public int Most { get; init; }
    public int Usual { get; init; }

    /// <summary>
    /// For a file: the name of the program that the plugin starts. A file with another name is refused before anybody asks
    /// whose it is. null: any name will do.
    /// </summary>
    public string? Called { get; init; }

    /// <summary>For a file: the page of ours that has the commands to get it. null: there is none.</summary>
    public string? Page { get; init; }

    /// <summary>For a folder: the files in it that the plugin's program reads. Nobody else may be able to change one of them either.</summary>
    public IReadOnlyList<string> Within { get; init; } = [];

    /// <summary>
    /// Why a value cannot be taken. First whether it is what the plugin can use at all, then who could change it, and last
    /// whether it is there: a path that we may not look at is not called missing.
    /// </summary>
    /// <returns>The key of the sentence behind "plugin.", and its slots. null: it can be taken.</returns>
    internal (string Key, (string, string)[] Slots)? Refusal(string value)
    {
        (string, string) path = ("path", PlainText.OneLine(value));
        var none = Kind == AskKind.File ? "no_file" : "no_folder";
        bool IsThere() =>
            Kind switch
            {
                AskKind.File => FileStat.IsRegular(value),
                AskKind.Folder => FileStat.IsFolder(value) is true,
                _ => true,
            };
        return Called is { } name && Path.GetFileName(value) != name
                ? ("no_name", [("word", "--" + Id), ("name", name)])
            : FileStat.Behind(value) is not null && !IsThere() ? (none, [path])
            : Called is not null && FileStat.Behind(value) is { } file && (file.Mode & OpenPlace.AnyExecute) == 0
                ? ("no_program", [path])
            : Open(value) is { } open
                ? ("not_ours", [("path", PlainText.OneLine(open.Path)), ("why", open.InWords(PlainText.OneLine))])
            : !IsThere() ? (none, [path]) // asked now, because somebody could have taken it away while we looked
            : null;
    }

    /// <summary>
    /// The first place that somebody else could change: what was named, or what we need in it, from the top down. There is
    /// no command for a folder or for what is in it, because the folder goes as a whole. null: there is no such place.
    /// </summary>
    internal OpenPath? Open(string value)
    {
        if (Kind == AskKind.Seconds)
        {
            return null;
        }

        var accounts = Accounts.Read("/", []);
        return Within
            .SelectMany(file =>
                file.Split('/') is var parts ? parts.Select((_, i) => string.Join('/', parts[..(i + 1)])) : []
            )
            .Distinct()
            .Select(inside => OpenPath.Of(Path.Combine(value, inside), accounts: accounts, kind: OpenKind.Lists))
            .Prepend(
                Kind == AskKind.File
                    ? OpenPath.Of(value, accounts: accounts) is { } file
                        ? file with
                        {
                            Place = file.Place is null ? null : file.Place with { Page = Page },
                        }
                        : null
                    : OpenPath.Of(value, accounts: accounts, kind: OpenKind.Lists)
            )
            .FirstOrDefault(open => open is not null);
    }

    /// <summary>By its form alone. Whether a file is there, and is only ours, is asked when it is turned on.</summary>
    internal bool Fits(string? value) =>
        value is not null
        && (
            Kind == AskKind.Seconds
                ? int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var n)
                    && n >= Least
                    && n <= Most
                : Path.IsPathRooted(value) && !value.Contains('\0') && Path.GetFullPath(value) == value
        );
}

/// <summary>What a plugin has at hand for its check.</summary>
/// <param name="Runner">Held to its label.</param>
internal sealed record AtHand(IRunner Runner, PluginChoice Choice, TimeProvider Clock);

/// <param name="Wrong">Why it cannot be turned on. null: it can.</param>
/// <param name="Lines">What it found, a few short lines.</param>
internal sealed record Checked(string? Wrong, params IReadOnlyList<string> Lines)
{
    /// <summary>What would help, as one sentence.</summary>
    public string? Way { get; init; }

    /// <summary>What a visit holds the server against later. It stays in plugins.json.</summary>
    public IReadOnlyDictionary<string, string> Keep { get; init; } = new Dictionary<string, string>();
}

/// <summary>What a plugin gets when a visit is over.</summary>
/// <param name="Door">To the hosts on its label.</param>
/// <param name="ChangeFile">Changes the one file it has in the data folder, see RecordStore.ChangeFileOf.</param>
/// <param name="TurnsOff">Makes the line of the note that prints the command which turns it off for this data folder. It gets what makes that line out of the command, see PluginCommand.LineWithOff.</param>
internal sealed record AfterVisit(
    Outside.Door Door,
    DateTimeOffset Now,
    Func<Func<byte[]?, byte[]?>, bool> ChangeFile,
    Func<Func<string, string>, string> TurnsOff
);

/// <param name="Lines">For the end of the note, each one a whole sentence or more.</param>
/// <param name="OnceShown">Runs when the note has arrived with these lines in it, and not when it has not.</param>
internal sealed record Added(IReadOnlyList<string> Lines, Action? OnceShown = null)
{
    public static readonly Added Nothing = new([]);

    /// <summary>For the top of the note, right under the opening: only what cannot wait until the end.</summary>
    public IReadOnlyList<string> AtTheTop { get; init; } = [];
}

/// <summary>What the owner chose for one plugin when they turned it on.</summary>
public sealed record PluginChoice(IReadOnlyList<string> Options, IReadOnlyDictionary<string, string> Values)
{
    /// <summary>What the plugin itself wanted to keep then.</summary>
    public IReadOnlyDictionary<string, string> Kept { get; init; } = new Dictionary<string, string>();

    internal static readonly PluginChoice None = new([], new Dictionary<string, string>());

    /// <summary>What counts when nobody chose anything.</summary>
    internal static PluginChoice UsualOf(Label label) =>
        new(
            [],
            label
                .Asks.Where(a => a.Kind == AskKind.Seconds)
                .ToDictionary(a => a.Id, a => a.Usual.ToString(CultureInfo.InvariantCulture))
        );
}
