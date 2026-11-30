using Microsoft.EntityFrameworkCore;
using ticketing_platform.Models;

namespace ticketing_platform.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();

    public DbSet<Role> Roles => Set<Role>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<User>(user =>
        {
            user.HasKey(u => u.Id);
            user.Property(u => u.Name).HasMaxLength(100);
            user.Property(u => u.Email).HasMaxLength(254);
            user.Property(u => u.PasswordHash).HasMaxLength(100);

            // Deleted users keep their row, so the email only has to be unique among active rows.
            user.HasIndex(u => u.Email).IsUnique().HasFilter("is_deleted = false");

            user.HasQueryFilter(u => !u.IsDeleted);

            user.HasMany(u => u.Roles)
                .WithMany(r => r.Users)
                .UsingEntity(
                    "user_roles",
                    r => r.HasOne(typeof(Role)).WithMany().HasForeignKey("role_id"),
                    u => u.HasOne(typeof(User)).WithMany().HasForeignKey("user_id"),
                    join => join.HasKey("user_id", "role_id"));
        });

        modelBuilder.Entity<Role>(role =>
        {
            role.HasKey(r => r.Id);
            role.Property(r => r.Name).HasMaxLength(50);
            role.Property(r => r.Description).HasMaxLength(200);
            role.HasIndex(r => r.Name).IsUnique();
            role.HasData(Role.Defined.Select(r => new { r.Id, r.Name, r.Description }));
        });
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        ApplyAuditFields();
        return base.SaveChangesAsync(cancellationToken);
    }

    private void ApplyAuditFields()
    {
        var now = DateTime.UtcNow;

        foreach (var entry in ChangeTracker.Entries<BaseEntity>())
        {
            switch (entry.State)
            {
                case EntityState.Added:
                    entry.Entity.CreatedAt = now;
                    entry.Entity.UpdatedAt = now;
                    break;
                case EntityState.Modified:
                    entry.Entity.UpdatedAt = now;
                    if (entry.Entity.IsDeleted && entry.Entity.DeletedAt is null)
                    {
                        entry.Entity.DeletedAt = now;
                    }
                    break;
            }
        }
    }
}
