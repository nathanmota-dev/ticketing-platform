using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ticketing_platform.Controllers;
using ticketing_platform.Services.Security;

namespace TicketingPlatform.Tests.Controllers;

/// <summary>
/// Every route needs a login by default (fallback policy in Program.cs). These tests make sure
/// only the intended routes are public and the admin routes keep their policy.
/// </summary>
public class AuthorizationAttributesTests
{
    private static readonly Type[] Controllers = typeof(ApiControllerBase).Assembly
        .GetTypes()
        .Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract)
        .ToArray();

    private static bool IsAnonymous(Type controller, MethodInfo action) =>
        controller.GetCustomAttribute<AllowAnonymousAttribute>() is not null ||
        action.GetCustomAttribute<AllowAnonymousAttribute>() is not null;

    [Fact]
    public void OnlyHealthRegisterLoginWebhookAndVenueAndEventReadsAndTheSeatStream_ArePublic()
    {
        var anonymous = Controllers
            .SelectMany(c => c
                .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(m => IsAnonymous(c, m))
                .Select(m => $"{c.Name}.{m.Name}"))
            .Order()
            .ToArray();

        Assert.Equal(
            [
                $"{nameof(AuthController)}.{nameof(AuthController.Login)}",
                $"{nameof(AuthController)}.{nameof(AuthController.Register)}",
                $"{nameof(EventsController)}.{nameof(EventsController.GetById)}",
                $"{nameof(EventsController)}.{nameof(EventsController.List)}",
                $"{nameof(HealthController)}.{nameof(HealthController.Get)}",
                $"{nameof(PaymentsController)}.{nameof(PaymentsController.StripeWebhook)}",
                $"{nameof(SeatStreamController)}.{nameof(SeatStreamController.Stream)}",
                $"{nameof(TicketsController)}.{nameof(TicketsController.GetAvailability)}",
                $"{nameof(TicketsController)}.{nameof(TicketsController.GetSectionSeats)}",
                $"{nameof(VenuesController)}.{nameof(VenuesController.GetById)}",
                $"{nameof(VenuesController)}.{nameof(VenuesController.List)}"
            ],
            anonymous);
    }

    [Fact]
    public void UsersController_IsAdminOnly()
    {
        var authorize = typeof(UsersController).GetCustomAttribute<AuthorizeAttribute>();

        Assert.NotNull(authorize);
        Assert.Equal(AuthorizationPolicies.AdminOnly, authorize.Policy);
    }

    [Theory]
    [InlineData(nameof(VenuesController.Create))]
    [InlineData(nameof(VenuesController.Update))]
    [InlineData(nameof(VenuesController.Delete))]
    [InlineData(nameof(VenuesController.AddSection))]
    [InlineData(nameof(VenuesController.UpdateSection))]
    [InlineData(nameof(VenuesController.DeleteSection))]
    public void VenueWrites_NeedAdminOrOrganizer(string action)
    {
        var authorize = typeof(VenuesController).GetMethod(action)!.GetCustomAttribute<AuthorizeAttribute>();

        Assert.NotNull(authorize);
        Assert.Equal(AuthorizationPolicies.AdminOrOrganizer, authorize.Policy);
    }

    [Theory]
    [InlineData(nameof(EventsController.Mine))]
    [InlineData(nameof(EventsController.Create))]
    [InlineData(nameof(EventsController.Update))]
    [InlineData(nameof(EventsController.Delete))]
    [InlineData(nameof(EventsController.Publish))]
    [InlineData(nameof(EventsController.Cancel))]
    public void EventWrites_NeedAdminOrOrganizer(string action)
    {
        var authorize = typeof(EventsController).GetMethod(action)!.GetCustomAttribute<AuthorizeAttribute>();

        Assert.NotNull(authorize);
        Assert.Equal(AuthorizationPolicies.AdminOrOrganizer, authorize.Policy);
    }

    [Fact]
    public void UploadUrls_NeedAdminOrOrganizer()
    {
        var authorize = typeof(UploadsController).GetMethod(nameof(UploadsController.Create))!.GetCustomAttribute<AuthorizeAttribute>();

        Assert.NotNull(authorize);
        Assert.Equal(AuthorizationPolicies.AdminOrOrganizer, authorize.Policy);
    }

    [Fact]
    public void BookingsController_NeedsLogin_ForEveryRoute()
    {
        Assert.NotNull(typeof(BookingsController).GetCustomAttribute<AuthorizeAttribute>());
        Assert.DoesNotContain(
            typeof(BookingsController).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly),
            m => IsAnonymous(typeof(BookingsController), m));
    }
}
