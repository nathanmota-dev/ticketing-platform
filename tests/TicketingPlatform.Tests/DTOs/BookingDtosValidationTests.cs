using System.ComponentModel.DataAnnotations;
using ticketing_platform.DTOs;

namespace TicketingPlatform.Tests.DTOs;

/// <summary>
/// Field rules of the reserve and confirm bodies. Rules that depend on the event and its tickets live in the service.
/// </summary>
public class BookingDtosValidationTests
{
    private static List<ValidationResult> Validate(object request)
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(request, new ValidationContext(request), results, validateAllProperties: true);
        return results;
    }

    private static GeneralAdmissionItem Pista(int quantity, Guid? sectionId = null) =>
        new() { SectionId = sectionId ?? Guid.NewGuid(), Quantity = quantity };

    // ---- CreateBookingRequest ----

    [Fact]
    public void Create_IsValid_WithSeatsAndGeneralAdmission()
    {
        var request = new CreateBookingRequest
        {
            EventId = Guid.NewGuid(),
            TicketIds = [Guid.NewGuid(), Guid.NewGuid()],
            GeneralAdmission = [Pista(3)]
        };

        Assert.Empty(Validate(request));
    }

    [Fact]
    public void Create_IsInvalid_WithoutEvent()
    {
        var error = Assert.Single(Validate(new CreateBookingRequest { TicketIds = [Guid.NewGuid()] }));
        Assert.Contains(nameof(CreateBookingRequest.EventId), error.MemberNames);
    }

    [Fact]
    public void Create_IsInvalid_WithoutTickets()
    {
        var error = Assert.Single(Validate(new CreateBookingRequest { EventId = Guid.NewGuid() }));
        Assert.Contains(nameof(CreateBookingRequest.TicketIds), error.MemberNames);
    }

    [Theory]
    [InlineData(10, true)]
    [InlineData(11, false)]
    public void Create_AllowsAtMostTenTickets_AcrossSeatsAndGeneralAdmission(int total, bool valid)
    {
        var request = new CreateBookingRequest
        {
            EventId = Guid.NewGuid(),
            TicketIds = Enumerable.Range(0, 5).Select(_ => Guid.NewGuid()).ToList(),
            GeneralAdmission = [Pista(total - 5)]
        };

        Assert.Equal(valid, Validate(request).Count == 0);
    }

    [Fact]
    public void Create_IsInvalid_WithRepeatedTicket()
    {
        var id = Guid.NewGuid();
        var error = Assert.Single(Validate(new CreateBookingRequest { EventId = Guid.NewGuid(), TicketIds = [id, id] }));
        Assert.Contains(nameof(CreateBookingRequest.TicketIds), error.MemberNames);
    }

    [Fact]
    public void Create_IsInvalid_WithRepeatedSection()
    {
        var section = Guid.NewGuid();
        var error = Assert.Single(Validate(new CreateBookingRequest
        {
            EventId = Guid.NewGuid(),
            GeneralAdmission = [Pista(1, section), Pista(1, section)]
        }));
        Assert.Contains(nameof(CreateBookingRequest.GeneralAdmission), error.MemberNames);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(11)]
    public void GeneralAdmissionItem_IsInvalid_OutOfRange(int quantity)
    {
        var error = Assert.Single(Validate(Pista(quantity)));
        Assert.Contains(nameof(GeneralAdmissionItem.Quantity), error.MemberNames);
    }

    // ---- PaymentDetailsRequest ----

    [Theory]
    [InlineData("4242424242424242", "Maria Silva", true)]
    [InlineData("4242", "Maria Silva", false)]
    [InlineData("4242424242424242", "", false)]
    public void PaymentDetails_Validation(string card, string holder, bool valid)
    {
        Assert.Equal(valid, Validate(new PaymentDetailsRequest { CardNumber = card, HolderName = holder }).Count == 0);
    }
}
