using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;
using Checkup.Tests.Support;

namespace Checkup.Tests;

/// <summary>
/// The lists of what the program uses from the system, taken from the built program itself. Whoever needs something new
/// gets a red test first, looks at whether it can open a connection, and then puts it in the list.
/// </summary>
public class WaysOutTests
{
    private static T Read<T>(Func<MetadataReader, T> read)
    {
        using var file = new PEReader(File.OpenRead(typeof(Program).Assembly.Location));
        return read(file.GetMetadataReader());
    }

    /// <summary>A match as it reads on one line: spaces around a dot or a bracket go, and any other run of spaces is one space.</summary>
    private static string Shape(string text) => Regex.Replace(Regex.Replace(text, @"\s*([.(])\s*", "$1"), @"\s+", " ");

    private static void Same(string[] known, IEnumerable<string> found)
    {
        string[] now = [.. found.Order(StringComparer.Ordinal)];
        Assert.True(
            known.SequenceEqual(now),
            "new:\n"
                + string.Join('\n', now.Except(known))
                + "\ngone:\n"
                + string.Join('\n', known.Except(now))
                + "\nall:\n"
                + string.Join('\n', now)
        );
    }

    /// <summary>A call into a library of the system can do everything, whatever it is named here.</summary>
    [Fact]
    public void EveryCallIntoASystemLibraryIsKnown()
    {
        Same(
            [
                "libc access",
                "libc closedir", // this one, fdopendir and readdir list a folder, see FolderNames
                "libc fcntl", // see NamedFile for this one and the others that end in "at"
                "libc fdopendir",
                "libc fgetxattr",
                "libc flock",
                "libc geteuid",
                "libc getxattr",
                "libc mkdir",
                "libc open",
                "libc openat",
                "libc poll", // before a write of the page, see Stdout
                "libc readdir",
                "libc readlinkat",
                "libc realpath", // where a link ends, and nothing is opened
                "libc renameat",
                "libc setpriority",
                "libc statx", // by its name
                "libc statx", // and of what is open
                "libc syscall",
                "libc unlinkat",
                "libc write",
            ],
            Read(it =>
                it.MethodDefinitions.Select(it.GetMethodDefinition)
                    .Where(m => m.Attributes.HasFlag(System.Reflection.MethodAttributes.PinvokeImpl))
                    .Select(m => m.GetImport())
                    .Select(i => it.GetString(it.GetModuleReference(i.Module).Name) + " " + it.GetString(i.Name))
                    .ToArray()
            )
        );

        // A syscall takes a number, and one of the numbers is connect. These two hold a process and send it a signal.
        var strays = Sources.All().Single(s => s.Name == "Run/Strays.cs").Text;
        Assert.Equal(
            ["syscall(openProcess", "syscall(signalProcess"],
            Regex.Matches(strays, @"syscall\(\s*\w+(?:\s+\w+)*").Select(m => Shape(m.Value))
        );
        Assert.Equal(
            ["424", "434"],
            Regex
                .Matches(strays, @"\b(?:openProcess|signalProcess)\s*=\s*(\d+)")
                .Select(m => m.Groups[1].Value)
                .Order(StringComparer.Ordinal)
        );

        // And nobody calls something by its address. One place asks whether a library has what we need, and keeps no address.
        Assert.Equal(
            "out _)",
            Shape(
                Regex
                    .Match(
                        Sources.All().Single(s => s.Name == "Crypto/OpenSsl.cs").Text,
                        @"TryGetExport\(\s*\w+\s*,\s*\w+\s*,\s*(out\s+\w+\))"
                    )
                    .Groups[1]
                    .Value
            )
        );
        Assert.Equal(
            ["Crypto/OpenSsl.cs: NativeLibrary.TryLoad", "Crypto/OpenSsl.cs: NativeLibrary.TryGetExport"],
            Sources
                .All()
                .SelectMany(s =>
                    Regex
                        .Matches(s.Text, @"\bNativeLibrary(\s*\.\s*\w+)?|\bdelegate\s*\*|\w*FunctionPointer\w*")
                        .Select(m => $"{s.Name}: {Shape(m.Value)}")
                )
        );
    }

