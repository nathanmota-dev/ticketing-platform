using System.Text.Json.Serialization;

namespace ticketing_platform.Models;

/// <summary>
/// Whether a section has numbered seats. Sent and returned as <c>seated</c> / <c>general_admission</c>.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<VenueSectionType>))]
public enum VenueSectionType
{
    /// <summary>Numbered seats, generated from the section's rows.</summary>
    [JsonStringEnumMemberName("seated")]
    Seated,

    /// <summary>No seats, only a capacity (e.g. the floor of a show).</summary>
    [JsonStringEnumMemberName("general_admission")]
    GeneralAdmission
}
