namespace ticketing_platform.Common;

/// <summary>
/// Single source of truth for how each <see cref="ErrorCode"/> is exposed over HTTP.
/// Services only return an <see cref="ErrorCode"/>; the controller layer looks up the
/// status code and message here, so services never depend on HTTP.
/// </summary>
public static class ErrorCatalog
{
    private static readonly Dictionary<ErrorCode, ErrorDefinition> Definitions = new()
    {
        [ErrorCode.InvalidParameters] = new(StatusCodes.Status400BadRequest, "One or more fields are invalid."),
        [ErrorCode.Conflict] = new(StatusCodes.Status409Conflict, "The request conflicts with existing data."),
        [ErrorCode.Unauthorized] = new(StatusCodes.Status401Unauthorized, "You need to log in to access this resource."),
        [ErrorCode.Forbidden] = new(StatusCodes.Status403Forbidden, "You don't have permission to access this resource."),
        [ErrorCode.UserNotFound] = new(StatusCodes.Status404NotFound, "User not found."),
        [ErrorCode.EmailAlreadyInUse] = new(StatusCodes.Status409Conflict, "Email is already in use."),
        [ErrorCode.InvalidRoles] = new(StatusCodes.Status400BadRequest, "One or more roles don't exist."),
        [ErrorCode.LastAdmin] = new(StatusCodes.Status409Conflict, "The platform needs at least one admin."),
        [ErrorCode.InvalidCredentials] = new(StatusCodes.Status401Unauthorized, "Email or password is incorrect."),
        [ErrorCode.InvalidCurrentPassword] = new(StatusCodes.Status400BadRequest, "Current password is missing or incorrect."),
        [ErrorCode.VenueNotFound] = new(StatusCodes.Status404NotFound, "Venue not found."),
        [ErrorCode.VenueSectionNotFound] = new(StatusCodes.Status404NotFound, "Venue section not found."),
        [ErrorCode.SectionNameInUse] = new(StatusCodes.Status409Conflict, "Another section of this venue already uses this name."),
        [ErrorCode.LastVenueSection] = new(StatusCodes.Status409Conflict, "A venue needs at least one section."),
        [ErrorCode.InternalError] = new(StatusCodes.Status500InternalServerError, "An unexpected error occurred."),
    };

    public static ErrorDefinition Get(ErrorCode code) =>
        Definitions.TryGetValue(code, out var definition)
            ? definition
            : Definitions[ErrorCode.InternalError];
}

/// <summary>HTTP status code and default message for an <see cref="ErrorCode"/>.</summary>
public sealed record ErrorDefinition(int StatusCode, string Message);
