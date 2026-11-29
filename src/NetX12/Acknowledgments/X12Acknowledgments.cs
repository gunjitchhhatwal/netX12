using NetX12.Diagnostics;
using NetX12.Model;
using NetX12.Syntax;

namespace NetX12.Acknowledgments;

public enum X12AcknowledgmentStandard
{
    Functional997,
    Implementation999,
}

public enum X12Ta1GenerationMode
{
    None,
    RequestedOnly,
    Always,
}

public sealed record X12AcknowledgmentContext(
    X12FunctionalGroup SourceGroup,
    IReadOnlyList<X12Diagnostic> Diagnostics,
    string ControlNumber,
    X12Delimiters? Delimiters = null);

public sealed record X12InterchangeAcknowledgmentContext(
    X12Interchange SourceInterchange,
    IReadOnlyList<X12Diagnostic> Diagnostics);

public interface IX12AcknowledgmentGenerator
{
    X12AcknowledgmentStandard Standard { get; }

    X12TransactionSet Generate(X12AcknowledgmentContext context);
}

/// <summary>
/// Produces a compact functional acknowledgment transaction. Licensed implementation-guide
/// packs can replace this generator for partner-specific 997/999 detail requirements.
/// </summary>
public sealed class BasicFunctionalAcknowledgmentGenerator(
    X12AcknowledgmentStandard standard) : IX12AcknowledgmentGenerator
{
    public X12AcknowledgmentStandard Standard { get; } = standard;

    public X12TransactionSet Generate(X12AcknowledgmentContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var identifier = Standard == X12AcknowledgmentStandard.Functional997 ? "997" : "999";
        var transaction = new X12TransactionSet();
        transaction.Segments.Add(Segment("ST", identifier, context.ControlNumber));
        transaction.Segments.Add(Segment(
            "AK1",
            context.SourceGroup.FunctionalIdentifier ?? string.Empty,
            context.SourceGroup.ControlNumber ?? string.Empty));

        var transactionIndexes = context.SourceGroup.Transactions
            .SelectMany(static source => source.Segments)
            .Select(static segment => segment.Location.SegmentIndex)
            .Where(static index => index > 0)
            .ToHashSet();
        var groupErrors = ScopeToGroup(context)
            .Where(error => !transactionIndexes.Contains(error.Location.SegmentIndex))
            .ToArray();
        foreach (var source in context.SourceGroup.Transactions)
        {
            var sourceIndexes = source.Segments.Select(static segment => segment.Location.SegmentIndex).ToHashSet();
            var errors = ScopeToGroup(context)
                .Where(diagnostic => sourceIndexes.Contains(diagnostic.Location.SegmentIndex))
                .ToArray();
            var accepted = errors.Length == 0;
            transaction.Segments.Add(Segment(
                "AK2",
                source.Identifier ?? string.Empty,
                source.ControlNumber ?? string.Empty));
            foreach (var error in errors)
            {
                transaction.Segments.Add(Segment(
                    Standard == X12AcknowledgmentStandard.Functional997 ? "AK3" : "IK3",
                    source.Segments.FirstOrDefault(segment =>
                        segment.Location.SegmentIndex == error.Location.SegmentIndex)?.Tag ?? string.Empty,
                    error.Location.SegmentIndex.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    string.Empty,
                    MapErrorCode(error)));
                if (error.Location.ElementIndex > 0)
                {
                    transaction.Segments.Add(Segment(
                        Standard == X12AcknowledgmentStandard.Functional997 ? "AK4" : "IK4",
                        error.Location.ElementIndex.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        string.Empty,
                        MapErrorCode(error)));
                }
            }

            transaction.Segments.Add(Segment(
                Standard == X12AcknowledgmentStandard.Functional997 ? "AK5" : "IK5",
                accepted ? "A" : "R"));
        }

        var acceptedCount = context.SourceGroup.Transactions.Count(source =>
        {
            var indexes = source.Segments.Select(static segment => segment.Location.SegmentIndex).ToHashSet();
            return !ScopeToGroup(context).Any(diagnostic =>
                indexes.Contains(diagnostic.Location.SegmentIndex));
        });
        var groupAccepted =
            acceptedCount == context.SourceGroup.Transactions.Count &&
            groupErrors.Length == 0;
        transaction.Segments.Add(Segment(
            "AK9",
            groupAccepted ? "A" : "R",
            context.SourceGroup.Transactions.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
            context.SourceGroup.Transactions.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
            acceptedCount.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        transaction.Segments.Add(Segment(
            "SE",
            (transaction.Segments.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture),
            context.ControlNumber));
        foreach (var segment in transaction.Segments)
        {
            X12AcknowledgmentSanitizer.Sanitize(segment, context.Delimiters ?? X12Delimiters.Default);
        }

        return transaction;
    }

    private static X12Segment Segment(string tag, params string[] elements) =>
        new(tag, elements.Select(static value => new X12Element(value)), default);

    private static IEnumerable<X12Diagnostic> ScopeToGroup(X12AcknowledgmentContext context)
    {
        var positiveIndexes = context.SourceGroup.Transactions
            .SelectMany(static transaction => transaction.Segments)
            .Select(static segment => segment.Location.SegmentIndex)
            .Where(static index => index > 0)
            .ToArray();
        var first = context.SourceGroup.Header?.Location.SegmentIndex is > 0 and var headerIndex
            ? headerIndex
            : positiveIndexes.DefaultIfEmpty(int.MaxValue).Min();
        var last = context.SourceGroup.Trailer?.Location.SegmentIndex is > 0 and var trailerIndex
            ? trailerIndex
            : positiveIndexes.DefaultIfEmpty(0).Max();
        return context.Diagnostics.Where(diagnostic =>
            diagnostic.Severity == X12DiagnosticSeverity.Error &&
            diagnostic.Location.SegmentIndex >= first &&
            diagnostic.Location.SegmentIndex <= last);
    }

    private static string MapErrorCode(X12Diagnostic diagnostic) => diagnostic.Code switch
    {
        "NX3200" => "1",
        "NX3201" => "5",
        "NX3202" => "7",
        "NX3203" => "6",
        "NX3220" => "8",
        _ => "8",
    };
}

public sealed class X12Ta1Generator
{
    public X12Segment Generate(X12InterchangeAcknowledgmentContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var source = context.SourceInterchange;
        var hasErrors = context.Diagnostics.Any(diagnostic =>
            diagnostic.Severity == X12DiagnosticSeverity.Error);
        var date = source.Header?.Element(9) ?? DateTime.UtcNow.ToString("yyMMdd", System.Globalization.CultureInfo.InvariantCulture);
        var time = source.Header?.Element(10) ?? DateTime.UtcNow.ToString("HHmm", System.Globalization.CultureInfo.InvariantCulture);
        return new X12Segment(
            "TA1",
            [
                new X12Element(source.ControlNumber ?? string.Empty),
                new X12Element(date),
                new X12Element(time),
                new X12Element(hasErrors ? "R" : "A"),
                new X12Element(hasErrors ? "024" : "000"),
            ],
            default);
    }
}

public sealed class X12AcknowledgmentService
{
    public IReadOnlyList<X12TransactionSet> GenerateFunctionalAcknowledgments(
        X12Document document,
        IReadOnlyList<X12Diagnostic> diagnostics,
        X12AcknowledgmentStandard standard)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(diagnostics);
        var generator = new BasicFunctionalAcknowledgmentGenerator(standard);
        var result = new List<X12TransactionSet>();
        var control = 1;
        foreach (var group in document.Interchanges.SelectMany(static interchange => interchange.Groups))
        {
            result.Add(generator.Generate(new X12AcknowledgmentContext(
                group,
                diagnostics,
                control.ToString("0000", System.Globalization.CultureInfo.InvariantCulture),
                document.Delimiters)));
            control++;
        }

        return result;
    }

    public IReadOnlyList<X12Segment> GenerateTa1Acknowledgments(
        X12Document document,
        IReadOnlyList<X12Diagnostic> diagnostics,
        bool requestedOnly = false)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(diagnostics);
        var generator = new X12Ta1Generator();
        return document.Interchanges
            .Where(interchange =>
                !requestedOnly ||
                string.Equals(interchange.Header?.Element(14), "1", StringComparison.Ordinal))
            .Select(interchange =>
        {
            var first = interchange.Header?.Location.SegmentIndex ?? 0;
            var last = interchange.Trailer?.Location.SegmentIndex ?? int.MaxValue;
            var relevant = diagnostics.Where(diagnostic =>
                diagnostic.Location.SegmentIndex > 0 &&
                diagnostic.Location.SegmentIndex >= first &&
                diagnostic.Location.SegmentIndex <= last).ToArray();
            return generator.Generate(new X12InterchangeAcknowledgmentContext(interchange, relevant));
        }).ToArray();
    }

    public X12Document GenerateDocument(
        X12Document source,
        IReadOnlyList<X12Diagnostic> diagnostics,
        X12AcknowledgmentStandard standard,
        bool includeTa1 = false)
        => GenerateDocument(
            source,
            diagnostics,
            standard,
            includeTa1 ? X12Ta1GenerationMode.Always : X12Ta1GenerationMode.None);

    public X12Document GenerateDocument(
        X12Document source,
        IReadOnlyList<X12Diagnostic> diagnostics,
        X12AcknowledgmentStandard standard,
        X12Ta1GenerationMode ta1Mode)
    {
        ArgumentNullException.ThrowIfNull(source);
        var result = new X12Document(source.Delimiters);
        var functional = GenerateFunctionalAcknowledgments(source, diagnostics, standard);
        var ta1Generator = new X12Ta1Generator();
        var transactionIndex = 0;
        for (var interchangeIndex = 0; interchangeIndex < source.Interchanges.Count; interchangeIndex++)
        {
            var sourceInterchange = source.Interchanges[interchangeIndex];
            var interchange = new X12Interchange
            {
                Header = CreateIsa(sourceInterchange, interchangeIndex + 1),
            };
            if (ShouldGenerateTa1(sourceInterchange, ta1Mode))
            {
                var first = sourceInterchange.Header?.Location.SegmentIndex ?? 0;
                var last = sourceInterchange.Trailer?.Location.SegmentIndex ?? int.MaxValue;
                var relevant = diagnostics.Where(diagnostic =>
                    diagnostic.Location.SegmentIndex > 0 &&
                    diagnostic.Location.SegmentIndex >= first &&
                    diagnostic.Location.SegmentIndex <= last).ToArray();
                var ta1 = ta1Generator.Generate(
                    new X12InterchangeAcknowledgmentContext(sourceInterchange, relevant));
                X12AcknowledgmentSanitizer.Sanitize(ta1, source.Delimiters);
                interchange.ControlSegments.Add(ta1);
            }

            var groupIndex = 1;
            foreach (var sourceGroup in sourceInterchange.Groups)
            {
                var acknowledgment = functional[transactionIndex++];
                var group = new X12FunctionalGroup
                {
                    Header = CreateGs(sourceGroup, standard, groupIndex),
                    Trailer = Segment("GE", "1", groupIndex.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                };
                group.Transactions.Add(acknowledgment);
                interchange.Groups.Add(group);
                groupIndex++;
            }

            interchange.Trailer = Segment(
                "IEA",
                interchange.Groups.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                interchange.Header.Element(13) ?? string.Empty);
            result.Interchanges.Add(interchange);
        }

        return result;
    }

    private static bool ShouldGenerateTa1(
        X12Interchange interchange,
        X12Ta1GenerationMode mode) =>
        mode == X12Ta1GenerationMode.Always ||
        (mode == X12Ta1GenerationMode.RequestedOnly &&
         string.Equals(interchange.Header?.Element(14), "1", StringComparison.Ordinal));

    private static X12Segment CreateIsa(X12Interchange source, int index)
    {
        var header = source.Header;
        var control = index.ToString("000000000", System.Globalization.CultureInfo.InvariantCulture);
        return Segment(
            "ISA",
            "00",
            string.Empty.PadRight(10),
            "00",
            string.Empty.PadRight(10),
            header?.Element(7) ?? "ZZ",
            (header?.Element(8) ?? string.Empty).PadRight(15),
            header?.Element(5) ?? "ZZ",
            (header?.Element(6) ?? string.Empty).PadRight(15),
            DateTime.UtcNow.ToString("yyMMdd", System.Globalization.CultureInfo.InvariantCulture),
            DateTime.UtcNow.ToString("HHmm", System.Globalization.CultureInfo.InvariantCulture),
            header?.Element(11) ?? "^",
            header?.Element(12) ?? "00501",
            control,
            "0",
            header?.Element(15) ?? "P",
            header?.Element(16) ?? ":");
    }

    private static X12Segment CreateGs(
        X12FunctionalGroup source,
        X12AcknowledgmentStandard standard,
        int index) =>
        Segment(
            "GS",
            "FA",
            source.Header?.Element(3) ?? string.Empty,
            source.Header?.Element(2) ?? string.Empty,
            DateTime.UtcNow.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture),
            DateTime.UtcNow.ToString("HHmm", System.Globalization.CultureInfo.InvariantCulture),
            index.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "X",
            standard == X12AcknowledgmentStandard.Functional997 ? "004010" : "005010");

    private static X12Segment Segment(string tag, params string[] elements) =>
        new(tag, elements.Select(static value => new X12Element(value)), default);
}

public static class X12AcknowledgmentSanitizer
{
    public static string MakeSafe(string value, X12Delimiters delimiters)
    {
        ArgumentNullException.ThrowIfNull(value);
        return string.Create(value.Length, (value, delimiters), static (destination, state) =>
        {
            for (var index = 0; index < state.value.Length; index++)
            {
                var character = state.value[index];
                destination[index] =
                    character is >= ' ' and <= '~' &&
                    character != state.delimiters.ElementSeparator &&
                    character != state.delimiters.ComponentSeparator &&
                    character != state.delimiters.SegmentTerminator &&
                    character != state.delimiters.RepetitionSeparator
                        ? character
                        : '?';
            }
        });
    }

    public static void Sanitize(X12Segment segment, X12Delimiters delimiters)
    {
        ArgumentNullException.ThrowIfNull(segment);
        for (var index = 0; index < segment.Elements.Count; index++)
        {
            segment.Elements[index].Value = MakeSafe(segment.Elements[index].Value, delimiters);
        }
    }
}
