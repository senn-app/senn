using System.Text.Json.Serialization;

namespace Checkup.Plugins.KnownHoles;

// What we read from Trivy. An answer about an image also holds its settings, its start command and how it was built, and
// each of them may hold a secret. There is no property for them here, nor for a title, a text or a link of a hole. The
// reader skips what has no property and never makes an object of it.

internal sealed record WireVersion(string? Version, WireList? VulnerabilityDB, WireList? JavaDB);

/// <param name="UpdatedAt">When the list was made, not when it was loaded.</param>
internal sealed record WireList(DateTimeOffset? UpdatedAt);

/// <summary>Without its form and without the id of the image it is no answer. ArtifactID looks like that id and is another one.</summary>
internal sealed record WireAnswer(
    [property: JsonRequired] int SchemaVersion,
    [property: JsonRequired] WireMetadata? Metadata,
    List<WireResult?>? Results
);

internal sealed record WireMetadata([property: JsonRequired] string? ImageID, WireSystem? OS);

/// <param name="EOSL">It gets no more updates.</param>
internal sealed record WireSystem(bool EOSL);

internal sealed record WireResult(List<WireHole?>? Vulnerabilities);

internal sealed record WireHole(
    string? VulnerabilityID,
    string? PkgName,
    string? InstalledVersion,
    string? FixedVersion,
    string? Severity
);

[JsonSerializable(typeof(WireVersion))]
[JsonSerializable(typeof(WireAnswer))]
internal sealed partial class TrivyJson : JsonSerializerContext;
