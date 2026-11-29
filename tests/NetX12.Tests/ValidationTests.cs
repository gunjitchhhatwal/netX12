using NetX12.Diagnostics;
using NetX12.Parsing;
using NetX12.Schemas;
using NetX12.Validation;

namespace NetX12.Tests;

public sealed class ValidationTests
{
    [Fact]
    public async Task ValidatesEnvelopeCountsAndControlNumbers()
    {
        var document = await ParseAsync(TestData.ValidInterchange);

        var diagnostics = await new X12Validator().ValidateAsync(document);

        Assert.DoesNotContain(diagnostics, diagnostic =>
            diagnostic.Severity == X12DiagnosticSeverity.Error);
    }

    [Fact]
    public async Task AppliesSyntheticTransactionSchema()
    {
        var document = await ParseAsync(TestData.ValidInterchange);
        var schema = new X12TransactionSchema(
            "999",
            "005010",
            [
                new X12SegmentDefinition(
                    "N1",
                    "Party",
                    1,
                    1,
                    [
                        new X12ElementDefinition(2, "Name", true, 5, 60),
                    ]),
                new X12SegmentDefinition("REF", "Reference", 1, 10),
            ]);

        var diagnostics = await new X12Validator().ValidateAsync(
            document,
            new InMemorySchemaProvider([schema]));

        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == "NX3201");
        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == "NX3100");
    }

    [Fact]
    public async Task MissingConfiguredSchemaIsAnErrorByDefault()
    {
        var document = await ParseAsync(TestData.ValidInterchange);

        var diagnostics = await new X12Validator().ValidateAsync(
            document,
            new InMemorySchemaProvider([]));

        var diagnostic = Assert.Single(diagnostics, candidate => candidate.Code == "NX3000");
        Assert.Equal(X12DiagnosticSeverity.Error, diagnostic.Severity);
    }

    [Fact]
    public async Task AllowsExplicitOptOutFromRequiredSchema()
    {
        var document = await ParseAsync(TestData.ValidInterchange);

        var diagnostics = await new X12Validator().ValidateAsync(
            document,
            new InMemorySchemaProvider([]),
            options: new X12ValidationOptions(RequireSchemaWhenProviderConfigured: false));

        var diagnostic = Assert.Single(diagnostics, candidate => candidate.Code == "NX3000");
        Assert.Equal(X12DiagnosticSeverity.Warning, diagnostic.Severity);
    }

    [Fact]
    public async Task ReportsBadTransactionTrailer()
    {
        var malformed = TestData.ValidInterchange
            .Replace("SE*3*0001", "SE*4*9999", StringComparison.Ordinal);
        var document = await ParseAsync(malformed);

        var diagnostics = await new X12Validator().ValidateAsync(document);

        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == "NX2201");
        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == "NX2202");
    }

    private static Task<NetX12.Model.X12Document> ParseAsync(string value) =>
        new X12Parser().ParseAsync(new StringReader(value), TestData.Delimiters);
}
