using NetX12.Diagnostics;
using NetX12.Parsing;
using NetX12.Reporting;

namespace NetX12.Tests;

public sealed class DiagnosticReportingTests
{
    [Fact]
    public async Task GroupsDiagnosticsAtEveryEnvelopeLevel()
    {
        var document = await new X12Parser().ParseAsync(
            new StringReader(TestData.ValidInterchange),
            TestData.Delimiters);
        var diagnostics = new[]
        {
            Diagnostic("DOC", 0),
            Diagnostic("ISA", 1),
            Diagnostic("GS", 2),
            Diagnostic("ST", 3),
            Diagnostic("ELEMENT", 4, 2),
            Diagnostic("SE", 5),
            Diagnostic("GE", 6),
            Diagnostic("IEA", 7),
        };

        var hierarchy = X12DiagnosticHierarchyBuilder.Build(document, diagnostics);
        var interchange = Assert.Single(hierarchy.Interchanges);
        var group = Assert.Single(interchange.Groups);
        var transaction = Assert.Single(group.Transactions);

        Assert.Equal(["DOC"], hierarchy.DocumentDiagnostics.Select(diagnostic => diagnostic.Code));
        Assert.Equal(["ISA", "IEA"], interchange.Diagnostics.Select(diagnostic => diagnostic.Code));
        Assert.Equal(["GS", "GE"], group.Diagnostics.Select(diagnostic => diagnostic.Code));
        Assert.Equal(["ST", "ELEMENT", "SE"], transaction.Diagnostics.Select(diagnostic => diagnostic.Code));
        Assert.Equal("ELEMENT", Assert.Single(transaction.Segments[4]).Code);
    }

    [Fact]
    public async Task BuildsAnEmptyDiagnosticHierarchyWithoutFabricatedErrors()
    {
        var document = await new X12Parser().ParseAsync(
            new StringReader(TestData.ValidInterchange),
            TestData.Delimiters);

        var hierarchy = X12DiagnosticHierarchyBuilder.Build(document, []);

        Assert.Empty(hierarchy.DocumentDiagnostics);
        var interchange = Assert.Single(hierarchy.Interchanges);
        Assert.Empty(interchange.Diagnostics);
        var group = Assert.Single(interchange.Groups);
        Assert.Empty(group.Diagnostics);
        var transaction = Assert.Single(group.Transactions);
        Assert.Empty(transaction.Diagnostics);
        Assert.Empty(transaction.Segments);
    }

    [Fact]
    public async Task HtmlReportEscapesDocumentAndDiagnosticContent()
    {
        var document = await new X12Parser().ParseAsync(
            new StringReader(TestData.ValidInterchange),
            TestData.Delimiters);
        document.Interchanges[0].Groups[0].Transactions[0].Segments[1]
            .SetElement(2, "<img src=x onerror=alert(1)>");
        var diagnostic = new X12Diagnostic(
            "<script>",
            "Bad <b>value</b> & \"quoted\"",
            X12DiagnosticSeverity.Error,
            document.Interchanges[0].Groups[0].Transactions[0].Segments[1].Location);

        var html = X12HtmlReport.Create(document, [diagnostic], "<unsafe>");

        Assert.DoesNotContain("<script>", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<img src=x", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<unsafe>", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("&lt;script&gt;", html, StringComparison.Ordinal);
        Assert.Contains("&lt;img src=x onerror=alert(1)&gt;", html, StringComparison.Ordinal);
        Assert.Contains("Bad &lt;b&gt;value&lt;/b&gt; &amp; &quot;quoted&quot;", html, StringComparison.Ordinal);
    }

    private static X12Diagnostic Diagnostic(string code, int segmentIndex, int elementIndex = 0) =>
        new(
            code,
            code,
            X12DiagnosticSeverity.Error,
            new X12SourceLocation(0, segmentIndex, elementIndex));
}
