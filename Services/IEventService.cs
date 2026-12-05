using ticketing_platform.Common;
using ticketing_platform.DTOs;
using ticketing_platform.Services.Security;

namespace ticketing_platform.Services;

/// <summary>
/// Business rules for events. Published and cancelled events are public; a draft is only seen by its organizer
/// and admins. Only the organizer who created the event or an admin can change it: anyone else gets
/// <see cref="ErrorCode.Forbidden"/>.
/// </summary>
public interface IEventService
{
    /// <summary>
    /// Gets an event. A draft is only returned to its organizer or an admin; <paramref name="caller"/> is null
    /// for anonymous requests. Fails with <see cref="ErrorCode.EventNotFound"/>.
    /// </summary>
    Task<ServiceResult<EventResponse>> GetByIdAsync(Guid id, CurrentUser? caller, CancellationToken cancellationToken = default);

    /// <summary>Lists published events one page at a time, ordered by start date. Starts at now when no <c>from</c> is given.</summary>
    Task<ServiceResult<PagedResponse<EventSummaryResponse>>> ListAsync(EventQuery query, CancellationToken cancellationToken = default);

    /// <summary>Lists the caller's own events in any status, one page at a time, newest start date first.</summary>
    Task<ServiceResult<PagedResponse<EventSummaryResponse>>> ListMineAsync(
        CurrentUser caller, MyEventsQuery query, CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates a draft event organized by <paramref name="caller"/>, with the flyer they uploaded when a key is sent.
    /// Fails with <see cref="ErrorCode.InvalidVenue"/>, <see cref="ErrorCode.InvalidUpload"/>,
    /// <see cref="ErrorCode.FileStorageUnavailable"/> or <see cref="ErrorCode.FileStorageNotConfigured"/>.
    /// </summary>
    Task<ServiceResult<EventResponse>> CreateAsync(
        CurrentUser caller, CreateEventRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces the event data. Not allowed once it's cancelled, and the venue can't change once it has tickets. A new
    /// flyer key must be a flyer the caller uploaded; the replaced or removed flyer is deleted after the save.
    /// Fails with <see cref="ErrorCode.EventNotFound"/>, <see cref="ErrorCode.Forbidden"/>,
    /// <see cref="ErrorCode.InvalidEventStatus"/>, <see cref="ErrorCode.InvalidUpload"/>,
    /// <see cref="ErrorCode.FileStorageUnavailable"/>, <see cref="ErrorCode.FileStorageNotConfigured"/>,
    /// <see cref="ErrorCode.EventHasTickets"/> or <see cref="ErrorCode.InvalidVenue"/>.
    /// </summary>
    Task<ServiceResult<EventResponse>> UpdateAsync(
        Guid id, CurrentUser caller, UpdateEventRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Soft deletes a draft event and removes its tickets and flyer. A published event is cancelled instead.
    /// Fails with <see cref="ErrorCode.EventNotFound"/>, <see cref="ErrorCode.Forbidden"/> or <see cref="ErrorCode.InvalidEventStatus"/>.
    /// </summary>
    Task<ServiceResult> DeleteAsync(Guid id, CurrentUser caller, CancellationToken cancellationToken = default);

    /// <summary>
    /// Moves a draft event to published, so it's listed and on sale. It needs tickets.
    /// Fails with <see cref="ErrorCode.EventNotFound"/>, <see cref="ErrorCode.Forbidden"/>,
    /// <see cref="ErrorCode.InvalidEventStatus"/>, <see cref="ErrorCode.EventAlreadyStarted"/> or
    /// <see cref="ErrorCode.EventHasNoTickets"/>.
    /// </summary>
    Task<ServiceResult<EventResponse>> PublishAsync(Guid id, CurrentUser caller, CancellationToken cancellationToken = default);

    /// <summary>
    /// Moves a draft or published event to cancelled. It can't be undone.
    /// Fails with <see cref="ErrorCode.EventNotFound"/>, <see cref="ErrorCode.Forbidden"/> or <see cref="ErrorCode.InvalidEventStatus"/>.
    /// </summary>
    Task<ServiceResult<EventResponse>> CancelAsync(Guid id, CurrentUser caller, CancellationToken cancellationToken = default);
}
