using Microsoft.PowerFx.Types;
using PowerFxValidator.Mcp.Configuration;
using PowerFxValidator.Mcp.Models;
using PowerFxValidator.Mcp.Services;
using Xunit;

namespace PowerFxValidator.Mcp.Tests;

/// <summary>
/// Expanded schema type support (Color, Hyperlink, UntypedObject, DateTimeNoTimeZone,
/// Blob, OptionSet), verified against the real engine. Unsupported types must still be
/// rejected rather than silently mapped.
/// </summary>
public class TypeExpansionTests
{
    // --- Scalar type expansion ----------------------------------------------

    [Theory]
    [InlineData("Accent", "Color")]
    [InlineData("Website", "Hyperlink")]
    [InlineData("Payload", "UntypedObject")]
    [InlineData("LocalStamp", "DateTimeNoTimeZone")]
    [InlineData("Attachment", "Blob")]
    public void NewScalarType_DeclaresAndReturnsExpectedTypeName(string symbol, string expectedReturnType)
    {
        var service = TestSupport.CreateService(
            $"{{ \"symbols\": {{ \"{symbol}\": \"{expectedReturnType}\" }} }}");

        var result = service.Validate(new ValidationRequest(symbol));
        Assert.True(result.Valid);
        Assert.Equal(expectedReturnType, result.ReturnType);
        Assert.Equal("valid", result.Status);
    }

    [Theory]
    [InlineData("Accent", "Color")]
    [InlineData("Website", "Hyperlink")]
    [InlineData("Payload", "UntypedObject")]
    [InlineData("LocalStamp", "DateTimeNoTimeZone")]
    [InlineData("Attachment", "Blob")]
    public void NewScalarType_WorksAsExpectedType(string symbol, string expectedReturnType)
    {
        var service = TestSupport.CreateService(
            $"{{ \"symbols\": {{ \"{symbol}\": \"{expectedReturnType}\" }} }}");

        var matching = service.Validate(new ValidationRequest(symbol, ExpectedType: expectedReturnType));
        Assert.True(matching.Valid);

        var mismatched = service.Validate(new ValidationRequest(symbol, ExpectedType: "Number"));
        Assert.False(mismatched.Valid);
        Assert.Equal("invalid", mismatched.Status);
    }

    [Fact]
    public void ColorLiteral_BindsToColorType()
    {
        var service = TestSupport.CreateService();
        var result = service.Validate(new ValidationRequest("RGBA(1, 0, 0, 1)", ExpectedType: "Color"));
        Assert.True(result.Valid);
        Assert.Equal("Color", result.ReturnType);
    }

    [Fact]
    public void UntypedObject_SupportsMemberAccess()
    {
        var service = TestSupport.CreateService(
            """{ "symbols": { "Payload": "UntypedObject" } }""");
        var result = service.Validate(new ValidationRequest("Payload.name"));
        Assert.True(result.Valid);
        Assert.Equal("UntypedObject", result.ReturnType);
    }

    [Fact]
    public void Hyperlink_ConvertsToText()
    {
        var service = TestSupport.CreateService(
            """{ "symbols": { "Website": "Hyperlink" } }""");
        var result = service.Validate(new ValidationRequest("Text(Website)", ExpectedType: "Text"));
        Assert.True(result.Valid);
    }

    [Fact]
    public void NewScalarTypes_AreUsableInsideRecordsAndTables()
    {
        var service = TestSupport.CreateService("""
            { "symbols": {
              "Docs": {
                "type": "Table",
                "fields": {
                  "Title": "Text",
                  "Link": "Hyperlink",
                  "Tint": "Color",
                  "Meta": {
                    "type": "Record",
                    "fields": { "Stamp": "DateTimeNoTimeZone", "Raw": "UntypedObject" }
                  }
                }
              }
            } }
            """);

        var valid = service.Validate(new ValidationRequest("First(Docs).Link"));
        Assert.True(valid.Valid);
        Assert.Equal("Hyperlink", valid.ReturnType);

        var nested = service.Validate(new ValidationRequest("LookUp(Docs, Title = \"x\").Meta.Stamp"));
        Assert.True(nested.Valid);
        Assert.Equal("DateTimeNoTimeZone", nested.ReturnType);

        var badField = service.Validate(new ValidationRequest("First(Docs).Tintt"));
        Assert.False(badField.Valid);
        Assert.Equal("unsupported", badField.Status);
    }

    [Fact]
    public void UnknownScalarType_IsStillRejected_NotSilentlyMapped()
    {
        var result = new PowerFxSchemaBuilder(PowerFxOptions.Default).Parse(
            """{ "symbols": { "X": "SomethingElse" } }""", "test");
        Assert.Equal("unsupported-type", Assert.Single(result.Errors).Code);
    }

    // --- Option sets ---------------------------------------------------------

    private const string OptionSetSchema = """
        { "symbols": {
            "Priority": { "type": "OptionSet", "options": [ "Low", "Medium", "High" ] },
            "Ticket": {
              "type": "Record",
              "fields": {
                "Title": "Text",
                "Urgency": { "type": "OptionSet", "name": "Priority", "options": [ "Low", "Medium", "High" ] }
              }
            }
        } }
        """;

    [Fact]
    public void OptionSet_CanBeReferencedAndCompared()
    {
        var service = TestSupport.CreateService(OptionSetSchema);

        var option = service.Validate(new ValidationRequest("Priority.High"));
        Assert.True(option.Valid);
        Assert.Equal("OptionSet", option.ReturnType);

        var compare = service.Validate(new ValidationRequest("Priority.High = Priority.Low", ExpectedType: "Boolean"));
        Assert.True(compare.Valid);

        var filter = service.Validate(new ValidationRequest("Priority.High <> Priority.Medium"));
        Assert.True(filter.Valid);
    }

