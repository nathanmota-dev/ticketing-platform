using System.ComponentModel.DataAnnotations;
using ticketing_platform.Models;

namespace ticketing_platform.DTOs;

/// <summary>
/// Body of <c>POST /api/users</c>.
/// </summary>
public sealed class CreateUserRequest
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

    /// <summary>Role names. At least one is required.</summary>
    /// <example>["customer"]</example>
    [Required, MinLength(1)]
    public List<string> Roles { get; init; } = [];
}

/// <summary>
/// Body of <c>PUT /api/users/{id}</c>. Replaces name and email. Roles change through <c>PUT /api/users/{id}/roles</c>.
/// </summary>
public sealed class UpdateUserRequest
{
    /// <example>Maria Silva</example>
    [Required, StringLength(100)]
    public string Name { get; init; } = string.Empty;

    /// <example>maria@example.com</example>
    [Required, EmailAddress, StringLength(254)]
    public string Email { get; init; } = string.Empty;

    /// <summary>New password. Leave it out (or null) to keep the current one.</summary>
    [StringLength(72, MinimumLength = 8)]
    public string? Password { get; init; }
}

/// <summary>
/// Body of <c>PUT /api/users/{id}/roles</c>. Replaces all the user's roles.
/// </summary>
public sealed class UpdateUserRolesRequest
{
    /// <summary>Role names. At least one is required.</summary>
    /// <example>["customer", "organizer"]</example>
    [Required, MinLength(1)]
    public List<string> Roles { get; init; } = [];
}

/// <summary>
/// Query string of <c>GET /api/users</c>.
/// </summary>
public sealed class UserQuery
{
    /// <summary>Filters by name or email (case-insensitive, partial match).</summary>
    public string? Search { get; init; }

    /// <summary>Page number, starting at 1.</summary>
    [Range(1, int.MaxValue)]
    public int Page { get; init; } = 1;

    /// <summary>Items per page, from 1 to 100.</summary>
    [Range(1, 100)]
    public int PageSize { get; init; } = 20;
}

/// <summary>
/// A user as returned by the API. Never includes the password hash.
/// </summary>
public sealed class UserResponse
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public required string Email { get; init; }
    public required IReadOnlyList<string> Roles { get; init; }
    public required DateTime CreatedAt { get; init; }
    public required DateTime UpdatedAt { get; init; }

    public static UserResponse From(User user) => new()
    {
        Id = user.Id,
        Name = user.Name,
        Email = user.Email,
        Roles = user.Roles.Select(r => r.Name).Order().ToList(),
        CreatedAt = user.CreatedAt,
        UpdatedAt = user.UpdatedAt
    };
}
