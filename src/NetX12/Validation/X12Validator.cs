using System.Globalization;
using System.Text.RegularExpressions;
using NetX12.Diagnostics;
using NetX12.Model;
using NetX12.Schemas;

namespace NetX12.Validation;

public sealed record X12ValidationOptions(
    X12CharacterSet CharacterSet = X12CharacterSet.Extended,
    bool ValidateControlCharacters = true,
    bool ValidateSegmentIdentifiers = true,
    bool ValidateTrailingEmptyElements = true,
    bool ValidateControlNumberUniqueness = true,
    bool ValidateHierarchicalLevels = true,
    bool ValidateServiceLineSequence = true,
    IReadOnlySet<string>? SuppressedDiagnosticCodes = null,
    bool RequireSchemaWhenProviderConfigured = true);

public sealed class X12Validator
{
    public async Task<IReadOnlyList<X12Diagnostic>> ValidateAsync(
        X12Document document,
        IX12SchemaProvider? schemas = null,
        IX12CodeListProvider? codeLists = null,
        X12ValidationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        options ??= new X12ValidationOptions();
        var diagnostics = new List<X12Diagnostic>(document.Diagnostics);
        var interchangeControlNumbers = new HashSet<string>(StringComparer.Ordinal);

        foreach (var interchange in document.Interchanges)
        {
            ValidateInterchange(interchange, diagnostics);
            ValidateInterchangeContents(interchange, diagnostics);
            ValidateUniqueControlNumber(
                interchange.ControlNumber,
                interchangeControlNumbers,
                "NX2003",
                "interchange",
                interchange.Header,
                options,
                diagnostics);
            var groupControlNumbers = new HashSet<string>(StringComparer.Ordinal);
            foreach (var group in interchange.Groups)
            {
                ValidateGroup(group, diagnostics);
                ValidateUniqueControlNumber(
                    group.ControlNumber,
                    groupControlNumbers,
                    "NX2103",
                    "functional group",
                    group.Header,
                    options,
                    diagnostics);
                var transactionControlNumbers = new HashSet<string>(StringComparer.Ordinal);
                foreach (var transaction in group.Transactions)
                {
                    ValidateTransactionEnvelope(transaction, diagnostics);
                    ValidateUniqueControlNumber(
                        transaction.ControlNumber,
                        transactionControlNumbers,
                        "NX2203",
                        "transaction set",
                        transaction.Segments.FirstOrDefault(),
                        options,
                        diagnostics);
                    ValidateTransactionStructure(transaction, options, diagnostics);
                    if (schemas is not null && transaction.Identifier is { } identifier)
                    {
                        var version = group.Header?.Element(8);
                        var schema = await schemas.GetSchemaAsync(
                                new X12SchemaSelection(
                                    identifier,
                                    interchange.Header?.Element(12),
                                    version,
                                    group.Header?.Element(1),
                                    transaction.Segments
                                        .FirstOrDefault(static segment => segment.Tag == "BHT")?
                                        .Element(2)),
                                cancellationToken)
                            .ConfigureAwait(false);
                        if (schema is null)
                        {
                            diagnostics.Add(Diagnostic(
                                "NX3000",
                                $"No schema is registered for transaction {identifier} version {version ?? "(unspecified)"}.",
                                options.RequireSchemaWhenProviderConfigured
                                    ? X12DiagnosticSeverity.Error
                                    : X12DiagnosticSeverity.Warning,
                                transaction.Segments.FirstOrDefault()?.Location ?? default));
                        }
                        else
                        {
                            var walk = new X12MapWalker().Walk(transaction, schema);
                            ValidateAgainstSchema(
                                schema,
                                walk.Root,
                                document.Delimiters,
                                interchange.Header?.Element(12),
                                options,
                                codeLists,
                                diagnostics);
                            diagnostics.AddRange(walk.Diagnostics);
                        }
                    }
                }
            }
        }

        return options.SuppressedDiagnosticCodes is { Count: > 0 } suppressed
            ? diagnostics.Where(diagnostic => !suppressed.Contains(diagnostic.Code)).ToArray()
            : diagnostics;
    }

