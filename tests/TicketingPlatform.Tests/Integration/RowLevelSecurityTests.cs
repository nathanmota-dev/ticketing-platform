using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Npgsql;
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
using ticketing_platform.Services.Security;
using TicketingPlatform.Tests.Common;
using ticketing_platform.Services.WaitingQueue;

namespace TicketingPlatform.Tests.Integration;

/// <summary>
/// The row-level security of bookings, booking_items and payments against a real PostgreSQL, with every context running
/// as the API does (role <c>ticketing_app</c> and the caller set by <see cref="RowLevelSecurityInterceptor"/>). A user
/// sees only their own rows, an admin and the webhook see every row, and an anonymous request sees none.
/// </summary>
public class RowLevelSecurityTests(PostgresFixture db) : IClassFixture<PostgresFixture>
{
    private static readonly DateTime Now = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    private static readonly TicketingMetrics Metrics = new(new TestMeterFactory());
    private readonly RecordingSeatChangePublisher _seatChanges = new();

    private readonly FakePaymentProvider _provider = new();

    /// <summary>A published event with a general admission section of 5, and two buyers.</summary>
    private sealed record Scenario(Guid EventId, Guid PistaId, CurrentUser Buyer, CurrentUser Other);

    /// <summary>A booking paid by the buyer through the services, all under RLS.</summary>
    private sealed record Purchase(Scenario Scenario, Guid BookingId, Guid PaymentId);

    private static DbAccessContext As(CurrentUser user)
    {
        var access = new DbAccessContext();
        access.AsUser(user.UserId, user.IsAdmin);
        return access;
    }

    private static DbAccessContext AsSystem()
    {
        var access = new DbAccessContext();
        access.AsSystem();
        return access;
    }

    private async Task<Scenario> SeedAsync()
    {
        // As the owner, like the organizer's earlier requests: none of these tables has RLS.
        await using var context = db.CreateContext();

        var users = Enumerable.Range(0, 3)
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
        var pista = new VenueSection { Name = "Pista", Type = VenueSectionType.GeneralAdmission, Capacity = 5 };
        venue.Sections.Add(pista);
        context.Venues.Add(venue);

        var ev = new Event
        {
            OrganizerId = users[0].Id,
            VenueId = venue.Id,
            Name = "Show",
            Category = "show",
            StartsAt = Now.AddDays(30),
            Status = EventStatus.Published
        };
        context.Events.Add(ev);

        var batch = new TicketBatch { EventId = ev.Id, SectionId = pista.Id, Number = 1, Price = 200m, Quantity = 5, CreatedAt = Now };
        context.TicketBatches.Add(batch);
        await context.SaveChangesAsync();
        await new TicketRepository(context).InsertGeneralAdmissionTicketsAsync(batch);

        return new Scenario(
            ev.Id, pista.Id, new CurrentUser(users[1].Id, IsAdmin: false), new CurrentUser(users[2].Id, IsAdmin: false));
    }

    private static TimeProvider Clock()
    {
        var time = new Mock<TimeProvider>();
        time.Setup(t => t.GetUtcNow()).Returns(new DateTimeOffset(Now));
        return time.Object;
    }

    private BookingHolds Holds(AppDbContext context) =>
        new(new BookingRepository(context), new PaymentRepository(context), _provider,
            new DatabaseOnlyLock(), _seatChanges, Metrics, NullLogger<BookingHolds>.Instance);

    private BookingService BookingService(AppDbContext context) =>
        new(
            new BookingRepository(context),
            new EventRepository(context),
            new VenueRepository(context),
            new TicketRepository(context),
            new DatabaseOnlyLock(),
            Holds(context),
            _seatChanges,
            new NoOpHoldExpiryScheduler(),
            new DisabledWaitingQueue(),
            Options.Create(new BookingSettings()),
            Clock(),
            Metrics,
            NullLogger<BookingService>.Instance);

    private PaymentService PaymentService(AppDbContext context, DbAccessContext access) =>
        new(_provider, new PaymentRepository(context), new BookingRepository(context), Holds(context), new DisabledWaitingQueue(),
            access, Clock(),
            Metrics, NullLogger<PaymentService>.Instance);

