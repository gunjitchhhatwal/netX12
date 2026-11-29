using System.Text;
using System.Xml;
using NetX12.Metadata;
using NetX12.Model;
using NetX12.Parsing;
using NetX12.Schemas;
using NetX12.Validation;

namespace NetX12.Tests;

public sealed class ExtendedBehaviorTests
{
    [Theory]
    [InlineData(X12SyntaxRuleType.Paired, "S", true)]
    [InlineData(X12SyntaxRuleType.Paired, "S***", true)]
    [InlineData(X12SyntaxRuleType.Paired, "S*A*B*C", true)]
    [InlineData(X12SyntaxRuleType.Paired, "S*A**", false)]
    [InlineData(X12SyntaxRuleType.Paired, "S*A*B*", false)]
    [InlineData(X12SyntaxRuleType.Required, "S", false)]
    [InlineData(X12SyntaxRuleType.Required, "S***", false)]
    [InlineData(X12SyntaxRuleType.Required, "S**B*", true)]
    [InlineData(X12SyntaxRuleType.Exclusion, "S", true)]
    [InlineData(X12SyntaxRuleType.Exclusion, "S*A**", true)]
    [InlineData(X12SyntaxRuleType.Exclusion, "S*A*B*", false)]
    [InlineData(X12SyntaxRuleType.Conditional, "S", true)]
    [InlineData(X12SyntaxRuleType.Conditional, "S**B*", true)]
    [InlineData(X12SyntaxRuleType.Conditional, "S*A*B*C", true)]
    [InlineData(X12SyntaxRuleType.Conditional, "S*A*B*", false)]
    [InlineData(X12SyntaxRuleType.ListConditional, "S", true)]
    [InlineData(X12SyntaxRuleType.ListConditional, "S**B*", true)]
    [InlineData(X12SyntaxRuleType.ListConditional, "S*A**C", true)]
    [InlineData(X12SyntaxRuleType.ListConditional, "S*A**", false)]
    public async Task EvaluatesSyntaxRuleTruthTables(
        X12SyntaxRuleType ruleType,
        string segment,
        bool expectedValid)
    {
        var schema = new X12TransactionSchema(
            "TST",
            "005010",
            [
                new X12SegmentDefinition(
                    "S",
                    "Syntax",
                    Elements:
                    [
                        new X12ElementDefinition(1, "First"),
                        new X12ElementDefinition(2, "Second"),
                        new X12ElementDefinition(3, "Third"),
                    ],
                    SyntaxRules: [new X12SyntaxRule(ruleType, [1, 2, 3])]),
            ]);
        var document = await ParseTransactionAsync(segment);

        var diagnostics = await new X12Validator().ValidateAsync(
            document,
            new InMemorySchemaProvider([schema]));

        Assert.Equal(
            expectedValid ? 0 : 1,
            diagnostics.Count(diagnostic => diagnostic.Code == "NX3220"));
    }

    [Fact]
    public void PathMutationChangesOnlyTheSelectedComponent()
    {
        var transaction = new X12TransactionSet(TestData.Delimiters);
        transaction.Segments.Add(Segment("SVC", "HC:99213:25", "UNCHANGED"));

        transaction.SetValue("SVC01-2", "99214");

        Assert.Equal("HC:99214:25", transaction.GetValue("SVC01"));
        Assert.Equal("HC", transaction.GetValue("SVC01-1"));
        Assert.Equal("25", transaction.GetValue("SVC01-3"));
        Assert.Equal("UNCHANGED", transaction.GetValue("SVC02"));
    }