    private static void ValidateInterchange(X12Interchange interchange, List<X12Diagnostic> diagnostics)
    {
        if (interchange.Header is null || interchange.Trailer is null)
        {
            diagnostics.Add(Diagnostic("NX2000", "Interchange requires ISA and IEA.", X12DiagnosticSeverity.Error, default));
            return;
        }

        Compare(
            interchange.ControlNumber,
            interchange.Trailer.Element(2),
            "NX2001",
            "ISA13 and IEA02 control numbers differ.",
            interchange.Trailer.Location,
            diagnostics);
        CompareCount(
            interchange.Groups.Count,
            interchange.Trailer.Element(1),
            "NX2002",
            "IEA01 group count is incorrect.",
            interchange.Trailer.Location,
            diagnostics);
    }

    private static void ValidateInterchangeContents(
        X12Interchange interchange,
        List<X12Diagnostic> diagnostics)
    {
        if (interchange.Groups.Count == 0 &&
            !interchange.ControlSegments.Any(static segment => segment.Tag == "TA1"))
        {
            diagnostics.Add(Diagnostic(
                "NX2004",
                "Interchange must contain a functional group or TA1.",
                X12DiagnosticSeverity.Error,
                interchange.Header?.Location ?? default));
        }
    }

    private static void ValidateUniqueControlNumber(
        string? controlNumber,
        HashSet<string> seen,
        string code,
        string envelopeName,
        X12Segment? segment,
        X12ValidationOptions options,
        List<X12Diagnostic> diagnostics)
    {
        if (options.ValidateControlNumberUniqueness &&
            controlNumber is { Length: > 0 } &&
            !seen.Add(controlNumber))
        {
            diagnostics.Add(Diagnostic(
                code,
                $"Duplicate {envelopeName} control number {controlNumber}.",
                X12DiagnosticSeverity.Error,
                segment?.Location ?? default));
        }
    }

    private static void ValidateGroup(X12FunctionalGroup group, List<X12Diagnostic> diagnostics)
    {
        if (group.Header is null || group.Trailer is null)
        {
            diagnostics.Add(Diagnostic("NX2100", "Functional group requires GS and GE.", X12DiagnosticSeverity.Error, default));
            return;
        }

        Compare(
            group.ControlNumber,
            group.Trailer.Element(2),
            "NX2101",
            "GS06 and GE02 control numbers differ.",
            group.Trailer.Location,
            diagnostics);
        CompareCount(
            group.Transactions.Count,
            group.Trailer.Element(1),
            "NX2102",
            "GE01 transaction count is incorrect.",
            group.Trailer.Location,
            diagnostics);
    }

    private static void ValidateTransactionEnvelope(
        X12TransactionSet transaction,
        List<X12Diagnostic> diagnostics)
    {
        var header = transaction.Segments.FirstOrDefault();
        var trailer = transaction.Segments.LastOrDefault();
        if (header?.Tag != "ST" || trailer?.Tag != "SE")
        {
            diagnostics.Add(Diagnostic(
                "NX2200",
                "Transaction requires ST and SE.",
                X12DiagnosticSeverity.Error,
                header?.Location ?? default));
            return;
        }

        Compare(
            transaction.ControlNumber,
            trailer.Element(2),
            "NX2201",
            "ST02 and SE02 control numbers differ.",
            trailer.Location,
            diagnostics);
        CompareCount(
            transaction.Segments.Count,
            trailer.Element(1),
            "NX2202",
            "SE01 segment count is incorrect.",
            trailer.Location,
            diagnostics);
    }

    private static void ValidateTransactionStructure(
        X12TransactionSet transaction,
        X12ValidationOptions options,
        List<X12Diagnostic> diagnostics)
    {
        foreach (var segment in transaction.Segments)
        {
            if (options.ValidateSegmentIdentifiers &&
                (segment.Tag.Length is < 2 or > 3 ||
                 segment.Tag.Any(static character =>
                     character is not (>= 'A' and <= 'Z') and not (>= '0' and <= '9'))))
            {
                diagnostics.Add(Diagnostic(
                    "NX2204",
                    $"Segment identifier '{segment.Tag}' is invalid.",
                    X12DiagnosticSeverity.Error,
                    segment.Location));
            }

            if (options.ValidateTrailingEmptyElements &&
                segment.Elements.Count > 0 &&
                segment.Elements[^1].Value.Length == 0)
            {
                diagnostics.Add(Diagnostic(
                    "NX2205",
                    $"Segment {segment.Tag} has trailing empty elements.",
                    X12DiagnosticSeverity.Error,
                    segment.Location));
            }

            if (options.ValidateControlCharacters)
            {
                for (var index = 0; index < segment.Elements.Count; index++)
                {
                    if (X12DataTypeValidator.ContainsControlCharacter(segment.Elements[index].Value))
                    {
                        diagnostics.Add(Diagnostic(
                            "NX2206",
                            $"{segment.Tag}{index + 1:00} contains a prohibited control character.",
                            X12DiagnosticSeverity.Error,
                            segment.Location with { ElementIndex = index + 1 }));
                    }
                }
            }
        }

        if (options.ValidateHierarchicalLevels)
        {
            ValidateHierarchicalLevels(transaction, diagnostics);
        }

        if (options.ValidateServiceLineSequence && transaction.Identifier == "837")
        {
            ValidateSequentialElements(transaction, "LX", "NX2209", diagnostics);
        }
    }

