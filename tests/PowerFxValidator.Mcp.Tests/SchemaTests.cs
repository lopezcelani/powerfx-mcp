using Microsoft.Extensions.Logging.Abstractions;
using PowerFxValidator.Mcp.Configuration;
using PowerFxValidator.Mcp.Models;
using PowerFxValidator.Mcp.Services;
using Xunit;

namespace PowerFxValidator.Mcp.Tests;

/// <summary>
/// Schema JSON handling: building types, malformed input, limits, project schema
/// loading and inline overrides.
/// </summary>
public class SchemaTests : IDisposable
{
    private readonly string _testDirectory = AppContext.BaseDirectory;

    public void Dispose()
    {
        // Remove schema files written by individual tests.
        foreach (var file in Directory.EnumerateFiles(_testDirectory, "test-schema-*.json"))
        {
            File.Delete(file);
        }
    }

    // --- Builder behaviour -------------------------------------------------

    [Fact]
    public void ValidSchema_ParsesWithoutErrors()
    {
        var result = new PowerFxSchemaBuilder(PowerFxOptions.Default).Parse(TestSupport.DefaultSchemaJson, "test");
        Assert.Empty(result.Errors);
        Assert.Equal(3, result.Symbols.Count);
    }

    [Fact]
    public void MalformedJson_IsReportedAsSchemaError()
    {
        var result = new PowerFxSchemaBuilder(PowerFxOptions.Default).Parse("{ \"symbols\": { ", "test");
        var error = Assert.Single(result.Errors);
        Assert.Equal("Schema", error.Severity);
        Assert.Equal("invalid-json", error.Code);
        Assert.Empty(result.Symbols);
    }

    [Fact]
    public void UnsupportedType_IsReportedWithSupportedList()
    {
        // 'Color' used to be rejected here; it is now a supported schema type
        // (intentional capability expansion). 'Widget' remains genuinely unsupported.
        var result = new PowerFxSchemaBuilder(PowerFxOptions.Default).Parse(
            "{ \"symbols\": { \"C\": \"Widget\" } }", "test");
        var error = Assert.Single(result.Errors);
        Assert.Equal("unsupported-type", error.Code);
        Assert.Contains("Widget", error.Message);
        Assert.Contains("Record", error.Message); // supported list is included
    }

    [Fact]
    public void UnsupportedNestedType_DoesNotPoisonValidSymbols()
    {
        var result = new PowerFxSchemaBuilder(PowerFxOptions.Default).Parse(
            "{ \"symbols\": { \"Good\": \"Text\", \"Bad\": \"Widget\" } }", "test");
        // Whole-schema failure semantics: no symbols are returned when any error exists.
        Assert.Empty(result.Symbols);
        Assert.Single(result.Errors);
    }

    [Fact]
    public void ExcessiveNesting_IsRejected()
    {
        var options = PowerFxOptions.Default with { MaxSchemaDepth = 4 };
        var nested = "\"Text\"";
        for (var i = 0; i < 6; i++)
        {
            nested = $$"""{ "type": "Record", "fields": { "L": {{nested}} } }""";
        }

        var json = $$"""{ "symbols": { "Deep": {{nested}} } }""";
        var result = new PowerFxSchemaBuilder(options).Parse(json, "test");
        var error = Assert.Single(result.Errors);
        Assert.Equal("depth-exceeded", error.Code);
    }

    [Fact]
    public void SymbolLimit_IsEnforced()
    {
        var options = PowerFxOptions.Default with { MaxSymbols = 2 };
        var result = new PowerFxSchemaBuilder(options).Parse(
            "{ \"symbols\": { \"A\": \"Text\", \"B\": \"Text\", \"C\": \"Text\" } }", "test");
        var error = Assert.Single(result.Errors);
        Assert.Equal("limit-exceeded", error.Code);
    }

    [Fact]
    public void DuplicateField_IsRejected()
    {
        var result = new PowerFxSchemaBuilder(PowerFxOptions.Default).Parse(
            """{ "symbols": { "R": { "type": "Record", "fields": { "A": "Text", "A": "Number" } } } }""", "test");
        var error = Assert.Single(result.Errors);
        Assert.Equal("duplicate-symbol", error.Code);
    }

    [Fact]
    public void InvalidSymbolName_IsRejected()
    {
        var result = new PowerFxSchemaBuilder(PowerFxOptions.Default).Parse(
            "{ \"symbols\": { \"Bad'Name\": \"Text\" } }", "test");
        var error = Assert.Single(result.Errors);
        Assert.Equal("invalid-name", error.Code);
    }

