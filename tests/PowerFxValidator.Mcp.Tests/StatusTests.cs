using PowerFxValidator.Mcp.Models;
using PowerFxValidator.Mcp.Services;
using Xunit;

namespace PowerFxValidator.Mcp.Tests;

/// <summary>
/// Result status model: distinguishing proven-invalid formulas from references this
/// validator cannot resolve, and from schema/internal failures. <c>valid</c> must keep
/// its original meaning (true only when the formula was checked and accepted).
/// </summary>
public class StatusTests
{
    private static PowerFxValidationService CreateService() => TestSupport.CreateService("""
        { "symbols": { "Threshold": "Decimal" } }
        """);

    [Fact]
    public void ValidFormula_HasValidStatus_AndExpressionScope()
    {
        var result = CreateService().Validate(new ValidationRequest("Threshold > 100"));
        Assert.True(result.Valid);
        Assert.Equal("valid", result.Status);
        Assert.Equal("expression", result.ValidationScope);
        Assert.Equal("Boolean", result.ReturnType);
    }

    [Fact]
    public void SyntaxError_IsInvalid()
    {
        var result = CreateService().Validate(new ValidationRequest("1 +"));
        Assert.False(result.Valid);
        Assert.Equal("invalid", result.Status);
        Assert.NotEmpty(result.Diagnostics);
    }

    [Fact]
    public void TypeError_IsInvalid()
    {
        // Tables do not coerce to numbers: a proven type error (not a naming issue).
        var result = CreateService().Validate(new ValidationRequest("Table({ A: 1 }) > 5"));
        Assert.False(result.Valid);
        Assert.Equal("invalid", result.Status);
    }

    [Fact]
    public void UnknownIdentifier_IsUnsupported_NotProvenInvalid()
    {
        // The validator cannot prove a host-specific symbol wrong, nor distinguish
        // it from a naming error — status says so instead of claiming "invalid".
        var result = CreateService().Validate(new ValidationRequest("GhostVariable + 1"));
        Assert.False(result.Valid);
        Assert.Equal("unsupported", result.Status);
        Assert.Contains(result.Diagnostics, d => d.Code == "ErrInvalidName");
    }

    [Fact]
    public void UnknownFunction_IsUnsupported()
    {
        var result = CreateService().Validate(new ValidationRequest("NotAPowerFxFunction(1)"));
        Assert.False(result.Valid);
        Assert.Equal("unsupported", result.Status);
        Assert.Contains(result.Diagnostics, d => d.Code == "ErrUnknownFunction");
    }

    [Fact]
    public void HostSpecificFunction_IsUnsupported_NotInvalid()
    {
        // 'Navigate' is recognized by the language but not implemented by the
        // open-source engine: evidence of an environment limitation, not a proven error.
        var result = CreateService().Validate(new ValidationRequest("Navigate(Screen1, Fade)"));
        Assert.False(result.Valid);
        Assert.Equal("unsupported", result.Status);
        Assert.Contains(result.Diagnostics, d => d.Code == "ErrUnimplementedFunction");
    }

    [Fact]
    public void MixedProvenAndUnresolvedErrors_ReportsInvalid()
    {
        // A proven arity violation dominates: at least one violation is verifiable.
        var result = CreateService().Validate(new ValidationRequest("If(true) & Ghost"));
        Assert.False(result.Valid);
        Assert.Equal("invalid", result.Status);
        Assert.Contains(result.Diagnostics, d => d.Code is not "ErrInvalidName" and not null);
    }

    [Fact]
    public void InvalidInlineSchema_IsSchemaError_FormulaNotChecked()
    {
        var result = CreateService().Validate(new ValidationRequest("Threshold > 1", SchemaJson: "{ broken"));
        Assert.False(result.Valid);
        Assert.Equal("schema-error", result.Status);
        Assert.Equal("Schema", Assert.Single(result.Diagnostics).Severity);
    }

    [Fact]
    public void InvalidLocale_IsInvalidRequestInput()
    {
        var result = CreateService().Validate(new ValidationRequest("1 + 1", Locale: "invalid"));
        Assert.False(result.Valid);
        Assert.Equal("invalid", result.Status);
        Assert.Equal("invalid-locale", Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void EmptyFormula_IsInvalid()
    {
        var result = CreateService().Validate(new ValidationRequest("  "));
        Assert.False(result.Valid);
        Assert.Equal("invalid", result.Status);
        Assert.Equal("empty-formula", Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void ReturnTypeMismatch_IsInvalid_WithActualReturnTypeReported()
    {
        var result = CreateService().Validate(new ValidationRequest("Threshold", ExpectedType: "Text"));
        Assert.False(result.Valid);
        Assert.Equal("invalid", result.Status);
        Assert.Equal("Decimal", result.ReturnType); // actual type helps the caller fix the expectation
    }

    [Fact]
    public void SchemaErrorStatus_DoesNotClaimValidity()
    {
        // No combination may report valid=true with a failure status.
        var results = new[]
        {
            CreateService().Validate(new ValidationRequest("1 +")),
            CreateService().Validate(new ValidationRequest("Ghost")),
            CreateService().Validate(new ValidationRequest("1", SchemaJson: "{ nope")),
            CreateService().Validate(new ValidationRequest("", Locale: "nope")),
        };

        Assert.All(results, r => Assert.False(r.Valid));
        Assert.All(results, r => Assert.NotEqual("valid", r.Status));
        Assert.All(results, r => Assert.NotNull(r.ValidationScope));
    }
}
