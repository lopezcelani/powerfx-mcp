namespace PowerFxValidator.Mcp.Models;

/// <summary>
/// A validation request. Only <see cref="Formula"/> is required; everything else is optional.
/// </summary>
public sealed record ValidationRequest(
    string? Formula,
    string? SchemaJson = null,
    string? Locale = null,
    string? ExpectedType = null,
    int? MaxDiagnostics = null,
    bool IncludeInvariant = false,
    string? ValidationMode = null);
