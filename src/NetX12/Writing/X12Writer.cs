using NetX12.Model;
using NetX12.Syntax;

namespace NetX12.Writing;

public sealed class X12Writer
{
    public async Task WriteAsync(
        X12Document document,
        TextWriter writer,
        X12Delimiters? delimiters = null,
        string segmentSuffix = "",
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(writer);
        var syntax = delimiters ?? document.Delimiters;

        foreach (var segment in document.Segments())
        {
            cancellationToken.ThrowIfCancellationRequested();
            await writer.WriteAsync(segment.Tag).ConfigureAwait(false);
            foreach (var element in segment.Elements)
            {
                await writer.WriteAsync(syntax.ElementSeparator).ConfigureAwait(false);
                await writer.WriteAsync(element.Value).ConfigureAwait(false);
            }

            await writer.WriteAsync(syntax.SegmentTerminator).ConfigureAwait(false);
            await writer.WriteAsync(segmentSuffix).ConfigureAwait(false);
        }
    }
}
