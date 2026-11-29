namespace NetX12.Schemas;

/// <summary>
/// Associates a parsed transaction schema with the envelope context used to select it.
/// Null context values act as wildcards.
/// </summary>
public sealed record X12SchemaRegistration(
    X12TransactionSchema Schema,
    string? InterchangeVersion = null,
    string? GroupVersion = null,
    string? FunctionalIdentifier = null,
    string? TransactionPurpose = null);

/// <summary>
/// Converts an arbitrary external schema source into NetX12's neutral schema model.
/// Implementations own their source configuration and resource lifetime.
/// </summary>
public interface IX12SchemaReader
{
    ValueTask<IReadOnlyList<X12SchemaRegistration>> ReadAsync(
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Adapts any schema reader to the validation-time schema provider contract.
/// </summary>
public sealed class X12SchemaReaderProvider : IX12SchemaProvider
{
    private readonly IReadOnlyList<X12SchemaRegistration> registrations;

    public X12SchemaReaderProvider(IEnumerable<X12SchemaRegistration> registrations)
    {
        ArgumentNullException.ThrowIfNull(registrations);
        this.registrations = [.. registrations];
    }

    public static async Task<X12SchemaReaderProvider> LoadAsync(
        IX12SchemaReader reader,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var registrations = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        return new X12SchemaReaderProvider(registrations);
    }

    public ValueTask<X12TransactionSchema?> GetSchemaAsync(
        string transactionSetIdentifier,
        string? version,
        CancellationToken cancellationToken = default) =>
        GetSchemaAsync(
            new X12SchemaSelection(transactionSetIdentifier, GroupVersion: version),
            cancellationToken);

    public ValueTask<X12TransactionSchema?> GetSchemaAsync(
        X12SchemaSelection selection,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(selection);
        cancellationToken.ThrowIfCancellationRequested();
        var registration = registrations
            .Where(candidate =>
                candidate.Schema.TransactionSetIdentifier == selection.TransactionSetIdentifier &&
                Matches(candidate.InterchangeVersion, selection.InterchangeVersion) &&
                Matches(
                    candidate.GroupVersion ?? candidate.Schema.Version,
                    selection.GroupVersion) &&
                Matches(candidate.FunctionalIdentifier, selection.FunctionalIdentifier) &&
                (candidate.TransactionPurpose is null ||
                 candidate.TransactionPurpose == selection.TransactionPurpose))
            .OrderByDescending(candidate =>
                candidate.TransactionPurpose is not null &&
                candidate.TransactionPurpose == selection.TransactionPurpose)
            .FirstOrDefault();
        return ValueTask.FromResult(registration?.Schema);
    }

    private static bool Matches(string? registeredValue, string? actualValue) =>
        string.IsNullOrEmpty(registeredValue) ||
        string.IsNullOrEmpty(actualValue) ||
        string.Equals(registeredValue, actualValue, StringComparison.Ordinal);
}
