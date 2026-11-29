using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace NetX12.Schemas;

/// <summary>
/// Loads the pyx12 XML map shape from a stream.
/// </summary>
public static class X12LegacyMapLoader
{
    public static Task<X12TransactionSchema> LoadAsync(
        Stream stream,
        string version,
        CancellationToken cancellationToken = default) =>
        LoadAsync(stream, version, dataElements: null, cancellationToken);

    public static async Task<X12TransactionSchema> LoadAsync(
        Stream stream,
        string version,
        IReadOnlyDictionary<string, X12DataElementMetadata>? dataElements,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var xml = await XDocument.LoadAsync(stream, LoadOptions.None, cancellationToken).ConfigureAwait(false);
        var transaction = xml.Root is { Name.LocalName: "transaction" } root
            ? root
            : throw new FormatException("A pyx12 transaction map root is required.");
        var identifier = Attribute(transaction, "xid")
            ?? throw new FormatException("The transaction map requires an xid.");
        var rootSegments = transaction.Elements()
            .Where(Is("segment"))
            .Select(element => ParseSegment(element, dataElements))
            .OrderBy(static segment => segment.Position ?? int.MaxValue)
            .ToArray();
        var loops = transaction.Elements()
            .Where(Is("loop"))
            .Select(element => ParseLoop(element, dataElements))
            .OrderBy(static loop => loop.Position ?? int.MaxValue)
            .ToArray();
        var transactionLoop = FindTransactionLoop(loops);
        if (transactionLoop is not null && !loops.Contains(transactionLoop))
        {
            loops = [transactionLoop];
        }

        return new X12TransactionSchema(
            identifier,
            version,
            rootSegments,
            loops,
            Value(transaction, "name"));
    }

    private static X12LoopDefinition ParseLoop(
        XElement loop,
        IReadOnlyDictionary<string, X12DataElementMetadata>? dataElements)
    {
        var id = Attribute(loop, "xid") ?? throw new FormatException("Loop xid is required.");
        var segments = loop.Elements()
            .Where(Is("segment"))
            .Select(element => ParseSegment(element, dataElements))
            .OrderBy(static segment => segment.Position ?? int.MaxValue)
            .ToArray();
        var children = loop.Elements()
            .Where(Is("loop"))
            .Select(element => ParseLoop(element, dataElements))
            .OrderBy(static child => child.Position ?? int.MaxValue)
            .ToArray();
        var start = segments.FirstOrDefault()?.Tag ??
            children.FirstOrDefault()?.StartTag ??
            string.Empty;
        var usage = Value(loop, "usage");
        var (min, max) = Occurrences(usage, Value(loop, "repeat"));
        var qualifier = FindQualifier(segments.FirstOrDefault());
        return new X12LoopDefinition(
            id,
            start,
            min,
            max,
            qualifier?.Position,
            qualifier?.Values.FirstOrDefault(),
            segments,
            children,
            Value(loop, "name"),
            ParseIntOrNull(Value(loop, "pos")),
            ParseLoopKind(Value(loop, "type")),
            qualifier?.ComponentPosition,
            qualifier?.Values);
    }

    private static X12SegmentDefinition ParseSegment(
        XElement segment,
        IReadOnlyDictionary<string, X12DataElementMetadata>? dataElements)
    {
        var tag = Attribute(segment, "xid") ?? throw new FormatException("Segment xid is required.");
        var usage = Value(segment, "usage");
        var (min, max) = Occurrences(usage, Value(segment, "max_use"));
        var elements = segment.Elements()
            .Where(element => element.Name.LocalName is "element" or "composite")
            .Select(element => ParseElement(element, dataElements))
            .OrderBy(static element => element.Position)
            .ToArray();
        var rules = segment.Elements().Where(Is("syntax")).Select(ParseSyntax).ToArray();
        return new X12SegmentDefinition(
            tag,
            Value(segment, "name") ?? tag,
            min,
            max,
            elements,
            rules,
            ParseIntOrNull(Value(segment, "pos")),
            Value(segment, "end_tag"));
    }

