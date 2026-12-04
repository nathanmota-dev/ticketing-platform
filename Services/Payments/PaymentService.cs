using ticketing_platform.Common;
using ticketing_platform.Common.Telemetry;
using ticketing_platform.Data.Security;
using ticketing_platform.DTOs;
using ticketing_platform.Models;
using ticketing_platform.Repositories;
using ticketing_platform.Services.Security;
using ticketing_platform.Services.WaitingQueue;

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
    IWaitingQueue waitingQueue,
    DbAccessContext dbAccess,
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

        // The provider acts for nobody, on any user's booking: past the signature check the webhook sees every row.
        dbAccess.AsSystem();

        // Answering 200 to what isn't handled stops the provider from retrying.
        return paymentEvent.Type switch
        {
            PaymentEventType.Succeeded => await ConfirmPaidAsync(paymentEvent, cancellationToken),
            PaymentEventType.Failed => await RecordFailureAsync(paymentEvent, cancellationToken),
            PaymentEventType.Cancelled => await RecordCancelAsync(paymentEvent, cancellationToken),
            _ => ServiceResult.Success()
        };
    }

    /// <summary>
    /// Sells the tickets of a paid charge's booking and confirms it, if the payment is still pending and the booking
    /// still holds every ticket. When it doesn't (someone else took them, or the booking was cancelled or expired), or
    /// the payment was cancelled here, the charge is refunded. Unknown charges and repeats are logged and left alone.
    /// </summary>
    private async Task<ServiceResult> ConfirmPaidAsync(PaymentEvent paid, CancellationToken cancellationToken)
    {
        var payment = await FindPaymentAsync(paid, cancellationToken);
        if (payment is null)
        {
            logger.LogWarning("Paid charge {ProviderPaymentId} has no payment", paid.ProviderChargeId);
            return ServiceResult.Success();
        }

        if (paid.Amount != payment.Amount || !string.Equals(paid.Currency, payment.Currency, StringComparison.OrdinalIgnoreCase))
        {
            logger.LogError(
                "Paid charge {ProviderPaymentId} doesn't match payment {PaymentId}: {PaidAmount} {PaidCurrency}, expected {Amount} {Currency}",
                paid.ProviderChargeId, payment.Id, paid.Amount, paid.Currency, payment.Amount, payment.Currency);
            return ServiceResult.Success();
        }

        // Cancelled here but paid at the provider: the cancel never reached the charge (the checkout failed before
        // saving its id, or the provider was down during the expiration). The booking is gone, so the money goes back.
        if (payment.Status == PaymentStatus.Cancelled)
        {
            return await RefundLateAsync(payment, paid.ProviderChargeId, "the payment was cancelled", cancellationToken);
        }

        var booking = await bookingRepository.GetByIdAsync(payment.BookingId, cancellationToken);
        if (booking is null)
        {
            logger.LogError("Payment {PaymentId} points to a missing booking {BookingId}", payment.Id, payment.BookingId);
            return ServiceResult.Success();
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;

        // Returning before the commit disposes the transaction, which rolls everything back.
        await using (var transaction = await bookingRepository.BeginTransactionAsync(cancellationToken))
        {
            if (!await paymentRepository.MarkSucceededAsync(payment.Id, now, cancellationToken))
            {
                logger.LogInformation("Payment {PaymentId} was already handled; repeated webhook ignored", payment.Id);
                return ServiceResult.Success();
            }

            // The hold's end isn't checked: a late payment still sells when no one took the tickets in the meantime.
            var sold = await bookingRepository.SellTicketsAsync(booking.Id, cancellationToken);
            if (sold == booking.Items.Count)
            {
                booking.Status = BookingStatus.Confirmed;
                booking.ConfirmedAt = now;
                await bookingRepository.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                // The tickets are sold: the database refuses them from now on, so the lock has nothing left to filter.
                await holds.UnlockAsync(booking);

                // The purchase is done: the buyer's place in the waiting queue goes to the next user in line.
                await waitingQueue.ReleaseAsync(booking.UserId);

                metrics.PaymentSucceeded();
                metrics.BookingConfirmed();
                logger.LogInformation("Payment {PaymentId} succeeded; booking {BookingId} confirmed", payment.Id, booking.Id);
                return ServiceResult.Success();
            }

            logger.LogWarning(
                "Payment {PaymentId} was paid but booking {BookingId} holds {Sold} of {Count} tickets; refunding",
                payment.Id, booking.Id, sold, booking.Items.Count);
        }

        // The transaction rolled back (payment pending, nothing sold). The refund is an HTTP call, outside it.
        return await RefundLateAsync(payment, paid.ProviderChargeId, "the booking lost its tickets", cancellationToken);
    }

    /// <summary>
    /// Gives back a charge paid for a booking that can't have its tickets anymore, then marks the payment refunded.
    /// The refund's idempotency key is the payment's, so a webhook delivered again never refunds twice. When the
    /// provider fails, the payment stays as it is and the webhook answers 502, so the provider sends it again.
    /// </summary>
    private async Task<ServiceResult> RefundLateAsync(
        Payment payment, string providerChargeId, string reason, CancellationToken cancellationToken)
    {
        Refund refund;
        try
        {
            refund = await provider.RefundAsync(
                new RefundInput(payment.Id, providerChargeId, payment.Amount), cancellationToken);
        }
        catch (PaymentProviderException e)
        {
            logger.LogWarning(e, "Payment provider {Provider} failed to refund payment {PaymentId}; the webhook will retry",
                provider.Name, payment.Id);
            return ServiceResult.Failure(ErrorCode.PaymentProviderUnavailable);
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        if (await paymentRepository.MarkRefundedAsync(payment.Id, now, cancellationToken))
        {
            metrics.PaymentRefundedLate();
            logger.LogWarning(
                "Payment {PaymentId} of booking {BookingId} paid too late ({Reason}); refunded with {ProviderRefundId} ({RefundStatus})",
                payment.Id, payment.BookingId, reason, refund.ProviderRefundId, refund.Status);
        }

        return ServiceResult.Success();
    }

    /// <summary>
    /// A declined attempt (or an expired Pix code): records why. The payment stays pending, because the charge can
    /// still be paid with another card or a new Pix code.
    /// </summary>
    private async Task<ServiceResult> RecordFailureAsync(PaymentEvent failed, CancellationToken cancellationToken)
    {
        var payment = await FindPaymentAsync(failed, cancellationToken);
        if (payment is null)
        {
            logger.LogWarning("Failed charge {ProviderPaymentId} has no payment", failed.ProviderChargeId);
            return ServiceResult.Success();
        }

        await paymentRepository.SetLastErrorAsync(
            payment.Id, failed.Error, timeProvider.GetUtcNow().UtcDateTime, cancellationToken);

        metrics.PaymentFailed();
        logger.LogInformation("Payment {PaymentId} attempt declined: {Error}", payment.Id, failed.Error);
        return ServiceResult.Success();
    }

    /// <summary>
    /// The charge was cancelled at the provider (by our cancel or expiration, or from the provider's dashboard): the
    /// payment leaves pending. Already cancelled is a no-op.
    /// </summary>
    private async Task<ServiceResult> RecordCancelAsync(PaymentEvent cancelled, CancellationToken cancellationToken)
    {
        var payment = await FindPaymentAsync(cancelled, cancellationToken);
        if (payment is null)
        {
            logger.LogWarning("Cancelled charge {ProviderPaymentId} has no payment", cancelled.ProviderChargeId);
            return ServiceResult.Success();
        }

        if (await paymentRepository.MarkCancelledAsync(payment.Id, timeProvider.GetUtcNow().UtcDateTime, cancellationToken))
        {
            metrics.PaymentCancelled();
            logger.LogInformation("Payment {PaymentId} cancelled at the provider", payment.Id);
        }

        return ServiceResult.Success();
    }

    /// <summary>
    /// The payment of a webhook's charge. The id from the metadata covers a webhook that arrives before the checkout
    /// saved the provider's id.
    /// </summary>
    private async Task<Payment?> FindPaymentAsync(PaymentEvent paymentEvent, CancellationToken cancellationToken) =>
        await paymentRepository.GetByProviderIdAsync(paymentEvent.ProviderChargeId, cancellationToken)
        ?? (paymentEvent.PaymentId is { } paymentId
            ? await paymentRepository.GetByIdAsync(paymentId, cancellationToken)
            : null);

    private static ServiceResult<CheckoutResponse> Fail(ErrorCode code) => ServiceResult<CheckoutResponse>.Failure(code);
}
