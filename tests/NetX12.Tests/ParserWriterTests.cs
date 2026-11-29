using System.Text;
using NetX12.Parsing;
using NetX12.Writing;

namespace NetX12.Tests;

public sealed class ParserWriterTests
{
    public static IEnumerable<object[]> IsaShortReadSizes =>
        Enumerable.Range(1, 106).Select(static size => new object[] { size });

    [Fact]
    public async Task ParsesHierarchyAndPreservesSourceLocations()
    {
        var parser = new X12Parser();

        var document = await parser.ParseAsync(
            new StringReader(TestData.ValidInterchange),
            TestData.Delimiters);

        var interchange = Assert.Single(document.Interchanges);
        var group = Assert.Single(interchange.Groups);
        var transaction = Assert.Single(group.Transactions);
        Assert.Equal("999", transaction.Identifier);
        Assert.Equal(7, document.Segments().Count());
        Assert.Equal(4, transaction.Segments[1].Location.SegmentIndex);
        Assert.Empty(document.Diagnostics);
    }

    [Fact]
    public async Task AutomaticallyDetectsIsaDelimitersFromSeekableStream()
    {
        await using var stream = new MemoryStream(Encoding.ASCII.GetBytes(TestData.ValidInterchange));
        using var reader = new StreamReader(stream, Encoding.ASCII, detectEncodingFromByteOrderMarks: false);

        var document = await new X12Parser().ParseAsync(reader);

        Assert.Equal(TestData.Delimiters, document.Delimiters);
    }

    [Fact]
    public async Task TreatsIsa11AsAStandardsIdentifierBeforeVersion00402()
    {
        var source = TestData.ValidInterchange
            .Replace("*^*00501*", "*U*00401*", StringComparison.Ordinal)
            .Replace("*005010~", "*004010~", StringComparison.Ordinal)
            .Replace("ACME", "BLUE SHIELD", StringComparison.Ordinal);
        await using var stream = new MemoryStream(Encoding.ASCII.GetBytes(source));

        var document = await new X12Parser().ParseAsync(stream);

        Assert.Null(document.Delimiters.RepetitionSeparator);
        var name = document.Interchanges[0].Groups[0].Transactions[0].Segments[1].Elements[1];
        Assert.Equal(["BLUE SHIELD"], name.Repetitions(document.Delimiters));
    }

    [Fact]
    public async Task ParsesUtf8BomPrefixedInput()
    {
        var bytes = Encoding.UTF8.GetPreamble()
            .Concat(Encoding.UTF8.GetBytes(TestData.ValidInterchange))
            .ToArray();
        await using var stream = new MemoryStream(bytes);

        var document = await new X12Parser().ParseAsync(stream);

        Assert.Empty(document.Diagnostics);
        Assert.Equal("ISA", document.Interchanges[0].Header!.Tag);
    }

    [Theory]
    [MemberData(nameof(IsaShortReadSizes))]
    public async Task AutomaticallyDetectsIsaDelimitersAcrossEveryShortReadSize(int readSize)
    {
        await using var stream = new CappedReadStream(
            Encoding.ASCII.GetBytes(TestData.ValidInterchange),
            readSize);

        var document = await new X12Parser().ParseAsync(stream);

        Assert.Equal(TestData.Delimiters, document.Delimiters);
        Assert.Equal("N1", document.Interchanges[0].Groups[0].Transactions[0].Segments[1].Tag);
    }

    [Theory]
    [InlineData("")]
    [InlineData("ISA*00*")]
    [InlineData("ISX*00*          *00*          *ZZ*SENDER")]
    public async Task RejectsInputWithoutACompleteFixedWidthIsa(string value)
    {
        await using var stream = new MemoryStream(Encoding.ASCII.GetBytes(value));

        await Assert.ThrowsAsync<FormatException>(() => new X12Parser().ParseAsync(stream));
    }

    [Fact]
    public async Task RoundTripsOriginalSyntax()
    {
        var document = await new X12Parser().ParseAsync(
            new StringReader(TestData.ValidInterchange),
            TestData.Delimiters);
        var output = new StringWriter();

        await new X12Writer().WriteAsync(document, output);

        Assert.Equal(TestData.ValidInterchange, output.ToString());
    }

    [Fact]
    public async Task ReportsSegmentsOutsideTransactions()
    {
        const string malformed = "ISA*00~N1*ST*ACME~IEA*0*00~";

        var document = await new X12Parser().ParseAsync(
            new StringReader(malformed),
            TestData.Delimiters);

        Assert.Contains(document.Diagnostics, diagnostic => diagnostic.Code == "NX1003");
    }

    private sealed class CappedReadStream(byte[] content, int maximumReadSize) : MemoryStream(content)
    {
        public override int Read(byte[] buffer, int offset, int count) =>
            base.Read(buffer, offset, Math.Min(count, maximumReadSize));

        public override int Read(Span<byte> buffer) =>
            base.Read(buffer[..Math.Min(buffer.Length, maximumReadSize)]);

        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default) =>
            base.ReadAsync(
                buffer[..Math.Min(buffer.Length, maximumReadSize)],
                cancellationToken);
    }
}
