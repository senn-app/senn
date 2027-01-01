using System.Text;
using Checkup.Run;

namespace Checkup.Tests.Support;

internal static class Fixture
{
    public static string PathOf(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    /// <summary>The marks {canary0} to {canary4} and {plain} stand for the made-up secrets, so no fixture holds one itself.</summary>
    public static string Text(string name)
    {
        var text = File.ReadAllText(PathOf(name), Encoding.UTF8);
        for (var i = 0; i < Canary.Values.Length; i++)
        {
            text = text.Replace($"{{canary{i}}}", Canary.Values[i].Replace("\n", "\\n"));
        }

        return text.Replace("{plain}", Canary.Plain);
    }
}

internal static class Fake
{
    public static FakeRunner With(string id, string fixture) => new FakeRunner([]).With(id, fixture);

    public static FakeRunner With(string id, RunResult result) => new FakeRunner([]).With(id, result);

    public static FakeRunner With(this FakeRunner runner, string id, string fixture) =>
        runner.With(id, FakeRunner.Result(RunOutcome.Ok, Fixture.Text(fixture)));
}
