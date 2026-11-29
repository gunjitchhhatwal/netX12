using NetX12.Acknowledgments;
using NetX12.Diagnostics;
using NetX12.Normalization;
using NetX12.Parsing;
using NetX12.Reporting;
using NetX12.Schemas;
using NetX12.Validation;
using NetX12.Writing;
using NetX12.Xml;

namespace NetX12.Tests;

public sealed class AdvancedFeatureTests
{
    [Fact]
    public async Task SupportsPathQueryMutationAndDeletion()
    {
        var document = await ParseAsync(TestData.ValidInterchange);
        var transaction = Assert.Single(Assert.Single(Assert.Single(document.Interchanges).Groups).Transactions);

        Assert.Equal("ACME", transaction.GetValue("N102"));
        Assert.Single(transaction.Select("N1[1=ST]"));

        transaction.SetValue("N1[1=ST]02", "CONTOSO");
        Assert.Equal("CONTOSO", transaction.GetValue("N102"));
        Assert.Equal(1, transaction.Delete("N1"));
        Assert.Empty(transaction.Select("N1"));
    }

    [Fact]
    public void ExposesComponentsAndRepetitions()
    {
        var element = new NetX12.Model.X12Element("A:B^C:D");

        Assert.Equal(["A", "B^C", "D"], element.Components(TestData.Delimiters));
        Assert.Equal(["A:B", "C:D"], element.Repetitions(TestData.Delimiters));
    }

    [Fact]
    public async Task WalksNestedLoopsAndDetectsOccurrenceErrors()
    {
        const string input =
            "ISA*00*          *00*          *ZZ*SENDER         *ZZ*RECEIVER       *260101*1200*^*00501*000000001*0*T*:~" +
            "GS*PO*SENDER*RECEIVER*20260101*1200*1*X*005010~" +
            "ST*TST*0001~CLM*A~LX*1~SV1*X~LX*2~SV1*Y~SE*7*0001~GE*1*1~IEA*1*000000001~";
        var transaction = Assert.Single(Assert.Single(Assert.Single(
            (await ParseAsync(input)).Interchanges).Groups).Transactions);
        var service = new X12LoopDefinition(
            "SERVICE",
            "LX",
            1,
            1,
            Segments:
            [
                new X12SegmentDefinition("LX", "Service index", 1, 1),
                new X12SegmentDefinition("SV1", "Service", 1, 1),
            ]);
        var schema = new X12TransactionSchema(
            "TST",
            "005010",
            [
                new X12SegmentDefinition("ST", "Header", 1, 1),
                new X12SegmentDefinition("SE", "Trailer", 1, 1),
            ],
            [
                new X12LoopDefinition(
                    "CLAIM",
                    "CLM",
                    1,
                    1,
                    Segments: [new X12SegmentDefinition("CLM", "Claim", 1, 1)],
                    Loops: [service]),
            ]);

        var result = new X12MapWalker().Walk(transaction, schema);

        var claim = Assert.Single(result.Root.Select("CLAIM"));
        Assert.Equal(2, claim.Select("SERVICE").Count());
        Assert.Contains(result.Diagnostics, diagnostic =>
            diagnostic.Code == "NX3300" && diagnostic.Message.Contains("SERVICE", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ValidatesSyntaxRulesRepetitionsAndComponents()
    {
        const string input =
            "ISA*00*          *00*          *ZZ*SENDER         *ZZ*RECEIVER       *260101*1200*^*00501*000000001*0*T*:~" +
            "GS*PO*SENDER*RECEIVER*20260101*1200*1*X*005010~" +
            "ST*TST*0001~AAA*A:B^C~SE*3*0001~GE*1*1~IEA*1*000000001~";
        var document = await ParseAsync(input);
        var schema = new X12TransactionSchema(
            "TST",
            "005010",
            [
                new X12SegmentDefinition(
                    "AAA",
                    "Synthetic",
                    1,
                    1,
                    [
                        new X12ElementDefinition(
                            1,
                            "Composite",
                            true,
                            MaxRepetitions: 1,
                            Components:
                            [
                                new X12ElementDefinition(1, "First", true),
                                new X12ElementDefinition(2, "Second", true),
                            ]),
                        new X12ElementDefinition(2, "Paired value"),
                    ],
                    [new X12SyntaxRule(X12SyntaxRuleType.Paired, [1, 2])]),
            ]);

        var diagnostics = await new X12Validator().ValidateAsync(
            document,
            new InMemorySchemaProvider([schema]));

        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == "NX3204");
        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == "NX3220");
    }

    [Fact]
    public async Task ValidatesCompositeComponentsWithoutCheckingTheSeparatorAsData()
    {
        const string input =
            "ISA*00*          *00*          *ZZ*SENDER         *ZZ*RECEIVER       *260101*1200*U*00401*000000001*0*T*>~" +
            "GS*PO*SENDER*RECEIVER*20260101*1200*1*X*004010~" +
            "ST*TST*0001~AAA*AD>D0120~SE*3*0001~GE*1*1~IEA*1*000000001~";
        await using var stream = new MemoryStream(System.Text.Encoding.ASCII.GetBytes(input));
        var document = await new X12Parser().ParseAsync(stream);
        var schema = new X12TransactionSchema(
            "TST",
            "004010",
            [
                new X12SegmentDefinition(
                    "AAA",
                    "Synthetic",
                    Elements:
                    [
                        new X12ElementDefinition(
                            1,
                            "Composite",
                            Components:
                            [
                                new X12ElementDefinition(1, "Qualifier", true),
                                new X12ElementDefinition(2, "Procedure", true),
                            ]),
                    ]),
            ]);

        var diagnostics = await new X12Validator().ValidateAsync(
            document,
            new InMemorySchemaProvider([schema]),
            options: new X12ValidationOptions(CharacterSet: X12CharacterSet.Basic));

        Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Code is "NX3203" or "NX3212");
    }

