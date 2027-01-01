using System.Diagnostics;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using Checkup.Redact;
using Checkup.Run;
using Checkup.Tests.Support;

namespace Checkup.Tests;

/// <summary>
/// Looks through the data folder of a real visit. Skipped unless CHECKUP_DATA names one. A failure says which file,
/// never what was found in it. CHECKUP_KUBECONFIG names the kubeconfig of that visit.
/// </summary>
public partial class RealVisitTests(ITestOutputHelper output)
{
    private static string? Data => Environment.GetEnvironmentVariable("CHECKUP_DATA");
    public static bool NoData => string.IsNullOrEmpty(Data);

    private static List<string> Files(string folder) =>
        [.. Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)];

    [Fact(Skip = "CHECKUP_DATA is not set", SkipWhen = nameof(NoData))]
    [Trait("Category", "RealVisit")]
    public void NothingThatLooksLikeASecret()
    {
        var files = Files(Data!);
        Assert.NotEmpty(files);
        var hits = files
            .Where(f => Texts(f).Any(t => Scrubber.Scrub(t).Removed > 0))
            .Select(f => Path.GetRelativePath(Data!, f));
        Assert.Empty(hits);

        var commands = files
            .Where(f => f.EndsWith("trail.jsonl"))
            .SelectMany(File.ReadLines)
            .Select(l => JsonDocument.Parse(l).RootElement.GetProperty("id").GetString()!)
            .Distinct();
        Assert.All(commands, id => Assert.Contains(new CommandId(id), CommandTable.All.Keys));
    }

    /// <summary>
    /// The scrubber cannot tell whether it missed something. The real values can. They are read here, compared, and
    /// never shown: a failure gives file names, the output gives counts.
    /// </summary>
    [Fact(Skip = "CHECKUP_DATA is not set", SkipWhen = nameof(NoData))]
    [Trait("Category", "RealVisit")]
    public async Task NoRealValueIsInThere()
    {
        var files = Files(Data!);
        var own = Environment
            .GetEnvironmentVariables()
            .Keys.Cast<string>()
            .Select(k => $"{k}={Environment.GetEnvironmentVariable(k)}");
        var sources = new Dictionary<string, List<string>>
        {
            ["this environment"] = Secrets(own),
            ["Docker"] = Secrets(await DockerEnv()),
            ["the cluster"] = Secrets(ClusterEnv()),
            ["the kubeconfig"] = KubeconfigSecrets(),
            ["readable .env files"] = Secrets(EnvFiles(files)),
        };
        foreach (var (name, values) in sources)
        {
            output.WriteLine($"{name}: {values.Count} values compared");
        }

        var all = sources.Values.SelectMany(v => v).ToHashSet();
        Assert.True(all.Count > 0, "there was no real value to compare with");
        Assert.True(
            FilesWith(all, files).Count == 0,
            "a real value is in: "
                + string.Join(", ", FilesWith(all, files).Select(f => Path.GetRelativePath(Data!, f)))
        );
    }

    /// <summary>The search itself has to find what is there, or the test above says nothing.</summary>
    [Fact]
    public void TheSearchFindsAPlantedValue()
    {
        using var tree = new TempTree();
        var hit = tree.Add("a.json", """{"x":["say \u0022hunter2\/hunter\u0022"]}""");
        var note = tree.Add("b.md", "| hunter2hunter |");
        tree.Add("c.json", """{"x":"nothing"}""");
        var values = Secrets([
            "DB_PASSWORD=hunter2/hunter",
            "URL=postgres://app:hunter2hunter@db/app",
            "PORT=8080",
            "API_KEY=short",
            "KEY_FILE=/etc/hostname",
            "AUTH_AUDIENCE=shop-frontend",
            "AUTH_WORD=just-a-word",
        ]);
        Assert.Equal(["hunter2/hunter", "hunter2hunter", "just-a-word"], values);
        Assert.Equal([hit, note], FilesWith(values, Files(tree.Root)).Order(StringComparer.Ordinal));
    }

    private static List<string> FilesWith(IReadOnlyCollection<string> values, IEnumerable<string> files) =>
        [
            .. files.Where(f =>
                Texts(f).Append(File.ReadAllText(f)).Any(t => values.Any(v => t.Contains(v, StringComparison.Ordinal)))
            ),
        ];

    /// <summary>
    /// From NAME=value: the value when the name says that it is one, and the password of an address whatever the name.
    /// Short ones and paths are left out, because they stand in ordinary text too.
    /// </summary>
    private static List<string> Secrets(IEnumerable<string> entries)
    {
        var values = new HashSet<string>();
        foreach (var entry in entries)
        {
            var at = entry.IndexOf('=');
            if (at < 0)
            {
                continue;
            }

            var (name, value) = (entry[..at], entry[(at + 1)..].Trim().Trim('"', '\''));
            if (Password().Match(value) is { Success: true } m)
            {
                values.Add(m.Groups[1].Value);
            }
            else if (SecretName().IsMatch(name) && !PublicName().IsMatch(name) && !value.StartsWith('/'))
            {
                values.Add(value);
            }
        }
        return [.. values.Where(v => v.Length >= 8)];
    }

    [GeneratedRegex("pass|pwd|secret|token|key|auth|credential|salt|cookie|private", RegexOptions.IgnoreCase)]
    private static partial Regex SecretName();

    // Parts of a sign-in that every visitor sees: who signs, and for which app. An app's name stands in every note.
    [GeneratedRegex("(audience|issuer|authority|origin)$", RegexOptions.IgnoreCase)]
    private static partial Regex PublicName();

    [GeneratedRegex("://[^/@:]*:([^/@]+)@")]
    private static partial Regex Password();

    /// <summary>Read-only questions, the same ones the program asks, but here with the values.</summary>
    private static async Task<List<string>> DockerEnv()
    {
        const string path = "/var/run/docker.sock";
        if (!File.Exists(path))
        {
            return [];
        }

        using var http = new HttpClient(
            new SocketsHttpHandler
            {
                ConnectCallback = async (_, ct) =>
                {
                    var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                    await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), ct);
                    return new NetworkStream(socket, ownsSocket: true);
                },
            }
        )
        {
            BaseAddress = new Uri("http://docker/"),
        };
        async Task<JsonElement> Get(string what) =>
            JsonDocument.Parse(await http.GetStringAsync(what, TestContext.Current.CancellationToken)).RootElement;
        var env = new List<string>();
        foreach (var c in (await Get("containers/json?all=1")).EnumerateArray())
        {
            if (
                (await Get($"containers/{c.GetProperty("Id").GetString()}/json"))
                    .GetProperty("Config")
                    .GetProperty("Env") is
                { ValueKind: JsonValueKind.Array } list
            )
            {
                env.AddRange(list.EnumerateArray().Select(e => e.GetString()!));
            }
        }

        return env;
    }

    private static IEnumerable<string> ClusterEnv()
    {
        if (Environment.GetEnvironmentVariable("CHECKUP_KUBECONFIG") is not { Length: > 0 } config)
        {
            return [];
        }

        var start = new ProcessStartInfo(
            "kubectl",
            ["--kubeconfig", config, "--cache-dir=/dev/null", "get", "pods", "-A", "-o", "json"]
        )
        {
            RedirectStandardOutput = true,
        };
        using var kubectl = Process.Start(start)!;
        var root = JsonDocument.Parse(kubectl.StandardOutput.ReadToEnd()).RootElement;
        return Objects(root)
            .Where(o =>
                o.TryGetProperty("name", out var n)
                && n.ValueKind == JsonValueKind.String
                && o.TryGetProperty("value", out var v)
                && v.ValueKind == JsonValueKind.String
            )
            .Select(o => $"{o.GetProperty("name").GetString()}={o.GetProperty("value").GetString()}")
            .ToList();
    }

    private static List<string> KubeconfigSecrets() =>
        Environment.GetEnvironmentVariable("CHECKUP_KUBECONFIG") is { Length: > 0 } config
            ?
            [
                .. File.ReadLines(config)
                    .Select(l => l.Trim().Split(": ", 2))
                    .Where(p => p is ["token" or "client-key-data" or "password", _])
                    .Select(p => p[1].Trim('"', '\'')),
            ]
            : [];

    /// <summary>The files the visit itself named, as far as this account may read them.</summary>
    private static IEnumerable<string> EnvFiles(List<string> files)
    {
        var named = files
            .Where(f => f.EndsWith(".json"))
            .SelectMany(f => Strings(JsonDocument.Parse(File.ReadAllText(f)).RootElement))
            .Where(s => s.StartsWith('/') && Path.GetFileName(s).StartsWith(".env"))
            .Distinct();
        foreach (var file in named)
        {
            string[] lines;
            try
            {
                lines = File.ReadAllLines(file);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            foreach (var line in lines)
            {
                yield return line;
            }
        }
    }

    /// <summary>JSON by its texts, because the signs between a name and its value look like "password": "..." too.</summary>
    private static IEnumerable<string> Texts(string file) =>
        Path.GetExtension(file) switch
        {
            ".json" => Strings(JsonDocument.Parse(File.ReadAllText(file)).RootElement),
            ".jsonl" => File.ReadLines(file).SelectMany(l => Strings(JsonDocument.Parse(l).RootElement)),
            _ => File.ReadLines(file).Append(File.ReadAllText(file)),
        };

    private static IEnumerable<string> Strings(JsonElement e) =>
        e.ValueKind switch
        {
            JsonValueKind.String => [e.GetString()!],
            JsonValueKind.Array => e.EnumerateArray().SelectMany(Strings),
            JsonValueKind.Object => e.EnumerateObject().SelectMany(p => Strings(p.Value).Prepend(p.Name)),
            _ => [],
        };

    private static IEnumerable<JsonElement> Objects(JsonElement e) =>
        e.ValueKind switch
        {
            JsonValueKind.Array => e.EnumerateArray().SelectMany(Objects),
            JsonValueKind.Object => e.EnumerateObject().SelectMany(p => Objects(p.Value)).Prepend(e),
            _ => [],
        };
}