    /// <summary>Reserve and checkout as the buyer, then the "paid" webhook as the API does it: all under RLS.</summary>
    private async Task<Purchase> BuyAsync()
    {
        var scenario = await SeedAsync();

        Guid bookingId;
        await using (var context = db.CreateContext(As(scenario.Buyer)))
        {
            var reserved = await BookingService(context).ReserveAsync(scenario.Buyer, new CreateBookingRequest
            {
                EventId = scenario.EventId,
                GeneralAdmission = [new GeneralAdmissionItem { SectionId = scenario.PistaId, Quantity = 2 }]
            });
            Assert.True(reserved.IsSuccess, reserved.Error?.ToString());
            bookingId = reserved.Data!.Id;
        }

        Guid paymentId;
        await using (var context = db.CreateContext(As(scenario.Buyer)))
        {
            var checkout = await PaymentService(context, As(scenario.Buyer)).CheckoutAsync(bookingId, scenario.Buyer);
            Assert.True(checkout.IsSuccess, checkout.Error?.ToString());
            paymentId = checkout.Data!.PaymentId;
        }

        // The webhook is anonymous: the request starts with an empty context and the service switches it to system.
        _provider.Pay(paymentId);
        var webhookAccess = new DbAccessContext();
        await using (var context = db.CreateContext(webhookAccess))
        {
            var paid = await PaymentService(context, webhookAccess).HandleWebhookAsync(
                FakePaymentProvider.ChargeIdOf(paymentId), FakePaymentProvider.ValidSignature);
            Assert.True(paid.IsSuccess, paid.Error?.ToString());
        }

        return new Purchase(scenario, bookingId, paymentId);
    }

    private async Task<(int Bookings, int Items, int Payments)> VisibleAsync(DbAccessContext access, Guid bookingId)
    {
        await using var context = db.CreateContext(access);
        return (
            await context.Bookings.CountAsync(b => b.Id == bookingId),
            await context.BookingItems.CountAsync(i => i.BookingId == bookingId),
            await context.Payments.CountAsync(p => p.BookingId == bookingId));
    }

    // ---- Connection ----

    [DockerFact]
    public async Task Interceptor_RunsTheConnectionAsTheAppRole_WithTheCaller()
    {
        var user = new CurrentUser(Guid.NewGuid(), IsAdmin: true);
        await using var context = db.CreateContext(As(user));

        var settings = await context.Database
            .SqlQueryRaw<string>(
                "SELECT concat_ws('|', current_user, current_setting('app.user_id'), current_setting('app.is_admin'), " +
                "current_setting('app.system')) AS \"Value\"")
            .SingleAsync();

        Assert.Equal($"{RowLevelSecurityInterceptor.AppRole}|{user.UserId}|on|off", settings);
    }

    // ---- Purchase ----

    [DockerFact]
    public async Task Purchase_ReservesPaysAndConfirms_UnderRowLevelSecurity()
    {
        var purchase = await BuyAsync();

        await using var owner = db.CreateContext();
        var booking = await owner.Bookings.SingleAsync(b => b.Id == purchase.BookingId);
        Assert.Equal(BookingStatus.Confirmed, booking.Status);
    }

    // ---- Visibility ----

    [DockerFact]
    public async Task Owner_SeesTheirBookingItemsAndPayments()
    {
        var purchase = await BuyAsync();

        Assert.Equal((1, 2, 1), await VisibleAsync(As(purchase.Scenario.Buyer), purchase.BookingId));
    }

    [DockerFact]
    public async Task OtherUser_SeesNothing_AndGetsNotFound()
    {
        var purchase = await BuyAsync();
        var other = purchase.Scenario.Other;

        Assert.Equal((0, 0, 0), await VisibleAsync(As(other), purchase.BookingId));

        await using var context = db.CreateContext(As(other));
        var mine = await BookingService(context).ListMineAsync(other, new BookingQuery());
        var byId = await BookingService(context).GetByIdAsync(purchase.BookingId, other);
        Assert.Equal(0, mine.Data!.Total);
        Assert.Equal(ticketing_platform.Common.ErrorCode.BookingNotFound, byId.Error);
    }

