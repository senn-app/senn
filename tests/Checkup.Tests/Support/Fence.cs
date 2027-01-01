using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using Checkup.Run;
using Checkup.Tests.Support;
using Xunit.v3;

[assembly: Fenced]

namespace Checkup.Tests.Support;

/// <summary>
/// Our tests send real signals, and other programs run on the same machine. Everything this test run starts carries a mark in its
/// environment, and what does not carry it gets no signal, whatever the rule in Strays says. It is on before the first
/// test, in this process and in every Senn that a test starts. No test has to think of it.
/// </summary>
internal static class Fence
{
    public const string Name = "SENN_TEST_RUN";

    /// <summary>A folder of this run, whose name is random. A refusal is a file in it with the name of the test.</summary>
    public static string Run { get; private set; } = "";
    private const string TestName = "SENN_TEST_ID";

    [ModuleInitializer]
    internal static void Up()
    {
        if (Environment.GetEnvironmentVariable(Name) is { } ofThisRun)
        {
            Run = ofThisRun; // we are in a Senn that a test started
        }
        else
        {
            Run = Directory.CreateTempSubdirectory("senn-test-").FullName;
            Environment.SetEnvironmentVariable(Name, Run); // and what we start gets it from us
            AppDomain.CurrentDomain.ProcessExit += (_, _) => Directory.Delete(Run, recursive: true);
        }
        Strays.Fence = MayBeEnded;
    }

    public static string Test => Environment.GetEnvironmentVariable(TestName) ?? OfXunit();

    /// <summary>A method of its own, because a Senn that a test started has no xunit beside it.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string OfXunit() => TestContext.Current.Test?.UniqueID ?? "nobody";

    public static bool IsMarked(byte[] environment) =>
        ("\0" + Encoding.UTF8.GetString(environment)).Contains($"\0{Name}={Run}\0", StringComparison.Ordinal);

    private static bool MayBeEnded(int id, byte[] environment)
    {
        if (IsMarked(environment))
        {
            return true;
        }

        File.AppendAllText(
            Path.Combine(Run, Test),
            $"process {id} was to be ended, and this test run did not start it\n"
        );
        return false;
    }

    /// <summary>What was refused in this test, and forgets it.</summary>
    public static string Refused(string test)
    {
        var said = new StringBuilder();
        foreach (var file in new[] { test, "nobody" }.Select(n => Path.Combine(Run, n)).Where(File.Exists))
        {
            said.Append(File.ReadAllText(file));
            if (Path.GetFileName(file) == test)
            {
                File.Delete(file);
            }
        }
        return said.ToString();
    }

    /// <summary>What a Senn of its own needs, so that the fence stands there too.</summary>
    public static (string[] Args, Dictionary<string, string> Environment) ForAnotherSenn()
    {
        var senn = typeof(Program).Assembly.Location;
        var config = Path.Combine(Run, "senn.runtimeconfig.json");
        lock (Name)
        {
            // Our build has hooks switched off, as the published program has none.
            if (!File.Exists(config))
            {
                File.WriteAllText(
                    config,
                    File.ReadAllText(Path.ChangeExtension(senn, ".runtimeconfig.json"))
                        .Replace(
                            "\"System.StartupHookProvider.IsSupported\": false",
                            "\"System.StartupHookProvider.IsSupported\": true"
                        )
                );
            }
        }
        return (
            ["exec", "--runtimeconfig", config, senn],
            new() { ["DOTNET_STARTUP_HOOKS"] = typeof(Fence).Assembly.Location, [TestName] = Test }
        );
    }
}

/// <summary>On every test there is: one in which the fence had to hold is red.</summary>
[AttributeUsage(AttributeTargets.Assembly)]
internal sealed class FencedAttribute : BeforeAfterTestAttribute
{
    public override void After(MethodInfo methodUnderTest, IXunitTest test)
    {
        if (Fence.Refused(test.UniqueID) is { Length: > 0 } refused)
        {
            Assert.Fail(
                "The fence of the test run held something back. The rule about what may be ended is too wide.\n"
                    + refused
            );
        }
    }
}
