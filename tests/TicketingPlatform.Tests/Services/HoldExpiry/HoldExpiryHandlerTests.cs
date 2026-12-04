using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ticketing_platform.Common.Telemetry;
using ticketing_platform.Data.Security;
using ticketing_platform.DTOs;
using ticketing_platform.Models;
using ticketing_platform.Repositories;
using ticketing_platform.Services;
using ticketing_platform.Services.HoldExpiry;
using ticketing_platform.Services.Locking;
using ticketing_platform.Services.Payments;
using ticketing_platform.Services.SeatChanges;
using TicketingPlatform.Tests.Common;

namespace TicketingPlatform.Tests.Services.HoldExpiry;

/// <summary>
/// What the hold expiry consumer does with each booking: only a pending, due booking expires, with the same rules as
/// the lazy expiration. The consumer itself (queues, redelivery) runs against a real RabbitMQ in
/// Integration/RabbitMqHoldExpiryTests.
/// </summary>
public class HoldExpiryHandlerTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private const string ChargeId = "pi_123";

    private readonly Mock<IBookingRepository> _bookings = new();
    private readonly Mock<IPaymentRepository> _payments = new();
    private readonly Mock<IPaymentProvider> _provider = new();
    private readonly Mock<ITicketLockService> _ticketLock = new();
    private readonly Mock<ISeatChangePublisher> _seatChanges = new();
    private readonly Mock<IDbContextTransaction> _transaction = new();
    private readonly DbAccessContext _access = new();
    private readonly TestMeterFactory _meterFactory = new();
    private readonly HoldExpiryHandler _handler;

    public HoldExpiryHandlerTests()
    {
        var time = new Mock<TimeProvider>();
        time.Setup(t => t.GetUtcNow()).Returns(Now);

        _bookings.Setup(b => b.BeginTransactionAsync(It.IsAny<CancellationToken>())).ReturnsAsync(_transaction.Object);
        _bookings
            .Setup(b => b.ReleaseTicketsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        var metrics = new TicketingMetrics(_meterFactory);
        var holds = new BookingHolds(
            _bookings.Object, _payments.Object, _provider.Object, _ticketLock.Object, _seatChanges.Object,
            metrics, NullLogger<BookingHolds>.Instance);
        _handler = new HoldExpiryHandler(
            _access, _bookings.Object, holds, time.Object, metrics, NullLogger<HoldExpiryHandler>.Instance);
    }

    public void Dispose() => _meterFactory.Dispose();

    private MetricCollector<long> Counter(string name) => new(_meterFactory, TicketingMetrics.MeterName, name);

    private Booking GivenBooking(BookingStatus status = BookingStatus.Pending, DateTime? expiresAt = null)
    {
        var booking = new Booking
        {
            UserId = Guid.NewGuid(),
            EventId = Guid.NewGuid(),
            Status = status,
            TotalAmount = 550m,
            ExpiresAt = expiresAt ?? Now.UtcDateTime.AddSeconds(-5),
            CreatedAt = Now.UtcDateTime.AddMinutes(-10),
            Items = [new BookingItem { TicketId = Guid.NewGuid(), Price = 275m }]
        };
        _bookings.Setup(b => b.GetByIdAsync(booking.Id, It.IsAny<CancellationToken>())).ReturnsAsync(booking);
        return booking;
    }

    private void GivenPendingPayment(Booking booking, ChargeStatus cancelAnswer)
    {
        var payment = new Payment { BookingId = booking.Id, Amount = booking.TotalAmount, Currency = "brl", ProviderPaymentId = ChargeId };
        _payments.Setup(p => p.GetActiveForBookingAsync(booking.Id, It.IsAny<CancellationToken>())).ReturnsAsync(payment);
        _payments.Setup(p => p.MarkCancelledAsync(payment.Id, It.IsAny<DateTime>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _provider
            .Setup(p => p.CancelChargeAsync(ChargeId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Charge(ChargeId, "secret", cancelAnswer, payment.Amount, "brl"));
    }

    private void VerifyNothingReleased()
    {
        _bookings.Verify(b => b.ReleaseTicketsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _seatChanges.Verify(p => p.Publish(It.IsAny<SeatChange>()), Times.Never);
    }

    // ---- Expired ----

    [Fact]
    public async Task Handle_ExpiresTheBooking_AndAnnouncesTheReleasedSeats()
    {
        var booking = GivenBooking();
        var seat = new ReleasedTicket(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        _bookings.Setup(b => b.ReleaseTicketsAsync(booking.Id, It.IsAny<CancellationToken>())).ReturnsAsync([seat]);
        SeatChange? published = null;
        _seatChanges.Setup(p => p.Publish(It.IsAny<SeatChange>())).Callback((SeatChange change) => published = change);
        using var expired = Counter("ticketing.bookings.expired");
        using var processed = Counter("ticketing.hold_expiry.processed");
        using var lag = new MetricCollector<double>(_meterFactory, TicketingMetrics.MeterName, "ticketing.hold_expiry.lag");

        var outcome = await _handler.HandleAsync(booking.Id, CancellationToken.None);

        Assert.Equal(HoldExpiryOutcome.Expired, outcome);
        Assert.Equal(BookingStatus.Expired, booking.Status);
        _transaction.Verify(t => t.CommitAsync(It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal(booking.EventId, published!.EventId);
        Assert.Equal(
            [new SeatChangeItem(seat.SectionId, seat.SeatId!.Value, seat.TicketId, SeatAvailability.Available)],
            published.Seats);
        Assert.Single(expired.GetMeasurementSnapshot());
        Assert.Equal("expired", Assert.Single(processed.GetMeasurementSnapshot()).Tags["outcome"]);
        Assert.Equal(5, Assert.Single(lag.GetMeasurementSnapshot()).Value);
    }

    [Fact]
    public async Task Handle_ActsAsSystem_BeforeReadingTheBooking()
    {
        var booking = GivenBooking();
        _bookings
            .Setup(b => b.GetByIdAsync(booking.Id, It.IsAny<CancellationToken>()))
            .Callback(() => Assert.True(_access.IsSystem))
            .ReturnsAsync(booking);

        await _handler.HandleAsync(booking.Id, CancellationToken.None);

        Assert.True(_access.IsSystem);
    }

    [Fact]
    public async Task Handle_CancelsThePendingPayment_BeforeReleasing()
    {
        var booking = GivenBooking();
        GivenPendingPayment(booking, ChargeStatus.Cancelled);

        var outcome = await _handler.HandleAsync(booking.Id, CancellationToken.None);

        Assert.Equal(HoldExpiryOutcome.Expired, outcome);
        _provider.Verify(p => p.CancelChargeAsync(ChargeId, It.IsAny<CancellationToken>()), Times.Once);
        _bookings.Verify(b => b.ReleaseTicketsAsync(booking.Id, It.IsAny<CancellationToken>()), Times.Once);
    }

    // ---- Left alone ----

    [Fact]
    public async Task Handle_ReturnsNotFound_ForAMissingBooking()
    {
        using var processed = Counter("ticketing.hold_expiry.processed");

        var outcome = await _handler.HandleAsync(Guid.NewGuid(), CancellationToken.None);

        Assert.Equal(HoldExpiryOutcome.NotFound, outcome);
        Assert.Equal("not_found", Assert.Single(processed.GetMeasurementSnapshot()).Tags["outcome"]);
        VerifyNothingReleased();
    }

    [Theory]
    [InlineData(BookingStatus.Confirmed)]
    [InlineData(BookingStatus.Cancelled)]
    [InlineData(BookingStatus.Expired)]
    public async Task Handle_LeavesASettledBookingAlone(BookingStatus status)
    {
        var booking = GivenBooking(status);

        var outcome = await _handler.HandleAsync(booking.Id, CancellationToken.None);

        Assert.Equal(HoldExpiryOutcome.Settled, outcome);
        Assert.Equal(status, booking.Status);
        VerifyNothingReleased();
    }

    [Fact]
    public async Task Handle_LeavesABookingAlone_BeforeItsHoldEnds()
    {
        var booking = GivenBooking(expiresAt: Now.UtcDateTime.AddSeconds(30));

        var outcome = await _handler.HandleAsync(booking.Id, CancellationToken.None);

        Assert.Equal(HoldExpiryOutcome.NotDue, outcome);
        Assert.Equal(BookingStatus.Pending, booking.Status);
        VerifyNothingReleased();
    }

    [Fact]
    public async Task Handle_LeavesTheBookingToTheWebhook_WhenItsPaymentWasPaid()
    {
        var booking = GivenBooking();
        GivenPendingPayment(booking, ChargeStatus.Succeeded);
        using var expired = Counter("ticketing.bookings.expired");

        var outcome = await _handler.HandleAsync(booking.Id, CancellationToken.None);

        Assert.Equal(HoldExpiryOutcome.PaymentInProgress, outcome);
        Assert.Equal(BookingStatus.Pending, booking.Status);
        Assert.Empty(expired.GetMeasurementSnapshot());
        VerifyNothingReleased();
    }

    [Fact]
    public async Task Handle_ReturnsSettled_WhenAnotherRequestChangedTheBookingFirst()
    {
        var booking = GivenBooking();
        _bookings
            .Setup(b => b.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new DbUpdateConcurrencyException("xmin changed"));

        var outcome = await _handler.HandleAsync(booking.Id, CancellationToken.None);

        Assert.Equal(HoldExpiryOutcome.Settled, outcome);
        _transaction.Verify(t => t.CommitAsync(It.IsAny<CancellationToken>()), Times.Never);
        _seatChanges.Verify(p => p.Publish(It.IsAny<SeatChange>()), Times.Never);
    }

    [Fact]
    public async Task Handle_LetsOtherErrorsThrough_SoTheMessageIsRetried()
    {
        var booking = GivenBooking();
        _bookings
            .Setup(b => b.GetByIdAsync(booking.Id, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("database down"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => _handler.HandleAsync(booking.Id, CancellationToken.None));
    }
}
