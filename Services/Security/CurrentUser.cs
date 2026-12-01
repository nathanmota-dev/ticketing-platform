namespace ticketing_platform.Services.Security;

/// <summary>
/// Who is calling a route, for services that check ownership (an organizer only changes what they created,
/// an admin changes anything). The controller builds it with <see cref="SessionClaims.GetCurrentUser"/>.
/// </summary>
public sealed record CurrentUser(Guid UserId, bool IsAdmin)
{
    /// <summary>Whether the caller can change a resource created by <paramref name="ownerId"/>.</summary>
    public bool CanManage(Guid ownerId) => IsAdmin || UserId == ownerId;
}
