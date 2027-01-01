using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Checkup.Redact;

namespace Checkup.Probes;

public sealed record PortBinding(string HostIp, int HostPort, int ContainerPort, string Proto);

public sealed record Mount(string Type, string Source, string Destination, bool Rw);

/// <summary>A network a container is in, and the addresses it has there. Docker's answer does not say what kind of network it is.</summary>
public sealed record ContainerNetwork(string Name, IReadOnlyList<string> Addresses);

public sealed record Container(
    string Name,
    string Image,
    string ImageDigest,
    string State,
    string ComposeProject, // from the one label we keep
    string User,
    bool Privileged,
    string NetworkMode,
    IReadOnlyList<string> CapAdd,
    IReadOnlyList<PortBinding> Published,
    IReadOnlyList<Mount> Mounts,
    bool HasHealthcheck,
    int RestartCount,
    // names only
    IReadOnlyList<string> EnvNames
)
{
    /// <summary>What the image sets, asked only when the container sets nothing. null: not known.</summary>
    public string? ImageUser { get; init; } = "";

    /// <summary>How big its image is, in bytes. -1: not known.</summary>
    public long ImageSize { get; init; } = -1;

    /// <summary>Only while it runs: Docker takes the addresses away when it stops.</summary>
    public IReadOnlyList<ContainerNetwork> Networks { get; init; } = [];

    /// <summary>What it belongs to: its Compose project, or itself.</summary>
    [JsonIgnore]
    public string App => ComposeProject == "" ? Name : ComposeProject;
}

/// <summary>A size or count of -1 means: not known.</summary>
public sealed record DockerState(
    IReadOnlyList<Container> Containers,
    long ImagesBytes,
    long ReclaimableBytes,
    long BuildCacheBytes,
    int DanglingVolumes,
    int Running, // as the list says, also those without details
    // projects with a container we got no details of
    IReadOnlyList<string> HiddenApps
) : ProbeData;

/// <summary>Containers, images and volumes, from the Docker Engine API. Only GET exists here.</summary>
internal sealed class Docker : IProbe
{
    private const int MaxAnswer = 16 << 20;
    private const string AsRoot =
        "To see them, run the check-up as root, and then always as root: each account keeps its own records.";

    public string Id => "docker";
    public string Title => "Docker containers, published ports, images and volumes";

