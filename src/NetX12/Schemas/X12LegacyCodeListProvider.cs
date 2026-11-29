using System.Xml.Linq;

namespace NetX12.Schemas;

public sealed class X12LegacyCodeListProvider : IX12CodeListProvider
{
    private readonly IReadOnlyDictionary<string, IReadOnlySet<string>> codeLists;
    private readonly IReadOnlySet<string> excludedCodeLists;

    private X12LegacyCodeListProvider(
        IReadOnlyDictionary<string, IReadOnlySet<string>> codeLists,
        IReadOnlySet<string> excludedCodeLists)
    {
        this.codeLists = codeLists;
        this.excludedCodeLists = excludedCodeLists;
    }

    public static async Task<X12LegacyCodeListProvider> LoadAsync(
        Stream stream,
        IEnumerable<string>? excludedCodeLists = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var xml = await XDocument.LoadAsync(stream, LoadOptions.None, cancellationToken).ConfigureAwait(false);
        var codeLists = xml.Descendants()
            .Where(static element => element.Name.LocalName == "codeset")
            .Select(element =>
            {
                var identifier = element.Elements()
                    .FirstOrDefault(static child => child.Name.LocalName == "id")?
                    .Value.Trim()
                    ?? throw new FormatException("A legacy code set requires an id.");
                IReadOnlySet<string> codes = element.Descendants()
                    .Where(static child => child.Name.LocalName == "code")
                    .Select(static child => child.Value.Trim())
                    .Where(static code => code.Length > 0)
                    .ToHashSet(StringComparer.Ordinal);
                return (identifier, codes);
            })
            .ToDictionary(static entry => entry.identifier, static entry => entry.codes, StringComparer.Ordinal);
        return new X12LegacyCodeListProvider(
            codeLists,
            (excludedCodeLists ?? []).ToHashSet(StringComparer.Ordinal));
    }

    public bool Contains(string codeList, string value) =>
        excludedCodeLists.Contains(codeList) ||
        codeLists.TryGetValue(codeList, out var codes) && codes.Contains(value);
}
