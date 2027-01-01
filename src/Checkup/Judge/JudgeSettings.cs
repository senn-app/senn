using System.Text.Json.Serialization;
using Checkup.Run;

namespace Checkup.Judge;

/// <summary>What "judge use" saved. While there is no such file, nobody is asked.</summary>
/// <param name="KeyEnv">The name of a variable, never what is in it.</param>
public sealed record JudgeSettings(
    string Adapter,
    string? Program,
    string? Model,
    string? KeyEnv,
    int LimitSeconds,
    int MaxCalls
)
{
    public const int DefaultLimit = 120,
        ShortestLimit = 30,
        LongestLimit = 600,
        DefaultCalls = 4,
        MostCalls = 50;

    /// <summary>These three are for HttpJudge.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Url { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Mode { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ExtraBody { get; init; }

    /// <summary>In plain words what is wrong with them, or null. Whether the program is there is looked at before each call.</summary>
    internal string? Problem() =>
        Adapter is null || !Judges.Known.Contains(Adapter) ? $"We know these: {string.Join(", ", Judges.Known)}."
        : Adapter != HttpJudge.Id && string.IsNullOrEmpty(Program) ? "No program is named."
        : LimitSeconds is < ShortestLimit or > LongestLimit
            ? $"The limit must be {ShortestLimit} to {LongestLimit} seconds."
        : MaxCalls is < 1 or > MostCalls ? $"The number of calls must be 1 to {MostCalls}."
        : JudgeCheck.Model(Model) is { } noModel ? $"{Model}: {noModel}."
        : JudgeCheck.KeyEnv(JudgeTable.All.GetValueOrDefault(Adapter), KeyEnv) is { } noKey ? $"{KeyEnv}: {noKey}."
        : Adapter == HttpJudge.Id ? HttpJudge.Problem(this)
        : null;
}

internal static class Judges
{
    public static IEnumerable<string> Known => JudgeTable.All.Keys.Append(HttpJudge.Id).Order(StringComparer.Ordinal);

    /// <summary>In plain words why the program cannot be started now, or null. An address has no program.</summary>
    public static string? CannotStart(JudgeSettings s) =>
        JudgeTable.All.TryGetValue(s.Adapter, out var program) ? JudgeCheck.Path(program, s.Program!) : null;

    /// <summary>In plain words why the address cannot be asked from here, or null. A program has no address.</summary>
    public static string? CannotAsk(JudgeSettings s) =>
        s.Adapter == HttpJudge.Id ? Outside.Door.CannotAsk(HttpJudge.AddressOf(s)) : null;

    /// <summary>The one place where settings become something that can be asked.</summary>
    public static IJudge From(JudgeSettings s, Stream trail, IWorkFolders folders) =>
        s.Adapter == HttpJudge.Id
            ? HttpJudge.From(s, trail)
            : new ProgramJudge(
                Runner.ForJudge(trail, folders),
                JudgeTable.All[s.Adapter],
                new JudgeCall(s.Program!, s.Model, s.KeyEnv, TimeSpan.FromSeconds(s.LimitSeconds))
            );
}
