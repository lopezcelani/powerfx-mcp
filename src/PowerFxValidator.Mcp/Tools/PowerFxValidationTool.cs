using System.ComponentModel;
using ModelContextProtocol.Server;
using PowerFxValidator.Mcp.Models;
using PowerFxValidator.Mcp.Services;

namespace PowerFxValidator.Mcp.Tools;

/// <summary>
/// Exposes the single MCP tool: <c>powerfx_validate</c>.
/// Kept deliberately to one tool; schema building, locale handling, expected-type
/// enforcement, validation modes and diagnostic shaping all happen inside
/// <see cref="PowerFxValidationService"/>.
/// </summary>
[McpServerToolType]
public sealed class PowerFxValidationTool(PowerFxValidationService validationService)
{
    [McpServerTool(Name = "powerfx_validate", Destructive = false, Idempotent = true, ReadOnly = true)]
    [Description("Validates a Microsoft Power Fx expression with the official Power Fx engine (parse + type check; never executes it). " +
        "Returns valid, status (valid | invalid | unsupported | schema-error | internal-error), validationScope, the inferred returnType, and diagnostics. " +
        "Optionally pass schemaJson to declare variables/records/tables/option sets the formula may reference, locale (default en-US), " +
        "expectedType (type name or JSON type definition) to enforce the result type, and validationMode 'behavior' to statically check " +
        "behavior expressions (Set/Collect/Patch) — still never executed.")]
    public ValidationResult ValidatePowerFx(
        [Description("Power Fx expression to validate.")] string formula,
        [Description("Optional JSON: { \"symbols\": { \"Name\": <type> } } where <type> is \"Text\" | \"Number\" | \"Decimal\" | \"Boolean\" | " +
            "\"Date\" | \"DateTime\" | \"DateTimeNoTimeZone\" | \"Time\" | \"Guid\" | \"Color\" | \"Hyperlink\" | \"UntypedObject\" | \"Blob\" | \"Blank\" | " +
            "{ \"type\": \"Record\"|\"Table\", \"fields\": { ... } } | { \"type\": \"OptionSet\", \"options\": [ ... ] }. " +
            "Nested records/tables allowed. Overrides same-named symbols of the project schema (powerfx.schema.json) as a whole.")] string? schemaJson = null,
        [Description("Optional formula locale (BCP-47), e.g. 'en-US' (default) or 'es-ES'. Affects decimal, argument and chaining separators.")] string? locale = null,
        [Description("Optional expected result type: Text, Number, Decimal, Boolean, Date, DateTime, DateTimeNoTimeZone, Time, Guid, Color, Hyperlink, " +
            "UntypedObject, Blob, Blank, Record, Table; or a JSON type definition (e.g. {\"type\":\"Table\",\"fields\":{\"a\":\"Number\"}}) for structural checking.")] string? expectedType = null,
        [Description("Optional maximum number of diagnostics returned (default 10, hard cap 20).")] int? maxDiagnostics = null,
        [Description("Optional: when true, also return the locale-invariant (canonical) form of the formula.")] bool includeInvariant = false,
        [Description("Optional validation mode: 'expression' (default — core Power Fx expressions, side effects disabled) or " +
            "'behavior' — statically checks behavior expressions (Set, Collect, Patch, chained statements) including argument types and mutable targets. " +
            "Behavior mode only parses and binds; nothing is ever executed.")] string? validationMode = null,
        CancellationToken cancellationToken = default)
    {
        return validationService.Validate(new ValidationRequest(formula, schemaJson, locale, expectedType, maxDiagnostics, includeInvariant, validationMode), cancellationToken);
    }
}
