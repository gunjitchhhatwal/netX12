using System.Text;
using NetX12.Schemas;

namespace NetX12.Tests;

public sealed class SchemaJsonTests
{
    [Fact]
    public async Task LoadsGenericJsonSchema()
    {
        const string json = """
            {
              "transactionSetIdentifier": "TST",
              "version": "1",
              "segments": [
                {
                  "tag": "AAA",
                  "name": "Synthetic",
                  "minOccurs": 1,
                  "maxOccurs": 2,
                  "elements": [
                    {
                      "position": 1,
                      "name": "Code",
                      "required": true,
                      "dataType": "Identifier",
                      "allowedValues": [ "A", "B" ]
                    }
                  ]
                }
              ]
            }
            """;
        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));

        var schema = await X12SchemaJson.LoadAsync(stream);

        Assert.Equal("TST", schema.TransactionSetIdentifier);
        var segment = Assert.Single(schema.Segments);
        Assert.Equal("AAA", segment.Tag);
        Assert.Equal(["A", "B"], Assert.Single(segment.Elements!).AllowedValues);
    }

    [Fact]
    public async Task AdaptsCustomSchemaReadersToValidationProviders()
    {
        var genericSchema = new X12TransactionSchema(
            "TST",
            "005010X999",
            [new X12SegmentDefinition("GEN", "Generic")]);
        var purposeSchema = new X12TransactionSchema(
            "TST",
            "005010X999",
            [new X12SegmentDefinition("AAA", "Synthetic")]);
        IX12SchemaReader reader = new StubSchemaReader(
            new X12SchemaRegistration(
                genericSchema,
                InterchangeVersion: "00501",
                GroupVersion: "005010X999",
                FunctionalIdentifier: "ZZ"),
            new X12SchemaRegistration(
                purposeSchema,
                InterchangeVersion: "00501",
                GroupVersion: "005010X999",
                FunctionalIdentifier: "ZZ",
                TransactionPurpose: "00"));

        var provider = await X12SchemaReaderProvider.LoadAsync(reader);
        var selected = await provider.GetSchemaAsync(new X12SchemaSelection(
            "TST",
            "00501",
            "005010X999",
            "ZZ",
            "00"));
        var rejected = await provider.GetSchemaAsync(new X12SchemaSelection(
            "TST",
            "00501",
            "005010X999",
            "XX",
            "00"));
        var generic = await provider.GetSchemaAsync(new X12SchemaSelection(
            "TST",
            "00501",
            "005010X999",
            "ZZ"));

        Assert.Same(purposeSchema, selected);
        Assert.Null(rejected);
        Assert.Same(genericSchema, generic);
    }

    [Fact]
    public async Task LoadsBundledTransactionCatalogAndCodeLists()
    {
        var content = await X12BuiltInCatalog.LoadAsync();

        var schema = await content.Schemas.GetSchemaAsync(new X12SchemaSelection(
            "999",
            "00501",
            "005010X231",
            "FA"));

        Assert.NotNull(schema);
        Assert.Equal("999", schema.TransactionSetIdentifier);
        Assert.True(content.CodeLists.Contains("states", "MI"));
    }

    [Fact]
    public async Task RejectsMapIndexPathsOutsideTheConfiguredDirectory()
    {
        var parent = Path.Combine(Path.GetTempPath(), $"netx12-path-{Guid.NewGuid():N}");
        var root = Path.Combine(parent, "maps");
        Directory.CreateDirectory(root);
        try
        {
            var outside = Path.Combine(parent, "outside.xml");
            await File.WriteAllTextAsync(outside, "<maps />");
            var reader = new X12LegacyMapDirectoryReader(
                root,
                Path.Combine("..", "outside.xml"));

            await Assert.ThrowsAsync<FormatException>(() => reader.ReadAsync().AsTask());
        }
        finally
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    [Fact]
    public async Task RejectsMapFilesReachedThroughFileSystemLinks()
    {
        var parent = Path.Combine(Path.GetTempPath(), $"netx12-link-{Guid.NewGuid():N}");
        var root = Path.Combine(parent, "maps");
        Directory.CreateDirectory(root);
        try
        {
            var outside = Path.Combine(parent, "outside.xml");
            await File.WriteAllTextAsync(outside, "<transaction xid=\"TST\" />");
            var link = Path.Combine(root, "linked.xml");
            try
            {
                File.CreateSymbolicLink(link, outside);
            }
            catch (Exception exception) when (
                exception is UnauthorizedAccessException or
                PlatformNotSupportedException or
                IOException)
            {
                return;
            }

            await File.WriteAllTextAsync(
                Path.Combine(root, "maps.xml"),
                "<maps><version icvn=\"00501\"><map vriic=\"005010\" fic=\"ZZ\">linked.xml</map></version></maps>");
            var reader = new X12LegacyMapDirectoryReader(root);

            await Assert.ThrowsAsync<FormatException>(() => reader.ReadAsync().AsTask());
        }
        finally
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    private sealed class StubSchemaReader(params X12SchemaRegistration[] registrations)
        : IX12SchemaReader
    {
        public ValueTask<IReadOnlyList<X12SchemaRegistration>> ReadAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult<IReadOnlyList<X12SchemaRegistration>>(registrations);
        }
    }
}
