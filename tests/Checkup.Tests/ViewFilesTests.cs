using System.Text.Json.Nodes;
using Checkup.Json;
using Checkup.Notes;
using Checkup.Probes;
using Checkup.Records;
using Checkup.Tests.Support;
using static Checkup.Tests.SamePortTests;

namespace Checkup.Tests;

/// <summary>
/// Three whole files of senn view, as they were read and found good. The tests of the page read them too, from the same
/// place (Fixtures/view). So whoever changes a sentence or a field here sees at once what the page gets.
/// </summary>
public class ViewFilesTests
{
    [Fact]
    public async Task TheSecondVisit()
    {
        using var server = new SeenServer();
        await Second(server);
        await Check(server, "second-visit");
    }

    [Fact]
    public async Task NearlyNothingRead()
    {
        using var server = new SeenServer();
        await Blind(server);
        await Check(server, "nearly-nothing-read");
    }

    [Fact]
    public async Task NamesThatBreakOut()
    {
        using var server = new SeenServer();
        await Names(server);
        await Check(server, "names-that-break-out");
    }

    /// <summary>What the command prints, to the last byte. Only the name of the server is that of whoever runs the tests.</summary>
    private static async Task Check(SeenServer server, string name)
    {
        var file = Directory
            .EnumerateFiles(Path.Combine(server.Data, "visits"), "visit.json", SearchOption.AllDirectories)
            .Max(StringComparer.Ordinal)!;
        var meta = JsonNode.Parse(File.ReadAllText(file))!;
        meta["host"] = "testhost";
        File.WriteAllText(file, meta.ToJsonString());
        var (code, printed, errors) = await ViewCommandTests.View(server.Data);
        Assert.Equal((0, ""), (code, errors));
        Schema.AssertValidView(printed);
        PageReads.Whole(printed);
        await Golden.Check($"view/{name}.json", printed);
    }

    /// <summary>Some questions have their answer, some things are new and some gone, and after the visit two answers changed.</summary>
    internal static async Task<Visit> Second(SeenServer server)
    {
        var first = await server.Visit(FullServer.Seen(cacheRuns: false));
        foreach (var asked in first.Records.Where(NoteRenderer.IsToDecide).Take(6))
        {
            await server.Answer(asked, "intended", "it is meant to be so");
        }

        var second = await server.Visit(FullServer.Seen(player: "other", dbHoles: 20, newRow: true, unasked: true));
        await server.Answer(second.Records.First(NoteRenderer.IsToDecide), "wrong", "nobody gets there");
        await server.Answer(second.Records.First(r => r.StatusId == FindingRecord.Answered), "clear");
        return second;
    }

    internal static Task<Visit> Blind(SeenServer server)
    {
        Observation No(string probe, Sight sight, string why, string way) =>
            Build.Blind(probe, sight, why) with
            {
                Unlock = way,
            };
        return server.Visit(
            [
                No(
                    "host.listeners",
                    Sight.ToolMissing,
                    "ss is not installed",
                    "To see it, install the package iproute2, which brings ss."
                ),
                No(
                    "host.updates",
                    Sight.Failed,
                    "apt gave an answer we could not read",
                    "To find out why, run apt list --upgradable and see what it answers."
                ),
                No(
                    "docker",
                    Sight.NotAllowed,
                    "this account may not use the Docker socket",
                    "To see it, run Senn as root."
                ),
                No(
                    "kube",
                    Sight.NotAllowed,
                    "this kubeconfig may not list pods",
                    "To see it, let the account in the kubeconfig list what Senn asks for."
                ),
                No(
                    "web",
                    Sight.NotAllowed,
                    "this account may not read the files of the web server",
                    "To see it, run Senn as root."
                ),
            ],
            Build
                .Basics()
                .With(
                    new Gap("secret-like files under /srv", "/srv is a link, and we follow no links", "R-SECRET-01")
                    {
                        OnlyPart = true,
                        Subjects = ["file/srv/*"],
                    }
                )
        );
    }

    /// <summary>Signs that nobody sees are written as codes here, so that whoever reads this sees them.</summary>
    internal static async Task<Visit> Names(SeenServer server)
    {
        const string script = "</script><script>alert(1)</script>",
            comment = "<!--<script>",
            line = "shop\ninjected: yes\r\u2028\u2029next",
            unseen = "sh\u200bop\u202eexe.pohs\u2066\ufeff",
            quote = "\"},{\"name\":\"x' onerror=alert(1) `${1}`",
            entity = "&lt;b&gt;&amp;&#39;",
            markdown = "[click](javascript:alert(1)) **bold** `code`",
            kind = "Good\"},\"is fine</script><script>alert(2)</script>";
        var much = "very-long-" + new string('x', 3000);
        string[] names = [script, comment, line, unseen, quote, entity, markdown, much];
        // Somebody read the short form of the long name in our file, and called another container the same.
        var likeShort = new ThingIds([]).Of("container:" + much)["container:".Length..];
        Container Of(string name, int i) =>
            Build.Container(name, user: "root", published: [new PortBinding("0.0.0.0", 9100 + i, 80, "tcp")]) with
            {
                Image = name + ":1",
                ImageDigest = "sha256:" + i,
            };
        Workload App(string name) =>
            Build.Workload(Build.Healthy) with
            {
                Namespace = "web",
                Name = name,
                HostNetwork = true,
            };
        var visit = await server.Visit(
            Ss([.. names.Select((n, i) => Tcp(n, 7000 + i))]),
            Build.Docker([.. names.Select(Of), Of(likeShort, names.Length)]),
            Build.Holes([.. names.Select(n => Build.HolesIn(n, criticalFix: 2, highFix: 3) with { Image = n + ":1" })]),
            // Whoever may create a pod can write any kind for what owns it. It is shown when another app has the same name.
            Build.Kube([
                .. names.Select(App),
                App("twice"),
                App("twice") with
                {
                    Kind = kind,
                },
                App(much) with
                {
                    Kind = "StatefulSet",
                },
            ]),
            Build.Basics(
                units: [.. names],
                files: [.. names.Select(n => Build.File($"/srv/{n}/.env", UnixFileMode.OtherRead, everyone: true))]
            ),
            [
                Build.Seen(
                    "web",
                    new WebState(
                        "www-data",
                        [.. names.Select(n => new Site([n], ["443 ssl"], ["127.0.0.1:7000"], true, "/etc/nginx/" + n))],
                        [],
                        [.. names]
                    )
                ),
            ]
        );
        await server.Answer(visit.Records.First(NoteRenderer.IsToDecide), "intended", script + unseen + quote);
        return visit;
    }
}
