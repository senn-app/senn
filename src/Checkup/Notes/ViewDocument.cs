using System.Text.Json;
using System.Text.Json.Serialization;

namespace Checkup.Notes;

// The whole file that senn view prints. schema/view.v0.schema.json says what each field means, and which may be left out.
// The fields stand in the order of portal/src/format.ts. A test holds them to it.

internal sealed record ViewDocument(
    string Format,
    string Server,
    ViewVisit Visit,
    IReadOnlyList<ViewFinding> Questions,
    IReadOnlyList<ViewFinding> Everything,
    IReadOnlyList<ViewChange> ChangedWithoutQuestion,
    IReadOnlyList<string> Answers,
    int LeftOut,
    IReadOnlyList<ViewTile> Tiles,
    ViewReachPart Reach,
    IReadOnlyList<Sentence> CouldNotSee,
    IReadOnlyList<Sentence> SeenInPart
);

internal sealed record ViewVisit(string At, Sentence Sentence, Sentence? Partly, ViewBaseline? ComparedWith);

internal sealed record ViewBaseline(string Kind, string At);

/// <summary>A port or a site that is new or has another program behind it, and raises no question.</summary>
internal sealed record ViewChange(Sentence Says, IReadOnlyList<string> Rows);

/// <summary>One finding, or all containers of one image that has known holes.</summary>
internal sealed record ViewFinding(
    [property: JsonPropertyOrder(-2)] string Id,
    string Rule,
    string Kind,
    string Decides,
    [property: JsonPropertyOrder(2)] IReadOnlyList<Sentence> Says,
    [property: JsonPropertyOrder(4)] Sentence? NotChecked
)
{
    [JsonPropertyOrder(1)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Item { get; init; }

    [JsonPropertyOrder(3)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Sentence? WhyHere { get; init; }

    [JsonPropertyOrder(3)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Severity { get; init; }

    [JsonPropertyOrder(3)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ViewFindingReach? Reach { get; init; }

    [JsonPropertyOrder(3)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? WhatToDo { get; init; }

    [JsonPropertyOrder(-1)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Rows { get; init; }

    /// <summary>One of the two words below. null: it was there before, or there is nothing to compare with.</summary>
    [JsonPropertyOrder(5)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Since { get; init; }

    [JsonPropertyOrder(5)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ViewPart>? Each { get; init; }

    [JsonPropertyOrder(-1)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Sentence? Until { get; init; }

    [JsonPropertyOrder(-1)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ViewAnswer? Answer { get; init; }

    [JsonPropertyOrder(5)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ViewEarlierAnswer? EarlierAnswer { get; init; }

    [JsonPropertyOrder(-1)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ViewLater? Later { get; init; }

    public const string New = "new",
        Gone = "gone";

    /// <summary>How bad it is, from 1 to 5. One that is gone has no severity in the file, and still goes by this when not all fit.</summary>
    [JsonIgnore]
    public int Rating { get; init; }

    /// <summary>It is new or gone, or nobody could check it again.</summary>
    [JsonIgnore]
    public bool HasChanged => Since is not null || NotChecked is not null;

    /// <summary>It has an answer that holds, or one of its containers has.</summary>
    [JsonIgnore]
    public bool IsAnswered => Answer is not null || Each?.Any(p => p.Answer is not null) == true;
}

internal sealed record ViewPart(string Id, [property: JsonPropertyOrder(1)] string Name, IReadOnlyList<string> Rows)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Sentence? Until { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ViewAnswer? Answer { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ViewLater? Later { get; init; }
}

internal sealed record ViewFindingReach(string Group, IReadOnlyList<Sentence> RestsOn, IReadOnlyList<Sentence> NotRead);

internal sealed record ViewAnswer(
    string Says,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Why,
    string At
);

internal sealed record ViewEarlierAnswer(
    string Says,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Why,
    string At,
    Sentence Changed,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Then
);

/// <param name="Answer">null: the answer was taken back.</param>
internal sealed record ViewLater(string At, ViewAnswer? Answer);

/// <summary>
/// A number of the page and the findings behind it. The one of the changes has three numbers in the place of one. A number
/// that is null is not known: we did not look at all where this could be, or there is nothing to compare with. So not even
/// 0 is true.
/// </summary>
internal sealed record ViewTile(
    [property: JsonPropertyOrder(-2)] string Key,
    IReadOnlyList<string> LeadsTo,
    int NotChecked,
    Sentence? CouldNotSee
)
{
    [JsonIgnore]
    public int? Count { get; init; }

    [JsonIgnore]
    public int? New { get; init; }

    [JsonIgnore]
    public int? Gone { get; init; }

    [JsonIgnore]
    public int? WithoutQuestion { get; init; }

    [JsonPropertyName("count"), JsonPropertyOrder(-1)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ViewNumber? CountInFile => Key == SinceLastVisit ? null : new(Count);

    [JsonPropertyName("new"), JsonPropertyOrder(-1)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ViewNumber? NewInFile => Key == SinceLastVisit ? new(New) : null;

    [JsonPropertyName("gone"), JsonPropertyOrder(-1)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ViewNumber? GoneInFile => Key == SinceLastVisit ? new(Gone) : null;

    [JsonPropertyName("without_question"), JsonPropertyOrder(-1)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ViewNumber? WithoutQuestionInFile => Key == SinceLastVisit ? new(WithoutQuestion) : null;

    public const string OpenQuestions = "open_questions",
        Holes = "known_holes",
        NotSeen = "could_not_see",
        Answered = "answered",
        SinceLastVisit = "since_last_visit";
}

/// <summary>A number that stands in the file also when we do not know it. Then it is null there, and not left out.</summary>
[JsonConverter(typeof(ViewNumberJson))]
internal readonly record struct ViewNumber(int? Value);

internal sealed class ViewNumberJson : JsonConverter<ViewNumber>
{
    public override ViewNumber Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
        throw new NotSupportedException("We only write views.");

    public override void Write(Utf8JsonWriter writer, ViewNumber value, JsonSerializerOptions options)
    {
        if (value.Value is { } number)
        {
            writer.WriteNumberValue(number);
        }
        else
        {
            writer.WriteNullValue();
        }
    }
}