    [Fact]
    public void OptionSet_WorksInRecordFields_AndStructuralExpectedTypes()
    {
        var service = TestSupport.CreateService(OptionSetSchema);

        var field = service.Validate(new ValidationRequest("Ticket.Urgency = Priority.High"));
        Assert.True(field.Valid);

        // Structural expected type including an option-set field is SDK-checked.
        // (The field's option set shares the top-level identity via "name".)
        var expected = """{"type":"Record","fields":{"Title":"Text","Urgency":{"type":"OptionSet","name":"Priority","options":["Low","Medium","High"]}}}""";
        var structural = service.Validate(new ValidationRequest("Ticket", ExpectedType: expected));
        Assert.True(structural.Valid, string.Join(" | ", structural.Diagnostics.Select(d => d.Message)));

        // Known SDK limitation (verified): OptionSetValueType.Equals treats all option-set
        // types as equal, so expectedType cannot verify option-set identity — even a
        // different name passes. Formula-level comparisons DO verify it strictly
        // (see OptionSetMismatchedDefinitions_ProduceRealTypeError).
        var wrongName = """{"type":"Record","fields":{"Title":"Text","Urgency":{"type":"OptionSet","name":"Other","options":["Low"]}}}""";
        var permissive = service.Validate(new ValidationRequest("Ticket", ExpectedType: wrongName));
        Assert.True(permissive.Valid); // documents the SDK semantic, asserted so a future SDK change is noticed
    }

    [Fact]
    public void OptionSet_UnknownOption_IsInvalid()
    {
        var service = TestSupport.CreateService(OptionSetSchema);
        var result = service.Validate(new ValidationRequest("Priority.Urgent"));
        Assert.False(result.Valid);
        Assert.Contains(result.Diagnostics, d => d.Code == "ErrInvalidName");
    }

    [Fact]
    public void OptionSetDefinition_Errors_AreReported()
    {
        // Missing options array.
        var missing = new PowerFxSchemaBuilder(PowerFxOptions.Default).Parse(
            """{ "symbols": { "P": { "type": "OptionSet" } } }""", "test");
        Assert.Equal("invalid-schema", Assert.Single(missing.Errors).Code);

        // Empty options array.
        var empty = new PowerFxSchemaBuilder(PowerFxOptions.Default).Parse(
            """{ "symbols": { "P": { "type": "OptionSet", "options": [] } } }""", "test");
        Assert.Equal("empty-options", Assert.Single(empty.Errors).Code);

        // Duplicate options.
        var dup = new PowerFxSchemaBuilder(PowerFxOptions.Default).Parse(
            """{ "symbols": { "P": { "type": "OptionSet", "options": [ "A", "a" ] } } }""", "test");
        Assert.Equal("duplicate-symbol", Assert.Single(dup.Errors).Code);

        // Invalid option name (quotes).
        var badName = new PowerFxSchemaBuilder(PowerFxOptions.Default).Parse(
            """{ "symbols": { "P": { "type": "OptionSet", "options": [ "A'B" ] } } }""", "test");
        Assert.Equal("invalid-name", Assert.Single(badName.Errors).Code);
    }

    [Fact]
    public void OptionSetMismatchedDefinitions_ProduceRealTypeError()
    {
        // Same option-set name with different options in two places must not
        // silently unify: the engine reports an incompatible-type comparison.
        var service = TestSupport.CreateService("""
            { "symbols": {
                "P1": { "type": "OptionSet", "options": [ "A", "B" ] },
                "R": { "type": "Record", "fields": { "S": { "type": "OptionSet", "options": [ "Zed" ] } } }
            } }
            """);
        var result = service.Validate(new ValidationRequest("R.S = P1.A"));
        Assert.False(result.Valid);
        Assert.Contains(result.Diagnostics, d =>
            d.Severity == "Error" && d.Message.Contains("Incompatible types", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void OptionSetOptionLimit_IsEnforced()
    {
        var options = PowerFxOptions.Default with { MaxOptionsPerOptionSet = 2 };
        var result = new PowerFxSchemaBuilder(options).Parse(
            """{ "symbols": { "P": { "type": "OptionSet", "options": [ "A", "B", "C" ] } } }""", "test");
        Assert.Equal("limit-exceeded", Assert.Single(result.Errors).Code);
    }

    [Fact]
    public void OptionSetNames_WithSpaces_AreQuotedInFormulas()
    {
        var service = TestSupport.CreateService("""
            { "symbols": { "My Status": { "type": "OptionSet", "options": [ "Open", "Done" ] } } }
            """);
        var result = service.Validate(new ValidationRequest("'My Status'.Done"));
        Assert.True(result.Valid);
        Assert.Equal("OptionSet", result.ReturnType);
    }

    [Fact]
    public void OptionSet_TopLevelNameOverride_IsReferenceableBySymbolName()
    {
        // The schema key is what formulas use; "name" only sets the option-set identity.
        var service = TestSupport.CreateService(
            """{ "symbols": { "P": { "type": "OptionSet", "name": "Priority", "options": [ "A", "B" ] } } }""");
        var result = service.Validate(new ValidationRequest("P.A = P.B"));
        Assert.True(result.Valid, string.Join(" | ", result.Diagnostics.Select(d => d.Message)));
    }

    [Fact]
    public void OptionSet_InvalidNameOverride_IsRejected()
    {
        var result = new PowerFxSchemaBuilder(PowerFxOptions.Default).Parse(
            """{ "symbols": { "P": { "type": "OptionSet", "name": "Bad'Name", "options": [ "A" ] } } }""", "test");
        Assert.Equal("invalid-name", Assert.Single(result.Errors).Code);
    }
}
