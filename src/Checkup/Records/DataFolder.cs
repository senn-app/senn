using Checkup.Notes;
using Checkup.Plugins;
using Checkup.Probes;
using Checkup.Redact;
using Checkup.Run;

namespace Checkup.Records;

/// <summary>Asked by every command that has a data folder, before it reads or writes anything there. See Program.</summary>
internal static class DataFolder
{
    /// <summary>As somebody typed it behind --data, without a slash at the end: with one, the folder would count as one above it.</summary>
    internal static string Typed(string path) => path.TrimEnd('/') is { Length: > 0 } folder ? folder : path[..1];

    internal static string RootsOwn => OnlyOurs.RootsHome + "/.local/state/" + Brand.Name;

    /// <summary>
    /// Root uses it only when no other account can change it: else what stands in there could hide a finding, and what we
    /// write could end somewhere else. When it is not there yet, that goes for the nearest folder above it, where it will be
    /// made. For a normal user it is no reason: a home folder open to their own group is common.
    /// </summary>
    /// <param name="saysWhatIsThere">The command tells what it finds in the folder. It must not take "I may not look" for "there is nothing".</param>
    /// <returns>One line for the error output. null: go on.</returns>
    public static string? Refusal(string folder, bool saysWhatIsThere)
    {
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (FileStat.IsFolder(folder) == false)
        {
            return Shut.After(Wording.Say("data.no_folder", ("path", PlainText.OneLine(folder))), folder);
        }

        var accounts = OnlyOurs.ForATest.Value?.Accounts ?? Accounts.Read("/", []);
        return OnlyOurs.AsRoot && NotRoots(folder, accounts).FirstOrDefault() is { } open
                ? Wording.Say(
                    "data.not_roots",
                    ("path", PlainText.OneLine(open.Path)),
                    ("why", open.Saw(PlainText.OneLine)),
                    ("way", WayOut(folder, open, accounts))
                )
            : saysWhatIsThere && !CanLookInside(folder)
                ? Shut.After(Wording.Say("data.closed", ("path", PlainText.OneLine(folder))), folder)
            : null;
    }

    /// <summary>What would help. A folder is named only after we looked at it: root's own can be somebody else's too.</summary>
    private static string WayOut(string folder, OpenPath open, Accounts accounts)
    {
        static bool LeavesNoPlace(OpenPath open) => open.Place?.LeadsTo(OnlyOurs.RootsHome) == true;
        if (LeavesNoPlace(open))
        {
            return Wording.Say("open_way.root.no_place");
        }

        if (open.Path != folder && open.IsByLink)
        {
            return Wording.Say("data.way_link"); // where it leads can be /tmp, and nobody is to close that
        }

        if (open.Path != folder && open.Place is { } place)
        {
            var all = NotRoots(folder, accounts).ToList();
            if (all.Any(o => o.Place?.IsForAll == true))
            {
                return Wording.Say("data.way_other"); // as with /var, where our "tmp" is the one of the system
            }

            var count = all.Select(o => o.Place?.At ?? o.Path).Distinct().Count();
            return count > 1
                ? Wording.Say("data.way_trust.several", ("count", NoteRenderer.Number(count)))
                : Wording.Say(
                    "data.way_trust",
                    (
                        "how",
                        place.Command is not { } command
                            ? Wording.Say("data.trust.see")
                            : Wording.Say(
                                place.By == OnlyOurs.Changer.Owner ? "data.trust.owner" : "data.trust.write",
                                ("command", $"`{command}`")
                            )
                    )
                );
        }

        var own = RootsOwn;
        return folder == own ? Wording.Say("data.way_other")
            : NotRoots(own, accounts).FirstOrDefault() is not { } notOurs ? Wording.Say("data.way_own", ("own", own))
            : Wording.Say(
                "data.way_own_not",
                ("why", notOurs.Saw(PlainText.OneLine)),
                ("way", Wording.Say(LeavesNoPlace(notOurs) ? "open_way.root.no_place" : "data.way_other"))
            );
    }

    /// <summary>What is not root's alone: the folder, and all that is ours in it. A closed folder can still hold something of another account.</summary>
    private static IEnumerable<OpenPath> NotRoots(string folder, Accounts accounts)
    {
        var ours = RecordStore.KnownNames.Select(name => Path.Combine(folder, name)).ToList();
        return ours.Concat(ours.SelectMany(Below).Where(path => !IsRoots(path, accounts)))
            .Select(path => OpenPath.Of(path, AtRest(path, accounts), accounts: accounts, kind: OpenKind.Ours))
            .Prepend(OpenPath.Of(folder, OnlyOurs.Walk(folder, accounts), accounts: accounts))
            .OfType<OpenPath>();
    }

    /// <summary>
    /// Another command of ours can put a new file in the place of the old one just when we look, and then we could not tell what
    /// we saw. So we look again. What anybody else can change is said at the first look.
    /// </summary>
    private static OnlyOurs.Way AtRest(string path, Accounts accounts)
    {
        const int looks = 5;
        var way = OnlyOurs.Walk(path, accounts);
        for (var i = 1; i < looks && way is OnlyOurs.Way.Unclear; i++)
        {
            way = OnlyOurs.Walk(path, accounts);
        }

        return way;
    }

    /// <summary>
    /// One look, because there can be thousands of files and the folders above them were walked already. What fails it is
    /// walked too, and so is every link: it can lead into a folder that is not root's.
    /// </summary>
    private static bool IsRoots(string path, Accounts accounts) =>
        new FileInfo(path).LinkTarget is null
        && (OnlyOurs.ForATest.Value?.Look ?? FileStat.Behind)(path) is { HasList: not null } it
        && OnlyOurs.By(it, accounts, we: 0) == OnlyOurs.Changer.Nobody;

    /// <summary>All that is below a folder, through no link. Another run of ours can take a folder away meanwhile.</summary>
    private static IEnumerable<string> Below(string folder)
    {
        var left = new Stack<string>([folder]);
        while (left.TryPop(out var next))
        {
            if (new DirectoryInfo(next) is not { Exists: true, LinkTarget: null })
            {
                continue;
            }

            string[] inside;
            try
            {
                inside = Directory.GetFileSystemEntries(next);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                continue; // gone, or shut to root too as on some network disks. Then no command reads it either.
            }

            foreach (var path in inside)
            {
                yield return path;
                left.Push(path);
            }
        }
    }

    /// <summary>The nearest folder that is there: this one, or the one that it would be made in.</summary>
    internal static string Nearest(string folder)
    {
        while (!Path.Exists(folder) && Path.GetDirectoryName(folder) is { } above)
        {
            folder = above;
        }

        return folder;
    }

    /// <summary>Whether we can see what is in the folder. Otherwise "there is nothing" only means that we do not see it.</summary>
    internal static bool CanLookInside(string folder) =>
        FileStat.TryGet(Nearest(folder) + "/.", out _, out _, out _, out _); // only who may enter it finds this
}