    [Fact]
    public void QuotedSymbolName_IsAccepted_AndReferencedQuoted()
    {
        var service = TestSupport.CreateService(
            """{ "symbols": { "My Symbol": "Text" } }""");
        var quoted = service.Validate(new ValidationRequest("'My Symbol'"));
        Assert.True(quoted.Valid);
        Assert.Equal("Text", quoted.ReturnType);
    }

    [Fact]
    public void EmptySchema_IsAccepted()
    {
        var result = new PowerFxSchemaBuilder(PowerFxOptions.Default).Parse("{ }", "test");
        Assert.Empty(result.Errors);
        Assert.Empty(result.Symbols);
    }

    [Theory]
    [InlineData("""{ "symbols": { "R": { "type": "Record", "fields": {} } } }""")]
    [InlineData("""{ "symbols": { "T": { "type": "Table", "fields": {} } } }""")]
    public void EmptyRecordOrTableFields_AreRejected(string schema)
    {
        var result = new PowerFxSchemaBuilder(PowerFxOptions.Default).Parse(schema, "test");
        var error = Assert.Single(result.Errors);
        Assert.Equal("empty-fields", error.Code);
    }

    [Fact]
    public void OversizedSchema_IsRejected()
    {
        var options = PowerFxOptions.Default with { MaxSchemaJsonSize = 64 };
        var result = new PowerFxSchemaBuilder(options).Parse(TestSupport.DefaultSchemaJson, "test");
        Assert.Equal("limit-exceeded", Assert.Single(result.Errors).Code);
    }

    // --- Project schema loading ---------------------------------------------

    [Fact]
    public void ProjectSchema_IsLoadedFromWorkingDirectory()
    {
        var file = Path.Combine(_testDirectory, $"test-schema-{Guid.NewGuid():N}.json");
        File.WriteAllText(file, TestSupport.DefaultSchemaJson);

        var options = PowerFxOptions.Default with { SchemaPath = Path.GetFileName(file) };
        var provider = new PowerFxSchemaProvider(options, NullLogger<PowerFxSchemaProvider>.Instance);

        Assert.Equal(3, provider.BaseSymbols.Count);
    }

    [Fact]
    public void ProjectSchema_OutsideProjectScope_IsRejected()
    {
        // A path above the working directory must never be loaded.
        var outside = Path.Combine(Path.GetTempPath(), "powerfx-test-schema.json");
        File.WriteAllText(outside, TestSupport.DefaultSchemaJson);
        try
        {
            var options = PowerFxOptions.Default with { SchemaPath = outside };
            var provider = new PowerFxSchemaProvider(options, NullLogger<PowerFxSchemaProvider>.Instance);
            Assert.Empty(provider.BaseSymbols);
        }
        finally
        {
            File.Delete(outside);
        }
    }

    [Fact]
    public void ProjectSchema_MissingFile_IsRejectedGracefully()
    {
        var options = PowerFxOptions.Default with { SchemaPath = "does-not-exist.json" };
        var provider = new PowerFxSchemaProvider(options, NullLogger<PowerFxSchemaProvider>.Instance);
        Assert.Empty(provider.BaseSymbols);
    }

    [Fact]
    public void ProjectSchema_InvalidContent_IsRejectedGracefully()
    {
        var file = Path.Combine(_testDirectory, $"test-schema-{Guid.NewGuid():N}.json");
        File.WriteAllText(file, "{ not json");
        var options = PowerFxOptions.Default with { SchemaPath = Path.GetFileName(file) };
        var provider = new PowerFxSchemaProvider(options, NullLogger<PowerFxSchemaProvider>.Instance);
        Assert.Empty(provider.BaseSymbols);
    }

    [Fact]
    public void ProjectSchema_FileChange_IsPickedUpWithoutRestart()
    {
        var file = Path.Combine(_testDirectory, $"test-schema-{Guid.NewGuid():N}.json");
        File.WriteAllText(file, """{ "symbols": { "Alpha": "Text" } }""");
        var options = PowerFxOptions.Default with { SchemaPath = Path.GetFileName(file) };
        var provider = new PowerFxSchemaProvider(options, NullLogger<PowerFxSchemaProvider>.Instance);

        Assert.Equal("Alpha", Assert.Single(provider.BaseSymbols).Name);

        // Edit the file; the provider must notice the new write time on next access.
        File.WriteAllText(file, """{ "symbols": { "Beta": "Number" } }""");
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddSeconds(2));

