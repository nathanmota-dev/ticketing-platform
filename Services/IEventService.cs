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

    /// <summary>Creates a draft event organized by <paramref name="caller"/>. Fails with <see cref="ErrorCode.InvalidVenue"/>.</summary>
    Task<ServiceResult<EventResponse>> CreateAsync(
        CurrentUser caller, CreateEventRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces the event data. Not allowed once it's cancelled.
    /// Fails with <see cref="ErrorCode.EventNotFound"/>, <see cref="ErrorCode.Forbidden"/>,
    /// <see cref="ErrorCode.InvalidEventStatus"/> or <see cref="ErrorCode.InvalidVenue"/>.
    /// </summary>
    Task<ServiceResult<EventResponse>> UpdateAsync(
        Guid id, CurrentUser caller, UpdateEventRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Soft deletes a draft event. A published event is cancelled instead.
    /// Fails with <see cref="ErrorCode.EventNotFound"/>, <see cref="ErrorCode.Forbidden"/> or <see cref="ErrorCode.InvalidEventStatus"/>.
    /// </summary>
    Task<ServiceResult> DeleteAsync(Guid id, CurrentUser caller, CancellationToken cancellationToken = default);

    /// <summary>
    /// Moves a draft event to published, so it's listed and on sale.
    /// Fails with <see cref="ErrorCode.EventNotFound"/>, <see cref="ErrorCode.Forbidden"/>,
    /// <see cref="ErrorCode.InvalidEventStatus"/> or <see cref="ErrorCode.EventAlreadyStarted"/>.
    /// </summary>
    Task<ServiceResult<EventResponse>> PublishAsync(Guid id, CurrentUser caller, CancellationToken cancellationToken = default);

    /// <summary>
    /// Moves a draft or published event to cancelled. It can't be undone.
    /// Fails with <see cref="ErrorCode.EventNotFound"/>, <see cref="ErrorCode.Forbidden"/> or <see cref="ErrorCode.InvalidEventStatus"/>.
    /// </summary>
    Task<ServiceResult<EventResponse>> CancelAsync(Guid id, CurrentUser caller, CancellationToken cancellationToken = default);
}
