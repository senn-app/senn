using System.Text;
using Checkup.Json;

namespace Checkup.Notes;

/// <summary>
/// The page of portal/ with the data of one server in it: one file that opens without a network. It is inside the program, from
/// portal/built/own-server.html, and the build fails when the place for the data does not stand in it once (Checkup.csproj).
/// </summary>
internal static class ServerPage
{
    internal const string Resource = "own-server.html";

    /// <summary>The data goes between these two.</summary>
    private const string Opening = """<script type="application/json" id="files">""",
        Closing = "</script>";

    /// <summary>
    /// The whole page, in the bytes it has to have. The place is looked for in the empty page alone, before the data is there. So
    /// nothing that a server calls itself can be taken for it.
    /// </summary>
    public static byte[] With(ViewDocument view)
    {
        ReadOnlySpan<byte> page = Empty();
        var at = page.IndexOf(Encoding.UTF8.GetBytes(Opening + Closing)) + Opening.Length;
        var data = Encoding.UTF8.GetBytes(BlockJson.Of(ViewJson.Of(view, ViewJson.Compact.ViewDocument)));
        return [.. page[..at], .. data, .. page[at..]];
    }

    internal static byte[] Empty()
    {
        using var stream = typeof(ServerPage).Assembly.GetManifestResourceStream(Resource)!;
        var page = new byte[stream.Length];
        stream.ReadExactly(page);
        return page;
    }
}