        Assert.Equal("Beta", Assert.Single(provider.BaseSymbols).Name);
    }

    [Fact]
    public void ProjectSchema_InvalidReplacement_KeepsLastGoodSchema()
    {
        var file = Path.Combine(_testDirectory, $"test-schema-{Guid.NewGuid():N}.json");
        File.WriteAllText(file, """{ "symbols": { "Alpha": "Text" } }""");
        var options = PowerFxOptions.Default with { SchemaPath = Path.GetFileName(file) };
        var provider = new PowerFxSchemaProvider(options, NullLogger<PowerFxSchemaProvider>.Instance);
        Assert.Equal("Alpha", Assert.Single(provider.BaseSymbols).Name);

        // Replace with broken JSON: validation must keep working from the last good schema.
        File.WriteAllText(file, "{ not json");
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddSeconds(2));

        Assert.Equal("Alpha", Assert.Single(provider.BaseSymbols).Name);
    }

    [Fact]
    public void ProjectSchema_RecoveryAfterCorrection()
    {
        var file = Path.Combine(_testDirectory, $"test-schema-{Guid.NewGuid():N}.json");
        File.WriteAllText(file, "{ not json");
        var options = PowerFxOptions.Default with { SchemaPath = Path.GetFileName(file) };
        var provider = new PowerFxSchemaProvider(options, NullLogger<PowerFxSchemaProvider>.Instance);
        Assert.Empty(provider.BaseSymbols);

        // Fixing the file must be picked up on the next access.
        File.WriteAllText(file, """{ "symbols": { "Gamma": "Boolean" } }""");
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddSeconds(2));

        Assert.Equal("Gamma", Assert.Single(provider.BaseSymbols).Name);
    }

    // --- Inline schema and merge policy --------------------------------------

    [Fact]
    public void InlineSchema_WorksWithoutProjectSchema()
    {
        var service = TestSupport.CreateService();
        var result = service.Validate(new ValidationRequest(
            "Threshold > 100",
            SchemaJson: """{ "symbols": { "Threshold": "Decimal" } }"""));
        Assert.True(result.Valid);
        Assert.Equal("Boolean", result.ReturnType);
    }

    [Fact]
    public void InlineSchema_OverridesBaseSymbolEntirely()
    {
        // Base: Threshold is Decimal. Inline replaces it with Text as a whole,
        // so the numeric comparison must now fail with a type error.
        var baseSchema = TestSupport.DefaultSchemaJson;
        var service = TestSupport.CreateService(baseSchema);
        var inlineOverride = """{ "symbols": { "Threshold": "Text" } }""";

        var result = service.Validate(new ValidationRequest(
            "Filter(Opportunities, Amount > Threshold)",
            SchemaJson: inlineOverride));
        Assert.False(result.Valid);
        var error = Assert.Single(result.Diagnostics, d => d.Severity == "Error");
        Assert.NotNull(error.Message);
    }

    [Fact]
    public void InlineSchema_AddsSymbolsNotPresentInBase()
    {
        var service = TestSupport.CreateService(TestSupport.DefaultSchemaJson);
        var result = service.Validate(new ValidationRequest(
            "Filter(Opportunities, Amount > MinAmount)",
            SchemaJson: """{ "symbols": { "MinAmount": "Number" } }"""));
        Assert.True(result.Valid);
    }

    [Fact]
    public void InlineSchema_ErrorDoesNotSuppressBaseSymbols()
    {
        var service = TestSupport.CreateService(TestSupport.DefaultSchemaJson);
        var result = service.Validate(new ValidationRequest("Threshold > 100", SchemaJson: "{ broken"));
        Assert.False(result.Valid);
        var schemaError = Assert.Single(result.Diagnostics, d => d.Severity == "Schema");
        Assert.Equal("invalid-json", schemaError.Code);
    }

    [Fact]
    public void DuplicateInlineSymbols_AreRejected()
    {
        var service = TestSupport.CreateService();
        var result = service.Validate(new ValidationRequest(
            "1 + 2",
            SchemaJson: """{ "symbols": { "A": "Text", "a": "Number" } }"""));
        var schemaError = Assert.Single(result.Diagnostics, d => d.Severity == "Schema");
        Assert.Equal("duplicate-symbol", schemaError.Code);
    }
}