    public async Task<Observation> RunAsync(ProbeEnv env, CancellationToken ct)
    {
        var now = env.Clock.GetUtcNow();
        Observation Blind(Sight sight, string why, string? unlock) => new(Id, sight, why, unlock, now, null);

        if (!Path.Exists(env.DockerSocket))
        {
            return env.DockerSocketNamed
                ? Blind(
                    Sight.Failed,
                    "there is nothing at the socket path we were given",
                    "If Docker runs here, look at the path after --docker-socket."
                )
                : Blind(Sight.NotPresent, "there is no Docker here", null);
        }

        using var http = Client(env.DockerSocket);
        var asked = "the list of containers";
        try
        {
            var gaps = new List<Gap>();
            var list = await Get(http, "containers/json?all=1", DockerJson.Default.ListWireListed, ct);
            var containers = new List<Container>();
            var hidden = new List<(WireListed Listed, string Why)>();
            var running = 0;
            asked = "the details of a container";
            foreach (var item in list)
            {
                var (details, why) = await Try(
                    http,
                    $"containers/{Uri.EscapeDataString(item.Id)}/json",
                    DockerJson.Default.WireContainer,
                    refusalIsForAll: true,
                    ct
                );
                if (details is not null)
                {
                    containers.Add(Map(details));
                }
                else if (why == NotThere)
                {
                    continue; // it went away meanwhile
                }
                else
                {
                    hidden.Add((item, why!));
                }

                running += item.State == "running" ? 1 : 0;
            }
            if (hidden.Count > 0)
            {
                gaps.Add(Hidden(hidden));
            }

            containers = await WithImageUsers(http, containers, gaps, ct);

            var (df, noDf) = await Try(
                http,
                "system/df?type=image&type=build-cache",
                DockerJson.Default.WireDf,
                refusalIsForAll: false,
                ct
            );
            if (df is { ImageUsage: null, LayersSize: null })
            {
                (df, noDf) = (null, "we asked Docker, and its answer did not say it");
            }

            var sizes = (df?.Images ?? [])
                .Where(i => i.Id is not null)
                .DistinctBy(i => i.Id)
                .ToDictionary(i => i.Id!, i => i.Size ?? -1);
            containers = [.. containers.Select(c => c with { ImageSize = sizes.GetValueOrDefault(c.ImageDigest, -1) })];
            if (df is null)
            {
                gaps.Add(new Gap("how much space Docker uses", noDf!, "R-HOUSE-02"));
            }

            var (volumes, noVolumes) = await Try(
                http,
                "volumes?filters=" + Uri.EscapeDataString("""{"dangling":["true"]}"""),
                DockerJson.Default.WireVolumes,
                refusalIsForAll: false,
                ct
            );
            if (volumes is null)
            {
                gaps.Add(
                    new Gap("volumes that no container uses", noVolumes!, "R-HOUSE-03")
                    {
                        Subjects = ["docker/dangling-volumes"],
                    }
                );
            }

            var state = new DockerState(
                [.. containers.OrderBy(c => c.Name, StringComparer.Ordinal)],
                df?.LayersSize ?? df?.ImageUsage?.TotalSize ?? -1,
                Reclaimable(df),
                df is null
                    ? -1
                    : df.BuildCacheUsage?.Reclaimable ?? (df.BuildCache ?? []).Where(b => !b.Shared).Sum(b => b.Size),
                volumes is null ? -1 : volumes.Volumes?.Count ?? 0,
                running,
                [.. hidden.Select(h => h.Listed.App).Distinct()]
            );
            return new Observation(Id, Sight.Seen, null, null, now, state) { Gaps = gaps };
        }
        catch (HttpRequestException e)
            when (e.InnerException is SocketException { SocketErrorCode: SocketError.AccessDenied })
        {
            return Blind(Sight.NotAllowed, "this account may not use the Docker socket", AsRoot);
        }
        catch (HttpRequestException e) when (IsRefusal(e))
        {
            // Docker itself, or a proxy before it. Whoever set that up knows why.
            return Blind(Sight.NotAllowed, $"Docker refused our question for {asked}", null);
        }
        catch (HttpRequestException e) when (e.StatusCode is { } status)
        {
            return Blind(
                Sight.Failed,
                $"Docker answered with error {(int)status}",
                "To find out why, look at what the Docker service logged last."
            );
        }
        catch (HttpRequestException e) when (e.HttpRequestError == HttpRequestError.ConfigurationLimitExceeded)
        {
            return Blind(Sight.Failed, TooLong, "This server has more containers than this version is made for.");
        }
        catch (HttpRequestException e)
        {
            return Blind(
                Sight.Failed,
                $"Docker did not answer ({e.HttpRequestError})",
                "If Docker should run here, look whether its service does."
            );
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Blind(
                Sight.Failed,
                "Docker did not answer in time",
                "If Docker should run here, look whether its service does."
            );
        }
        catch (JsonException)
        {
            return Blind(
                Sight.Failed,
                "Docker gave an answer we could not read",
                "If this is not Docker's own socket, name the right one with --docker-socket."
            );
        }
    }

    /// <summary>Every finding about these containers, and about the projects they belong to, was not checked.</summary>
    private static Gap Hidden(List<(WireListed Listed, string Why)> hidden) =>
        new(
            $"the details of {hidden.Count} {(hidden.Count == 1 ? "container" : "containers")}",
            hidden[0].Why,
            "R-REACH-03",
            "R-PRIV-01",
            "R-PRIV-02",
            "R-PRIV-06",
            "R-QUIET-02",
            "R-BACK-02",
            "R-HOUSE-03"
        )
        {
            Subjects =
            [
                .. hidden
                    .Where(h => h.Listed.Name != "")
                    .SelectMany(h =>
                        new[] { $"docker/{h.Listed.Name}", $"docker/{h.Listed.Name}/*", $"docker-app/{h.Listed.App}" }
                    )
                    .Distinct(),
                "docker/stopped-containers",
                .. hidden.Any(h => h.Listed.Name == "") ? (string[])["*"] : [],
            ],
        };

