using PowerFxValidator.Mcp.Models;
using PowerFxValidator.Mcp.Services;
using Xunit;

namespace PowerFxValidator.Mcp.Tests;

/// <summary>
/// Expected return types: existing scalar/keyword behavior must be preserved, and the
/// new JSON form enables structural Record/Table comparison via the SDK's own
/// <c>SetExpectedReturnValue</c> (field presence, field types, option-set identity).
/// </summary>
public class ExpectedTypeStructureTests
{
    private static PowerFxValidationService CreateService() => TestSupport.CreateService("""
        { "symbols": {
            "Opportunities": { "type": "Table", "fields": { "Id": "Number", "Name": "Text", "Amount": "Decimal" } },
            "CurrentUser": { "type": "Record", "fields": { "Name": "Text", "Active": "Boolean" } }
        } }
        """);

    // --- Existing keyword behavior (regression) -------------------------------

    [Theory]
    [InlineData("Table")]
    [InlineData("Record")]
    public void KeywordKindMismatch_ReturnsKindMismatchDiagnostic(string expectedType)
    {
        var result = CreateService().Validate(new ValidationRequest("1 + 1", ExpectedType: expectedType));
        Assert.False(result.Valid);
        Assert.Equal("return-type-mismatch", Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void KeywordKindMatch_IsValid()
    {
        Assert.True(CreateService().Validate(new ValidationRequest("Opportunities", ExpectedType: "Table")).Valid);
        Assert.True(CreateService().Validate(new ValidationRequest("CurrentUser", ExpectedType: "Record")).Valid);
    }

    // --- Structural JSON form -------------------------------------------------

    [Fact]
    public void StructuralTable_ExactMatch_IsValid()
    {
        var expected = """{"type":"Table","fields":{"Id":"Number","Name":"Text","Amount":"Decimal"}}""";
        var result = CreateService().Validate(new ValidationRequest("Opportunities", ExpectedType: expected));
        Assert.True(result.Valid, string.Join(" | ", result.Diagnostics.Select(d => d.Message)));
        Assert.Equal("Table", result.ReturnType);
    }

    [Fact]
    public void StructuralTable_MissingColumn_IsInvalid()
    {
        var expected = """{"type":"Table","fields":{"Id":"Number","Name":"Text","Amount":"Decimal","Ghost":"Text"}}""";
        var result = CreateService().Validate(new ValidationRequest("Opportunities", ExpectedType: expected));
        Assert.False(result.Valid);
        Assert.Equal("invalid", result.Status);
        // The SDK reports the missing column on the row record: 'missing fields'.
        Assert.Contains(result.Diagnostics, d => d.Code == "ErrExpectedRVMissingFields");
        Assert.Equal("Table", result.ReturnType); // actual type reported to fix the expectation
    }

    [Fact]
    public void StructuralTable_ColumnTypeMismatch_IsInvalid()
    {
        var expected = """{"type":"Table","fields":{"Id":"Number","Name":"Number","Amount":"Decimal"}}""";
        var result = CreateService().Validate(new ValidationRequest("Opportunities", ExpectedType: expected));
        Assert.False(result.Valid);
        Assert.Equal("invalid", result.Status);
        Assert.Contains(result.Diagnostics, d => d.Code == "ErrExpectedRVFieldTypeMismatch");
    }

    [Fact]
    public void StructuralRecord_ExactMatch_IsValid()
    {
        var expected = """{"type":"Record","fields":{"Name":"Text","Active":"Boolean"}}""";
        var result = CreateService().Validate(new ValidationRequest("CurrentUser", ExpectedType: expected));
        Assert.True(result.Valid, string.Join(" | ", result.Diagnostics.Select(d => d.Message)));
        Assert.Equal("Record", result.ReturnType);
    }

    [Fact]
    public void StructuralRecord_MissingField_IsInvalid()
    {
        var expected = """{"type":"Record","fields":{"Name":"Text"}}"""; // actual has extra 'Active'
        var result = CreateService().Validate(new ValidationRequest("CurrentUser", ExpectedType: expected));
        Assert.False(result.Valid);
        Assert.Equal("invalid", result.Status);
        Assert.Contains(result.Diagnostics, d => d.Code == "ErrExpectedRVExtraFields");
    }

    [Fact]
    public void StructuralKindMismatch_ScalarFormulaVsRecordExpectation_IsInvalid()
    {
        var expected = """{"type":"Record","fields":{"Name":"Text"}}""";
        var result = CreateService().Validate(new ValidationRequest("1 + 1", ExpectedType: expected));
        Assert.False(result.Valid);
        Assert.Equal("invalid", result.Status);
        Assert.Contains(result.Diagnostics, d => d.Code == "ErrExpectedRVTypeMismatch");
    }

    [Fact]
    public void StructuralExpectation_AppliesToDerivedTypes_NotJustSymbols()
    {
        var expected = """{"type":"Table","fields":{"A":"Number"}}""";
        var result = CreateService().Validate(new ValidationRequest("Table({A: 1})", ExpectedType: expected));
        Assert.True(result.Valid, string.Join(" | ", result.Diagnostics.Select(d => d.Message)));
    }

    // --- Bad expectedType input ----------------------------------------------

    [Fact]
    public void MalformedJsonExpectedType_IsRejectedWithActionableDiagnostic()
    {
        var result = CreateService().Validate(new ValidationRequest("1 + 1", ExpectedType: "{ not json"));
        Assert.False(result.Valid);
        Assert.Equal("invalid", result.Status);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("invalid-json", diagnostic.Code);
        Assert.Contains("expectedType", diagnostic.Message);
    }

    [Fact]
    public void JsonExpectedType_MissingTypeProperty_IsRejected()
    {
        var result = CreateService().Validate(new ValidationRequest("1 + 1", ExpectedType: """{"fields":{}}"""));
        Assert.False(result.Valid);
        Assert.Equal("invalid", result.Status);
        Assert.Equal("invalid-schema", Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void UnknownScalarExpectedType_StillRejected_WithUpdatedSupportedList()
    {
        var result = CreateService().Validate(new ValidationRequest("1 + 1", ExpectedType: "Widget"));
        Assert.False(result.Valid);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("invalid-expected-type", diagnostic.Code);
        Assert.Contains("Color", diagnostic.Message); // new types appear in the supported list
        Assert.Contains("JSON", diagnostic.Message);  // the JSON form is advertised too
    }

    [Fact]
    public void NewScalarExpectedTypes_AreAccepted()
    {
        var service = CreateService();
        Assert.True(service.Validate(new ValidationRequest("\"#fff\"", ExpectedType: "Text")).Valid);
        // Structural JSON can also express scalar expectations via a Record wrapper
        // or simple names; each new scalar name must parse:
        foreach (var typeName in new[] { "Color", "Hyperlink", "UntypedObject", "DateTimeNoTimeZone", "Blob" })
        {
            // Not asserting validity of the formula against the type — asserting the
            // TYPE NAME itself is recognized (no invalid-expected-type diagnostic).
            var result = service.Validate(new ValidationRequest("1 + 1", ExpectedType: typeName));
            Assert.DoesNotContain(result.Diagnostics, d => d.Code == "invalid-expected-type");
        }
    }
}
