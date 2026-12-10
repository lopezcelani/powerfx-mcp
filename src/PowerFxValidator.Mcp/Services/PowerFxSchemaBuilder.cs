using System.Globalization;
using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.PowerFx;
using Microsoft.PowerFx.Core.Utils;
using Microsoft.PowerFx.Types;
using PowerFxValidator.Mcp.Configuration;
using PowerFxValidator.Mcp.Models;

namespace PowerFxValidator.Mcp.Services;

/// <summary>
/// Recursively translates a JSON schema document into official Power Fx types
/// (<see cref="RecordType"/>, <see cref="TableType"/>, <see cref="FormulaType"/>).
///
/// Contract:
/// <code>
/// { "symbols": {
///     "&lt;name&gt;": "&lt;scalar type&gt;"
///       | { "type": "Record"|"Table", "fields": { ... } }
///       | { "type": "OptionSet", "options": [ "&lt;option&gt;", ... ] } } }
/// </code>
/// For a Table definition, <c>fields</c> describes the schema of each row. Field values
/// may themselves be nested Record/Table definitions to any supported depth.
/// Column names may contain spaces or special characters; they are referenced in
/// formulas as <c>Record.'Field name'</c>.
///
/// This builder performs no data inference: it is purely metadata-driven.
/// </summary>
public sealed class PowerFxSchemaBuilder(PowerFxOptions options)
{
    private const string Severity = Diagnostic.SeveritySchema;

    /// <summary>Parses a schema JSON string. Never throws for content problems; reports them as errors.</summary>
    public SchemaParseResult Parse(string? schemaJson, string source)
    {
        if (string.IsNullOrWhiteSpace(schemaJson))
        {
            return new SchemaParseResult([], []);
        }

        if (System.Text.Encoding.UTF8.GetByteCount(schemaJson) > options.MaxSchemaJsonSize)
        {
            return Fail("limit-exceeded",
                $"Schema JSON is {System.Text.Encoding.UTF8.GetByteCount(schemaJson):N0} bytes; the maximum is {options.MaxSchemaJsonSize:N0} ({source}).");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(schemaJson);
        }
        catch (JsonException ex)
        {
            return Fail("invalid-json", $"Schema JSON is not valid JSON: {ex.Message} ({source}).");
        }

        using (document)
        {
            return ParseDocument(document.RootElement, source);
        }
    }

    /// <summary>
    /// Builds a single type from an <c>expectedType</c> JSON object
    /// (e.g. <c>{"type":"Record","fields":{...}}</c>) for structural return-type
    /// validation. Returns null (with errors) when the definition is invalid.
    /// The same limits and diagnostics as schema types apply.
    /// </summary>
    public FormulaType? ParseExpectedType(string? typeJson, string source, out IReadOnlyList<Diagnostic> errors)
    {
        errors = [];
        if (string.IsNullOrWhiteSpace(typeJson))
        {
            return null;
        }

        if (System.Text.Encoding.UTF8.GetByteCount(typeJson) > options.MaxSchemaJsonSize)
        {
            errors = [Schema("limit-exceeded",
                $"expectedType JSON is {System.Text.Encoding.UTF8.GetByteCount(typeJson):N0} bytes; the maximum is {options.MaxSchemaJsonSize:N0} ({source}).")];
            return null;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(typeJson);
        }
        catch (JsonException ex)
        {
            errors = [Schema("invalid-json", $"expectedType is not valid JSON: {ex.Message} ({source}).")];
            return null;
        }

        using (document)
        {
            var typeErrors = new List<Diagnostic>();
            var totalFields = 0;
            var type = BuildType(document.RootElement, "expectedType", depth: 1, typeErrors, ref totalFields);
            errors = typeErrors;
            return typeErrors.Count == 0 ? type : null;
        }
    }

