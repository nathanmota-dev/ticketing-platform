namespace ticketing_platform.Models;

/// <summary>
/// A platform user. Maps the <c>users</c> table.
/// </summary>
public class User : BaseEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public required string Name { get; set; }

    /// <summary>Unique among non-deleted users. Always stored in lowercase.</summary>
    public required string Email { get; set; }

    /// <summary>BCrypt hash of the password. Never exposed by the API.</summary>
    public required string PasswordHash { get; set; }

    /// <summary>Roles of the user (many-to-many through the <c>user_roles</c> table).</summary>
    public ICollection<Role> Roles { get; set; } = [];
}
