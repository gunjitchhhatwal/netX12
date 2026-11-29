using NetX12.Acknowledgments;
using NetX12.Diagnostics;
using NetX12.Parsing;
using NetX12.Syntax;
using NetX12.Writing;
using NetX12.Xml;
using System.Xml;
using System.Xml.Linq;

namespace NetX12.Tests;

public sealed class ConversionAcknowledgmentTests
{
    [Fact]
    public async Task XmlConversionPreservesSegmentValues()
    {
        var original = await new X12Parser().ParseAsync(
            new StringReader(TestData.ValidInterchange),
            TestData.Delimiters);

        var restored = X12XmlConverter.FromXml(X12XmlConverter.ToXml(original));

        Assert.Equal(
            original.Segments().Select(segment =>
                $"{segment.Tag}|{string.Join("|", segment.Elements.Select(e => e.Value))}"),
            restored.Segments().Select(segment =>
                $"{segment.Tag}|{string.Join("|", segment.Elements.Select(e => e.Value))}"));
    }

    [Fact]
    public async Task XmlRoundTripPreservesEmptyRepeatedCompositeValuesAndDelimiters()
    {
        var delimiters = new X12Delimiters('|', '>', '!', '^');
        var source = TestData.ValidInterchange
            .Replace('*', delimiters.ElementSeparator)
            .Replace(':', delimiters.ComponentSeparator)
            .Replace('~', delimiters.SegmentTerminator)
            .Replace("N1|ST|ACME!", "N1|ST||A>B^C>D|!", StringComparison.Ordinal);
        var original = await new X12Parser().ParseAsync(new StringReader(source), delimiters);

        var restored = X12XmlConverter.FromXml(X12XmlConverter.ToXml(original));
        var transaction = restored.Interchanges[0].Groups[0].Transactions[0];
        var output = new StringWriter();
        await new X12Writer().WriteAsync(restored, output);

        Assert.Equal(delimiters, restored.Delimiters);
        Assert.Equal(delimiters, transaction.Delimiters);
        Assert.Equal(string.Empty, transaction.GetValue("N102"));
        Assert.Equal(["A>B", "C>D"], transaction.Segments[1].Elements[2].Repetitions(delimiters));
        Assert.Equal(source, output.ToString());
    }

    [Theory]
    [InlineData("<X12Document />")]
    [InlineData("<NotX12 elementSeparator=\"*\" componentSeparator=\":\" segmentTerminator=\"~\" />")]
    [InlineData("<X12Document elementSeparator=\"*\" componentSeparator=\":\" segmentTerminator=\"~\"><Segment /></X12Document>")]
    public void RejectsMalformedXmlDocuments(string xml)
    {
        var document = XDocument.Parse(xml);

        Assert.Throws<XmlException>(() => X12XmlConverter.FromXml(document));
    }

    [Fact]
    public async Task GeneratesBasicAcceptedFunctionalAcknowledgment()
    {
        var document = await new X12Parser().ParseAsync(
            new StringReader(TestData.ValidInterchange),
            TestData.Delimiters);
        var group = Assert.Single(Assert.Single(document.Interchanges).Groups);
        var generator = new BasicFunctionalAcknowledgmentGenerator(
            X12AcknowledgmentStandard.Implementation999);

        var acknowledgment = generator.Generate(new X12AcknowledgmentContext(group, [], "0002"));

        Assert.Equal("999", acknowledgment.Identifier);
        Assert.Contains(acknowledgment.Segments, segment => segment.Tag == "IK5");
        Assert.Equal("A", acknowledgment.Segments.Single(segment => segment.Tag == "AK9").Element(1));
        Assert.Equal("6", acknowledgment.Segments.Last().Element(1));
    }

    [Fact]
    public async Task RejectsWhenValidationContainsErrors()
    {
        var document = await new X12Parser().ParseAsync(
            new StringReader(TestData.ValidInterchange),
            TestData.Delimiters);
        var group = Assert.Single(Assert.Single(document.Interchanges).Groups);
        var error = new X12Diagnostic(
            "TEST",
            "Synthetic failure",
            X12DiagnosticSeverity.Error,
            group.Transactions[0].Segments[1].Location);
        var generator = new BasicFunctionalAcknowledgmentGenerator(
            X12AcknowledgmentStandard.Functional997);

        var acknowledgment = generator.Generate(
            new X12AcknowledgmentContext(group, [error], "0003"));

        Assert.Equal("R", acknowledgment.Segments.Single(segment => segment.Tag == "AK9").Element(1));
    }

    [Fact]
    public async Task DoesNotRejectTransactionsForLocationlessErrors()
    {
        var document = await new X12Parser().ParseAsync(
            new StringReader(TestData.ValidInterchange),
            TestData.Delimiters);
        var group = Assert.Single(Assert.Single(document.Interchanges).Groups);
        var error = new X12Diagnostic(
            "TEST",
            "Document-level failure",
            X12DiagnosticSeverity.Error,
            default);
        var generator = new BasicFunctionalAcknowledgmentGenerator(
            X12AcknowledgmentStandard.Implementation999);

        var acknowledgment = generator.Generate(
            new X12AcknowledgmentContext(group, [error], "0003"));

        Assert.Equal("A", acknowledgment.Segments.Single(segment => segment.Tag == "IK5").Element(1));
        Assert.Equal("A", acknowledgment.Segments.Single(segment => segment.Tag == "AK9").Element(1));
        Assert.DoesNotContain(acknowledgment.Segments, segment => segment.Tag == "IK3");
    }
}
