using Microsoft.Extensions.Logging.Abstractions;
using PowerFxValidator.Mcp.Configuration;
using PowerFxValidator.Mcp.Models;
using PowerFxValidator.Mcp.Services;
using Xunit;

namespace PowerFxValidator.Mcp.Tests;

/// <summary>
/// Shared helpers for building validation services against real schema definitions.
/// All tests exercise the real Microsoft Power Fx engine; nothing is mocked.
/// </summary>
internal static class TestSupport
{
    /// <summary>The schema used across record/table tests, mirroring the README examples.</summary>
    public const string DefaultSchemaJson = """
        {
          "symbols": {
            "Threshold": "Decimal",
            "CurrentUser": {
              "type": "Record",
              "fields": {
                "Name": "Text",
                "Country": "Text",
                "Active": "Boolean"
              }
            },
            "Opportunities": {
              "type": "Table",
              "fields": {
                "Id": "Number",
                "Name": "Text",
                "Amount": "Decimal",
                "Status": "Text",
                "CloseDate": "Date",
                "Customer": {
                  "type": "Record",
                  "fields": {
                    "Name": "Text",
                    "Country": "Text",
                    "Active": "Boolean"
                  }
                },
                "Items": {
                  "type": "Table",
                  "fields": {
                    "ProductCode": "Text",
                    "Quantity": "Number",
                    "UnitPrice": "Decimal"
                  }
                }
              }
            }
          }
        }
        """;

    public static PowerFxValidationService CreateService(string? schemaJson = null, PowerFxOptions? options = null)
    {
        options ??= PowerFxOptions.Default;

        var baseSymbols = Array.Empty<SymbolDefinition>();
        if (schemaJson is not null)
        {
            var parsed = new PowerFxSchemaBuilder(options).Parse(schemaJson, "test schema");
            Assert.Empty(parsed.Errors);
            baseSymbols = parsed.Symbols.ToArray();
        }

        return new PowerFxValidationService(
            options,
            new PowerFxSchemaProvider(baseSymbols),
            NullLogger<PowerFxValidationService>.Instance);
    }

    /// <summary>Asserts that a diagnostic with the given code exists and returns it.</summary>
    public static Diagnostic DiagnosticWithCode(ValidationResult result, string code)
    {
        return result.Diagnostics.FirstOrDefault(d => d.Code == code)
            ?? throw new Xunit.Sdk.XunitException(
                $"Expected a diagnostic with code '{code}' but got: [{string.Join(", ", result.Diagnostics.Select(d => $"{d.Severity}/{d.Code}: {d.Message}"))}]");
    }
}