    /// <summary>What reads XML or talks to a database also takes an address and fetches it. Each is a library of .NET of its own, so none comes in unseen.</summary>
    [Fact]
    public void EveryLibraryOfDotNetIsKnown() =>
        Same(
            [
                "Microsoft.Win32.Primitives",
                "System.Collections",
                "System.Collections.Concurrent",
                "System.Collections.Immutable",
                "System.Console",
                "System.Diagnostics.DiagnosticSource",
                "System.Diagnostics.Process",
                "System.IO.FileSystem.DriveInfo",
                "System.Linq",
                "System.Memory",
                "System.Net.Http",
                "System.Net.NetworkInformation",
                "System.Net.Primitives",
                "System.Net.Security",
                "System.Net.Sockets",
                "System.Runtime",
                "System.Runtime.InteropServices",
                "System.Security.Cryptography",
                "System.Text.Encoding.Extensions",
                "System.Text.Encodings.Web",
                "System.Text.Json",
                "System.Text.RegularExpressions",
                "System.Threading",
                "System.Threading.Thread",
            ],
            Read(it => it.AssemblyReferences.Select(a => it.GetString(it.GetAssemblyReference(a).Name)).ToArray())
        );

    /// <summary>What the program uses from the libraries that can open a connection.</summary>
    [Fact]
    public void EveryTypeOfTheNetworkIsKnown() =>
        Same(
            [
                "System.Net.DnsEndPoint",
                "System.Net.EndPoint",
                "System.Net.Http.ByteArrayContent",
                "System.Net.Http.Headers.AuthenticationHeaderValue",
                "System.Net.Http.Headers.HttpContentHeaders",
                "System.Net.Http.Headers.HttpHeaderValueCollection`1",
                "System.Net.Http.Headers.HttpRequestHeaders",
                "System.Net.Http.Headers.MediaTypeHeaderValue",
                "System.Net.Http.Headers.ProductInfoHeaderValue",
                "System.Net.Http.HttpClient",
                "System.Net.Http.HttpContent",
                "System.Net.Http.HttpMessageHandler",
                "System.Net.Http.HttpMessageInvoker",
                "System.Net.Http.HttpMethod",
                "System.Net.Http.HttpRequestError",
                "System.Net.Http.HttpRequestException",
                "System.Net.Http.HttpRequestMessage",
                "System.Net.Http.HttpResponseMessage",
                "System.Net.Http.SocketsHttpConnectionContext",
                "System.Net.Http.SocketsHttpHandler",
                "System.Net.Http.SocketsHttpPlaintextStreamFilterContext",
                "System.Net.HttpStatusCode",
                "System.Net.IPAddress",
                "System.Net.IPEndPoint",
                "System.Net.IPNetwork",
                "System.Net.NetworkInformation.IPAddressInformation",
                "System.Net.NetworkInformation.IPInterfaceProperties",
                "System.Net.NetworkInformation.NetworkInformationException",
                "System.Net.NetworkInformation.NetworkInterface",
                "System.Net.NetworkInformation.UnicastIPAddressInformation",
                "System.Net.NetworkInformation.UnicastIPAddressInformationCollection",
                "System.Net.Security.RemoteCertificateValidationCallback",
                "System.Net.Security.SslClientAuthenticationOptions",
                "System.Net.Security.SslPolicyErrors",
                "System.Net.Security.SslStream",
                "System.Net.Sockets.AddressFamily",
                "System.Net.Sockets.NetworkStream",
                "System.Net.Sockets.ProtocolType",
                "System.Net.Sockets.Socket",
                "System.Net.Sockets.SocketError",
                "System.Net.Sockets.SocketException",
                "System.Net.Sockets.SocketType",
                "System.Net.Sockets.TcpClient",
                "System.Net.Sockets.UnixDomainSocketEndPoint",
            ],
            Read(it =>
                it.TypeReferences.Select(it.GetTypeReference)
                    .Select(t => it.GetString(t.Namespace) + "." + it.GetString(t.Name))
                    .Where(n =>
                        n.StartsWith("System.Net", StringComparison.Ordinal)
                        || n.StartsWith("System.IO.Pipes", StringComparison.Ordinal)
                    )
                    .Distinct()
                    .ToArray()
            )
        );

