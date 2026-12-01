using System.Text.Json.Serialization;

namespace ticketing_platform.Models;

/// <summary>
/// Where a ticket is in the sale. Sent and returned as <c>available</c> / <c>reserved</c> / <c>sold</c>.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<TicketStatus>))]
public enum TicketStatus
{
    /// <summary>Free to reserve.</summary>
    [JsonStringEnumMemberName("available")]
    Available,

    /// <summary>Held by a pending booking.</summary>
    [JsonStringEnumMemberName("reserved")]
    Reserved,

    /// <summary>Bought: its booking was confirmed.</summary>
    [JsonStringEnumMemberName("sold")]
    Sold
}
