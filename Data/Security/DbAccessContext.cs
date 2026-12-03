namespace ticketing_platform.Data.Security;

/// <summary>
/// Who the database sees for this request, for the row-level security of <c>bookings</c>, <c>booking_items</c> and
/// <c>payments</c>. <see cref="RowLevelSecurityInterceptor"/> copies it into the connection when it opens. Empty means
/// nobody: the policies show no private rows (anonymous requests). Scoped: one per request.
/// </summary>
public sealed class DbAccessContext
{
    /// <summary>The logged-in user, whose own bookings and payments are visible.</summary>
    public Guid? UserId { get; private set; }

    /// <summary>An admin sees every booking and payment, like <c>CurrentUser.CanManage</c>.</summary>
    public bool IsAdmin { get; private set; }

    /// <summary>
    /// The API itself, acting for nobody in particular (the payment webhook): sees every row. Only after the caller is
    /// authenticated some other way, such as the provider's signature.
    /// </summary>
    public bool IsSystem { get; private set; }

    /// <summary>Acts as the logged-in user. Set by <see cref="RowLevelSecurityMiddleware"/>.</summary>
    public void AsUser(Guid userId, bool isAdmin)
    {
        UserId = userId;
        IsAdmin = isAdmin;
    }

    /// <summary>Acts as the API itself. Call it before the first query: it applies to connections opened afterwards.</summary>
    public void AsSystem() => IsSystem = true;
}
