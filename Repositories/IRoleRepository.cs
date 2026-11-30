using ticketing_platform.Models;

namespace ticketing_platform.Repositories;

/// <summary>
/// Data access for <see cref="Role"/>.
/// </summary>
public interface IRoleRepository
{
    /// <summary>Gets the roles whose names are in <paramref name="names"/>. Names that don't exist are skipped.</summary>
    Task<IReadOnlyList<Role>> GetByNamesAsync(IEnumerable<string> names, CancellationToken cancellationToken = default);
}
