using NetX12.Diagnostics;
using NetX12.Healthcare.Dental;
using NetX12.Model;
using NetX12.Parsing;
using NetX12.Writing;

namespace NetX12.Tests;

public sealed class DentalCapabilityTests
{
    [Fact]
    public async Task DetectsAndProjectsSynthetic837DentalClaims()
    {
        var document = await ParseFixtureAsync();
        var group = document.Interchanges[0].Groups[0];
        var transaction = group.Transactions[0];

        Assert.True(X12DentalProfile.IsMatch(group, transaction));
        var projection = X12DentalProjector.Project(document);
        Assert.Empty(projection.Diagnostics);
        var dentalTransaction = Assert.Single(projection.Transactions);
        var claim = Assert.Single(dentalTransaction.Claims);
        Assert.Equal("DENTAL-1", claim.PatientControlNumber);
        Assert.Equal("125.50", claim.TotalChargeAmount);
        Assert.Equal("11", claim.FacilityCode);
        Assert.Equal("B", claim.FacilityQualifier);
        Assert.Equal("1", claim.ClaimFrequencyCode);
        var subscriber = Assert.Single(claim.Parties);
        Assert.Equal("IL", subscriber.EntityIdentifier);
        Assert.Equal("DOE", subscriber.Name);
        Assert.Equal("98101", subscriber.PostalCode);
        Assert.Equal(2, claim.ServiceLines.Count);
        Assert.Equal("D0001", claim.ServiceLines[0].ProcedureCode);
        Assert.Equal("3", claim.ServiceLines[0].ToothNumber);
        Assert.Equal(["M", "O"], claim.ServiceLines[1].ToothSurfaces);
    }

    [Fact]
    public async Task DentalProjectionMutationsRoundTripThroughTheGenericModel()
    {
        var document = await ParseFixtureAsync();
        var projection = X12DentalProjector.Project(document);
        var claim = projection.Transactions[0].Claims[0];
        claim.TotalChargeAmount = "130.00";
        claim.ServiceLines[0].ProcedureCode = "D9999";
        claim.ServiceLines[0].ToothNumber = "4";

        using var output = new StringWriter();
        await new X12Writer().WriteAsync(document, output);
        var reparsed = await new X12Parser().ParseAsync(
            new StringReader(output.ToString()),
            document.Delimiters);
        var roundTripped = X12DentalProjector.Project(reparsed).Transactions[0].Claims[0];

        Assert.Equal("130.00", roundTripped.TotalChargeAmount);
        Assert.Equal("D9999", roundTripped.ServiceLines[0].ProcedureCode);
        Assert.Equal("4", roundTripped.ServiceLines[0].ToothNumber);
    }

    [Fact]
    public async Task ReportsSyntheticDentalStructuralErrors()
    {
        var document = await ParseFixtureAsync();
        var transaction = document.Interchanges[0].Groups[0].Transactions[0];
        transaction.Select("CLM").Single().SetElement(2, "invalid");
        transaction.Select("SV3").First().SetComponent(1, 2, string.Empty, transaction.Delimiters);
        transaction.Select("TOO").First().SetElement(2, string.Empty);

        var diagnostics = X12DentalValidator.Validate(transaction);

        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == "NX4003");
        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == "NX4005");
        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == "NX4007");
    }

    [Fact]
    public async Task DoesNotClassifyAGeneric837WithoutDentalEvidence()
    {
        var document = await ParseFixtureAsync();
        var group = document.Interchanges[0].Groups[0];
        var transaction = group.Transactions[0];
        transaction.Segments[0].SetElement(3, "GENERIC");
        transaction.Segments.RemoveAll(static segment => segment.Tag is "SV3" or "TOO");

        Assert.False(X12DentalProfile.IsMatch(group, transaction));
        var projection = X12DentalProjector.Project(document);
        Assert.Empty(projection.Transactions);
        Assert.Contains(projection.Diagnostics, diagnostic => diagnostic.Code == "NX4000");
    }

    [Fact]
    public async Task ReportsAServiceLineWithoutSv3()
    {
        var document = await ParseFixtureAsync();
        var transaction = document.Interchanges[0].Groups[0].Transactions[0];
        transaction.Segments.Remove(transaction.Select("SV3").First());

        var diagnostics = X12DentalValidator.Validate(transaction);

        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == "NX4004");
    }

    [Fact]
    public async Task KeepsServiceLineValidationWithinClaimBoundaries()
    {
        var document = await ParseFixtureAsync();
        var transaction = document.Interchanges[0].Groups[0].Transactions[0];
        transaction.Segments.RemoveAll(static segment => segment.Tag == "SV3");
        var seIndex = transaction.Segments.FindIndex(static segment => segment.Tag == "SE");
        transaction.Segments.InsertRange(
            seIndex,
            [
                new X12Segment(
                    "CLM",
                    [new X12Element("DENTAL-2"), new X12Element("25.00")],
                    default(X12SourceLocation)),
                new X12Segment(
                    "SV3",
                    [new X12Element("AD:D0003"), new X12Element("25.00")],
                    default(X12SourceLocation)),
            ]);

        var diagnostics = X12DentalValidator.Validate(transaction);

        Assert.Equal(2, diagnostics.Count(static diagnostic => diagnostic.Code == "NX4004"));
    }

    [Fact]
    public async Task KeepsSubscriberLoopsOutOfThePrecedingClaim()
    {
        var document = await ParseFixtureAsync();
        var transaction = document.Interchanges[0].Groups[0].Transactions[0];
        var seIndex = transaction.Segments.FindIndex(static segment => segment.Tag == "SE");
        transaction.Segments.InsertRange(
            seIndex,
            [
                Segment("HL", "3", "1", "22", "0"),
                Segment("NM1", "IL", "1", "SECOND", "MEMBER", string.Empty, string.Empty, string.Empty, "MI", "MEMBER2"),
                Segment("REF", "SY", "SECOND-ID"),
                Segment("DTP", "291", "D8", "20260201"),
                Segment("CLM", "DENTAL-2", "25.00"),
                Segment("LX", "1"),
                Segment("SV3", "AD:D0003", "25.00"),
            ]);

        var projection = X12DentalProjector.Project(document);
        var claims = Assert.Single(projection.Transactions).Claims;

        Assert.Equal(2, claims.Count);
        Assert.DoesNotContain(
            claims[0].Parties,
            party => string.Equals(party.Identifier, "MEMBER2", StringComparison.Ordinal));
        Assert.DoesNotContain(
            claims[0].References.Concat(claims[0].ServiceLines.SelectMany(static line => line.References)),
            reference => string.Equals(reference.Value, "SECOND-ID", StringComparison.Ordinal));
        Assert.DoesNotContain(
            claims[0].Dates.Concat(claims[0].ServiceLines.SelectMany(static line => line.Dates)),
            date => string.Equals(date.Value, "20260201", StringComparison.Ordinal));
    }

    private static string FixturePath =>
        Path.Combine(AppContext.BaseDirectory, "fixtures", "dental-837d.x12");

    private static async Task<NetX12.Model.X12Document> ParseFixtureAsync()
    {
        await using var input = File.OpenRead(FixturePath);
        return await new X12Parser().ParseAsync(input);
    }

    private static X12Segment Segment(string tag, params string[] elements) =>
        new(tag, elements.Select(static value => new X12Element(value)), default);
}
