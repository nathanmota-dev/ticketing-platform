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
    public void OnlyHealthRegisterAndLogin_ArePublic()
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
                $"{nameof(HealthController)}.{nameof(HealthController.Get)}"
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
}
