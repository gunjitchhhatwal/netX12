using NetX12.Diagnostics;
using NetX12.Parsing;
using NetX12.Reporting;
using NetX12.Schemas;
using NetX12.Validation;
using NetX12.Writing;

namespace NetX12.Tests;

public sealed class EngineCapabilityTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(13)]
    [InlineData(64)]
    [InlineData(105)]
    [InlineData(106)]
    [InlineData(107)]
    public async Task ParsesAcrossSmallStreamingReadBuffers(int chunkSize)
    {
        using var reader = new ChunkedTextReader(TestData.ValidInterchange, chunkSize);

        var document = await new X12Parser().ParseAsync(reader, TestData.Delimiters);

        Assert.Equal(7, document.Segments().Count());
        Assert.Equal("999", document.Interchanges[0].Groups[0].Transactions[0].Identifier);
    }

    [Fact]
    public async Task ValidatesAllGenericSyntaxRuleKinds()
    {
        const string input =
            "ISA*00*          *00*          *ZZ*SENDER         *ZZ*RECEIVER       *260101*1200*^*00501*000000001*0*T*:~" +
            "GS*PO*SENDER*RECEIVER*20260101*1200*1*X*005010~" +
            "ST*TST*0001~P*A~R**~E*A*B~C*A~L*A**~SE*7*0001~GE*1*1~IEA*1*000000001~";
        var schema = new X12TransactionSchema(
            "TST",
            "005010",
            [
                SegmentWithRule("P", X12SyntaxRuleType.Paired),
                SegmentWithRule("R", X12SyntaxRuleType.Required),
                SegmentWithRule("E", X12SyntaxRuleType.Exclusion),
                SegmentWithRule("C", X12SyntaxRuleType.Conditional),
                SegmentWithRule("L", X12SyntaxRuleType.ListConditional),
            ]);
        var document = await ParseAsync(input);

        var diagnostics = await new X12Validator().ValidateAsync(
            document,
            new InMemorySchemaProvider([schema]));

        Assert.Equal(5, diagnostics.Count(diagnostic => diagnostic.Code == "NX3220"));
    }

    [Fact]
    public async Task ValidatesNumericDecimalDateAndTimeTypes()
    {
        const string input =
            "ISA*00*          *00*          *ZZ*SENDER         *ZZ*RECEIVER       *260101*1200*^*00501*000000001*0*T*:~" +
            "GS*PO*SENDER*RECEIVER*20260101*1200*1*X*005010~" +
            "ST*TST*0001~T*ABC*12X*2023AA01*12A0~SE*3*0001~GE*1*1~IEA*1*000000001~";
        var schema = new X12TransactionSchema(
            "TST",
            "005010",
            [
                new X12SegmentDefinition(
                    "T",
                    "Typed values",
                    Elements:
                    [
                        new X12ElementDefinition(1, "Numeric", DataType: X12DataType.Numeric),
                        new X12ElementDefinition(2, "Decimal", DataType: X12DataType.Decimal),
                        new X12ElementDefinition(3, "Date", DataType: X12DataType.Date),
                        new X12ElementDefinition(4, "Time", DataType: X12DataType.Time),
                    ]),
            ]);
        var document = await ParseAsync(input);

        var diagnostics = await new X12Validator().ValidateAsync(
            document,
            new InMemorySchemaProvider([schema]));

        Assert.Equal(4, diagnostics.Count(diagnostic => diagnostic.Code == "NX3203"));
    }

    [Fact]
    public async Task ReportsUnknownAndOutOfOrderSegmentsInMapContext()
    {
        const string input =
            "ISA*00*          *00*          *ZZ*SENDER         *ZZ*RECEIVER       *260101*1200*^*00501*000000001*0*T*:~" +
            "GS*PO*SENDER*RECEIVER*20260101*1200*1*X*005010~" +
            "ST*TST*0001~B*1~ZZ*1~A*1~SE*5*0001~GE*1*1~IEA*1*000000001~";
        var transaction = (await ParseAsync(input)).Interchanges[0].Groups[0].Transactions[0];
        var schema = new X12TransactionSchema(
            "TST",
            "005010",
            [
                new X12SegmentDefinition("ST", "Header", 1, 1),
                new X12SegmentDefinition("A", "First", 1, 1),
                new X12SegmentDefinition("B", "Second", 1, 1),
                new X12SegmentDefinition("SE", "Trailer", 1, 1),
            ]);

        var result = new X12MapWalker().Walk(transaction, schema);

        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == "NX3302");
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == "NX3303");
    }

    [Fact]
    public async Task StructuredDiagnosticsPreserveEnvelopeSourceLocations()
    {
        var document = await ParseAsync(TestData.ValidInterchange.Replace(
            "IEA*1*000000001",
            "IEA*1*999999999",
            StringComparison.Ordinal));

        var diagnostics = await new X12Validator().ValidateAsync(document);
        var controlError = Assert.Single(diagnostics, diagnostic => diagnostic.Code == "NX2001");
        var json = X12DiagnosticJson.Serialize([controlError]);

        Assert.Equal(7, controlError.Location.SegmentIndex);
        Assert.Contains("\"SegmentIndex\": 7", json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WriterCanNormalizeSegmentLineEndings()
    {
        var document = await ParseAsync(TestData.ValidInterchange);
        var output = new StringWriter();

        await new X12Writer().WriteAsync(document, output, segmentSuffix: "\r\n");

        Assert.Equal(7, output.ToString().Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.Contains("~\r\nGS", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task LoadsLegacyMapIndexMetadataIncludingTransactionPurpose()
    {
        const string index = """
            <maps>
              <version icvn="00501">
                <map vriic="005010X217" fic="HI" tspc="13">278.5010.X217.xml</map>
              </version>
            </maps>
            """;
        await using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(index));

        var entry = Assert.Single(await X12LegacyMapIndex.LoadAsync(stream));

        Assert.Equal("00501", entry.InterchangeVersion);
        Assert.Equal("005010X217", entry.GroupVersion);
        Assert.Equal("HI", entry.FunctionalIdentifier);
        Assert.Equal("13", entry.TransactionPurpose);
        Assert.Equal("278.5010.X217.xml", entry.FileName);
    }

    private static X12SegmentDefinition SegmentWithRule(string tag, X12SyntaxRuleType type) =>
        new(
            tag,
            tag,
            Elements:
            [
                new X12ElementDefinition(1, "First"),
                new X12ElementDefinition(2, "Second"),
            ],
            SyntaxRules: [new X12SyntaxRule(type, [1, 2])]);

    private static Task<NetX12.Model.X12Document> ParseAsync(string value) =>
        new X12Parser().ParseAsync(new StringReader(value), TestData.Delimiters);

    private sealed class ChunkedTextReader(string value, int chunkSize) : TextReader
    {
        private int offset;

        public override ValueTask<int> ReadAsync(
            Memory<char> buffer,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (offset >= value.Length)
            {
                return ValueTask.FromResult(0);
            }

            var count = Math.Min(Math.Min(chunkSize, buffer.Length), value.Length - offset);
            value.AsMemory(offset, count).CopyTo(buffer);
            offset += count;
            return ValueTask.FromResult(count);
        }
    }
}
