namespace ticketing_platform.Models;

/// <summary>
/// Base for entities that need audit timestamps and soft delete.
/// <see cref="Data.AppDbContext"/> fills the timestamps on save, and a global query filter
/// hides rows where <see cref="IsDeleted"/> is true.
/// </summary>
public abstract class BaseEntity
{
    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public bool IsDeleted { get; set; }

    public DateTime? DeletedAt { get; set; }
}
