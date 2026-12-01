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

    /// <summary>The route needs a logged-in user and the request has no valid session.</summary>
    Unauthorized = 1002,

    /// <summary>The logged-in user isn't allowed to call the route.</summary>
    Forbidden = 1003,

    /// <summary>No user exists with the given id.</summary>
    UserNotFound = 2000,

    /// <summary>Another user already uses the given email.</summary>
    EmailAlreadyInUse = 2001,

    /// <summary>One or more of the given roles don't exist.</summary>
    InvalidRoles = 2002,

    /// <summary>The change would leave the platform without any admin.</summary>
    LastAdmin = 2003,

    /// <summary>The email doesn't exist or the password is wrong. The API doesn't say which.</summary>
    InvalidCredentials = 3000,

    /// <summary>A new password was sent without the current one, or the current one is wrong.</summary>
    InvalidCurrentPassword = 3001,

    /// <summary>No venue exists with the given id.</summary>
    VenueNotFound = 4000,

    /// <summary>The venue has no section with the given id.</summary>
    VenueSectionNotFound = 4001,

    /// <summary>Another section of the same venue already uses the name (ignoring case).</summary>
    SectionNameInUse = 4002,

    /// <summary>The section is the only one of the venue, and a venue needs at least one.</summary>
    LastVenueSection = 4003,

    /// <summary>The venue has events that haven't started yet and aren't cancelled, so it can't be deleted.</summary>
    VenueHasUpcomingEvents = 4004,

    /// <summary>No event exists with the given id, or it's a draft the caller can't see.</summary>
    EventNotFound = 5000,

    /// <summary>The event's current status doesn't allow the action (e.g. publishing a cancelled event).</summary>
    InvalidEventStatus = 5001,

    /// <summary>The event has already started, so it can't be published.</summary>
    EventAlreadyStarted = 5002,

    /// <summary>The venue given for the event doesn't exist.</summary>
    InvalidVenue = 5003,

    /// <summary>An unexpected error happened on the server.</summary>
    InternalError = 9000
}
