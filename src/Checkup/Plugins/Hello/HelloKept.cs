using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Checkup.Json;

namespace Checkup.Plugins.Hello;

/// <summary>All that we take from an answer: three numbers, and whether something newer than what asked fixes a security bug.</summary>
public sealed partial record HelloAnswer(string Newest, bool Security)
{
    /// <summary>null: these are not three numbers. Whoever prints a version prints it from this, and never the text.</summary>
    internal static Version? Numbers(string? text)
    {
        if (text is null || Three().Match(text) is not { Success: true } it)
        {
            return null;
        }

        int Part(int i) => int.Parse(it.Groups[i].ValueSpan, CultureInfo.InvariantCulture);
        return new Version(Part(1), Part(2), Part(3));
    }

    [GeneratedRegex(
        @"\A(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})\z",
        RegexOptions.CultureInvariant
    )]
    private static partial Regex Three();
}

/// <summary>What hello.json holds, and when we may ask by it. Two days and the last answer, and nothing that tells one server from another.</summary>
/// <param name="Since">The day of the first note with the notice in it. The age counts from here.</param>
/// <param name="Asked">The day we last asked. null: never.</param>
public sealed record HelloKept(DateOnly Since, DateOnly? Asked)
{
    /// <summary>What the last answer said that we could use. null: there was none yet.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public HelloAnswer? Answer { get; init; }

    /// <summary>No Senn did this before. A clock that says so is wrong, and so is a file.</summary>
    private static readonly DateOnly Began = new(2026, 12, 1);

    internal static bool IsPossible(DateOnly today) => today >= Began;

    /// <summary>null: it says nothing that we can use.</summary>
    internal static HelloKept? From(byte[] file)
    {
        try
        {
            return
                JsonSerializer.Deserialize(file, CheckupJson.Default.HelloKept) is { } it
                && it.Since >= Began
                && (it.Asked is null || it.Asked >= it.Since)
                && (it.Answer is null || HelloAnswer.Numbers(it.Answer.Newest) is not null)
                ? it
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal byte[] ToFile() => JsonSerializer.SerializeToUtf8Bytes(this, CheckupJson.Default.HelloKept);

    /// <summary>Not in the week of the notice, and not twice in one week. A day that is still to come is a doubt, and then we ask nobody.</summary>
    internal bool MayAsk(DateOnly today) => IsPossible(today) && Monday(Asked ?? Since) < Monday(today);

    /// <summary>1: up to 4 weeks, 2: up to 12, 3: up to 52, 4: longer.</summary>
    internal int Age(DateOnly today) =>
        (today.DayNumber - Since.DayNumber) switch
        {
            <= 4 * 7 => 1,
            <= 12 * 7 => 2,
            <= 52 * 7 => 3,
            _ => 4,
        };

    private static DateOnly Monday(DateOnly day) => day.AddDays(-(((int)day.DayOfWeek + 6) % 7));
}
