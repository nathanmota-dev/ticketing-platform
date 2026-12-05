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

    /// <summary>The logged-in user called a rate-limited route too often; try again after <c>Retry-After</c>.</summary>
    TooManyRequests = 1004,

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

    /// <summary>The event has no tickets, so it can't be published.</summary>
    EventHasNoTickets = 5004,

    /// <summary>A section given for the tickets isn't a section of the event's venue.</summary>
    InvalidSection = 6000,

    /// <summary>
    /// A batch doesn't match its section: <c>quantity</c> sent for a seated section, <c>rows</c> sent for a
    /// general admission section, or a row the section doesn't have.
    /// </summary>
    InvalidTicketBatch = 6001,

    /// <summary>The section doesn't have that many places without a ticket (or has none left).</summary>
    SectionCapacityExceeded = 6002,

    /// <summary>The event already has tickets, so its venue can't change.</summary>
    EventHasTickets = 6003,

    /// <summary>The section has tickets, so it can't be edited or deleted.</summary>
    SectionHasTickets = 6004,

    /// <summary>No booking exists with the given id, or it belongs to another user.</summary>
    BookingNotFound = 7000,

    /// <summary>
    /// Some of the requested tickets aren't free anymore, or a general admission section doesn't have that many free
    /// tickets in the batch on sale. Nothing is reserved.
    /// </summary>
    TicketsUnavailable = 7001,

    /// <summary>
    /// A ticket doesn't exist, isn't of the event, isn't of a seated section, or is of a batch that isn't on sale yet;
    /// or a general admission item names a section that isn't a general admission section of the event's venue.
    /// </summary>
    InvalidTickets = 7002,

    /// <summary>The booking's current status doesn't allow the action (e.g. cancelling a confirmed booking).</summary>
    InvalidBookingStatus = 7003,

    /// <summary>The booking wasn't confirmed in time: its tickets went back on sale.</summary>
    BookingExpired = 7004,

    /// <summary>
    /// The booking's total is below the payment provider's smallest charge (R$ 0,50). Only bookings of batches saved
    /// before <c>Tickets:MinPrice</c> existed can get here.
    /// </summary>
    BookingBelowMinimumCharge = 8000,

    /// <summary>Less than a minute is left of the booking's hold: not enough time to pay (a Pix code lasts at least 60 s).</summary>
    HoldTooShort = 8001,

    /// <summary>The webhook's signature doesn't match its body: it didn't come from the payment provider.</summary>
    InvalidWebhookSignature = 8002,

    /// <summary>The payment provider couldn't be reached or failed. Nothing was charged; try again.</summary>
    PaymentProviderUnavailable = 8003,

    /// <summary>
    /// The booking's payment was already paid (or is being processed) at the provider, so it can't be cancelled: the
    /// provider's webhook confirms it.
    /// </summary>
    PaymentInProgress = 8004,

    /// <summary>
    /// The caller has no valid pass of the waiting queue: join it (<c>POST /api/waiting-queue</c>) and wait to be
    /// admitted before reserving.
    /// </summary>
    WaitingQueuePassRequired = 10000,

    /// <summary>The caller isn't in the waiting queue: never joined, left, or stopped polling and lost the place.</summary>
    NotInWaitingQueue = 10001,

    /// <summary>
    /// The key of an upload (e.g. <c>flyerKey</c>) isn't a file the caller uploaded, wasn't sent yet, or isn't an
    /// accepted image or size. Ask for a new upload URL with <c>POST /api/uploads</c> and send the file again.
    /// </summary>
    InvalidUpload = 11000,

    /// <summary>The file storage couldn't be reached or failed. Nothing was changed; try again.</summary>
    FileStorageUnavailable = 11001,

    /// <summary>
    /// This server has no file storage (the <c>Storage</c> section is missing or invalid), so it takes no uploads. The
    /// rest of the API works.
    /// </summary>
    FileStorageNotConfigured = 11002,

    /// <summary>An unexpected error happened on the server.</summary>
    InternalError = 9000
}
