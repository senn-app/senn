using System.Collections.Frozen;
using Checkup.Judge;

namespace Checkup.Run;

/// <summary>What keeps a model from doing anything. NoTools: the program takes every tool away, and says so before it answers.</summary>
public enum TrustClass
{
    NoTools,
}

/// <summary>How the program hands its answer over.</summary>
public enum AnswerShape
{
    ClaudeEnvelope,
}

/// <summary>A program that can be asked for a second opinion.</summary>
/// <param name="Program">The file name its path must end in.</param>
/// <param name="ModelArgv">Added when a model is named. "{model}" is the only placeholder, and always a whole argument.</param>
/// <param name="FirstLine">Whether the first line it prints says what we ask for. If not, it is stopped at once.</param>
public sealed record JudgeProgram(
    string Id,
    string Program,
    string[] Argv,
    string[] ModelArgv,
    IReadOnlyDictionary<string, string> FixedEnv,
    TrustClass Trust,
    AnswerShape Shape,
    Func<ReadOnlyMemory<byte>, bool> FirstLine
);

/// <summary>
/// Every program a second opinion can start. As in CommandTable, no flag, setting or environment variable adds one.
/// What was seen of each is in docs/adapters/.
/// </summary>
public static class JudgeTable
{
    public const string ModelPlaceholder = "{model}";

    public static FrozenDictionary<string, JudgeProgram> All { get; } =
        new[]
        {
            new JudgeProgram(
                "claude",
                "claude",
                [
                    "-p",
                    JudgePrompt.Request,
                    "--restricted",
                    "--tools",
                    "",
                    "--strict-mcp-config",
                    "--disallowedTools",
                    "mcp__*",
                    "--disable-slash-commands",
                    "--no-session-persistence",
                    "--output-format",
                    "stream-json",
                    "--verbose",
                    "--system-prompt",
                    JudgePrompt.Policy,
                    "--json-schema",
                    JudgePrompt.Schema,
                ],
                ["--model", ModelPlaceholder],
                new Dictionary<string, string>
                {
                    ["DISABLE_AUTOUPDATER"] = "1",
                    ["CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC"] = "1",
                    ["CLAUDE_CODE_SKIP_PROMPT_HISTORY"] = "1",
                },
                TrustClass.NoTools,
                AnswerShape.ClaudeEnvelope,
                line => ClaudeStart.Read(line) is { IsRight: true }
            ),
        }.ToFrozenDictionary(p => p.Id);
}
