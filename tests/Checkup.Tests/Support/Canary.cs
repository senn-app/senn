namespace Checkup.Tests.Support;

/// <summary>Made-up secrets, planted where real ones live. None may appear in anything the program puts out.</summary>
internal static class Canary
{
    public const string Marker = "CANARY";

    public static readonly string[] Values =
    [
        "AKIACANARY7EXAMPLE42",
        "ghp_CANARY0123456789abcdefghijklmnopqrst",
        "eyJhbGciOiJIUzI1NiJ9.CANARYJzdWIiOiIxIn0.c2lnbmF0dXJl",
        "-----BEGIN OPENSSH PRIVATE KEY-----\nCANARYb3BlbnNzaA\n-----END OPENSSH PRIVATE KEY-----",
        "postgres://app:CANARY-s3cr3t@db:5432/app",
    ];

    /// <summary>A secret with no shape the scrubber knows. Only not reading it keeps it out.</summary>
    public const string Plain = "hunter2hunter";

    public static void AssertNone(params string[] outputs) => Assert.All(outputs, o =>
        {
            Assert.DoesNotContain(Marker, o, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("hunter2", o, StringComparison.OrdinalIgnoreCase);
        });
}
