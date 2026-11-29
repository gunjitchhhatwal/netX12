using NetX12.Diagnostics;
using NetX12.Model;

namespace NetX12.Reporting;

public sealed record X12DiagnosticHierarchy(
    IReadOnlyList<X12Diagnostic> DocumentDiagnostics,
    IReadOnlyList<X12InterchangeDiagnostics> Interchanges);

public sealed record X12InterchangeDiagnostics(
    string? ControlNumber,
    IReadOnlyList<X12Diagnostic> Diagnostics,
    IReadOnlyList<X12GroupDiagnostics> Groups);

public sealed record X12GroupDiagnostics(
    string? ControlNumber,
    IReadOnlyList<X12Diagnostic> Diagnostics,
    IReadOnlyList<X12TransactionDiagnostics> Transactions);

public sealed record X12TransactionDiagnostics(
    string? Identifier,
    string? ControlNumber,
    IReadOnlyList<X12Diagnostic> Diagnostics,
    IReadOnlyDictionary<int, IReadOnlyList<X12Diagnostic>> Segments);

public static class X12DiagnosticHierarchyBuilder
{
    public static X12DiagnosticHierarchy Build(
        X12Document document,
        IReadOnlyList<X12Diagnostic> diagnostics)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(diagnostics);
        var claimed = new HashSet<X12Diagnostic>();
        var interchanges = document.Interchanges.Select(interchange =>
        {
            var groups = interchange.Groups.Select(group =>
            {
                var transactions = group.Transactions.Select(transaction =>
                {
                    var segmentIndexes = transaction.Segments
                        .Select(static segment => segment.Location.SegmentIndex)
                        .ToHashSet();
                    var transactionDiagnostics = diagnostics
                        .Where(diagnostic =>
                            diagnostic.Location.SegmentIndex > 0 &&
                            segmentIndexes.Contains(diagnostic.Location.SegmentIndex))
                        .ToArray();
                    claimed.UnionWith(transactionDiagnostics);
                    return new X12TransactionDiagnostics(
                        transaction.Identifier,
                        transaction.ControlNumber,
                        transactionDiagnostics,
                        transactionDiagnostics
                            .GroupBy(static diagnostic => diagnostic.Location.SegmentIndex)
                            .ToDictionary(
                                static group => group.Key,
                                static group => (IReadOnlyList<X12Diagnostic>)group.ToArray()));
                }).ToArray();
                var groupIndexes = EnvelopeIndexes(group.Header, group.Trailer);
                var groupDiagnostics = UnclaimedInRange(diagnostics, claimed, groupIndexes).ToArray();
                claimed.UnionWith(groupDiagnostics);
                return new X12GroupDiagnostics(
                    group.ControlNumber,
                    groupDiagnostics,
                    transactions);
            }).ToArray();
            var interchangeIndexes = EnvelopeIndexes(interchange.Header, interchange.Trailer);
            var interchangeDiagnostics = UnclaimedInRange(diagnostics, claimed, interchangeIndexes).ToArray();
            claimed.UnionWith(interchangeDiagnostics);
            return new X12InterchangeDiagnostics(
                interchange.ControlNumber,
                interchangeDiagnostics,
                groups);
        }).ToArray();
        return new X12DiagnosticHierarchy(
            diagnostics.Where(diagnostic =>
                diagnostic.Location.SegmentIndex == 0 || !claimed.Contains(diagnostic)).ToArray(),
            interchanges);
    }

    private static (int First, int Last) EnvelopeIndexes(X12Segment? header, X12Segment? trailer) =>
        (
            header?.Location.SegmentIndex ?? 0,
            trailer?.Location.SegmentIndex ?? int.MaxValue
        );

    private static IEnumerable<X12Diagnostic> UnclaimedInRange(
        IReadOnlyList<X12Diagnostic> diagnostics,
        HashSet<X12Diagnostic> claimed,
        (int First, int Last) range) =>
        diagnostics.Where(diagnostic =>
            !claimed.Contains(diagnostic) &&
            diagnostic.Location.SegmentIndex >= range.First &&
            diagnostic.Location.SegmentIndex <= range.Last);
}