    private static void ValidateHierarchicalLevels(
        X12TransactionSet transaction,
        List<X12Diagnostic> diagnostics)
    {
        var identifiers = new HashSet<string>(StringComparer.Ordinal);
        var expected = 1;
        foreach (var segment in transaction.Segments.Where(static segment => segment.Tag == "HL"))
        {
            var identifier = segment.Element(1);
            if (identifier != expected.ToString(CultureInfo.InvariantCulture))
            {
                diagnostics.Add(Diagnostic(
                    "NX2207",
                    $"HL01 must be sequential; expected {expected}.",
                    X12DiagnosticSeverity.Error,
                    segment.Location with { ElementIndex = 1 }));
            }

            if (segment.Element(2) is { Length: > 0 } parent && !identifiers.Contains(parent))
            {
                diagnostics.Add(Diagnostic(
                    "NX2208",
                    $"HL02 references unknown parent {parent}.",
                    X12DiagnosticSeverity.Error,
                    segment.Location with { ElementIndex = 2 }));
            }

            if (identifier is { Length: > 0 })
            {
                identifiers.Add(identifier);
            }

            expected++;
        }
    }

    private static void ValidateSequentialElements(
        X12TransactionSet transaction,
        string tag,
        string code,
        List<X12Diagnostic> diagnostics)
    {
        var expected = 1;
        foreach (var segment in transaction.Segments.Where(segment => segment.Tag == tag))
        {
            if (segment.Element(1) != expected.ToString(CultureInfo.InvariantCulture))
            {
                diagnostics.Add(Diagnostic(
                    code,
                    $"{tag}01 must be sequential; expected {expected}.",
                    X12DiagnosticSeverity.Error,
                    segment.Location with { ElementIndex = 1 }));
            }

            expected++;
        }
    }

    private static void ValidateAgainstSchema(
        X12TransactionSchema schema,
        X12LoopNode root,
        NetX12.Syntax.X12Delimiters delimiters,
        string? interchangeVersion,
        X12ValidationOptions options,
        IX12CodeListProvider? codeLists,
        List<X12Diagnostic> diagnostics)
    {
        foreach (var definition in schema.Segments)
        {
            var count = root.Segments.Count(segment =>
                X12MapWalker.MatchesSegmentDefinition(
                    definition,
                    segment,
                    delimiters.ComponentSeparator));
            if (count < definition.MinOccurs || count > definition.MaxOccurs)
            {
                diagnostics.Add(Diagnostic(
                    "NX3100",
                    $"{definition.Tag} occurs {count} time(s); expected {definition.MinOccurs}..{definition.MaxOccurs}.",
                    X12DiagnosticSeverity.Error,
                    root.Segments.FirstOrDefault()?.Location ?? default));
            }
        }

        ValidateNodeSegments(
            root,
            schema.Segments,
            delimiters,
            interchangeVersion,
            options,
            codeLists,
            diagnostics);
        foreach (var child in root.Children)
        {
            ValidateLoopNode(
                child,
                delimiters,
                interchangeVersion,
                options,
                codeLists,
                diagnostics);
        }
    }

