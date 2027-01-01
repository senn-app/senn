using System.Text.Json;
using Checkup.Plugins;
using Checkup.Plugins.KnownHoles;
using Checkup.Probes;
using Checkup.Records;
using Checkup.Run;
using Checkup.Tests.Support;
using The = Checkup.Plugins.KnownHoles.KnownHoles;

namespace Checkup.Tests.Plugins.KnownHoles;

/// <summary>A small script in the place of the scanner, with made-up lists beside it. The runner that starts it is the real one.</summary>
internal sealed class FakeTrivy : IDisposable
{
    private readonly TempTree _lists = TempTree.OnlyOurs();
    private readonly FakeProgram _program = new(
        """
        for last in "$@"; do :; done
        echo "$*" >> "$HERE/calls"
        if [ "$1" = version ]; then last=sha256:version; fi
        echo "a-word-on-stderr {canary}" >&2
        if [ -f "$HERE/${last#sha256:}.sh" ]; then . "$HERE/${last#sha256:}.sh"; fi
        cat "$HERE/${last#sha256:}.json"
        """.Replace("{canary}", Canary.Values[1]),
        "trivy"
    );
    private readonly TempTree _data = TempTree.OnlyOurs();

    public string Program => _program.Path;
    public string Lists { get; }
    public string Data => Path.Combine(_data.Root, "data");
    public MemoryStream Trail { get; } = new();

    /// <summary>What it was asked, without the path of the lists.</summary>
    public string[] Calls =>
        File.Exists(_program.Beside("calls"))
            ? [.. File.ReadAllLines(_program.Beside("calls")).Select(c => c.Replace(Lists, "LIST"))]
            : [];
    public string[] Scans => [.. Calls.Where(c => c.StartsWith("image"))];
    public string[] Scanned => [.. Scans.Select(c => c.Split(' ')[^1])];

    /// <param name="java">null: there is no list for Java.</param>
    public FakeTrivy(int days = 2, int? java = null)
    {
        Lists = Path.GetDirectoryName(Path.GetDirectoryName(_lists.Add("list/db/trivy.db", "made up")))!;
        _lists.Add("list/db/metadata.json");
        if (java is not null)
        {
            _lists.Add("list/java-db/trivy-java.db");
            _lists.Add("list/java-db/metadata.json");
        }
        SaysVersion("0.77.0", days, java);
    }

    public void SaysVersion(string version, int? days, int? java = null)
    {
        static string Db(int days) =>
            $$"""{"Version":2,"UpdatedAt":"{{FixedClock.Now.AddDays(-days).AddHours(-3):yyyy-MM-ddTHH:mm:ss}}.000000000Z","DownloadedAt":"2030-03-05T08:00:00.000000000Z"}""";
        Says(
            "version",
            $$"""{"Version":"{{version}}"{{(days is { } d ? ",\"VulnerabilityDB\":" + Db(d) : "")}}{{(java is { } j ? ",\"JavaDB\":" + Db(j) : "")}}}"""
        );
    }

    public void RemoveList(string file) => File.Delete(Path.Combine(Lists, file));

    private void Says(string what, string answer) => File.WriteAllText(_program.Beside(what + ".json"), answer);

    /// <summary>Shell that runs before the answer to this one.</summary>
    public void Before(string id, string shell) =>
        File.WriteAllText(_program.Beside(id.Replace("sha256:", "") + ".sh"), shell);

    public void Finds(string id, string answer) => Says(id.Replace("sha256:", ""), answer);

    public void Finds(string id, params Line[] lines) => Finds(id, Answer(id, lines));

    internal sealed record Line(
        string Id,
        string Severity,
        string? Fixed = null,
        string Package = "libexample",
        string Installed = "1.0"
    );

    public static string Answer(string id, Line[] lines, string more = "") =>
        $$"""{"SchemaVersion":2,"ArtifactID":"sha256:{{new string('f', 64)}}","ArtifactName":"{{id}}","Metadata":{"ImageID":"{{id}}"{{more}}},"Results":[{"Vulnerabilities":[{{string.Join(",", lines.Select(l =>
            $$"""{"VulnerabilityID":{{Text(l.Id)}},"PkgName":{{Text(l.Package)}},"InstalledVersion":{{Text(l.Installed)}},{{(l.Fixed is null ? "" : $"\"FixedVersion\":{Text(l.Fixed)},")}}"Severity":{{Text(l.Severity)}}}"""))}}]}]}""";

    private static string Text(string text) => JsonSerializer.Serialize(text);

    /// <summary>A made-up id that ends in this number.</summary>
    public static string Image(int n) => "sha256:" + n.ToString("d64");

    public static Container Uses(string container, int image, long size = 1000, string state = "running") =>
        Build.Container(container, state: state) with
        {
            ImageDigest = Image(image),
            ImageSize = size,
        };

    public PluginChoice Choice(bool java = false, string? sha = null, int limit = 30) =>
        new(
            java ? [The.Java] : [],
            new Dictionary<string, string>
            {
                [The.Program] = Program,
                [The.List] = Lists,
                [The.Limit] = $"{limit}",
            }
        )
        {
            Kept = new Dictionary<string, string>
            {
                ["program_sha256"] = sha
                    ?? (
                        File.Exists(Program)
                            ? "sha256:"
                                + Convert.ToHexStringLower(
                                    System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Program))
                                )
                            : ""
                    ),
            },
        };

    public IRunner Runner() =>
        ((IRunner)Run.Runner.Create(Trail, new RunConfig(null) { Folders = new RecordStore(Data) })).For(
            Asker.Of(The.Plugin())
        );

    public Task<Observation> Look(
        Observation[] earlier,
        PluginChoice? choice = null,
        TimeSpan? budget = null,
        IRunner? runner = null
    ) =>
        new ImageHoles(budget).RunAsync(
            new ProbeEnv(runner ?? Runner(), new FixedClock(), "/", TestProbes.NoSocket, null)
            {
                Earlier = earlier,
                Choice = choice ?? Choice(),
            },
            TestContext.Current.CancellationToken
        );

    public Task<Observation> Look(params Container[] containers) => Look(Build.Docker(containers));

    public void Dispose()
    {
        _program.Dispose();
        _lists.Dispose();
        _data.Dispose();
    }
}
