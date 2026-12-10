using Microsoft.PowerFx;
using Microsoft.PowerFx.Types;

namespace PowerFxValidator.Mcp.Models;

/// <summary>
/// A schema symbol resolved to an official Power Fx <see cref="FormulaType"/>.
/// Nested records/tables are already baked into the type. Option-set symbols also
/// carry the <see cref="OptionSet"/> instance needed to register them in a symbol table.
/// </summary>
public sealed record SymbolDefinition(string Name, FormulaType Type, OptionSet? OptionSet = null);

/// <summary>
/// The result of parsing a schema JSON document: the successfully built symbols
/// plus any schema-level errors. When <see cref="Errors"/> is non-empty the
/// symbols must not be used for validation.
/// </summary>
public sealed record SchemaParseResult(
    IReadOnlyList<SymbolDefinition> Symbols,
    IReadOnlyList<Diagnostic> Errors);
