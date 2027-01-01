using Checkup.Run;

namespace Checkup.Plugins.KnownHoles;

/// <summary>
/// How Trivy is started. Each switch was tried by hand with the version named here. One is added or taken away only
/// after that.
/// </summary>
internal static class TrivyRow
{
    public const string Name = "trivy",
        SkipJava = "skip-java",
        MainList = "db/trivy.db",
        JavaList = "java-db/trivy-java.db";

    /// <summary>What it reads in the folder of the lists.</summary>
    public static readonly string[] Files = [MainList, "db/metadata.json", JavaList, "java-db/metadata.json"];

    /// <summary>The release that we saw at work, with the switches below. A newer one is started too, and "plugin on" says so.</summary>
    public static readonly Version Watched = new(0, 77, 0);

    public static ScanProgram Row() =>
        new(
            "trivy",
            Name,
            ["version", "--format", "json", "--config=", "--cache-dir", ScanTable.ListPlaceholder],
            [
                "image",
                "--cache-dir",
                ScanTable.ListPlaceholder,
                "--config=",
                "--scanners",
                "vuln",
                "--image-src",
                "docker",
                "--skip-db-update",
                "--skip-java-db-update",
                "--skip-check-update",
                "--skip-vex-repo-update",
                "--offline-scan",
                "--skip-version-check",
                "--disable-telemetry",
                "--parallel",
                "1",
                "--timeout",
                "8m",
                "--ignorefile=",
                "--secret-config=",
                "--no-progress",
                "--cache-backend",
                "memory",
                "--format",
                "json",
                ScanTable.ImagePlaceholder,
            ],
            new Dictionary<string, string[]>
            {
                [SkipJava] =
                [
                    "--skip-files",
                    "**/*.jar",
                    "--skip-files",
                    "**/*.war",
                    "--skip-files",
                    "**/*.ear",
                    "--skip-files",
                    "**/*.par",
                ],
            },
            new Dictionary<string, string>(),
            [0],
            new Version(0, 77, 0),
            Files
        )
        {
            DoesWithout = new Dictionary<string, string>
            {
                [JavaList] = SkipJava,
                ["java-db/metadata.json"] = SkipJava,
            },
        };
}
