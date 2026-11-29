using System.Text.Json;
using System.Text.Json.Serialization;

namespace NetX12.Schemas;

public enum X12DataType
{
    String,
    Identifier,
    Numeric,
    Decimal,
    Date,
    Date6,
    Date8,
    DateRange8,
    Time,
    Binary,
}

public enum X12SyntaxRuleType
{
    Paired,
    Required,
    Exclusion,
    Conditional,
    ListConditional,
}

public enum X12LoopKind
{
    Standard,
    Wrapper,
    Explicit,
}

public sealed record X12SyntaxRule(
    X12SyntaxRuleType Type,
    IReadOnlyList<int> Positions);

public sealed record X12ElementDefinition(
    int Position,
    string Name,
    bool Required = false,
    int MinLength = 0,
    int MaxLength = int.MaxValue,
    X12DataType DataType = X12DataType.String,
    IReadOnlyList<string>? AllowedValues = null,
    int MaxRepetitions = 1,
    IReadOnlyList<X12ElementDefinition>? Components = null,
    string? ExternalCodeList = null,
    string? Identifier = null,
    string? DataElementId = null,
    string? ReferenceDesignator = null,
    string? Pattern = null,
    IReadOnlyList<X12SyntaxRule>? SyntaxRules = null,
    bool Prohibited = false);

public sealed record X12SegmentDefinition(
    string Tag,
    string Name,
    int MinOccurs = 0,
    int MaxOccurs = 1,
    IReadOnlyList<X12ElementDefinition>? Elements = null,
    IReadOnlyList<X12SyntaxRule>? SyntaxRules = null,
    int? Position = null,
    string? EndTag = null);

public sealed record X12LoopDefinition(
    string Id,
    string StartTag,
    int MinOccurs = 0,
    int MaxOccurs = int.MaxValue,
    int? QualifierPosition = null,
    string? QualifierValue = null,
    IReadOnlyList<X12SegmentDefinition>? Segments = null,
    IReadOnlyList<X12LoopDefinition>? Loops = null,
    string? Name = null,
    int? Position = null,
    X12LoopKind Kind = X12LoopKind.Standard,
    int? QualifierComponentPosition = null,
    IReadOnlyList<string>? QualifierValues = null);

public sealed record X12TransactionSchema(
    string TransactionSetIdentifier,
    string Version,
    IReadOnlyList<X12SegmentDefinition> Segments,
    IReadOnlyList<X12LoopDefinition>? Loops = null,
    string? Name = null);

public sealed record X12SchemaSelection(
    string TransactionSetIdentifier,
    string? InterchangeVersion = null,
    string? GroupVersion = null,
    string? FunctionalIdentifier = null,
    string? TransactionPurpose = null);

public interface IX12SchemaProvider
{
    ValueTask<X12TransactionSchema?> GetSchemaAsync(
        string transactionSetIdentifier,
        string? version,
        CancellationToken cancellationToken = default);

    ValueTask<X12TransactionSchema?> GetSchemaAsync(
        X12SchemaSelection selection,
        CancellationToken cancellationToken = default) =>
        GetSchemaAsync(selection.TransactionSetIdentifier, selection.GroupVersion, cancellationToken);
}

public interface IX12CodeListProvider
{
    bool Contains(string codeList, string value);
}

public sealed class InMemoryCodeListProvider(
    IReadOnlyDictionary<string, IReadOnlySet<string>> codeLists) : IX12CodeListProvider
{
    public bool Contains(string codeList, string value) =>
        codeLists.TryGetValue(codeList, out var values) && values.Contains(value);
}

public sealed class InMemorySchemaProvider(IEnumerable<X12TransactionSchema> schemas) : IX12SchemaProvider
{
    private readonly IReadOnlyList<X12TransactionSchema> schemas = [.. schemas];

    public ValueTask<X12TransactionSchema?> GetSchemaAsync(
        string transactionSetIdentifier,
        string? version,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var schema = schemas.FirstOrDefault(candidate =>
            string.Equals(candidate.TransactionSetIdentifier, transactionSetIdentifier, StringComparison.Ordinal) &&
            (version is null || string.Equals(candidate.Version, version, StringComparison.Ordinal)));
        return ValueTask.FromResult(schema);
    }

    public ValueTask<X12TransactionSchema?> GetSchemaAsync(
        X12SchemaSelection selection,
        CancellationToken cancellationToken = default) =>
        GetSchemaAsync(selection.TransactionSetIdentifier, selection.GroupVersion, cancellationToken);
}

public static class X12SchemaJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        Converters = { new JsonStringEnumConverter() },
    };

    public static async Task<X12TransactionSchema> LoadAsync(
        Stream stream,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return await JsonSerializer.DeserializeAsync<X12TransactionSchema>(
            stream,
            Options,
            cancellationToken).ConfigureAwait(false)
            ?? throw new JsonException("Schema document was empty.");
    }
}
