using Microsoft.AspNetCore.Mvc;
using ticketing_platform.Common;
using ticketing_platform.DTOs;

namespace ticketing_platform.Controllers;

/// <summary>
/// Base for API controllers. Turns a failed <see cref="ServiceResult"/> into the HTTP status
/// from <see cref="ErrorCatalog"/>, so every controller answers errors the same way.
/// </summary>
[ApiController]
[Produces("application/json")]
public abstract class ApiControllerBase : ControllerBase
{
    /// <summary>Returns <paramref name="onSuccess"/> with the result's data, or the mapped error.</summary>
    protected ActionResult FromResult<T>(ServiceResult<T> result, Func<T, ActionResult> onSuccess) =>
        result.IsSuccess ? onSuccess(result.Data!) : Error(result.Error!.Value);

    /// <summary>Returns <paramref name="onSuccess"/>, or the mapped error.</summary>
    protected ActionResult FromResult(ServiceResult result, Func<ActionResult> onSuccess) =>
        result.IsSuccess ? onSuccess() : Error(result.Error!.Value);

    /// <summary>Returns the HTTP status and <see cref="ErrorResponse"/> mapped to <paramref name="code"/>.</summary>
    protected ObjectResult Error(ErrorCode code) =>
        StatusCode(ErrorCatalog.Get(code).StatusCode, ErrorResponse.From(code));
}
