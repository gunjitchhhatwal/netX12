namespace NetX12.Syntax;

/// <summary>Separators that define an X12 interchange's lexical syntax.</summary>
public readonly record struct X12Delimiters(
    char ElementSeparator,
    char ComponentSeparator,
    char SegmentTerminator,
    char? RepetitionSeparator = null)
{
    public static X12Delimiters Default { get; } = new('*', ':', '~', '^');

    public static bool TryDetect(ReadOnlySpan<char> isa, out X12Delimiters delimiters)
    {
        delimiters = default;
        if (isa.Length < 106 || !isa.StartsWith("ISA", StringComparison.Ordinal))
        {
            return false;
        }

        var element = isa[3];
        var repetitionCandidate = isa[82];
        var component = isa[104];
        var segment = isa[105];
        if (element == component || element == segment || component == segment)
        {
            return false;
        }

        var version = isa.Slice(84, 5);
        var repetition =
            version.IndexOfAnyExceptInRange('0', '9') < 0 &&
            version.SequenceCompareTo("00402") >= 0 &&
            repetitionCandidate is >= '!' and <= '~' &&
            !char.IsLetterOrDigit(repetitionCandidate) &&
            repetitionCandidate != element &&
            repetitionCandidate != component &&
            repetitionCandidate != segment
                ? repetitionCandidate
                : default(char?);
        delimiters = new(element, component, segment, repetition);
        return true;
    }
}