    [DockerFact]
    public async Task AdminAndSystem_SeeEveryRow()
    {
        var purchase = await BuyAsync();
        var admin = new CurrentUser(Guid.NewGuid(), IsAdmin: true);

        Assert.Equal((1, 2, 1), await VisibleAsync(As(admin), purchase.BookingId));
        Assert.Equal((1, 2, 1), await VisibleAsync(AsSystem(), purchase.BookingId));
    }

    [DockerFact]
    public async Task Anonymous_SeesNothing()
    {
        var purchase = await BuyAsync();

        Assert.Equal((0, 0, 0), await VisibleAsync(new DbAccessContext(), purchase.BookingId));
    }

    [DockerFact]
    public async Task Anonymous_StillReadsTheTicketsOfAnEvent()
    {
        var purchase = await BuyAsync();

        await using var context = db.CreateContext(new DbAccessContext());
        Assert.Equal(5, await context.Tickets.CountAsync(t => t.EventId == purchase.Scenario.EventId));
    }

    // ---- Writes ----

    [DockerFact]
    public async Task User_CannotCreateABookingForAnotherUser()
    {
        var scenario = await SeedAsync();

        await using var context = db.CreateContext(As(scenario.Buyer));
        context.Bookings.Add(new Booking
        {
            UserId = scenario.Other.UserId,
            EventId = scenario.EventId,
            Status = BookingStatus.Pending,
            ExpiresAt = Now.AddMinutes(10)
        });

        var error = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, Assert.IsType<PostgresException>(error.InnerException).SqlState);
    }

    [DockerFact]
    public async Task User_CannotChangeAnotherUsersBooking()
    {
        var purchase = await BuyAsync();

        await using var context = db.CreateContext(As(purchase.Scenario.Other));
        var changed = await context.Database.ExecuteSqlAsync(
            $"UPDATE bookings SET status = 'Cancelled' WHERE id = {purchase.BookingId}");

        Assert.Equal(0, changed);
    }

    // ---- Hold expiry ----

    [DockerFact]
    public async Task HoldExpiryHandler_ExpiresTheBookingOfAnyUser_AsSystem()
    {
        var scenario = await SeedAsync();
        Guid bookingId;
        await using (var context = db.CreateContext(As(scenario.Buyer)))
        {
            var reserved = await BookingService(context).ReserveAsync(scenario.Buyer, new CreateBookingRequest
            {
                EventId = scenario.EventId,
                GeneralAdmission = [new GeneralAdmissionItem { SectionId = scenario.PistaId, Quantity = 2 }]
            });
            Assert.True(reserved.IsSuccess, reserved.Error?.ToString());
            bookingId = reserved.Data!.Id;
        }

        // The consumer's scope starts empty, like an anonymous request; the handler switches it to system.
        var access = new DbAccessContext();
        var afterTheHold = new Mock<TimeProvider>();
        afterTheHold.Setup(t => t.GetUtcNow()).Returns(new DateTimeOffset(Now.AddMinutes(11)));
        HoldExpiryOutcome outcome;
        await using (var context = db.CreateContext(access))
        {
            var handler = new HoldExpiryHandler(
                access, new BookingRepository(context), Holds(context), afterTheHold.Object, Metrics,
                NullLogger<HoldExpiryHandler>.Instance);
            outcome = await handler.HandleAsync(bookingId, CancellationToken.None);
        }

        Assert.Equal(HoldExpiryOutcome.Expired, outcome);
        await using var owner = db.CreateContext();
        Assert.Equal(BookingStatus.Expired, (await owner.Bookings.SingleAsync(b => b.Id == bookingId)).Status);
        Assert.Equal(0, await owner.Tickets.CountAsync(t => t.BookingId == bookingId));
    }

    /// <summary>The Redis lock answering as if Redis were down: the database alone decides.</summary>
    private sealed class DatabaseOnlyLock : ITicketLockService
    {
        public Task<TicketLockResult> TryAcquireAsync(IReadOnlyCollection<Guid> ticketIds, TicketLockOwner booking, TimeSpan ttl) =>
            Task.FromResult(TicketLockResult.Unavailable);

        public Task ReleaseAsync(IReadOnlyCollection<Guid> ticketIds, TicketLockOwner booking) => Task.CompletedTask;
    }
}