    /// <summary>When the container sets no user, its image may. Only then the image is asked, and only for that.</summary>
    private static async Task<List<Container>> WithImageUsers(
        HttpClient http,
        List<Container> containers,
        List<Gap> gaps,
        CancellationToken ct
    )
    {
        var users = new Dictionary<string, string?>();
        var refused = "";
        foreach (var image in containers.Where(c => c.User == "").Select(c => c.ImageDigest).Distinct())
        {
            WireImageDetails? answer = null;
            string? why;
            try
            {
                (answer, why) = await Try(
                    http,
                    $"images/{Uri.EscapeDataString(image)}/json",
                    DockerJson.Default.WireImageDetails,
                    refusalIsForAll: false,
                    ct
                );
            }
            catch (JsonException)
            {
                why = null; // one odd image says nothing about the others
            }
            users[image] = answer?.Config is { } config ? config.User ?? "" : null;
            if (users[image] is null)
            {
                refused = why ?? "we asked Docker about the image, and could not read its answer";
            }
        }
        containers = [.. containers.Select(c => c.User == "" ? c with { ImageUser = users[c.ImageDigest] } : c)];
        if (containers.Where(c => c.ImageUser is null).ToList() is { Count: > 0 } unknown)
        {
            gaps.Add(
                new Gap(
                    $"which user {unknown.Count} {(unknown.Count == 1 ? "container runs" : "containers run")} as",
                    refused == NotThere ? "we asked Docker for the image, and it is not there any more" : refused,
                    "R-PRIV-02",
                    "R-PRIV-06"
                )
                {
                    Subjects =
                    [
                        .. unknown.SelectMany(c => new[] { $"docker/{c.Name}", $"docker-app/{c.App}" }).Distinct(),
                    ],
                }
            );
        }

        return containers;
    }

