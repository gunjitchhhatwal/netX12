using System.Text;
using NetX12.Acknowledgments;
using NetX12.Metadata;
using NetX12.Model;
using NetX12.Parsing;
using NetX12.Reporting;
using NetX12.Schemas;
using NetX12.Syntax;
using NetX12.Validation;

namespace NetX12.Tests;

public sealed class CoreBehaviorTests
{
    [Theory]
    [InlineData("0", true)]
    [InlineData("123", true)]
    [InlineData("-123", true)]
    [InlineData("00123", true)]
    [InlineData("", false)]
    [InlineData("-", false)]
    [InlineData("+1", false)]
    [InlineData("1.0", false)]
    [InlineData("1,000", false)]
    [InlineData("12A", false)]
    public void ValidatesNumericValues(string value, bool expected) =>
        Assert.Equal(expected, X12DataTypeValidator.IsValid(value, X12DataType.Numeric));

    [Theory]
    [InlineData("0", true)]
    [InlineData("-123", true)]
    [InlineData("1.25", true)]
    [InlineData("-1.25", true)]
    [InlineData(".5", true)]
    [InlineData("-.5", true)]
    [InlineData("", false)]
    [InlineData("-", false)]
    [InlineData(".", false)]
    [InlineData("1.", false)]
    [InlineData("+1", false)]
    [InlineData("1,000", false)]
    [InlineData("1.2.3", false)]
    [InlineData("12A", false)]
    public void ValidatesDecimalValues(string value, bool expected) =>
        Assert.Equal(expected, X12DataTypeValidator.IsValid(value, X12DataType.Decimal));

    [Theory]
    [InlineData("240229", X12DataType.Date6, true)]
    [InlineData("500101", X12DataType.Date6, true)]
    [InlineData("20240229", X12DataType.Date8, true)]
    [InlineData("20000229", X12DataType.Date8, true)]
    [InlineData("202402291230", X12DataType.Date, true)]
    [InlineData("20240101-20241231", X12DataType.DateRange8, true)]
    [InlineData("240230", X12DataType.Date6, false)]
    [InlineData("20230229", X12DataType.Date8, false)]
    [InlineData("19000229", X12DataType.Date8, false)]
    [InlineData("17991231", X12DataType.Date8, false)]
    [InlineData("20241301", X12DataType.Date8, false)]
    [InlineData("20240431", X12DataType.Date8, false)]
    [InlineData("202401", X12DataType.Date8, false)]
    [InlineData("20240101/20241231", X12DataType.DateRange8, false)]
    [InlineData("20240101-20240230", X12DataType.DateRange8, false)]
    public void ValidatesCalendarDates(string value, X12DataType type, bool expected) =>
        Assert.Equal(expected, X12DataTypeValidator.IsValid(value, type));

    [Theory]
    [InlineData("0000", true)]
    [InlineData("2359", true)]
    [InlineData("235959", true)]
    [InlineData("2359591", true)]
    [InlineData("23595912", true)]
    [InlineData("2400", false)]
    [InlineData("1260", false)]
    [InlineData("125960", false)]
    [InlineData("123", false)]
    [InlineData("12345", false)]
    [InlineData("123456789", false)]
    [InlineData("12A0", false)]
    public void ValidatesTimes(string value, bool expected) =>
        Assert.Equal(expected, X12DataTypeValidator.IsValid(value, X12DataType.Time));

    [Theory]
    [InlineData("ABC 123", X12CharacterSet.Basic, "00401", true)]
    [InlineData("abc", X12CharacterSet.Basic, "00401", false)]
    [InlineData("abc", X12CharacterSet.Extended, "00401", true)]
    [InlineData("A_B", X12CharacterSet.Extended, "00401", true)]
    [InlineData("A^B", X12CharacterSet.Extended, "00401", false)]
    [InlineData("A^B", X12CharacterSet.Extended, "00501", true)]
    [InlineData("A\u0001B", X12CharacterSet.Extended, "00501", false)]
    [InlineData("café", X12CharacterSet.Extended, "00501", false)]
    public void ValidatesX12CharacterSets(
        string value,
        X12CharacterSet characterSet,
        string version,
        bool expected) =>
        Assert.Equal(
            expected,
            X12DataTypeValidator.IsValid(value, X12DataType.Identifier, characterSet, version));

