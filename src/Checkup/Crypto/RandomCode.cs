namespace Checkup.Crypto;

/// <summary>
/// A code that nobody can guess. A new Guid takes its bits from the system's own secure source, while
/// RandomNumberGenerator goes through libssl.
/// </summary>
internal static class RandomCode
{
    /// <summary>64 random bits, as 16 hex digits. The six bits of a Guid that are always the same are not among them.</summary>
    public static string Next()
    {
        var digits = Guid.NewGuid().ToString("N");
        return digits[..8] + digits[^8..];
    }
}
