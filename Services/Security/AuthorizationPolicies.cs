namespace ticketing_platform.Services.Security;

/// <summary>
/// Names of the authorization policies registered in <c>Program.cs</c>.
/// Every route already needs a logged-in user (fallback policy); these add role checks on top.
/// </summary>
public static class AuthorizationPolicies
{
    /// <summary>Only users with the <c>admin</c> role.</summary>
    public const string AdminOnly = "AdminOnly";
}
