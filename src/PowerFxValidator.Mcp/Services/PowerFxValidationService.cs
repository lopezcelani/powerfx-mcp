using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.PowerFx;
using Microsoft.PowerFx.Core.Utils;
using Microsoft.PowerFx.Types;
using PowerFxValidator.Mcp.Configuration;
using PowerFxValidator.Mcp.Models;

namespace PowerFxValidator.Mcp.Services;

/// <summary>
/// Validates Power Fx expressions with the official Microsoft Power Fx engine.
///
/// Guarantees:
/// - Expressions are only parsed and type-checked (binding). The expression is
///   <b>never evaluated</b>: no Eval/EvalAsync calls, no values computed, no runtime
///   callbacks registered. The engine runs with <see cref="Features.PowerFxV1"/>.
/// - In the default <c>expression</c> mode, <see cref="ParserOptions.AllowsSideEffects"/>
///   is false, so behavior expressions are rejected at parse/bind time.
/// - In the optional <c>behavior</c> mode, behavior functions (<c>Set</c>, <c>Collect</c>,
///   <c>Patch</c>, …) are registered <i>for binding only</i> and side-effect expressions
///   are parsed and type-checked. Registration adds function metadata to the request-local
///   symbol table/config; nothing is executed and no values exist, because symbol
///   <b>values</b> (which would be required to run anything) are never created.
/// - Each request builds its own engine and symbol table, so concurrent requests
///   share no mutable engine state. Only immutable, pre-built schema types are reused.
/// </summary>
public sealed class PowerFxValidationService
{
    /// <summary>
    /// SDK error keys meaning "this validator could not resolve the reference".
    /// A formula failing <i>only</i> with these is classified <c>unsupported</c>, not
    /// <c>invalid</c>: the open-source engine cannot prove a host-specific symbol or
    /// function wrong, nor distinguish it from a naming error.
    /// </summary>
    private static readonly HashSet<string> UnresolvedReferenceCodes = new(StringComparer.Ordinal)
    {
        "ErrUnknownFunction",        // not recognized by the language engine at all
        "ErrUnimplementedFunction",  // recognized, but not implemented by this engine (often host-specific)
        "ErrInvalidName",            // identifier not resolvable in this validation scope
    };

    private readonly PowerFxOptions _options;
    private readonly PowerFxSchemaProvider _schemaProvider;
    private readonly ILogger<PowerFxValidationService> _logger;

    public PowerFxValidationService(
        PowerFxOptions options,
        PowerFxSchemaProvider schemaProvider,
        ILogger<PowerFxValidationService> logger)
    {
        _options = options;
        _schemaProvider = schemaProvider;
        _logger = logger;
    }

    public ValidationResult Validate(ValidationRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var scope = EffectiveScope(request.ValidationMode);
        try
        {
            return ValidateCore(request, scope);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // An internal failure must never crash the MCP server or leak stack traces to the client.
            _logger.LogError(ex, "Internal error while validating formula.");
            return new ValidationResult(false, ValidationResult.StatusInternalError, scope, null,
            [
                new Diagnostic(Diagnostic.SeverityInternal, "internal-error",
                    $"An internal error occurred while validating the formula ({ex.GetType().Name}). See the server's stderr log for details."),
            ]);
        }
    }

    /// <summary>The scope reported in results: only an explicit, valid "behavior" selects behavior mode.</summary>
    private static string EffectiveScope(string? validationMode) =>
        string.Equals(validationMode?.Trim(), ValidationModeBehavior, StringComparison.OrdinalIgnoreCase)
            ? ValidationResult.ScopeBehavior
            : ValidationResult.ScopeExpression;

    private const string ValidationModeExpression = "expression";
    private const string ValidationModeBehavior = "behavior";

