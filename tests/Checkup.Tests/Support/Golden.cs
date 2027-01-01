using System.Runtime.CompilerServices;

namespace Checkup.Tests.Support;

/// <summary>A whole note, as it was read and found good. UPDATE_GOLDEN=1 writes it anew.</summary>
internal static class Golden
{
    public static async Task Check(string name, string note)
    {
        if (Environment.GetEnvironmentVariable("UPDATE_GOLDEN") == "1")
        {
            await File.WriteAllTextAsync(
                Path.Combine(Folder(), "Fixtures", name),
                note,
                TestContext.Current.CancellationToken
            );
        }
        else
        {
            Assert.Equal(
                await File.ReadAllTextAsync(Fixture.PathOf(name), TestContext.Current.CancellationToken),
                note
            );
        }
    }

    private static string Folder([CallerFilePath] string path = "") =>
        Path.GetDirectoryName(Path.GetDirectoryName(path))!;
}
