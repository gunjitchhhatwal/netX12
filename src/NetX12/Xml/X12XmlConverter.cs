using System.Xml;
using System.Xml.Linq;
using NetX12.Diagnostics;
using NetX12.Model;
using NetX12.Syntax;

namespace NetX12.Xml;

public static class X12XmlConverter
{
    public static XDocument ToXml(X12Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return new XDocument(
            new XElement(
                "X12Document",
                new XAttribute(XNamespace.Xml + "space", "preserve"),
                new XAttribute("elementSeparator", document.Delimiters.ElementSeparator),
                new XAttribute("componentSeparator", document.Delimiters.ComponentSeparator),
                new XAttribute("segmentTerminator", document.Delimiters.SegmentTerminator),
                document.Delimiters.RepetitionSeparator is { } repetitionSeparator
                    ? new XAttribute("repetitionSeparator", repetitionSeparator)
                    : null,
                document.Segments().Select(ToXml)));
    }

    public static X12Document FromXml(XDocument xml)
    {
        ArgumentNullException.ThrowIfNull(xml);
        var root = xml.Root ?? throw new XmlException("X12Document root is required.");
        if (root.Name != "X12Document")
        {
            throw new XmlException("X12Document root is required.");
        }

        var delimiters = new X12Delimiters(
            ReadSeparator(root, "elementSeparator"),
            ReadSeparator(root, "componentSeparator"),
            ReadSeparator(root, "segmentTerminator"),
            ReadOptionalSeparator(root, "repetitionSeparator"));
        var document = new X12Document(delimiters);
        X12Interchange? interchange = null;
        X12FunctionalGroup? group = null;
        X12TransactionSet? transaction = null;

        foreach (var element in root.Elements("Segment"))
        {
            var tag = (string?)element.Attribute("id") ?? throw new XmlException("Segment id is required.");
            var index = (int?)element.Attribute("index") ?? 0;
            var segment = new X12Segment(
                tag,
                element.Elements("Element").Select(value => new X12Element(value.Value)),
                new X12SourceLocation(0, index));
            switch (tag)
            {
                case "ISA":
                    interchange = new X12Interchange { Header = segment };
                    document.Interchanges.Add(interchange);
                    group = null;
                    transaction = null;
                    break;
                case "GS":
                    interchange ??= AddInterchange(document);
                    group = new X12FunctionalGroup { Header = segment };
                    interchange.Groups.Add(group);
                    transaction = null;
                    break;
                case "TA1":
                    interchange ??= AddInterchange(document);
                    interchange.ControlSegments.Add(segment);
                    break;
                case "ST":
                    interchange ??= AddInterchange(document);
                    group ??= AddGroup(interchange);
                    transaction = new X12TransactionSet(delimiters);
                    transaction.Segments.Add(segment);
                    group.Transactions.Add(transaction);
                    break;
                case "SE":
                    transaction?.Segments.Add(segment);
                    transaction = null;
                    break;
                case "GE":
                    if (group is not null)
                    {
                        group.Trailer = segment;
                    }

                    group = null;
                    transaction = null;
                    break;
                case "IEA":
                    if (interchange is not null)
                    {
                        interchange.Trailer = segment;
                    }

                    interchange = null;
                    group = null;
                    transaction = null;
                    break;
                default: transaction?.Segments.Add(segment); break;
            }
        }

        return document;
    }

    private static XElement ToXml(X12Segment segment) =>
        new(
            "Segment",
            new XAttribute("id", segment.Tag),
            new XAttribute("index", segment.Location.SegmentIndex),
            segment.Elements.Select((element, index) =>
                new XElement("Element", new XAttribute("position", index + 1), element.Value)));

    private static char ReadSeparator(XElement root, string name)
    {
        var value = (string?)root.Attribute(name);
        return value is { Length: 1 } ? value[0] : throw new XmlException($"{name} must be one character.");
    }

    private static char? ReadOptionalSeparator(XElement root, string name)
    {
        var value = (string?)root.Attribute(name);
        return value is null
            ? null
            : value.Length == 1
                ? value[0]
                : throw new XmlException($"{name} must be one character.");
    }

    private static X12Interchange AddInterchange(X12Document document)
    {
        var interchange = new X12Interchange();
        document.Interchanges.Add(interchange);
        return interchange;
    }

    private static X12FunctionalGroup AddGroup(X12Interchange interchange)
    {
        var group = new X12FunctionalGroup();
        interchange.Groups.Add(group);
        return group;
    }
}
