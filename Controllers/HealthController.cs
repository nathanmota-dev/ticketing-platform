using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ticketing_platform.Data;

namespace ticketing_platform.Controllers;

[ApiController]
[Route("api/[controller]")]
[AllowAnonymous]
public class HealthController(AppDbContext dbContext) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken cancellationToken)
    {
        var databaseHealthy = await dbContext.Database.CanConnectAsync(cancellationToken);

        var response = new
        {
            status = databaseHealthy ? "Healthy" : "Unhealthy",
            database = databaseHealthy ? "Connected" : "Unreachable",
            timestamp = DateTime.UtcNow
        };

        return databaseHealthy ? Ok(response) : StatusCode(StatusCodes.Status503ServiceUnavailable, response);
    }
}
