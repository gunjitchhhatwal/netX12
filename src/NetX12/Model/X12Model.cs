using NetX12.Diagnostics;
using NetX12.Syntax;

namespace NetX12.Model;

public sealed class X12Element
{
    public X12Element(string value)
    {
        Value = value;
    }

    public string Value { get; set; }

    public IReadOnlyList<string> Components(X12Delimiters delimiters) =>
        Value.Split(delimiters.ComponentSeparator, StringSplitOptions.None);

    public IReadOnlyList<string> Repetitions(X12Delimiters delimiters) =>
        delimiters.RepetitionSeparator is { } separator
            ? Value.Split(separator, StringSplitOptions.None)
            : [Value];
}

public sealed class X12Segment
{
    public X12Segment(string tag, IEnumerable<X12Element> elements, X12SourceLocation location)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);
        Tag = tag;
        Elements = [.. elements];
        Location = location;
    }

    public string Tag { get; }

    public List<X12Element> Elements { get; }

    public X12SourceLocation Location { get; }

    public string? Element(int oneBasedIndex) =>
        oneBasedIndex > 0 && oneBasedIndex <= Elements.Count ? Elements[oneBasedIndex - 1].Value : null;

    public string? Component(
        int oneBasedElementIndex,
        int oneBasedComponentIndex,
        X12Delimiters delimiters)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(oneBasedElementIndex);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(oneBasedComponentIndex);
        var value = Element(oneBasedElementIndex);
        if (value is null)
        {
            return null;
        }

        var components = value.Split(delimiters.ComponentSeparator, StringSplitOptions.None);
        return oneBasedComponentIndex <= components.Length
            ? components[oneBasedComponentIndex - 1]
            : null;
    }

    public void SetElement(int oneBasedIndex, string? value)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(oneBasedIndex);
        while (Elements.Count < oneBasedIndex)
        {
            Elements.Add(new X12Element(string.Empty));
        }

        Elements[oneBasedIndex - 1].Value = value ?? string.Empty;
    }

    public void SetComponent(
        int oneBasedElementIndex,
        int oneBasedComponentIndex,
        string? value,
        X12Delimiters delimiters)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(oneBasedElementIndex);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(oneBasedComponentIndex);
        var components = (Element(oneBasedElementIndex) ?? string.Empty)
            .Split(delimiters.ComponentSeparator, StringSplitOptions.None)
            .ToList();
        while (components.Count < oneBasedComponentIndex)
        {
            components.Add(string.Empty);
        }

        components[oneBasedComponentIndex - 1] = value ?? string.Empty;
        SetElement(oneBasedElementIndex, string.Join(delimiters.ComponentSeparator, components));
    }
}

public sealed class X12TransactionSet
{
    public X12TransactionSet(X12Delimiters? delimiters = null)
    {
        Delimiters = delimiters ?? X12Delimiters.Default;
    }

    public X12Delimiters Delimiters { get; }

    public List<X12Segment> Segments { get; } = [];

    public string? Identifier => Segments.FirstOrDefault()?.Element(1);

    public string? ControlNumber => Segments.FirstOrDefault()?.Element(2);

    public IEnumerable<X12Segment> Select(string path) => X12Path.Select(this, path);

    public string? GetValue(string path) => X12Path.GetValue(this, path);

    public void SetValue(string path, string? value) => X12Path.SetValue(this, path, value);

    public int Delete(string path) => X12Path.Delete(this, path);
}

public sealed class X12FunctionalGroup
{
    public X12Segment? Header { get; internal set; }

    public List<X12TransactionSet> Transactions { get; } = [];

    public X12Segment? Trailer { get; internal set; }

    public string? FunctionalIdentifier => Header?.Element(1);

    public string? ControlNumber => Header?.Element(6);
}

