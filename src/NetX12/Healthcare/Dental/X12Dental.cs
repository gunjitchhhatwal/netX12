using System.Globalization;
using NetX12.Diagnostics;
using NetX12.Model;
using NetX12.Validation;

namespace NetX12.Healthcare.Dental;

public sealed record X12DentalDate(string? Qualifier, string? Format, string? Value);

public sealed record X12DentalReference(string? Qualifier, string? Value);

public sealed record X12DentalParty(
    string? EntityIdentifier,
    string? EntityType,
    string? Name,
    string? FirstName,
    string? MiddleName,
    string? Prefix,
    string? Suffix,
    string? IdentifierQualifier,
    string? Identifier,
    IReadOnlyList<string> AddressLines,
    string? City,
    string? State,
    string? PostalCode,
    string? CountryCode);

public sealed class X12DentalServiceLine
{
    private readonly X12Segment lx;
    private readonly X12Segment? sv3;
    private readonly X12Segment? too;

    internal X12DentalServiceLine(
        X12Segment lx,
        X12Segment? sv3,
        X12Segment? too,
        IReadOnlyList<X12DentalDate> dates,
        IReadOnlyList<X12DentalReference> references,
        NetX12.Syntax.X12Delimiters delimiters)
    {
        this.lx = lx;
        this.sv3 = sv3;
        this.too = too;
        Dates = dates;
        References = references;
        Delimiters = delimiters;
    }

    private NetX12.Syntax.X12Delimiters Delimiters { get; }

    public string? SequenceNumber
    {
        get => lx.Element(1);
        set => lx.SetElement(1, value);
    }

    public string? ProcedureQualifier
    {
        get => sv3?.Component(1, 1, Delimiters);
        set => RequireSv3().SetComponent(1, 1, value, Delimiters);
    }

    public string? ProcedureCode
    {
        get => sv3?.Component(1, 2, Delimiters);
        set => RequireSv3().SetComponent(1, 2, value, Delimiters);
    }

    public string? ChargeAmount
    {
        get => sv3?.Element(2);
        set => RequireSv3().SetElement(2, value);
    }

    public string? PlaceOfService
    {
        get => sv3?.Element(3);
        set => RequireSv3().SetElement(3, value);
    }

    public string? OralCavityDesignation
    {
        get => sv3?.Element(4);
        set => RequireSv3().SetElement(4, value);
    }

    public string? Quantity
    {
        get => sv3?.Element(5);
        set => RequireSv3().SetElement(5, value);
    }

    public string? ToothCodeListQualifier
    {
        get => too?.Element(1);
        set => RequireToo().SetElement(1, value);
    }

    public string? ToothNumber
    {
        get => too?.Element(2);
        set => RequireToo().SetElement(2, value);
    }

    public IReadOnlyList<string> ToothSurfaces =>
        (too?.Element(3) ?? string.Empty)
            .Split(Delimiters.ComponentSeparator, StringSplitOptions.RemoveEmptyEntries);

    public IReadOnlyList<X12DentalDate> Dates { get; }

    public IReadOnlyList<X12DentalReference> References { get; }

    private X12Segment RequireSv3() =>
        sv3 ?? throw new InvalidOperationException("The dental service line does not contain an SV3 segment.");

    private X12Segment RequireToo() =>
        too ?? throw new InvalidOperationException("The dental service line does not contain a TOO segment.");
}

public sealed class X12DentalClaim
{
    private readonly X12Segment clm;

    internal X12DentalClaim(
        X12Segment clm,
        IReadOnlyList<X12DentalParty> parties,
        IReadOnlyList<X12DentalDate> dates,
        IReadOnlyList<X12DentalReference> references,
        IReadOnlyList<X12DentalServiceLine> serviceLines,
        NetX12.Syntax.X12Delimiters delimiters)
    {
        this.clm = clm;
        Parties = parties;
        Dates = dates;
        References = references;
        ServiceLines = serviceLines;
        Delimiters = delimiters;
    }

    private NetX12.Syntax.X12Delimiters Delimiters { get; }

    public string? PatientControlNumber
    {
        get => clm.Element(1);
        set => clm.SetElement(1, value);
    }

    public string? TotalChargeAmount
    {
        get => clm.Element(2);
        set => clm.SetElement(2, value);
    }

    public string? FacilityCode
    {
        get => clm.Component(5, 1, Delimiters);
        set => clm.SetComponent(5, 1, value, Delimiters);
    }

    public string? FacilityQualifier
    {
        get => clm.Component(5, 2, Delimiters);
        set => clm.SetComponent(5, 2, value, Delimiters);
    }

    public string? ClaimFrequencyCode
    {
        get => clm.Component(5, 3, Delimiters);
        set => clm.SetComponent(5, 3, value, Delimiters);
    }

    public IReadOnlyList<X12DentalParty> Parties { get; }

    public IReadOnlyList<X12DentalDate> Dates { get; }

    public IReadOnlyList<X12DentalReference> References { get; }