    private SchemaParseResult ParseDocument(JsonElement root, string source)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return Fail("invalid-schema", $"Schema root must be a JSON object ({source}).");
        }

        if (!root.TryGetProperty("symbols", out var symbolsElement))
        {
            // An empty schema is valid and contributes no symbols.
            return new SchemaParseResult([], []);
        }

        if (symbolsElement.ValueKind != JsonValueKind.Object)
        {
            return Fail("invalid-schema", $"'symbols' must be a JSON object ({source}).");
        }

        var errors = new List<Diagnostic>();
        var symbols = new List<SymbolDefinition>();
        var seenSymbolNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var totalFields = 0;

        foreach (var property in symbolsElement.EnumerateObject())
        {
            if (symbols.Count >= options.MaxSymbols)
            {
                errors.Add(Schema("limit-exceeded", $"Schema contains more than {options.MaxSymbols} symbols; remaining symbols ignored ({source})."));
                break;
            }

            var name = property.Name;
            if (!IsValidSymbolName(name))
            {
                errors.Add(Schema("invalid-name",
                    $"Symbol name '{name}' is not a valid Power Fx identifier. Use letters, digits and underscores, starting with a letter or underscore ({source})."));
                continue;
            }

            if (IsReservedSymbolName(name))
            {
                errors.Add(Schema("reserved-name",
                    $"Symbol name '{name}' is a reserved Power Fx word and cannot be used as a top-level symbol ({source})."));
                continue;
            }

            if (!seenSymbolNames.Add(name))
            {
                errors.Add(Schema("duplicate-symbol", $"Duplicate symbol '{name}' ({source})."));
                continue;
            }

            var typeErrors = new List<Diagnostic>();
            var type = BuildType(property.Value, $"symbols.{name}", depth: 1, typeErrors, ref totalFields);

            if (typeErrors.Count == 0 && type is not null)
            {
                // Option-set symbols also carry the OptionSet instance needed to
                // register them in a per-request symbol table (logical = display name).
                var optionSet = type is OptionSetValueType optionSetType ? RebuildOptionSet(optionSetType) : null;
                symbols.Add(new SymbolDefinition(name, type, optionSet));
            }
            else
            {
                errors.AddRange(typeErrors);
            }
        }

        return errors.Count > 0
            ? new SchemaParseResult([], errors)
            : new SchemaParseResult(symbols, []);
    }

    /// <summary>
    /// Recursively builds a <see cref="FormulaType"/> from a schema type definition.
    /// Returns null (after collecting errors) when the subtree is invalid.
    /// </summary>
    private FormulaType? BuildType(JsonElement element, string path, int depth, List<Diagnostic> errors, ref int totalFields)
    {
        if (depth > options.MaxSchemaDepth)
        {
            errors.Add(Schema("depth-exceeded", $"Schema nesting at '{path}' exceeds the maximum depth of {options.MaxSchemaDepth}."));
            return null;
        }

        if (element.ValueKind == JsonValueKind.String)
        {
            return TryMapScalar(element.GetString(), path, errors, out var scalar) ? scalar : null;
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            errors.Add(Schema("invalid-schema",
                $"Type definition at '{path}' must be a scalar type name or an object with 'type' and 'fields'."));
            return null;
        }

        if (!element.TryGetProperty("type", out var typeElement) || typeElement.ValueKind != JsonValueKind.String)
        {
            errors.Add(Schema("invalid-schema", $"Type definition at '{path}' is missing the required 'type' property."));
            return null;
        }

        var kind = typeElement.GetString();
        if (string.Equals(kind, "OptionSet", StringComparison.OrdinalIgnoreCase))
        {
            return BuildOptionSet(element, path, errors);
        }

        bool isTable;
        if (string.Equals(kind, "Record", StringComparison.OrdinalIgnoreCase))
        {
            isTable = false;
        }
        else if (string.Equals(kind, "Table", StringComparison.OrdinalIgnoreCase))
        {
            isTable = true;
        }
        else
        {
            errors.Add(Schema("unsupported-type",
                $"'{kind}' at '{path}' is not a supported type. Supported: {string.Join(", ", SupportedTypeNames)}."));
            return null;
        }

        if (!element.TryGetProperty("fields", out var fieldsElement))
        {
            errors.Add(Schema("invalid-schema", $"Definition at '{path}' of type '{kind}' is missing the required 'fields' object."));
            return null;
        }

        if (fieldsElement.ValueKind != JsonValueKind.Object)
        {
            errors.Add(Schema("invalid-schema", $"'fields' at '{path}' must be a JSON object."));
            return null;
        }

        var fieldErrors = new List<Diagnostic>();
        var fields = new List<NamedFormulaType>();
        var seenFieldNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var field in fieldsElement.EnumerateObject())
        {
            if (totalFields >= options.MaxFieldsPerSchema)
            {
                errors.Add(Schema("limit-exceeded", $"Schema contains more than {options.MaxFieldsPerSchema} fields in total ({path})."));
                break;
            }

            var fieldName = field.Name;
            if (!IsValidFieldName(fieldName))
            {
                fieldErrors.Add(Schema("invalid-name",
                    $"Field name '{fieldName}' at '{path}' is not usable: names must be non-empty, at most 100 characters, without leading/trailing whitespace and without quotes or control characters."));
                continue;
            }

            if (!seenFieldNames.Add(fieldName))
            {
                fieldErrors.Add(Schema("duplicate-symbol", $"Duplicate field '{fieldName}' at '{path}'."));
                continue;
            }

            totalFields++;
            var fieldType = BuildType(field.Value, $"{path}.fields.{fieldName}", depth + 1, fieldErrors, ref totalFields);
            if (fieldType is not null)
            {
                fields.Add(new NamedFormulaType(fieldName, fieldType));
            }
        }

        if (fields.Count == 0 && fieldErrors.Count == 0)
        {
            fieldErrors.Add(Schema("empty-fields",
                $"Definition at '{path}' of type '{kind}' must contain at least one field."));
        }

        if (fieldErrors.Count > 0)
        {
            errors.AddRange(fieldErrors);
            return null;
        }

        return isTable
            ? fields.Aggregate(TableType.Empty(), (t, f) => t.Add(f))
            : fields.Aggregate(RecordType.Empty(), (r, f) => r.Add(f));
    }

    /// <summary>
    /// Builds an option set from <c>{ "type": "OptionSet", "options": [...] }</c>.
    /// Option names are validated like field names; logical and display names are
    /// identical, so <c>MySet.OptionA</c> references the option directly.
    /// The optional <c>"name"</c> sets the option set's identity (default: the
    /// definition's own symbol/field name) — option sets with the same name and
    /// options are interchangeable, so a field can share a top-level option set's
    /// identity by declaring the same <c>name</c> and <c>options</c>.
    /// </summary>
    private FormulaType? BuildOptionSet(JsonElement element, string path, List<Diagnostic> errors)
    {
        var defaultName = path[(path.LastIndexOf('.') + 1)..];
        var optionSetName = defaultName;
        if (element.TryGetProperty("name", out var nameElement))
        {
            if (nameElement.ValueKind != JsonValueKind.String || !IsValidFieldName(nameElement.GetString() ?? string.Empty))
            {
                errors.Add(Schema("invalid-name",
                    $"OptionSet 'name' at '{path}' must be a non-empty string of at most 100 characters, without leading/trailing whitespace and without quotes or control characters."));
                return null;
            }

            optionSetName = nameElement.GetString();
        }

        if (!element.TryGetProperty("options", out var optionsElement) || optionsElement.ValueKind != JsonValueKind.Array)
        {
            errors.Add(Schema("invalid-schema", $"OptionSet at '{path}' requires an 'options' array of option names."));
            return null;
        }

        var optionErrors = new List<Diagnostic>();
        var seenOptions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var optionsBuilder = ImmutableDictionary.CreateBuilder<DName, DName>();

        foreach (var option in optionsElement.EnumerateArray())
        {
            if (optionsBuilder.Count >= options.MaxOptionsPerOptionSet)
            {
                optionErrors.Add(Schema("limit-exceeded",
                    $"OptionSet at '{path}' contains more than {options.MaxOptionsPerOptionSet} options; remaining options ignored."));
                break;
            }

            var optionName = option.ValueKind == JsonValueKind.String ? option.GetString() : null;
            if (optionName is null || !IsValidFieldName(optionName))
            {
                optionErrors.Add(Schema("invalid-name",
                    $"Option name at '{path}' is not usable: options must be non-empty strings, at most 100 characters, without leading/trailing whitespace and without quotes or control characters."));
                continue;
            }

            if (!seenOptions.Add(optionName))
            {
                optionErrors.Add(Schema("duplicate-symbol", $"Duplicate option '{optionName}' at '{path}'."));
                continue;
            }

            optionsBuilder.Add(new DName(optionName), new DName(optionName));
        }

        if (optionsBuilder.Count == 0 && optionErrors.Count == 0)
        {
            optionErrors.Add(Schema("empty-options", $"OptionSet at '{path}' must contain at least one option."));
        }

        if (optionErrors.Count > 0)
        {
            errors.AddRange(optionErrors);
            return null;
        }

        return new OptionSet(optionSetName, optionsBuilder.ToImmutable()).FormulaType;
    }

    /// <summary>Reconstructs the OptionSet instance for a top-level symbol from its type.</summary>
    private static OptionSet? RebuildOptionSet(OptionSetValueType type)
    {
        var options = type.LogicalNames
            .ToImmutableDictionary(n => new DName((string)n), n => new DName((string)n));
        return new OptionSet(type.OptionSetName, options);
    }

    private bool TryMapScalar(string? raw, string path, List<Diagnostic> errors, out FormulaType type)
    {
        type = FormulaType.Blank;
        var name = raw?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            errors.Add(Schema("invalid-schema", $"Type name at '{path}' is empty."));
            return false;
        }

        var normalized = name.ToUpperInvariant();
        if (normalized == "BLANK")
        {
            type = FormulaType.Blank;
            return true;
        }

        if (name.Equals("UntypedObject", StringComparison.OrdinalIgnoreCase))
        {
            type = FormulaType.UntypedObject;
            return true;
        }

        type = normalized switch
        {
            "TEXT" or "STRING" => FormulaType.String,
            "NUMBER" => FormulaType.Number,
            "DECIMAL" => FormulaType.Decimal,
            "BOOLEAN" or "BOOL" => FormulaType.Boolean,
            "DATE" => FormulaType.Date,
            "DATETIME" => FormulaType.DateTime,
            "DATETIMENOTIMEZONE" => FormulaType.DateTimeNoTimeZone,
            "TIME" => FormulaType.Time,
            "GUID" => FormulaType.Guid,
            "COLOR" => FormulaType.Color,
            "HYPERLINK" => FormulaType.Hyperlink,
            "BLOB" => FormulaType.Blob,
            _ => FormulaType.Blank,
        };

        if (type == FormulaType.Blank)
        {
            errors.Add(Schema("unsupported-type",
                $"'{name}' at '{path}' is not a supported type. Supported: {string.Join(", ", SupportedTypeNames)}."));
            return false;
        }

        return true;
    }

    /// <summary>Type names accepted by the schema contract, for error messages.</summary>
    public static IReadOnlyList<string> SupportedTypeNames { get; } =
    [
        "Text", "Number", "Decimal", "Boolean", "Date", "DateTime", "DateTimeNoTimeZone", "Time", "Guid",
        "Color", "Hyperlink", "UntypedObject", "Blob", "Blank", "Record", "Table", "OptionSet",
    ];

    private static Diagnostic Schema(string code, string message) => new(Severity, code, message);

    /// <summary>Convenience for whole-schema (not per-symbol) failures.</summary>
    private static SchemaParseResult Fail(string code, string message) => new([], [Schema(code, message)]);

    /// <summary>
    /// Top-level symbol names must be referable in formulas. Power Fx supports both bare
    /// identifiers (letters/digits/underscore) and quoted identifiers, so names may contain
    /// spaces or other characters as long as they can be quoted. Field names inside
    /// records/tables follow the same rule and are referenced via single quotes.
    /// </summary>
    private static bool IsValidSymbolName(string name) => IsValidFieldName(name);

    /// <summary>Shared name rules for symbols, fields and options.</summary>
    private static bool IsValidFieldName(string name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 100 || name.Trim().Length != name.Length)
        {
            return false;
        }

        return !name.Contains('\'') && !name.Contains('"') && !name.Any(char.IsControl);
    }

    /// <summary>
    /// Top-level symbols that collide with Power Fx literals/keywords and would be
    /// ambiguous or unreferenceable in formulas.
    /// </summary>
    private static readonly HashSet<string> ReservedSymbolNames =
        new(StringComparer.OrdinalIgnoreCase) { "true", "false", "blank" };

    private static bool IsReservedSymbolName(string name) => ReservedSymbolNames.Contains(name);
}
