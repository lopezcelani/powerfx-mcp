using PowerFxValidator.Mcp.Models;
using PowerFxValidator.Mcp.Services;
using Xunit;

namespace PowerFxValidator.Mcp.Tests;

/// <summary>
/// Record validation (field resolution, nested records) against the real Power Fx engine.
/// </summary>
public class RecordTests
{
    private readonly PowerFxValidationService _service = TestSupport.CreateService(TestSupport.DefaultSchemaJson);

    [Fact]
    public void RecordFieldAccess_IsValid()
    {
        var result = _service.Validate(new ValidationRequest("CurrentUser.Active"));
        Assert.True(result.Valid);
        Assert.Equal("Boolean", result.ReturnType);
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void RecordFieldConcatenation_IsValid()
    {
        var result = _service.Validate(new ValidationRequest("CurrentUser.Name & \" - \" & CurrentUser.Country"));
        Assert.True(result.Valid);
        Assert.Equal("Text", result.ReturnType);
    }

    [Fact]
    public void UnknownRecordField_IsInvalid_WithReason()
    {
        var result = _service.Validate(new ValidationRequest("CurrentUser.NotAField"));
        Assert.False(result.Valid);
        var error = TestSupport.DiagnosticWithCode(result, "ErrInvalidName");
        Assert.Contains("Name isn't valid", error.Message);
        Assert.Contains("NotAField", error.Message);
    }

    [Fact]
    public void NestedRecordFieldAccess_IsValid()
    {
        // LookUp(...).Customer.Name resolves through a record-valued table column.
        var result = _service.Validate(new ValidationRequest("LookUp(Opportunities, Id = 100).Customer.Name"));
        Assert.True(result.Valid);
        Assert.Equal("Text", result.ReturnType);
    }

    [Fact]
    public void UnknownNestedRecordField_IsInvalid()
    {
        var result = _service.Validate(new ValidationRequest("LookUp(Opportunities, Id = 100).Customer.NotAField"));
        Assert.False(result.Valid);
        var error = TestSupport.DiagnosticWithCode(result, "ErrInvalidName");
        Assert.Contains("NotAField", error.Message);
    }

    [Fact]
    public void FieldAccessOnScalar_IsInvalid()
    {
        // Name is Text; .Nested cannot be resolved on a scalar.
        var result = _service.Validate(new ValidationRequest("LookUp(Opportunities, Id = 100).Customer.Name.Nested"));
        Assert.False(result.Valid);
        var error = TestSupport.DiagnosticWithCode(result, "ErrInvalidDot");
        Assert.Contains("'.' operator cannot be used", error.Message);
    }

    [Fact]
    public void RecordLiteral_IsValid()
    {
        var result = _service.Validate(new ValidationRequest("{ Name: \"A\", Inner: { X: 1 } }"));
        Assert.True(result.Valid);
        Assert.Equal("Record", result.ReturnType);
    }

    [Fact]
    public void ExpectedTypeMismatch_UsesSdkDiagnostic()
    {
        // A scalar expected-type mismatch is detected by the SDK itself
        // (SetExpectedReturnValue); the diagnostic carries the SDK's own code.
        var withType = _service.Validate(new ValidationRequest("CurrentUser", ExpectedType: "Text"));
        Assert.False(withType.Valid);
        var error = TestSupport.DiagnosticWithCode(withType, "ErrExpectedRVTypeMismatch");
        Assert.Contains("Type mismatch", error.Message);
    }

    [Fact]
    public void SpecialCharacterColumn_NeedsSingleQuotes()
    {
        var schema = """
            {
              "symbols": {
                "Account": { "type": "Record", "fields": { "Account Name": "Text" } }
              }
            }
            """;
        var service = TestSupport.CreateService(schema);

        var quoted = service.Validate(new ValidationRequest("Account.'Account Name'"));
        Assert.True(quoted.Valid);
        Assert.Equal("Text", quoted.ReturnType);

        var unquoted = service.Validate(new ValidationRequest("Account.Account Name"));
        Assert.False(unquoted.Valid);
    }
}
