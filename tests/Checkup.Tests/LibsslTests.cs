using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Checkup.Crypto;
using Checkup.Judge;
using Checkup.Outside;
using Checkup.Records;
using Checkup.Tests.Support;
using Microsoft.AspNetCore.Http;

namespace Checkup.Tests;

/// <summary>.NET takes hashes, random numbers and TLS from libssl, and ends the whole program when there is none. Nobody can catch that.</summary>
public class LibsslTests
{
    private const string NotFound = "an https address needs OpenSSL (libssl), and we found none here that works";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The published ones, from FIPS 180-4 and its examples.</summary>
    [Theory]
    [InlineData("", 1, "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855")]
    [InlineData("abc", 1, "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad")]
    [InlineData(
        "abcdbcdecdefdefgefghfghighijhijkijkljklmklmnlmnomnopnopq",
        1,
        "248d6a61d20638b8e5c026930c3e6039a33ce45964ff2167f6ecedd419db06c1"
    )]
    [InlineData("a", 1_000_000, "cdc76e5c9914fb9281a1c7e284d73e67f1809a48a497200e046d39ccc7112cd0")]
    public void PublishedHashes(string text, int times, string expected) =>
        Assert.Equal(
            expected,
            Convert.ToHexStringLower(
                Sha256.Hash(Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat(text, times))))
            )
        );

    /// <summary>Every length around the ends of a block, and many others.</summary>
    [Fact]
    public void TheSameAsTheHashOfTheSystem()
    {
        var random = new Random(4242);
        for (var i = 0; i < 5000; i++)
        {
            var data = new byte[i < 300 ? i : random.Next(0, 5000)];
            random.NextBytes(data);
            Assert.True(
                SHA256.HashData(data).AsSpan().SequenceEqual(Sha256.Hash(data)),
                $"{data.Length} bytes: {Convert.ToHexString(data)}"
            );
        }
    }

    /// <summary>A file, read piece by piece. A stream may hand over less than we ask for, and a piece may end anywhere.</summary>
    [Fact]
    public async Task AStreamHasTheSameHash()
    {
        var random = new Random(4242);
        const int piece = Sha256.Piece;
        foreach (
            var length in new[]
            {
                0,
                1,
                55,
                56,
                63,
                64,
                65,
                piece - 1,
                piece,
                piece + 1,
                piece + 55,
                piece + 56,
                2 * piece,
                3 * piece + 64,
                1_000_000,
            }
        )
        {
            var data = new byte[length];
            random.NextBytes(data);
            Assert.Equal(SHA256.HashData(data), await Sha256.HashAsync(new MemoryStream(data), Ct));
            Assert.Equal(SHA256.HashData(data), await Sha256.HashAsync(new Drips(data), Ct));
        }
    }

    /// <summary>
    /// The length of everything is part of the hash, and 4 GB do not fit in 32 bits. We do not read that much here: we
    /// go on from where OpenSSL stood after 4 GB of zeros. The hash is what sha256sum says of those and "abc".
    /// </summary>
    [Fact]
    public async Task ALongStreamHasItsWholeLengthInTheHash()
    {
        uint[] after = [0x8ffe48e8, 0xfe681595, 0x06d4999e, 0xe2b1ac4c, 0x3e5b953c, 0xd5f8bb95, 0xe8082d4e, 0x8df5e99a];
        var hash = await Sha256.GoOnAsync(after, 4L << 30, new MemoryStream("abc"u8.ToArray()), Ct);
        Assert.Equal(
            "493aa9f5af1e681d1bcc8db0c96a2ae4b5e6b3e51cefddb7efe24bdc7bdefa91",
            Convert.ToHexStringLower(hash)
        );
    }

    [Fact]
    public async Task AStreamCanBeStopped()
    {
        using var stop = new CancellationTokenSource();
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Sha256.HashAsync(new MemoryStream(new byte[10]), stop.Token)
        );
    }

    /// <summary>Gives at most 1000 bytes at a time.</summary>
    private sealed class Drips(byte[] data) : MemoryStream(data)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) =>
            base.ReadAsync(buffer[..Math.Min(buffer.Length, 1000)], ct);
    }

    /// <summary>The owner's answers hang on the ids. These were made by the hash of the system.</summary>
    [Theory]
    [InlineData("R-REACH-02", "tcp/0.0.0.0/9100", MadeUpServer.Port)]
    [InlineData("R-HOUSE-01", "disk/", "7ae901bbac3461ba")]
    public void IdsStay(string rule, string subject, string id) => Assert.Equal(id, RecordId.For(rule, subject));

    [Fact]
    public void EveryRandomCodeIsAnother()
    {
        string[] codes = [.. Enumerable.Range(0, 1000).Select(_ => RandomCode.Next())];
        Assert.All(codes, c => Assert.Matches("^[0-9a-f]{16}$", c));
        Assert.Equal(1000, codes.Distinct().Count());
        Assert.DoesNotContain(codes, c => c[..8] == c[8..]); // 64 bits, and not 32 of them twice
        // Six bits of a Guid are always the same. With one of them in here, a digit would not take all 16 values.
        Assert.All(Enumerable.Range(0, 16), at => Assert.Equal(16, codes.Select(c => c[at]).Distinct().Count()));
    }

    /// <summary>Random looks just as random, and can be guessed. Only the source shows the difference.</summary>
    [Fact]
    public void NobodyCanGuessARandomCode()
    {
        Assert.Equal(
            ["Crypto/RandomCode.cs: Guid.NewGuid"],
            Sources
                .All()
                .SelectMany(s =>
                    Regex
                        .Matches(s.Text, @"\bRandom\b|\bGuid\.(NewGuid|CreateVersion7)\b")
                        .Select(m => $"{s.Name}: {m.Value}")
                )
        );
    }

    private static string DotnetsOwn => Path.GetDirectoryName(typeof(object).Assembly.Location)!;

    /// <summary>We look for exactly the names under which .NET looks for it. A newer .NET may look for others.</summary>
    [Fact]
    public void WeLookForTheNamesThatDotnetLooksFor()
    {
        var library = Path.Combine(DotnetsOwn, "libSystem.Security.Cryptography.Native.OpenSsl.so");
        var names = Regex
            .Matches(Encoding.Latin1.GetString(File.ReadAllBytes(library)), @"libssl\.so\.[0-9][0-9.]*")
            .Select(m => m.Value)
            .Distinct();
        Assert.Equal(names.Order(StringComparer.Ordinal), OpenSsl.Names.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void ThisMachineHasIt() => Assert.True(OpenSsl.IsThere());

    /// <summary>We ask for functions without which .NET ends the program.</summary>
    [Fact]
    public void DotnetNeedsWhatWeAskFor()
    {
        var library = Encoding.Latin1.GetString(
            File.ReadAllBytes(Path.Combine(DotnetsOwn, "libSystem.Security.Cryptography.Native.OpenSsl.so"))
        );
        Assert.All(OpenSsl.Needed, n => Assert.Contains($"Cannot get required symbol {n} from libssl", library));
    }

    /// <summary>Every type of .NET that may need libssl, by name: all of its cryptography, and all that can speak TLS.</summary>
    private static readonly Lazy<Regex> NearLibssl = new(() =>
    {
        string[] libraries =
        [
            "Security.Cryptography",
            "Net.Security",
            "Net.Http",
            "Net.Http.Json",
            "Net.Quic",
            "Net.Mail",
            "Net.Requests",
            "Net.WebClient",
            "Net.WebSockets.Client",
            "Net.HttpListener",
        ];
        string[] harmless =
        [
            "HttpMethod",
            "HttpStatusCode",
            "HttpRequestError",
            "HttpRequestException",
            "AuthenticationException",
            "Authorization",
            "ContentType",
        ];
        var names = libraries
            .Select(l => Assembly.Load("System." + l))
            .SelectMany(l => l.GetExportedTypes().Concat(l.GetForwardedTypes()))
            .Where(t => !t.IsNested)
            .Select(t => t.Name.Split('`')[0])
            .Except(harmless)
            .Distinct()
            .ToArray();
        Assert.True(names.Length > 200, $"only {names.Length} names");
        return new Regex($@"\b({string.Join('|', names)})\b");
    });

    private static string[] Near(IEnumerable<Sources.Source> sources) =>
        [
            .. sources
                .SelectMany(s => NearLibssl.Value.Matches(s.Text).Select(m => $"{s.Name}: {m.Value}"))
                .Distinct()
                .Order(StringComparer.Ordinal),
        ];

    /// <summary>Whoever else needs any of this has to ask OpenSsl.IsThere first, and then gets a line in this list.</summary>
    [Fact]
    public void OnlyThesePlacesComeNearLibssl()
    {
        string[] known =
        [
            "Outside/Door.cs: AuthenticationHeaderValue",
            "Outside/Door.cs: ByteArrayContent",
            "Outside/Door.cs: HttpMessageInvoker",
            "Outside/Door.cs: HttpRequestMessage",
            "Outside/Door.cs: RemoteCertificateValidationCallback",
            "Outside/Door.cs: SocketsHttpHandler",
            "Outside/Door.cs: SslClientAuthenticationOptions",
            "Outside/Door.cs: X509Certificate2",
            "Outside/Door.cs: X509ChainPolicy",
            "Outside/Door.cs: X509ChainTrustMode",
            "Outside/Door.cs: X509RevocationMode",
            // Docker is asked over a socket, without TLS. The first of these only wipes memory.
            "Probes/Docker.cs: CryptographicOperations",
            "Probes/Docker.cs: HttpClient",
            "Probes/Docker.cs: SocketsHttpHandler",
            "Probes/Web.cs: RemoteCertificateValidationCallback",
            "Probes/Web.cs: SslClientAuthenticationOptions",
            "Probes/Web.cs: SslStream",
            "Probes/Web.cs: X509Certificate2",
            "Probes/Web.cs: X509CertificateLoader",
            "Probes/Web.cs: X509ChainPolicy",
            "Probes/Web.cs: X509RevocationMode",
            "Probes/Web.cs: X509SubjectAlternativeNameExtension",
        ];
        var near = Near(Sources.All());
        Assert.True(
            known.SequenceEqual(near),
            "new:\n" + string.Join('\n', near.Except(known)) + "\ngone:\n" + string.Join('\n', known.Except(near))
        );
        foreach (
            var way in new[]
            {
                "SHA256.HashData(b)",
                "MD5.HashData(b)",
                "new HMACSHA512(k)",
                "Aes.Create()",
                "RandomNumberGenerator.GetBytes(8)",
                "new Rfc2898DeriveBytes(p, 8)",
                "new SslStream(s)",
                "new HttpClient()",
                "new ClientWebSocket()",
                "new SmtpClient(h)",
                "WebRequest.Create(u)",
            }
        )
        {
            Assert.Single(Near([new("Probes/Docker.cs", way)]));
        }
        // Docker is never asked at an https address.
        Assert.DoesNotContain("https", Sources.All().Single(s => s.Name == "Probes/Docker.cs").Text);
        // Another name for one of them would get past that. In a project file nobody would see it.
        Assert.DoesNotContain(Sources.All(), s =>
            Regex.IsMatch(s.Text, @"\busing\s+\w+\s*=[^;(]*\bSystem\.(Security|Net)\b")
        );
        foreach (var file in new[] { "Directory.Build.props", "src/Checkup/Checkup.csproj" })
        {
            Assert.DoesNotContain("<Using", File.ReadAllText(Path.Combine(ChangesTests.Repo(), file)));
        }
    }

    [Fact]
    public async Task AnHttpsAddressIsNotAskedWithoutIt()
    {
        var trail = new MemoryStream();
        var settings = new JudgeSettings("http", null, "m", null, 30, 4)
        {
            Url = "https://127.0.0.1:1/v1",
            Mode = "prompt",
        };
        var chunk = new Chunk(1, ["0000000000000001"], "x");
        var round = await JudgeRound.RunAsync(
            new HttpJudge(
                Door.ToWhatAPersonNamed(HttpJudge.AddressOf(settings)) with
                {
                    HasTls = () => false,
                    Connect = (_, _) => throw new InvalidOperationException("asked"),
                },
                settings,
                _ => null,
                trail
            ),
            [chunk, chunk],
            4,
            new FixedClock(),
            Ct
        );
        Assert.All(round.Judgement.Chunks, c => Assert.Equal((false, Why.NoLibssl), (c.Judged, c.Why)));
        var line = Assert.Single(
            Encoding.UTF8.GetString(trail.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries)
        ); // the next question would end the same way
        Assert.Contains("\"bytes_out\":0", line);
        Assert.Equal(NotFound, Notes.Wording.Say("opinion.why." + Why.NoLibssl));
    }

    // From here on: a Senn of its own that finds no libssl. An empty file under each name comes first where the system
    // looks for libraries, and it takes no other then.

    private static Task<(int Code, string Said)> SennWithout(params string[] args) =>
        SennWith($"LD_LIBRARY_PATH='{NoLibssl.Value}'", args);

    private static async Task<(int Code, string Said)> SennWith(string environment, params string[] args)
    {
        using var senn = OpinionTests.Senn($"export {environment}; ulimit -c 0; exec \"$@\" 2>&1", args);
        var said = await senn.StandardOutput.ReadToEndAsync(Ct);
        await senn.WaitForExitAsync(Ct);
        return (senn.ExitCode, said);
    }

    private static readonly Lazy<string> NoLibssl = new(() =>
    {
        var folder = Directory.CreateDirectory(Path.Combine(Fence.Run, "no-libssl")).FullName;
        foreach (var name in new[] { "libssl.so.1.1", "libssl.so.3", "libssl.so.4" })
        {
            File.WriteAllText(Path.Combine(folder, name), "");
        }

        return folder;
    });

    private const string Signs32 = "12345678901234567890123456789012";

    /// <summary>
    /// A folder with a library of ours under some names. "broken" loads and has nothing of what .NET needs: it is a library
    /// of .NET for something else. "good" is the one of this system. "first" has only the first function we ask for: it is
    /// the other library of OpenSSL. "second" takes that function out of it, so libssl over it has only the second.
    /// </summary>
    private static string Folder(TempTree at, params string[] libraries)
    {
        foreach (var (name, kind) in libraries.Select(l => l.Split(' ')).Select(l => (l[0], l[1])))
        {
            if (kind == "empty")
            {
                File.WriteAllText(Path.Combine(at.Root, name), "");
            }
            else if (kind == "second")
            {
                var (bytes, function) = (
                    File.ReadAllBytes(SystemsCrypto),
                    Encoding.ASCII.GetBytes("\0" + OpenSsl.Needed[0] + "\0")
                );
                var found = 0;
                for (int from = 0, at0; (at0 = bytes.AsSpan(from).IndexOf(function)) >= 0; from += at0 + 1, found++)
                {
                    bytes[from + at0 + 1] = (byte)'b';
                }

                Assert.True(found > 0);
                File.WriteAllBytes(Path.Combine(at.Root, name), bytes);
            }
            else if (kind == "first")
            {
                File.CreateSymbolicLink(Path.Combine(at.Root, name), SystemsCrypto);
            }
            else
            {
                File.CreateSymbolicLink(
                    Path.Combine(at.Root, name),
                    kind == "good" ? SystemsOwn.Value : Path.Combine(DotnetsOwn, "libSystem.Native.so")
                );
            }
        }

        return at.Root;
    }

    private static string SystemsCrypto => Path.Combine(Path.GetDirectoryName(SystemsOwn.Value)!, "libcrypto.so.3");

    /// <summary>Where the one that this test program uses lies.</summary>
    private static readonly Lazy<string> SystemsOwn = new(() =>
    {
        Assert.True(OpenSsl.IsThere());
        return File.ReadLines("/proc/self/maps")
            .Select(l => l[(l.LastIndexOf(' ') + 1)..])
            .First(p => Path.GetFileName(p).StartsWith("libssl.so"));
    });

    /// <summary>
    /// .NET takes the first one that loads, and ends the program when that one lacks something. So whether we ask at an
    /// https address has to be right in both directions. Somebody listens there who hangs up at once.
    /// </summary>
    [Theory]
    [InlineData(true, "")]
    [InlineData(false, "", "libssl.so.3 broken")]
    [InlineData(true, "99")] // there is no such one, so .NET goes on to the usual names
    [InlineData(true, "10", "libssl.so.10 good", "libssl.so.3 empty", "libssl.so.1.1 empty", "libssl.so.4 empty")]
    [InlineData(false, "10", "libssl.so.10 broken")]
    [InlineData(true, "10", "libssl.so.10 good", "libssl.so.3 broken")]
    [InlineData(true, "", "libssl.so.3 good", "libssl.so.1.1 broken", "libssl.so.4 broken")]
    [InlineData(false, "", "libssl.so.3 empty", "libssl.so.1.1 broken", "libssl.so.4 good")]
    [InlineData(true, "", "libssl.so.3 empty", "libssl.so.1.1 empty", "libssl.so.4 good")]
    [InlineData(false, "", "libssl.so.3 first")] // only one of the two functions we ask for
    [InlineData(false, "", "libssl.so.3 good", "libcrypto.so.3 second")]
    [InlineData(false, Signs32, "libssl.so." + Signs32 + " broken")]
    [InlineData(
        true,
        Signs32,
        "libssl.so." + Signs32 + " good",
        "libssl.so.3 empty",
        "libssl.so.1.1 empty",
        "libssl.so.4 empty"
    )]
    [InlineData(true, Signs32 + "9", "libssl.so." + Signs32 + "9 broken")] // .NET does not look at a longer one
    public async Task WeTakeTheOneThatDotnetTakes(bool works, string version, params string[] libraries)
    {
        using var folder = new TempTree();
        var environment =
            $"LD_LIBRARY_PATH='{Folder(folder, libraries)}'"
            + (version == "" ? "" : $" DOTNET_OPENSSL_VERSION_OVERRIDE={version}");
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var asked = 0;
        var serving = Task.Run(
            async () =>
            {
                while (true)
                {
                    using var client = await listener.AcceptTcpClientAsync(Ct);
                    if (await client.GetStream().ReadAsync(new byte[1000], Ct) > 0) // the first words of TLS
                    {
                        asked++;
                    }
                }
            },
            Ct
        );
        using var data = TempTree.OnlyOurs();
        var url = $"https://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/v1";
        var used = await SennWith(
            environment,
            "judge",
            "use",
            "http",
            "--url",
            url,
            "--model",
            "m",
            "--data",
            data.Root
        );
        Assert.Equal(0, used.Code);
        Assert.Equal(!works, used.Said.Contains(NotFound));
        var (code, said) = await SennWith(environment, "judge", "try", "--data", data.Root);
        Assert.True(code == 1, $"{code}\n{said}");
        Assert.Equal(!works, said.Contains(NotFound));
        Assert.Equal(works, asked > 0);
        Assert.False(serving.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task EveryCommandThatOnlyLooksRunsToItsEnd()
    {
        using var server = new MadeUpServer();
        await server.Visit();
        async Task Runs(string expected, params string[] args)
        {
            var (code, said) = await SennWithout([.. args, "--data", server.Data]);
            Assert.True(code == 0, $"{string.Join(' ', args)}: {code}\n{said}");
            Assert.Contains(expected, said);
        }
        await Runs("Noted", "answer", MadeUpServer.Port, "intended");
        await Runs(MadeUpServer.Port, "answers");
        await Runs("The second opinion is off", "judge", "show");
        await Runs("<<<DATA ", "judge", "preview");
        await Runs("There was no second opinion", "judge", "off");
        await Runs("terminal", "plugins");
        await Runs("terminal", "plugin", "show", "terminal");
        Assert.Equal(0, (await SennWithout("probes")).Code);
        Assert.Equal(0, (await SennWithout("version")).Code);
    }

    /// <summary>Both kinds of visit, with a port that wants TLS. It is not asked, and the note says why.</summary>
    [Theory]
    [InlineData("checkup")]
    [InlineData("weekly")]
    public async Task AVisitRunsToItsEnd(string command)
    {
        using var port = new TcpListener(IPAddress.Loopback, 0);
        port.Start();
        using var tree = new TempTree();
        var number = ((IPEndPoint)port.LocalEndpoint).Port;
        tree.Add("etc/nginx/nginx.conf", $"server {{ listen 127.0.0.1:{number} ssl; server_name shop.example.org; }}");
        using var data = TempTree.OnlyOurs();
        var (code, said) = await SennWithout(
            command,
            "--root",
            tree.Root,
            "--data",
            data.Root,
            "--docker-socket",
            TestProbes.NoSocket
        );
        Assert.True(code == 0, $"{code}\n{said}");
        Assert.Contains(
            "ertificates: that needs OpenSSL (libssl), and we found none here that works, so we did not ask 127.0.0.1:"
                + number,
            said
        );
        Assert.False(port.Pending());
    }

    [Fact]
    public async Task ASecondOpinionOverHttpsSaysWhatIsMissing()
    {
        using var data = TempTree.OnlyOurs();
        var used = await SennWithout(
            "judge",
            "use",
            "http",
            "--url",
            "https://127.0.0.1:1/v1",
            "--model",
            "m",
            "--data",
            data.Root
        );
        Assert.Equal(0, used.Code);
        Assert.Contains($"It does not work now: {NotFound}.", used.Said);
        Assert.Contains(
            $"It does not work now: {NotFound}.",
            (await SennWithout("judge", "show", "--data", data.Root)).Said
        );
        Assert.Equal(
            (1, $"We did not ask 127.0.0.1: {NotFound}.\n"),
            await SennWithout("judge", "try", "--data", data.Root)
        );
        using var tree = new TempTree();
        var visit = await SennWithout(
            "checkup",
            "--root",
            tree.Root,
            "--data",
            data.Root,
            "--docker-socket",
            TestProbes.NoSocket
        );
        Assert.Equal(0, visit.Code);
        Assert.Contains($"There is no second opinion this time, because {NotFound}.", visit.Said);
    }

    /// <summary>What needs no TLS works as before: an address on this machine, and a program.</summary>
    [Fact]
    public async Task ASecondOpinionWithoutTlsStillWorks()
    {
        var id = SecondOpinion.MadeUpQuestion(FixedClock.Now).Uids[0];
        var answer = FakeJudge.Answer([(id, "normal", [], "Fine.")]);
        await using var server = await LoopbackHttpServer.Start(
            (c, _) =>
                c.Response.WriteAsJsonAsync(new { choices = new[] { new { message = new { content = answer } } } })
        );
        using var data = TempTree.OnlyOurs();
        Assert.Equal(
            0,
            (await SennWithout("judge", "use", "http", "--url", server.Url, "--model", "m", "--data", data.Root)).Code
        );
        var (code, said) = await SennWithout("judge", "try", "--data", data.Root);
        Assert.True(code == 0, said);
        Assert.Contains("Its answer passed our checks", said);

        using var program = FakeProgram.Saying(
            System.Text.Json.JsonSerializer.Serialize(
                new
                {
                    type = "result",
                    subtype = "success",
                    is_error = false,
                    structured_output = System.Text.Json.Nodes.JsonNode.Parse(answer),
                }
            )
        );
        Assert.Equal(
            0,
            (await SennWithout("judge", "use", "claude", "--program", program.Path, "--data", data.Root)).Code
        );
        (code, said) = await SennWithout("judge", "try", "--data", data.Root);
        Assert.True(code == 0, said);
        Assert.Contains("Its answer passed our checks", said);
    }

    /// <summary>Docker is asked over its socket.</summary>
    [Fact]
    public async Task DockerIsStillSeen()
    {
        await using var docker = await UnixSocketServer.Start(UnixSocketServer.DockerFixtures());
        using var tree = new TempTree();
        using var data = TempTree.OnlyOurs();
        var (code, said) = await SennWithout(
            "checkup",
            "--root",
            tree.Root,
            "--data",
            data.Root,
            "--docker-socket",
            docker.SocketPath
        );
        Assert.True(code == 0, said);
        Assert.Contains("running Docker containers: ", said);
    }
}