    private static X12ElementDefinition ParseElement(
        XElement element,
        IReadOnlyDictionary<string, X12DataElementMetadata>? dataElements)
    {
        var xid = Attribute(element, "xid");
        var dataElementId = Value(element, "data_ele");
        X12DataElementMetadata? metadata = null;
        dataElements?.TryGetValue(dataElementId ?? string.Empty, out metadata);
        var position = ParsePosition(xid, Value(element, "seq"))
            ?? throw new FormatException($"Element {xid ?? "(unknown)"} requires a sequence.");
        var usage = Value(element, "usage");
        var dataType = metadata?.DataType ??
            ParseDataType(Value(element, "data_type") ?? Attribute(element, "data_type"));
        var codes = element.Element(element.Name.Namespace + "valid_codes")?
            .Elements().Where(Is("code")).Select(static code => code.Value).ToArray();
        var components = element.Elements()
            .Where(Is("element"))
            .Select(component => ParseElement(component, dataElements))
            .OrderBy(static component => component.Position)
            .ToArray();
        var validCodes = element.Elements().FirstOrDefault(Is("valid_codes"));
        var external = validCodes?.Attribute("external")?.Value ?? Value(element, "external");
        var pattern = Value(element, "regex");
        if (!string.IsNullOrEmpty(pattern))
        {
            try
            {
                _ = new Regex(pattern, RegexOptions.Singleline, TimeSpan.FromSeconds(1));
            }
            catch (ArgumentException exception)
            {
                throw new FormatException(
                    $"Element {xid ?? "(unknown)"} has an invalid regular expression.",
                    exception);
            }
        }

        var syntaxRules = element.Elements().Where(Is("syntax")).Select(ParseSyntax).ToArray();
        return new X12ElementDefinition(
            position,
            Value(element, "name") ?? metadata?.Name ?? xid ?? $"Element {position}",
            string.Equals(usage, "R", StringComparison.Ordinal),
            ParseInt(Value(element, "min_len"), metadata?.MinLength ?? 0),
            ParseInt(Value(element, "max_len"), metadata?.MaxLength ?? int.MaxValue),
            dataType,
            AllowedValues: codes,
            MaxRepetitions: ParseMaximum(Value(element, "repeat"), 1),
            Components: components,
            ExternalCodeList: external,
            Identifier: xid,
            DataElementId: dataElementId,
            ReferenceDesignator: Value(element, "refdes") ?? xid,
            Pattern: pattern,
            SyntaxRules: syntaxRules,
            Prohibited: string.Equals(usage, "N", StringComparison.Ordinal));
    }

    private static X12LoopDefinition? FindTransactionLoop(
        IReadOnlyList<X12LoopDefinition> loops)
    {
        foreach (var loop in loops)
        {
            if (string.Equals(loop.StartTag, "ST", StringComparison.Ordinal))
            {
                return loop;
            }

            var nested = FindTransactionLoop(loop.Loops ?? []);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }

    private static (int Position, int? ComponentPosition, IReadOnlyList<string> Values)? FindQualifier(
        X12SegmentDefinition? segment)
    {
        if (segment?.Elements is not { Count: > 0 } elements)
        {
            return null;
        }

        var first = elements[0];
        if (first.Required &&
            first.DataType == X12DataType.Identifier &&
            first.AllowedValues is { Count: > 0 } firstCodes)
        {
            return (first.Position, null, firstCodes);
        }

        if (segment.Tag == "ENT" &&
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

        if (segment.Tag == "HL" &&
            elements.Count > 2 &&
            elements[2].AllowedValues is { Count: > 0 } hlCodes)
        {
            return (elements[2].Position, null, hlCodes);
        }

        return null;
    }

    private static X12DataType ParseDataType(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return X12DataType.String;
        }

        return value.Trim().ToUpperInvariant() switch
        {
            "ID" => X12DataType.Identifier,
            "AN" => X12DataType.String,
            "R" => X12DataType.Decimal,
            "DT" => X12DataType.Date,
            "D6" => X12DataType.Date6,
            "D8" => X12DataType.Date8,
            "RD8" => X12DataType.DateRange8,
            "TM" => X12DataType.Time,
            "B" => X12DataType.Binary,
            var numeric when numeric.StartsWith('N') => X12DataType.Numeric,
            _ => X12DataType.String,
        };
    }

    private static X12SyntaxRule ParseSyntax(XElement syntax)
    {
        var value = syntax.Value.Trim();
        if (value.Length < 3)
        {
            throw new FormatException($"Invalid syntax rule '{value}'.");
        }

        var type = value[0] switch
        {
            'P' => X12SyntaxRuleType.Paired,
            'R' => X12SyntaxRuleType.Required,
            'E' => X12SyntaxRuleType.Exclusion,
            'C' => X12SyntaxRuleType.Conditional,
            'L' => X12SyntaxRuleType.ListConditional,
            _ => throw new FormatException($"Unknown syntax rule '{value}'."),
        };
        var positions = Enumerable.Range(1, (value.Length - 1) / 2)
            .Select(index => int.Parse(value.AsSpan((index * 2) - 1, 2), CultureInfo.InvariantCulture))
            .ToArray();
        return new X12SyntaxRule(type, positions);
    }

    private static (int Minimum, int Maximum) Occurrences(string? usage, string? maximum)
    {
        if (string.Equals(usage, "N", StringComparison.Ordinal))
        {
            return (0, 0);
        }

        return (
            string.Equals(usage, "R", StringComparison.Ordinal) ? 1 : 0,
            ParseMaximum(maximum, 1));
    }

    private static int ParseMaximum(string? value, int fallback) =>
        value switch
        {
            null or "" => fallback,
            ">1" => int.MaxValue,
            _ when int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var result) => result,
            _ => fallback,
        };

