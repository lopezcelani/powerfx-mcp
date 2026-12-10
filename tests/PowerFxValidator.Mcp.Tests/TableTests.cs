using PowerFxValidator.Mcp.Models;
using PowerFxValidator.Mcp.Services;
using Xunit;

namespace PowerFxValidator.Mcp.Tests;

/// <summary>
/// Table validation: row scopes, nested table-valued columns, aggregate functions —
/// all against the real Power Fx engine.
/// </summary>
public class TableTests
{
    private readonly PowerFxValidationService _service = TestSupport.CreateService(TestSupport.DefaultSchemaJson);

    [Fact]
    public void FilterWithLiteralPredicate_IsValid_ReturnsTable()
    {
        var result = _service.Validate(new ValidationRequest("Filter(Opportunities, Amount > 100000)"));
        Assert.True(result.Valid);
        Assert.Equal("Table", result.ReturnType);
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void FilterWithGlobalAndRowScopeFields_IsValid()
    {
        var result = _service.Validate(new ValidationRequest("Filter(Opportunities, Amount > Threshold && Customer.Active)"));
        Assert.True(result.Valid);
        Assert.Equal("Table", result.ReturnType);
    }

    [Fact]
    public void LookUpFieldChain_IsValid()
    {
        var result = _service.Validate(new ValidationRequest("LookUp(Opportunities, Id = 100).Customer.Name"));
        Assert.True(result.Valid);
        Assert.Equal("Text", result.ReturnType);
    }

    [Fact]
    public void SumAggregate_IsValid_WithDecimalReturnType()
    {
        var result = _service.Validate(new ValidationRequest("Sum(Opportunities, Amount)"));
        Assert.True(result.Valid);
        Assert.Equal("Decimal", result.ReturnType);
    }

    [Fact]
    public void FirstWithNestedRecordField_IsValid()
    {
        var result = _service.Validate(new ValidationRequest("First(Opportunities).Customer.Name"));
        Assert.True(result.Valid);
        Assert.Equal("Text", result.ReturnType);
    }

    [Fact]
    public void InvalidColumnReference_IsInvalid()
    {
        var result = _service.Validate(new ValidationRequest("Filter(Opportunities, NotAColumn > 1)"));
        Assert.False(result.Valid);
        var error = TestSupport.DiagnosticWithCode(result, "ErrInvalidName");
        Assert.Contains("NotAColumn", error.Message);
    }

    [Fact]
    public void InvalidComparisonTypeBetweenColumns_IsInvalid()
    {
        // CloseDate (Date) compared against a boolean-typed column.
        var result = _service.Validate(new ValidationRequest("Filter(Opportunities, CloseDate > Customer.Active)"));
        Assert.False(result.Valid);
        Assert.Contains(result.Diagnostics, d => d.Severity == "Error" && d.Message.Contains("invalid", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void NestedTableColumn_IsUsableInsideRowScope()
    {
        // Items is a table-valued column of Opportunities; its fields resolve inside ForAll.
        var result = _service.Validate(new ValidationRequest(
            "Sum(ForAll(First(Opportunities).Items, ThisRecord.Quantity * UnitPrice), Value)"));
        Assert.True(result.Valid);
        Assert.Equal("Number", result.ReturnType);
    }

    [Fact]
    public void RowAliasAs_IsSupported()
    {
        var result = _service.Validate(new ValidationRequest("ForAll(Opportunities As O, O.Customer.Name)"));
        Assert.True(result.Valid);
        Assert.Equal("Table", result.ReturnType);
    }

    [Fact]
    public void ThisRecord_IsValidOnlyInsideRowScope()
    {
        var insideScope = _service.Validate(new ValidationRequest("ForAll(Opportunities, ThisRecord.Amount)"));
        Assert.True(insideScope.Valid);

        var outsideScope = _service.Validate(new ValidationRequest("ThisRecord.Amount"));
        Assert.False(outsideScope.Valid);
        var error = TestSupport.DiagnosticWithCode(outsideScope, "ErrInvalidName");
        Assert.Contains("ThisRecord", error.Message);
    }

    [Fact]
    public void TableLiteral_IsValid()
    {
        var result = _service.Validate(new ValidationRequest("Table({ A: 1, B: \"x\" }, { A: 2, B: \"y\" })"));
        Assert.True(result.Valid);
        Assert.Equal("Table", result.ReturnType);
    }

    [Fact]
    public void MultiplePredicatesNeedAndOperator_IsInvalidWithReason()
    {
        var result = _service.Validate(new ValidationRequest("Filter(Opportunities, Amount > 1, Status = \"Open\")"));
        Assert.False(result.Valid);
        var error = TestSupport.DiagnosticWithCode(result, "ErrFilterFunction_OnlyTwoArgs");
        Assert.Contains("And operator", error.Message);
    }

    [Fact]
    public void WithRecordScope_IsValid()
    {
        var result = _service.Validate(new ValidationRequest("With({ Total: 150 }, If(Total > 100, \"High\", \"Low\"))"));
        Assert.True(result.Valid);
        Assert.Equal("Text", result.ReturnType);
    }

    [Fact]
    public void WithOverTableRowScope_IsValid()
    {
        var result = _service.Validate(new ValidationRequest("With({ T: First(Opportunities) }, T.Customer.Country)"));
        Assert.True(result.Valid);
        Assert.Equal("Text", result.ReturnType);
    }
}
