namespace ticketing_platform.Common;

/// <summary>
/// Internal error codes returned by the API. Each code maps to an HTTP status
/// and a default message in <see cref="ErrorCatalog"/>.
/// </summary>
public enum ErrorCode
{
    /// <summary>The request has invalid or missing fields.</summary>
    InvalidParameters = 1000,

    /// <summary>The request conflicts with the current state of a resource.</summary>
    Conflict = 1001,

    /// <summary>No user exists with the given id.</summary>
    UserNotFound = 2000,

    /// <summary>Another user already uses the given email.</summary>
    EmailAlreadyInUse = 2001,

    /// <summary>One or more of the given roles don't exist.</summary>
    InvalidRoles = 2002,

    /// <summary>An unexpected error happened on the server.</summary>
    InternalError = 9000
}
