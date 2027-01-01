using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Checkup.Tests.Support;

/// <summary>Stands in for the Docker Engine: answers paths from fixtures on a socket in a temp folder.</summary>
internal sealed class UnixSocketServer : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("checkup-sock-");

    public string SocketPath => Path.Combine(_folder.FullName, "d.sock");
    public ConcurrentBag<string> Methods { get; } = [];

    private UnixSocketServer(IReadOnlyDictionary<string, string> answers)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(o => o.ListenUnixSocket(SocketPath));
        _app = builder.Build();
        _app.Run(async context =>
        {
            Methods.Add(context.Request.Method);
            if (answers.TryGetValue(context.Request.Path.Value!, out var body))
            {
                // "status 403" stands for an answer that is only a refusal.
                if (body.StartsWith("status "))
                {
                    context.Response.StatusCode = int.Parse(body[7..]);
                }
                else
                {
                    await context.Response.WriteAsync(body);
                }
            }
            else
            {
                context.Response.StatusCode = 404;
            }
        });
    }

    public static async Task<UnixSocketServer> Start(
        IReadOnlyDictionary<string, string> answers,
        UnixFileMode? mode = null
    )
    {
        var server = new UnixSocketServer(answers);
        await server._app.StartAsync();
        if (mode is { } m)
        {
            File.SetUnixFileMode(server.SocketPath, m);
        }

        return server;
    }

    public static Dictionary<string, string> DockerFixtures() =>
        new()
        {
            ["/containers/json"] = Fixture.Text("docker/containers.json"),
            ["/containers/aaa111/json"] = Fixture.Text("docker/inspect_app.json"),
            ["/containers/bbb222/json"] = Fixture.Text("docker/inspect_db.json"),
            ["/containers/ccc333/json"] = Fixture.Text("docker/inspect_watcher.json"),
            ["/images/sha256:1123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef/json"] = Fixture.Text(
                "docker/image_db.json"
            ),
            ["/system/df"] = Fixture.Text("docker/df.json"),
            ["/volumes"] = Fixture.Text("docker/volumes.json"),
        };

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
        _folder.Delete(recursive: true);
    }
}
