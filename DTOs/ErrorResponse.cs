using System.Text.Json.Serialization;
using ticketing_platform.Common;

namespace ticketing_platform.DTOs;

/// <summary>
/// Body of every error response returned by the API.
/// </summary>
public sealed class ErrorResponse
{
    /// <summary>Internal error code, such as <c>UserNotFound</c>.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<ErrorCode>))]
    public required ErrorCode Code { get; init; }

    /// <summary>Human-readable description of the error.</summary>
    public required string Message { get; init; }

    /// <summary>Validation errors per field. Only present when <see cref="Code"/> is <c>InvalidParameters</c>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IDictionary<string, string[]>? Errors { get; init; }

    public static ErrorResponse From(ErrorCode code, IDictionary<string, string[]>? errors = null) => new()
    {
        Code = code,
        Message = ErrorCatalog.Get(code).Message,
        Errors = errors
    };
}
