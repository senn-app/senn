using System.Text.Json;

namespace Checkup.Notes;

/// <summary>What an error means for somebody who does not know .NET.</summary>
internal static class Fault
{
    /// <summary>null: we have no words for it. Never its message, which may quote what we read.</summary>
    public static string? InWords(Exception e) =>
        e switch
        {
            UnauthorizedAccessException => Wording.Say("fault.not_allowed"),
            IOException => Wording.Say("fault.files"),
            JsonException or FormatException => Wording.Say("fault.form"),
            _ => null,
        };
}
