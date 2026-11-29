using NetX12.Diagnostics;
using NetX12.Model;

namespace NetX12.Schemas;

public sealed class X12LoopNode
{
    internal X12LoopNode(string id, int occurrence, X12LoopDefinition definition)
    {
        Id = id;
        Occurrence = occurrence;
        Definition = definition;
    }

    public string Id { get; }

    public int Occurrence { get; }

    public X12LoopDefinition Definition { get; }

    public List<X12Segment> Segments { get; } = [];

    public List<X12LoopNode> Children { get; } = [];

    public IEnumerable<X12LoopNode> Select(string loopId) =>
        DescendantsAndSelf().Where(loop => string.Equals(loop.Id, loopId, StringComparison.Ordinal));

    public IEnumerable<X12LoopNode> SelectPath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var parts = path.Trim().Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        IEnumerable<X12LoopNode> current = [this];
        var start = parts.Length > 0 && ParsePart(parts[0]).Id == Id ? 1 : 0;
        for (var index = start; index < parts.Length; index++)
        {
            var part = ParsePart(parts[index]);
            current = current
                .SelectMany(static node => node.Children)
                .Where(node =>
                    node.Id == part.Id &&
                    (part.Occurrence is null || node.Occurrence == part.Occurrence));
        }

        return current;
    }

    public IEnumerable<X12Segment> IterateSegments() =>
        Segments.Concat(Children.SelectMany(static child => child.IterateSegments()))
            .OrderBy(static segment => segment.Location.SegmentIndex);

    private IEnumerable<X12LoopNode> DescendantsAndSelf()
    {
        yield return this;
        foreach (var child in Children.SelectMany(static loop => loop.DescendantsAndSelf()))
        {
            yield return child;
        }
    }

    private static (string Id, int? Occurrence) ParsePart(string part)
    {
        var bracket = part.LastIndexOf('[');
        if (bracket < 0)
        {
            return (part, null);
        }

        if (!part.EndsWith(']') ||
            !int.TryParse(part.AsSpan(bracket + 1, part.Length - bracket - 2), out var occurrence) ||
            occurrence <= 0)
        {
            throw new FormatException($"Invalid loop path component '{part}'.");
        }

        return (part[..bracket], occurrence);
    }
}

public sealed record X12MapWalkResult(
    X12LoopNode Root,
    IReadOnlyList<X12Diagnostic> Diagnostics);

public sealed class X12MapWalker
{
    public X12MapWalkResult Walk(X12TransactionSet transaction, X12TransactionSchema schema)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(schema);
        var rootDefinition = new X12LoopDefinition(
            "TRANSACTION",
            "ST",
            1,
            1,
            Segments: schema.Segments,
            Loops: schema.Loops);
        var root = new X12LoopNode("TRANSACTION", 1, rootDefinition);
        var diagnostics = new List<X12Diagnostic>();
        var stack = new Stack<X12LoopNode>();
        stack.Push(root);
        var counts = new Dictionary<(X12LoopNode Parent, string Id), int>();

        foreach (var segment in transaction.Segments)
        {
            IReadOnlyList<X12LoopDefinition>? path = null;
            X12LoopNode? parent = null;
            foreach (var candidate in stack)
            {
                path = FindLoopPath(
                    candidate.Definition.Loops ?? [],
                    segment,
                    transaction.Delimiters.ComponentSeparator);
                if (path is not null)
                {
                    parent = candidate;
                    break;
                }
            }

            if (path is not null && parent is not null)
            {
                while (!ReferenceEquals(stack.Peek(), parent))
                {
                    stack.Pop();
                }

                foreach (var definition in path)
                {
                    var key = (parent, definition.Id);
                    var occurrence = counts.TryGetValue(key, out var count) ? count + 1 : 1;
                    counts[key] = occurrence;
                    var loop = new X12LoopNode(definition.Id, occurrence, definition);
                    parent.Children.Add(loop);
                    stack.Push(loop);
                    parent = loop;
                }
            }
            else
            {
                while (stack.Count > 1 &&
                       FindDefinitionIndex(
                           stack.Peek().Definition.Segments ?? [],
                           segment,
                           transaction.Delimiters.ComponentSeparator) < 0)
                {
                    stack.Pop();
                }
            }

            stack.Peek().Segments.Add(segment);
        }

