using System.Text.Json.Serialization;

namespace ticketing_platform.Models;

/// <summary>
/// Where a payment of a booking is. Sent and returned as <c>pending</c> / <c>succeeded</c> / <c>cancelled</c> /
/// <c>refunded</c>. A booking has at most one <see cref="Pending"/> or <see cref="Succeeded"/> payment at a time.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<PaymentStatus>))]
public enum PaymentStatus
{
    /// <summary>
    /// Created at the provider, waiting for the buyer. A declined card keeps it pending: the buyer tries again with the
    /// same payment.
    /// </summary>
    [JsonStringEnumMemberName("pending")]
    Pending,

    /// <summary>Paid, and the booking's tickets are sold.</summary>
    [JsonStringEnumMemberName("succeeded")]
    Succeeded,

    /// <summary>Cancelled before it was paid (the booking was cancelled or expired).</summary>
    [JsonStringEnumMemberName("cancelled")]
    Cancelled,

    /// <summary>Paid, but the tickets weren't held by the booking anymore, so the money went back.</summary>
    [JsonStringEnumMemberName("refunded")]
    Refunded
}