    private ValidationResult ValidateCore(ValidationRequest request, string scope)
    {
        var formula = request.Formula;

        if (string.IsNullOrWhiteSpace(formula))
        {
            return Invalid("empty-formula", "The formula is empty. Provide a Power Fx expression to validate.", scope);
        }

        formula = formula.Trim();
        if (formula.Length > _options.MaxFormulaLength)
        {
            return Invalid("limit-exceeded",
                $"The formula is {formula.Length:N0} characters; the maximum is {_options.MaxFormulaLength:N0}.", scope);
        }

        // 1. Validation mode: expression (default, side effects disabled) | behavior (static check only).
        var behaviorMode = scope == ValidationResult.ScopeBehavior;
        var rawMode = request.ValidationMode?.Trim();
        if (!string.IsNullOrEmpty(rawMode)
            && !string.Equals(rawMode, ValidationModeExpression, StringComparison.OrdinalIgnoreCase)
            && !behaviorMode)
        {
            return Invalid("invalid-validation-mode",
                $"Unknown validationMode '{request.ValidationMode}'. Use 'expression' (default) or 'behavior'.", scope);
        }

        // 2. Locale. An unusable locale is a caller-input problem, reported as a Schema-class diagnostic.
        var locale = (request.Locale ?? _options.DefaultLocale)?.Trim();
        if (string.IsNullOrEmpty(locale))
        {
            locale = _options.DefaultLocale;
        }
        if (!TryGetCulture(locale, out var culture))
        {
            return Invalid("invalid-locale", $"Unknown locale '{locale}'. Use a BCP-47 name such as 'en-US' or 'es-ES'.", scope);
        }

        // 3. Merge schemas: project base (read-only, cached) + inline definitions.
        //    Merge policy: inline definitions replace a base symbol with the same name
        //    (case-insensitive) as a whole; fields of base symbols are never partially overridden.
        var symbolDefinitions = new List<SymbolDefinition>(_schemaProvider.BaseSymbols);

        if (!string.IsNullOrWhiteSpace(request.SchemaJson))
        {
            var inline = new PowerFxSchemaBuilder(_options).Parse(request.SchemaJson, "inline schema");
            if (inline.Errors.Count > 0)
            {
                return new ValidationResult(false, ValidationResult.StatusSchemaError, scope, null, inline.Errors);
            }

            MergeSymbols(symbolDefinitions, inline.Symbols);
        }

        // 4. Optional expected result type: a scalar/type keyword, or a JSON type
        //    definition for structural Record/Table/OptionSet comparison (SDK-checked).
        var expectedType = request.ExpectedType?.Trim();
        FormulaType? expectedFormulaType = null;
        var expectedIsRecord = false;
        var expectedIsTable = false;
        if (!string.IsNullOrEmpty(expectedType))
        {
            if (expectedType.StartsWith('{'))
            {
                var structural = new PowerFxSchemaBuilder(_options).ParseExpectedType(expectedType, "expectedType", out var typeErrors);
                if (structural is null)
                {
                    return new ValidationResult(false, ValidationResult.StatusInvalid, scope, null,
                        typeErrors.Count > 0 ? typeErrors :
                        [
                            new Diagnostic(Diagnostic.SeveritySchema, "invalid-expected-type",
                                $"expectedType JSON could not be converted to a Power Fx type. Use a type name, 'Record', 'Table', or an object like {{\"type\":\"Record\",\"fields\":{{\"a\":\"Number\"}}}}."),
                        ]);
                }

                expectedFormulaType = structural;
            }
            else if (!TryMapExpectedType(expectedType, ref expectedFormulaType, ref expectedIsRecord, ref expectedIsTable))
            {
                return Invalid("invalid-expected-type",
                    $"Unknown expectedType '{expectedType}'. Supported: {string.Join(", ", ExpectedTypeNames)}. " +
                    "Or pass a JSON type definition such as {\"type\":\"Table\",\"fields\":{\"a\":\"Number\"}}.", scope);
            }
        }

        // 5. Fresh, request-local engine + symbol table: no shared mutable state across requests.
        //    Behavior mode registers Set/mutation functions for binding only — never execution.
        var config = new PowerFxConfig(Features.PowerFxV1);
        if (behaviorMode)
        {
            config.EnableSetFunction();
        }

        var engine = new RecalcEngine(config);
        var symbolTable = new SymbolTable();
        if (behaviorMode)
        {
            symbolTable.EnableMutationFunctions();
        }

        foreach (var definition in symbolDefinitions)
        {
            if (definition.OptionSet is not null)
            {
                symbolTable.AddOptionSet(definition.OptionSet, new DName(definition.Name));
            }
            else
            {
                // Behavior mode treats schema symbols as mutable app state (Set/Collect
                // targets); expression mode keeps them immutable, as before. No symbol
                // values are ever created, so nothing can be modified.
                symbolTable.AddVariable(definition.Name, definition.Type, mutable: behaviorMode);
            }
        }

        var parserOptions = new ParserOptions(culture, allowsSideEffects: behaviorMode, maxExpressionLength: _options.MaxFormulaLength);

        var check = new CheckResult(engine)
            .SetText(formula, parserOptions)
            .SetBindingInfo(symbolTable);

        if (expectedFormulaType is not null)
        {
            check = check.SetExpectedReturnValue(expectedFormulaType, allowCoerceTo: false);
        }

        // 6. Apply binding. ApplyErrors() surfaces parse + binding diagnostics from the SDK itself;
        //    nothing here evaluates the expression.
        check.ApplyErrors();

        // Optional canonical (locale-invariant) form of the formula, computed by the SDK.
        // Only requested explicitly to keep responses compact by default.
        var invariantFormula = request.IncludeInvariant ? check.ApplyGetInvariant() : null;

        var diagnostics = new List<Diagnostic>();
        foreach (var error in check.Errors.OfType<ExpressionError>())
        {
            diagnostics.Add(new Diagnostic(
                Severity: error.IsWarning ? Diagnostic.SeverityWarning : Diagnostic.SeverityError,
                Code: string.IsNullOrEmpty(error.MessageKey) ? null : error.MessageKey,
                Message: error.Message,
                Start: error.Span?.Min,
                End: error.Span?.Lim));
        }

        if (check.IsSuccess && expectedIsRecord && check.ReturnType is not RecordType)
        {
            return ReturnTypeMismatch(check, expectedType!, scope, invariantFormula);
        }

        if (check.IsSuccess && expectedIsTable && check.ReturnType is not TableType)
        {
            return ReturnTypeMismatch(check, expectedType!, scope, invariantFormula);
        }

        if (check.IsSuccess)
        {
            return BuildResult(FriendlyTypeName(check.ReturnType), diagnostics, request.MaxDiagnostics, invariantFormula,
                ValidationResult.StatusValid, scope);
        }

        // Distinguish "proven invalid" from "references this validator cannot resolve".
        var status = ClassifySdkDiagnostics(diagnostics);

        // On an expected-type mismatch the actual type is the caller's most useful hint;
        // for other failures it is unknown and stays null (unchanged contract).
        var failedReturnType = expectedFormulaType is not null && check.ReturnType is not null
            ? FriendlyTypeName(check.ReturnType)
            : null;

        return BuildResult(failedReturnType, diagnostics, request.MaxDiagnostics, invariantFormula, status, scope);
    }

