using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ticketing_platform.Common;
using ticketing_platform.Common.Telemetry;
using ticketing_platform.Data.Security;
using ticketing_platform.Models;
using ticketing_platform.Repositories;
using ticketing_platform.Services;
using ticketing_platform.Services.Locking;
using ticketing_platform.Services.Payments;
using ticketing_platform.Services.SeatChanges;
using ticketing_platform.Services.Security;
using TicketingPlatform.Tests.Common;
using ticketing_platform.Services.WaitingQueue;

namespace TicketingPlatform.Tests.Services.Payments;

/// <summary>
/// Checkout and webhook rules, with the provider mocked. The concurrency of the checkout and the late webhook run
/// against a real PostgreSQL in Integration/BookingConcurrencyTests.
/// </summary>
public class PaymentServiceTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly CurrentUser Buyer = new(Guid.NewGuid(), IsAdmin: false);
    private static readonly CurrentUser OtherUser = new(Guid.NewGuid(), IsAdmin: false);
    private static readonly CurrentUser Admin = new(Guid.NewGuid(), IsAdmin: true);
    private const string ChargeId = "pi_123";
    private const string Secret = "pi_123_secret_456";

    private readonly Mock<IPaymentProvider> _provider = new();
    private readonly Mock<IPaymentRepository> _payments = new();
    private readonly Mock<IBookingRepository> _bookings = new();
    private readonly Mock<ITicketLockService> _ticketLock = new();
    private readonly Mock<IDbContextTransaction> _transaction = new();
    private readonly Mock<ISeatChangePublisher> _seatChanges = new();
    private readonly Mock<IWaitingQueue> _waitingQueue = new();
    private readonly TestMeterFactory _meterFactory = new();
    private readonly DbAccessContext _dbAccess = new();
    private readonly PaymentService _service;

    public PaymentServiceTests()
    {
        var time = new Mock<TimeProvider>();
        time.Setup(t => t.GetUtcNow()).Returns(Now);

        _bookings.Setup(b => b.BeginTransactionAsync(It.IsAny<CancellationToken>())).ReturnsAsync(_transaction.Object);
        _bookings
            .Setup(b => b.ReleaseTicketsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        _payments.Setup(p => p.TryInsertAsync(It.IsAny<Payment>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _payments.Setup(p => p.MarkSucceededAsync(It.IsAny<Guid>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _provider.Setup(p => p.Name).Returns("fake");
        _provider.Setup(p => p.PublicKey).Returns("pk_test_123");
        _provider
            .Setup(p => p.CreateChargeAsync(It.IsAny<CreateChargeInput>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((CreateChargeInput input, CancellationToken _) =>
                new Charge(ChargeId, Secret, ChargeStatus.Pending, input.Amount, input.Currency));
        _provider
            .Setup(p => p.GetChargeAsync(ChargeId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Charge(ChargeId, Secret, ChargeStatus.Pending, 550m, "brl"));

        var metrics = new TicketingMetrics(_meterFactory);
        var holds = new BookingHolds(
            _bookings.Object, _payments.Object, _provider.Object, _ticketLock.Object, _seatChanges.Object,
            metrics, NullLogger<BookingHolds>.Instance);
        _service = new PaymentService(
            _provider.Object, _payments.Object, _bookings.Object, holds, _waitingQueue.Object, _dbAccess, time.Object, metrics,
            NullLogger<PaymentService>.Instance);
    }

    public void Dispose() => _meterFactory.Dispose();

    private MetricCollector<long> Counter(string name) => new(_meterFactory, TicketingMetrics.MeterName, name);

    private static long Total(MetricCollector<long> counter) => counter.GetMeasurementSnapshot().Sum(m => m.Value);

    private Booking GivenBooking(
        CurrentUser owner, BookingStatus status = BookingStatus.Pending, DateTime? expiresAt = null,
        EventStatus eventStatus = EventStatus.Published, decimal total = 550m, int items = 2)
    {
        var ev = new Event { Name = "Show", Category = "show", Status = eventStatus, StartsAt = Now.UtcDateTime.AddDays(30) };
        var booking = new Booking
        {
            UserId = owner.UserId,
            EventId = ev.Id,
            Event = ev,
            Status = status,
            TotalAmount = total,
            ExpiresAt = expiresAt ?? Now.UtcDateTime.AddMinutes(5),
            CreatedAt = Now.UtcDateTime.AddMinutes(-5),
            Items = Enumerable.Range(0, items).Select(_ => new BookingItem { TicketId = Guid.NewGuid(), Price = total / items }).ToList()
        };
        _bookings.Setup(b => b.GetByIdAsync(booking.Id, It.IsAny<CancellationToken>())).ReturnsAsync(booking);
        _bookings.Setup(b => b.SellTicketsAsync(booking.Id, It.IsAny<CancellationToken>())).ReturnsAsync(items);
        return booking;
    }

    private Payment GivenPayment(Booking booking, string? providerId = ChargeId, PaymentStatus status = PaymentStatus.Pending)
    {
        var payment = new Payment
        {
            BookingId = booking.Id,
            Amount = booking.TotalAmount,
            Currency = "brl",
            ProviderPaymentId = providerId,
            Status = status
        };
        _payments.Setup(p => p.GetActiveForBookingAsync(booking.Id, It.IsAny<CancellationToken>())).ReturnsAsync(payment);
        if (providerId is not null)
        {
            _payments.Setup(p => p.GetByProviderIdAsync(providerId, It.IsAny<CancellationToken>())).ReturnsAsync(payment);
        }

        _payments.Setup(p => p.GetByIdAsync(payment.Id, It.IsAny<CancellationToken>())).ReturnsAsync(payment);
        return payment;
    }

    private void GivenWebhook(PaymentEvent? paymentEvent) =>
        _provider.Setup(p => p.ParseWebhook("payload", "signature")).Returns(paymentEvent);

    private static PaymentEvent Paid(Payment payment, decimal? amount = null, string currency = "brl") =>
        new(PaymentEventType.Succeeded, ChargeId, payment.Id, amount ?? payment.Amount, currency, null);

    private void GivenRefund()
    {
        _provider
            .Setup(p => p.RefundAsync(It.IsAny<RefundInput>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Refund("re_123", RefundStatus.Succeeded));
        _payments.Setup(p => p.MarkRefundedAsync(It.IsAny<Guid>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
    }

    private void VerifyNothingCharged() =>
        _provider.Verify(p => p.CreateChargeAsync(It.IsAny<CreateChargeInput>(), It.IsAny<CancellationToken>()), Times.Never);

    private void VerifyNotConfirmed(Booking booking)
    {
        Assert.Equal(BookingStatus.Pending, booking.Status);
        _transaction.Verify(t => t.CommitAsync(It.IsAny<CancellationToken>()), Times.Never);
        _bookings.Verify(b => b.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    // ---- Checkout ----

    [Fact]
    public async Task Checkout_CreatesThePaymentAndTheCharge()
    {
        var booking = GivenBooking(Buyer);
        Payment? inserted = null;
        _payments
            .Setup(p => p.TryInsertAsync(It.IsAny<Payment>(), It.IsAny<CancellationToken>()))
            .Callback((Payment p, CancellationToken _) => inserted = p)
            .ReturnsAsync(true);
        using var created = Counter("ticketing.payments.created");

        var result = await _service.CheckoutAsync(booking.Id, Buyer);

        Assert.True(result.IsSuccess);
        Assert.NotNull(inserted);
        Assert.Equal(booking.Id, inserted.BookingId);
        Assert.Equal(550m, inserted.Amount);
        Assert.Equal("brl", inserted.Currency);
        Assert.Equal(PaymentStatus.Pending, inserted.Status);

        // The payment id is the idempotency key, and the Pix code ends with the hold.
        _provider.Verify(p => p.CreateChargeAsync(
            new CreateChargeInput(inserted.Id, booking.Id, 550m, "brl", booking.ExpiresAt), It.IsAny<CancellationToken>()), Times.Once);
        _payments.Verify(p => p.SetProviderIdAsync(inserted.Id, ChargeId, Now.UtcDateTime, It.IsAny<CancellationToken>()), Times.Once);

        Assert.Equal(inserted.Id, result.Data!.PaymentId);
        Assert.Equal(Secret, result.Data.ClientSecret);
        Assert.Equal("pk_test_123", result.Data.PublishableKey);
        Assert.Equal(550m, result.Data.Amount);
        Assert.Equal("brl", result.Data.Currency);
        Assert.Equal(booking.ExpiresAt, result.Data.ExpiresAt);
        Assert.Equal(1, Total(created));
    }

    [Fact]
    public async Task Checkout_Works_ForAdmin()
    {
        var booking = GivenBooking(Buyer);

        var result = await _service.CheckoutAsync(booking.Id, Admin);

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public async Task Checkout_ReturnsTheSameCharge_WhenThePaymentExists()
    {
        var booking = GivenBooking(Buyer);
        var payment = GivenPayment(booking);
        using var created = Counter("ticketing.payments.created");

        var result = await _service.CheckoutAsync(booking.Id, Buyer);

        Assert.Equal(payment.Id, result.Data!.PaymentId);
        Assert.Equal(Secret, result.Data.ClientSecret);
        _payments.Verify(p => p.TryInsertAsync(It.IsAny<Payment>(), It.IsAny<CancellationToken>()), Times.Never);
        VerifyNothingCharged();
        _payments.Verify(p => p.SetProviderIdAsync(
            It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
        Assert.Equal(0, Total(created));
    }

    [Fact]
    public async Task Checkout_CreatesTheChargeAgainWithTheSameKey_WhenTheProviderFailedBefore()
    {
        var booking = GivenBooking(Buyer);
        var payment = GivenPayment(booking, providerId: null);

        var result = await _service.CheckoutAsync(booking.Id, Buyer);

        Assert.True(result.IsSuccess);
        _provider.Verify(p => p.CreateChargeAsync(
            It.Is<CreateChargeInput>(i => i.PaymentId == payment.Id), It.IsAny<CancellationToken>()), Times.Once);
        _payments.Verify(p => p.SetProviderIdAsync(payment.Id, ChargeId, Now.UtcDateTime, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Checkout_ReturnsThePaymentOfTheOtherCheckout_WhenItInsertedFirst()
    {
        var booking = GivenBooking(Buyer);
        var existing = new Payment { BookingId = booking.Id, Amount = 550m, Currency = "brl", ProviderPaymentId = ChargeId };
        _payments
            .SetupSequence(p => p.GetActiveForBookingAsync(booking.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Payment?)null)
            .ReturnsAsync(existing);
        _payments.Setup(p => p.TryInsertAsync(It.IsAny<Payment>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);
        using var created = Counter("ticketing.payments.created");

        var result = await _service.CheckoutAsync(booking.Id, Buyer);

        Assert.Equal(existing.Id, result.Data!.PaymentId);
        VerifyNothingCharged();
        Assert.Equal(0, Total(created));
    }

    [Fact]
    public async Task Checkout_FailsWithBookingNotFound_ForAnotherUser()
    {
        var booking = GivenBooking(Buyer);

        var result = await _service.CheckoutAsync(booking.Id, OtherUser);

        Assert.Equal(ErrorCode.BookingNotFound, result.Error);
        VerifyNothingCharged();
    }

    [Fact]
    public async Task Checkout_FailsWithBookingExpired_AndReleasesTickets()
    {
        var booking = GivenBooking(Buyer, expiresAt: Now.UtcDateTime.AddSeconds(-1));

        var result = await _service.CheckoutAsync(booking.Id, Buyer);

        Assert.Equal(ErrorCode.BookingExpired, result.Error);
        Assert.Equal(BookingStatus.Expired, booking.Status);
        _bookings.Verify(b => b.ReleaseTicketsAsync(booking.Id, It.IsAny<CancellationToken>()), Times.Once);
        _payments.Verify(p => p.TryInsertAsync(It.IsAny<Payment>(), It.IsAny<CancellationToken>()), Times.Never);
        VerifyNothingCharged();
    }

    [Theory]
    [InlineData(BookingStatus.Confirmed)]
    [InlineData(BookingStatus.Cancelled)]
    [InlineData(BookingStatus.Expired)]
    public async Task Checkout_FailsWithInvalidBookingStatus_WhenNotPending(BookingStatus status)
    {
        var booking = GivenBooking(Buyer, status);

        var result = await _service.CheckoutAsync(booking.Id, Buyer);

        Assert.Equal(ErrorCode.InvalidBookingStatus, result.Error);
        VerifyNothingCharged();
    }

    [Fact]
    public async Task Checkout_FailsWithInvalidEventStatus_WhenEventWasCancelled()
    {
        var booking = GivenBooking(Buyer, eventStatus: EventStatus.Cancelled);

        var result = await _service.CheckoutAsync(booking.Id, Buyer);

        Assert.Equal(ErrorCode.InvalidEventStatus, result.Error);
        VerifyNothingCharged();
    }

    [Fact]
    public async Task Checkout_FailsWithBookingBelowMinimumCharge_WhenTotalIsUnderTheProviderMinimum()
    {
        var booking = GivenBooking(Buyer, total: 0.49m, items: 1);

        var result = await _service.CheckoutAsync(booking.Id, Buyer);

        Assert.Equal(ErrorCode.BookingBelowMinimumCharge, result.Error);
        _payments.Verify(p => p.TryInsertAsync(It.IsAny<Payment>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(59)]
    [InlineData(1)]
    public async Task Checkout_FailsWithHoldTooShort_WithLessThanAMinuteLeft(int secondsLeft)
    {
        var booking = GivenBooking(Buyer, expiresAt: Now.UtcDateTime.AddSeconds(secondsLeft));

        var result = await _service.CheckoutAsync(booking.Id, Buyer);

        Assert.Equal(ErrorCode.HoldTooShort, result.Error);
        _payments.Verify(p => p.TryInsertAsync(It.IsAny<Payment>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Checkout_FailsWithPaymentProviderUnavailable_AndKeepsThePaymentForTheRetry()
    {
        var booking = GivenBooking(Buyer);
        _provider
            .Setup(p => p.CreateChargeAsync(It.IsAny<CreateChargeInput>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new PaymentProviderException("down", new HttpRequestException()));

        var result = await _service.CheckoutAsync(booking.Id, Buyer);

        Assert.Equal(ErrorCode.PaymentProviderUnavailable, result.Error);
        _payments.Verify(p => p.TryInsertAsync(It.IsAny<Payment>(), It.IsAny<CancellationToken>()), Times.Once);
        _payments.Verify(p => p.SetProviderIdAsync(
            It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Checkout_FailsWithConflict_WhenThePaymentAlreadySucceeded()
    {
        var booking = GivenBooking(Buyer);
        GivenPayment(booking, status: PaymentStatus.Succeeded);

        var result = await _service.CheckoutAsync(booking.Id, Buyer);

        Assert.Equal(ErrorCode.Conflict, result.Error);
        _provider.Verify(p => p.GetChargeAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ---- Webhook ----

    [Fact]
    public async Task Webhook_FailsWithInvalidWebhookSignature_AndChangesNothing()
    {
        GivenWebhook(null);

        var result = await _service.HandleWebhookAsync("payload", "signature");

        Assert.Equal(ErrorCode.InvalidWebhookSignature, result.Error);
        Assert.False(_dbAccess.IsSystem);
        _bookings.Verify(b => b.BeginTransactionAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Webhook_ActsAsSystem_OnlyAfterTheSignatureIsValid()
    {
        GivenWebhook(new PaymentEvent(PaymentEventType.Unknown, string.Empty, null, 0, string.Empty, null));

        await _service.HandleWebhookAsync("payload", "signature");

        Assert.True(_dbAccess.IsSystem);
    }

    [Fact]
    public async Task Webhook_IgnoresEventsItDoesNotHandle()
    {
        GivenWebhook(new PaymentEvent(PaymentEventType.Unknown, string.Empty, null, 0, string.Empty, null));

        var result = await _service.HandleWebhookAsync("payload", "signature");

        Assert.True(result.IsSuccess);
        _payments.Verify(p => p.GetByProviderIdAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _bookings.Verify(b => b.BeginTransactionAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Webhook_Paid_SellsTheTicketsAndConfirmsTheBooking()
    {
        var booking = GivenBooking(Buyer);
        var payment = GivenPayment(booking);
        GivenWebhook(Paid(payment));
        using var succeeded = Counter("ticketing.payments.succeeded");
        using var confirmed = Counter("ticketing.bookings.confirmed");

        var result = await _service.HandleWebhookAsync("payload", "signature");

        Assert.True(result.IsSuccess);
        Assert.Equal(BookingStatus.Confirmed, booking.Status);
        Assert.Equal(Now.UtcDateTime, booking.ConfirmedAt);
        _payments.Verify(p => p.MarkSucceededAsync(payment.Id, Now.UtcDateTime, It.IsAny<CancellationToken>()), Times.Once);
        _bookings.Verify(b => b.SellTicketsAsync(booking.Id, It.IsAny<CancellationToken>()), Times.Once);
        _bookings.Verify(b => b.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
        _transaction.Verify(t => t.CommitAsync(It.IsAny<CancellationToken>()), Times.Once);
        _ticketLock.Verify(l => l.ReleaseAsync(
            It.Is<IReadOnlyCollection<Guid>>(ids => ids.SequenceEqual(booking.Items.Select(i => i.TicketId))),
            new TicketLockOwner(booking.UserId, booking.Id)), Times.Once);
        _waitingQueue.Verify(q => q.ReleaseAsync(booking.UserId), Times.Once);
        Assert.Equal(1, Total(succeeded));
        Assert.Equal(1, Total(confirmed));
    }

    [Fact]
    public async Task Webhook_FindsThePaymentByItsId_WhenTheProviderIdWasNotSavedYet()
    {
        var booking = GivenBooking(Buyer);
        var payment = GivenPayment(booking, providerId: null);
        GivenWebhook(Paid(payment));

        var result = await _service.HandleWebhookAsync("payload", "signature");

        Assert.True(result.IsSuccess);
        Assert.Equal(BookingStatus.Confirmed, booking.Status);
    }

    [Fact]
    public async Task Webhook_DeliveredAgain_ChangesNothing()
    {
        var booking = GivenBooking(Buyer);
        var payment = GivenPayment(booking);
        GivenWebhook(Paid(payment));
        _payments.Setup(p => p.MarkSucceededAsync(payment.Id, It.IsAny<DateTime>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);
        using var succeeded = Counter("ticketing.payments.succeeded");

        var result = await _service.HandleWebhookAsync("payload", "signature");

        Assert.True(result.IsSuccess);
        _bookings.Verify(b => b.SellTicketsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        VerifyNotConfirmed(booking);
        Assert.Equal(0, Total(succeeded));
    }

    [Theory]
    [InlineData(549.99, "brl")]
    [InlineData(550.00, "usd")]
    public async Task Webhook_DoesNotSell_WhenTheAmountPaidDoesNotMatch(double amount, string currency)
    {
        var booking = GivenBooking(Buyer);
        var payment = GivenPayment(booking);
        GivenWebhook(Paid(payment, (decimal)amount, currency));

        var result = await _service.HandleWebhookAsync("payload", "signature");

        Assert.True(result.IsSuccess);
        _payments.Verify(p => p.MarkSucceededAsync(It.IsAny<Guid>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
        VerifyNotConfirmed(booking);
    }

    [Fact]
    public async Task Webhook_IgnoresAChargeWithoutPayment()
    {
        GivenWebhook(new PaymentEvent(PaymentEventType.Succeeded, "pi_unknown", null, 550m, "brl", null));

        var result = await _service.HandleWebhookAsync("payload", "signature");

        Assert.True(result.IsSuccess);
        _bookings.Verify(b => b.BeginTransactionAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Webhook_Paid_RollsBackAndRefunds_WhenTheBookingNoLongerHoldsEveryTicket()
    {
        var booking = GivenBooking(Buyer, expiresAt: Now.UtcDateTime.AddMinutes(-1));
        var payment = GivenPayment(booking);
        GivenWebhook(Paid(payment));
        GivenRefund();
        _bookings.Setup(b => b.SellTicketsAsync(booking.Id, It.IsAny<CancellationToken>())).ReturnsAsync(1);
        using var succeeded = Counter("ticketing.payments.succeeded");
        using var refunded = Counter("ticketing.payments.refunded_late");

        var result = await _service.HandleWebhookAsync("payload", "signature");

        Assert.True(result.IsSuccess);
        VerifyNotConfirmed(booking);
        _transaction.Verify(t => t.DisposeAsync(), Times.Once);
        _ticketLock.Verify(l => l.ReleaseAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<TicketLockOwner>()), Times.Never);
        _waitingQueue.Verify(q => q.ReleaseAsync(It.IsAny<Guid>()), Times.Never);
        _provider.Verify(p => p.RefundAsync(
            new RefundInput(payment.Id, ChargeId, payment.Amount), It.IsAny<CancellationToken>()), Times.Once);
        _payments.Verify(p => p.MarkRefundedAsync(payment.Id, Now.UtcDateTime, It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal(0, Total(succeeded));
        Assert.Equal(1, Total(refunded));
    }

    [Fact]
    public async Task Webhook_Paid_Refunds_WhenThePaymentWasCancelled()
    {
        var booking = GivenBooking(Buyer, BookingStatus.Cancelled);
        var payment = GivenPayment(booking, providerId: null, status: PaymentStatus.Cancelled);
        GivenWebhook(Paid(payment));
        GivenRefund();

        var result = await _service.HandleWebhookAsync("payload", "signature");

        Assert.True(result.IsSuccess);
        _payments.Verify(p => p.MarkSucceededAsync(It.IsAny<Guid>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
        _provider.Verify(p => p.RefundAsync(
            new RefundInput(payment.Id, ChargeId, payment.Amount), It.IsAny<CancellationToken>()), Times.Once);
        _payments.Verify(p => p.MarkRefundedAsync(payment.Id, Now.UtcDateTime, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Webhook_Paid_FailsWithPaymentProviderUnavailable_WhenTheRefundFails()
    {
        var booking = GivenBooking(Buyer);
        var payment = GivenPayment(booking);
        GivenWebhook(Paid(payment));
        _bookings.Setup(b => b.SellTicketsAsync(booking.Id, It.IsAny<CancellationToken>())).ReturnsAsync(0);
        _provider
            .Setup(p => p.RefundAsync(It.IsAny<RefundInput>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new PaymentProviderException("down", new HttpRequestException()));

        var result = await _service.HandleWebhookAsync("payload", "signature");

        // 502: the provider sends the event again, and the payment is still pending to be refunded then.
        Assert.Equal(ErrorCode.PaymentProviderUnavailable, result.Error);
        _payments.Verify(p => p.MarkRefundedAsync(It.IsAny<Guid>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
        VerifyNotConfirmed(booking);
    }

    [Theory]
    [InlineData(PaymentStatus.Succeeded)]
    [InlineData(PaymentStatus.Refunded)]
    public async Task Webhook_Paid_DeliveredAgainAfterItWasHandled_DoesNotRefund(PaymentStatus status)
    {
        var booking = GivenBooking(Buyer, BookingStatus.Expired);
        var payment = GivenPayment(booking, status: status);
        GivenWebhook(Paid(payment));
        _payments.Setup(p => p.MarkSucceededAsync(payment.Id, It.IsAny<DateTime>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);

        var result = await _service.HandleWebhookAsync("payload", "signature");

        Assert.True(result.IsSuccess);
        _provider.Verify(p => p.RefundAsync(It.IsAny<RefundInput>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Webhook_Failed_RecordsTheError_AndKeepsThePaymentPending()
    {
        var booking = GivenBooking(Buyer);
        var payment = GivenPayment(booking);
        GivenWebhook(new PaymentEvent(PaymentEventType.Failed, ChargeId, payment.Id, payment.Amount, "brl", "Your card was declined."));
        using var failed = Counter("ticketing.payments.failed");

        var result = await _service.HandleWebhookAsync("payload", "signature");

        Assert.True(result.IsSuccess);
        _payments.Verify(p => p.SetLastErrorAsync(
            payment.Id, "Your card was declined.", Now.UtcDateTime, It.IsAny<CancellationToken>()), Times.Once);
        _payments.Verify(p => p.MarkCancelledAsync(It.IsAny<Guid>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
        VerifyNotConfirmed(booking);
        Assert.Equal(1, Total(failed));
    }

    [Fact]
    public async Task Webhook_Cancelled_CancelsThePendingPayment()
    {
        var booking = GivenBooking(Buyer);
        var payment = GivenPayment(booking);
        GivenWebhook(new PaymentEvent(PaymentEventType.Cancelled, ChargeId, payment.Id, payment.Amount, "brl", null));
        _payments.Setup(p => p.MarkCancelledAsync(payment.Id, It.IsAny<DateTime>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        using var cancelled = Counter("ticketing.payments.cancelled");

        var result = await _service.HandleWebhookAsync("payload", "signature");

        Assert.True(result.IsSuccess);
        _payments.Verify(p => p.MarkCancelledAsync(payment.Id, Now.UtcDateTime, It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal(1, Total(cancelled));
    }

    [Fact]
    public async Task Webhook_Cancelled_DeliveredAgain_CountsNothing()
    {
        var booking = GivenBooking(Buyer, BookingStatus.Cancelled);
        var payment = GivenPayment(booking, status: PaymentStatus.Cancelled);
        GivenWebhook(new PaymentEvent(PaymentEventType.Cancelled, ChargeId, payment.Id, payment.Amount, "brl", null));
        using var cancelled = Counter("ticketing.payments.cancelled");

        var result = await _service.HandleWebhookAsync("payload", "signature");

        Assert.True(result.IsSuccess);
        Assert.Equal(0, Total(cancelled));
    }
}
