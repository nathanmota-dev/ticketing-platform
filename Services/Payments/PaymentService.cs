using ticketing_platform.Common;
using ticketing_platform.Common.Telemetry;
using ticketing_platform.DTOs;
using ticketing_platform.Models;
using ticketing_platform.Repositories;
using ticketing_platform.Services.Security;

namespace ticketing_platform.Services.Payments;

/// <summary>
/// The payment rules. Talks to the provider only through <see cref="IPaymentProvider"/>, so it doesn't know which one
/// is behind it.
/// </summary>
public sealed class PaymentService(
    IPaymentProvider provider,
    IPaymentRepository paymentRepository,
    IBookingRepository bookingRepository,
    BookingHolds holds,
    TimeProvider timeProvider,
    TicketingMetrics metrics,
    ILogger<PaymentService> logger) : IPaymentService
{
    /// <summary>Every charge is in reais.</summary>
    public const string Currency = "brl";

    /// <summary>The least time left on the hold to start paying. A Pix code can't last less than this.</summary>
    public static readonly TimeSpan MinHoldLeft = TimeSpan.FromSeconds(60);

    public async Task<ServiceResult<CheckoutResponse>> CheckoutAsync(
        Guid bookingId, CurrentUser caller, CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;

        var booking = await holds.GetAccessibleAsync(bookingId, caller, cancellationToken);
        if (booking is null)
        {
            return Fail(ErrorCode.BookingNotFound);
        }

        if (await holds.ExpireIfDueAsync(booking, now, cancellationToken))
        {
            return Fail(ErrorCode.BookingExpired);
        }

        if (booking.Status != BookingStatus.Pending)
        {
            return Fail(ErrorCode.InvalidBookingStatus);
        }

        if (booking.Event.Status != EventStatus.Published)
        {
            return Fail(ErrorCode.InvalidEventStatus);
        }

        // Batches saved before Tickets:MinPrice existed can still add up to less than the provider charges.
        if (booking.TotalAmount < TicketSettings.ProviderMinimumCharge)
        {
            return Fail(ErrorCode.BookingBelowMinimumCharge);
        }

        if (booking.ExpiresAt - now < MinHoldLeft)
        {
            return Fail(ErrorCode.HoldTooShort);
        }

        // The payment row is committed before the provider is called, with no transaction open during the HTTP call.
        // Its id is the idempotency key, so a retry after a failure in between gets the same charge, never a second.
        var created = false;
        var payment = await paymentRepository.GetActiveForBookingAsync(booking.Id, cancellationToken);
        if (payment is null)
        {
            payment = new Payment
            {
                BookingId = booking.Id,
                Amount = booking.TotalAmount,
                Currency = Currency,
                CreatedAt = now,
                UpdatedAt = now
            };

            created = await paymentRepository.TryInsertAsync(payment, cancellationToken);
            if (!created)
            {
                // Another checkout of this booking inserted its payment first: answer with that one.
                payment = await paymentRepository.GetActiveForBookingAsync(booking.Id, cancellationToken);
            }
        }

        // A succeeded payment with a pending booking only exists mid-webhook; there's nothing left to pay.
        if (payment is null || payment.Status != PaymentStatus.Pending)
        {
            return Fail(ErrorCode.Conflict);
        }

        Charge charge;
        try
        {
            charge = payment.ProviderPaymentId is null
                ? await provider.CreateChargeAsync(
                    new CreateChargeInput(payment.Id, booking.Id, payment.Amount, payment.Currency, booking.ExpiresAt),
                    cancellationToken)
                : await provider.GetChargeAsync(payment.ProviderPaymentId, cancellationToken);
        }
        catch (PaymentProviderException e)
        {
            logger.LogWarning(e, "Payment provider {Provider} failed on the checkout of payment {PaymentId}",
                provider.Name, payment.Id);
            return Fail(ErrorCode.PaymentProviderUnavailable);
        }

        if (payment.ProviderPaymentId is null)
        {
            await paymentRepository.SetProviderIdAsync(payment.Id, charge.ProviderChargeId, now, cancellationToken);
        }

        if (created)
        {
            metrics.PaymentCreated();
            logger.LogInformation(
                "Payment {PaymentId} ({ProviderPaymentId}) created for booking {BookingId} by user {UserId}",
                payment.Id, charge.ProviderChargeId, booking.Id, caller.UserId);
        }

        return ServiceResult<CheckoutResponse>.Success(new CheckoutResponse
        {
            PaymentId = payment.Id,
            ClientSecret = charge.ClientSecret,
            PublishableKey = provider.PublicKey,
            Amount = payment.Amount,
            Currency = payment.Currency,
            ExpiresAt = booking.ExpiresAt
        });
    }

    public async Task<ServiceResult> HandleWebhookAsync(
        string payload, string signature, CancellationToken cancellationToken = default)
    {
        var paymentEvent = provider.ParseWebhook(payload, signature);
        if (paymentEvent is null)
        {
            logger.LogWarning("Webhook with an invalid signature refused");
            return ServiceResult.Failure(ErrorCode.InvalidWebhookSignature);
        }

        // Declines, cancellations and refunds come in the next PR. Answering 200 stops the provider from retrying.
        if (paymentEvent.Type != PaymentEventType.Succeeded)
        {
            return ServiceResult.Success();
        }

        await ConfirmPaidAsync(paymentEvent, cancellationToken);
        return ServiceResult.Success();
    }

    /// <summary>
    /// Sells the tickets of a paid charge's booking and confirms it, if the payment is still pending and the booking
    /// still holds every ticket. Anything else is logged and left as it is.
    /// </summary>
    private async Task ConfirmPaidAsync(PaymentEvent paid, CancellationToken cancellationToken)
    {
        // The id from the metadata covers a webhook that arrives before the checkout saved the provider's id.
        var payment = await paymentRepository.GetByProviderIdAsync(paid.ProviderChargeId, cancellationToken)
                      ?? (paid.PaymentId is { } paymentId
                          ? await paymentRepository.GetByIdAsync(paymentId, cancellationToken)
                          : null);

        if (payment is null)
        {
            logger.LogWarning("Paid charge {ProviderPaymentId} has no payment", paid.ProviderChargeId);
            return;
        }

        if (paid.Amount != payment.Amount || !string.Equals(paid.Currency, payment.Currency, StringComparison.OrdinalIgnoreCase))
        {
            logger.LogError(
                "Paid charge {ProviderPaymentId} doesn't match payment {PaymentId}: {PaidAmount} {PaidCurrency}, expected {Amount} {Currency}",
                paid.ProviderChargeId, payment.Id, paid.Amount, paid.Currency, payment.Amount, payment.Currency);
            return;
        }

        var booking = await bookingRepository.GetByIdAsync(payment.BookingId, cancellationToken);
        if (booking is null)
        {
            logger.LogError("Payment {PaymentId} points to a missing booking {BookingId}", payment.Id, payment.BookingId);
            return;
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;

        // Returning before the commit disposes the transaction, which rolls everything back.
        await using var transaction = await bookingRepository.BeginTransactionAsync(cancellationToken);

        if (!await paymentRepository.MarkSucceededAsync(payment.Id, now, cancellationToken))
        {
            logger.LogInformation("Payment {PaymentId} was already handled; repeated webhook ignored", payment.Id);
            return;
        }

        // The hold's end isn't checked: a late payment still sells when no one took the tickets in the meantime.
        var sold = await bookingRepository.SellTicketsAsync(booking.Id, cancellationToken);
        if (sold != booking.Items.Count)
        {
            // The booking was cancelled or expired and its tickets went to someone else. The refund comes in the next
            // PR; until then the payment stays pending and nothing is sold twice.
            logger.LogWarning(
                "Payment {PaymentId} was paid but booking {BookingId} holds {Sold} of {Count} tickets; needs a refund",
                payment.Id, booking.Id, sold, booking.Items.Count);
            return;
        }

        booking.Status = BookingStatus.Confirmed;
        booking.ConfirmedAt = now;
        await bookingRepository.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        // The tickets are sold: the database refuses them from now on, so the lock has nothing left to filter.
        await holds.UnlockAsync(booking);

        metrics.PaymentSucceeded();
        metrics.BookingConfirmed();
        logger.LogInformation("Payment {PaymentId} succeeded; booking {BookingId} confirmed", payment.Id, booking.Id);
    }

    private static ServiceResult<CheckoutResponse> Fail(ErrorCode code) => ServiceResult<CheckoutResponse>.Failure(code);
}
