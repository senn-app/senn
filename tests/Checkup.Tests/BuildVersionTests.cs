using System.Text.RegularExpressions;

namespace Checkup.Tests;

/// <summary>What is tested here is what GitHub releases: both take the version of .NET from global.json, and from nowhere else.</summary>
public partial class BuildVersionTests
{
    private static readonly string Repo = ChangesTests.Repo();

    private static string[] Workflows() => Directory.GetFiles(Path.Combine(Repo, ".github/workflows"), "*.yml");

    [Fact]
    public void EveryJobTakesTheVersionThatGlobalJsonNames()
    {
        // A job starts at a name with two spaces before it.
        var jobs = Workflows()
            .SelectMany(f => JobStart().Split(File.ReadAllText(f)))
            .Where(j => j.Contains("dotnet-") || j.Contains("setup-dotnet"))
            .ToList();
        Assert.Equal(2, jobs.Count); // one builds, one tests
        Assert.All(jobs, job =>
        {
            string[] inThisOrder =
            [
                "id: sdk\n",
                "version=$(jq -er .sdk.version global.json)\n",
                "echo \"version=$version\" >> \"$GITHUB_OUTPUT\"\n",
                "uses: actions/setup-dotnet@",
                "DOTNET_INSTALL_DIR: ${{ runner.temp }}/dotnet\n",
                "dotnet-version: ${{ steps.sdk.outputs.version }}\n",
                "[ \"$(dotnet --list-sdks | cut -d ' ' -f 1)\" = \"$(jq -r .sdk.version global.json)\" ]\n",
            ];
            var from = 0;
            foreach (var line in inThisOrder)
            {
                var at = job.IndexOf(line, from, StringComparison.Ordinal);
                Assert.True(at >= 0, $"not there, or not in this order: {line}");
                from = at + line.Length;
            }
            Assert.Single(SetUp().Matches(job));
            Assert.DoesNotContain("global-json-file", job);
        });
    }

    [Fact]
    public void NoWorkflowNamesAVersionItself() =>
        Assert.All(Workflows(), f => Assert.DoesNotMatch(SdkVersion(), File.ReadAllText(f)));

    [GeneratedRegex(@"^  (?=[a-z]+:$)", RegexOptions.Multiline)]
    private static partial Regex JobStart();

    [GeneratedRegex("uses: actions/setup-dotnet@")]
    private static partial Regex SetUp();

    /// <summary>An SDK has three digits at the end, such as 8.0.100.</summary>
    [GeneratedRegex(@"\b\d+\.\d+\.\d{3}\b")]
    private static partial Regex SdkVersion();
}
