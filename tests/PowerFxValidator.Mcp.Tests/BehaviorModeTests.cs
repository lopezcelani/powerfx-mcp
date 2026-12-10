using PowerFxValidator.Mcp.Models;
using PowerFxValidator.Mcp.Services;
using Xunit;

namespace PowerFxValidator.Mcp.Tests;

/// <summary>
/// Optional <c>behavior</c> validation mode: behavior expressions (Set, Collect, Patch,
/// chained statements) are parsed and type-checked with the official engine — and never
/// executed. The default <c>expression</c> mode must keep rejecting them exactly as before.
///
/// Several tests double as security proofs: a validator that evaluated formulas would
/// fail them (e.g. division by zero would produce a runtime error, and no symbol values
/// are ever created, so there is nothing for a behavior function to mutate).
/// </summary>
public class BehaviorModeTests
{
    private const string Behavior = "behavior";

    private static PowerFxValidationService CreateBehaviorService() => TestSupport.CreateService("""
        { "symbols": {
            "Threshold": "Decimal",
            "Items": { "type": "Table", "fields": { "Name": "Text", "Qty": "Number" } },
            "Total": "Number"
        } }
        """);

    // --- Default mode stays restricted ---------------------------------------

    [Fact]
    public void ExpressionMode_Default_RejectsSet()
    {
        var service = CreateBehaviorService();
        var result = service.Validate(new ValidationRequest("Set(Threshold, 100)"));
        Assert.False(result.Valid);
        Assert.Equal("expression", result.ValidationScope);
        Assert.Equal("unsupported", result.Status);
        Assert.Contains(result.Diagnostics, d => d.Code == "ErrUnimplementedFunction");
    }

    [Fact]
    public void ExpressionMode_Default_RejectsChainedStatements()
    {
        var service = CreateBehaviorService();
        var result = service.Validate(new ValidationRequest("Set(Threshold, 100); Set(Total, 1)"));
        Assert.False(result.Valid);
    }

    [Fact]
    public void ExpressionMode_Explicit_RejectsBehavior()
    {
        var service = CreateBehaviorService();
        var result = service.Validate(new ValidationRequest("Collect(Items, {Name: \"x\", Qty: 1})", ValidationMode: "expression"));
        Assert.False(result.Valid);
        Assert.Equal("expression", result.ValidationScope);
    }

    // --- Behavior mode accepts valid behavior expressions ---------------------