        ValidateOccurrences(root, transaction.Delimiters.ComponentSeparator, diagnostics);
        return new X12MapWalkResult(root, diagnostics);
    }

    private static IReadOnlyList<X12LoopDefinition>? FindLoopPath(
        IReadOnlyList<X12LoopDefinition> definitions,
        X12Segment segment,
        char componentSeparator)
    {
        foreach (var definition in definitions)
        {
            var nested = FindLoopPath(definition.Loops ?? [], segment, componentSeparator);
            if ((definition.Segments?.Count ?? 0) == 0 && nested is not null)
            {
                return [definition, .. nested];
            }

            if (MatchesLoop(definition, segment, componentSeparator))
            {
                return [definition];
            }

            if (nested is not null && definition.Kind == X12LoopKind.Wrapper)
            {
                return [definition, .. nested];
            }
        }

        return null;
    }

    private static bool MatchesLoop(
        X12LoopDefinition definition,
        X12Segment segment,
        char componentSeparator)
    {
        if (!string.Equals(definition.StartTag, segment.Tag, StringComparison.Ordinal))
        {
            return false;
        }

        if (definition.QualifierPosition is not { } position)
        {
            return true;
        }

        var value = segment.Element(position);
        if (definition.QualifierComponentPosition is { } componentPosition)
        {
            value = value?
                .Split(componentSeparator, StringSplitOptions.None)
                .ElementAtOrDefault(componentPosition - 1);
        }

        var values = definition.QualifierValues ??
            (definition.QualifierValue is null ? [] : [definition.QualifierValue]);
        return values.Contains(value, StringComparer.Ordinal);
    }

    private static void ValidateOccurrences(
        X12LoopNode node,
        char componentSeparator,
        List<X12Diagnostic> diagnostics)
    {
        var definitions = node.Definition.Segments ?? [];
        var lastOrder = -1;
        var counts = new int[definitions.Count];
        foreach (var segment in node.Segments)
        {
            var order = FindDefinitionIndex(
                definitions,
                segment,
                componentSeparator);
            if (order < 0)
            {
                diagnostics.Add(new X12Diagnostic(
                    "NX3303",
                    $"Segment {segment.Tag} is not defined in loop {node.Id}.",
                    X12DiagnosticSeverity.Error,
                    segment.Location));
                continue;
            }

            if (order >= 0 && order < lastOrder)
            {
                diagnostics.Add(new X12Diagnostic(
                    "NX3302",
                    $"Segment {segment.Tag} is out of order in loop {node.Id}.",
                    X12DiagnosticSeverity.Error,
                    segment.Location));
            }

            counts[order]++;
            lastOrder = order;
        }

        for (var index = 0; index < definitions.Count; index++)
        {
            var segmentDefinition = definitions[index];
            var count = counts[index];
            if (count < segmentDefinition.MinOccurs || count > segmentDefinition.MaxOccurs)
            {
                diagnostics.Add(new X12Diagnostic(
                    "NX3301",
                    $"Segment {segmentDefinition.Tag} occurs {count} time(s) in loop {node.Id}; expected {segmentDefinition.MinOccurs}..{segmentDefinition.MaxOccurs}.",
                    X12DiagnosticSeverity.Error,
                    node.Segments.FirstOrDefault()?.Location ?? default));
            }
        }

        foreach (var definition in node.Definition.Loops ?? [])
        {
            var count = node.Children.Count(child => child.Id == definition.Id);
            if (count < definition.MinOccurs || count > definition.MaxOccurs)
            {
                diagnostics.Add(new X12Diagnostic(
                    "NX3300",
                    $"Loop {definition.Id} occurs {count} time(s); expected {definition.MinOccurs}..{definition.MaxOccurs}.",
                    X12DiagnosticSeverity.Error,
                    node.Segments.FirstOrDefault()?.Location ?? default));
            }
        }

        foreach (var child in node.Children)
        {
            ValidateOccurrences(child, componentSeparator, diagnostics);
        }
    }

    internal static int FindDefinitionIndex(
        IReadOnlyList<X12SegmentDefinition> definitions,
        X12Segment segment,
        char componentSeparator)
    {
        for (var i = 0; i < definitions.Count; i++)
        {
            if (MatchesSegmentDefinition(definitions[i], segment, componentSeparator))
            {
                return i;
            }
        }

        return -1;
    }

    internal static bool MatchesSegmentDefinition(
        X12SegmentDefinition definition,
        X12Segment segment,
        char componentSeparator)
    {
        if (!string.Equals(definition.Tag, segment.Tag, StringComparison.Ordinal))
        {
            return false;
        }

        var qualifier = FindQualifier(definition);
        if (qualifier is null)
        {
            return true;
        }

        var value = segment.Element(qualifier.Value.Position);
        if (qualifier.Value.ComponentPosition is { } componentPosition)
        {
            value = value?
                .Split(componentSeparator, StringSplitOptions.None)
                .ElementAtOrDefault(componentPosition - 1);
        }

        return qualifier.Value.Values.Contains(value, StringComparer.Ordinal);
    }

    private static (int Position, int? ComponentPosition, IReadOnlyList<string> Values)? FindQualifier(
        X12SegmentDefinition definition)
    {
        if (definition.Elements is not { Count: > 0 } elements)
        {
            return null;
        }

        var first = elements[0];
        if (first.DataType == X12DataType.Identifier &&
            first.AllowedValues is { Count: > 0 } firstCodes)
        {
            return (first.Position, null, firstCodes);
        }

        if (definition.Tag == "ENT" &&
            elements.Count > 1 &&
            elements[1].DataType == X12DataType.Identifier &&
            elements[1].AllowedValues is { Count: > 0 } entCodes)
        {
            return (elements[1].Position, null, entCodes);
        }

        if (first.Components is { Count: > 0 } components &&
            components[0].DataType == X12DataType.Identifier &&
            components[0].AllowedValues is { Count: > 0 } componentCodes)
        {
            return (first.Position, components[0].Position, componentCodes);
        }

        if (definition.Tag == "HL" &&
            elements.Count > 2 &&
            elements[2].AllowedValues is { Count: > 0 } hlCodes)
        {
            return (elements[2].Position, null, hlCodes);
        }

        return null;
    }
}