    private static HttpClient Client(string socketPath) =>
        new(
            new SocketsHttpHandler
            {
                ConnectCallback = async (_, ct) =>
                {
                    var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                    try
                    {
                        await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), ct);
                        return new NetworkStream(socket, ownsSocket: true);
                    }
                    catch
                    {
                        socket.Dispose();
                        throw;
                    }
                },
                PooledConnectionLifetime = TimeSpan.Zero, // a new one for each question: a proxy that speaks HTTP/1.0 closes it after the answer, and .NET would ask again on it
                UseProxy = false,
                AllowAutoRedirect = false,
            }
        )
        {
            BaseAddress = new Uri("http://docker/"),
            Timeout = TimeSpan.FromSeconds(20),
            MaxResponseContentBufferSize = MaxAnswer,
        };

    private const string NotThere = "we asked Docker, and it does not have it";
    private const string TooLong = "the answer from Docker was longer than we read";

    private static bool IsRefusal(HttpRequestException e) =>
        e.StatusCode is System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.Unauthorized;

    private static async Task<T> Get<T>(HttpClient http, string path, JsonTypeInfo<T> type, CancellationToken ct)
        where T : class =>
        JsonSerializer.Deserialize(await http.GetByteArrayAsync(path, ct), type) ?? throw new JsonException();

    /// <summary>
    /// The answer, or why there is none. Only 404 means that a thing is not there. A Docker that does not answer at all
    /// ends the probe, and so does a refusal when what we asked for is what the probe is about.
    /// </summary>
    private static async Task<(T? Answer, string? Why)> Try<T>(
        HttpClient http,
        string path,
        JsonTypeInfo<T> type,
        bool refusalIsForAll,
        CancellationToken ct
    )
        where T : class
    {
        try
        {
            return (await Get(http, path, type, ct), null);
        }
        catch (HttpRequestException e) when (e.StatusCode is { } status && !(refusalIsForAll && IsRefusal(e)))
        {
            return (
                null,
                status == System.Net.HttpStatusCode.NotFound ? NotThere
                : IsRefusal(e) ? "we asked Docker, and it refused our question"
                : $"we asked Docker, and it answered with error {(int)status}"
            );
        }
        catch (HttpRequestException e) when (e.HttpRequestError == HttpRequestError.ConfigurationLimitExceeded)
        {
            return (null, TooLong);
        }
    }

    /// <summary>
    /// Docker's own sum where it gives one (API 1.52 and later), and it leaves out a sum of 0. Else everything, less the
    /// layers of images in use. Some versions of Docker call all of it free although each image is in use. So it is never
    /// more than what the images without a container take. When Docker did not count that for one of them, its sum stays.
    /// </summary>
    private static long Reclaimable(WireDf? df)
    {
        if (df is null)
        {
            return -1;
        }

        var images = df.Images ?? [];
        var said = df.ImageUsage is { } usage
            ? usage.Reclaimable ?? 0
            : Math.Max(
                0,
                (df.LayersSize ?? 0)
                    - images.Where(i => i.Containers > 0).Sum(i => (i.Size ?? 0) - Math.Max(0, i.SharedSize))
            );
        // A newer Docker can leave the list out. Then there is nothing to hold its sum against.
        return images.Count > 0 && images.All(i => i is { Containers: >= 0, Size: >= 0 })
            ? Math.Min(said, images.Where(i => i.Containers == 0).Sum(i => i.Size!.Value))
            : said;
    }

    /// <summary>Without its setup a container would look harmless, so an answer that lacks it is no answer.</summary>
    private static Container Map(WireContainer c) =>
        c is not { Config: { } config, HostConfig: { } host, State.Status: { } state }
            ? throw new JsonException()
            : new(
                c.Name.TrimStart('/'),
                config.Image ?? "",
                c.Image ?? "",
                FixedWord.Of(state),
                config.Labels?.ComposeProject ?? "",
                config.User ?? "",
                host.Privileged,
                host.NetworkMode ?? "",
                [.. (host.CapAdd ?? []).Select(FixedWord.Of)],
                [.. (c.NetworkSettings?.Ports ?? []).SelectMany(Bindings)],
                [
                    .. (c.Mounts ?? []).Select(m => new Mount(
                        FixedWord.Of(m.Type),
                        m.Source ?? "",
                        m.Destination ?? "",
                        m.Rw
                    )),
                ],
                config.Healthcheck?.Kind is not (null or "" or "NONE"),
                c.RestartCount,
                config.Env?.Names ?? []
            )
            {
                Networks =
                [
                    .. (c.NetworkSettings?.Networks ?? []).Select(n => new ContainerNetwork(
                        n.Key,
                        [
                            .. new[] { n.Value?.IPAddress, n.Value?.GlobalIPv6Address }
                                .OfType<string>()
                                .Where(a => a != ""),
                        ]
                    )),
                ],
            };

    private static IEnumerable<PortBinding> Bindings(KeyValuePair<string, List<WireBinding>?> port)
    {
        var name = port.Key.Split('/'); // "5432/tcp"
        foreach (var b in port.Value ?? [])
        {
            if (int.TryParse(b.HostPort, out var host) && int.TryParse(name[0], out var inside))
            {
                yield return new PortBinding(
                    b.HostIp ?? "",
                    host,
                    inside,
                    name.Length > 1 ? FixedWord.Of(name[1]).ToLowerInvariant() : "tcp"
                );
            }
        }
    }
}

// What we read from Docker. There is no property here for a value that could be a secret: env values, commands,
// arguments, labels, error texts. The reader skips what has no property and never makes an object of it.

internal sealed record WireListed(
    [property: JsonRequired] string Id,
    List<string>? Names,
    string? State,
    [property: JsonConverter(typeof(ComposeProjectOnly))] KeptLabels? Labels
)
{
    [JsonIgnore]
    public string Name => Names?.FirstOrDefault()?.TrimStart('/') ?? "";

    [JsonIgnore]
    public string App => string.IsNullOrEmpty(Labels?.ComposeProject) ? Name : Labels.ComposeProject;
}

internal sealed record WireImageDetails(WireImageConfig? Config);

internal sealed record WireImageConfig(string? User);

internal sealed record WireContainer(
    [property: JsonRequired] string Name,
    string? Image,
    int RestartCount,
    WireState? State,
    WireConfig? Config,
    WireHostConfig? HostConfig,
    WireNetwork? NetworkSettings,
    List<WireMount>? Mounts
);

internal sealed record WireState(string? Status);

