using PowerFxValidator.Mcp.Models;
using PowerFxValidator.Mcp.Services;
using Xunit;

namespace PowerFxValidator.Mcp.Tests;

/// <summary>
/// Locale behaviour, verified against the real engine: es-ES uses ';' as the
/// argument separator and ',' as the decimal separator; en-US uses ',' and '.'.
/// No separator rewriting is performed by the server — the SDK's parser does it.
/// </summary>
public class LocaleTests
{
    private readonly PowerFxValidationService _service = TestSupport.CreateService(TestSupport.DefaultSchemaJson);

    [Fact]
    public void EnUS_UsesCommaSeparators()
    {
        var result = _service.Validate(new ValidationRequest("If(Threshold > 100, \"High\", \"Low\")", Locale: "en-US"));
        Assert.True(result.Valid);
    }

    [Fact]
    public void EsES_UsesSemicolonSeparators_AndCommaDecimals()
    {
        var result = _service.Validate(new ValidationRequest("If(Threshold > 1,5; \"High\"; \"Low\")", Locale: "es-ES"));
        Assert.True(result.Valid);
        Assert.Equal("Text", result.ReturnType);
    }

    [Fact]
    public void EnUS_CommasInEsES_AreInvalid()
    {
        var result = _service.Validate(new ValidationRequest("If(Threshold > 100, \"High\", \"Low\")", Locale: "es-ES"));
        Assert.False(result.Valid);
        // The SDK reports the problem in the requested locale (unexpected characters).
        Assert.Contains(result.Diagnostics, d =>
            d.Severity == "Error" && d.Message.Contains("inesperad", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void EnUS_DotDecimalsAreRequired_CommaDecimalIsInvalid()
    {
        var result = _service.Validate(new ValidationRequest("Threshold > 1,5", Locale: "en-US"));
        Assert.False(result.Valid);
    }

    [Fact]
    public void InvalidLocale_IsReportedAsSchemaDiagnostic()
    {
        // .NET resolves many loosely-formatted tags (e.g. 'not-a-locale' -> 'not'),
        // but a syntactically invalid name like 'invalid' throws CultureNotFoundException.
        var result = _service.Validate(new ValidationRequest("1 + 1", Locale: "invalid"));
        Assert.False(result.Valid);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("Schema", diagnostic.Severity);
        Assert.Equal("invalid-locale", diagnostic.Code);
    }

    [Fact]
    public void EsES_CanonicalForm_IsObtainedViaInvariantExpression()
    {
        // The engine itself provides the canonical (invariant) representation:
        // '1,5' in es-ES becomes '1.5'. This is how the locale maps to the
        // canonical formula representation — no manual rewriting anywhere.
        var tableType = Microsoft.PowerFx.Types.TableType.Empty()
            .Add("Amount", Microsoft.PowerFx.Types.FormulaType.Decimal);
        var invariant = new Microsoft.PowerFx.Engine(
            new Microsoft.PowerFx.PowerFxConfig(Microsoft.PowerFx.Features.PowerFxV1))
            .GetInvariantExpression("Filter(T, Amount > 1,5)", tableType.ToRecord(), new System.Globalization.CultureInfo("es-ES"));
        Assert.Equal("Filter(T, Amount > 1.5)", invariant);
    }
}
