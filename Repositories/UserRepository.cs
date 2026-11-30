using Microsoft.EntityFrameworkCore;
using ticketing_platform.Data;
using ticketing_platform.Models;

namespace ticketing_platform.Repositories;

public sealed class UserRepository(AppDbContext dbContext) : IUserRepository
{
    public Task<User?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        dbContext.Users
            .Include(u => u.Roles)
            .FirstOrDefaultAsync(u => u.Id == id, cancellationToken);

    public Task<User?> GetByEmailAsync(string email, CancellationToken cancellationToken = default) =>
        dbContext.Users
            .Include(u => u.Roles)
            .FirstOrDefaultAsync(u => u.Email == email, cancellationToken);

    public async Task<(IReadOnlyList<User> Items, int Total)> ListAsync(
        string? search, int skip, int take, CancellationToken cancellationToken = default)
    {
        var query = dbContext.Users.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = $"%{EscapeLikePattern(search.Trim())}%";
            query = query.Where(u => EF.Functions.ILike(u.Name, pattern) || EF.Functions.ILike(u.Email, pattern));
        }

        var total = await query.CountAsync(cancellationToken);

        var items = await query
            .Include(u => u.Roles)
            .OrderBy(u => u.Name)
            .ThenBy(u => u.Id)
            .Skip(skip)
            .Take(take)
            .ToListAsync(cancellationToken);

        return (items, total);
    }

    public Task<bool> EmailExistsAsync(string email, Guid? exceptUserId = null, CancellationToken cancellationToken = default) =>
        dbContext.Users.AnyAsync(
            u => u.Email == email && (exceptUserId == null || u.Id != exceptUserId),
            cancellationToken);

    public Task<int> CountWithRoleAsync(string roleName, CancellationToken cancellationToken = default) =>
        dbContext.Users.CountAsync(u => u.Roles.Any(r => r.Name == roleName), cancellationToken);

    public void Add(User user) => dbContext.Users.Add(user);

    public void MarkUpdated(User user) => dbContext.Entry(user).State = EntityState.Modified;

    public Task SaveChangesAsync(CancellationToken cancellationToken = default) =>
        dbContext.SaveChangesAsync(cancellationToken);

    /// <summary>Makes <c>%</c>, <c>_</c> and <c>\</c> in the search term match literally.</summary>
    private static string EscapeLikePattern(string value) =>
        value.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_");
}
