using NetX12.Model;

namespace NetX12.Metadata;

public sealed record X12DocumentMetadata(
    int InterchangeCount,
    int GroupCount,
    int TransactionCount,
    IReadOnlyList<X12InterchangeMetadata> Interchanges);

public sealed record X12InterchangeMetadata(
    string? ControlNumber,
    string? SenderQualifier,
    string? SenderIdentifier,
    string? ReceiverQualifier,
    string? ReceiverIdentifier,
    string? Date,
    string? Time,
    string? Version,
    string? AcknowledgmentRequested,
    string? UsageIndicator,
    int GroupCount,
    IReadOnlyList<X12GroupMetadata> Groups);

public sealed record X12GroupMetadata(
    string? FunctionalIdentifier,
    string? ApplicationSender,
    string? ApplicationReceiver,
    string? Date,
    string? Time,
    string? ControlNumber,
    string? ResponsibleAgency,
    string? Version,
    int TransactionCount,
    IReadOnlyList<X12TransactionMetadata> Transactions);

public sealed record X12TransactionMetadata(
    string? Identifier,
    string? ControlNumber,
    string? ImplementationReference,
    int SegmentCount,
    IReadOnlyDictionary<string, int> SegmentCounts);

public static class X12MetadataExtractor
{
    public static X12DocumentMetadata Extract(X12Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var interchanges = document.Interchanges.Select(interchange =>
        {
            var groups = interchange.Groups.Select(group =>
            {
                var transactions = group.Transactions.Select(transaction =>
                    new X12TransactionMetadata(
                        transaction.Identifier,
                        transaction.ControlNumber,
                        transaction.Segments.FirstOrDefault()?.Element(3),
                        transaction.Segments.Count,
                        transaction.Segments
                            .GroupBy(static segment => segment.Tag, StringComparer.Ordinal)
                            .ToDictionary(
                                static segments => segments.Key,
                                static segments => segments.Count(),
                                StringComparer.Ordinal))).ToArray();
                return new X12GroupMetadata(
                    group.Header?.Element(1),
                    group.Header?.Element(2),
                    group.Header?.Element(3),
                    group.Header?.Element(4),
                    group.Header?.Element(5),
                    group.ControlNumber,
                    group.Header?.Element(7),
                    group.Header?.Element(8),
                    transactions.Length,
                    transactions);
            }).ToArray();
            return new X12InterchangeMetadata(
                interchange.ControlNumber,
                interchange.Header?.Element(5),
                interchange.Header?.Element(6)?.Trim(),
                interchange.Header?.Element(7),
                interchange.Header?.Element(8)?.Trim(),
                interchange.Header?.Element(9),
                interchange.Header?.Element(10),
                interchange.Header?.Element(12),
                interchange.Header?.Element(14),
                interchange.Header?.Element(15),
                groups.Length,
                groups);
        }).ToArray();
        return new X12DocumentMetadata(
            interchanges.Length,
            interchanges.Sum(static interchange => interchange.GroupCount),
            interchanges.Sum(static interchange =>
                interchange.Groups.Sum(static group => group.TransactionCount)),
            interchanges);
    }
}
