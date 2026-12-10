using PowerFxValidator.Mcp.Configuration;
using PowerFxValidator.Mcp.Models;
using PowerFxValidator.Mcp.Services;
using Xunit;

namespace PowerFxValidator.Mcp.Tests;

/// <summary>
/// Basic expression validation against the real Power Fx engine (en-US).
/// </summary>
public class BasicExpressionTests
{
    private readonly PowerFxValidationService _service = TestSupport.CreateService();

    [Fact]
    public void ValidArithmetic_IsValid_WithNumericReturnType()
    {
        var result = _service.Validate(new ValidationRequest("1 + 2 * 3"));
        Assert.True(result.Valid);
        Assert.Equal("Decimal", result.ReturnType);
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void ValidComparison_IsValid_WithBooleanReturnType()
    {
        var result = _service.Validate(new ValidationRequest("1 > 2 && false || true"));
        Assert.True(result.Valid);
        Assert.Equal("Boolean", result.ReturnType);
    }

    [Fact]
    public void ValidConditional_IsValid()
    {
        var result = _service.Validate(new ValidationRequest("If(1 > 0, \"high\", \"low\")"));
        Assert.True(result.Valid);
        Assert.Equal("Text", result.ReturnType);
    }

    [Fact]
    public void ValidTextOperation_IsValid()
    {
        var result = _service.Validate(new ValidationRequest("Concatenate(\"a\", \"b\", Text(42))"));
        Assert.True(result.Valid);
        Assert.Equal("Text", result.ReturnType);
    }

    [Fact]
    public void InvalidSyntax_IsInvalid_WithReasonAndPosition()
    {
        var result = _service.Validate(new ValidationRequest("1 +"));
        Assert.False(result.Valid);
        Assert.Null(result.ReturnType);
        var error = TestSupport.DiagnosticWithCode(result, "ErrOperandExpected");
        Assert.Contains("Expected an operand", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(error.Start);
        Assert.NotNull(error.End);
    }

    [Fact]
    public void MissingFunctionArgument_IsInvalid()
    {
        var result = _service.Validate(new ValidationRequest("If(true)"));
        Assert.False(result.Valid);
        Assert.Contains(result.Diagnostics, d => d.Severity == "Error" && d.Message.Contains("Invalid number of arguments"));
    }

    [Fact]
    public void UnknownFunction_IsInvalid()
    {
        var result = _service.Validate(new ValidationRequest("NotAPowerFxFunction(1)"));
        Assert.False(result.Valid);
        var error = Assert.Single(result.Diagnostics, d => d.Severity == "Error");
        Assert.Contains("NotAPowerFxFunction", error.Message);
    }

    [Fact]
    public void UnknownIdentifier_IsInvalid_WithClearReason()
    {
        var result = _service.Validate(new ValidationRequest("GhostVariable + 1"));
        Assert.False(result.Valid);
        var error = Assert.Single(result.Diagnostics, d => d.Severity == "Error");
        Assert.Contains("Name isn't valid", error.Message);
        Assert.Contains("GhostVariable", error.Message);
    }

    [Fact]
    public void TypeMismatch_TableComparedToNumber_IsInvalid()
    {
        var result = _service.Validate(new ValidationRequest("Table({ A: 1 }) > 5"));
        Assert.False(result.Valid);
        Assert.Contains(result.Diagnostics, d => d.Severity == "Error" && d.Message.Contains("Invalid argument type", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void TypeMismatch_RecordDotOnText_IsInvalid()
    {
        var result = _service.Validate(new ValidationRequest("\"abc\".field"));
        Assert.False(result.Valid);
        var error = Assert.Single(result.Diagnostics, d => d.Severity == "Error");
        Assert.NotNull(error.Message);
    }

    [Fact]
    public void EmptyFormula_IsReportedAsInputError_NotAsValidFormula()
    {
        var result = _service.Validate(new ValidationRequest("   "));
        Assert.False(result.Valid);
        Assert.Equal("empty-formula", Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void BehaviorFunctions_AreDisabledByValidationConfig()
    {
        // The open-source engine with Features.PowerFxV1 reports behavior functions
        // as "recognized but not supported" — validation never evaluates anything.
        var result = _service.Validate(new ValidationRequest("Set(X, 1)"));
        Assert.False(result.Valid);
        var error = TestSupport.DiagnosticWithCode(result, "ErrUnimplementedFunction");
        Assert.Contains("not supported", error.Message, StringComparison.OrdinalIgnoreCase);
    }
}
