using ticketing_platform.Common;
using ticketing_platform.Common.Telemetry;
using ticketing_platform.DTOs;
using ticketing_platform.Models;
using ticketing_platform.Repositories;
using ticketing_platform.Services.Locking;
using ticketing_platform.Services.Payments;
using ticketing_platform.Services.Security;

namespace ticketing_platform.Services;

public sealed class BookingService(
    IBookingRepository bookingRepository,
    IEventRepository eventRepository,
    IVenueRepository venueRepository,
    ITicketRepository ticketRepository,
    IPaymentService paymentService,
    ITicketLockService ticketLock,
    TimeProvider timeProvider,
    TicketingMetrics metrics,
    ILogger<BookingService> logger) : IBookingService
{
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
            var lockResult = await ticketLock.TryAcquireAsync(request.TicketIds, lockOwner, Booking.HoldDuration);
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

            if (invalidSection || !await AreSeatTicketsOnSaleAsync(ev.Id, request.TicketIds, now, cancellationToken))
            {
                return Fail(ErrorCode.InvalidTickets);
            }

            var booking = new Booking
            {
                Id = lockOwner.BookingId,
                UserId = caller.UserId,
                EventId = ev.Id,
                Event = ev,
                ExpiresAt = now + Booking.HoldDuration,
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

    public async Task<ServiceResult<BookingResponse>> ConfirmAsync(
        Guid id, CurrentUser caller, ConfirmBookingRequest request, CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;

        var booking = await GetAccessibleAsync(id, caller, cancellationToken);
        if (booking is null)
        {
            return Fail(ErrorCode.BookingNotFound);
        }

        if (await ExpireIfDueAsync(booking, now, cancellationToken))
        {
            return Fail(ErrorCode.BookingExpired);
        }

        if (booking.Status != BookingStatus.Pending)
        {
            return Fail(ErrorCode.InvalidBookingStatus);
        }

        if (booking.Event.Status != EventStatus.Published)
        {
            return Fail(ErrorCode.InvalidEventStatus);
        }

        await using var transaction = await bookingRepository.BeginTransactionAsync(cancellationToken);

        // Selling first locks the ticket rows until the commit. Fewer rows means another confirm or cancel of this
        // booking got there first; the booking's row version would catch it too, but only after the charge.
        var sold = await bookingRepository.SellTicketsAsync(booking.Id, cancellationToken);
        if (sold != booking.Items.Count)
        {
            return Fail(ErrorCode.Conflict);
        }

        var details = request.PaymentDetails!;
        var payment = await paymentService.ChargeAsync(
            booking.Id, booking.TotalAmount, new PaymentDetails(details.CardNumber, details.HolderName), cancellationToken);

        if (!payment.Approved)
        {
            metrics.PaymentDeclined();
            logger.LogInformation("Payment declined for booking {BookingId}", booking.Id);
            return Fail(ErrorCode.PaymentDeclined);
        }

        booking.Status = BookingStatus.Confirmed;
        booking.ConfirmedAt = now;
        booking.PaymentReference = payment.Reference;
        await bookingRepository.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        // The tickets are sold: the database refuses them from now on, so the lock has nothing left to filter.
        await UnlockAsync(booking);

        metrics.BookingConfirmed();
        logger.LogInformation("Booking {BookingId} confirmed by user {UserId}", booking.Id, caller.UserId);

        return await ToResponseAsync(booking, cancellationToken);
    }

    public async Task<ServiceResult<BookingResponse>> CancelAsync(
        Guid id, CurrentUser caller, CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;

        var booking = await GetAccessibleAsync(id, caller, cancellationToken);
        if (booking is null)
        {
            return Fail(ErrorCode.BookingNotFound);
        }

        if (await ExpireIfDueAsync(booking, now, cancellationToken))
        {
            return Fail(ErrorCode.BookingExpired);
        }

        if (booking.Status != BookingStatus.Pending)
        {
            return Fail(ErrorCode.InvalidBookingStatus);
        }

        await ReleaseAsync(booking, BookingStatus.Cancelled, cancellationToken);

        metrics.BookingCancelled();
        logger.LogInformation("Booking {BookingId} cancelled by user {UserId}", booking.Id, caller.UserId);

        return await ToResponseAsync(booking, cancellationToken);
    }

    public async Task<ServiceResult<BookingResponse>> GetByIdAsync(
        Guid id, CurrentUser caller, CancellationToken cancellationToken = default)
    {
        var booking = await GetAccessibleAsync(id, caller, cancellationToken);
        if (booking is null)
        {
            return Fail(ErrorCode.BookingNotFound);
        }

        await ExpireIfDueAsync(booking, timeProvider.GetUtcNow().UtcDateTime, cancellationToken);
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
    /// Whether every ticket exists, is a seat of the event, and isn't of a batch that hasn't opened yet. A ticket of
    /// a batch before the one on sale is already taken: the conditional update rejects it as unavailable.
    /// </summary>
    private async Task<bool> AreSeatTicketsOnSaleAsync(
        Guid eventId, IReadOnlyCollection<Guid> ticketIds, DateTime now, CancellationToken cancellationToken)
    {
        if (ticketIds.Count == 0)
        {
            return true;
        }

        var candidates = await bookingRepository.GetReserveCandidatesAsync(ticketIds, cancellationToken);
        if (candidates.Count != ticketIds.Count || candidates.Any(c => c.EventId != eventId || c.SeatId is null))
        {
            return false;
        }

        var stocks = await ticketRepository.GetBatchStocksAsync(eventId, now, cancellationToken: cancellationToken);
        var batchNumbers = stocks.ToDictionary(b => b.BatchId, b => b.Number);
        var currentBatches = stocks
            .Where(b => b.Available > 0)
            .GroupBy(b => b.SectionId)
            .ToDictionary(g => g.Key, g => g.Min(b => b.Number));

        return candidates.All(c =>
            !currentBatches.TryGetValue(c.SectionId, out var current) || batchNumbers[c.BatchId] <= current);
    }

    /// <summary>The booking when the caller is its user or an admin; null otherwise, so others can't tell it exists.</summary>
    private async Task<Booking?> GetAccessibleAsync(Guid id, CurrentUser caller, CancellationToken cancellationToken)
    {
        var booking = await bookingRepository.GetByIdAsync(id, cancellationToken);
        return booking is not null && caller.CanManage(booking.UserId) ? booking : null;
    }

    /// <summary>Marks a pending booking whose hold ran out as expired and frees its tickets. Returns whether it did.</summary>
    private async Task<bool> ExpireIfDueAsync(Booking booking, DateTime now, CancellationToken cancellationToken)
    {
        if (!booking.IsDue(now))
        {
            return false;
        }

        await ReleaseAsync(booking, BookingStatus.Expired, cancellationToken);
        metrics.BookingExpired();
        logger.LogInformation("Booking {BookingId} expired", booking.Id);
        return true;
    }

    /// <summary>Puts the tickets the booking still holds back on sale and moves it to <paramref name="status"/>.</summary>
    private async Task ReleaseAsync(Booking booking, BookingStatus status, CancellationToken cancellationToken)
    {
        await using var transaction = await bookingRepository.BeginTransactionAsync(cancellationToken);

        await bookingRepository.ReleaseTicketsAsync(booking.Id, cancellationToken);
        booking.Status = status;
        await bookingRepository.SaveChangesAsync(cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        await UnlockAsync(booking);
    }

    /// <summary>Releases the booking's ticket lock in Redis. Best effort: the TTL removes whatever this misses.</summary>
    private Task UnlockAsync(Booking booking) =>
        ticketLock.ReleaseAsync(
            booking.Items.Select(i => i.TicketId).ToList(), new TicketLockOwner(booking.UserId, booking.Id));

    private async Task<ServiceResult<BookingResponse>> ToResponseAsync(Booking booking, CancellationToken cancellationToken)
    {
        var items = await bookingRepository.GetItemDetailsAsync(booking.Id, cancellationToken);
        return ServiceResult<BookingResponse>.Success(BookingResponse.From(booking, items));
    }

    private static ServiceResult<BookingResponse> Fail(ErrorCode code) => ServiceResult<BookingResponse>.Failure(code);
}