    [Theory]
    [InlineData("SMITH JOHN A-1 (2) ?!", "SMITH JOHN A-1 (2) ?!")]
    [InlineData("a~b*c:d^e", "a?b?c?d?e")]
    [InlineData("a\u0001b\u007fc\u00e9d\u2603e", "a?b?c?d?e")]
    public void SanitizesAcknowledgmentValues(string value, string expected) =>
        Assert.Equal(expected, X12AcknowledgmentSanitizer.MakeSafe(value, X12Delimiters.Default));

    [Fact]
    public async Task LimitsUnterminatedSegments()
    {
        var parser = new X12Parser(new X12TokenizerOptions(MaximumSegmentLength: 16));
        var exception = await Assert.ThrowsAsync<FormatException>(() =>
            parser.ParseAsync(new StringReader("ST*" + new string('A', 32)), X12Delimiters.Default));
        Assert.Contains("16", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EmitsUnterminatedTailByDefaultAndCanSuppressIt()
    {
        var defaultTokenizer = new X12Tokenizer();
        var suppressedTokenizer = new X12Tokenizer(new X12TokenizerOptions(EmitUnterminatedFinalSegment: false));
        var defaultSegments = await ReadSegments(defaultTokenizer, "ST*TST*1");
        var suppressedSegments = await ReadSegments(suppressedTokenizer, "ST*TST*1");
        Assert.Single(defaultSegments);
        Assert.Empty(suppressedSegments);
        Assert.Equal("ST", defaultSegments[0].Tag);
    }

    [Fact]
    public async Task ReportsPrematureEnvelopeClosures()
    {
        const string x12 = "ISA*00~GS*T~ST*TST*1~IEA*0*1~";
        var document = await new X12Parser().ParseAsync(new StringReader(x12), X12Delimiters.Default);
        Assert.Contains(document.Diagnostics, diagnostic => diagnostic.Code == "NX1007");
        Assert.Contains(document.Diagnostics, diagnostic => diagnostic.Code == "NX1008");
    }

    [Fact]
    public async Task PreservesNonAsciiInputForValidation()
    {
        var source = TestData.ValidInterchange.Replace("ACME", "CAF\u00e9", StringComparison.Ordinal);
        await using var stream = new MemoryStream(Encoding.Latin1.GetBytes(source));
        var document = await new X12Parser().ParseAsync(stream);
        var transaction = document.Interchanges[0].Groups[0].Transactions[0];
        Assert.Equal("CAF\u00e9", transaction.GetValue("N102"));
        var schema = new X12TransactionSchema(
            "999",
            "005010",
            [
                new X12SegmentDefinition(
                    "N1",
                    "Name",
                    Elements:
                    [
                        new X12ElementDefinition(
                            2,
                            "Name",
                            DataType: X12DataType.Identifier),
                    ]),
            ]);
        var diagnostics = await new X12Validator().ValidateAsync(
            document,
            new InMemorySchemaProvider([schema]));
        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == "NX3203");
    }

    [Fact]
    public async Task GeneratesTa1OnlyWhenRequested()
    {
        var service = new X12AcknowledgmentService();
        var notRequested = await ParseValidAsync();
        var requestedSource = TestData.ValidInterchange.Replace(
            "*000000001*0*T*",
            "*000000001*1*T*",
            StringComparison.Ordinal);
        await using var stream = new MemoryStream(Encoding.ASCII.GetBytes(requestedSource));
        var requested = await new X12Parser().ParseAsync(stream);

        var skipped = service.GenerateDocument(
            notRequested,
            [],
            X12AcknowledgmentStandard.Implementation999,
            X12Ta1GenerationMode.RequestedOnly);
        var generated = service.GenerateDocument(
            requested,
            [],
            X12AcknowledgmentStandard.Implementation999,
            X12Ta1GenerationMode.RequestedOnly);

        Assert.Empty(skipped.Interchanges[0].ControlSegments);
        Assert.Single(generated.Interchanges[0].ControlSegments);
    }

    [Fact]
    public async Task GeneratesTa1ForDuplicateOrMissingSourceControlNumbers()
    {
        var document = await ParseValidAsync();
        var duplicate = await ParseValidAsync();
        document.Interchanges.Add(duplicate.Interchanges[0]);
        document.Interchanges[0].Header!.SetElement(13, string.Empty);
        document.Interchanges[0].Trailer!.SetElement(2, string.Empty);

        var generated = new X12AcknowledgmentService().GenerateDocument(
            document,
            [],
            X12AcknowledgmentStandard.Implementation999,
            X12Ta1GenerationMode.Always);

        Assert.Equal(2, generated.Interchanges.Count);
        Assert.All(generated.Interchanges, interchange => Assert.Single(interchange.ControlSegments));
    }

    [Fact]
    public async Task ReportsDuplicateControlNumbersAndHierarchyErrors()
    {
        var document = await ParseValidAsync();
        var group = document.Interchanges[0].Groups[0];
        var duplicate = new X12TransactionSet(document.Delimiters);
        duplicate.Segments.Add(Segment("ST", "837", group.Transactions[0].ControlNumber!));
        duplicate.Segments.Add(Segment("HL", "2", "9"));
        duplicate.Segments.Add(Segment("LX", "2"));
        duplicate.Segments.Add(Segment("SE", "4", group.Transactions[0].ControlNumber!));
        group.Transactions.Add(duplicate);

        var diagnostics = await new X12Validator().ValidateAsync(document);
        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == "NX2203");
        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == "NX2207");
        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == "NX2208");
        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == "NX2209");
    }

    [Fact]
    public async Task SupportsDiagnosticSuppressionPolicy()
    {
        var document = await ParseValidAsync();
        document.Interchanges[0].Groups[0].Transactions[0].Segments[^1].SetElement(1, "999");
        var diagnostics = await new X12Validator().ValidateAsync(
            document,
            options: new X12ValidationOptions(
                SuppressedDiagnosticCodes: new HashSet<string>(["NX2202"], StringComparer.Ordinal)));
        Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Code == "NX2202");
    }

    [Fact]
    public async Task ProjectsDiagnosticsIntoEnvelopeHierarchy()
    {
        var document = await ParseValidAsync();
        document.Interchanges[0].Groups[0].Transactions[0].Segments[^1].SetElement(1, "999");
        var diagnostics = await new X12Validator().ValidateAsync(document);
        var hierarchy = X12DiagnosticHierarchyBuilder.Build(document, diagnostics);
        var interchange = Assert.Single(hierarchy.Interchanges);
        var group = Assert.Single(interchange.Groups);
        var transaction = Assert.Single(group.Transactions);
        Assert.Contains(transaction.Diagnostics, diagnostic => diagnostic.Code == "NX2202");
        Assert.Contains(
            transaction.Segments.SelectMany(static pair => pair.Value),
            diagnostic => diagnostic.Code == "NX2202");
    }

    [Fact]
    public async Task SupportsComponentPathsAndShorthandQualifiers()
    {
        var document = await ParseValidAsync();
        var transaction = document.Interchanges[0].Groups[0].Transactions[0];
        transaction.SetValue("N1[ST]03-2", "SECOND");
        Assert.Equal("SECOND", transaction.GetValue("/TRANSACTION/N1[ST]03-2"));
        Assert.Equal(":SECOND", transaction.GetValue("N1[1=ST]03"));
    }

    [Fact]
    public async Task SelectsSchemaUsingFullEnvelopeContext()
    {
        var document = await ParseValidAsync();
        var provider = new CapturingSchemaProvider();
        await new X12Validator().ValidateAsync(document, provider);
        Assert.NotNull(provider.Selection);
        Assert.Equal("999", provider.Selection.TransactionSetIdentifier);
        Assert.Equal("00501", provider.Selection.InterchangeVersion);
        Assert.Equal("005010", provider.Selection.GroupVersion);
        Assert.Equal("PO", provider.Selection.FunctionalIdentifier);
    }

    [Fact]
    public async Task LoadsCallerOwnedDataElementMetadataIntoLegacyMaps()
    {
        const string catalogXml =
            "<data_elements>" +
            "<data_ele ele_num=\"127\" data_type=\"AN\" min_len=\"1\" max_len=\"30\" name=\"Reference\" />" +
            "<data_ele ele_num=\"127\" data_type=\"AN\" min_len=\"1\" max_len=\"30\" name=\"Reference\" />" +
            "</data_elements>";
        const string mapXml =
            "<transaction xid=\"TST\"><segment xid=\"REF\"><name>Reference</name><usage>R</usage><max_use>1</max_use>" +
            "<element xid=\"REF02\"><data_ele>127</data_ele><usage>R</usage><seq>02</seq></element></segment></transaction>";
        await using var catalogStream = new MemoryStream(Encoding.UTF8.GetBytes(catalogXml));
        await using var mapStream = new MemoryStream(Encoding.UTF8.GetBytes(mapXml));
        var catalog = await X12LegacyDataElementCatalog.LoadAsync(catalogStream);
        var schema = await X12LegacyMapLoader.LoadAsync(mapStream, "005010", catalog);
        var element = schema.Segments[0].Elements![0];
        Assert.Equal(X12DataType.String, element.DataType);
        Assert.Equal(1, element.MinLength);
        Assert.Equal(30, element.MaxLength);
    }

    [Fact]
    public async Task LoadsCallerOwnedLegacyExternalCodesWithExclusions()
    {
        const string xml =
            "<codesets><codeset><id>states</id><version><code>MI</code><code>NV</code></version></codeset></codesets>";
        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        var provider = await X12LegacyCodeListProvider.LoadAsync(stream);
        Assert.True(provider.Contains("states", "MI"));
        Assert.False(provider.Contains("states", "ZZ"));

        await using var excludedStream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        var excluded = await X12LegacyCodeListProvider.LoadAsync(excludedStream, ["states"]);
        Assert.True(excluded.Contains("states", "ZZ"));
    }

    [Fact]
    public async Task ExtractsDetailedReusableMetadata()
    {
        var metadata = X12MetadataExtractor.Extract(await ParseValidAsync());
        var interchange = Assert.Single(metadata.Interchanges);
        Assert.Equal("SENDER", interchange.SenderIdentifier);
        Assert.Equal("RECEIVER", interchange.ReceiverIdentifier);
        Assert.Equal("00501", interchange.Version);
        var group = Assert.Single(interchange.Groups);
        Assert.Equal("PO", group.FunctionalIdentifier);
        var transaction = Assert.Single(group.Transactions);
        Assert.Equal("999", transaction.Identifier);
        Assert.True(transaction.SegmentCounts.ContainsKey("N1"));
    }

    private static async Task<IReadOnlyList<X12Segment>> ReadSegments(
        X12Tokenizer tokenizer,
        string value)
    {
        var segments = new List<X12Segment>();
        await foreach (var segment in tokenizer.TokenizeAsync(new StringReader(value), X12Delimiters.Default))
        {
            segments.Add(segment);
        }

        return segments;
    }

    private static async Task<X12Document> ParseValidAsync()
    {
        await using var stream = new MemoryStream(Encoding.ASCII.GetBytes(TestData.ValidInterchange));
        return await new X12Parser().ParseAsync(stream);
    }

    private static X12Segment Segment(string tag, params string[] elements) =>
        new(tag, elements.Select(static value => new X12Element(value)), default);

    private sealed class CapturingSchemaProvider : IX12SchemaProvider
    {
        public X12SchemaSelection? Selection { get; private set; }

        public ValueTask<X12TransactionSchema?> GetSchemaAsync(
            string transactionSetIdentifier,
            string? version,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<X12TransactionSchema?>(null);

        public ValueTask<X12TransactionSchema?> GetSchemaAsync(
            X12SchemaSelection selection,
            CancellationToken cancellationToken = default)
        {
            Selection = selection;
            return ValueTask.FromResult<X12TransactionSchema?>(
                new X12TransactionSchema(selection.TransactionSetIdentifier, selection.GroupVersion!, []));
        }
    }
}