    /// <summary>
    /// Classifies a failed SDK check: <c>unsupported</c> when every error is an
    /// unresolved-reference diagnostic (the validator cannot prove the formula wrong);
    /// <c>invalid</c> as soon as any proven language-rule violation is present.
    /// </summary>
    private static string ClassifySdkDiagnostics(List<Diagnostic> diagnostics)
    {
        var errors = diagnostics.Where(d => d.Severity == Diagnostic.SeverityError).ToList();
        if (errors.Count > 0 && errors.All(d => d.Code is not null && UnresolvedReferenceCodes.Contains(d.Code)))
        {
            return ValidationResult.StatusUnsupported;
        }

        return ValidationResult.StatusInvalid;
    }

    private ValidationResult ReturnTypeMismatch(CheckResult check, string expectedType, string scope, string? invariantFormula = null)
    {
        var actual = FriendlyTypeName(check.ReturnType);
        return new ValidationResult(false, ValidationResult.StatusInvalid, scope, actual,
        [
            new Diagnostic(Diagnostic.SeverityError, "return-type-mismatch",
                $"The formula returns {actual} but expectedType is '{expectedType}'."),
        ],
        invariantFormula);
    }

    private ValidationResult BuildResult(string? returnTypeName, List<Diagnostic> diagnostics, int? requestedMaxDiagnostics, string? invariantFormula, string status, string scope)
    {
        var maxDiagnostics = requestedMaxDiagnostics is > 0
            ? Math.Min(requestedMaxDiagnostics.Value, _options.CapMaxDiagnostics)
            : Math.Min(_options.DefaultMaxDiagnostics, _options.CapMaxDiagnostics);

        if (diagnostics.Count > maxDiagnostics)
        {
            var total = diagnostics.Count;
            var visible = diagnostics.Take(maxDiagnostics).ToList();
            visible.Add(new Diagnostic(Diagnostic.SeverityWarning, "truncated",
                $"Showing {maxDiagnostics} of {total} diagnostics; {total - maxDiagnostics} suppressed. Increase maxDiagnostics (up to {_options.CapMaxDiagnostics}) to see more."));
            diagnostics = visible;
        }

        return new ValidationResult(
            Valid: status == ValidationResult.StatusValid,
            Status: status,
            ValidationScope: scope,
            ReturnType: returnTypeName,
            Diagnostics: diagnostics,
            InvariantFormula: invariantFormula);
    }