    [Fact]
    public void PathsDistinguishMissingEmptyRepeatedAndCompositeValues()
    {
        var transaction = new X12TransactionSet(TestData.Delimiters);
        transaction.Segments.Add(Segment("SVC", string.Empty, "A:B^C:D", "A::C"));

        Assert.Null(transaction.GetValue("N102"));
        Assert.Null(transaction.GetValue("SVC04"));
        Assert.Equal(string.Empty, transaction.GetValue("SVC01"));
        Assert.Equal("A:B^C:D", transaction.GetValue("SVC02"));
        Assert.Equal(["A:B", "C:D"], transaction.Segments[0].Elements[1].Repetitions(TestData.Delimiters));
        Assert.Equal(string.Empty, transaction.GetValue("SVC03-2"));
        Assert.Null(transaction.GetValue("SVC03-4"));
    }

    [Theory]
    [InlineData("A")]
    [InlineData("TOOLONG01")]
    [InlineData("N1[")]
    [InlineData("N1[=ST]")]
    [InlineData("N1-2")]
    [InlineData("N102-")]
    public void RejectsMalformedPaths(string path)
    {
        var transaction = new X12TransactionSet(TestData.Delimiters);
        transaction.Segments.Add(Segment("N1", "ST", "ACME"));

        Assert.Throws<FormatException>(() => transaction.GetValue(path));
    }

    [Fact]
    public async Task AssignsRepeatedNestedLoopsToTheirOwningParents()
    {
        var document = await ParseTransactionAsync(
            "CLM*A~LX*1~SV1*FIRST~CLM*B~LX*1~SV1*SECOND");
        var transaction = document.Interchanges[0].Groups[0].Transactions[0];
        var service = new X12LoopDefinition(
            "SERVICE",
            "LX",
            Segments:
            [
                new X12SegmentDefinition("LX", "Service index", 1, 1),
                new X12SegmentDefinition("SV1", "Service", 1, 1),
            ]);
        var schema = new X12TransactionSchema(
            "TST",
            "005010",
            [],
            [
                new X12LoopDefinition(
                    "CLAIM",
                    "CLM",
                    Segments: [new X12SegmentDefinition("CLM", "Claim", 1, 1)],
                    Loops: [service]),
            ]);

        var result = new X12MapWalker().Walk(transaction, schema);
        var claims = result.Root.Children.Where(loop => loop.Id == "CLAIM").ToArray();

        Assert.Equal(2, claims.Length);
        Assert.Equal("A", claims[0].Segments.Single().Element(1));
        Assert.Equal("FIRST", claims[0].Children.Single().Segments.Single(segment => segment.Tag == "SV1").Element(1));
        Assert.Equal("B", claims[1].Segments.Single().Element(1));
        Assert.Equal("SECOND", claims[1].Children.Single().Segments.Single(segment => segment.Tag == "SV1").Element(1));
    }

    [Fact]
    public async Task ValidatesRequiredOptionalProhibitedAndAllowedValuesPrecisely()
    {
        var document = await ParseTransactionAsync("AAA***NOTUSED*BAD");
        var schema = new X12TransactionSchema(
            "TST",
            "005010",
            [
                new X12SegmentDefinition(
                    "AAA",
                    "Rules",
                    Elements:
                    [
                        new X12ElementDefinition(1, "Required", Required: true),
                        new X12ElementDefinition(2, "Optional"),
                        new X12ElementDefinition(3, "Not used", Prohibited: true),
                        new X12ElementDefinition(4, "Code", AllowedValues: ["OK"]),
                    ]),
            ]);

        var diagnostics = await new X12Validator().ValidateAsync(
            document,
            new InMemorySchemaProvider([schema]));

        Assert.Contains(diagnostics, diagnostic =>
            diagnostic.Code == "NX3200" && diagnostic.Location.ElementIndex == 1);
        Assert.DoesNotContain(diagnostics, diagnostic =>
            diagnostic.Location.ElementIndex == 2 && diagnostic.Code.StartsWith("NX32", StringComparison.Ordinal));
        Assert.Contains(diagnostics, diagnostic =>
            diagnostic.Code == "NX3207" && diagnostic.Location.ElementIndex == 3);
        Assert.Contains(diagnostics, diagnostic =>
            diagnostic.Code == "NX3202" && diagnostic.Location.ElementIndex == 4);
    }

