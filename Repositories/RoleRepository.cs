using Microsoft.EntityFrameworkCore;
using ticketing_platform.Data;
using ticketing_platform.Models;

namespace ticketing_platform.Repositories;

public sealed class RoleRepository(AppDbContext dbContext) : IRoleRepository
{
    public async Task<IReadOnlyList<Role>> GetByNamesAsync(
        IEnumerable<string> names, CancellationToken cancellationToken = default)
    {
        var nameList = names.ToList();

        return await dbContext.Roles
            .Where(r => nameList.Contains(r.Name))
            .ToListAsync(cancellationToken);
    }
}
