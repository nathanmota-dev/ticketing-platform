using Microsoft.EntityFrameworkCore;
using Npgsql;
using ticketing_platform.Data;
using ticketing_platform.Models;

namespace ticketing_platform.Repositories;

public sealed class PaymentRepository(AppDbContext dbContext) : IPaymentRepository
{
    private const string ActiveIndex = "ix_payments_booking_id_active";

    // How the statuses are stored (HasConversion<string>), for the SQL updates.
    private static readonly string Pending = nameof(PaymentStatus.Pending);
    private static readonly string Succeeded = nameof(PaymentStatus.Succeeded);
    private static readonly string Cancelled = nameof(PaymentStatus.Cancelled);
    private static readonly string Refunded = nameof(PaymentStatus.Refunded);

    /// <summary>The longest <c>last_error</c> kept (the column's length).</summary>
    private const int MaxErrorLength = 500;

    public Task<Payment?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        dbContext.Payments.FirstOrDefaultAsync(p => p.Id == id, cancellationToken);

    public Task<Payment?> GetByProviderIdAsync(string providerPaymentId, CancellationToken cancellationToken = default) =>
        dbContext.Payments.FirstOrDefaultAsync(p => p.ProviderPaymentId == providerPaymentId, cancellationToken);

    public Task<Payment?> GetActiveForBookingAsync(Guid bookingId, CancellationToken cancellationToken = default) =>
        dbContext.Payments.FirstOrDefaultAsync(
            p => p.BookingId == bookingId && (p.Status == PaymentStatus.Pending || p.Status == PaymentStatus.Succeeded),
            cancellationToken);

    public async Task<bool> TryInsertAsync(Payment payment, CancellationToken cancellationToken = default)
    {
        var entry = dbContext.Payments.Add(payment);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: ActiveIndex
        })
        {
            // Not inserted: stop tracking it, or the next SaveChanges would try again.
            entry.State = EntityState.Detached;
            return false;
        }
    }

    public async Task<bool> MarkSucceededAsync(Guid paymentId, DateTime now, CancellationToken cancellationToken = default) =>
        await dbContext.Database.ExecuteSqlAsync(
            $"""
             UPDATE payments
             SET status = {Succeeded}, updated_at = {now}
             WHERE id = {paymentId} AND status = {Pending}
             """,
            cancellationToken) == 1;

    public async Task<bool> MarkCancelledAsync(Guid paymentId, DateTime now, CancellationToken cancellationToken = default) =>
        await dbContext.Database.ExecuteSqlAsync(
            $"""
             UPDATE payments
             SET status = {Cancelled}, updated_at = {now}
             WHERE id = {paymentId} AND status = {Pending}
             """,
            cancellationToken) == 1;

    public async Task<bool> MarkRefundedAsync(Guid paymentId, DateTime now, CancellationToken cancellationToken = default) =>
        await dbContext.Database.ExecuteSqlAsync(
            $"""
             UPDATE payments
             SET status = {Refunded}, updated_at = {now}
             WHERE id = {paymentId} AND status IN ({Pending}, {Cancelled})
             """,
            cancellationToken) == 1;

    public Task SetLastErrorAsync(Guid paymentId, string? error, DateTime now, CancellationToken cancellationToken = default)
    {
        var lastError = error is { Length: > MaxErrorLength } ? error[..MaxErrorLength] : error;
        return dbContext.Database.ExecuteSqlAsync(
            $"""
             UPDATE payments
             SET last_error = {lastError}, updated_at = {now}
             WHERE id = {paymentId} AND status = {Pending}
             """,
            cancellationToken);
    }

    public Task SetProviderIdAsync(
        Guid paymentId, string providerPaymentId, DateTime now, CancellationToken cancellationToken = default) =>
        dbContext.Database.ExecuteSqlAsync(
            $"""
             UPDATE payments
             SET provider_payment_id = {providerPaymentId}, updated_at = {now}
             WHERE id = {paymentId} AND provider_payment_id IS NULL
             """,
            cancellationToken);
}