    private static int ParseInt(string? value, int fallback) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var result) ? result : fallback;

    private static int? ParseIntOrNull(string? value) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var result)
            ? result
            : null;

    private static int? ParsePosition(string? xid, string? sequence)
    {
        if (int.TryParse(sequence, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }

        if (xid is { Length: >= 4 } &&
            int.TryParse(xid.AsSpan(xid.Length - 2), NumberStyles.None, CultureInfo.InvariantCulture, out parsed))
        {
            return parsed;
        }

        return null;
    }

    private static string? Attribute(XElement element, string name) =>
        (string?)element.Attribute(name);

    private static string? Value(XElement element, string name) =>
        Attribute(element, name) ?? element.Elements().FirstOrDefault(Is(name))?.Value.Trim();

    private static X12LoopKind ParseLoopKind(string? value) =>
        value?.Trim().ToLowerInvariant() switch
        {
            "wrapper" => X12LoopKind.Wrapper,
            "explicit" => X12LoopKind.Explicit,
            _ => X12LoopKind.Standard,
        };

    private static Func<XElement, bool> Is(string localName) =>
        element => element.Name.LocalName == localName;
}

public sealed record X12DataElementMetadata(
    string Identifier,
    string Name,
    X12DataType DataType,
    int MinLength,
    int MaxLength);

public static class X12LegacyDataElementCatalog
{
    public static async Task<IReadOnlyDictionary<string, X12DataElementMetadata>> LoadAsync(
        Stream stream,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var xml = await XDocument.LoadAsync(stream, LoadOptions.None, cancellationToken).ConfigureAwait(false);
        var entries = xml.Descendants()
            .Where(static element => element.Name.LocalName == "data_ele")
            .Select(element =>
            {
                var identifier = element.Attribute("ele_num")?.Value
                    ?? throw new FormatException("A data element entry requires ele_num.");
                return new X12DataElementMetadata(
                    identifier,
                    element.Attribute("name")?.Value ?? identifier,
                    ParseCatalogDataType(element.Attribute("data_type")?.Value),
                    ParseCatalogInt(element.Attribute("min_len")?.Value, 0),
                    ParseCatalogInt(element.Attribute("max_len")?.Value, int.MaxValue));
            })
            .ToArray();
        var result = new Dictionary<string, X12DataElementMetadata>(StringComparer.Ordinal);
        foreach (var group in entries.GroupBy(static entry => entry.Identifier, StringComparer.Ordinal))
        {
            var first = group.First();
            if (group.Any(entry => entry != first))
            {
                throw new FormatException(
                    $"Data element {group.Key} has conflicting definitions.");
            }

            result.Add(group.Key, first);
        }

        return result;
    }

    private static X12DataType ParseCatalogDataType(string? value) =>
        value?.ToUpperInvariant() switch
        {
            "ID" => X12DataType.Identifier,
            "AN" => X12DataType.String,
            "R" => X12DataType.Decimal,
            "DT" => X12DataType.Date,
            "D6" => X12DataType.Date6,
            "D8" => X12DataType.Date8,
            "RD8" => X12DataType.DateRange8,
            "TM" => X12DataType.Time,
            "B" => X12DataType.Binary,
            var numeric when numeric?.StartsWith('N') == true => X12DataType.Numeric,
            _ => X12DataType.String,
        };

    private static int ParseCatalogInt(string? value, int fallback) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var result)
            ? result
            : fallback;
}

public sealed record X12LegacyMapIndexEntry(
    string InterchangeVersion,
    string GroupVersion,
    string FunctionalIdentifier,
    string? TransactionPurpose,
    string FileName);