    private static void MergeSymbols(List<SymbolDefinition> target, IReadOnlyList<SymbolDefinition> inlineSymbols)
    {
        foreach (var inline in inlineSymbols)
        {
            var index = target.FindIndex(s => string.Equals(s.Name, inline.Name, StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
            {
                target[index] = inline; // whole-symbol override, never field-level merge
            }
            else
            {
                target.Add(inline);
            }
        }
    }

    private static bool TryGetCulture(string locale, out CultureInfo culture)
    {
        try
        {
            culture = CultureInfo.GetCultureInfo(locale);
            return true;
        }
        catch (CultureNotFoundException)
        {
            culture = CultureInfo.InvariantCulture;
            return false;
        }
    }

    /// <summary>Scalar/keyword names accepted by <c>expectedType</c>, for error messages.</summary>
    public static IReadOnlyList<string> ExpectedTypeNames { get; } =
    [
        "Text", "Number", "Decimal", "Boolean", "Date", "DateTime", "DateTimeNoTimeZone", "Time", "Guid",
        "Color", "Hyperlink", "UntypedObject", "Blob", "Blank", "Record", "Table",
    ];

    private static bool TryMapExpectedType(string expectedType, ref FormulaType? formulaType, ref bool isRecord, ref bool isTable)
    {
        if (expectedType.Equals("UntypedObject", StringComparison.OrdinalIgnoreCase))
        {
            formulaType = FormulaType.UntypedObject;
            return true;
        }

        switch (expectedType.ToUpperInvariant())
        {
            case "TEXT" or "STRING": formulaType = FormulaType.String; return true;
            case "NUMBER": formulaType = FormulaType.Number; return true;
            case "DECIMAL": formulaType = FormulaType.Decimal; return true;
            case "BOOLEAN" or "BOOL": formulaType = FormulaType.Boolean; return true;
            case "DATE": formulaType = FormulaType.Date; return true;
            case "DATETIME": formulaType = FormulaType.DateTime; return true;
            case "DATETIMENOTIMEZONE": formulaType = FormulaType.DateTimeNoTimeZone; return true;
            case "TIME": formulaType = FormulaType.Time; return true;
            case "GUID": formulaType = FormulaType.Guid; return true;
            case "COLOR": formulaType = FormulaType.Color; return true;
            case "HYPERLINK": formulaType = FormulaType.Hyperlink; return true;
            case "BLOB": formulaType = FormulaType.Blob; return true;
            case "BLANK": formulaType = FormulaType.Blank; return true;
            case "RECORD": isRecord = true; return true;
            case "TABLE": isTable = true; return true;
            default: return false;
        }
    }

    private static ValidationResult Invalid(string code, string message, string scope) => new(
        false,
        ValidationResult.StatusInvalid,
        scope,
        null,
        [new Diagnostic(Diagnostic.SeveritySchema, code, message)]);

    /// <summary>
    /// Maps a Power Fx <see cref="FormulaType"/> to the schema contract's type names
    /// (e.g. <c>StringType</c> is reported as "Text"), keeping responses compact.
    /// </summary>
    internal static string FriendlyTypeName(FormulaType type)
    {
        if (type is TableType)
        {
            return "Table";
        }

        if (type is RecordType)
        {
            return "Record";
        }

        if (type is OptionSetValueType)
        {
            return "OptionSet";
        }

        if (type is UntypedObjectType)
        {
            return "UntypedObject";
        }

        var name = type.ToString();
        if (name is null)
        {
            return "Unknown";
        }

        // Types whose ToString() prints the full CLR name (e.g. "…DeferredType")
        // are reported by their simple name.
        if (name.Contains('.'))
        {
            name = name[(name.LastIndexOf('.') + 1)..];
        }

        return name switch
        {
            "String" => "Text",
            "Number" => "Number",
            "Decimal" => "Decimal",
            "Boolean" => "Boolean",
            "Date" => "Date",
            "Time" => "Time",
            "DateTime" => "DateTime",
            "DateTimeNoTimeZone" => "DateTimeNoTimeZone",
            "Guid" => "Guid",
            "Blank" => "Blank",
            "Color" => "Color",
            "Hyperlink" => "Hyperlink",
            "Blob" => "Blob",
            "Void" => "Void",
            var other => other,
        };
    }
}
