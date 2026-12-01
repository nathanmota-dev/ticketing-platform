using System.Text.Json.Serialization;

namespace ticketing_platform.Models;

/// <summary>
/// Where an event is in its life. Sent and returned as <c>draft</c> / <c>published</c> / <c>cancelled</c>.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<EventStatus>))]
public enum EventStatus
{
    /// <summary>The organizer is still setting it up. Hidden from the public list and not on sale.</summary>
    [JsonStringEnumMemberName("draft")]
    Draft,

    /// <summary>Listed publicly and on sale.</summary>
    [JsonStringEnumMemberName("published")]
    Published,

    /// <summary>Not on sale anymore. Used instead of deleting an event that was published.</summary>
    [JsonStringEnumMemberName("cancelled")]
    Cancelled
}
