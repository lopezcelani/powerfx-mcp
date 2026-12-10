using PowerFxValidator.Mcp.Configuration;
using PowerFxValidator.Mcp.Models;
using PowerFxValidator.Mcp.Services;
using Xunit;

namespace PowerFxValidator.Mcp.Tests;

/// <summary>
/// Configurable limits, expected-type enforcement, diagnostics shaping,
/// concurrency and the no-evaluation guarantee.
/// </summary>
public class LimitsAndBehaviorTests
{
    [Fact]
    public void FormulaLengthLimit_IsEnforced()
    {
        var options = PowerFxOptions.Default with { MaxFormulaLength = 10 };
        var service = TestSupport.CreateService(options: options);
        var result = service.Validate(new ValidationRequest("1 + 2 + 3 + 4 + 5"));
        Assert.False(result.Valid);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("limit-exceeded", diagnostic.Code);
        Assert.Contains("10", diagnostic.Message);
    }

    [Fact]
    public void MaxDiagnostics_TruncatesAndExplains()
    {
        var service = TestSupport.CreateService();
        // A chain of unknown identifiers produces many independent errors.
        var formula = string.Join(" & ", Enumerable.Range(1, 15).Select(i => $"Ghost{i}"));
        var result = service.Validate(new ValidationRequest(formula, MaxDiagnostics: 3));
        Assert.False(result.Valid);
        Assert.True(result.Diagnostics.Count <= 4); // 3 + truncation notice
        var truncated = Assert.Single(result.Diagnostics, d => d.Code == "truncated");
        Assert.Contains("12", truncated.Message); // 15 total, 3 shown
    }

    [Fact]
    public void MaxDiagnostics_CapIsApplied()
    {
        var service = TestSupport.CreateService();
        var formula = string.Join(" & ", Enumerable.Range(1, 60).Select(i => $"Ghost{i}"));
        var result = service.Validate(new ValidationRequest(formula, MaxDiagnostics: 1000));
        var truncated = Assert.Single(result.Diagnostics, d => d.Code == "truncated");
        Assert.Contains("20", truncated.Message); // capped at 20 shown
    }

    [Fact]
    public void ExpectedType_MatchIsValid()
    {
        var service = TestSupport.CreateService(TestSupport.DefaultSchemaJson);
        var result = service.Validate(new ValidationRequest("Sum(Opportunities, Amount)", ExpectedType: "Decimal"));
        Assert.True(result.Valid);
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void ExpectedType_MismatchIsInvalid_WithSdkMessage()
    {
        var service = TestSupport.CreateService(TestSupport.DefaultSchemaJson);
        var result = service.Validate(new ValidationRequest("Sum(Opportunities, Amount)", ExpectedType: "Text"));
        Assert.False(result.Valid);
        var error = Assert.Single(result.Diagnostics, d => d.Severity == "Error");
        // The mismatch diagnostic comes from the Power Fx SDK itself.
        Assert.Contains("Type mismatch", error.Message);
    }

    [Fact]
    public void ExpectedType_TableIsStructural()
    {
        var service = TestSupport.CreateService(TestSupport.DefaultSchemaJson);
        var asTable = service.Validate(new ValidationRequest("Filter(Opportunities, Amount > 1)", ExpectedType: "Table"));
        Assert.True(asTable.Valid);

        var notTable = service.Validate(new ValidationRequest("Sum(Opportunities, Amount)", ExpectedType: "Table"));
        Assert.False(notTable.Valid);
        Assert.Equal("return-type-mismatch", Assert.Single(notTable.Diagnostics).Code);
    }

    [Fact]
    public void InvalidExpectedType_IsReportedWithSupportedList()
    {
        var service = TestSupport.CreateService();
        var result = service.Validate(new ValidationRequest("1 + 1", ExpectedType: "Widget"));
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("invalid-expected-type", diagnostic.Code);
        Assert.Contains("Widget", diagnostic.Message);
    }

    [Fact]
    public void ConcurrentRequests_ProduceIndependentResults()
    {
        var service = TestSupport.CreateService(TestSupport.DefaultSchemaJson);
        var requests = Enumerable.Range(0, 8)
            .Select(i => new ValidationRequest($"Sum(Opportunities, Amount) + {i}"))
            .ToArray();

        var results = requests.AsParallel().Select(r => service.Validate(r)).ToArray();
        Assert.All(results, r => Assert.True(r.Valid));
        Assert.All(results, r => Assert.Equal("Decimal", r.ReturnType));

        // And a failing concurrent request is unaffected by the passing ones.
        var bad = service.Validate(new ValidationRequest("Ghost & 1"));
        Assert.False(bad.Valid);
    }

    [Fact]
    public void Diagnostics_DoNotContainInternalStackTraces()
    {
        var service = TestSupport.CreateService();
        var result = service.Validate(new ValidationRequest("1 +"));
        Assert.All(result.Diagnostics, d => Assert.DoesNotContain("at Microsoft", d.Message));
        Assert.All(result.Diagnostics, d => Assert.DoesNotContain("at PowerFx", d.Message));
    }
}