    [Fact]
    public async Task MetadataCountsRemainScopedAcrossInterchangesAndGroups()
    {
        const string input =
            "ISA*00*          *00*          *ZZ*SENDER1        *ZZ*RECEIVER1      *260101*1200*^*00501*000000001*0*T*:~" +
            "GS*PO*SENDER1*RECEIVER1*20260101*1200*1*X*005010~ST*850*0001~BEG*00~SE*3*0001~GE*1*1~" +
            "GS*FA*SENDER1*RECEIVER1*20260101*1201*2*X*005010~ST*999*0002~AK1*PO*1~SE*3*0002~GE*1*2~" +
            "IEA*2*000000001~" +
            "ISA*00*          *00*          *ZZ*SENDER2        *ZZ*RECEIVER2      *260101*1202*^*00501*000000002*0*T*:~" +
            "GS*HC*SENDER2*RECEIVER2*20260101*1202*3*X*005010~ST*837*0003~BHT*0019~SE*3*0003~GE*1*3~" +
            "IEA*1*000000002~";
        var metadata = X12MetadataExtractor.Extract(await ParseAsync(input));

        Assert.Equal(2, metadata.Interchanges.Count);
        Assert.Equal(2, metadata.Interchanges[0].Groups.Count);
        Assert.Equal("850", metadata.Interchanges[0].Groups[0].Transactions.Single().Identifier);
        Assert.Equal("999", metadata.Interchanges[0].Groups[1].Transactions.Single().Identifier);
        Assert.Equal("837", metadata.Interchanges[1].Groups.Single().Transactions.Single().Identifier);
        Assert.Equal(1, metadata.Interchanges[0].Groups[0].Transactions.Single().SegmentCounts["BEG"]);
        Assert.False(metadata.Interchanges[1].Groups.Single().Transactions.Single().SegmentCounts.ContainsKey("BEG"));
    }

    [Fact]
    public async Task LegacyMapDirectoryReportsMissingAndMalformedMapFiles()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"netx12-map-errors-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(directory, "maps.xml"),
                "<maps><version icvn=\"00501\"><map vriic=\"005010\" fic=\"ZZ\">missing.xml</map></version></maps>");
            await Assert.ThrowsAsync<FileNotFoundException>(() =>
                X12LegacyMapDirectoryProvider.LoadAsync(directory));

            await File.WriteAllTextAsync(Path.Combine(directory, "missing.xml"), "<transaction");
            await Assert.ThrowsAsync<XmlException>(() =>
                X12LegacyMapDirectoryProvider.LoadAsync(directory));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("<not-maps><map>map.xml</map></not-maps>")]
    [InlineData("<maps><version icvn=\"00501\"><map vriic=\"005010\" fic=\"ZZ\"> </map></version></maps>")]
    public async Task LegacyMapIndexRejectsInvalidCatalogEntries(string xml)
    {
        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));

        await Assert.ThrowsAsync<FormatException>(() => X12LegacyMapIndex.LoadAsync(stream));
    }

    private static Task<X12Document> ParseTransactionAsync(string body) =>
        ParseAsync(
            "ISA*00*          *00*          *ZZ*SENDER         *ZZ*RECEIVER       *260101*1200*^*00501*000000001*0*T*:~" +
            "GS*ZZ*SENDER*RECEIVER*20260101*1200*1*X*005010~" +
            $"ST*TST*0001~{body}~SE*3*0001~GE*1*1~IEA*1*000000001~");

    private static Task<X12Document> ParseAsync(string value) =>
        new X12Parser().ParseAsync(new StringReader(value), TestData.Delimiters);

    private static X12Segment Segment(string tag, params string[] elements) =>
        new(tag, elements.Select(static value => new X12Element(value)), default);
}
