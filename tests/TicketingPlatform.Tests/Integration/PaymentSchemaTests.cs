using Microsoft.EntityFrameworkCore;
using Npgsql;
using ticketing_platform.Models;
using ticketing_platform.Services;

namespace TicketingPlatform.Tests.Integration;

/// <summary>
/// The <c>payments</c> indexes against a real PostgreSQL: a booking has at most one live payment (pending or
/// succeeded), any number of finished ones, and a provider id belongs to one payment. The partial index filter is
/// plain SQL over the stored enum names, so only the database can show it matches them.
/// </summary>
public class PaymentSchemaTests(PostgresFixture db) : IClassFixture<PostgresFixture>
{
    private static readonly DateTime Now = new(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);

    private async Task<Guid> SeedBookingAsync()
    {
        await using var context = db.CreateContext();

        var user = new User { Name = "Buyer", Email = $"{Guid.NewGuid():N}@test.dev", PasswordHash = "x" };
        var venue = new Venue
        {
            Name = "Arena",
            Address = "Rua 1",
            City = "São Paulo",
            State = "SP",
            Country = "BR",
            CreatedById = user.Id
        };
        venue.Sections.Add(new VenueSection { Name = "Pista", Type = VenueSectionType.GeneralAdmission, Capacity = 5 });
        var ev = new Event
        {
            OrganizerId = user.Id,
            VenueId = venue.Id,
            Name = "Show",
            Category = "show",
            StartsAt = Now.AddDays(30),
            Status = EventStatus.Published
        };
        var booking = new Booking
        {
            UserId = user.Id,
            EventId = ev.Id,
            TotalAmount = 200m,
            ExpiresAt = Now.Add(new BookingSettings().HoldDuration),
            CreatedAt = Now
        };

        context.Users.Add(user);
        context.Venues.Add(venue);
        context.Events.Add(ev);
        context.Bookings.Add(booking);
        await context.SaveChangesAsync();

        return booking.Id;
    }

    private async Task AddPaymentAsync(Guid bookingId, PaymentStatus status, string? providerPaymentId = null)
    {
        await using var context = db.CreateContext();
        context.Payments.Add(new Payment
        {
            BookingId = bookingId,
            ProviderPaymentId = providerPaymentId,
            Amount = 200m,
            Currency = "brl",
            Status = status,
            CreatedAt = Now,
            UpdatedAt = Now
        });
        await context.SaveChangesAsync();
    }

    private static void AssertUniqueViolation(DbUpdateException exception, string index)
    {
        var postgres = Assert.IsType<PostgresException>(exception.InnerException);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, postgres.SqlState);
        Assert.Equal(index, postgres.ConstraintName);
    }

    [DockerFact]
    public async Task Insert_FailsWithUniqueViolation_WhenTheBookingAlreadyHasAPendingPayment()
    {
        var bookingId = await SeedBookingAsync();
        await AddPaymentAsync(bookingId, PaymentStatus.Pending);

        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => AddPaymentAsync(bookingId, PaymentStatus.Pending));

        AssertUniqueViolation(exception, "ix_payments_booking_id_active");
    }

    [DockerFact]
    public async Task Insert_FailsWithUniqueViolation_WhenTheBookingHasPendingAndSucceeded()
    {
        var bookingId = await SeedBookingAsync();
        await AddPaymentAsync(bookingId, PaymentStatus.Pending);

        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => AddPaymentAsync(bookingId, PaymentStatus.Succeeded));

        AssertUniqueViolation(exception, "ix_payments_booking_id_active");
    }

    [DockerFact]
    public async Task Insert_Succeeds_WhenTheOtherPaymentsOfTheBookingAreFinished()
    {
        var bookingId = await SeedBookingAsync();
        await AddPaymentAsync(bookingId, PaymentStatus.Cancelled);
        await AddPaymentAsync(bookingId, PaymentStatus.Refunded);
        await AddPaymentAsync(bookingId, PaymentStatus.Cancelled);

        await AddPaymentAsync(bookingId, PaymentStatus.Pending);

        await using var context = db.CreateContext();
        Assert.Equal(4, await context.Payments.CountAsync(p => p.BookingId == bookingId));
    }

    [DockerFact]
    public async Task Insert_FailsWithUniqueViolation_WhenTheProviderIdIsTaken()
    {
        var providerPaymentId = $"pi_{Guid.NewGuid():N}";
        await AddPaymentAsync(await SeedBookingAsync(), PaymentStatus.Pending, providerPaymentId);

        var exception = await Assert.ThrowsAsync<DbUpdateException>(
            async () => await AddPaymentAsync(await SeedBookingAsync(), PaymentStatus.Pending, providerPaymentId));

        AssertUniqueViolation(exception, "ix_payments_provider_payment_id");
    }

    [DockerFact]
    public async Task Insert_Succeeds_WhenSeveralPaymentsHaveNoProviderIdYet()
    {
        await AddPaymentAsync(await SeedBookingAsync(), PaymentStatus.Pending);
        await AddPaymentAsync(await SeedBookingAsync(), PaymentStatus.Pending);
    }
}
