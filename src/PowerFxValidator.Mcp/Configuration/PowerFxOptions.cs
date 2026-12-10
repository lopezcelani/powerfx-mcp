namespace PowerFxValidator.Mcp.Configuration;

/// <summary>
/// Configurable limits and defaults for the Power Fx validation MCP server.
/// All values have safe defaults; only <see cref="SchemaPath"/> is environment-driven.
/// </summary>
public sealed record PowerFxOptions
{
    /// <summary>Maximum formula length accepted by the tool (characters).</summary>
    public int MaxFormulaLength { get; init; } = 8_000;

    /// <summary>Maximum size of an inline or project schema JSON payload (bytes).</summary>
    public int MaxSchemaJsonSize { get; init; } = 256 * 1024;

    /// <summary>Maximum number of top-level symbols per (merged) schema.</summary>
    public int MaxSymbols { get; init; } = 200;

    /// <summary>Maximum total number of record/table fields across a schema.</summary>
    public int MaxFieldsPerSchema { get; init; } = 500;

    /// <summary>Maximum nesting depth of nested records/tables in a schema.</summary>
    public int MaxSchemaDepth { get; init; } = 16;

    /// <summary>Maximum number of options in a single OptionSet definition.</summary>
    public int MaxOptionsPerOptionSet { get; init; } = 500;

    /// <summary>Diagnostics returned per request when <c>maxDiagnostics</c> is not specified.</summary>
    public int DefaultMaxDiagnostics { get; init; } = 10;

    /// <summary>Hard cap on <c>maxDiagnostics</c>, regardless of what the caller requests.</summary>
    public int CapMaxDiagnostics { get; init; } = 20;

    /// <summary>Default formula locale used when the request does not specify one.</summary>
    public string DefaultLocale { get; init; } = "en-US";

    /// <summary>
    /// Optional path to the project-local <c>powerfx.schema.json</c> loaded at startup.
    /// Sourced from the <c>POWERFX_SCHEMA_PATH</c> environment variable. The file must
    /// live inside the current working directory (the assistant's project scope).
    /// </summary>
    public string? SchemaPath { get; init; }

    public static PowerFxOptions Default { get; } = new();

    /// <summary>
    /// Creates options from the process environment.
    /// Supported variables: <c>POWERFX_SCHEMA_PATH</c> (path to powerfx.schema.json).
    /// No secrets are ever read or exposed.
    /// </summary>
    public static PowerFxOptions FromEnvironment()
    {
        var options = new PowerFxOptions
        {
            SchemaPath = Environment.GetEnvironmentVariable("POWERFX_SCHEMA_PATH"),
        };

        // Optional overrides for the configurable limits/defaults. Invalid values are
        // ignored and the built-in defaults are kept, so a typo can never disable the server.
        options = options with
        {
            MaxFormulaLength = TryGetInt("POWERFX_MAX_FORMULA_LENGTH", options.MaxFormulaLength, 1, 1_000_000),
            MaxSchemaJsonSize = TryGetInt("POWERFX_MAX_SCHEMA_JSON_SIZE", options.MaxSchemaJsonSize, 1, 10_000_000),
            MaxSymbols = TryGetInt("POWERFX_MAX_SYMBOLS", options.MaxSymbols, 1, 10_000),
            MaxFieldsPerSchema = TryGetInt("POWERFX_MAX_FIELDS_PER_SCHEMA", options.MaxFieldsPerSchema, 1, 100_000),
            MaxSchemaDepth = TryGetInt("POWERFX_MAX_SCHEMA_DEPTH", options.MaxSchemaDepth, 1, 64),
            MaxOptionsPerOptionSet = TryGetInt("POWERFX_MAX_OPTIONS_PER_OPTION_SET", options.MaxOptionsPerOptionSet, 1, 10_000),
            DefaultMaxDiagnostics = TryGetInt("POWERFX_DEFAULT_MAX_DIAGNOSTICS", options.DefaultMaxDiagnostics, 1, 1_000),
            CapMaxDiagnostics = TryGetInt("POWERFX_CAP_MAX_DIAGNOSTICS", options.CapMaxDiagnostics, 1, 1_000),
            DefaultLocale = Environment.GetEnvironmentVariable("POWERFX_DEFAULT_LOCALE") is { } envLocale && !string.IsNullOrWhiteSpace(envLocale)
                ? envLocale.Trim()
                : options.DefaultLocale,
        };

        return options;
    }

    /// <summary>
    /// Reads a positive integer environment override, clamped to the supplied inclusive
    /// bounds. Invalid, non-positive or out-of-range values keep the built-in default.
    /// </summary>
    private static int TryGetInt(string variableName, int fallback, int min, int max)
    {
        var raw = Environment.GetEnvironmentVariable(variableName);
        if (!int.TryParse(raw, out var value))
        {
            return fallback;
        }

        return Math.Clamp(value, min, max);
    }
}
