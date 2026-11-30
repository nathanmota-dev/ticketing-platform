using System.ComponentModel.DataAnnotations;

namespace ticketing_platform.DTOs;

/// <summary>
/// Body of <c>POST /api/auth/register</c>. The account is always created with the <c>customer</c> role.
/// </summary>
public sealed class RegisterRequest
{
    /// <example>Maria Silva</example>
    [Required, StringLength(100)]
    public string Name { get; init; } = string.Empty;

    /// <example>maria@example.com</example>
    [Required, EmailAddress, StringLength(254)]
    public string Email { get; init; } = string.Empty;

    /// <summary>Between 8 and 72 characters (72 is the BCrypt limit).</summary>
    /// <example>s3nha-forte</example>
    [Required, StringLength(72, MinimumLength = 8)]
    public string Password { get; init; } = string.Empty;
}

/// <summary>
/// Body of <c>POST /api/auth/login</c>.
/// </summary>
public sealed class LoginRequest
{
    /// <example>maria@example.com</example>
    [Required, StringLength(254)]
    public string Email { get; init; } = string.Empty;

    /// <example>s3nha-forte</example>
    [Required, StringLength(72)]
    public string Password { get; init; } = string.Empty;
}

/// <summary>
/// Body of <c>PUT /api/auth/me</c>. The logged-in user changes their own name, email and password.
/// Roles can't be changed here.
/// </summary>
public sealed class UpdateProfileRequest
{
    /// <example>Maria Silva</example>
    [Required, StringLength(100)]
    public string Name { get; init; } = string.Empty;

    /// <example>maria@example.com</example>
    [Required, EmailAddress, StringLength(254)]
    public string Email { get; init; } = string.Empty;

    /// <summary>New password, between 8 and 72 characters. Leave it out (or null) to keep the current one.</summary>
    /// <example>nova-s3nha-forte</example>
    [StringLength(72, MinimumLength = 8)]
    public string? Password { get; init; }

    /// <summary>The current password. Required when <c>password</c> is sent.</summary>
    /// <example>s3nha-forte</example>
    [StringLength(72)]
    public string? CurrentPassword { get; init; }
}

/// <summary>
/// Outcome of a successful login. The controller turns it into the auth cookie.
/// </summary>
public sealed class LoginResult
{
    public required UserResponse User { get; init; }

    public required Guid SessionId { get; init; }

    public required DateTime ExpiresAt { get; init; }
}