    [Fact]
    public void BehaviorMode_ValidSet_IsCheckedAndValid()
    {
        var service = CreateBehaviorService();
        var result = service.Validate(new ValidationRequest("Set(Threshold, 100)", ValidationMode: Behavior));
        Assert.True(result.Valid, string.Join(" | ", result.Diagnostics.Select(d => d.Message)));
        Assert.Equal("valid", result.Status);
        Assert.Equal("behavior", result.ValidationScope);
        Assert.Equal("Void", result.ReturnType);
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void BehaviorMode_ChainedStatements_AreValid()
    {
        var service = CreateBehaviorService();
        var result = service.Validate(new ValidationRequest(
            "Set(Threshold, 100); Set(Total, 42)", ValidationMode: Behavior));
        Assert.True(result.Valid, string.Join(" | ", result.Diagnostics.Select(d => d.Message)));
        Assert.Equal("Void", result.ReturnType);
    }

    [Fact]
    public void BehaviorMode_CollectAndSum_AreValid()
    {
        var service = CreateBehaviorService();
        var result = service.Validate(new ValidationRequest(
            "Collect(Items, {Name: \"a\", Qty: 2}); Set(Total, Sum(Items, Qty))", ValidationMode: Behavior));
        Assert.True(result.Valid, string.Join(" | ", result.Diagnostics.Select(d => d.Message)));
    }

    [Fact]
    public void BehaviorMode_Patch_IsChecked()
    {
        var service = CreateBehaviorService();
        var valid = service.Validate(new ValidationRequest(
            "Patch(Items, First(Items), {Name: \"y\"})", ValidationMode: Behavior));
        Assert.True(valid.Valid, string.Join(" | ", valid.Diagnostics.Select(d => d.Message)));
    }

    // --- Behavior mode rejects invalid behavior expressions (negative tests) --

    [Fact]
    public void BehaviorMode_WrongValueType_IsInvalid()
    {
        var service = CreateBehaviorService();
        var result = service.Validate(new ValidationRequest("Set(Threshold, \"abc\")", ValidationMode: Behavior));
        Assert.False(result.Valid);
        Assert.Equal("invalid", result.Status); // proven type error, not "unsupported"
        Assert.Contains(result.Diagnostics, d => d.Code == "ErrBadType_ExpectedType_ProvidedType");
    }

    [Fact]
    public void BehaviorMode_UnknownTarget_IsUnsupported()
    {
        var service = CreateBehaviorService();
        var result = service.Validate(new ValidationRequest("Set(NoSuchVar, 1)", ValidationMode: Behavior));
        Assert.False(result.Valid);
        Assert.Equal("unsupported", result.Status);
        Assert.Contains(result.Diagnostics, d => d.Code == "ErrInvalidName");
    }

    [Fact]
    public void BehaviorMode_SyntaxError_IsInvalid()
    {
        var service = CreateBehaviorService();
        var result = service.Validate(new ValidationRequest("Set(Threshold,", ValidationMode: Behavior));
        Assert.False(result.Valid);
        Assert.Equal("invalid", result.Status);
    }

    [Fact]
    public void BehaviorMode_CollectWithWrongColumn_IsInvalid()
    {
        var service = CreateBehaviorService();
        var result = service.Validate(new ValidationRequest(
            "Collect(Items, {Name: \"a\", Quantity: 2})", ValidationMode: Behavior));
        Assert.False(result.Valid);
        Assert.Equal("invalid", result.Status);
        Assert.Contains(result.Diagnostics, d => d.Code == "ErrColDNE_Name");
    }

    [Fact]
    public void BehaviorMode_UnknownFunction_IsUnsupported()
    {
        var service = CreateBehaviorService();
        var result = service.Validate(new ValidationRequest("DoSomethingMagic(1)", ValidationMode: Behavior));
        Assert.False(result.Valid);
        Assert.Equal("unsupported", result.Status);
        Assert.Contains(result.Diagnostics, d => d.Code == "ErrUnknownFunction");
    }

    [Fact]
    public void BehaviorMode_VoidUsedAsValue_IsInvalid()
    {
        // Set() returns Void; using it where a value is expected must fail.
        var service = CreateBehaviorService();
        var result = service.Validate(new ValidationRequest(
            "Set(Threshold, 100) + 1", ValidationMode: Behavior));
        Assert.False(result.Valid);
        Assert.Equal("invalid", result.Status);
    }

    // --- No evaluation under any circumstances --------------------------------

    [Fact]
    public void BehaviorMode_NeverEvaluates_DivisionByZeroStillBinds()
    {
        // If any evaluation occurred, 1/0 would raise a runtime error instead of
        // validating cleanly. Binding-only semantics make this a genuine no-eval proof.
        var service = CreateBehaviorService();

        var expression = service.Validate(new ValidationRequest("1 / 0"));
        Assert.True(expression.Valid);

        var behavior = service.Validate(new ValidationRequest("Set(Threshold, 1 / 0)", ValidationMode: Behavior));
        Assert.True(behavior.Valid, string.Join(" | ", behavior.Diagnostics.Select(d => d.Message)));
    }

    [Fact]
    public void BehaviorMode_RepeatedValidation_ProducesIdenticalResults_NoStateCarriesOver()
    {
        // If Set mutated anything, validating the same request twice would diverge.
        var service = CreateBehaviorService();
        var request = new ValidationRequest("Set(Threshold, 100)", ValidationMode: Behavior);

        var first = service.Validate(request);
        var second = service.Validate(request);

        Assert.True(first.Valid);
        Assert.True(second.Valid);
        Assert.Equal(first.ReturnType, second.ReturnType);
        Assert.Equal(first.Status, second.Status);

        // And expression mode still rejects Set afterwards: no mode leaked.
        var after = service.Validate(new ValidationRequest("Set(Threshold, 100)"));
        Assert.False(after.Valid);
        Assert.Equal("expression", after.ValidationScope);
    }

    // --- Mode validation ------------------------------------------------------

    [Fact]
    public void UnknownValidationMode_IsRejectedAsInputError()
    {
        var service = CreateBehaviorService();
        var result = service.Validate(new ValidationRequest("1 + 1", ValidationMode: "turbo"));
        Assert.False(result.Valid);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("invalid-validation-mode", diagnostic.Code);
        Assert.Equal("Schema", diagnostic.Severity);
    }

    [Theory]
    [InlineData("behavior")]
    [InlineData("BEHAVIOR")]
    [InlineData(" expression ")]
    public void ValidationMode_IsCaseAndWhitespaceInsensitive(string mode)
    {
        var service = CreateBehaviorService();
        var result = service.Validate(new ValidationRequest("1 + 1", ValidationMode: mode));
        Assert.True(result.Valid);
        var expectedScope = mode.Trim().Equals("behavior", StringComparison.OrdinalIgnoreCase)
            ? "behavior" : "expression";
        Assert.Equal(expectedScope, result.ValidationScope);
    }

    // --- Locales --------------------------------------------------------------

    [Fact]
    public void BehaviorMode_EsES_UsesSemicolonArgs_AndDoubleSemicolonChaining()
    {
        var service = CreateBehaviorService();
        // es-ES: ';' is the list separator, ';;' the chaining separator (official grammar).
        var result = service.Validate(new ValidationRequest(
            "Set(Threshold; 1,5);; Set(Total; 2)", Locale: "es-ES", ValidationMode: Behavior));
        Assert.True(result.Valid, string.Join(" | ", result.Diagnostics.Select(d => d.Message)));
    }

    [Fact]
    public void BehaviorMode_EnUS_WrongLocaleSeparators_AreInvalid()
    {
        var service = CreateBehaviorService();
        // en-US rejects the es-ES argument separator.
        var result = service.Validate(new ValidationRequest(
            "Set(Threshold; 100)", Locale: "en-US", ValidationMode: Behavior));
        Assert.False(result.Valid);
        Assert.Equal("invalid", result.Status);
    }
}