    private static void ValidateElement(
        X12Segment segment,
        X12ElementDefinition definition,
        NetX12.Syntax.X12Delimiters delimiters,
        string? interchangeVersion,
        X12ValidationOptions options,
        IX12CodeListProvider? codeLists,
        List<X12Diagnostic> diagnostics)
    {
        var value = segment.Element(definition.Position);
        var location = segment.Location with { ElementIndex = definition.Position };
        if (definition.Prohibited && !string.IsNullOrEmpty(value))
        {
            diagnostics.Add(Diagnostic(
                "NX3207",
                $"{segment.Tag}{definition.Position:00} ({definition.Name}) is marked not used.",
                X12DiagnosticSeverity.Error,
                location));
            return;
        }

        if (definition.Required && string.IsNullOrEmpty(value))
        {
            diagnostics.Add(Diagnostic(
                "NX3200",
                $"{segment.Tag}{definition.Position:00} ({definition.Name}) is required.",
                X12DiagnosticSeverity.Error,
                location));
            return;
        }

        if (string.IsNullOrEmpty(value))
        {
            return;
        }

        var repetitions = delimiters.RepetitionSeparator is { } repetitionSeparator
            ? value.Split(repetitionSeparator, StringSplitOptions.None)
            : [value];
        if (repetitions.Length > definition.MaxRepetitions)
        {
            diagnostics.Add(Diagnostic(
                "NX3204",
                $"{segment.Tag}{definition.Position:00} repeats {repetitions.Length} time(s); maximum is {definition.MaxRepetitions}.",
                X12DiagnosticSeverity.Error,
                location));
        }

        var isComposite = definition.Components is { Count: > 0 };
        foreach (var repetition in repetitions)
        {
            if (!isComposite)
            {
                var measuredLength = MeasureLength(repetition, definition.DataType);
                if (measuredLength < definition.MinLength || measuredLength > definition.MaxLength)
                {
                    diagnostics.Add(Diagnostic(
                        "NX3201",
                        $"{segment.Tag}{definition.Position:00} length {measuredLength} is outside {definition.MinLength}..{definition.MaxLength}.",
                        X12DiagnosticSeverity.Error,
                        location));
                }
            }

            ValidateElementCode(
                segment.Tag,
                definition.Position,
                componentPosition: null,
                repetition,
                definition,
                codeLists,
                location,
                diagnostics);

            if (!isComposite &&
                !X12DataTypeValidator.IsValid(
                    repetition,
                    definition.DataType,
                    options.CharacterSet,
                    interchangeVersion))
            {
                diagnostics.Add(Diagnostic(
                    "NX3203",
                    $"{segment.Tag}{definition.Position:00} is not a valid {definition.DataType} value.",
                    X12DiagnosticSeverity.Error,
                    location));
            }

            ValidatePattern(
                segment.Tag,
                definition.Position,
                componentPosition: null,
                repetition,
                definition.Pattern,
                location,
                diagnostics);

            ValidateComponents(
                segment,
                definition,
                repetition,
                delimiters.ComponentSeparator,
                interchangeVersion,
                options,
                codeLists,
                diagnostics);
        }
    }

    private static void ValidateComponents(
        X12Segment segment,
        X12ElementDefinition definition,
        string value,
        char componentSeparator,
        string? interchangeVersion,
        X12ValidationOptions options,
        IX12CodeListProvider? codeLists,
        List<X12Diagnostic> diagnostics)
    {
        if (definition.Components is not { Count: > 0 })
        {
            return;
        }

        var components = value.Split(componentSeparator, StringSplitOptions.None);
        foreach (var component in definition.Components)
        {
            var componentValue = component.Position <= components.Length
                ? components[component.Position - 1]
                : null;
            var location = segment.Location with
            {
                ElementIndex = definition.Position,
                ComponentIndex = component.Position,
            };
            if (component.Prohibited && !string.IsNullOrEmpty(componentValue))
            {
                diagnostics.Add(Diagnostic(
                    "NX3216",
                    $"{segment.Tag}{definition.Position:00}-{component.Position:00} ({component.Name}) is marked not used.",
                    X12DiagnosticSeverity.Error,
                    location));
            }
            else if (component.Required && string.IsNullOrEmpty(componentValue))
            {
                diagnostics.Add(Diagnostic(
                    "NX3210",
                    $"{segment.Tag}{definition.Position:00}-{component.Position:00} ({component.Name}) is required.",
                    X12DiagnosticSeverity.Error,
                    location));
            }
            else if (!string.IsNullOrEmpty(componentValue) &&
                     (MeasureLength(componentValue, component.DataType) < component.MinLength ||
                      MeasureLength(componentValue, component.DataType) > component.MaxLength))
            {
                diagnostics.Add(Diagnostic(
                    "NX3211",
                    $"{segment.Tag}{definition.Position:00}-{component.Position:00} has an invalid length.",
                    X12DiagnosticSeverity.Error,
                    location));
            }

            if (string.IsNullOrEmpty(componentValue))
            {
                continue;
            }

            if (!X12DataTypeValidator.IsValid(
                    componentValue,
                    component.DataType,
                    options.CharacterSet,
                    interchangeVersion))
            {
                diagnostics.Add(Diagnostic(
                    "NX3212",
                    $"{segment.Tag}{definition.Position:00}-{component.Position:00} is not a valid {component.DataType} value.",
                    X12DiagnosticSeverity.Error,
                    location));
            }

            ValidateElementCode(
                segment.Tag,
                definition.Position,
                component.Position,
                componentValue,
                component,
                codeLists,
                location,
                diagnostics);
            ValidatePattern(
                segment.Tag,
                definition.Position,
                component.Position,
                componentValue,
                component.Pattern,
                location,
                diagnostics);
        }

        ValidateComponentSyntax(
            segment,
            definition,
            components,
            diagnostics);
    }

