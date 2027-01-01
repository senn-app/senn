using Checkup.Plugins;

namespace Checkup.Tests.Support;

/// <summary>One command of Senn as it was typed, on a server where nothing is found.</summary>
internal static class Command
{
    internal sealed record Said(int Code, string Out, string Errors);

    /// <param name="data">The data folder, unless the arguments name one.</param>
    public static async Task<Said> Senn(string data, IReadOnlyList<Plugin> plugins, params string[] args)
    {
        var (output, errors) = (new StringWriter(), new StringWriter());
        var code = await Program.RunAsync(
            args.Contains("--data") ? args : [.. args, "--data", data],
            output,
            errors,
            (_, _) => new FakeRunner([]),
            new FixedClock(FixedClock.Now),
            [],
            TestContext.Current.CancellationToken,
            plugins: plugins
        );
        return new Said(code, output.ToString(), errors.ToString());
    }
}