    public IReadOnlyList<X12DentalServiceLine> ServiceLines { get; }
}

public sealed record X12DentalTransaction(
    string? ControlNumber,
    string? ImplementationReference,
    IReadOnlyList<X12DentalClaim> Claims);

public sealed record X12DentalProjection(
    IReadOnlyList<X12DentalTransaction> Transactions,
    IReadOnlyList<X12Diagnostic> Diagnostics);

public static class X12DentalProfile
{
    public const string Name = "837D";

    public static bool IsMatch(X12FunctionalGroup group, X12TransactionSet transaction)
    {
        ArgumentNullException.ThrowIfNull(group);
        ArgumentNullException.ThrowIfNull(transaction);
        if (!string.Equals(transaction.Identifier, "837", StringComparison.Ordinal) ||
            !string.Equals(group.FunctionalIdentifier, "HC", StringComparison.Ordinal))
        {
            return false;
        }

        var implementationReference = transaction.Segments.FirstOrDefault()?.Element(3);
        return implementationReference?.Contains(Name, StringComparison.OrdinalIgnoreCase) == true ||
            transaction.Segments.Any(static segment => segment.Tag is "SV3" or "TOO");
    }
}

public static class X12DentalProjector
{
    public static X12DentalProjection Project(X12Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var transactions = new List<X12DentalTransaction>();
        var diagnostics = new List<X12Diagnostic>();
        foreach (var group in document.Interchanges.SelectMany(static interchange => interchange.Groups))
        {
            foreach (var transaction in group.Transactions)
            {
                if (!X12DentalProfile.IsMatch(group, transaction))
                {
                    continue;
                }

                diagnostics.AddRange(X12DentalValidator.Validate(transaction));
                transactions.Add(Project(transaction));
            }
        }

        if (transactions.Count == 0)
        {
            diagnostics.Add(new X12Diagnostic(
                "NX4000",
                "No dental 837 transaction was detected.",
                X12DiagnosticSeverity.Warning,
                default));
        }

        return new X12DentalProjection(transactions, diagnostics);
    }

    public static X12DentalTransaction Project(X12TransactionSet transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        var claims = new List<X12DentalClaim>();
        var segments = transaction.Segments;
        for (var claimIndex = 0; claimIndex < segments.Count; claimIndex++)
        {
            if (segments[claimIndex].Tag != "CLM")
            {
                continue;
            }

            var end = FindNext(segments, claimIndex + 1, "HL", "CLM", "SE");
            claims.Add(ProjectClaim(transaction, claimIndex, end < 0 ? segments.Count : end));
        }

        return new X12DentalTransaction(
            transaction.ControlNumber,
            transaction.Segments.FirstOrDefault()?.Element(3),
            claims);
    }

    private static X12DentalClaim ProjectClaim(
        X12TransactionSet transaction,
        int start,
        int end)
    {
        var segments = transaction.Segments;
        var parties = new List<X12DentalParty>();
        var dates = new List<X12DentalDate>();
        var references = new List<X12DentalReference>();
        var serviceLines = new List<X12DentalServiceLine>();
        for (var index = start + 1; index < end;)
        {
            var segment = segments[index];
            if (segment.Tag == "LX")
            {
                var next = FindNext(segments, index + 1, "LX", "HL", "CLM", "SE");
                serviceLines.Add(ProjectServiceLine(
                    transaction,
                    index,
                    next < 0 || next > end ? end : next));
                index = next < 0 || next > end ? end : next;
                continue;
            }

            if (segment.Tag == "NM1")
            {
                parties.Add(ProjectParty(segments, index, end));
            }
            else if (segment.Tag == "DTP")
            {
                dates.Add(ProjectDate(segment));
            }
            else if (segment.Tag == "REF")
            {
                references.Add(ProjectReference(segment));
            }

            index++;
        }

        return new X12DentalClaim(
            segments[start],
            parties,
            dates,
            references,
            serviceLines,
            transaction.Delimiters);
    }

    private static X12DentalServiceLine ProjectServiceLine(
        X12TransactionSet transaction,
        int start,
        int end)
    {
        var slice = transaction.Segments.Skip(start + 1).Take(end - start - 1).ToArray();
        return new X12DentalServiceLine(
            transaction.Segments[start],
            slice.FirstOrDefault(static segment => segment.Tag == "SV3"),
            slice.FirstOrDefault(static segment => segment.Tag == "TOO"),
            slice.Where(static segment => segment.Tag == "DTP").Select(ProjectDate).ToArray(),
            slice.Where(static segment => segment.Tag == "REF").Select(ProjectReference).ToArray(),
            transaction.Delimiters);
    }

