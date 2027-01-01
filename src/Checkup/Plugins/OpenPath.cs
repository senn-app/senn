using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Checkup.Notes;
using Checkup.Probes;
using Checkup.Redact;
using Checkup.Run;

namespace Checkup.Plugins;

/// <summary>What the thing is that another account could change. It decides what would help.</summary>
internal enum OpenKind
{
    /// <summary>A program or a file that somebody named.</summary>
    Named,

    /// <summary>A folder of lists. Whoever loads them goes on loading them into the old place, so a copy gets old.</summary>
    Lists,

    /// <summary>A program that we found by ourselves, where programs are installed.</summary>
    Installed,

    /// <summary>What we wrote into the data folder ourselves.</summary>
    Ours,
}

/// <summary>A file or folder that a plugin was given and that we may not use.</summary>
/// <param name="Why">The key of the words for it.</param>
public sealed record OpenPath(string Path, string Why)
{
    /// <summary>The same without the name of the page that has the commands, for a line with too little room.</summary>
    internal OpenPath WithoutPage => this with { Place = Place is null ? null : Place with { Page = null } };

    private enum Look
    {
        There,
        NotThere,
        Link,
        MayNot,
        Unclear,
    }

    /// <summary>
    /// null: it is ours alone, or it is not there. This is for the words. Whoever starts or reads the file walks there again,
    /// and takes "not there" for a no.
    /// </summary>
    /// <param name="accounts">Who is in which group. Read from this system unless a test brings its own.</param>
    /// <param name="account">The account we run as, unless a test brings another.</param>
    internal static OpenPath? Of(
        string path,
        Func<string, FileStat.Facts?>? look = null,
        Accounts? accounts = null,
        uint? account = null,
        OpenKind kind = OpenKind.Named
    )
    {
        if (!System.IO.Path.Exists(path))
        {
            return At(path) == Look.MayNot ? new(path, "plugin.open_closed") : null;
        }

        return Of(path, OnlyOurs.Walk(path, accounts, look, account), look, accounts, account, kind);
    }

    /// <summary>The same for a way that somebody went already.</summary>
    internal static OpenPath? Of(
        string path,
        OnlyOurs.Way way,
        Func<string, FileStat.Facts?>? look = null,
        Accounts? accounts = null,
        uint? account = null,
        OpenKind kind = OpenKind.Named
    )
    {
        var view = OnlyOurs.ForATest.Value;
        return way switch
        {
            OnlyOurs.Way.Open(var where, _, _) => new(
                path,
                path == where || OpenPlace.IsBelow(path, where) ? "plugin.open_itself" : "plugin.open_link"
            )
            {
                Place = OpenPlace.Of(
                    path,
                    where,
                    look ?? view?.Look ?? FileStat.Behind,
                    accounts ?? view?.Accounts ?? Accounts.Read("/", []),
                    account ?? view?.Account ?? FileStat.OwnUser(),
                    kind
                ),
            },
            OnlyOurs.Way.Unclear(var where) => new(
                path,
                where is null
                    ? "plugin.open_unclear"
                    : At(where) switch
                    {
                        Look.NotThere or Look.Link => "plugin.open_nowhere",
                        Look.MayNot => "plugin.open_closed",
                        _ => "plugin.open_unclear",
                    }
            ),
            OnlyOurs.Way.NotThere when At(path) == Look.Link => new(path, "plugin.open_nowhere"),
            _ => null,
        };
    }

    /// <summary>Whether a link leads to the place that others can change.</summary>
    internal bool IsByLink => Why == "plugin.open_link";

    /// <summary>null: we have only the words of Why.</summary>
    [JsonInclude]
    internal OpenPlace? Place { get; init; }

    /// <summary>For one that was read again. The words that it names have to be ours.</summary>
    internal bool IsWhole() =>
        Path is not null && Why is not null && Wording.All.ContainsKey(Why) && Place?.IsWhole() != false;

