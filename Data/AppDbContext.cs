using Microsoft.EntityFrameworkCore;

namespace ticketing_platform.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
}
