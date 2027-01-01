using System.Runtime.InteropServices;
using System.Text;

namespace Checkup.Crypto;

/// <summary>
/// Whether .NET will find an OpenSSL here that it can use. When it does not, the first use of TLS, of a hash or of a
/// random number of .NET ends the whole program at once, and no "catch" sees that. So everybody who needs TLS asks here
/// first, and says in the note what is missing. Nothing else needs OpenSSL: we have our own hash, and random numbers come
/// from the system.
/// </summary>
internal static class OpenSsl
{
    /// <summary>What .NET looks for, in its order. A test compares this with the .NET we build with.</summary>
    internal static readonly string[] Names = ["libssl.so.3", "libssl.so.1.1", "libssl.so.4"];

    /// <summary>
    /// Two of the many functions that .NET needs, one from each of the two libraries of OpenSSL. The second is not in
    /// versions before 1.1, which .NET cannot use. We do not ask for all of them, so a library that has these two and lacks
    /// another still ends the program. So does a file that is cut off, while it is loaded.
    /// </summary>
    internal static readonly string[] Needed = ["a2d_ASN1_OBJECT", "TLS_method"];

    /// <summary>In bytes. .NET does not look at a longer one, and code that .NET would not load is not ours to load either.</summary>
    private const int LongestVersion = 32;

    // The library stays loaded. .NET opens the same one, when somebody uses it.
    private static readonly Lazy<bool> Found = new(Look);

    public static bool IsThere() => Found.Value;

    /// <summary>.NET takes the first one that loads. When that one lacks something, it does not try the next.</summary>
    private static bool Look()
    {
        var first =
            Environment.GetEnvironmentVariable("DOTNET_OPENSSL_VERSION_OVERRIDE") is { } version
            && Encoding.UTF8.GetByteCount(version) <= LongestVersion
                ? new[] { "libssl.so." + version }
                : [];
        foreach (var name in first.Concat(Names))
        {
            if (NativeLibrary.TryLoad(name, out var library))
            {
                return Needed.All(function => NativeLibrary.TryGetExport(library, function, out _));
            }
        }

        return false;
    }
}
