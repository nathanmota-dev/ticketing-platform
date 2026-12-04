using System.Diagnostics.Metrics;

namespace ticketing_platform.Common.Telemetry;

/// <summary>
/// Business metrics, exported by OpenTelemetry to Prometheus (see <c>Docs/observabilidade.md</c>). HTTP latency and
/// database calls are already measured by the ASP.NET Core and Npgsql instrumentation, so only domain events live here.
/// Never tag them with ids (user, booking, event): every distinct value is a new time series.
/// </summary>
public sealed class TicketingMetrics
{
    public const string MeterName = "TicketingPlatform";

    private readonly Counter<long> _bookingsReserved;
    private readonly Counter<long> _ticketsReserved;
    private readonly Counter<long> _reserveConflicts;
    private readonly Counter<long> _bookingsConfirmed;
    private readonly Counter<long> _paymentsCreated;
    private readonly Counter<long> _paymentsSucceeded;
    private readonly Counter<long> _paymentsFailed;
    private readonly Counter<long> _paymentsCancelled;
    private readonly Counter<long> _paymentsRefundedLate;
    private readonly Counter<long> _bookingsCancelled;
    private readonly Counter<long> _bookingsExpired;
    private readonly Counter<long> _ticketLockConflicts;
    private readonly Counter<long> _ticketLockUnavailable;
    private readonly Counter<long> _eventCacheHits;
    private readonly Counter<long> _eventCacheMisses;
    private readonly Counter<long> _eventCacheUnavailable;
    private readonly Counter<long> _rateLimitRejected;
    private readonly Counter<long> _rateLimitUnavailable;
    private readonly Counter<long> _seatChangesPublished;
    private readonly Counter<long> _seatChangesDropped;
    private readonly Counter<long> _seatChangesDelivered;
    private readonly Counter<long> _seatStreamResyncs;
    private readonly UpDownCounter<long> _seatStreamClients;
    private readonly Counter<long> _waitingQueueJoined;
    private readonly Counter<long> _waitingQueueAdmitted;
    private readonly Counter<long> _waitingQueuePassRequired;
    private readonly Counter<long> _waitingQueueUnavailable;
    private readonly Counter<long> _holdExpiryScheduled;
    private readonly Counter<long> _holdExpiryDropped;
    private readonly Counter<long> _holdExpiryProcessed;
    private readonly Histogram<double> _holdExpiryLag;

