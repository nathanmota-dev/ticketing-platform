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
}
