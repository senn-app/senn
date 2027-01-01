using Checkup.Reach;
using Checkup.Records;

namespace Checkup.Notes;

/// <summary>
/// Two things of the cluster can have one short name, such as a Deployment and a StatefulSet that are both web/shop. Here
/// their kind tells them apart: "web/shop (StatefulSet)". All other names stay as they are. Only the view asks for it. The
/// note calls both the same.
/// </summary>
internal sealed class NamedTwice
{
    /// <summary>
    /// Those that Kubernetes itself has. They are words like ours, and the page has the same seven. Any other one comes from the ownerReferences of a pod: whoever may create a pod writes there what they want, so it is a part
    /// of the name.
    /// </summary>
    private static readonly string[] KnownKinds =
    [
        "Deployment",
        "StatefulSet",
        "DaemonSet",
        "ReplicaSet",
        "Job",
        "CronJob",
        "Pod",
    ];

    private readonly HashSet<string> _names;

    /// <summary>
    /// It goes by the map, as the page goes by the ids in the file. A service of the same name counts too, but only an app
    /// has a kind to say.
    /// </summary>
    public NamedTwice(ReachMap map) =>
        _names = [
            .. map
                .Nodes.Where(n => n.Kind is "workload" or "service")
                .DistinctBy(n => n.Id)
                .GroupBy(n => n.Name)
                .Where(same => same.Count() > 1)
                .Select(same => same.Key),
        ];

    /// <summary>There is no such name, so nothing has to be looked for.</summary>
    public bool IsNone => _names.Count == 0;

    /// <summary>For a sentence, with marks.</summary>
    public string Marked(Node n) =>
        Kind(n) is { } kind ? Marked(n.Name, kind)
        : n.Kind == "process" ? Marks.Program(n.Name)
        : Marks.Of(n.Name);

    /// <summary>For a sentence, with marks.</summary>
    public string Marked(FindingRecord r) =>
        Kind(r) is { } kind ? Marked(r.Resources[0].Name, kind) : Marks.Of(r.Resources[0].Name);

    /// <summary>Where the whole text is a name.</summary>
    public string InOneText(Node n) => Kind(n) is { } kind ? $"{n.Name} ({kind})" : n.Name;

    /// <summary>The title of a finding, with the kind behind the name of what it is about.</summary>
    /// <param name="title">With marks.</param>
    public string InTitle(string title, FindingRecord r)
    {
        if (Kind(r) is not { } kind)
        {
            return title;
        }

        var name = r.Resources[0].Name;
        if (Marks.IsMixed(title))
        {
            return WithKind(Marks.Plain(title, its => its), name, kind);
        }

        // The rules write "web/shop", and "web/shop (nginx)" for a container of it.
        var ofContainer = name + " (";
        return Marks.Each(title, its =>
            its == name ? Marked(name, kind)
            : its.StartsWith(ofContainer, StringComparison.Ordinal) && its.EndsWith(')')
                ? $"{Marked(name, kind)} ({Marks.Of(its[ofContainer.Length..^1])})"
            : Marks.Of(its)
        );
    }

    /// <summary>A title in which we cannot tell where the names are. The first thing that reads like this one is it.</summary>
    private static string WithKind(string title, string name, string kind)
    {
        for (
            var at = title.IndexOf(name, StringComparison.Ordinal);
            at >= 0;
            at = title.IndexOf(name, at + 1, StringComparison.Ordinal)
        )
        {
            var end = at + name.Length;
            if ((at == 0 || title[at - 1] == ' ') && (end == title.Length || title[end] == ' '))
            {
                return Marks.Mixed($"{title[..end]} ({kind}){title[end..]}");
            }
        }

        return Marks.Mixed(title);
    }

    private static string Marked(string name, string kind) =>
        KnownKinds.Contains(kind) ? $"{Marks.Of(name)} ({kind})" : Marks.Of($"{name} ({kind})");

    private string? Kind(Node n) => _names.Contains(n.Name) ? KindOf(n) : null;

    private string? Kind(FindingRecord r) => _names.Contains(r.Resources[0].Name) ? KindOf(r) : null;

    private static string? KindOf(Node n) => n.Kind == "workload" ? KindIn(n.Id[(n.Kind.Length + 1)..], n.Name) : null;

    /// <summary>A finding about one container has the name of that behind the name of the app.</summary>
    private static string? KindOf(FindingRecord r) =>
        r.Resources[0] is { Type: "workload", Uid: var subject, Name: var name }
            ? (subject.LastIndexOf('/') is > 0 and var last ? KindIn(subject[..last], name) : null)
                ?? KindIn(subject, name)
            : null;

    /// <summary>"web/StatefulSet/shop" of "web/shop". A kind that somebody made up can have a slash in it.</summary>
    private static string? KindIn(string subject, string name)
    {
        if (name.IndexOf('/') is not (> 0 and var at))
        {
            return null;
        }

        var (space, app) = (name[..(at + 1)], name[at..]);
        return
            subject.Length > space.Length + app.Length
            && subject.StartsWith(space, StringComparison.Ordinal)
            && subject.EndsWith(app, StringComparison.Ordinal)
            ? subject[space.Length..^app.Length]
            : null;
    }
}