    public TicketingMetrics(IMeterFactory meterFactory)
    {
        var meter = meterFactory.Create(MeterName);

        _bookingsReserved = meter.CreateCounter<long>(
            "ticketing.bookings.reserved", "{booking}", "Bookings that held their tickets.");
        _ticketsReserved = meter.CreateCounter<long>(
            "ticketing.bookings.tickets_reserved", "{ticket}", "Tickets held by new bookings.");
        _reserveConflicts = meter.CreateCounter<long>(
            "ticketing.bookings.reserve_conflicts", "{booking}",
            "Reserves refused because another booking took the tickets first.");
        _bookingsConfirmed = meter.CreateCounter<long>(
            "ticketing.bookings.confirmed", "{booking}", "Bookings paid and confirmed.");
        _paymentsCreated = meter.CreateCounter<long>(
            "ticketing.payments.created", "{payment}", "Payments created at the provider by a checkout.");
        _paymentsSucceeded = meter.CreateCounter<long>(
            "ticketing.payments.succeeded", "{payment}", "Payments the provider confirmed by webhook.");
        _paymentsFailed = meter.CreateCounter<long>(
            "ticketing.payments.failed", "{attempt}",
            "Payment attempts the provider declined (or Pix codes that expired); the payment can still be paid.");
        _paymentsCancelled = meter.CreateCounter<long>(
            "ticketing.payments.cancelled", "{payment}",
            "Payments cancelled before being paid (booking cancelled or expired).");
        _paymentsRefundedLate = meter.CreateCounter<long>(
            "ticketing.payments.refunded_late", "{payment}",
            "Payments that arrived after the booking lost its tickets, and were refunded.");
        _bookingsCancelled = meter.CreateCounter<long>(
            "ticketing.bookings.cancelled", "{booking}", "Bookings cancelled by their user.");
        _bookingsExpired = meter.CreateCounter<long>(
            "ticketing.bookings.expired", "{booking}", "Bookings whose hold ran out before confirmation.");
        _ticketLockConflicts = meter.CreateCounter<long>(
            "ticketing.ticket_lock.conflicts", "{booking}",
            "Reserves refused by the ticket lock in Redis, before reaching the database.");
        _ticketLockUnavailable = meter.CreateCounter<long>(
            "ticketing.ticket_lock.unavailable", "{call}",
            "Ticket lock calls that couldn't reach Redis (the reserve falls back to the database).");
        _eventCacheHits = meter.CreateCounter<long>(
            "ticketing.event_cache.hits", "{read}", "Public event reads answered by the cache in Redis.");
        _eventCacheMisses = meter.CreateCounter<long>(
            "ticketing.event_cache.misses", "{read}", "Public event reads not in the cache, answered by the database.");
        _eventCacheUnavailable = meter.CreateCounter<long>(
            "ticketing.event_cache.unavailable", "{call}",
            "Event cache calls that couldn't reach Redis (reads fall back to the database).");
        _rateLimitRejected = meter.CreateCounter<long>(
            "ticketing.rate_limit.rejected", "{request}", "Requests refused by the per-user rate limit, by policy.");
        _rateLimitUnavailable = meter.CreateCounter<long>(
            "ticketing.rate_limit.unavailable", "{request}",
            "Rate limit checks that couldn't reach Redis (the request went on).");
        _seatChangesPublished = meter.CreateCounter<long>(
            "ticketing.seat_changes.published", "{change}", "Seat changes published after a reserve or a release.");
        _seatChangesDropped = meter.CreateCounter<long>(
            "ticketing.seat_changes.dropped", "{change}",
            "Seat changes lost on the way (publish buffer full, broker down, or an unreadable message), by reason.");
        _seatChangesDelivered = meter.CreateCounter<long>(
            "ticketing.seat_changes.delivered", "{delivery}", "Seat changes handed to SSE clients of this instance.");
        _seatStreamResyncs = meter.CreateCounter<long>(
            "ticketing.seat_stream.resyncs", "{client}", "SSE clients told to reload the seat map, by reason.");
        _seatStreamClients = meter.CreateUpDownCounter<long>(
            "ticketing.seat_stream.clients", "{client}", "SSE clients connected to this instance's seat stream.");
        _waitingQueueJoined = meter.CreateCounter<long>(
            "ticketing.waiting_queue.joined", "{user}", "Users who joined the waiting queue (admitted at once or not).");
        _waitingQueueAdmitted = meter.CreateCounter<long>(
            "ticketing.waiting_queue.admitted", "{user}", "Users given a pass of the waiting queue.");
        _waitingQueuePassRequired = meter.CreateCounter<long>(
            "ticketing.waiting_queue.pass_required", "{request}", "Reserves refused because the user had no pass.");
        _waitingQueueUnavailable = meter.CreateCounter<long>(
            "ticketing.waiting_queue.unavailable", "{call}",
            "Waiting queue calls that couldn't reach Redis (the user went on as admitted).");
        _holdExpiryScheduled = meter.CreateCounter<long>(
            "ticketing.hold_expiry.scheduled", "{booking}", "Hold expiry messages queued after a reserve.");
        _holdExpiryDropped = meter.CreateCounter<long>(
            "ticketing.hold_expiry.dropped", "{message}",
            "Hold expiry messages lost (publish buffer full, broker down, unreadable, or failed twice), by reason. " +
            "The lazy expiration covers them.");
        _holdExpiryProcessed = meter.CreateCounter<long>(
            "ticketing.hold_expiry.processed", "{message}", "Hold expiry messages handled by the consumer, by outcome.");
        _holdExpiryLag = meter.CreateHistogram<double>(
            "ticketing.hold_expiry.lag", "s",
            "How long after its hold ran out a pending booking was handled by the hold expiry consumer.",
            advice: new InstrumentAdvice<double> { HistogramBucketBoundaries = [0.5, 1, 2.5, 5, 10, 30, 60, 300] });
    }

