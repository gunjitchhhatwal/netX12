using NetX12.Diagnostics;
using NetX12.Model;
using NetX12.Syntax;

namespace NetX12.Parsing;

public sealed class X12Parser
{
    private readonly X12Tokenizer tokenizer;

    public X12Parser(X12TokenizerOptions? tokenizerOptions = null)
    {
        tokenizer = new X12Tokenizer(tokenizerOptions);
    }

    public async Task<X12Document> ParseAsync(
        Stream stream,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var reader = new StreamReader(
            stream,
            System.Text.Encoding.Latin1,
            detectEncodingFromByteOrderMarks: true,
            leaveOpen: true);
        return await ParseAsync(reader, delimiters: null, cancellationToken).ConfigureAwait(false);
    }

    public async Task<X12Document> ParseAsync(
        TextReader reader,
        X12Delimiters? delimiters = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reader);

        var syntax = delimiters ?? await DetectDelimitersAsync(reader, cancellationToken).ConfigureAwait(false);
        var document = new X12Document(syntax);
        X12Interchange? interchange = null;
        X12FunctionalGroup? group = null;
        X12TransactionSet? transaction = null;

        await foreach (var segment in tokenizer.TokenizeAsync(reader, syntax, cancellationToken))
        {
            switch (segment.Tag)
            {
                case "ISA":
                    ReportOpenEnvelopes(document, interchange, group, transaction, segment, "ISA");
                    interchange = new X12Interchange { Header = segment };
                    document.Interchanges.Add(interchange);
                    group = null;
                    transaction = null;
                    break;
                case "GS":
                    if (transaction is not null)
                    {
                        AddStructureError(
                            document,
                            segment,
                            "NX1007",
                            "GS encountered before the current transaction was closed with SE.");
                    }

                    if (group is not null)
                    {
                        AddStructureError(
                            document,
                            segment,
                            "NX1008",
                            "GS encountered before the current group was closed with GE.");
                    }

                    interchange ??= AddSyntheticInterchange(document, segment);
                    group = new X12FunctionalGroup { Header = segment };
                    interchange.Groups.Add(group);
                    transaction = null;
                    break;
                case "TA1":
                    if (interchange is null)
                    {
                        interchange = AddSyntheticInterchange(document, segment);
                    }

                    interchange.ControlSegments.Add(segment);
                    break;
                case "ST":
                    if (transaction is not null)
                    {
                        AddStructureError(
                            document,
                            segment,
                            "NX1007",
                            "ST encountered before the current transaction was closed with SE.");
                    }

                    interchange ??= AddSyntheticInterchange(document, segment);
                    group ??= AddSyntheticGroup(interchange);
                    transaction = new X12TransactionSet(syntax);
                    transaction.Segments.Add(segment);
                    group.Transactions.Add(transaction);
                    break;
                case "SE":
                    AddTransactionSegment(document, interchange, group, transaction, segment);
                    transaction = null;
                    break;
                case "GE":
                    if (transaction is not null)
                    {
                        AddStructureError(
                            document,
                            segment,
                            "NX1007",
                            "GE encountered before the current transaction was closed with SE.");
                    }

                    if (group is null)
                    {
                        AddStructureError(document, segment, "NX1004", "GE encountered without an open GS.");
                    }
                    else
                    {
                        group.Trailer = segment;
                    }

                    group = null;
                    transaction = null;
                    break;
                case "IEA":
                    if (transaction is not null)
                    {
                        AddStructureError(
                            document,
                            segment,
                            "NX1007",
                            "IEA encountered before the current transaction was closed with SE.");
                    }

                    if (group is not null)
                    {
                        AddStructureError(
                            document,
                            segment,
                            "NX1008",
                            "IEA encountered before the current group was closed with GE.");
                    }

                    if (interchange is null)
                    {
                        AddStructureError(document, segment, "NX1005", "IEA encountered without an open ISA.");
                    }
                    else
                    {
                        interchange.Trailer = segment;
                    }

                    interchange = null;
                    group = null;
                    transaction = null;
                    break;
                default:
                    AddTransactionSegment(document, interchange, group, transaction, segment);
                    break;
            }
        }

