using ticketing_platform.Common;
using ticketing_platform.DTOs;
using ticketing_platform.Models;
using ticketing_platform.Repositories;
using ticketing_platform.Services.Security;

namespace ticketing_platform.Services;

public sealed class EventService(
    IEventRepository eventRepository,
    IVenueRepository venueRepository,
    ITicketRepository ticketRepository,
    TimeProvider timeProvider,
    ILogger<EventService> logger) : IEventService
{
    public async Task<ServiceResult<EventResponse>> GetByIdAsync(
        Guid id, CurrentUser? caller, CancellationToken cancellationToken = default)
    {
        var ev = await eventRepository.GetByIdAsync(id, cancellationToken);

        // A draft is answered as missing to anyone who can't manage it, so its existence doesn't leak.
        if (ev is null || (ev.Status == EventStatus.Draft && caller?.CanManage(ev.OrganizerId) != true))
        {
            return ServiceResult<EventResponse>.Failure(ErrorCode.EventNotFound);
        }

        return ServiceResult<EventResponse>.Success(EventResponse.From(ev));
    }

    public async Task<ServiceResult<PagedResponse<EventSummaryResponse>>> ListAsync(
        EventQuery query, CancellationToken cancellationToken = default)
    {
        var from = query.From?.UtcDateTime ?? Now;
        var skip = (query.Page - 1) * query.PageSize;

        var (events, total) = await eventRepository.ListPublishedAsync(
            query.Search, query.City, query.Category, from, query.To?.UtcDateTime, skip, query.PageSize, cancellationToken);

        return ServiceResult<PagedResponse<EventSummaryResponse>>.Success(ToPage(events, total, query.Page, query.PageSize));
    }

    public async Task<ServiceResult<PagedResponse<EventSummaryResponse>>> ListMineAsync(
        CurrentUser caller, MyEventsQuery query, CancellationToken cancellationToken = default)
    {
        var skip = (query.Page - 1) * query.PageSize;

        var (events, total) = await eventRepository.ListByOrganizerAsync(
            caller.UserId, query.Status, skip, query.PageSize, cancellationToken);

        return ServiceResult<PagedResponse<EventSummaryResponse>>.Success(ToPage(events, total, query.Page, query.PageSize));
    }

    public async Task<ServiceResult<EventResponse>> CreateAsync(
        CurrentUser caller, CreateEventRequest request, CancellationToken cancellationToken = default)
    {
        var venue = await venueRepository.GetByIdAsync(request.VenueId!.Value, cancellationToken);
        if (venue is null)
        {
            return ServiceResult<EventResponse>.Failure(ErrorCode.InvalidVenue);
        }

        var ev = new Event
        {
            OrganizerId = caller.UserId,
            VenueId = venue.Id,
            Venue = venue,
            Name = request.Name.Trim(),
            Description = NormalizeDescription(request.Description),
            Category = request.Category.Trim(),
            StartsAt = request.StartsAt!.Value.UtcDateTime,
            EndsAt = request.EndsAt?.UtcDateTime,
            Status = EventStatus.Draft
        };

        eventRepository.Add(ev);
        await eventRepository.SaveChangesAsync(cancellationToken);

        logger.LogInformation("Event {EventId} created by user {UserId}", ev.Id, caller.UserId);

        return ServiceResult<EventResponse>.Success(EventResponse.From(ev));
    }

    public async Task<ServiceResult<EventResponse>> UpdateAsync(
        Guid id, CurrentUser caller, UpdateEventRequest request, CancellationToken cancellationToken = default)
    {
        var (ev, error) = await GetManageableAsync(id, caller, cancellationToken);
        if (ev is null)
        {
            return ServiceResult<EventResponse>.Failure(error!.Value);
        }

        if (ev.Status == EventStatus.Cancelled)
        {
            return ServiceResult<EventResponse>.Failure(ErrorCode.InvalidEventStatus);
        }

        if (request.VenueId!.Value != ev.VenueId)
        {
            // The tickets point to sections and seats of the current venue.
            if (await ticketRepository.EventHasTicketsAsync(ev.Id, cancellationToken))
            {
                return ServiceResult<EventResponse>.Failure(ErrorCode.EventHasTickets);
            }

            var venue = await venueRepository.GetByIdAsync(request.VenueId.Value, cancellationToken);
            if (venue is null)
            {
                return ServiceResult<EventResponse>.Failure(ErrorCode.InvalidVenue);
            }

            ev.VenueId = venue.Id;
            ev.Venue = venue;
        }

        ev.Name = request.Name.Trim();
        ev.Description = NormalizeDescription(request.Description);
        ev.Category = request.Category.Trim();
        ev.StartsAt = request.StartsAt!.Value.UtcDateTime;
        ev.EndsAt = request.EndsAt?.UtcDateTime;

        await eventRepository.SaveChangesAsync(cancellationToken);

        logger.LogInformation("Event {EventId} updated by user {UserId}", ev.Id, caller.UserId);

        return ServiceResult<EventResponse>.Success(EventResponse.From(ev));
    }

    public async Task<ServiceResult> DeleteAsync(Guid id, CurrentUser caller, CancellationToken cancellationToken = default)
    {
        var (ev, error) = await GetManageableAsync(id, caller, cancellationToken);
        if (ev is null)
        {
            return ServiceResult.Failure(error!.Value);
        }

        if (ev.Status != EventStatus.Draft)
        {
            return ServiceResult.Failure(ErrorCode.InvalidEventStatus);
        }

        // A draft never sold anything, so its tickets go away for good. Otherwise they would keep pointing to the
        // venue's sections and stop them from being edited.
        await ticketRepository.DeleteForEventAsync(ev.Id, cancellationToken);

        ev.IsDeleted = true;
        await eventRepository.SaveChangesAsync(cancellationToken);

        logger.LogInformation("Event {EventId} deleted by user {UserId}", ev.Id, caller.UserId);

        return ServiceResult.Success();
    }

    public async Task<ServiceResult<EventResponse>> PublishAsync(
        Guid id, CurrentUser caller, CancellationToken cancellationToken = default)
    {
        var (ev, error) = await GetManageableAsync(id, caller, cancellationToken);
        if (ev is null)
        {
            return ServiceResult<EventResponse>.Failure(error!.Value);
        }

        if (ev.Status != EventStatus.Draft)
        {
            return ServiceResult<EventResponse>.Failure(ErrorCode.InvalidEventStatus);
        }

        if (ev.StartsAt <= Now)
        {
            return ServiceResult<EventResponse>.Failure(ErrorCode.EventAlreadyStarted);
        }

        if (!await ticketRepository.EventHasTicketsAsync(ev.Id, cancellationToken))
        {
            return ServiceResult<EventResponse>.Failure(ErrorCode.EventHasNoTickets);
        }

        ev.Status = EventStatus.Published;
        await eventRepository.SaveChangesAsync(cancellationToken);

        logger.LogInformation("Event {EventId} published by user {UserId}", ev.Id, caller.UserId);

        return ServiceResult<EventResponse>.Success(EventResponse.From(ev));
    }

    public async Task<ServiceResult<EventResponse>> CancelAsync(
        Guid id, CurrentUser caller, CancellationToken cancellationToken = default)
    {
        var (ev, error) = await GetManageableAsync(id, caller, cancellationToken);
        if (ev is null)
        {
            return ServiceResult<EventResponse>.Failure(error!.Value);
        }

        if (ev.Status == EventStatus.Cancelled)
        {
            return ServiceResult<EventResponse>.Failure(ErrorCode.InvalidEventStatus);
        }

        // TODO(stripe): refund the tickets sold when a published event is cancelled.
        ev.Status = EventStatus.Cancelled;
        await eventRepository.SaveChangesAsync(cancellationToken);

        logger.LogInformation("Event {EventId} cancelled by user {UserId}", ev.Id, caller.UserId);

        return ServiceResult<EventResponse>.Success(EventResponse.From(ev));
    }

    private DateTime Now => timeProvider.GetUtcNow().UtcDateTime;

    /// <summary>
    /// Loads an event the caller may change. Returns <see cref="ErrorCode.EventNotFound"/> when it doesn't exist,
    /// or <see cref="ErrorCode.Forbidden"/> when the caller is neither its organizer nor an admin.
    /// </summary>
    private async Task<(Event? Event, ErrorCode? Error)> GetManageableAsync(
        Guid id, CurrentUser caller, CancellationToken cancellationToken)
    {
        var ev = await eventRepository.GetByIdAsync(id, cancellationToken);

        if (ev is null)
        {
            return (null, ErrorCode.EventNotFound);
        }

        return caller.CanManage(ev.OrganizerId) ? (ev, null) : (null, ErrorCode.Forbidden);
    }

    private static string? NormalizeDescription(string? description) =>
        string.IsNullOrWhiteSpace(description) ? null : description.Trim();

    private static PagedResponse<EventSummaryResponse> ToPage(IReadOnlyList<Event> events, int total, int page, int pageSize) => new()
    {
        Items = events.Select(EventSummaryResponse.From).ToList(),
        Page = page,
        PageSize = pageSize,
        Total = total
    };
}
