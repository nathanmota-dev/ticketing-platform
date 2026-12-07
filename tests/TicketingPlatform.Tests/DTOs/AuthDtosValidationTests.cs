using System.ComponentModel.DataAnnotations;
using ticketing_platform.DTOs;

namespace TicketingPlatform.Tests.DTOs;

/// <summary>
/// Public sign-up only accepts the roles a user can pick for themselves.
/// </summary>
public class AuthDtosValidationTests
{
    private static List<ValidationResult> Validate(object request)
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(request, new ValidationContext(request), results, validateAllProperties: true);
        return results;
    }

    private static RegisterRequest Register(string role) => new()
    {
        Name = "Maria",
        Email = "maria@example.com",
        Password = "s3nha-forte",
        Role = role
    };

    [Theory]
    [InlineData("customer")]
    [InlineData("organizer")]
    public void Register_IsValid_ForCustomerAndOrganizer(string role)
    {
        Assert.Empty(Validate(Register(role)));
    }

    [Theory]
    [InlineData("admin")]
    [InlineData("ADMIN")]
    [InlineData("unknown")]
    public void Register_IsInvalid_ForOtherRoles(string role)
    {
        var error = Assert.Single(Validate(Register(role)));
        Assert.Equal([nameof(RegisterRequest.Role)], error.MemberNames);
    }
}
