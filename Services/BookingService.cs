using Microsoft.Extensions.Options;
using ticketing_platform.Common;
using ticketing_platform.Common.Telemetry;
using ticketing_platform.DTOs;
using ticketing_platform.Models;
using ticketing_platform.Repositories;
using ticketing_platform.Services.HoldExpiry;
using ticketing_platform.Services.Locking;
using ticketing_platform.Services.SeatChanges;
using ticketing_platform.Services.Security;
using ticketing_platform.Services.WaitingQueue;

namespace ticketing_platform.Services;

public sealed class BookingService(
    IBookingRepository bookingRepository,
    IEventRepository eventRepository,
    IVenueRepository venueRepository,
    ITicketRepository ticketRepository,
    ITicketLockService ticketLock,
    BookingHolds holds,
    ISeatChangePublisher seatChanges,
    IHoldExpiryScheduler holdExpiry,
    IWaitingQueue waitingQueue,
    IOptions<BookingSettings> bookingSettings,
    TimeProvider timeProvider,
    TicketingMetrics metrics,
    ILogger<BookingService> logger) : IBookingService
{
    private readonly TimeSpan _holdDuration = bookingSettings.Value.HoldDuration;

    public async Task<ServiceResult<BookingResponse>> ReserveAsync(
        CurrentUser caller, CreateBookingRequest request, CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var lockOwner = new TicketLockOwner(caller.UserId, Guid.CreateVersion7());

        // Before any database read: users who lose the race for a seat are refused here, without touching PostgreSQL.
        // Unavailable (Redis down) goes on, and the conditional update below decides alone. General admission has no
        // ticket ids until the database picks the rows, so it isn't locked.
        var locked = false;
        if (request.TicketIds.Count > 0)
        {
            var lockResult = await ticketLock.TryAcquireAsync(request.TicketIds, lockOwner, _holdDuration);
            if (lockResult == TicketLockResult.Taken)
            {
                metrics.ReserveConflict();
                return Fail(ErrorCode.TicketsUnavailable);
            }

            locked = lockResult == TicketLockResult.Acquired;
        }

        // The lock only stays with a reserve the database committed; any other way out releases it.
        var committed = false;
        try
        {
            var ev = await eventRepository.GetByIdAsync(request.EventId!.Value, cancellationToken);
            if (ev is null || (ev.Status == EventStatus.Draft && !caller.CanManage(ev.OrganizerId)))
            {
                return Fail(ErrorCode.EventNotFound);
            }

            if (ev.Status != EventStatus.Published)
            {
                return Fail(ErrorCode.InvalidEventStatus);
            }

            if (ev.StartsAt <= now)
            {
                return Fail(ErrorCode.EventAlreadyStarted);
            }

            var venue = await venueRepository.GetByIdAsync(ev.VenueId, cancellationToken);
            if (venue is null)
            {
                return Fail(ErrorCode.EventNotFound);
            }

            var sections = venue.Sections.ToDictionary(s => s.Id);
            var invalidSection = request.GeneralAdmission.Any(g =>
                !sections.TryGetValue(g.SectionId!.Value, out var section) || section.Type != VenueSectionType.GeneralAdmission);

            var seatTickets = invalidSection
                ? null
                : await GetSeatTicketsOnSaleAsync(ev.Id, request.TicketIds, now, cancellationToken);
            if (seatTickets is null)
            {
                return Fail(ErrorCode.InvalidTickets);
            }

            var booking = new Booking
            {
                Id = lockOwner.BookingId,
                UserId = caller.UserId,
                EventId = ev.Id,
                Event = ev,
                ExpiresAt = now + _holdDuration,
                CreatedAt = now
            };

            // The booking row comes first (the tickets point to it), then the conditional updates. Any shortfall
            // returns before the commit, so disposing the transaction rolls everything back: all or nothing.
            await using var transaction = await bookingRepository.BeginTransactionAsync(cancellationToken);

            bookingRepository.Add(booking);
            await bookingRepository.SaveChangesAsync(cancellationToken);

            if (request.TicketIds.Count > 0)
            {
                var held = await bookingRepository.ReserveTicketsAsync(
                    booking.Id, request.TicketIds, booking.ExpiresAt, now, cancellationToken);

                if (held != request.TicketIds.Count)
                {
                    metrics.ReserveConflict();
                    return Fail(ErrorCode.TicketsUnavailable);
                }
            }

            foreach (var item in request.GeneralAdmission)
            {
                var held = await bookingRepository.ReserveGeneralAdmissionAsync(
                    booking.Id, ev.Id, item.SectionId!.Value, item.Quantity!.Value, booking.ExpiresAt, now, cancellationToken);

                if (held != item.Quantity)
                {
                    metrics.ReserveConflict();
                    return Fail(ErrorCode.TicketsUnavailable);
                }
            }

            var (count, total) = await bookingRepository.InsertItemsAsync(booking.Id, cancellationToken);
            booking.TotalAmount = total;
            await bookingRepository.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            committed = true;

            metrics.BookingReserved(count);
            logger.LogInformation(
                "Booking {BookingId} reserved {TicketCount} tickets of event {EventId} for user {UserId}",
                booking.Id, count, ev.Id, caller.UserId);

            // After the commit, so nobody sees a seat taken by a reserve that rolled back.
            var change = SeatChange.ForSeats(
                ev.Id, now, seatTickets.Select(t => (t.TicketId, t.SectionId, t.SeatId)), SeatAvailability.Taken);
            if (change is not null)
            {
                seatChanges.Publish(change);
            }

            // Expires the booking when its hold runs out, if nobody does it first. Best effort: lost, the lazy
            // expiration covers it.
            holdExpiry.Schedule(booking.Id);

            // The buyer keeps their place in the waiting queue while they pay. Best effort: it never fails the reserve.
            await waitingQueue.ExtendPassAsync(caller.UserId, booking.ExpiresAt);

            return await ToResponseAsync(booking, cancellationToken);
        }
        finally
        {
            if (locked && !committed)
            {
                await ticketLock.ReleaseAsync(request.TicketIds, lockOwner);
            }
        }
    }

    public async Task<ServiceResult<BookingResponse>> CancelAsync(
        Guid id, CurrentUser caller, CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;

        var booking = await holds.GetAccessibleAsync(id, caller, cancellationToken);
        if (booking is null)
        {
            return Fail(ErrorCode.BookingNotFound);
        }

        if (await holds.ExpireIfDueAsync(booking, now, cancellationToken))
        {
            return Fail(ErrorCode.BookingExpired);
        }

        if (booking.Status != BookingStatus.Pending)
        {
            return Fail(ErrorCode.InvalidBookingStatus);
        }

        // The charge is cancelled at the provider before the tickets go back on sale. If it was already paid, the
        // booking stays as it is and the webhook confirms it.
        switch (await holds.CancelPaymentAsync(booking, now, cancellationToken))
        {
            case PaymentCancelOutcome.InProgress:
                return Fail(ErrorCode.PaymentInProgress);
            case PaymentCancelOutcome.ProviderUnavailable:
                return Fail(ErrorCode.PaymentProviderUnavailable);
        }

        await holds.ReleaseAsync(booking, BookingStatus.Cancelled, now, cancellationToken);

        metrics.BookingCancelled();
        logger.LogInformation("Booking {BookingId} cancelled by user {UserId}", booking.Id, caller.UserId);

        return await ToResponseAsync(booking, cancellationToken);
    }

    public async Task<ServiceResult<BookingResponse>> GetByIdAsync(
        Guid id, CurrentUser caller, CancellationToken cancellationToken = default)
    {
        var booking = await holds.GetAccessibleAsync(id, caller, cancellationToken);
        if (booking is null)
        {
            return Fail(ErrorCode.BookingNotFound);
        }

        await holds.ExpireIfDueAsync(booking, timeProvider.GetUtcNow().UtcDateTime, cancellationToken);
        return await ToResponseAsync(booking, cancellationToken);
    }

    public async Task<ServiceResult<PagedResponse<BookingSummaryResponse>>> ListMineAsync(
        CurrentUser caller, BookingQuery query, CancellationToken cancellationToken = default)
    {
        // Expire first, so the status filter and the page see the real statuses.
        await bookingRepository.ExpireDueForUserAsync(caller.UserId, timeProvider.GetUtcNow().UtcDateTime, cancellationToken);

        var (items, total) = await bookingRepository.ListForUserAsync(
            caller.UserId, query.Status, (query.Page - 1) * query.PageSize, query.PageSize, cancellationToken);

        return ServiceResult<PagedResponse<BookingSummaryResponse>>.Success(new PagedResponse<BookingSummaryResponse>
        {
            Items = items.Select(BookingSummaryResponse.From).ToList(),
            Page = query.Page,
            PageSize = query.PageSize,
            Total = total
        });
    }

    /// <summary>
    /// The requested seat tickets, when every one exists, is a seat of the event, and isn't of a batch that hasn't
    /// opened yet; null otherwise. A ticket of a batch before the one on sale is already taken: the conditional update
    /// rejects it as unavailable.
    /// </summary>
    private async Task<IReadOnlyList<ReserveCandidate>?> GetSeatTicketsOnSaleAsync(
        Guid eventId, IReadOnlyCollection<Guid> ticketIds, DateTime now, CancellationToken cancellationToken)
    {
        if (ticketIds.Count == 0)
        {
            return [];
        }

        var candidates = await bookingRepository.GetReserveCandidatesAsync(ticketIds, cancellationToken);
        if (candidates.Count != ticketIds.Count || candidates.Any(c => c.EventId != eventId || c.SeatId is null))
        {
            return null;
        }

        var stocks = await ticketRepository.GetBatchStocksAsync(eventId, now, cancellationToken: cancellationToken);
        var batchNumbers = stocks.ToDictionary(b => b.BatchId, b => b.Number);
        var currentBatches = stocks
            .Where(b => b.Available > 0)
            .GroupBy(b => b.SectionId)
            .ToDictionary(g => g.Key, g => g.Min(b => b.Number));

        var onSale = candidates.All(c =>
            !currentBatches.TryGetValue(c.SectionId, out var current) || batchNumbers[c.BatchId] <= current);

        return onSale ? candidates : null;
    }

    private async Task<ServiceResult<BookingResponse>> ToResponseAsync(Booking booking, CancellationToken cancellationToken)
    {
        var items = await bookingRepository.GetItemDetailsAsync(booking.Id, cancellationToken);
        return ServiceResult<BookingResponse>.Success(BookingResponse.From(booking, items));
    }

    private static ServiceResult<BookingResponse> Fail(ErrorCode code) => ServiceResult<BookingResponse>.Failure(code);
}
