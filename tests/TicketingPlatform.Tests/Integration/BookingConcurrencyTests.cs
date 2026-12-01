using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ticketing_platform.Common;
using ticketing_platform.Common.Telemetry;
using ticketing_platform.Data;
using ticketing_platform.DTOs;
using ticketing_platform.Models;
using ticketing_platform.Repositories;
using ticketing_platform.Services;
using ticketing_platform.Services.Locking;
using ticketing_platform.Services.Payments;
using ticketing_platform.Services.Security;
using TicketingPlatform.Tests.Common;

namespace TicketingPlatform.Tests.Integration;

/// <summary>
/// The reserve against a real PostgreSQL: many users at the same time never get the same ticket, and a hold that ran
/// out is taken by the next user. Each simulated user has its own DbContext, like separate requests. Most tests run
/// with the Redis lock down (<see cref="DatabaseOnlyLock"/>), so the database alone decides; the last one adds a real
/// Redis in front.
/// </summary>
public class BookingConcurrencyTests(PostgresFixture db, RedisFixture redis)
    : IClassFixture<PostgresFixture>, IClassFixture<RedisFixture>
{
    private static readonly DateTime StartNow = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    // Not asserted here (BookingServiceTests covers the counters); the service just needs one.
    private static readonly TicketingMetrics Metrics = new(new TestMeterFactory());

    private DateTime _now = StartNow;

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

    private BookingService CreateService(AppDbContext context, ITicketLockService? ticketLock = null)
    {
        var time = new Mock<TimeProvider>();
        time.Setup(t => t.GetUtcNow()).Returns(() => new DateTimeOffset(_now));

        return new BookingService(
            new BookingRepository(context),
            new EventRepository(context),
            new VenueRepository(context),
            new TicketRepository(context),
            new FakePaymentService(),
            ticketLock ?? new DatabaseOnlyLock(),
            time.Object,
            Metrics,
            NullLogger<BookingService>.Instance);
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
    public async Task ExpiredReservation_IsTakenByTheNextUser_AndTheFirstCanNoLongerConfirm()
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

        await using var confirmContext = db.CreateContext();
        var confirm = await CreateService(confirmContext).ConfirmAsync(
            firstBooking.Data!.Id, first,
            new ConfirmBookingRequest { PaymentDetails = new PaymentDetailsRequest { CardNumber = "4242424242424242", HolderName = "A" } });

        Assert.Equal(ErrorCode.BookingExpired, confirm.Error);

        await using var context = db.CreateContext();
        var ticket = await context.Tickets.SingleAsync(t => t.Id == scenario.SeatTicketId);
        Assert.Equal(secondBooking.Data!.Id, ticket.BookingId);
        Assert.Equal(TicketStatus.Reserved, ticket.Status);
        Assert.Equal(BookingStatus.Expired, (await context.Bookings.SingleAsync(b => b.Id == firstBooking.Data.Id)).Status);
    }

    [DockerFact]
    public async Task Confirm_SellsTheTickets_AndCancel_PutsThemBackOnSale()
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

        await using var confirmContext = db.CreateContext();
        var confirmed = await CreateService(confirmContext).ConfirmAsync(
            again.Data!.Id, other,
            new ConfirmBookingRequest { PaymentDetails = new PaymentDetailsRequest { CardNumber = "4242424242424242", HolderName = "B" } });
        Assert.Equal(BookingStatus.Confirmed, confirmed.Data!.Status);

        await using var context = db.CreateContext();
        Assert.Equal(TicketStatus.Sold, (await context.Tickets.SingleAsync(t => t.Id == scenario.SeatTicketId)).Status);
        Assert.Equal(5, await context.Tickets.CountAsync(t => t.SectionId == scenario.PistaId && t.Status == TicketStatus.Available));

        // The cancelled booking keeps its items as history.
        Assert.Equal(3, await context.BookingItems.CountAsync(i => i.BookingId == reserved.Data.Id));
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