    private static X12DentalParty ProjectParty(
        IReadOnlyList<X12Segment> segments,
        int index,
        int end)
    {
        var nm1 = segments[index];
        var addressLines = new List<string>();
        string? city = null;
        string? state = null;
        string? postalCode = null;
        string? countryCode = null;
        for (var followingIndex = index + 1; followingIndex < end; followingIndex++)
        {
            var following = segments[followingIndex];
            if (following.Tag is "NM1" or "LX" or "HL" or "CLM" or "SE")
            {
                break;
            }

            if (following.Tag == "N3")
            {
                addressLines.AddRange(
                    following.Elements.Select(static element => element.Value)
                        .Where(static value => value.Length > 0));
            }
            else if (following.Tag == "N4")
            {
                city = following.Element(1);
                state = following.Element(2);
                postalCode = following.Element(3);
                countryCode = following.Element(4);
            }
        }

        return new X12DentalParty(
            nm1.Element(1),
            nm1.Element(2),
            nm1.Element(3),
            nm1.Element(4),
            nm1.Element(5),
            nm1.Element(6),
            nm1.Element(7),
            nm1.Element(8),
            nm1.Element(9),
            addressLines,
            city,
            state,
            postalCode,
            countryCode);
    }

    private static X12DentalDate ProjectDate(X12Segment segment) =>
        new(segment.Element(1), segment.Element(2), segment.Element(3));

    private static X12DentalReference ProjectReference(X12Segment segment) =>
        new(segment.Element(1), segment.Element(2));

    private static int FindNext(
        IReadOnlyList<X12Segment> segments,
        int start,
        params string[] tags)
    {
        for (var index = start; index < segments.Count; index++)
        {
            if (tags.Contains(segments[index].Tag, StringComparer.Ordinal))
            {
                return index;
            }
        }

        return -1;
    }
}

public static class X12DentalValidator
{
    public static IReadOnlyList<X12Diagnostic> Validate(X12TransactionSet transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        var diagnostics = new List<X12Diagnostic>();
        var claims = transaction.Segments.Where(static segment => segment.Tag == "CLM").ToArray();
        if (claims.Length == 0)
        {
            diagnostics.Add(Diagnostic(
                "NX4001",
                "A dental 837 transaction requires at least one CLM segment.",
                transaction.Segments.FirstOrDefault()));
        }

        foreach (var claim in claims)
        {
            if (string.IsNullOrWhiteSpace(claim.Element(1)))
            {
                diagnostics.Add(Diagnostic(
                    "NX4002",
                    "CLM01 patient control number is required for dental projection.",
                    claim,
                    1));
            }

            if (claim.Element(2) is not { } amount ||
                !X12DataTypeValidator.IsValid(amount, Schemas.X12DataType.Decimal))
            {
                diagnostics.Add(Diagnostic(
                    "NX4003",
                    "CLM02 must contain a valid claim charge amount.",
                    claim,
                    2));
            }
        }

        foreach (var serviceLine in SplitServiceLines(transaction.Segments))
        {
            var lx = serviceLine[0];
            var sv3 = serviceLine.FirstOrDefault(static segment => segment.Tag == "SV3");
            if (sv3 is null)
            {
                diagnostics.Add(Diagnostic(
                    "NX4004",
                    "A dental LX service line requires an SV3 segment.",
                    lx));
                continue;
            }

            if (string.IsNullOrWhiteSpace(sv3.Component(1, 2, transaction.Delimiters)))
            {
                diagnostics.Add(Diagnostic(
                    "NX4005",
                    "SV301-2 procedure code is required for dental projection.",
                    sv3,
                    1,
                    2));
            }

            if (sv3.Element(2) is not { } lineAmount ||
                !X12DataTypeValidator.IsValid(lineAmount, Schemas.X12DataType.Decimal))
            {
                diagnostics.Add(Diagnostic(
                    "NX4006",
                    "SV302 must contain a valid service-line charge amount.",
                    sv3,
                    2));
            }

            foreach (var tooth in serviceLine.Where(static segment => segment.Tag == "TOO"))
            {
                if (string.IsNullOrWhiteSpace(tooth.Element(2)))
                {
                    diagnostics.Add(Diagnostic(
                        "NX4007",
                        "TOO02 tooth identifier is required when a TOO segment is present.",
                        tooth,
                        2));
                }
            }
        }

        return diagnostics;
    }

    private static IEnumerable<IReadOnlyList<X12Segment>> SplitServiceLines(
        IReadOnlyList<X12Segment> segments)
    {
        List<X12Segment>? current = null;
        foreach (var segment in segments)
        {
            if (segment.Tag == "LX")
            {
                if (current is not null)
                {
                    yield return current;
                }

                current = [segment];
            }
            else if (segment.Tag is "HL" or "CLM" or "SE")
            {
                if (current is not null)
                {
                    yield return current;
                    current = null;
                }
            }
            else
            {
                current?.Add(segment);
            }
        }

        if (current is not null)
        {
            yield return current;
        }
    }

    private static X12Diagnostic Diagnostic(
        string code,
        string message,
        X12Segment? segment,
        int element = 0,
        int component = 0) =>
        new(
            code,
            message,
            X12DiagnosticSeverity.Error,
            (segment?.Location ?? default) with
            {
                ElementIndex = element,
                ComponentIndex = component,
            });
}
