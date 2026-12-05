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
        [ErrorCode.TooManyRequests] = new(StatusCodes.Status429TooManyRequests, "Too many requests. Try again later."),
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
        [ErrorCode.VenueHasUpcomingEvents] = new(StatusCodes.Status409Conflict, "The venue has upcoming events."),
        [ErrorCode.EventNotFound] = new(StatusCodes.Status404NotFound, "Event not found."),
        [ErrorCode.InvalidEventStatus] = new(StatusCodes.Status409Conflict, "The event's status doesn't allow this action."),
        [ErrorCode.EventAlreadyStarted] = new(StatusCodes.Status409Conflict, "The event has already started."),
        [ErrorCode.InvalidVenue] = new(StatusCodes.Status400BadRequest, "The venue doesn't exist."),
        [ErrorCode.EventHasNoTickets] = new(StatusCodes.Status409Conflict, "The event has no tickets."),
        [ErrorCode.InvalidSection] = new(StatusCodes.Status400BadRequest, "The section isn't part of the event's venue."),
        [ErrorCode.InvalidTicketBatch] = new(StatusCodes.Status400BadRequest, "The batch doesn't match the section's type or rows."),
        [ErrorCode.SectionCapacityExceeded] = new(StatusCodes.Status409Conflict, "The section doesn't have that many places left."),
        [ErrorCode.EventHasTickets] = new(StatusCodes.Status409Conflict, "The event already has tickets."),
        [ErrorCode.SectionHasTickets] = new(StatusCodes.Status409Conflict, "The section has tickets."),
        [ErrorCode.BookingNotFound] = new(StatusCodes.Status404NotFound, "Booking not found."),
        [ErrorCode.TicketsUnavailable] = new(StatusCodes.Status409Conflict, "Some of the tickets aren't available anymore."),
        [ErrorCode.InvalidTickets] = new(StatusCodes.Status400BadRequest, "Some of the tickets or sections can't be booked for this event."),
        [ErrorCode.InvalidBookingStatus] = new(StatusCodes.Status409Conflict, "The booking's status doesn't allow this action."),
        [ErrorCode.BookingExpired] = new(StatusCodes.Status409Conflict, "The booking has expired."),
        [ErrorCode.BookingBelowMinimumCharge] = new(StatusCodes.Status409Conflict, "The booking's total is below the smallest charge."),
        [ErrorCode.HoldTooShort] = new(StatusCodes.Status409Conflict, "Too little time is left on the booking's hold to pay."),
        [ErrorCode.InvalidWebhookSignature] = new(StatusCodes.Status400BadRequest, "The webhook signature is invalid."),
        [ErrorCode.PaymentProviderUnavailable] = new(StatusCodes.Status502BadGateway, "The payment provider is unavailable. Try again."),
        [ErrorCode.PaymentInProgress] = new(StatusCodes.Status409Conflict, "The booking is being paid and can't be cancelled."),
        [ErrorCode.InvalidUpload] = new(StatusCodes.Status400BadRequest, "The uploaded file is missing, isn't yours or isn't accepted. Upload it again."),
        [ErrorCode.FileStorageUnavailable] = new(StatusCodes.Status502BadGateway, "The file storage is unavailable. Try again."),
        [ErrorCode.FileStorageNotConfigured] = new(StatusCodes.Status503ServiceUnavailable, "File uploads are off on this server."),
        [ErrorCode.WaitingQueuePassRequired] = new(StatusCodes.Status403Forbidden, "Join the waiting queue and wait to be admitted before reserving."),
        [ErrorCode.NotInWaitingQueue] = new(StatusCodes.Status404NotFound, "You're not in the waiting queue."),
        [ErrorCode.InternalError] = new(StatusCodes.Status500InternalServerError, "An unexpected error occurred."),
    };

    public static ErrorDefinition Get(ErrorCode code) =>
        Definitions.TryGetValue(code, out var definition)
            ? definition
            : Definitions[ErrorCode.InternalError];
}

/// <summary>HTTP status code and default message for an <see cref="ErrorCode"/>.</summary>
public sealed record ErrorDefinition(int StatusCode, string Message);
