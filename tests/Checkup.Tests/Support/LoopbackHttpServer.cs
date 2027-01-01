using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Checkup.Tests.Support;

/// <summary>Stands in for a model behind an address, on a free port of this machine.</summary>
internal sealed class LoopbackHttpServer : IAsyncDisposable
{
    private readonly WebApplication _app;

    public sealed record Asked(string Method, string Path, string Key, string Body)
    {
        public IReadOnlyList<string> Headers { get; init; } = [];
        public string Query { get; init; } = "";
    }

    public ConcurrentQueue<Asked> Requests { get; } = [];
    public string Url { get; private set; } = "";

    private LoopbackHttpServer(Func<HttpContext, string, Task> answer, X509Certificate2? own)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        if (own is not null)
        {
            builder.WebHost.UseKestrelHttpsConfiguration();
        }

        builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback, 0, at =>
            {
                if (own is not null)
                {
                    // Not by the certificate alone: then the server would go and fetch who signed it.
                    var papers = SslStreamCertificateContext.Create(own, null, offline: true);
                    at.UseHttps(
                        new TlsHandshakeCallbackOptions
                        {
                            OnConnection = _ =>
                                ValueTask.FromResult(
                                    new SslServerAuthenticationOptions { ServerCertificateContext = papers }
                                ),
                        }
                    );
                }
            }));
        _app = builder.Build();
        _app.Run(async context =>
        {
            using var reader = new StreamReader(context.Request.Body);
            var body = await reader.ReadToEndAsync(context.RequestAborted);
            Requests.Enqueue(
                new Asked(
                    context.Request.Method,
                    context.Request.Path.Value!,
                    context.Request.Headers.Authorization.ToString(),
                    body
                )
                {
                    Headers = [.. context.Request.Headers.Select(h => $"{h.Key}: {h.Value}")],
                    Query = context.Request.QueryString.Value!,
                }
            );
            await answer(context, body);
        });
    }

    public static async Task<LoopbackHttpServer> Start(
        Func<HttpContext, string, Task> answer,
        X509Certificate2? own = null
    )
    {
        var server = new LoopbackHttpServer(answer, own);
        await server._app.StartAsync();
        server.Url =
            server
                ._app.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!
                .Addresses.Single() + "/v1";
        return server;
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}
