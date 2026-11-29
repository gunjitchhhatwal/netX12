namespace NetX12.Schemas;

/// <summary>
/// Provides the schemas and code lists distributed with NetX12.
/// </summary>
public sealed record X12BuiltInValidationContent(
    X12LegacyMapDirectoryProvider Schemas,
    X12LegacyCodeListProvider CodeLists);

/// <summary>
/// Loads the transaction catalog distributed with the NetX12 package.
/// </summary>
public static class X12BuiltInCatalog
{
    public static string DirectoryPath
    {
        get
        {
            var assemblyDirectory = Path.GetDirectoryName(
                typeof(X12BuiltInCatalog).Assembly.Location);
            return Path.Combine(
                assemblyDirectory ?? AppContext.BaseDirectory,
                "NetX12",
                "Maps");
        }
    }

    public static async Task<X12BuiltInValidationContent> LoadAsync(
        IEnumerable<string>? excludedCodeLists = null,
        CancellationToken cancellationToken = default)
    {
        var directory = DirectoryPath;
        if (!Directory.Exists(directory))
        {
            throw new DirectoryNotFoundException(
                $"The bundled NetX12 map catalog was not found at '{directory}'.");
        }

        var schemas = await X12LegacyMapDirectoryProvider.LoadAsync(
                directory,
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        await using var codeListStream = File.OpenRead(Path.Combine(directory, "codes.xml"));
        var codeLists = await X12LegacyCodeListProvider.LoadAsync(
                codeListStream,
                excludedCodeLists,
                cancellationToken)
            .ConfigureAwait(false);
        return new X12BuiltInValidationContent(schemas, codeLists);
    }
}
