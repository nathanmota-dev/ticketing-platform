namespace ticketing_platform.Models;

/// <summary>
/// A permission group a user belongs to. Maps the <c>roles</c> table, seeded with <see cref="Defined"/>.
/// </summary>
public class Role
{
    public int Id { get; set; }

    /// <summary>Unique name, such as <c>admin</c>.</summary>
    public required string Name { get; set; }

    public required string Description { get; set; }

    public ICollection<User> Users { get; set; } = [];

    /// <summary>Names of the roles seeded in the database.</summary>
    public static class Names
    {
        public const string Admin = "admin";
        public const string Organizer = "organizer";
        public const string Customer = "customer";
    }

    /// <summary>Roles seeded by the migrations. Ids are fixed so they stay stable across environments.</summary>
    public static readonly IReadOnlyList<Role> Defined =
    [
        new() { Id = 1, Name = Names.Admin, Description = "Manages the whole platform" },
        new() { Id = 2, Name = Names.Organizer, Description = "Creates and manages events" },
        new() { Id = 3, Name = Names.Customer, Description = "Searches events and buys tickets" },
    ];
}
