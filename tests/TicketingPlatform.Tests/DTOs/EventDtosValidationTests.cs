using System.ComponentModel.DataAnnotations;
using ticketing_platform.DTOs;

namespace TicketingPlatform.Tests.DTOs;

/// <summary>
/// The date rules of events live in the DTOs (IValidatableObject), so the API answers them as
/// <c>InvalidParameters</c> with the field name, like any other validation error.
/// </summary>
public class EventDtosValidationTests
{
    private static List<ValidationResult> Validate(object request)
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(request, new ValidationContext(request), results, validateAllProperties: true);
        return results;
    }

    private static readonly DateTimeOffset NextMonth = DateTimeOffset.UtcNow.AddDays(30);

    private static CreateEventRequest CreateRequest(DateTimeOffset? startsAt, DateTimeOffset? endsAt = null) => new()
    {
        Name = "Coldplay",
        Category = "show",
        VenueId = Guid.NewGuid(),
        StartsAt = startsAt,
        EndsAt = endsAt
    };

    // ---- CreateEventRequest / UpdateEventRequest ----

    [Fact]
    public void Create_IsValid_WithFutureStartAndLaterEnd()
    {
        Assert.Empty(Validate(CreateRequest(NextMonth, NextMonth.AddHours(3))));
    }

    [Fact]
    public void Create_IsValid_WithoutEnd()
    {
        Assert.Empty(Validate(CreateRequest(NextMonth)));
    }

    [Fact]
    public void Create_IsInvalid_WhenStartIsInThePast()
    {
        var results = Validate(CreateRequest(DateTimeOffset.UtcNow.AddMinutes(-1)));

        Assert.Contains(results, r => r.MemberNames.Contains("StartsAt"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Create_IsInvalid_WhenEndIsNotAfterStart(int hoursAfterStart)
    {
        var results = Validate(CreateRequest(NextMonth, NextMonth.AddHours(hoursAfterStart)));

        Assert.Contains(results, r => r.MemberNames.Contains("EndsAt"));
    }

    [Fact]
    public void Create_IsInvalid_WhenRequiredFieldsAreMissing()
    {
        var results = Validate(new CreateEventRequest());

        var fields = results.SelectMany(r => r.MemberNames).ToHashSet();
        Assert.Contains(nameof(CreateEventRequest.Name), fields);
        Assert.Contains(nameof(CreateEventRequest.Category), fields);
        Assert.Contains(nameof(CreateEventRequest.VenueId), fields);
        Assert.Contains(nameof(CreateEventRequest.StartsAt), fields);
    }

    [Fact]
    public void Update_IsInvalid_WhenStartIsInThePast()
    {
        var request = new UpdateEventRequest
        {
            Name = "Coldplay",
            Category = "show",
            VenueId = Guid.NewGuid(),
            StartsAt = DateTimeOffset.UtcNow.AddDays(-1)
        };

        Assert.Contains(Validate(request), r => r.MemberNames.Contains("StartsAt"));
    }

    // ---- EventQuery ----

    [Fact]
    public void Query_IsValid_WithOnlyFrom()
    {
        Assert.Empty(Validate(new EventQuery { From = NextMonth }));
    }

    [Fact]
    public void Query_IsInvalid_WhenToIsNotAfterFrom()
    {
        var results = Validate(new EventQuery { From = NextMonth, To = NextMonth });

        Assert.Contains(results, r => r.MemberNames.Contains(nameof(EventQuery.To)));
    }
}
