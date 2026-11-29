using System.Runtime.CompilerServices;
using System.Text;
using NetX12.Diagnostics;
using NetX12.Model;
using NetX12.Syntax;

namespace NetX12.Parsing;

public sealed record X12TokenizerOptions(
    int BufferSize = 8192,
    int MaximumSegmentLength = 1024 * 1024,
    bool EmitUnterminatedFinalSegment = true);

public sealed class X12Tokenizer
{
    private readonly X12TokenizerOptions options;

    public X12Tokenizer(X12TokenizerOptions? options = null)
    {
        this.options = options ?? new X12TokenizerOptions();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(this.options.BufferSize);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(this.options.MaximumSegmentLength);
    }

    public async IAsyncEnumerable<X12Segment> TokenizeAsync(
        TextReader reader,
        X12Delimiters delimiters,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reader);

        var segment = new StringBuilder();
        var offset = 0L;
        var segmentStart = 0L;
        var segmentIndex = 0;
        var buffer = new char[options.BufferSize];
        int read;

        while ((read = await reader.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) > 0)
        {
            for (var i = 0; i < read; i++, offset++)
            {
                var current = buffer[i];
                if (current == delimiters.SegmentTerminator)
                {
                    var raw = segment.ToString().TrimStart('\uFEFF', '\r', '\n', ' ', '\t');
                    segment.Clear();
                    if (raw.Length == 0)
                    {
                        segmentStart = offset + 1;
                        continue;
                    }

                    segmentIndex++;
                    yield return ParseSegment(raw, delimiters, segmentStart, segmentIndex);
                    segmentStart = offset + 1;
                }
                else
                {
                    segment.Append(current);
                    if (segment.Length > options.MaximumSegmentLength)
                    {
                        throw new FormatException(
                            $"No segment terminator was found within {options.MaximumSegmentLength} characters.");
                    }
                }
            }
        }

        var remainder = segment.ToString().Trim().TrimStart('\uFEFF');
        if (remainder.Length > 0 && options.EmitUnterminatedFinalSegment)
        {
            segmentIndex++;
            yield return ParseSegment(remainder, delimiters, segmentStart, segmentIndex);
        }
    }

    private static X12Segment ParseSegment(
        string raw,
        X12Delimiters delimiters,
        long offset,
        int segmentIndex)
    {
        var values = raw.Split(delimiters.ElementSeparator, StringSplitOptions.None);
        var tag = values[0].Trim();
        var elements = values.Skip(1).Select(static value => new X12Element(value));
        return new X12Segment(tag, elements, new X12SourceLocation(offset, segmentIndex));
    }
}