public static class X12LegacyMapIndex
{
    public static async Task<IReadOnlyList<X12LegacyMapIndexEntry>> LoadAsync(
        Stream stream,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var xml = await XDocument.LoadAsync(stream, LoadOptions.None, cancellationToken).ConfigureAwait(false);
        var root = xml.Root is { Name.LocalName: "maps" } maps
            ? maps
            : throw new FormatException("A pyx12 maps index root is required.");
        var entries = root.Descendants()
            .Where(element => element.Name.LocalName == "map")
            .Select(map => new X12LegacyMapIndexEntry(
                map.Ancestors().FirstOrDefault(ancestor => ancestor.Attribute("icvn") is not null)?
                    .Attribute("icvn")?.Value ?? string.Empty,
                map.Attribute("vriic")?.Value ?? string.Empty,
                map.Attribute("fic")?.Value ?? string.Empty,
                map.Attribute("tspc")?.Value,
                map.Value.Trim()))
            .ToArray();
        if (entries.Any(static entry => string.IsNullOrWhiteSpace(entry.FileName)))
        {
            throw new FormatException("Every pyx12 map index entry must name a map file.");
        }

        return entries;
    }
}

/// <summary>
/// Reads a caller-owned pyx12 map directory into NetX12's neutral schema model.
/// </summary>
public sealed class X12LegacyMapDirectoryReader(
    string directory,
    string indexFileName = "maps.xml") : IX12SchemaReader
{
    public async ValueTask<IReadOnlyList<X12SchemaRegistration>> ReadAsync(
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        var root = Path.GetFullPath(directory);
        var indexPath = ResolvePath(root, indexFileName);
        await using var indexStream = File.OpenRead(indexPath);
        var entries = await X12LegacyMapIndex.LoadAsync(indexStream, cancellationToken).ConfigureAwait(false);
        IReadOnlyDictionary<string, X12DataElementMetadata>? dataElements = null;
        var dataElementPath = ResolvePath(root, "dataele.xml");
        if (File.Exists(dataElementPath))
        {
            await using var dataElementStream = File.OpenRead(dataElementPath);
            dataElements = await X12LegacyDataElementCatalog.LoadAsync(
                dataElementStream,
                cancellationToken).ConfigureAwait(false);
        }

        var registrations = new List<X12SchemaRegistration>(entries.Count);
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await using var mapStream = File.OpenRead(ResolvePath(root, entry.FileName));
            var schema = await X12LegacyMapLoader.LoadAsync(
                mapStream,
                entry.GroupVersion,
                dataElements,
                cancellationToken).ConfigureAwait(false);
            registrations.Add(new X12SchemaRegistration(
                schema,
                entry.InterchangeVersion,
                entry.GroupVersion,
                entry.FunctionalIdentifier,
                entry.TransactionPurpose));
        }

        return registrations;
    }

    private static string ResolvePath(string root, string relativePath)
    {
        var normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var path = Path.GetFullPath(Path.Combine(normalizedRoot, relativePath));
        var prefix = normalizedRoot + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (!path.StartsWith(prefix, comparison))
        {
            throw new FormatException($"Map path '{relativePath}' resolves outside the map directory.");
        }

        RejectFileSystemLinks(normalizedRoot, path, relativePath);
        return path;
    }

    private static void RejectFileSystemLinks(string root, string path, string relativePath)
    {
        RejectFileSystemLink(root, relativePath);
        var relative = Path.GetRelativePath(root, path);
        var current = root;
        foreach (var component in relative.Split(
                     [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, component);
            RejectFileSystemLink(current, relativePath);
        }
    }

    private static void RejectFileSystemLink(string path, string relativePath)
    {
        if ((!File.Exists(path) && !Directory.Exists(path)) ||
            (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0)
        {
            return;
        }

        throw new FormatException(
            $"Map path '{relativePath}' contains a symbolic link or junction.");
    }
}

public sealed class X12LegacyMapDirectoryProvider : IX12SchemaProvider
{
    private readonly X12SchemaReaderProvider provider;

    private X12LegacyMapDirectoryProvider(X12SchemaReaderProvider provider)
    {
        this.provider = provider;
    }

    public static async Task<X12LegacyMapDirectoryProvider> LoadAsync(
        string directory,
        string indexFileName = "maps.xml",
        CancellationToken cancellationToken = default)
    {
        var reader = new X12LegacyMapDirectoryReader(directory, indexFileName);
        var provider = await X12SchemaReaderProvider.LoadAsync(
            reader,
            cancellationToken).ConfigureAwait(false);
        return new X12LegacyMapDirectoryProvider(provider);
    }

    public ValueTask<X12TransactionSchema?> GetSchemaAsync(
        string transactionSetIdentifier,
        string? version,
        CancellationToken cancellationToken = default) =>
        provider.GetSchemaAsync(transactionSetIdentifier, version, cancellationToken);

    public ValueTask<X12TransactionSchema?> GetSchemaAsync(
        X12SchemaSelection selection,
        CancellationToken cancellationToken = default) =>
        provider.GetSchemaAsync(selection, cancellationToken);
}
