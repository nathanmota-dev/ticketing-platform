namespace ticketing_platform.Common;

/// <summary>
/// Emails are stored and compared in one form, so <c>Maria@Example.com</c> and
/// <c>maria@example.com</c> are the same account.
/// </summary>
public static class EmailNormalizer
{
    public static string Normalize(string email) => email.Trim().ToLowerInvariant();
}
