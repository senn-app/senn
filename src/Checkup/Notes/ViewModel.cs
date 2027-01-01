using System.Text;
using System.Text.Json.Serialization;
using Checkup.Crypto;
using Checkup.Redact;

namespace Checkup.Notes;

// What senn view prints: schema/view.v0.schema.json says what each field means.

/// <param name="Titles">One or more, in the order of the note, and none of them twice.</param>
internal sealed record ViewGroup(
    string Key,
    IReadOnlyList<Sentence> Titles,
    Sentence? CouldNotSee,
    IReadOnlyList<Sentence> NotRead,
    IReadOnlyList<ViewRow> Rows
);

internal sealed record ViewReachPart(IReadOnlyList<ViewGroup> Groups, IReadOnlyList<Sentence> Below);

/// <param name="Title">Under which of the titles of its group it stands, counted from 0.</param>
internal sealed record ViewRow(
    string Id,
    int Title,
    string What,
    ViewPort? Port,
    Sentence? Address,
    IReadOnlyList<string> LeadsTo,
    IReadOnlyList<Sentence> RestsOn,
    IReadOnlyList<Sentence> NotRead,
    [property: JsonPropertyName("known_holes")] ViewHoles? Holes,
    [property: JsonPropertyName("known_holes_not_checked")] Sentence? HolesNotChecked
)
{
    /// <summary>What we do not know about where it leads, or that nothing is there. null: there is nothing to say.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<Sentence>? AboutTargets { get; init; }
}

internal sealed record ViewPort(int Number, string Protocol);

internal sealed record ViewHoles(int Critical, int High);

/// <summary>
/// The ids of the map as the file has them: the same one in every place, and never one for two things. Two that differ
/// only in what we take out for safety stay two: otherwise a container could take the place of another one. A very long
/// name in it is cut, and a hash of the whole name tells two such names apart.
/// </summary>
internal sealed class ThingIds
{
    private readonly Dictionary<string, string> _of = [];
    private readonly HashSet<string> _taken = [];

    /// <summary>Two are enough for every name we know.</summary>
    private const int MostRounds = 5;

    private const string OfAnApp = "workload:";

    /// <summary>
    /// In signs, and no name that Kubernetes or DNS allows is as long. A short form has one sign more than that. So a name
    /// that somebody writes like the short form of another one is shortened too, and gets a hash of its own.
    /// </summary>
    private const int LongestName = 400,
        KeptOfALongOne = 365;

    /// <summary>32 signs of the hash. In one run they would look like a secret to the scrubber.</summary>
    private const int HashParts = 4,
        HashPart = 8;

    /// <param name="map">
    /// Each id there is. One that has nothing to take out keeps its own, whoever is asked for first. So no secret gets the
    /// id of a thing that is really called "[removed] (2)".
    /// </param>
    public ThingIds(IEnumerable<string> map)
    {
        foreach (var id in map.Where(id => Clean(id) == id && _taken.Add(id)))
        {
            _of.Add(id, id);
        }
    }

    public string Of(string id)
    {
        if (_of.TryGetValue(id, out var known))
        {
            return known;
        }

        var clean = Clean(id);
        var one = clean;
        for (var n = 2; !_taken.Add(one); n++)
        {
            one = $"{clean} ({n})";
        }

        return _of[id] = one;
    }

    /// <summary>As the file has it.</summary>
    private static string Clean(string id)
    {
        var clean = WithoutSecret(id);
        var shorter = Shortened(clean);
        return shorter == clean ? clean : WithoutSecret(shorter);
    }

    /// <summary>
    /// The namespace, the kind and the name of an app each by itself: the page reads them out of the id. A kind that
    /// somebody made up can have a slash in it.
    /// </summary>
    /// <param name="id">Without a secret.</param>
    private static string Shortened(string id)
    {
        var name = id.IndexOf(':') + 1;
        var (first, last) = (id.IndexOf('/', name), id.LastIndexOf('/'));
        return id.StartsWith(OfAnApp, StringComparison.Ordinal) && first < last
            ? $"{id[..name]}{Short(id[name..first])}/{Short(id[(first + 1)..last])}/{Short(id[(last + 1)..])}"
            : id[..name] + Short(id[name..]);
    }

    /// <summary>
    /// The first signs of a long name, and a hash of all of it. The secret has to be out before: with a hash of the real
    /// name somebody could try out what the secret is. The page knows a short form by its exact shape, so it is part of
    /// the format and always has the same length.
    /// </summary>
    private static string Short(string name)
    {
        var (signs, kept) = (0, 0);
        foreach (var sign in name.EnumerateRunes())
        {
            kept += signs < KeptOfALongOne ? sign.Utf16SequenceLength : 0;
            signs++;
        }

        if (signs <= LongestName)
        {
            return name;
        }

        var hash = Convert.ToHexStringLower(Sha256.Hash(Encoding.UTF8.GetBytes(name)));
        var parts = Enumerable.Range(0, HashParts).Select(i => hash.Substring(i * HashPart, HashPart));
        // Where our own mark for a secret would be cut in half, it goes as a whole, and "…" fills its place.
        var start = Scrubber.Cut(name, kept + 1);
        var missing = KeptOfALongOne + 1 - start.EnumerateRunes().Count();
        return start + new string('…', missing) + string.Join('-', parts);
    }

    /// <summary>
    /// The name by itself, because the kind before it can hide a secret from us: 40 signs after a colon can be a commit.
    /// Then all of it, as every text is cleaned on its way out. So nothing changes there, and two ids stay two.
    /// </summary>
    private static string WithoutSecret(string id)
    {
        var name = id.IndexOf(':') + 1;
        var clean = id[..name] + PlainText.Clean(id[name..]);
        for (var i = 0; i < MostRounds; i++)
        {
            var again = PlainText.Clean(clean);
            if (again == clean)
            {
                return clean;
            }

            clean = again;
        }

        return id[..name] + Scrubber.Mark; // whoever chose that name does not get to keep us busy
    }
}