    public void BookingReserved(int ticketCount)
    {
        _bookingsReserved.Add(1);
        _ticketsReserved.Add(ticketCount);
    }

    public void ReserveConflict() => _reserveConflicts.Add(1);

    public void BookingConfirmed() => _bookingsConfirmed.Add(1);

    public void PaymentCreated() => _paymentsCreated.Add(1);

    public void PaymentSucceeded() => _paymentsSucceeded.Add(1);

    public void PaymentFailed() => _paymentsFailed.Add(1);

    public void PaymentCancelled() => _paymentsCancelled.Add(1);

    public void PaymentRefundedLate() => _paymentsRefundedLate.Add(1);

    public void BookingCancelled() => _bookingsCancelled.Add(1);

    public void BookingExpired() => _bookingsExpired.Add(1);

    public void TicketLockConflict() => _ticketLockConflicts.Add(1);

    public void TicketLockUnavailable() => _ticketLockUnavailable.Add(1);

    /// <param name="kind">What was read: <c>details</c> or <c>list</c> (a fixed set, never an id).</param>
    public void EventCacheHit(string kind) => _eventCacheHits.Add(1, KindTag(kind));

    /// <param name="kind">What was read: <c>details</c> or <c>list</c>.</param>
    public void EventCacheMiss(string kind) => _eventCacheMisses.Add(1, KindTag(kind));

    /// <param name="kind">What was called: <c>details</c>, <c>list</c> or <c>invalidate</c>.</param>
    public void EventCacheUnavailable(string kind) => _eventCacheUnavailable.Add(1, KindTag(kind));

    private static KeyValuePair<string, object?> KindTag(string kind) => new("kind", kind);

    public void RateLimitRejected(string policy) => _rateLimitRejected.Add(1, new KeyValuePair<string, object?>("policy", policy));

    public void RateLimitUnavailable() => _rateLimitUnavailable.Add(1);

    public void SeatChangePublished() => _seatChangesPublished.Add(1);

    /// <param name="reason"><c>buffer_full</c>, <c>broker_unavailable</c> or <c>invalid_message</c>.</param>
    public void SeatChangeDropped(string reason) =>
        _seatChangesDropped.Add(1, new KeyValuePair<string, object?>("reason", reason));

    public void SeatChangeDelivered(int clients) => _seatChangesDelivered.Add(clients);

    /// <param name="reason"><c>slow_client</c> or <c>broker_reconnected</c>.</param>
    /// <param name="clients">How many clients were told.</param>
    public void SeatChangeResync(string reason, int clients) =>
        _seatStreamResyncs.Add(clients, new KeyValuePair<string, object?>("reason", reason));

    public void SeatStreamSubscribed() => _seatStreamClients.Add(1);

    public void SeatStreamUnsubscribed() => _seatStreamClients.Add(-1);

    public void WaitingQueueJoined() => _waitingQueueJoined.Add(1);

    public void WaitingQueueAdmitted(long users) => _waitingQueueAdmitted.Add(users);

    public void WaitingQueuePassRequired() => _waitingQueuePassRequired.Add(1);

    public void WaitingQueueUnavailable() => _waitingQueueUnavailable.Add(1);

    public void HoldExpiryScheduled() => _holdExpiryScheduled.Add(1);

    /// <param name="reason"><c>buffer_full</c>, <c>broker_unavailable</c>, <c>invalid_message</c> or <c>failed</c>.</param>
    public void HoldExpiryDropped(string reason) =>
        _holdExpiryDropped.Add(1, new KeyValuePair<string, object?>("reason", reason));

    /// <param name="outcome">What the consumer found (a fixed set, see <c>HoldExpiryOutcome</c>).</param>
    public void HoldExpiryProcessed(string outcome) =>
        _holdExpiryProcessed.Add(1, new KeyValuePair<string, object?>("outcome", outcome));

    public void HoldExpiryLag(TimeSpan lag) => _holdExpiryLag.Record(Math.Max(lag.TotalSeconds, 0));
}