internal sealed record WireConfig(
    string? User,
    string? Image,
    [property: JsonConverter(typeof(EnvNamesOnly))] EnvNameList? Env,
    [property: JsonConverter(typeof(ComposeProjectOnly))] KeptLabels? Labels,
    WireHealthcheck? Healthcheck
);

internal sealed record WireHealthcheck(
    [property: JsonPropertyName("Test"), JsonConverter(typeof(FirstWordOnly))] string? Kind
);

internal sealed record WireHostConfig(bool Privileged, string? NetworkMode, List<string>? CapAdd);

internal sealed record WireNetwork(
    Dictionary<string, List<WireBinding>?>? Ports,
    Dictionary<string, WireAddresses?>? Networks
);

internal sealed record WireAddresses(string? IPAddress, string? GlobalIPv6Address);

internal sealed record WireBinding(string? HostIp, string? HostPort);

internal sealed record WireMount(
    string? Type,
    string? Source,
    string? Destination,
    [property: JsonPropertyName("RW")] bool Rw
);

internal sealed record WireDf(
    long? LayersSize,
    List<WireImage>? Images,
    List<WireCache>? BuildCache,
    WireUsage? ImageUsage,
    WireUsage? BuildCacheUsage
);

internal sealed record WireUsage(long? Reclaimable, long? TotalSize);

internal sealed record WireImage(string? Id, int? Containers, long? Size, long SharedSize);

internal sealed record WireCache(long Size, bool Shared);

internal sealed record WireVolumes([property: JsonRequired] List<WireVolume>? Volumes);

internal sealed record WireVolume;

internal sealed record EnvNameList(IReadOnlyList<string> Names);

internal sealed record KeptLabels(string? ComposeProject);

[JsonSerializable(typeof(List<WireListed>))]
[JsonSerializable(typeof(WireContainer))]
[JsonSerializable(typeof(WireImageDetails))]
[JsonSerializable(typeof(WireDf))]
[JsonSerializable(typeof(WireVolumes))]
internal sealed partial class DockerJson : JsonSerializerContext;

/// <summary>Keeps the bytes before the first "=" of each entry. The value never becomes a string.</summary>
internal sealed class EnvNamesOnly : JsonConverter<EnvNameList>
{
    public override EnvNameList Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartArray)
        {
            throw new JsonException();
        }

        var names = new List<string>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (reader.TokenType != JsonTokenType.String)
            {
                reader.Skip();
                continue;
            }
            // "\u003d" is "=" too, so the bytes are read without their JSON signs first, and wiped after. We read from
            // one block of memory, so there is always one span. An entry without "=" is left out: it may not be a name.
            var bytes = new byte[reader.ValueSpan.Length];
            var entry = bytes.AsSpan(0, reader.CopyString(bytes));
            if (entry.IndexOf((byte)'=') is var end and > 0)
            {
                names.Add(Encoding.UTF8.GetString(entry[..end]));
            }

            CryptographicOperations.ZeroMemory(bytes);
        }
        return new EnvNameList(names);
    }

    public override void Write(Utf8JsonWriter writer, EnvNameList value, JsonSerializerOptions options) =>
        throw new NotSupportedException();
}

/// <summary>Reads one label and skips every other value.</summary>
internal sealed class ComposeProjectOnly : JsonConverter<KeptLabels>
{
    public override KeptLabels Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            throw new JsonException();
        }

        string? project = null;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var wanted = reader.ValueTextEquals("com.docker.compose.project"u8);
            reader.Read();
            if (wanted && reader.TokenType == JsonTokenType.String)
            {
                project = reader.GetString();
            }
            else
            {
                reader.Skip();
            }
        }
        return new KeptLabels(project);
    }

    public override void Write(Utf8JsonWriter writer, KeptLabels value, JsonSerializerOptions options) =>
        throw new NotSupportedException();
}

/// <summary>The first word of a health check says what kind it is. The rest is a command and may hold anything.</summary>
internal sealed class FirstWordOnly : JsonConverter<string>
{
    public override string? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartArray)
        {
            throw new JsonException();
        }

        string? first = null;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (first is null && reader.TokenType == JsonTokenType.String)
            {
                first = reader.GetString();
            }
            else
            {
                reader.Skip();
            }
        }
        return first;
    }

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) =>
        throw new NotSupportedException();
}