    private static void ValidateSyntaxRules(
        X12Segment segment,
        IReadOnlyList<X12SyntaxRule> rules,
        List<X12Diagnostic> diagnostics)
    {
        foreach (var rule in rules)
        {
            var present = rule.Positions.Select(position => !string.IsNullOrEmpty(segment.Element(position))).ToArray();
            if (!IsSyntaxValid(rule.Type, present))
            {
                diagnostics.Add(Diagnostic(
                    "NX3220",
                    $"{segment.Tag} violates {rule.Type} syntax rule ({string.Join(",", rule.Positions)}).",
                    X12DiagnosticSeverity.Error,
                    segment.Location));
            }
        }
    }

    private static int MeasureLength(string value, X12DataType dataType) =>
        dataType is X12DataType.Numeric or X12DataType.Decimal
            ? value.Count(static character => character is not '-' and not '.')
            : value.Length;

    private static bool IsSyntaxValid(
        X12SyntaxRuleType type,
        IReadOnlyList<bool> present) =>
        present.Count == 0 ||
        type switch
        {
            X12SyntaxRuleType.Paired =>
                present.All(static value => value) || present.All(static value => !value),
            X12SyntaxRuleType.Required => present.Any(static value => value),
            X12SyntaxRuleType.Exclusion => present.Count(static value => value) <= 1,
            X12SyntaxRuleType.Conditional =>
                !present[0] || present.Skip(1).All(static value => value),
            X12SyntaxRuleType.ListConditional =>
                !present[0] || present.Skip(1).Any(static value => value),
            _ => true,
        };

    private static void ValidateLoopNode(
        X12LoopNode loop,
        NetX12.Syntax.X12Delimiters delimiters,
        string? interchangeVersion,
        X12ValidationOptions options,
        IX12CodeListProvider? codeLists,
        List<X12Diagnostic> diagnostics)
    {
        ValidateNodeSegments(
            loop,
            loop.Definition.Segments ?? [],
            delimiters,
            interchangeVersion,
            options,
            codeLists,
            diagnostics);

        foreach (var child in loop.Children)
        {
            ValidateLoopNode(
                child,
                delimiters,
                interchangeVersion,
                options,
                codeLists,
                diagnostics);
        }
    }

    private static void ValidateNodeSegments(
        X12LoopNode node,
        IReadOnlyList<X12SegmentDefinition> definitions,
        NetX12.Syntax.X12Delimiters delimiters,
        string? interchangeVersion,
        X12ValidationOptions options,
        IX12CodeListProvider? codeLists,
        List<X12Diagnostic> diagnostics)
    {
        foreach (var segment in node.Segments)
        {
            var index = X12MapWalker.FindDefinitionIndex(
                definitions,
                segment,
                delimiters.ComponentSeparator);
            if (index < 0)
            {
                continue;
            }

            var definition = definitions[index];
            foreach (var element in definition.Elements ?? [])
            {
                ValidateElement(
                    segment,
                    element,
                    delimiters,
                    interchangeVersion,
                    options,
                    codeLists,
                    diagnostics);
            }

            ValidateSyntaxRules(segment, definition.SyntaxRules ?? [], diagnostics);
        }
    }

