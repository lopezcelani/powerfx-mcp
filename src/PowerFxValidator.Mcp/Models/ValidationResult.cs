using System.Text.Json.Serialization;

namespace PowerFxValidator.Mcp.Models;

/// <summary>
/// Compact, structured validation result returned by the <c>powerfx_validate</c> tool.
/// Successful responses carry only <c>valid</c>, <c>status</c>, <c>validationScope</c>,
/// <c>returnType</c> and (usually empty) diagnostics.
///
/// <para><c>valid</c> keeps its original meaning: <c>true</c> only when the selected
/// validator checked the formula and found no errors. It is never <c>true</c> when the
/// formula could not be verified.</para>
///
/// <para><c>status</c> explains <i>why</i> <c>valid</c> has its value:</para>
/// <list type="bullet">
/// <item><c>valid</c> — checked and accepted by the selected validator.</item>
/// <item><c>invalid</c> — checked and rejected (syntax, type or request-input error).</item>
/// <item><c>unsupported</c> — checked, but every error is an unresolved reference
/// (<c>ErrUnknownFunction</c>, <c>ErrUnimplementedFunction</c>, <c>ErrInvalidName</c>):
/// the validator cannot prove the formula wrong — it may reference host-specific
/// symbols/functions or contain a naming error. Not proof of a Power Apps error.</item>
/// <item><c>schema-error</c> — the supplied schema was invalid; the formula was not checked.</item>
/// <item><c>internal-error</c> — unexpected server failure; the formula was not checked.</item>
/// </list>
///
/// <para><c>validationScope</c> echoes the mode that produced the result:
/// <c>expression</c> (default, side effects disabled) or <c>behavior</c>
/// (behavior expressions parsed and bound, never executed).</para>
/// </summary>
public sealed record ValidationResult(
    [property: JsonPropertyName("valid")] bool Valid,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("validationScope")] string ValidationScope,
    [property: JsonPropertyName("returnType")] string? ReturnType,
    [property: JsonPropertyName("diagnostics")] IReadOnlyList<Diagnostic> Diagnostics,
    [property: JsonPropertyName("invariantFormula")] string? InvariantFormula = null)
{
    public const string StatusValid = "valid";
    public const string StatusInvalid = "invalid";
    public const string StatusUnsupported = "unsupported";
    public const string StatusSchemaError = "schema-error";
    public const string StatusInternalError = "internal-error";

    public const string ScopeExpression = "expression";
    public const string ScopeBehavior = "behavior";
}

/// <summary>
/// A single diagnostic message. Positions are character offsets into the formula
/// (<c>start</c> inclusive, <c>end</c> exclusive, UTF-16 code units) and are only
/// populated where the Power Fx SDK provides them.
///
/// Severity values:
/// <list type="bullet">
/// <item><c>Error</c>   — the formula failed Power Fx parse or binding.</item>
/// <item><c>Warning</c> — non-blocking Power Fx diagnostic (e.g. suspicious construct), or a result-truncation notice.</item>
/// <item><c>Schema</c>  — the supplied or project schema definition is invalid; the formula was not checked.</item>
/// <item><c>Internal</c> — an unexpected server-side failure; the formula was not checked.</item>
/// </list>
///
/// Code values are never invented: SDK diagnostics carry the SDK's own <c>MessageKey</c>
/// (e.g. <c>ErrInvalidName</c>, <c>ErrUnimplementedFunction</c>), while server-generated
/// diagnostics use lowercase-hyphen codes (<c>invalid-json</c>, <c>unsupported-type</c>,
/// <c>invalid-locale</c>, <c>limit-exceeded</c>, …) and always a non-<c>Error</c> severity.
/// </summary>
public sealed record Diagnostic(
    [property: JsonPropertyName("severity")] string Severity,
    [property: JsonPropertyName("code")] string? Code,
    [property: JsonPropertyName("message")] string Message,
    [property: JsonPropertyName("start")] int? Start = null,
    [property: JsonPropertyName("end")] int? End = null)
{
    public const string SeverityError = "Error";
    public const string SeverityWarning = "Warning";
    public const string SeveritySchema = "Schema";
    public const string SeverityInternal = "Internal";
}
