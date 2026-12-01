using ticketing_platform.Common;
using ticketing_platform.DTOs;
using ticketing_platform.Services.Security;

namespace ticketing_platform.Services;

/// <summary>
/// Business rules for tickets. The organizer of an event (or an admin) generates its tickets in batches, one batch
/// per section at a time, priced per batch. In a section, only the lowest-numbered batch with free tickets is on sale.
/// Availability follows the event's visibility: a draft is only seen by its organizer and admins.
/// </summary>
public interface ITicketService
{
    /// <summary>
    /// Creates one new batch of tickets per section of the request. A <c>general_admission</c> batch has
    /// <c>quantity</c> tickets (default: every place left); a <c>seated</c> batch has one ticket per seat without a
    /// ticket yet, optionally only in <c>rows</c>. Allowed on draft and published events that haven't started.
    /// Fails with <see cref="ErrorCode.EventNotFound"/>, <see cref="ErrorCode.Forbidden"/>,
    /// <see cref="ErrorCode.InvalidEventStatus"/>, <see cref="ErrorCode.EventAlreadyStarted"/>,
    /// <see cref="ErrorCode.InvalidSection"/>, <see cref="ErrorCode.InvalidTicketBatch"/>,
    /// <see cref="ErrorCode.SectionCapacityExceeded"/> or <see cref="ErrorCode.Conflict"/>.
    /// </summary>
    Task<ServiceResult<IReadOnlyList<TicketBatchResponse>>> GenerateAsync(
        Guid eventId, CurrentUser caller, GenerateTicketsRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the tickets of the event per section: batches, free tickets and the batch on sale.
    /// <paramref name="caller"/> is null for anonymous requests. Fails with <see cref="ErrorCode.EventNotFound"/>.
    /// </summary>
    Task<ServiceResult<EventTicketsResponse>> GetAvailabilityAsync(
        Guid eventId, CurrentUser? caller, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets one section of the event with its seat map (empty for <c>general_admission</c>).
    /// Fails with <see cref="ErrorCode.EventNotFound"/> or <see cref="ErrorCode.VenueSectionNotFound"/>.
    /// </summary>
    Task<ServiceResult<SectionSeatsResponse>> GetSectionSeatsAsync(
        Guid eventId, Guid sectionId, CurrentUser? caller, CancellationToken cancellationToken = default);
}