    /// <summary>
    /// A door leads to a plugin's hosts or to an address that a person named. So it matters who makes one, who makes a judge,
    /// which gets one for the address in its settings, and who starts a whole second opinion or a command.
    /// </summary>
    [Fact]
    public void WhoMakesADoorOrAJudgeIsKnown() =>
        Same(
            [
                "CheckupCommand: Door.Of",
                "CheckupCommand: SecondOpinion.AddAsync",
                "HttpJudge: Door.ToWhatAPersonNamed",
                "JudgeCommand: JudgeRound.AskOnceAsync",
                "JudgeCommand: Judges.From",
                "JudgeCommand: SecondOpinion.MadeUpQuestion",
                "JudgeCommand: SecondOpinion.Questions",
                "Judges: HttpJudge.From",
                "LastWord: Door.Of",
                "Metadata: Program.get_Version",
                "NoteRenderer: Program.get_Version",
                "PluginList: Program.get_Version",
                "Program: JudgeCommand.RunAsync",
                "SecondOpinion: JudgeRound.RunAsync",
                "SecondOpinion: Judges.From",
                "Ways: Door.Of",
                "WeeklyCommand: SecondOpinion.AddAsync",
            ],
            Calls
                .All()
                .Where(u =>
                    u.Member
                        is "Door.Of"
                            or "Door.ToWhatAPersonNamed"
                            or "Door..ctor"
                            or "Judges.From"
                            or "HttpJudge.From"
                            or "HttpJudge..ctor"
                    || u.Member.Split('.')[0] is "SecondOpinion" or "JudgeCommand" or "JudgeRound" or "Program"
                        && !u.Member.Contains('<')
                )
                .Select(u => $"{u.By}: {u.Member}")
        );

    /// <summary>In the files that may open one: how often each of these is named. A second one is a new way.</summary>
    [Fact]
    public void WhoMayOpenAConnectionDoesItAsOftenAsWeKnow()
    {
        var ways = new Regex(
            @"\b(?:new\s+)?(?:Socket|TcpClient|SslStream|NetworkStream|SocketsHttpHandler|HttpClient|HttpMessageInvoker|HttpRequestMessage|X509Chain|Dns)\b(?=\s*[({.]|\s*$)|\.\s*(?:Connect|Send|SendTo|GetStream|AuthenticateAsClient)(?:Async)?\s*\(|\.\s*(?:Get|GetString|GetByteArray|Post|Put)Async\s*\(|\bnew\s*\(\s*new\b",
            RegexOptions.Multiline
        );
        Same(
            [
                "Outside/Door.cs: .ConnectAsync( 1",
                "Outside/Door.cs: .SendAsync( 1",
                "Outside/Door.cs: new HttpMessageInvoker 1",
                "Outside/Door.cs: new HttpRequestMessage 1",
                "Outside/Door.cs: new NetworkStream 1",
                "Outside/Door.cs: new Socket 1",
                "Outside/Door.cs: new SocketsHttpHandler 1",
                "Probes/Docker.cs: .ConnectAsync( 1",
                "Probes/Docker.cs: .GetByteArrayAsync( 1",
                "Probes/Docker.cs: SocketsHttpHandler 1",
                "Probes/Docker.cs: new NetworkStream 1",
                "Probes/Docker.cs: new Socket 1",
                "Probes/Docker.cs: new(new 1",
                "Probes/Web.cs: .AuthenticateAsClientAsync( 1",
                "Probes/Web.cs: .ConnectAsync( 1",
                "Probes/Web.cs: .GetStream( 1",
                "Probes/Web.cs: new SslStream 1",
                "Probes/Web.cs: new TcpClient 1",
            ],
            Sources
                .All()
                .Where(s => s.Name is "Outside/Door.cs" or "Probes/Docker.cs" or "Probes/Web.cs")
                .SelectMany(s =>
                    ways.Matches(s.Text).GroupBy(m => Shape(m.Value)).Select(g => $"{s.Name}: {g.Key} {g.Count()}")
                )
        );
    }
}