        if (document.Interchanges.Count == 0)
        {
            document.Diagnostics.Add(new X12Diagnostic(
                "NX1000",
                "No X12 segments were found.",
                X12DiagnosticSeverity.Error,
                default));
        }
        else
        {
            if (transaction is not null)
            {
                AddStructureError(
                    document,
                    transaction.Segments[^1],
                    "NX1007",
                    "End of input encountered before the current transaction was closed with SE.");
            }

            if (group is not null)
            {
                AddStructureError(
                    document,
                    group.Header ?? interchange!.Header!,
                    "NX1008",
                    "End of input encountered before the current group was closed with GE.");
            }

            if (interchange is not null)
            {
                AddStructureError(
                    document,
                    interchange.Header!,
                    "NX1009",
                    "End of input encountered before the current interchange was closed with IEA.");
            }
        }

        return document;
    }

    private static void ReportOpenEnvelopes(
        X12Document document,
        X12Interchange? interchange,
        X12FunctionalGroup? group,
        X12TransactionSet? transaction,
        X12Segment segment,
        string encounteredTag)
    {
        if (transaction is not null)
        {
            AddStructureError(
                document,
                segment,
                "NX1007",
                $"{encounteredTag} encountered before the current transaction was closed with SE.");
        }

        if (group is not null)
        {
            AddStructureError(
                document,
                segment,
                "NX1008",
                $"{encounteredTag} encountered before the current group was closed with GE.");
        }

        if (interchange is not null)
        {
            AddStructureError(
                document,
                segment,
                "NX1009",
                $"{encounteredTag} encountered before the current interchange was closed with IEA.");
        }
    }

    public static async Task<X12Delimiters> DetectDelimitersAsync(
        TextReader reader,
        CancellationToken cancellationToken = default)
    {
        if (reader is not StreamReader streamReader || !streamReader.BaseStream.CanSeek)
        {
            throw new InvalidOperationException(
                "Automatic delimiter detection requires a seekable StreamReader. Supply delimiters for other readers.");
        }

        var position = streamReader.BaseStream.Position;
        streamReader.DiscardBufferedData();
        var buffer = new char[106];
        var count = 0;
        while (count < buffer.Length)
        {
            var read = await streamReader.ReadAsync(
                buffer.AsMemory(count, buffer.Length - count),
                cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            count += read;
        }

        streamReader.BaseStream.Position = position;
        streamReader.DiscardBufferedData();
        if (!X12Delimiters.TryDetect(buffer.AsSpan(0, count), out var delimiters))
        {
            throw new FormatException("Unable to detect delimiters from a fixed-width ISA segment.");
        }

        return delimiters;
    }

    private static X12Interchange AddSyntheticInterchange(X12Document document, X12Segment segment)
    {
        var interchange = new X12Interchange();
        document.Interchanges.Add(interchange);
        AddStructureError(document, segment, "NX1001", $"{segment.Tag} encountered before ISA.");
        return interchange;
    }

    private static X12FunctionalGroup AddSyntheticGroup(X12Interchange interchange)
    {
        var group = new X12FunctionalGroup();
        interchange.Groups.Add(group);
        return group;
    }

    private static void AddTransactionSegment(
        X12Document document,
        X12Interchange? interchange,
        X12FunctionalGroup? group,
        X12TransactionSet? transaction,
        X12Segment segment)
    {
        if (transaction is not null)
        {
            transaction.Segments.Add(segment);
            return;
        }

        AddStructureError(document, segment, "NX1003", $"{segment.Tag} encountered outside an ST/SE transaction.");
        if (interchange is not null && group is not null)
        {
            var orphan = new X12TransactionSet(document.Delimiters);
            orphan.Segments.Add(segment);
            group.Transactions.Add(orphan);
        }
    }

    private static void AddStructureError(
        X12Document document,
        X12Segment segment,
        string code,
        string message) =>
        document.Diagnostics.Add(new X12Diagnostic(
            code,
            message,
            X12DiagnosticSeverity.Error,
            segment.Location));
}
