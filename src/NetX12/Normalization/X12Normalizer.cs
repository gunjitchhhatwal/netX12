using NetX12.Model;

namespace NetX12.Normalization;

public sealed record X12NormalizationOptions(
    bool TrimElementWhitespace = false,
    bool RemoveTrailingEmptyElements = true,
    bool RepairEnvelopeCounts = true,
    bool RepairControlNumbers = true);

public sealed record X12NormalizationChange(
    string Code,
    string Description,
    string SegmentTag,
    int SegmentIndex);

public sealed class X12Normalizer
{
    public IReadOnlyList<X12NormalizationChange> Normalize(
        X12Document document,
        X12NormalizationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        options ??= new X12NormalizationOptions();
        var changes = new List<X12NormalizationChange>();

        foreach (var segment in document.Segments())
        {
            if (options.TrimElementWhitespace)
            {
                for (var i = 0; i < segment.Elements.Count; i++)
                {
                    var original = segment.Elements[i].Value;
                    var trimmed = original.Trim();
                    if (trimmed != original)
                    {
                        segment.Elements[i].Value = trimmed;
                        changes.Add(Change("NXN001", $"Trimmed {segment.Tag}{i + 1:00}.", segment));
                    }
                }
            }

            if (options.RemoveTrailingEmptyElements)
            {
                var removed = 0;
                while (segment.Elements.Count > 0 && segment.Elements[^1].Value.Length == 0)
                {
                    segment.Elements.RemoveAt(segment.Elements.Count - 1);
                    removed++;
                }

                if (removed > 0)
                {
                    changes.Add(Change("NXN002", $"Removed {removed} trailing empty element(s).", segment));
                }
            }
        }

        foreach (var interchange in document.Interchanges)
        {
            if (interchange.Trailer is not null)
            {
                if (options.RepairEnvelopeCounts)
                {
                    SetIfChanged(
                        interchange.Trailer,
                        1,
                        interchange.Groups.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        "NXN010",
                        "Repaired IEA01 group count.",
                        changes);
                }

                if (options.RepairControlNumbers && interchange.ControlNumber is { } controlNumber)
                {
                    SetIfChanged(
                        interchange.Trailer,
                        2,
                        controlNumber,
                        "NXN011",
                        "Repaired IEA02 control number.",
                        changes);
                }
            }

            foreach (var group in interchange.Groups)
            {
                if (group.Trailer is not null)
                {
                    if (options.RepairEnvelopeCounts)
                    {
                        SetIfChanged(
                            group.Trailer,
                            1,
                            group.Transactions.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                            "NXN020",
                            "Repaired GE01 transaction count.",
                            changes);
                    }

                    if (options.RepairControlNumbers && group.ControlNumber is { } controlNumber)
                    {
                        SetIfChanged(group.Trailer, 2, controlNumber, "NXN021", "Repaired GE02 control number.", changes);
                    }
                }

                foreach (var transaction in group.Transactions)
                {
                    var trailer = transaction.Segments.LastOrDefault(static segment => segment.Tag == "SE");
                    if (trailer is null)
                    {
                        continue;
                    }

                    if (options.RepairEnvelopeCounts)
                    {
                        SetIfChanged(
                            trailer,
                            1,
                            transaction.Segments.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                            "NXN030",
                            "Repaired SE01 segment count.",
                            changes);
                    }

                    if (options.RepairControlNumbers && transaction.ControlNumber is { } controlNumber)
                    {
                        SetIfChanged(trailer, 2, controlNumber, "NXN031", "Repaired SE02 control number.", changes);
                    }
                }
            }
        }

        return changes;
    }

    private static void SetIfChanged(
        X12Segment segment,
        int position,
        string value,
        string code,
        string description,
        List<X12NormalizationChange> changes)
    {
        if (segment.Element(position) == value)
        {
            return;
        }

        segment.SetElement(position, value);
        changes.Add(Change(code, description, segment));
    }

    private static X12NormalizationChange Change(string code, string description, X12Segment segment) =>
        new(code, description, segment.Tag, segment.Location.SegmentIndex);
}
