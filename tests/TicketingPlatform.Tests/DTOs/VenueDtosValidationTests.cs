using System.ComponentModel.DataAnnotations;
using ticketing_platform.DTOs;
using ticketing_platform.Models;

namespace TicketingPlatform.Tests.DTOs;

/// <summary>
/// The rules that depend on the section type live in the DTOs (IValidatableObject), so the API
/// answers them as <c>InvalidParameters</c> with the field name, like any other validation error.
/// </summary>
public class VenueDtosValidationTests
{
    private static List<ValidationResult> Validate(object request)
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(request, new ValidationContext(request), results, validateAllProperties: true);
        return results;
    }

    private static List<VenueRowRequest> Rows(params string[] labels) =>
        labels.Select(l => new VenueRowRequest { Label = l, SeatCount = 10 }).ToList();

    // ---- VenueSectionRequest ----

    [Fact]
    public void Section_IsValid_WhenGeneralAdmissionHasCapacity()
    {
        var request = new VenueSectionRequest { Name = "Pista", Type = VenueSectionType.GeneralAdmission, Capacity = 100 };

        Assert.Empty(Validate(request));
    }

    [Fact]
    public void Section_IsValid_WhenSeatedHasRows()
    {
        var request = new VenueSectionRequest { Name = "Cadeira A", Type = VenueSectionType.Seated, Rows = Rows("A", "B") };

        Assert.Empty(Validate(request));
    }

    [Fact]
    public void Section_IsInvalid_WhenGeneralAdmissionHasNoCapacity()
    {
        var request = new VenueSectionRequest { Name = "Pista", Type = VenueSectionType.GeneralAdmission };

        var error = Assert.Single(Validate(request));
        Assert.Contains(nameof(VenueSectionRequest.Capacity), error.MemberNames);
    }

    [Fact]
    public void Section_IsInvalid_WhenGeneralAdmissionHasRows()
    {
        var request = new VenueSectionRequest
        {
            Name = "Pista",
            Type = VenueSectionType.GeneralAdmission,
            Capacity = 100,
            Rows = Rows("A")
        };

        var error = Assert.Single(Validate(request));
        Assert.Contains(nameof(VenueSectionRequest.Rows), error.MemberNames);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Section_IsInvalid_WhenSeatedHasNoRows(bool emptyList)
    {
        var request = new VenueSectionRequest
        {
            Name = "Cadeira A",
            Type = VenueSectionType.Seated,
            Rows = emptyList ? [] : null
        };

        var error = Assert.Single(Validate(request));
        Assert.Contains(nameof(VenueSectionRequest.Rows), error.MemberNames);
    }

    [Fact]
    public void Section_IsInvalid_WhenSeatedHasCapacity()
    {
        var request = new VenueSectionRequest
        {
            Name = "Cadeira A",
            Type = VenueSectionType.Seated,
            Capacity = 10,
            Rows = Rows("A")
        };

        var error = Assert.Single(Validate(request));
        Assert.Contains(nameof(VenueSectionRequest.Capacity), error.MemberNames);
    }

    [Fact]
    public void Section_IsInvalid_WhenRowLabelsRepeatIgnoringCase()
    {
        var request = new VenueSectionRequest { Name = "Cadeira A", Type = VenueSectionType.Seated, Rows = Rows("A", " a ") };

        var error = Assert.Single(Validate(request));
        Assert.Contains(nameof(VenueSectionRequest.Rows), error.MemberNames);
    }

    [Fact]
    public void Section_IsInvalid_WhenTypeIsMissing()
    {
        var request = new VenueSectionRequest { Name = "Pista", Capacity = 100 };

        var error = Assert.Single(Validate(request));
        Assert.Contains(nameof(VenueSectionRequest.Type), error.MemberNames);
    }

    [Fact]
    public void Section_IsInvalid_WhenItGeneratesTooManySeats()
    {
        var rows = Enumerable.Range(0, 300)
            .Select(i => new VenueRowRequest { Label = $"R{i}", SeatCount = 1000 })
            .ToList();
        var request = new VenueSectionRequest { Name = "Arquibancada", Type = VenueSectionType.Seated, Rows = rows };

        var error = Assert.Single(Validate(request));
        Assert.Contains(nameof(VenueSectionRequest.Rows), error.MemberNames);
    }

    // ---- CreateVenueRequest ----

    [Fact]
    public void Venue_IsInvalid_WhenSectionNamesRepeatIgnoringCase()
    {
        var request = new CreateVenueRequest
        {
            Name = "Allianz Parque",
            Address = "Av. Francisco Matarazzo, 1705",
            City = "São Paulo",
            State = "SP",
            Country = "BR",
            Sections =
            [
                new VenueSectionRequest { Name = "Pista", Type = VenueSectionType.GeneralAdmission, Capacity = 10 },
                new VenueSectionRequest { Name = " PISTA ", Type = VenueSectionType.GeneralAdmission, Capacity = 10 }
            ]
        };

        var error = Assert.Single(Validate(request));
        Assert.Contains(nameof(CreateVenueRequest.Sections), error.MemberNames);
    }

    [Fact]
    public void Venue_IsInvalid_WithoutSections()
    {
        var request = new CreateVenueRequest
        {
            Name = "Allianz Parque",
            Address = "Av. Francisco Matarazzo, 1705",
            City = "São Paulo",
            State = "SP",
            Country = "BR"
        };

        var error = Assert.Single(Validate(request));
        Assert.Contains(nameof(CreateVenueRequest.Sections), error.MemberNames);
    }
}
