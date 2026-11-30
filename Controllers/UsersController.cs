using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ticketing_platform.DTOs;
using ticketing_platform.Services;
using ticketing_platform.Services.Security;

namespace ticketing_platform.Controllers;

/// <summary>
/// Create, read, update and delete platform users. Admin only.
/// </summary>
[Route("api/users")]
[Tags("Users")]
[Authorize(Policy = AuthorizationPolicies.AdminOnly)]
public sealed class UsersController(IUserService userService) : ApiControllerBase
{
    /// <summary>
    /// Lists users one page at a time, ordered by name.
    /// </summary>
    /// <param name="query">Search term and pagination.</param>
    /// <param name="cancellationToken"></param>
    /// <response code="200">The requested page of users.</response>
    /// <response code="400">Page or page size is out of range.</response>
    /// <response code="401">Not logged in (<c>Unauthorized</c>).</response>
    /// <response code="403">The logged-in user isn't an admin (<c>Forbidden</c>).</response>
    [HttpGet]
    [ProducesResponseType<PagedResponse<UserResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<PagedResponse<UserResponse>>> List(
        [FromQuery] UserQuery query, CancellationToken cancellationToken)
    {
        var result = await userService.ListAsync(query, cancellationToken);
        return FromResult(result, page => Ok(page));
    }

    /// <summary>
    /// Gets a user by id.
    /// </summary>
    /// <param name="id">User id.</param>
    /// <param name="cancellationToken"></param>
    /// <response code="200">The user.</response>
    /// <response code="401">Not logged in (<c>Unauthorized</c>).</response>
    /// <response code="403">The logged-in user isn't an admin (<c>Forbidden</c>).</response>
    /// <response code="404">No user with this id (<c>UserNotFound</c>).</response>
    [HttpGet("{id:guid}")]
    [ProducesResponseType<UserResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<UserResponse>> GetById(Guid id, CancellationToken cancellationToken)
    {
        var result = await userService.GetByIdAsync(id, cancellationToken);
        return FromResult(result, user => Ok(user));
    }

    /// <summary>
    /// Creates a user with any roles.
    /// </summary>
    /// <param name="request">User data, password and roles.</param>
    /// <param name="cancellationToken"></param>
    /// <response code="201">User created. The <c>Location</c> header points to it.</response>
    /// <response code="400">Invalid fields (<c>InvalidParameters</c>) or unknown roles (<c>InvalidRoles</c>).</response>
    /// <response code="401">Not logged in (<c>Unauthorized</c>).</response>
    /// <response code="403">The logged-in user isn't an admin (<c>Forbidden</c>).</response>
    /// <response code="409">Email already in use (<c>EmailAlreadyInUse</c>).</response>
    [HttpPost]
    [ProducesResponseType<UserResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<UserResponse>> Create(
        [FromBody] CreateUserRequest request, CancellationToken cancellationToken)
    {
        var result = await userService.CreateAsync(request, cancellationToken);
        return FromResult(result, user => CreatedAtAction(nameof(GetById), new { id = user.Id }, user));
    }

    /// <summary>
    /// Replaces a user's name and email. The password only changes when one is sent.
    /// Roles change through <c>PUT /api/users/{id}/roles</c>. Revokes every session of the user.
    /// </summary>
    /// <param name="id">User id.</param>
    /// <param name="request">New user data.</param>
    /// <param name="cancellationToken"></param>
    /// <response code="200">The updated user.</response>
    /// <response code="400">Invalid fields (<c>InvalidParameters</c>).</response>
    /// <response code="401">Not logged in (<c>Unauthorized</c>).</response>
    /// <response code="403">The logged-in user isn't an admin (<c>Forbidden</c>).</response>
    /// <response code="404">No user with this id (<c>UserNotFound</c>).</response>
    /// <response code="409">Email already in use by another user (<c>EmailAlreadyInUse</c>).</response>
    [HttpPut("{id:guid}")]
    [ProducesResponseType<UserResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<UserResponse>> Update(
        Guid id, [FromBody] UpdateUserRequest request, CancellationToken cancellationToken)
    {
        var result = await userService.UpdateAsync(id, request, cancellationToken);
        return FromResult(result, user => Ok(user));
    }

    /// <summary>
    /// Replaces a user's roles. Revokes every session of the user, so the new roles apply on their next login.
    /// </summary>
    /// <param name="id">User id.</param>
    /// <param name="request">The new roles.</param>
    /// <param name="cancellationToken"></param>
    /// <response code="200">The updated user.</response>
    /// <response code="400">Invalid fields (<c>InvalidParameters</c>) or unknown roles (<c>InvalidRoles</c>).</response>
    /// <response code="401">Not logged in (<c>Unauthorized</c>).</response>
    /// <response code="403">The logged-in user isn't an admin (<c>Forbidden</c>).</response>
    /// <response code="404">No user with this id (<c>UserNotFound</c>).</response>
    /// <response code="409">It would remove the admin role from the only admin (<c>LastAdmin</c>).</response>
    [HttpPut("{id:guid}/roles")]
    [ProducesResponseType<UserResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<UserResponse>> UpdateRoles(
        Guid id, [FromBody] UpdateUserRolesRequest request, CancellationToken cancellationToken)
    {
        var result = await userService.UpdateRolesAsync(id, request, cancellationToken);
        return FromResult(result, user => Ok(user));
    }

    /// <summary>
    /// Deletes a user. The row is kept (soft delete) and the email becomes free to reuse.
    /// </summary>
    /// <param name="id">User id.</param>
    /// <param name="cancellationToken"></param>
    /// <response code="204">User deleted.</response>
    /// <response code="401">Not logged in (<c>Unauthorized</c>).</response>
    /// <response code="403">The logged-in user isn't an admin (<c>Forbidden</c>).</response>
    /// <response code="404">No user with this id (<c>UserNotFound</c>).</response>
    /// <response code="409">The user is the only admin (<c>LastAdmin</c>).</response>
    [HttpDelete("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        var result = await userService.DeleteAsync(id, cancellationToken);
        return FromResult(result, NoContent);
    }
}
