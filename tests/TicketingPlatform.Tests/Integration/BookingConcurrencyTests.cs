using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using ticketing_platform.Common;
using ticketing_platform.Common.Telemetry;
using ticketing_platform.Data;
using ticketing_platform.Data.Security;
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

namespace TicketingPlatform.Tests.Integration;

/// <summary>
/// The purchase against a real PostgreSQL: many users at the same time never get the same ticket, a hold that ran
/// out is taken by the next user, and the payment webhook (with <see cref="FakePaymentProvider"/>) sells only what the
/// booking still holds. Each simulated user has its own DbContext, like separate requests. Most tests run
/// with the Redis lock down (<see cref="DatabaseOnlyLock"/>), so the database alone decides; the last one adds a real
/// Redis in front.
/// </summary>
public class BookingConcurrencyTests(PostgresFixture db, RedisFixture redis)
    : IClassFixture<PostgresFixture>, IClassFixture<RedisFixture>
{
    private static readonly DateTime StartNow = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    // Not asserted here (BookingServiceTests covers the counters); the service just needs one.
    private static readonly TicketingMetrics Metrics = new(new TestMeterFactory());
    private readonly RecordingSeatChangePublisher _seatChanges = new();

    private DateTime _now = StartNow;
    private readonly FakePaymentProvider _provider = new();

    /// <summary>One seated section with one seat and one general admission section with 5 places, all on sale.</summary>
    private sealed record Scenario(Guid EventId, Guid SeatTicketId, Guid PistaId, IReadOnlyList<CurrentUser> Buyers);

    private async Task<Scenario> SeedAsync(int buyers)
    {
        await using var context = db.CreateContext();

        var users = Enumerable.Range(0, buyers + 1)
            .Select(i => new User { Name = $"User {i}", Email = $"{Guid.NewGuid():N}@test.dev", PasswordHash = "x" })
            .ToList();
        context.Users.AddRange(users);

        var venue = new Venue
        {
            Name = "Arena",
            Address = "Rua 1",
            City = "São Paulo",
            State = "SP",
            Country = "BR",
            CreatedById = users[0].Id
        };
        var cadeira = new VenueSection { Name = "Cadeira", Type = VenueSectionType.Seated, Capacity = 1 };
        var pista = new VenueSection { Name = "Pista", Type = VenueSectionType.GeneralAdmission, Capacity = 5 };
        cadeira.Seats.Add(new Seat { RowLabel = "A", RowPosition = 0, Number = 1 });
        venue.Sections.Add(cadeira);
        venue.Sections.Add(pista);
        context.Venues.Add(venue);

        var ev = new Event
        {
            OrganizerId = users[0].Id,
            VenueId = venue.Id,
            Name = "Show",
            Category = "show",
            StartsAt = StartNow.AddDays(30),
            Status = EventStatus.Published
        };
        context.Events.Add(ev);

        var cadeiraBatch = new TicketBatch { EventId = ev.Id, SectionId = cadeira.Id, Number = 1, Price = 350m, Quantity = 1, CreatedAt = StartNow };
        var pistaBatch = new TicketBatch { EventId = ev.Id, SectionId = pista.Id, Number = 1, Price = 200m, Quantity = 5, CreatedAt = StartNow };
        context.TicketBatches.AddRange(cadeiraBatch, pistaBatch);
        await context.SaveChangesAsync();

        // The same bulk inserts the ticket generation uses.
        var tickets = new TicketRepository(context);
        await tickets.InsertSeatedTicketsAsync(cadeiraBatch, ["A"]);
        await tickets.InsertGeneralAdmissionTicketsAsync(pistaBatch);

        var seatTicketId = await context.Tickets.Where(t => t.SectionId == cadeira.Id).Select(t => t.Id).SingleAsync();

        return new Scenario(
            ev.Id, seatTicketId, pista.Id, users.Skip(1).Select(u => new CurrentUser(u.Id, IsAdmin: false)).ToList());
    }

    /// <summary>The Redis lock answering as if Redis were down: every reserve falls back to the database.</summary>
    private sealed class DatabaseOnlyLock : ITicketLockService
    {
        public Task<TicketLockResult> TryAcquireAsync(IReadOnlyCollection<Guid> ticketIds, TicketLockOwner booking, TimeSpan ttl) =>
            Task.FromResult(TicketLockResult.Unavailable);

        public Task ReleaseAsync(IReadOnlyCollection<Guid> ticketIds, TicketLockOwner booking) => Task.CompletedTask;
    }

    private TimeProvider Clock()
    {
        var time = new Mock<TimeProvider>();
        time.Setup(t => t.GetUtcNow()).Returns(() => new DateTimeOffset(_now));
        return time.Object;
    }

    private BookingHolds Holds(AppDbContext context, ITicketLockService? ticketLock = null) =>
        new(new BookingRepository(context), new PaymentRepository(context), _provider,
            ticketLock ?? new DatabaseOnlyLock(), _seatChanges, Metrics, NullLogger<BookingHolds>.Instance);

    private BookingService CreateService(AppDbContext context, ITicketLockService? ticketLock = null) =>
        new(
            new BookingRepository(context),
            new EventRepository(context),
            new VenueRepository(context),
            new TicketRepository(context),
            ticketLock ?? new DatabaseOnlyLock(),
            Holds(context, ticketLock),
            _seatChanges,
            new NoOpHoldExpiryScheduler(),
            new DisabledWaitingQueue(),
            Options.Create(new BookingSettings()),
            Clock(),
            Metrics,
            NullLogger<BookingService>.Instance);

    private PaymentService CreatePaymentService(AppDbContext context) =>
        new(
            _provider,
            new PaymentRepository(context),
            new BookingRepository(context),
            Holds(context),
            new DisabledWaitingQueue(),
            new DbAccessContext(),
            Clock(),
            Metrics,
            NullLogger<PaymentService>.Instance);

    /// <summary>Checks the booking out and has the provider report it paid, each step in its own context.</summary>
    private async Task<ServiceResult> PayAsync(Guid bookingId, CurrentUser buyer)
    {
        await using var checkoutContext = db.CreateContext();
        var checkout = await CreatePaymentService(checkoutContext).CheckoutAsync(bookingId, buyer);
        Assert.True(checkout.IsSuccess);

        return await WebhookAsync(checkout.Data!.PaymentId);
    }

    /// <summary>The buyer pays the charge at the provider, then its "paid" webhook arrives, in its own context.</summary>
    private async Task<ServiceResult> WebhookAsync(Guid paymentId)
    {
        _provider.Pay(paymentId);
        await using var context = db.CreateContext();
        return await CreatePaymentService(context).HandleWebhookAsync(
            FakePaymentProvider.ChargeIdOf(paymentId), FakePaymentProvider.ValidSignature);
    }

    /// <summary>Runs one reserve per user, all released at the same moment on separate threads and contexts.</summary>
    private async Task<ServiceResult<BookingResponse>[]> ReserveAtOnceAsync(
        IReadOnlyList<CurrentUser> users, Func<CreateBookingRequest> request, ITicketLockService? ticketLock = null)
    {
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var attempts = users.Select(user => Task.Run(async () =>
        {
            await using var context = db.CreateContext();
            var service = CreateService(context, ticketLock);
            await start.Task;
            return await service.ReserveAsync(user, request());
        })).ToList();

        start.SetResult();
        return await Task.WhenAll(attempts);
    }

    [DockerFact]
    public async Task TwoUsers_ReserveTheSameSeat_OnlyOneWins()
    {
        // Repeated so the two requests really overlap at least some of the time.
        for (var round = 0; round < 20; round++)
        {
            var scenario = await SeedAsync(buyers: 2);

            var results = await ReserveAtOnceAsync(
                scenario.Buyers,
                () => new CreateBookingRequest { EventId = scenario.EventId, TicketIds = [scenario.SeatTicketId] });

            var winner = Assert.Single(results, r => r.IsSuccess);
            var loser = Assert.Single(results, r => !r.IsSuccess);
            Assert.Equal(ErrorCode.TicketsUnavailable, loser.Error);

            await using var context = db.CreateContext();
            var ticket = await context.Tickets.SingleAsync(t => t.Id == scenario.SeatTicketId);
            Assert.Equal(TicketStatus.Reserved, ticket.Status);
            Assert.Equal(winner.Data!.Id, ticket.BookingId);

            // The loser's booking was rolled back with everything else.
            var bookings = await context.Bookings.Where(b => b.EventId == scenario.EventId).ToListAsync();
            Assert.Equal(winner.Data.Id, Assert.Single(bookings).Id);
            Assert.Equal(1, await context.BookingItems.CountAsync(i => i.TicketId == scenario.SeatTicketId));
        }
    }

    [DockerFact]
    public async Task ManyUsers_ReserveGeneralAdmission_NeverOversell()
    {
        var scenario = await SeedAsync(buyers: 10);

        var results = await ReserveAtOnceAsync(
            scenario.Buyers,
            () => new CreateBookingRequest
            {
                EventId = scenario.EventId,
                GeneralAdmission = [new GeneralAdmissionItem { SectionId = scenario.PistaId, Quantity = 1 }]
            });

        Assert.Equal(5, results.Count(r => r.IsSuccess));
        Assert.All(results.Where(r => !r.IsSuccess), r => Assert.Equal(ErrorCode.TicketsUnavailable, r.Error));

        await using var context = db.CreateContext();
        var pistaTickets = await context.Tickets.Where(t => t.SectionId == scenario.PistaId).ToListAsync();
        Assert.All(pistaTickets, t => Assert.Equal(TicketStatus.Reserved, t.Status));
        Assert.Equal(5, pistaTickets.Select(t => t.BookingId).Distinct().Count());

        var items = await context.BookingItems.Where(i => pistaTickets.Select(t => t.Id).Contains(i.TicketId)).ToListAsync();
        Assert.Equal(5, items.Select(i => i.TicketId).Distinct().Count());
        Assert.Equal(5, items.Count);
    }

    [DockerFact]
    public async Task ExpiredReservation_IsTakenByTheNextUser_AndTheFirstCanNoLongerCheckOut()
    {
        var scenario = await SeedAsync(buyers: 2);
        var (first, second) = (scenario.Buyers[0], scenario.Buyers[1]);
        var request = new CreateBookingRequest { EventId = scenario.EventId, TicketIds = [scenario.SeatTicketId] };

        await using var firstContext = db.CreateContext();
        var firstBooking = await CreateService(firstContext).ReserveAsync(first, request);
        Assert.True(firstBooking.IsSuccess);

        _now = StartNow.AddMinutes(11);

        await using var secondContext = db.CreateContext();
        var secondBooking = await CreateService(secondContext).ReserveAsync(second, request);
        Assert.True(secondBooking.IsSuccess);

        await using var checkoutContext = db.CreateContext();
        var checkout = await CreatePaymentService(checkoutContext).CheckoutAsync(firstBooking.Data!.Id, first);

        Assert.Equal(ErrorCode.BookingExpired, checkout.Error);

        await using var context = db.CreateContext();
        var ticket = await context.Tickets.SingleAsync(t => t.Id == scenario.SeatTicketId);
        Assert.Equal(secondBooking.Data!.Id, ticket.BookingId);
        Assert.Equal(TicketStatus.Reserved, ticket.Status);
        Assert.Equal(BookingStatus.Expired, (await context.Bookings.SingleAsync(b => b.Id == firstBooking.Data.Id)).Status);
        Assert.False(await context.Payments.AnyAsync(p => p.BookingId == firstBooking.Data.Id));
    }

    [DockerFact]
    public async Task Webhook_SellsTheTickets_AndCancel_PutsThemBackOnSale()
    {
        var scenario = await SeedAsync(buyers: 2);
        var (buyer, other) = (scenario.Buyers[0], scenario.Buyers[1]);

        await using var reserveContext = db.CreateContext();
        var reserved = await CreateService(reserveContext).ReserveAsync(buyer, new CreateBookingRequest
        {
            EventId = scenario.EventId,
            TicketIds = [scenario.SeatTicketId],
            GeneralAdmission = [new GeneralAdmissionItem { SectionId = scenario.PistaId, Quantity = 2 }]
        });
        Assert.Equal(750m, reserved.Data!.TotalAmount);
        Assert.Equal(3, reserved.Data.Items.Count);

        await using var cancelContext = db.CreateContext();
        var cancelled = await CreateService(cancelContext).CancelAsync(reserved.Data.Id, buyer);
        Assert.Equal(BookingStatus.Cancelled, cancelled.Data!.Status);

        await using var againContext = db.CreateContext();
        var again = await CreateService(againContext).ReserveAsync(
            other, new CreateBookingRequest { EventId = scenario.EventId, TicketIds = [scenario.SeatTicketId] });
        Assert.True(again.IsSuccess);

        Assert.True((await PayAsync(again.Data!.Id, other)).IsSuccess);

        await using var context = db.CreateContext();
        Assert.Equal(TicketStatus.Sold, (await context.Tickets.SingleAsync(t => t.Id == scenario.SeatTicketId)).Status);
        Assert.Equal(5, await context.Tickets.CountAsync(t => t.SectionId == scenario.PistaId && t.Status == TicketStatus.Available));
        var booking = await context.Bookings.SingleAsync(b => b.Id == again.Data.Id);
        Assert.Equal(BookingStatus.Confirmed, booking.Status);
        Assert.Equal(_now, booking.ConfirmedAt);
        Assert.Equal(PaymentStatus.Succeeded, (await context.Payments.SingleAsync(p => p.BookingId == again.Data.Id)).Status);

        // The cancelled booking keeps its items as history.
        Assert.Equal(3, await context.BookingItems.CountAsync(i => i.BookingId == reserved.Data.Id));
    }

    [DockerFact]
    public async Task ReserveAndCancel_AnnounceOnlyTheSeat_TakenThenAvailable()
    {
        var scenario = await SeedAsync(buyers: 1);
        var buyer = scenario.Buyers[0];

        await using var reserveContext = db.CreateContext();
        var reserved = await CreateService(reserveContext).ReserveAsync(buyer, new CreateBookingRequest
        {
            EventId = scenario.EventId,
            TicketIds = [scenario.SeatTicketId],
            GeneralAdmission = [new GeneralAdmissionItem { SectionId = scenario.PistaId, Quantity = 2 }]
        });
        Assert.True(reserved.IsSuccess);

        await using var cancelContext = db.CreateContext();
        Assert.True((await CreateService(cancelContext).CancelAsync(reserved.Data!.Id, buyer)).IsSuccess);

        await using var context = db.CreateContext();
        var seatId = (await context.Tickets.SingleAsync(t => t.Id == scenario.SeatTicketId)).SeatId;

        // The release's UPDATE ... RETURNING gave back all 3 tickets; only the seat is in the seat map.
        Assert.Collection(
            _seatChanges.Published,
            taken => AssertSeat(taken, SeatAvailability.Taken),
            freed => AssertSeat(freed, SeatAvailability.Available));

        void AssertSeat(SeatChange change, SeatAvailability status)
        {
            Assert.Equal(scenario.EventId, change.EventId);
            var seat = Assert.Single(change.Seats);
            Assert.Equal(scenario.SeatTicketId, seat.TicketId);
            Assert.Equal(seatId, seat.SeatId);
            Assert.NotEqual(scenario.PistaId, seat.SectionId);
            Assert.Equal(status, seat.Status);
        }
    }

    [DockerFact]
    public async Task Webhook_DeliveredTwice_ChangesNothingTheSecondTime()
    {
        var scenario = await SeedAsync(buyers: 1);
        var buyer = scenario.Buyers[0];

        await using var reserveContext = db.CreateContext();
        var reserved = await CreateService(reserveContext).ReserveAsync(
            buyer, new CreateBookingRequest { EventId = scenario.EventId, TicketIds = [scenario.SeatTicketId] });

        await using var checkoutContext = db.CreateContext();
        var checkout = await CreatePaymentService(checkoutContext).CheckoutAsync(reserved.Data!.Id, buyer);
        Assert.True((await WebhookAsync(checkout.Data!.PaymentId)).IsSuccess);

        _now = StartNow.AddMinutes(1);
        Assert.True((await WebhookAsync(checkout.Data.PaymentId)).IsSuccess);

        await using var context = db.CreateContext();
        var booking = await context.Bookings.SingleAsync(b => b.Id == reserved.Data.Id);
        Assert.Equal(BookingStatus.Confirmed, booking.Status);
        Assert.Equal(StartNow, booking.ConfirmedAt);
    }

    [DockerFact]
    public async Task TwoCheckoutsAtOnce_ShareOnePayment()
    {
        var scenario = await SeedAsync(buyers: 1);
        var buyer = scenario.Buyers[0];

        await using var reserveContext = db.CreateContext();
        var reserved = await CreateService(reserveContext).ReserveAsync(
            buyer, new CreateBookingRequest { EventId = scenario.EventId, TicketIds = [scenario.SeatTicketId] });

        using var start = new ManualResetEventSlim();
        var checkouts = Enumerable.Range(0, 5).Select(_ => Task.Run(async () =>
        {
            await using var context = db.CreateContext();
            var service = CreatePaymentService(context);
            start.Wait();
            return await service.CheckoutAsync(reserved.Data!.Id, buyer);
        })).ToArray();
        start.Set();
        var results = await Task.WhenAll(checkouts);

        Assert.All(results, r => Assert.True(r.IsSuccess, r.Error?.ToString()));
        Assert.Single(results.Select(r => r.Data!.PaymentId).Distinct());
        Assert.Single(results.Select(r => r.Data!.ClientSecret).Distinct());

        await using var check = db.CreateContext();
        var payment = await check.Payments.SingleAsync(p => p.BookingId == reserved.Data!.Id);
        Assert.Equal(FakePaymentProvider.ChargeIdOf(payment.Id), payment.ProviderPaymentId);
    }

    [DockerFact]
    public async Task LatePayment_Sells_WhenNoOneTookTheSeat()
    {
        var scenario = await SeedAsync(buyers: 1);
        var buyer = scenario.Buyers[0];

        await using var reserveContext = db.CreateContext();
        var reserved = await CreateService(reserveContext).ReserveAsync(
            buyer, new CreateBookingRequest { EventId = scenario.EventId, TicketIds = [scenario.SeatTicketId] });

        await using var checkoutContext = db.CreateContext();
        var checkout = await CreatePaymentService(checkoutContext).CheckoutAsync(reserved.Data!.Id, buyer);

        // The card was confirmed in time, but the webhook arrives after the hold.
        _now = StartNow.AddMinutes(11);
        Assert.True((await WebhookAsync(checkout.Data!.PaymentId)).IsSuccess);

        await using var context = db.CreateContext();
        Assert.Equal(TicketStatus.Sold, (await context.Tickets.SingleAsync(t => t.Id == scenario.SeatTicketId)).Status);
        Assert.Equal(BookingStatus.Confirmed, (await context.Bookings.SingleAsync(b => b.Id == reserved.Data.Id)).Status);
    }

    [DockerFact]
    public async Task LatePayment_IsRefunded_WhenAnotherUserTookTheSeat()
    {
        var scenario = await SeedAsync(buyers: 2);
        var (first, second) = (scenario.Buyers[0], scenario.Buyers[1]);
        var request = new CreateBookingRequest { EventId = scenario.EventId, TicketIds = [scenario.SeatTicketId] };

        await using var firstContext = db.CreateContext();
        var firstBooking = await CreateService(firstContext).ReserveAsync(first, request);

        await using var checkoutContext = db.CreateContext();
        var checkout = await CreatePaymentService(checkoutContext).CheckoutAsync(firstBooking.Data!.Id, first);

        _now = StartNow.AddMinutes(11);
        await using var secondContext = db.CreateContext();
        var secondBooking = await CreateService(secondContext).ReserveAsync(second, request);
        Assert.True(secondBooking.IsSuccess);

        Assert.True((await WebhookAsync(checkout.Data!.PaymentId)).IsSuccess);
        // Delivered again: refunded once only.
        Assert.True((await WebhookAsync(checkout.Data.PaymentId)).IsSuccess);

        // Rolled back: the seat stays with the second user, and the first user gets the money back.
        await using var context = db.CreateContext();
        var ticket = await context.Tickets.SingleAsync(t => t.Id == scenario.SeatTicketId);
        Assert.Equal(secondBooking.Data!.Id, ticket.BookingId);
        Assert.Equal(TicketStatus.Reserved, ticket.Status);
        Assert.NotEqual(BookingStatus.Confirmed, (await context.Bookings.SingleAsync(b => b.Id == firstBooking.Data.Id)).Status);
        Assert.Equal(PaymentStatus.Refunded, (await context.Payments.SingleAsync(p => p.Id == checkout.Data.PaymentId)).Status);
        Assert.Equal([checkout.Data.PaymentId], _provider.RefundedPayments);

        // With the payment refunded, the booking expires normally.
        await using var getContext = db.CreateContext();
        var first2 = await CreateService(getContext).GetByIdAsync(firstBooking.Data.Id, first);
        Assert.Equal(BookingStatus.Expired, first2.Data!.Status);
    }

    [DockerFact]
    public async Task Cancel_CancelsTheCharge_SoItCanNoLongerBePaid()
    {
        var scenario = await SeedAsync(buyers: 1);
        var buyer = scenario.Buyers[0];

        await using var reserveContext = db.CreateContext();
        var reserved = await CreateService(reserveContext).ReserveAsync(
            buyer, new CreateBookingRequest { EventId = scenario.EventId, TicketIds = [scenario.SeatTicketId] });

        await using var checkoutContext = db.CreateContext();
        var checkout = await CreatePaymentService(checkoutContext).CheckoutAsync(reserved.Data!.Id, buyer);

        await using var cancelContext = db.CreateContext();
        var cancelled = await CreateService(cancelContext).CancelAsync(reserved.Data.Id, buyer);

        Assert.Equal(BookingStatus.Cancelled, cancelled.Data!.Status);
        Assert.Equal(ChargeStatus.Cancelled, _provider.StatusOf(checkout.Data!.PaymentId));
        Assert.False(_provider.Pay(checkout.Data.PaymentId));

        await using var context = db.CreateContext();
        Assert.Equal(PaymentStatus.Cancelled, (await context.Payments.SingleAsync(p => p.Id == checkout.Data.PaymentId)).Status);
        Assert.Equal(TicketStatus.Available, (await context.Tickets.SingleAsync(t => t.Id == scenario.SeatTicketId)).Status);
    }

    [DockerFact]
    public async Task Expiration_CancelsTheCharge()
    {
        var scenario = await SeedAsync(buyers: 1);
        var buyer = scenario.Buyers[0];

        await using var reserveContext = db.CreateContext();
        var reserved = await CreateService(reserveContext).ReserveAsync(
            buyer, new CreateBookingRequest { EventId = scenario.EventId, TicketIds = [scenario.SeatTicketId] });

        await using var checkoutContext = db.CreateContext();
        var checkout = await CreatePaymentService(checkoutContext).CheckoutAsync(reserved.Data!.Id, buyer);

        _now = StartNow.AddMinutes(11);
        await using var getContext = db.CreateContext();
        var booking = await CreateService(getContext).GetByIdAsync(reserved.Data.Id, buyer);

        Assert.Equal(BookingStatus.Expired, booking.Data!.Status);
        Assert.Equal(ChargeStatus.Cancelled, _provider.StatusOf(checkout.Data!.PaymentId));

        await using var context = db.CreateContext();
        Assert.Equal(PaymentStatus.Cancelled, (await context.Payments.SingleAsync(p => p.Id == checkout.Data.PaymentId)).Status);
    }

    [DockerFact]
    public async Task WebhookAndCancelAtOnce_OfAPaidCharge_TheWebhookConfirms()
    {
        var scenario = await SeedAsync(buyers: 1);
        var buyer = scenario.Buyers[0];

        await using var reserveContext = db.CreateContext();
        var reserved = await CreateService(reserveContext).ReserveAsync(
            buyer, new CreateBookingRequest { EventId = scenario.EventId, TicketIds = [scenario.SeatTicketId] });

        await using var checkoutContext = db.CreateContext();
        var checkout = await CreatePaymentService(checkoutContext).CheckoutAsync(reserved.Data!.Id, buyer);
        _provider.Pay(checkout.Data!.PaymentId);

        using var start = new ManualResetEventSlim();
        var webhook = Task.Run(async () =>
        {
            await using var context = db.CreateContext();
            var service = CreatePaymentService(context);
            start.Wait();
            return await service.HandleWebhookAsync(
                FakePaymentProvider.ChargeIdOf(checkout.Data.PaymentId), FakePaymentProvider.ValidSignature);
        });
        var cancel = Task.Run(async () =>
        {
            await using var context = db.CreateContext();
            var service = CreateService(context);
            start.Wait();
            return await service.CancelAsync(reserved.Data.Id, buyer);
        });
        start.Set();

        Assert.True((await webhook).IsSuccess);
        // Either the charge was paid when the cancel asked (in progress), or the webhook had already confirmed it.
        Assert.Contains((await cancel).Error, new ErrorCode?[] { ErrorCode.PaymentInProgress, ErrorCode.InvalidBookingStatus });

        await using var check = db.CreateContext();
        Assert.Equal(BookingStatus.Confirmed, (await check.Bookings.SingleAsync(b => b.Id == reserved.Data.Id)).Status);
        Assert.Equal(TicketStatus.Sold, (await check.Tickets.SingleAsync(t => t.Id == scenario.SeatTicketId)).Status);
        Assert.Equal(PaymentStatus.Succeeded, (await check.Payments.SingleAsync(p => p.Id == checkout.Data.PaymentId)).Status);
        Assert.Empty(_provider.RefundedPayments);
    }

    [DockerFact]
    public async Task ManyUsers_ReserveTheSameSeat_WithTheRedisLock_OnlyOneReachesTheDatabase()
    {
        var scenario = await SeedAsync(buyers: 20);
        using var meterFactory = new TestMeterFactory();
        var ticketLock = new RedisTicketLockService(
            redis.Connection, new TicketingMetrics(meterFactory), NullLogger<RedisTicketLockService>.Instance);
        using var lockConflicts = new MetricCollector<long>(meterFactory, TicketingMetrics.MeterName, "ticketing.ticket_lock.conflicts");

        var results = await ReserveAtOnceAsync(
            scenario.Buyers,
            () => new CreateBookingRequest { EventId = scenario.EventId, TicketIds = [scenario.SeatTicketId] },
            ticketLock);

        var winner = Assert.Single(results, r => r.IsSuccess);
        Assert.All(results.Where(r => !r.IsSuccess), r => Assert.Equal(ErrorCode.TicketsUnavailable, r.Error));

        // Every loser was refused by Redis, before the database.
        Assert.Equal(19, lockConflicts.GetMeasurementSnapshot().Sum(m => m.Value));

        // The lock stays with the winner's booking for the hold.
        var owner = (string?)await redis.Connection.GetDatabase().StringGetAsync(RedisTicketLockService.KeyFor(scenario.SeatTicketId));
        Assert.EndsWith($":{winner.Data!.Id}", owner);

        await using var context = db.CreateContext();
        var ticket = await context.Tickets.SingleAsync(t => t.Id == scenario.SeatTicketId);
        Assert.Equal(winner.Data.Id, ticket.BookingId);
    }
}
