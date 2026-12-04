using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using ticketing_platform.Common;
using ticketing_platform.Common.Telemetry;
using ticketing_platform.DTOs;
using ticketing_platform.Models;
using ticketing_platform.Repositories;
using ticketing_platform.Services;
using ticketing_platform.Services.HoldExpiry;
using ticketing_platform.Services.Locking;
using ticketing_platform.Services.Payments;
using ticketing_platform.Services.SeatChanges;
using ticketing_platform.Services.Security;
using TicketingPlatform.Tests.Common;
using ticketing_platform.Services.WaitingQueue;

namespace TicketingPlatform.Tests.Services;

/// <summary>
/// Business rules of the purchase. The conditional updates themselves (two users, one ticket) run against a real
/// PostgreSQL in Integration/BookingConcurrencyTests.
/// </summary>
public class BookingServiceTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly CurrentUser Buyer = new(Guid.NewGuid(), IsAdmin: false);
    private static readonly CurrentUser OtherUser = new(Guid.NewGuid(), IsAdmin: false);
    private static readonly CurrentUser Admin = new(Guid.NewGuid(), IsAdmin: true);

    private readonly Mock<IBookingRepository> _bookings = new();
    private readonly Mock<IEventRepository> _events = new();
    private readonly Mock<IVenueRepository> _venues = new();
    private readonly Mock<ITicketRepository> _tickets = new();
    private readonly Mock<ITicketLockService> _ticketLock = new();
    private readonly Mock<IPaymentRepository> _payments = new();
    private readonly Mock<IPaymentProvider> _provider = new();
    private readonly Mock<IDbContextTransaction> _transaction = new();
    private readonly Mock<ISeatChangePublisher> _seatChanges = new();
    private readonly Mock<IHoldExpiryScheduler> _holdExpiry = new();
    private readonly Mock<IWaitingQueue> _waitingQueue = new();
    private readonly TestMeterFactory _meterFactory = new();
    private readonly BookingService _service;

    private readonly VenueSection _pista = new() { Name = "Pista", Type = VenueSectionType.GeneralAdmission, Capacity = 100 };
    private readonly VenueSection _cadeira = new() { Name = "Cadeira A", Type = VenueSectionType.Seated, Capacity = 6 };
    private readonly Venue _venue;
    private readonly Guid _batch1 = Guid.NewGuid();
    private readonly Guid _batch2 = Guid.NewGuid();

    public BookingServiceTests()
    {
        var time = new Mock<TimeProvider>();
        time.Setup(t => t.GetUtcNow()).Returns(Now);

        _venue = new Venue
        {
            Name = "Allianz Parque",
            Address = "Av. Francisco Matarazzo, 1705",
            City = "São Paulo",
            State = "SP",
            Country = "BR",
            CreatedById = Guid.NewGuid()
        };
        foreach (var section in new[] { _pista, _cadeira })
        {
            section.VenueId = _venue.Id;
            section.Venue = _venue;
            _venue.Sections.Add(section);
        }

        _venues.Setup(v => v.GetByIdAsync(_venue.Id, It.IsAny<CancellationToken>())).ReturnsAsync(_venue);
        _bookings.Setup(b => b.BeginTransactionAsync(It.IsAny<CancellationToken>())).ReturnsAsync(_transaction.Object);
        _bookings
            .Setup(b => b.ReleaseTicketsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        _bookings
            .Setup(b => b.GetItemDetailsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        _bookings
            .Setup(b => b.InsertItemsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((2, 550m));

        // Cadeira: batch 1 is on sale, batch 2 hasn't opened.
        _tickets
            .Setup(t => t.GetBatchStocksAsync(It.IsAny<Guid>(), It.IsAny<DateTime>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                new TicketBatchStock(_batch1, _cadeira.Id, 1, 350m, 3, 2),
                new TicketBatchStock(_batch2, _cadeira.Id, 2, 400m, 3, 3)
            ]);

        // The lock in Redis lets every reserve through unless a test says otherwise.
        GivenLock(TicketLockResult.Acquired);

        var metrics = new TicketingMetrics(_meterFactory);
        var holds = new BookingHolds(
            _bookings.Object, _payments.Object, _provider.Object, _ticketLock.Object, _seatChanges.Object,
            metrics, NullLogger<BookingHolds>.Instance);
        _service = new BookingService(
            _bookings.Object, _events.Object, _venues.Object, _tickets.Object, _ticketLock.Object, holds,
            _seatChanges.Object, _holdExpiry.Object, _waitingQueue.Object, Options.Create(new BookingSettings()), time.Object, metrics,
            NullLogger<BookingService>.Instance);
    }

    public void Dispose() => _meterFactory.Dispose();

    /// <summary>Records a <see cref="TicketingMetrics"/> counter from now on. Create it before acting.</summary>
    private MetricCollector<long> Counter(string name) => new(_meterFactory, TicketingMetrics.MeterName, name);

    private static long Total(MetricCollector<long> counter) => counter.GetMeasurementSnapshot().Sum(m => m.Value);

    private Event GivenEvent(EventStatus status = EventStatus.Published, DateTime? startsAt = null)
    {
        var ev = new Event
        {
            OrganizerId = Guid.NewGuid(),
            VenueId = _venue.Id,
            Venue = _venue,
            Name = "Show",
            Category = "show",
            StartsAt = startsAt ?? Now.UtcDateTime.AddDays(30),
            Status = status
        };
        _events.Setup(e => e.GetByIdAsync(ev.Id, It.IsAny<CancellationToken>())).ReturnsAsync(ev);
        return ev;
    }

    private ReserveCandidate GivenSeatTicket(Event ev, Guid? batchId = null, Guid? eventId = null, bool seat = true) =>
        new(Guid.NewGuid(), eventId ?? ev.Id, seat ? _cadeira.Id : _pista.Id, seat ? Guid.NewGuid() : null, batchId ?? _batch1);

    private void GivenCandidates(params ReserveCandidate[] candidates) =>
        _bookings
            .Setup(b => b.GetReserveCandidatesAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(candidates);

    private void GivenSeatsHeld(int held) =>
        _bookings
            .Setup(b => b.ReserveTicketsAsync(
                It.IsAny<Guid>(), It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(held);

    private void GivenGeneralAdmissionHeld(int held) =>
        _bookings
            .Setup(b => b.ReserveGeneralAdmissionAsync(
                It.IsAny<Guid>(), It.IsAny<Guid>(), _pista.Id, It.IsAny<int>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(held);

    private Booking GivenBooking(
        CurrentUser owner, BookingStatus status = BookingStatus.Pending, DateTime? expiresAt = null,
        EventStatus eventStatus = EventStatus.Published, int items = 2)
    {
        var ev = GivenEvent(eventStatus);
        var booking = new Booking
        {
            UserId = owner.UserId,
            EventId = ev.Id,
            Event = ev,
            Status = status,
            TotalAmount = 550m,
            ExpiresAt = expiresAt ?? Now.UtcDateTime.AddMinutes(5),
            CreatedAt = Now.UtcDateTime.AddMinutes(-5),
            Items = Enumerable.Range(0, items).Select(_ => new BookingItem { TicketId = Guid.NewGuid(), Price = 275m }).ToList()
        };
        _bookings.Setup(b => b.GetByIdAsync(booking.Id, It.IsAny<CancellationToken>())).ReturnsAsync(booking);
        _bookings.Setup(b => b.SellTicketsAsync(booking.Id, It.IsAny<CancellationToken>())).ReturnsAsync(items);
        return booking;
    }

    private const string ChargeId = "pi_123";

    /// <summary>A pending payment with a charge at the provider; the provider answers a cancel with <paramref name="cancelAnswer"/>.</summary>
    private Payment GivenPendingPayment(Booking booking, ChargeStatus cancelAnswer = ChargeStatus.Cancelled)
    {
        var payment = new Payment
        {
            BookingId = booking.Id,
            Amount = booking.TotalAmount,
            Currency = "brl",
            ProviderPaymentId = ChargeId
        };
        _payments.Setup(p => p.GetActiveForBookingAsync(booking.Id, It.IsAny<CancellationToken>())).ReturnsAsync(payment);
        _payments.Setup(p => p.MarkCancelledAsync(payment.Id, It.IsAny<DateTime>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _provider
            .Setup(p => p.CancelChargeAsync(ChargeId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Charge(ChargeId, "secret", cancelAnswer, payment.Amount, "brl"));
        return payment;
    }

    private void GivenProviderDown() =>
        _provider
            .Setup(p => p.CancelChargeAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new PaymentProviderException("down", new HttpRequestException()));

    private static CreateBookingRequest Request(Event ev, IEnumerable<Guid>? ticketIds = null, params GeneralAdmissionItem[] ga) =>
        new() { EventId = ev.Id, TicketIds = ticketIds?.ToList() ?? [], GeneralAdmission = [.. ga] };

    private GeneralAdmissionItem Pista(int quantity = 2) => new() { SectionId = _pista.Id, Quantity = quantity };

    private void GivenLock(TicketLockResult result) =>
        _ticketLock
            .Setup(l => l.TryAcquireAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<TicketLockOwner>(), It.IsAny<TimeSpan>()))
            .ReturnsAsync(result);

    private void VerifyLockReleased(Times times) =>
        _ticketLock.Verify(l => l.ReleaseAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<TicketLockOwner>()), times);

    /// <summary>The booking's tickets were unlocked in Redis, by the booking that holds them.</summary>
    private void VerifyLockReleased(Booking booking) =>
        _ticketLock.Verify(l => l.ReleaseAsync(
            It.Is<IReadOnlyCollection<Guid>>(ids => ids.SequenceEqual(booking.Items.Select(i => i.TicketId))),
            new TicketLockOwner(booking.UserId, booking.Id)), Times.Once);

    private void VerifyNoBookingCreated()
    {
        _bookings.Verify(b => b.Add(It.IsAny<Booking>()), Times.Never);
        _bookings.Verify(b => b.BeginTransactionAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    // ---- Reserve ----

    [Fact]
    public async Task Reserve_CreatesPendingBooking_HeldForTenMinutes()
    {
        var ev = GivenEvent();
        var seat = GivenSeatTicket(ev);
        GivenCandidates(seat);
        GivenSeatsHeld(1);
        GivenGeneralAdmissionHeld(1);
        Booking? added = null;
        _bookings.Setup(b => b.Add(It.IsAny<Booking>())).Callback<Booking>(b => added = b);
        using var reserved = Counter("ticketing.bookings.reserved");
        using var ticketsReserved = Counter("ticketing.bookings.tickets_reserved");

        var result = await _service.ReserveAsync(Buyer, Request(ev, [seat.TicketId], Pista(1)));

        Assert.True(result.IsSuccess);
        Assert.NotNull(added);
        Assert.Equal(Buyer.UserId, added.UserId);
        Assert.Equal(BookingStatus.Pending, result.Data!.Status);
        Assert.Equal(Now.UtcDateTime.AddMinutes(10), result.Data.ExpiresAt);
        Assert.Equal(550m, result.Data.TotalAmount);
        _bookings.Verify(b => b.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Exactly(2));
        _transaction.Verify(t => t.CommitAsync(It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal(1, Total(reserved));
        Assert.Equal(2, Total(ticketsReserved));
        _waitingQueue.Verify(q => q.ExtendPassAsync(Buyer.UserId, Now.UtcDateTime.AddMinutes(10)), Times.Once);
    }

    [Fact]
    public async Task Reserve_FailsWithEventNotFound_ForMissingEvent()
    {
        var result = await _service.ReserveAsync(Buyer, new CreateBookingRequest { EventId = Guid.NewGuid(), GeneralAdmission = [Pista()] });

        Assert.Equal(ErrorCode.EventNotFound, result.Error);
        VerifyNoBookingCreated();
    }

    [Fact]
    public async Task Reserve_FailsWithEventNotFound_ForDraftOfAnotherOrganizer()
    {
        var ev = GivenEvent(EventStatus.Draft);

        var result = await _service.ReserveAsync(Buyer, Request(ev, null, Pista()));

        Assert.Equal(ErrorCode.EventNotFound, result.Error);
        VerifyNoBookingCreated();
    }

    [Theory]
    [InlineData(EventStatus.Cancelled)]
    public async Task Reserve_FailsWithInvalidEventStatus_WhenNotPublished(EventStatus status)
    {
        var ev = GivenEvent(status);

        var result = await _service.ReserveAsync(Buyer, Request(ev, null, Pista()));

        Assert.Equal(ErrorCode.InvalidEventStatus, result.Error);
        VerifyNoBookingCreated();
    }

    [Fact]
    public async Task Reserve_FailsWithInvalidEventStatus_ForDraftOfTheAdmin()
    {
        var ev = GivenEvent(EventStatus.Draft);

        var result = await _service.ReserveAsync(Admin, Request(ev, null, Pista()));

        Assert.Equal(ErrorCode.InvalidEventStatus, result.Error);
    }

    [Fact]
    public async Task Reserve_FailsWithEventAlreadyStarted()
    {
        var ev = GivenEvent(startsAt: Now.UtcDateTime.AddMinutes(-1));

        var result = await _service.ReserveAsync(Buyer, Request(ev, null, Pista()));

        Assert.Equal(ErrorCode.EventAlreadyStarted, result.Error);
        VerifyNoBookingCreated();
    }

    [Fact]
    public async Task Reserve_FailsWithInvalidTickets_ForSeatedSectionAsGeneralAdmission()
    {
        var ev = GivenEvent();

        var result = await _service.ReserveAsync(
            Buyer, Request(ev, null, new GeneralAdmissionItem { SectionId = _cadeira.Id, Quantity = 1 }));

        Assert.Equal(ErrorCode.InvalidTickets, result.Error);
        VerifyNoBookingCreated();
    }

    [Fact]
    public async Task Reserve_FailsWithInvalidTickets_ForSectionOfAnotherVenue()
    {
        var ev = GivenEvent();

        var result = await _service.ReserveAsync(
            Buyer, Request(ev, null, new GeneralAdmissionItem { SectionId = Guid.NewGuid(), Quantity = 1 }));

        Assert.Equal(ErrorCode.InvalidTickets, result.Error);
    }

    [Fact]
    public async Task Reserve_FailsWithInvalidTickets_ForMissingTicket()
    {
        var ev = GivenEvent();
        GivenCandidates();

        var result = await _service.ReserveAsync(Buyer, Request(ev, [Guid.NewGuid()]));

        Assert.Equal(ErrorCode.InvalidTickets, result.Error);
        VerifyNoBookingCreated();
    }

    [Fact]
    public async Task Reserve_FailsWithInvalidTickets_ForTicketOfAnotherEvent()
    {
        var ev = GivenEvent();
        var seat = GivenSeatTicket(ev, eventId: Guid.NewGuid());
        GivenCandidates(seat);

        var result = await _service.ReserveAsync(Buyer, Request(ev, [seat.TicketId]));

        Assert.Equal(ErrorCode.InvalidTickets, result.Error);
    }

    [Fact]
    public async Task Reserve_FailsWithInvalidTickets_ForGeneralAdmissionTicketById()
    {
        var ev = GivenEvent();
        var ticket = GivenSeatTicket(ev, seat: false);
        GivenCandidates(ticket);

        var result = await _service.ReserveAsync(Buyer, Request(ev, [ticket.TicketId]));

        Assert.Equal(ErrorCode.InvalidTickets, result.Error);
    }

    [Fact]
    public async Task Reserve_FailsWithInvalidTickets_ForBatchNotOnSaleYet()
    {
        var ev = GivenEvent();
        var seat = GivenSeatTicket(ev, batchId: _batch2);
        GivenCandidates(seat);

        var result = await _service.ReserveAsync(Buyer, Request(ev, [seat.TicketId]));

        Assert.Equal(ErrorCode.InvalidTickets, result.Error);
        VerifyNoBookingCreated();
    }

    [Fact]
    public async Task Reserve_FailsWithTicketsUnavailable_AndRollsBack_WhenASeatIsTaken()
    {
        var ev = GivenEvent();
        var seats = new[] { GivenSeatTicket(ev), GivenSeatTicket(ev) };
        GivenCandidates(seats);
        GivenSeatsHeld(1);
        using var conflicts = Counter("ticketing.bookings.reserve_conflicts");
        using var reserved = Counter("ticketing.bookings.reserved");

        var result = await _service.ReserveAsync(Buyer, Request(ev, seats.Select(s => s.TicketId)));

        Assert.Equal(ErrorCode.TicketsUnavailable, result.Error);
        _transaction.Verify(t => t.CommitAsync(It.IsAny<CancellationToken>()), Times.Never);
        _bookings.Verify(b => b.InsertItemsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        Assert.Equal(1, Total(conflicts));
        Assert.Equal(0, Total(reserved));
        _waitingQueue.Verify(q => q.ExtendPassAsync(It.IsAny<Guid>(), It.IsAny<DateTime>()), Times.Never);
    }

    [Fact]
    public async Task Reserve_FailsWithTicketsUnavailable_AndRollsBack_WhenGeneralAdmissionIsShort()
    {
        var ev = GivenEvent();
        GivenGeneralAdmissionHeld(1);
        using var conflicts = Counter("ticketing.bookings.reserve_conflicts");

        var result = await _service.ReserveAsync(Buyer, Request(ev, null, Pista(2)));

        Assert.Equal(ErrorCode.TicketsUnavailable, result.Error);
        _transaction.Verify(t => t.CommitAsync(It.IsAny<CancellationToken>()), Times.Never);
        Assert.Equal(1, Total(conflicts));
    }

    // ---- Reserve: ticket lock ----

    [Fact]
    public async Task Reserve_LocksTheSeatsForTheHold_AndKeepsTheLock()
    {
        var ev = GivenEvent();
        var seat = GivenSeatTicket(ev);
        GivenCandidates(seat);
        GivenSeatsHeld(1);
        Booking? added = null;
        _bookings.Setup(b => b.Add(It.IsAny<Booking>())).Callback<Booking>(b => added = b);

        var result = await _service.ReserveAsync(Buyer, Request(ev, [seat.TicketId]));

        Assert.True(result.IsSuccess);
        _ticketLock.Verify(l => l.TryAcquireAsync(
            It.Is<IReadOnlyCollection<Guid>>(ids => ids.SequenceEqual(new[] { seat.TicketId })),
            new TicketLockOwner(Buyer.UserId, added!.Id),
            TimeSpan.FromMinutes(10)), Times.Once);
        VerifyLockReleased(Times.Never());
    }

    [Fact]
    public async Task Reserve_FailsWithTicketsUnavailable_WithoutTouchingTheDatabase_WhenASeatIsLocked()
    {
        var ev = GivenEvent();
        GivenLock(TicketLockResult.Taken);
        using var conflicts = Counter("ticketing.bookings.reserve_conflicts");

        var result = await _service.ReserveAsync(Buyer, Request(ev, [Guid.NewGuid()]));

        Assert.Equal(ErrorCode.TicketsUnavailable, result.Error);
        _events.Verify(e => e.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        VerifyNoBookingCreated();
        VerifyLockReleased(Times.Never());
        Assert.Equal(1, Total(conflicts));
    }

    [Fact]
    public async Task Reserve_ReleasesTheLock_WhenTheDatabaseRefusesASeat()
    {
        var ev = GivenEvent();
        var seat = GivenSeatTicket(ev);
        GivenCandidates(seat);
        GivenSeatsHeld(0);

        var result = await _service.ReserveAsync(Buyer, Request(ev, [seat.TicketId]));

        Assert.Equal(ErrorCode.TicketsUnavailable, result.Error);
        VerifyLockReleased(Times.Once());
    }

    [Fact]
    public async Task Reserve_ReleasesTheLock_WhenTheRequestIsInvalid()
    {
        var result = await _service.ReserveAsync(Buyer, new CreateBookingRequest { EventId = Guid.NewGuid(), TicketIds = [Guid.NewGuid()] });

        Assert.Equal(ErrorCode.EventNotFound, result.Error);
        VerifyLockReleased(Times.Once());
    }

    [Fact]
    public async Task Reserve_DoesNotLock_GeneralAdmission()
    {
        var ev = GivenEvent();
        GivenGeneralAdmissionHeld(2);

        var result = await _service.ReserveAsync(Buyer, Request(ev, null, Pista(2)));

        Assert.True(result.IsSuccess);
        _ticketLock.Verify(
            l => l.TryAcquireAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<TicketLockOwner>(), It.IsAny<TimeSpan>()),
            Times.Never);
    }

    [Fact]
    public async Task Reserve_FallsBackToTheDatabase_WhenTheLockIsUnavailable()
    {
        var ev = GivenEvent();
        var seat = GivenSeatTicket(ev);
        GivenCandidates(seat);
        GivenSeatsHeld(0);
        GivenLock(TicketLockResult.Unavailable);

        var result = await _service.ReserveAsync(Buyer, Request(ev, [seat.TicketId]));

        // The database decided, and there's no lock of ours to release.
        Assert.Equal(ErrorCode.TicketsUnavailable, result.Error);
        _bookings.Verify(b => b.BeginTransactionAsync(It.IsAny<CancellationToken>()), Times.Once);
        VerifyLockReleased(Times.Never());
    }

    // ---- Seat changes ----

    [Fact]
    public async Task Reserve_AnnouncesTheSeatsAsTaken_AfterTheCommit()
    {
        var ev = GivenEvent();
        var seats = new[] { GivenSeatTicket(ev), GivenSeatTicket(ev) };
        GivenCandidates(seats);
        GivenSeatsHeld(2);
        GivenGeneralAdmissionHeld(2);
        var committed = false;
        _transaction.Setup(t => t.CommitAsync(It.IsAny<CancellationToken>())).Callback(() => committed = true);
        SeatChange? published = null;
        _seatChanges
            .Setup(p => p.Publish(It.IsAny<SeatChange>()))
            .Callback((SeatChange change) =>
            {
                Assert.True(committed);
                published = change;
            });

        var result = await _service.ReserveAsync(Buyer, Request(ev, seats.Select(s => s.TicketId), Pista(2)));

        Assert.True(result.IsSuccess);
        _seatChanges.Verify(p => p.Publish(It.IsAny<SeatChange>()), Times.Once);
        Assert.Equal(ev.Id, published!.EventId);
        Assert.Equal(Now.UtcDateTime, published.OccurredAt);
        // General admission isn't in the seat map, so only the seats go out.
        Assert.Equal(
            seats.Select(s => new SeatChangeItem(_cadeira.Id, s.SeatId!.Value, s.TicketId, SeatAvailability.Taken)),
            published.Seats);
    }

    [Fact]
    public async Task Reserve_AnnouncesNothing_ForGeneralAdmissionOnly()
    {
        var ev = GivenEvent();
        GivenGeneralAdmissionHeld(2);

        var result = await _service.ReserveAsync(Buyer, Request(ev, null, Pista(2)));

        Assert.True(result.IsSuccess);
        _seatChanges.Verify(p => p.Publish(It.IsAny<SeatChange>()), Times.Never);
    }

    [Fact]
    public async Task Reserve_AnnouncesNothing_WhenASeatIsTaken()
    {
        var ev = GivenEvent();
        var seats = new[] { GivenSeatTicket(ev), GivenSeatTicket(ev) };
        GivenCandidates(seats);
        GivenSeatsHeld(1);

        var result = await _service.ReserveAsync(Buyer, Request(ev, seats.Select(s => s.TicketId)));

        Assert.Equal(ErrorCode.TicketsUnavailable, result.Error);
        _seatChanges.Verify(p => p.Publish(It.IsAny<SeatChange>()), Times.Never);
    }

    [Fact]
    public async Task Reserve_AnnouncesNothing_ForInvalidTickets()
    {
        var ev = GivenEvent();
        var seat = GivenSeatTicket(ev, batchId: _batch2);
        GivenCandidates(seat);

        var result = await _service.ReserveAsync(Buyer, Request(ev, [seat.TicketId]));

        Assert.Equal(ErrorCode.InvalidTickets, result.Error);
        _seatChanges.Verify(p => p.Publish(It.IsAny<SeatChange>()), Times.Never);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelOrExpire_AnnouncesTheReleasedSeatsAsAvailable(bool expire)
    {
        var booking = GivenBooking(Buyer, expiresAt: expire ? Now.UtcDateTime.AddMinutes(-1) : null);
        var seat = new ReleasedTicket(Guid.NewGuid(), _cadeira.Id, Guid.NewGuid());
        var pista = new ReleasedTicket(Guid.NewGuid(), _pista.Id, null);
        _bookings.Setup(b => b.ReleaseTicketsAsync(booking.Id, It.IsAny<CancellationToken>())).ReturnsAsync([seat, pista]);
        SeatChange? published = null;
        _seatChanges.Setup(p => p.Publish(It.IsAny<SeatChange>())).Callback((SeatChange change) => published = change);

        var result = expire
            ? await _service.GetByIdAsync(booking.Id, Buyer)
            : await _service.CancelAsync(booking.Id, Buyer);

        Assert.True(result.IsSuccess);
        Assert.Equal(booking.EventId, published!.EventId);
        Assert.Equal(
            [new SeatChangeItem(_cadeira.Id, seat.SeatId!.Value, seat.TicketId, SeatAvailability.Available)],
            published.Seats);
    }

    [Fact]
    public async Task Cancel_AnnouncesNothing_WhenNoSeatWasReleased()
    {
        var booking = GivenBooking(Buyer);

        var result = await _service.CancelAsync(booking.Id, Buyer);

        Assert.True(result.IsSuccess);
        _seatChanges.Verify(p => p.Publish(It.IsAny<SeatChange>()), Times.Never);
    }

    [Fact]
    public async Task Cancel_AnnouncesNothing_WhenThePaymentIsInProgress()
    {
        var booking = GivenBooking(Buyer);
        GivenPendingPayment(booking, ChargeStatus.Succeeded);

        var result = await _service.CancelAsync(booking.Id, Buyer);

        Assert.Equal(ErrorCode.PaymentInProgress, result.Error);
        _seatChanges.Verify(p => p.Publish(It.IsAny<SeatChange>()), Times.Never);
    }

    // ---- Hold expiry ----

    [Fact]
    public async Task Reserve_SchedulesTheHoldExpiry_AfterTheCommit()
    {
        var ev = GivenEvent();
        GivenGeneralAdmissionHeld(2);
        Booking? added = null;
        _bookings.Setup(b => b.Add(It.IsAny<Booking>())).Callback<Booking>(b => added = b);
        var committed = false;
        _transaction.Setup(t => t.CommitAsync(It.IsAny<CancellationToken>())).Callback(() => committed = true);
        _holdExpiry.Setup(s => s.Schedule(It.IsAny<Guid>())).Callback(() => Assert.True(committed));

        var result = await _service.ReserveAsync(Buyer, Request(ev, null, Pista(2)));

        Assert.True(result.IsSuccess);
        _holdExpiry.Verify(s => s.Schedule(added!.Id), Times.Once);
    }

    [Fact]
    public async Task Reserve_SchedulesNothing_WhenASeatIsTaken()
    {
        var ev = GivenEvent();
        var seats = new[] { GivenSeatTicket(ev), GivenSeatTicket(ev) };
        GivenCandidates(seats);
        GivenSeatsHeld(1);

        var result = await _service.ReserveAsync(Buyer, Request(ev, seats.Select(s => s.TicketId)));

        Assert.Equal(ErrorCode.TicketsUnavailable, result.Error);
        _holdExpiry.Verify(s => s.Schedule(It.IsAny<Guid>()), Times.Never);
    }

    [Fact]
    public async Task Reserve_SchedulesNothing_ForInvalidTickets()
    {
        var ev = GivenEvent();
        var seat = GivenSeatTicket(ev, batchId: _batch2);
        GivenCandidates(seat);

        var result = await _service.ReserveAsync(Buyer, Request(ev, [seat.TicketId]));

        Assert.Equal(ErrorCode.InvalidTickets, result.Error);
        _holdExpiry.Verify(s => s.Schedule(It.IsAny<Guid>()), Times.Never);
    }

    // ---- Cancel ----

    [Fact]
    public async Task Cancel_ReleasesTickets()
    {
        var booking = GivenBooking(Buyer);
        using var cancelled = Counter("ticketing.bookings.cancelled");

        var result = await _service.CancelAsync(booking.Id, Buyer);

        Assert.Equal(BookingStatus.Cancelled, result.Data!.Status);
        _bookings.Verify(b => b.ReleaseTicketsAsync(booking.Id, It.IsAny<CancellationToken>()), Times.Once);
        _transaction.Verify(t => t.CommitAsync(It.IsAny<CancellationToken>()), Times.Once);
        VerifyLockReleased(booking);
        Assert.Equal(1, Total(cancelled));
    }

    [Fact]
    public async Task Cancel_FailsWithBookingNotFound_ForAnotherUser()
    {
        var booking = GivenBooking(Buyer);

        var result = await _service.CancelAsync(booking.Id, OtherUser);

        Assert.Equal(ErrorCode.BookingNotFound, result.Error);
        _bookings.Verify(b => b.ReleaseTicketsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Cancel_FailsWithInvalidBookingStatus_WhenConfirmed()
    {
        var booking = GivenBooking(Buyer, BookingStatus.Confirmed);

        var result = await _service.CancelAsync(booking.Id, Buyer);

        Assert.Equal(ErrorCode.InvalidBookingStatus, result.Error);
        _bookings.Verify(b => b.ReleaseTicketsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Cancel_FailsWithBookingExpired_WhenHoldRanOut()
    {
        var booking = GivenBooking(Buyer, expiresAt: Now.UtcDateTime);

        var result = await _service.CancelAsync(booking.Id, Buyer);

        Assert.Equal(ErrorCode.BookingExpired, result.Error);
        Assert.Equal(BookingStatus.Expired, booking.Status);
    }

    [Fact]
    public async Task Cancel_CancelsThePendingChargeFirst_ThenReleasesTickets()
    {
        var booking = GivenBooking(Buyer);
        var payment = GivenPendingPayment(booking);
        using var cancelled = Counter("ticketing.payments.cancelled");

        var result = await _service.CancelAsync(booking.Id, Buyer);

        Assert.Equal(BookingStatus.Cancelled, result.Data!.Status);
        _provider.Verify(p => p.CancelChargeAsync(ChargeId, It.IsAny<CancellationToken>()), Times.Once);
        _payments.Verify(p => p.MarkCancelledAsync(payment.Id, Now.UtcDateTime, It.IsAny<CancellationToken>()), Times.Once);
        _bookings.Verify(b => b.ReleaseTicketsAsync(booking.Id, It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal(1, Total(cancelled));
    }

    [Fact]
    public async Task Cancel_CancelsAPaymentWithoutCharge_OnlyInTheDatabase()
    {
        var booking = GivenBooking(Buyer);
        var payment = GivenPendingPayment(booking);
        payment.ProviderPaymentId = null;

        var result = await _service.CancelAsync(booking.Id, Buyer);

        Assert.Equal(BookingStatus.Cancelled, result.Data!.Status);
        _provider.Verify(p => p.CancelChargeAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _payments.Verify(p => p.MarkCancelledAsync(payment.Id, Now.UtcDateTime, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(ChargeStatus.Succeeded)]
    [InlineData(ChargeStatus.Pending)]
    public async Task Cancel_FailsWithPaymentInProgress_WhenTheChargeWasAlreadyPaid(ChargeStatus chargeStatus)
    {
        var booking = GivenBooking(Buyer);
        GivenPendingPayment(booking, cancelAnswer: chargeStatus);

        var result = await _service.CancelAsync(booking.Id, Buyer);

        Assert.Equal(ErrorCode.PaymentInProgress, result.Error);
        Assert.Equal(BookingStatus.Pending, booking.Status);
        _payments.Verify(p => p.MarkCancelledAsync(It.IsAny<Guid>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
        _bookings.Verify(b => b.ReleaseTicketsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Cancel_FailsWithPaymentProviderUnavailable_AndKeepsTheBooking()
    {
        var booking = GivenBooking(Buyer);
        GivenPendingPayment(booking);
        GivenProviderDown();

        var result = await _service.CancelAsync(booking.Id, Buyer);

        Assert.Equal(ErrorCode.PaymentProviderUnavailable, result.Error);
        Assert.Equal(BookingStatus.Pending, booking.Status);
        _payments.Verify(p => p.MarkCancelledAsync(It.IsAny<Guid>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
        _bookings.Verify(b => b.ReleaseTicketsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ---- GetById ----

    [Fact]
    public async Task GetById_Expiring_CancelsThePendingCharge()
    {
        var booking = GivenBooking(Buyer, expiresAt: Now.UtcDateTime.AddMinutes(-1));
        var payment = GivenPendingPayment(booking);

        var result = await _service.GetByIdAsync(booking.Id, Buyer);

        Assert.Equal(BookingStatus.Expired, result.Data!.Status);
        _provider.Verify(p => p.CancelChargeAsync(ChargeId, It.IsAny<CancellationToken>()), Times.Once);
        _payments.Verify(p => p.MarkCancelledAsync(payment.Id, Now.UtcDateTime, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetById_DoesNotExpire_WhenTheChargeWasAlreadyPaid()
    {
        var booking = GivenBooking(Buyer, expiresAt: Now.UtcDateTime.AddMinutes(-1));
        GivenPendingPayment(booking, cancelAnswer: ChargeStatus.Succeeded);
        using var expired = Counter("ticketing.bookings.expired");

        var result = await _service.GetByIdAsync(booking.Id, Buyer);

        // Left for the webhook, which sells it if the tickets are still the booking's.
        Assert.Equal(BookingStatus.Pending, result.Data!.Status);
        _bookings.Verify(b => b.ReleaseTicketsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        Assert.Equal(0, Total(expired));
    }

    [Fact]
    public async Task GetById_ExpiresAnyway_WhenTheProviderIsDown()
    {
        var booking = GivenBooking(Buyer, expiresAt: Now.UtcDateTime.AddMinutes(-1));
        GivenPendingPayment(booking);
        GivenProviderDown();

        var result = await _service.GetByIdAsync(booking.Id, Buyer);

        // The payment stays pending: if that charge gets paid, the webhook refunds it.
        Assert.Equal(BookingStatus.Expired, result.Data!.Status);
        _payments.Verify(p => p.MarkCancelledAsync(It.IsAny<Guid>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetById_MarksDueBookingAsExpired()
    {
        var booking = GivenBooking(Buyer, expiresAt: Now.UtcDateTime.AddMinutes(-1));

        var result = await _service.GetByIdAsync(booking.Id, Buyer);

        Assert.Equal(BookingStatus.Expired, result.Data!.Status);
        _bookings.Verify(b => b.ReleaseTicketsAsync(booking.Id, It.IsAny<CancellationToken>()), Times.Once);
        VerifyLockReleased(booking);
    }

    [Fact]
    public async Task GetById_DoesNotWrite_ForPendingBookingInTime()
    {
        var booking = GivenBooking(Buyer);

        var result = await _service.GetByIdAsync(booking.Id, Buyer);

        Assert.Equal(BookingStatus.Pending, result.Data!.Status);
        _bookings.Verify(b => b.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetById_FailsWithBookingNotFound_ForAnotherUser()
    {
        var booking = GivenBooking(Buyer);

        var result = await _service.GetByIdAsync(booking.Id, OtherUser);

        Assert.Equal(ErrorCode.BookingNotFound, result.Error);
    }

    // ---- ListMine ----

    [Fact]
    public async Task ListMine_ExpiresDueBookingsFirst_ThenPagesTheCallersBookings()
    {
        var booking = GivenBooking(Buyer);
        var calls = new List<string>();
        _bookings
            .Setup(b => b.ExpireDueForUserAsync(Buyer.UserId, Now.UtcDateTime, It.IsAny<CancellationToken>()))
            .Callback(() => calls.Add("expire"))
            .Returns(Task.CompletedTask);
        _bookings
            .Setup(b => b.ListForUserAsync(Buyer.UserId, BookingStatus.Pending, 20, 20, It.IsAny<CancellationToken>()))
            .Callback(() => calls.Add("list"))
            .ReturnsAsync(([booking], 21));

        var result = await _service.ListMineAsync(Buyer, new BookingQuery { Status = BookingStatus.Pending, Page = 2 });

        Assert.Equal(["expire", "list"], calls);
        Assert.Equal(21, result.Data!.Total);
        var item = Assert.Single(result.Data.Items);
        Assert.Equal(2, item.TicketCount);
    }
}