    private static void ValidateElementCode(
        string segmentTag,
        int elementPosition,
        int? componentPosition,
        string value,
        X12ElementDefinition definition,
        IX12CodeListProvider? codeLists,
        X12SourceLocation location,
        List<X12Diagnostic> diagnostics)
    {
        var inlineCodes = definition.AllowedValues;
        var inlineValid = inlineCodes?.Contains(value) == true;
        if (inlineValid)
        {
            return;
        }

        var reference = componentPosition is { } component
            ? $"{segmentTag}{elementPosition:00}-{component:00}"
            : $"{segmentTag}{elementPosition:00}";
        if (definition.ExternalCodeList is { } codeList)
        {
            if (codeLists is null)
            {
                diagnostics.Add(Diagnostic(
                    componentPosition is null ? "NX3205" : "NX3214",
                    $"{reference} references unavailable external code list {codeList}.",
                    X12DiagnosticSeverity.Warning,
                    location));
            }
            else if (!codeLists.Contains(codeList, value))
            {
                diagnostics.Add(Diagnostic(
                    componentPosition is null ? "NX3206" : "NX3215",
                    $"{reference} is not valid in external code list {codeList}.",
                    X12DiagnosticSeverity.Error,
                    location));
            }

            return;
        }

        if (inlineCodes is { Count: > 0 })
        {
            diagnostics.Add(Diagnostic(
                componentPosition is null ? "NX3202" : "NX3213",
                $"{reference} has an unrecognized value.",
                X12DiagnosticSeverity.Error,
                location));
        }
    }

    private static void ValidatePattern(
        string segmentTag,
        int elementPosition,
        int? componentPosition,
        string value,
        string? pattern,
        X12SourceLocation location,
        List<X12Diagnostic> diagnostics)
    {
        if (string.IsNullOrEmpty(pattern))
        {
            return;
        }

        var matches = false;
        try
        {
            matches = Regex.IsMatch(
                value,
                pattern,
                RegexOptions.Singleline,
                TimeSpan.FromSeconds(1));
        }
        catch (RegexMatchTimeoutException)
        {
        }

        if (!matches)
        {
            var reference = componentPosition is { } component
                ? $"{segmentTag}{elementPosition:00}-{component:00}"
                : $"{segmentTag}{elementPosition:00}";
            diagnostics.Add(Diagnostic(
                componentPosition is null ? "NX3208" : "NX3217",
                $"{reference} does not match its required pattern.",
                X12DiagnosticSeverity.Error,
                location));
        }
    }

    private static void ValidateComponentSyntax(
        X12Segment segment,
        X12ElementDefinition definition,
        IReadOnlyList<string> components,
        List<X12Diagnostic> diagnostics)
    {
        foreach (var rule in definition.SyntaxRules ?? [])
        {
            var present = rule.Positions
                .Select(position =>
                    position <= components.Count &&
                    !string.IsNullOrEmpty(components[position - 1]))
                .ToArray();
            if (!IsSyntaxValid(rule.Type, present))
            {
                diagnostics.Add(Diagnostic(
                    "NX3218",
                    $"{segment.Tag}{definition.Position:00} violates {rule.Type} component syntax rule ({string.Join(",", rule.Positions)}).",
                    X12DiagnosticSeverity.Error,
                    segment.Location with { ElementIndex = definition.Position }));
            }
        }
    }

    private static void Compare(
        string? expected,
        string? actual,
        string code,
        string message,
        X12SourceLocation location,
        List<X12Diagnostic> diagnostics)
    {
        if (!string.Equals(expected, actual, StringComparison.Ordinal))
        {
            diagnostics.Add(Diagnostic(code, message, X12DiagnosticSeverity.Error, location));
        }
    }

    private static void CompareCount(
        int expected,
        string? actual,
        string code,
        string message,
        X12SourceLocation location,
        List<X12Diagnostic> diagnostics)
    {
        if (!int.TryParse(actual, NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value != expected)
        {
            diagnostics.Add(Diagnostic(code, message, X12DiagnosticSeverity.Error, location));
        }
    }

    private static X12Diagnostic Diagnostic(
        string code,
        string message,
        X12DiagnosticSeverity severity,
        X12SourceLocation location) =>
        new(code, message, severity, location);
}
