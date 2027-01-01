using System.Runtime.CompilerServices;
using System.Security.Cryptography.X509Certificates;
using Checkup.Plugins.KnownHoles;
using Checkup.Probes;

namespace Checkup.Tests.Support;

/// <summary>The real probes, cut off from the machine the tests run on: no dialling, no interfaces of its own.</summary>
internal static class TestProbes
{
    /// <summary>Stands for a server where nobody named a socket and none is there.</summary>
    public const string NoSocket = "/nonexistent.sock";

    /// <summary>The kubeconfig of whoever runs the tests is none of their business.</summary>
    [ModuleInitializer]
    internal static void NoCluster() => Environment.SetEnvironmentVariable("KUBECONFIG", null);

    /// <summary>And so is whether they run on a build server, or do not want to be counted. These turn the hello off.</summary>
    [ModuleInitializer]
    internal static void NoWord()
    {
        foreach (
            var name in new[] { "CI", "TF_BUILD", "JENKINS_URL", "TEAMCITY_VERSION", "SENN_HELLO", "DO_NOT_TRACK" }
        )
        {
            Environment.SetEnvironmentVariable(name, null);
        }
    }

    /// <summary>What "plugin on" and "plugin off" add, so that nobody thinks it counts for another folder.</summary>
    public static string CountsFor(string data) => $"That counts only for visits with the data folder {data}.";

    public static readonly Web.Dialer NoDial = (_, _) => Task.FromResult<X509Certificate2?>(null);

    public static IReadOnlyList<IProbe> With(Web.Dialer dial) =>
        [
            new HostListeners(() =>
                new Dictionary<string, string>
                {
                    ["127.0.0.1"] = "lo",
                    ["::1"] = "lo",
                    ["172.17.0.1"] = "docker0",
                }
            ),
            new HostUpdates(),
            new HostBasics(),
            new UnnamedSocket(),
            new Kube(),
            new ImageHoles(),
            new Web(dial),
        ];

    /// <summary>
    /// A test always has to name a socket, or it would ask the Docker of the machine it runs on. This takes the name
    /// away again when it is only the stand-in.
    /// </summary>
    private sealed class UnnamedSocket : IProbe
    {
        private readonly Docker _docker = new();
        public string Id => _docker.Id;
        public string Title => _docker.Title;

        public Task<Observation> RunAsync(ProbeEnv env, CancellationToken ct) =>
            _docker.RunAsync(
                env with
                {
                    DockerSocketNamed = env.DockerSocketNamed && env.DockerSocket != NoSocket,
                },
                ct
            );
    }
}