    [Fact]
    public async Task MeasuresNumericComponentLengthWithoutSignOrDecimalPoint()
    {
        const string input =
            "ISA*00*          *00*          *ZZ*SENDER         *ZZ*RECEIVER       *260101*1200*^*00501*000000001*0*T*:~" +
            "GS*PO*SENDER*RECEIVER*20260101*1200*1*X*005010~" +
            "ST*TST*0001~AAA*-12345.67:OK~SE*3*0001~GE*1*1~IEA*1*000000001~";
        var document = await ParseAsync(input);
        var schema = new X12TransactionSchema(
            "TST",
            "005010",
            [
                new X12SegmentDefinition(
                    "AAA",
                    "Synthetic",
                    Elements:
                    [
                        new X12ElementDefinition(
                            1,
                            "Composite",
                            Components:
                            [
                                new X12ElementDefinition(
                                    1,
                                    "Amount",
                                    true,
                                    MinLength: 1,
                                    MaxLength: 7,
                                    DataType: X12DataType.Decimal),
                                new X12ElementDefinition(2, "Qualifier", true),
                            ]),
                    ]),
            ]);

        var diagnostics = await new X12Validator().ValidateAsync(
            document,
            new InMemorySchemaProvider([schema]));

        Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Code == "NX3211");
    }

    [Fact]
    public async Task NormalizerRepairsEnvelopeValuesAndReportsChanges()
    {
        var malformed = TestData.ValidInterchange
            .Replace("SE*3*0001", "SE*99*9999", StringComparison.Ordinal)
            .Replace("GE*1*1", "GE*9*9", StringComparison.Ordinal);
        var document = await ParseAsync(malformed);

        var changes = new X12Normalizer().Normalize(document);
        var diagnostics = await new X12Validator().ValidateAsync(document);

        Assert.Contains(changes, change => change.Code == "NXN030");
        Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Code is "NX2201" or "NX2202" or "NX2101" or "NX2102");
    }

    [Fact]
    public async Task CreatesHtmlAndJsonReports()
    {
        var document = await ParseAsync(TestData.ValidInterchange);
        var diagnostic = new X12Diagnostic(
            "TEST",
            "Synthetic",
            X12DiagnosticSeverity.Warning,
            document.Segments().ElementAt(3).Location);

        var html = X12HtmlReport.Create(document, [diagnostic]);
        var json = X12DiagnosticJson.Serialize([diagnostic]);

        Assert.Contains("<!doctype html>", html, StringComparison.Ordinal);
        Assert.Contains("TEST: Synthetic", html, StringComparison.Ordinal);
        Assert.Contains("\"Code\": \"TEST\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ValidatesExternalCodeListsThroughProvider()
    {
        var document = await ParseAsync(TestData.ValidInterchange);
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
                            "Entity name",
                            ExternalCodeList: "partners"),
                    ]),
            ]);
        var schemas = new InMemorySchemaProvider([schema]);

        var missing = await new X12Validator().ValidateAsync(document, schemas);
        var valid = await new X12Validator().ValidateAsync(
            document,
            schemas,
            new InMemoryCodeListProvider(
                new Dictionary<string, IReadOnlySet<string>>
                {
                    ["partners"] = new HashSet<string>(["ACME"]),
                }));
        var invalid = await new X12Validator().ValidateAsync(
            document,
            schemas,
            new InMemoryCodeListProvider(
                new Dictionary<string, IReadOnlySet<string>>
                {
                    ["partners"] = new HashSet<string>(["CONTOSO"]),
                }));

        Assert.Contains(missing, diagnostic => diagnostic.Code == "NX3205");
        Assert.DoesNotContain(valid, diagnostic => diagnostic.Code is "NX3205" or "NX3206");
        Assert.Contains(invalid, diagnostic => diagnostic.Code == "NX3206");
    }

    [Fact]
    public async Task RoundTripsMultipleInterchangesAndTa1ThroughXml()
    {
        var source = await ParseAsync(TestData.ValidInterchange + TestData.ValidInterchange);
        source.Interchanges[0].ControlSegments.Add(
            new NetX12.Model.X12Segment(
                "TA1",
                [
                    new NetX12.Model.X12Element("000000001"),
                    new NetX12.Model.X12Element("260101"),
                    new NetX12.Model.X12Element("1200"),
                    new NetX12.Model.X12Element("A"),
                    new NetX12.Model.X12Element("000"),
                ],
                default));

        var restored = X12XmlConverter.FromXml(X12XmlConverter.ToXml(source));

        Assert.Equal(2, restored.Interchanges.Count);
        Assert.Single(restored.Interchanges[0].ControlSegments);
        Assert.Equal("TA1", restored.Interchanges[0].ControlSegments[0].Tag);
    }

    [Fact]
    public async Task GeneratesDetailed999AndTa1ForEveryInterchange()
    {
        var document = await ParseAsync(TestData.ValidInterchange + TestData.ValidInterchange);
        var firstTransaction = document.Interchanges[0].Groups[0].Transactions[0];
        var error = new X12Diagnostic(
            "NX3200",
            "Missing value",
            X12DiagnosticSeverity.Error,
            firstTransaction.Segments[1].Location with { ElementIndex = 2 });
        var service = new X12AcknowledgmentService();

        var acknowledgments = service.GenerateFunctionalAcknowledgments(
            document,
            [error],
            X12AcknowledgmentStandard.Implementation999);
        var ta1 = service.GenerateTa1Acknowledgments(document, [error]);

        Assert.Equal(2, acknowledgments.Count);
        var ik3 = acknowledgments[0].Segments.Single(segment => segment.Tag == "IK3");
        var ik4 = acknowledgments[0].Segments.Single(segment => segment.Tag == "IK4");
        Assert.Equal("N1", ik3.Element(1));
        Assert.Equal(firstTransaction.Segments[1].Location.SegmentIndex.ToString(), ik3.Element(2));
        Assert.Equal("2", ik4.Element(1));
        Assert.Equal("R", acknowledgments[0].Segments.Single(segment => segment.Tag == "AK9").Element(1));
        Assert.Equal("A", acknowledgments[1].Segments.Single(segment => segment.Tag == "AK9").Element(1));
        Assert.Equal(2, ta1.Count);
        Assert.Equal("R", ta1[0].Element(4));
        Assert.Equal("A", ta1[1].Element(4));
    }

    [Fact]
    public async Task BuildsWritableAcknowledgmentDocument()
    {
        var source = await ParseAsync(TestData.ValidInterchange);
        var acknowledgment = new X12AcknowledgmentService().GenerateDocument(
            source,
            [],
            X12AcknowledgmentStandard.Implementation999,
            includeTa1: true);
        var output = new StringWriter();

        await new X12Writer().WriteAsync(acknowledgment, output);
        var reparsed = await ParseAsync(output.ToString());

        var interchange = Assert.Single(reparsed.Interchanges);
        Assert.Single(interchange.ControlSegments);
        Assert.Equal("999", Assert.Single(Assert.Single(interchange.Groups).Transactions).Identifier);
    }

    [Fact]
    public async Task LoadsCallerSuppliedLegacyMapShape()
    {
        const string map = """
            <transaction xid="TST">
              <loop xid="ST_LOOP">
                <usage>R</usage>
                <repeat>1</repeat>
                <segment xid="ST">
                  <name>Header</name>
                  <usage>R</usage>
                  <max_use>1</max_use>
                  <element xid="ST01">
                    <name>Identifier</name>
                    <usage>R</usage>
                    <seq>01</seq>
                    <external>transaction-identifiers</external>
                    <valid_codes><code>TST</code></valid_codes>
                  </element>
                </segment>
                <loop xid="DETAIL">
                  <usage>S</usage>
                  <repeat>&gt;1</repeat>
                  <segment xid="AAA">
                    <name>Synthetic</name>
                    <usage>R</usage>
                    <max_use>2</max_use>
                    <element xid="AAA01">
                      <name>Value</name>
                      <usage>R</usage>
                      <seq>01</seq>
                    </element>
                  </segment>
                </loop>
              </loop>
            </transaction>
            """;
        await using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(map));

        var schema = await X12LegacyMapLoader.LoadAsync(stream, "005010");

        Assert.Equal("TST", schema.TransactionSetIdentifier);
        var root = Assert.Single(schema.Loops!);
        Assert.Equal("ST_LOOP", root.Id);
        Assert.Equal("ST", root.StartTag);
        Assert.Equal(int.MaxValue, Assert.Single(root.Loops!).MaxOccurs);
        var identifier = Assert.Single(Assert.Single(root.Segments!).Elements!);
        Assert.Equal(["TST"], identifier.AllowedValues);
        Assert.Equal("transaction-identifiers", identifier.ExternalCodeList);
    }

    [Fact]
    public async Task LoadsAttributeBasedMapMetadataAndCompositeRules()
    {
        const string map = """
            <transaction xid="TST" name="Synthetic transaction">
              <loop xid="ST_LOOP" name="Transaction" type="explicit" pos="0200" usage="R" repeat="1">
                <segment xid="ST" name="Header" usage="R" pos="0100" max_use="1" end_tag="SE">
                  <element xid="ST01" data_ele="143" name="Identifier" usage="R" seq="1">
                    <valid_codes><code>TST</code></valid_codes>
                  </element>
                </segment>
                <segment xid="AAA" name="Synthetic" usage="S" pos="0200" max_use="1">
                  <element xid="AAA01" data_ele="127" refdes="AAA01" name="Reference" usage="S" seq="1">
                    <regex>[0-9]{3}</regex>
                    <valid_codes external="references" />
                  </element>
                  <composite xid="AAA02" name="Composite" usage="S" seq="2" repeat="1">
                    <syntax>P0102</syntax>
                    <element xid="AAA02-01" data_ele="127" name="First" usage="S" seq="1" />
                    <element xid="AAA02-02" data_ele="127" name="Second" usage="S" seq="2" />
                  </composite>
                </segment>
              </loop>
            </transaction>
            """;
        const string catalog = """
            <data_elements>
              <data_ele ele_num="143" data_type="ID" min_len="3" max_len="3" name="Transaction identifier" />
              <data_ele ele_num="127" data_type="AN" min_len="1" max_len="30" name="Reference" />
            </data_elements>
            """;
        await using var catalogStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(catalog));
        await using var mapStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(map));

        var metadata = await X12LegacyDataElementCatalog.LoadAsync(catalogStream);
        var schema = await X12LegacyMapLoader.LoadAsync(mapStream, "005010", metadata);

        Assert.Equal("Synthetic transaction", schema.Name);
        var loop = Assert.Single(schema.Loops!);
        Assert.Equal("Transaction", loop.Name);
        Assert.Equal(X12LoopKind.Explicit, loop.Kind);
        Assert.Equal(200, loop.Position);
        Assert.Equal(["TST"], loop.QualifierValues);
        var segments = Assert.IsAssignableFrom<IReadOnlyList<X12SegmentDefinition>>(loop.Segments);
        var header = segments[0];
        Assert.Equal(100, header.Position);
        Assert.Equal("SE", header.EndTag);
        var elements = Assert.IsAssignableFrom<IReadOnlyList<X12ElementDefinition>>(segments[1].Elements);
        var reference = elements[0];
        Assert.Equal("AAA01", reference.Identifier);
        Assert.Equal("127", reference.DataElementId);
        Assert.Equal("AAA01", reference.ReferenceDesignator);
        Assert.Equal("[0-9]{3}", reference.Pattern);
        Assert.Equal("references", reference.ExternalCodeList);
        Assert.Single(elements[1].SyntaxRules!);
    }

    [Fact]
    public async Task ValidatesSegmentsWithinTheirWalkedLoops()
    {
        const string input =
            "ISA*00*          *00*          *ZZ*SENDER         *ZZ*RECEIVER       *260101*1200*^*00501*000000001*0*T*:~" +
            "GS*PO*SENDER*RECEIVER*20260101*1200*1*X*005010~" +
            "ST*TST*0001~AAA*A~REF*X*123~AAA*B~REF*Y*12A*NOTUSED~CMP*ONLY~SE*7*0001~GE*1*1~IEA*1*000000001~";
        const string map = """
            <transaction xid="TST">
              <loop xid="ST_LOOP" type="explicit" usage="R" repeat="1">
                <segment xid="ST" name="Header" usage="R" max_use="1" />
                <segment xid="SE" name="Trailer" usage="R" max_use="1" />
                <loop xid="DETAIL" name="Detail area" type="wrapper" usage="R" repeat="1">
                  <loop xid="FIRST" usage="S" repeat="1">
                    <segment xid="AAA" name="First qualifier" usage="R" max_use="1">
                      <element xid="AAA01" name="Qualifier" data_type="ID" usage="R" seq="1">
                        <valid_codes><code>A</code></valid_codes>
                      </element>
                    </segment>
                    <segment xid="REF" name="First reference" usage="R" max_use="1">
                      <element xid="REF01" name="Code" data_type="ID" usage="R" seq="1">
                        <valid_codes><code>X</code></valid_codes>
                      </element>
                      <element xid="REF02" name="Value" data_type="AN" usage="R" seq="2">
                        <regex>[0-9]{3}</regex>
                      </element>
                    </segment>
                  </loop>
                  <loop xid="SECOND" usage="S" repeat="1">
                    <segment xid="AAA" name="Second qualifier" usage="R" max_use="1">
                      <element xid="AAA01" name="Qualifier" data_type="ID" usage="R" seq="1">
                        <valid_codes><code>B</code></valid_codes>
                      </element>
                    </segment>
                    <segment xid="REF" name="Second reference" usage="R" max_use="1">
                      <element xid="REF01" name="Code" data_type="ID" usage="R" seq="1">
                        <valid_codes><code>Y</code></valid_codes>
                      </element>
                      <element xid="REF02" name="Value" data_type="AN" usage="R" seq="2">
                        <regex>[0-9]{3}</regex>
                      </element>
                      <element xid="REF03" name="Unused" data_type="AN" usage="N" seq="3" />
                    </segment>
                    <segment xid="CMP" name="Composite" usage="R" max_use="1">
                      <composite xid="CMP01" name="Pair" usage="R" seq="1">
                        <syntax>P0102</syntax>
                        <element xid="CMP01-01" name="First" data_type="AN" usage="S" seq="1" />
                        <element xid="CMP01-02" name="Second" data_type="AN" usage="S" seq="2" />
                      </composite>
                    </segment>
                  </loop>
                </loop>
              </loop>
            </transaction>
            """;
        await using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(map));
        var schema = await X12LegacyMapLoader.LoadAsync(stream, "005010");
        var document = await ParseAsync(input);

        var diagnostics = await new X12Validator().ValidateAsync(
            document,
            new InMemorySchemaProvider([schema]));

        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == "NX3208");
        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == "NX3207");
        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == "NX3218");
        Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Code == "NX3202");
        var transaction = Assert.Single(Assert.Single(Assert.Single(document.Interchanges).Groups).Transactions);
        var walk = new X12MapWalker().Walk(transaction, schema);
        var detail = Assert.Single(walk.Root.Select("DETAIL"));
        Assert.Single(detail.Select("FIRST"));
        Assert.Single(detail.Select("SECOND"));
    }

    [Fact]
    public async Task LoadsCallerOwnedLegacyMapDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"netx12-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(directory, "maps.xml"),
                """
                <maps>
                  <version icvn="00501">
                    <map vriic="005010" fic="PO">tst.xml</map>
                  </version>
                </maps>
                """);
            await File.WriteAllTextAsync(
                Path.Combine(directory, "tst.xml"),
                """
                <transaction xid="TST">
                  <segment xid="ST">
                    <name>Header</name>
                    <usage>R</usage>
                    <max_use>1</max_use>
                  </segment>
                </transaction>
                """);

            var provider = await X12LegacyMapDirectoryProvider.LoadAsync(directory);
            var schema = await provider.GetSchemaAsync("TST", "005010");

            Assert.NotNull(schema);
            Assert.Equal("ST", Assert.Single(schema.Segments).Tag);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static Task<NetX12.Model.X12Document> ParseAsync(string value) =>
        new X12Parser().ParseAsync(new StringReader(value), TestData.Delimiters);
}
