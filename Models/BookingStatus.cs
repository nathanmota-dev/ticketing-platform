using System.Text.Json.Serialization;

namespace ticketing_platform.Models;

/// <summary>
/// Where a booking is in the purchase. Sent and returned as <c>pending</c> / <c>confirmed</c> / <c>cancelled</c> /
/// <c>expired</c>.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<BookingStatus>))]
public enum BookingStatus
{
    /// <summary>The tickets are reserved, waiting for the confirm until <see cref="Booking.ExpiresAt"/>.</summary>
    [JsonStringEnumMemberName("pending")]
    Pending,

    /// <summary>Paid. Its tickets are sold.</summary>
    [JsonStringEnumMemberName("confirmed")]
    Confirmed,

    /// <summary>The user cancelled it before paying. Its tickets went back on sale.</summary>
    [JsonStringEnumMemberName("cancelled")]
    Cancelled,

    /// <summary>It wasn't confirmed in time. Its tickets went back on sale.</summary>
    [JsonStringEnumMemberName("expired")]
    Expired
}