    /// <summary>What we saw, and what would help. It goes on after a colon.</summary>
    /// <param name="print">How a name or a path is written where this goes.</param>
    internal string InWords(Func<string, string> print) =>
        Place is null ? Wording.Say(Why) + "." : $"{Place.Saw(IsByLink, print)}. {Place.Way()}";

    /// <summary>Only what we saw, in the middle of a sentence.</summary>
    internal string Saw(Func<string, string> print) => Place is null ? Wording.Say(Why) : Place.Saw(IsByLink, print);

    private static Look At(string path)
    {
        try
        {
            return File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint) ? Look.Link : Look.There;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return Look.NotThere;
        }
        catch (UnauthorizedAccessException)
        {
            return Look.MayNot;
        }
        catch (IOException)
        {
            return Look.Unclear;
        }
    }
}

/// <summary>The one place on the way that others could change, and who they are.</summary>
/// <param name="IsEnd">It is what the path leads to, and no folder above that.</param>
/// <param name="Who">The account or the group. Empty when it is everybody.</param>
/// <param name="Command">What makes it root's. Only for one file that we wrote ourselves. null: there is no command that cannot do harm. No file keeps it: a person would paste what stands there.</param>
internal sealed partial record OpenPlace(
    string At,
    bool IsEnd,
    OnlyOurs.Changer By,
    string Who,
    bool AsRoot,
    [property: JsonIgnore] string? Command
)
{
    [JsonInclude]
    internal OpenKind Kind { get; init; }

    /// <summary>The page of ours that says how to get it anew. null: there is none.</summary>
    [JsonInclude]
    internal string? Page { get; init; }

    /// <summary>A folder for everybody, like /tmp. Nobody is told to close it: others need it as it is.</summary>
    [JsonInclude]
    internal bool IsForAll { get; init; }

    /// <summary>It belongs to an account that this system does not have. No command in here can change that.</summary>
    [JsonInclude]
    internal bool IsOfNoAccountHere { get; init; }

    /// <summary>For one that was read again. The page stands in a sentence of ours, so it has to look like one of ours.</summary>
    internal bool IsWhole() => At is not null && Who is not null && (Page is null || OurPage().IsMatch(Page));

    [GeneratedRegex(@"\Adocs/[a-z-]{1,40}\.md\z", RegexOptions.CultureInvariant, 250)]
    private static partial Regex OurPage();

    /// <summary>
    /// Looks once more, for the words only. null: by now it is another picture, and nobody can say what it was.
    /// Here, and nowhere else, it is decided whether a command may be offered. For a program there is none: somebody else
    /// could have changed it, and with a new owner it would be started all the same. What we wrote ourselves is only read,
    /// and whoever loses it with the command must lose no more than the right to change it.
    /// </summary>
    internal static OpenPlace? Of(
        string path,
        string at,
        Func<string, FileStat.Facts?> look,
        Accounts accounts,
        uint we,
        OpenKind kind = OpenKind.Named
    )
    {
        if (look(at) is not { } facts || OnlyOurs.By(facts, accounts, we) is var by && by == OnlyOurs.Changer.Nobody)
        {
            return null;
        }

        var isOfNoAccountHere = by == OnlyOurs.Changer.Owner && accounts.IsOfNobodyHere(facts.Uid);
        var who =
            by == OnlyOurs.Changer.Owner ? accounts.User(facts.Uid)
            : by == OnlyOurs.Changer.Group ? accounts.Group(facts.Gid)
            : "";
        return new(
            at,
            // "It" is what was named, or what its link leads to. A link to its own folder is still in a folder that is open.
            path == at
                || !IsBelow(path, at) && look(path)?.Same == facts.Same,
            by,
            who,
            we == 0,
            kind == OpenKind.Ours
            && path == at // and nothing that a link leads to: that is not ours
            && by != OnlyOurs.Changer.List
            && !isOfNoAccountHere
            && FileStat.IsRegular(at)
            && facts.Names == 1
            && (by != OnlyOurs.Changer.Owner || LosesOnlyTheRightToChange(at, facts, look))
            && CanBeTyped(at)
                ? ForOneFile(at, by)
                : null
        )
        {
            Kind = kind,
            IsForAll = facts.IsFolder && facts.Mode.HasFlag(UnixFileMode.StickyBit),
            IsOfNoAccountHere = isOfNoAccountHere,
        };
    }

    /// <summary>
    /// Whether the owner of a file can go on reading it when it is not theirs any more. Where they may not enter the folder
    /// they do not even get to it now. And with a new owner the system takes the set-user-id bit away without a word.
    /// </summary>
    private static bool LosesOnlyTheRightToChange(string at, FileStat.Facts it, Func<string, FileStat.Facts?> look) =>
        (it.Mode & (UnixFileMode.SetUser | UnixFileMode.SetGroup)) == 0
        && (
            it.Mode.HasFlag(UnixFileMode.OtherRead)
            || look(Path.GetDirectoryName(at)!) is { } folder && !folder.Mode.HasFlag(UnixFileMode.OtherExecute)
        );

    internal const UnixFileMode AnyExecute =
        UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;

    internal static bool IsBelow(string path, string folder) =>
        path.StartsWith(folder.TrimEnd('/') + "/", StringComparison.Ordinal);

    /// <summary>
    /// Never for a folder: it can be the home of somebody, who could not log in any more, or be open on purpose. We cannot
    /// tell. A file with a second name stands in another folder too, and may be needed there. Only root is told.
    /// </summary>
    private static string ForOneFile(string at, OnlyOurs.Changer by) =>
        $"{(by == OnlyOurs.Changer.Owner ? "chown root:root" : "chmod go-w")} {PluginCommand.ForAShell(at)}";

    private static bool CanBeTyped(string path) =>
        path.Length <= 200
        && !path.Contains('`')
        && PlainText.OneLine(path) == path
        && Scrubber.Scrub(path).Text == path;

    /// <summary>
    /// What would help, as one sentence or more. Whoever could change a file may have done so. So neither another owner nor
    /// a copy makes it good again, only a new one from where it came from.
    /// </summary>
    internal string Way()
    {
        var home = OnlyOurs.RootsHome;
        var changed = Wording.Say("open_way.changed") + " ";
        var way =
            !AsRoot ? changed + Wording.Say("open_way.anew")
            : Kind != OpenKind.Installed && LeadsTo(home) ? Rule() + Wording.Say("open_way.root.no_place")
            : Kind == OpenKind.Lists ? Rule() + Wording.Say("open_way.root.lists")
            : IsEnd ? changed + Wording.Say("open_way.root.there")
            : Kind == OpenKind.Installed ? changed + Wording.Say("open_way.install")
            : changed + Wording.Say("open_way.root.anew");
        return (IsOfNoAccountHere ? Wording.Say("open_way.nobody_here") + " " : "")
            + way
            + (Page is null ? "" : " " + Wording.Say("open_way.page", ("page", Page)));

        static string Rule() => Wording.Say("open_way.root") + " ";
    }

    /// <summary>Whether this place is that folder or one above it. Then nothing in that folder is ours alone either.</summary>
    internal bool LeadsTo(string folder) => folder == At || IsBelow(folder, At);

    internal string Saw(bool byLink, Func<string, string> print)
    {
        var place = Wording.Say(
            (byLink, IsEnd) switch
            {
                (false, true) => "open_place.it",
                (false, false) => "open_place.above",
                (true, true) => "open_place.link",
                (true, false) => "open_place.link_above",
            },
            ("path", print(At))
        );
        return By switch
        {
            OnlyOurs.Changer.Owner => Wording.Say(
                AsRoot ? "plugin.open_owner_root" : "plugin.open_owner",
                ("place", place),
                ("who", print(Who))
            ),
            OnlyOurs.Changer.Group => Wording.Say("plugin.open_group", ("place", place), ("who", print(Who))),
            OnlyOurs.Changer.List => Wording.Say("plugin.open_list", ("place", place)),
            _ => Wording.Say("plugin.open_everybody", ("place", place)),
        };
    }
}
