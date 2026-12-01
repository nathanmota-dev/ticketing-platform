using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using ticketing_platform.DTOs;

namespace ticketing_platform.Common;

/// <summary>
/// Turns unhandled exceptions into an <see cref="ErrorResponse"/>, so controllers don't need
/// a try/catch in every action. The exception message is logged but never sent to the client.
/// </summary>
public sealed class GlobalExceptionHandler(ILogger<GlobalExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        var code = IsUniqueViolation(exception) || exception is DbUpdateConcurrencyException
            ? ErrorCode.Conflict
            : ErrorCode.InternalError;

        if (code == ErrorCode.InternalError)
        {
            logger.LogError(exception, "Unhandled exception on {Method} {Path}",
                httpContext.Request.Method, httpContext.Request.Path);
        }
        else
        {
            logger.LogWarning(exception, "Concurrent change (unique constraint or row version) on {Method} {Path}",
                httpContext.Request.Method, httpContext.Request.Path);
        }

        httpContext.Response.StatusCode = ErrorCatalog.Get(code).StatusCode;
        await httpContext.Response.WriteAsJsonAsync(ErrorResponse.From(code), cancellationToken);

        return true;
    }

    /// <summary>
    /// A unique index can still be violated when two requests race past the service's
    /// existence check. That is a client conflict, not a server error. So is a
    /// <see cref="DbUpdateConcurrencyException"/>: the row version changed under the request.
    /// </summary>
    private static bool IsUniqueViolation(Exception exception) =>
        exception is DbUpdateException { InnerException: PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } };
}