public static class X12Path
{
    public static IEnumerable<X12Segment> Select(X12TransactionSet transaction, string path)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        var selector = Parse(path);
        return transaction.Segments.Where(segment =>
            string.Equals(segment.Tag, selector.Tag, StringComparison.Ordinal) &&
            (selector.QualifierPosition is null ||
             string.Equals(
                 segment.Element(selector.QualifierPosition.Value),
                 selector.QualifierValue,
                 StringComparison.Ordinal)));
    }

    public static string? GetValue(X12TransactionSet transaction, string path)
    {
        var selector = Parse(path);
        var segment = Select(transaction, path).FirstOrDefault();
        if (selector.ComponentPosition is { } componentPosition &&
            selector.ElementPosition is { } componentElementPosition)
        {
            return segment?.Component(componentElementPosition, componentPosition, transaction.Delimiters);
        }

        return selector.ElementPosition is { } position ? segment?.Element(position) : segment?.Tag;
    }

    public static void SetValue(X12TransactionSet transaction, string path, string? value)
    {
        var selector = Parse(path);
        if (selector.ElementPosition is null)
        {
            throw new FormatException("Setting a value requires an element selector such as N102.");
        }

        var segment = Select(transaction, path).FirstOrDefault()
            ?? throw new KeyNotFoundException($"No segment matched path '{path}'.");
        if (selector.ComponentPosition is { } componentPosition)
        {
            segment.SetComponent(
                selector.ElementPosition.Value,
                componentPosition,
                value,
                transaction.Delimiters);
        }
        else
        {
            segment.SetElement(selector.ElementPosition.Value, value);
        }
    }

    public static int Delete(X12TransactionSet transaction, string path)
    {
        var matches = Select(transaction, path).ToHashSet();
        return transaction.Segments.RemoveAll(matches.Contains);
    }

    private static Selector Parse(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var value = path.Trim().Trim('/');
        var slash = value.LastIndexOf('/');
        if (slash >= 0)
        {
            value = value[(slash + 1)..];
        }

        var qualifierPosition = default(int?);
        string? qualifierValue = null;
        var bracket = value.IndexOf('[', StringComparison.Ordinal);
        if (bracket >= 0)
        {
            var end = value.IndexOf(']', bracket);
            if (end < 0)
            {
                throw new FormatException("Path qualifier is missing a closing bracket.");
            }

            var qualifier = value[(bracket + 1)..end];
            var equals = qualifier.IndexOf('=', StringComparison.Ordinal);
            if (equals < 0)
            {
                qualifierPosition = 1;
                qualifierValue = qualifier.Trim('\'', '"');
            }
            else if (equals == 0 || !int.TryParse(qualifier[..equals], out var parsedPosition))
            {
                throw new FormatException("Path qualifier must use [position=value].");
            }
            else
            {
                qualifierPosition = parsedPosition;
                qualifierValue = qualifier[(equals + 1)..].Trim('\'', '"');
            }

            value = value[..bracket] + value[(end + 1)..];
        }

        int? componentPosition = null;
        var componentSeparator = value.LastIndexOf('-');
        if (componentSeparator >= 0 &&
            int.TryParse(value[(componentSeparator + 1)..], out var parsedComponentPosition))
        {
            componentPosition = parsedComponentPosition;
            value = value[..componentSeparator];
        }

        int? elementPosition = null;
        string tag;
        if (value.Length >= 4 && int.TryParse(value[^2..], out var position))
        {
            tag = value[..^2];
            elementPosition = position;
        }
        else
        {
            tag = value;
        }

        if (tag.Length is < 2 or > 3)
        {
            throw new FormatException($"Invalid segment path '{path}'.");
        }

        if (componentPosition is not null && elementPosition is null)
        {
            throw new FormatException("A component selector requires an element selector such as SVC01-2.");
        }

        return new Selector(tag, elementPosition, componentPosition, qualifierPosition, qualifierValue);
    }

    private sealed record Selector(
        string Tag,
        int? ElementPosition,
        int? ComponentPosition,
        int? QualifierPosition,
        string? QualifierValue);
}

public sealed class X12Interchange
{
    public X12Segment? Header { get; internal set; }

    public List<X12FunctionalGroup> Groups { get; } = [];

    public List<X12Segment> ControlSegments { get; } = [];

    public X12Segment? Trailer { get; internal set; }

    public string? ControlNumber => Header?.Element(13);
}

public sealed class X12Document
{
    public X12Document(X12Delimiters delimiters)
    {
        Delimiters = delimiters;
    }

    public X12Delimiters Delimiters { get; }

    public List<X12Interchange> Interchanges { get; } = [];

    public List<X12Diagnostic> Diagnostics { get; } = [];

    public IEnumerable<X12Segment> Segments()
    {
        foreach (var interchange in Interchanges)
        {
            if (interchange.Header is not null)
            {
                yield return interchange.Header;
            }

            foreach (var controlSegment in interchange.ControlSegments)
            {
                yield return controlSegment;
            }

            foreach (var group in interchange.Groups)
            {
                if (group.Header is not null)
                {
                    yield return group.Header;
                }

                foreach (var transaction in group.Transactions)
                {
                    foreach (var segment in transaction.Segments)
                    {
                        yield return segment;
                    }
                }

                if (group.Trailer is not null)
                {
                    yield return group.Trailer;
                }
            }

            if (interchange.Trailer is not null)
            {
                yield return interchange.Trailer;
            }
        }
    }
}
