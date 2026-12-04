using System.Text.Json.Serialization;
using ticketing_platform.Services.WaitingQueue;

namespace ticketing_platform.DTOs;

/// <summary>
/// Where the caller stands in the waiting queue. Sent as <c>admitted</c> / <c>waiting</c>.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<WaitingQueueStatus>))]
public enum WaitingQueueStatus
{
    /// <summary>Holds a pass: can reserve until <c>passExpiresAt</c>.</summary>
    [JsonStringEnumMemberName("admitted")]
    Admitted,

    /// <summary>In line: poll again after <c>pollAfterSeconds</c> to keep the place and be admitted.</summary>
    [JsonStringEnumMemberName("waiting")]
    Waiting
}

/// <summary>
/// The caller's place in the waiting queue, as returned by <c>POST /api/waiting-queue</c> and
/// <c>GET /api/waiting-queue/me</c>.
/// </summary>
public sealed class WaitingQueueStatusResponse
{
    public required WaitingQueueStatus Status { get; init; }

    /// <summary>1-based place in line while waiting (1 is next); null when admitted.</summary>
    /// <example>12</example>
    public required long? Position { get; init; }

    /// <summary>How many people are ahead while waiting; null when admitted.</summary>
    /// <example>11</example>
    public required long? AheadOfYou { get; init; }

    /// <summary>How many people are waiting in total.</summary>
    /// <example>340</example>
    public required long WaitingCount { get; init; }

    /// <summary>
    /// UTC. Until when the pass lets the caller reserve; null while waiting, and when the queue is off or unavailable
    /// (then nothing limits the reserve).
    /// </summary>
    public required DateTime? PassExpiresAt { get; init; }

    /// <summary>
    /// While waiting, when to poll <c>GET /api/waiting-queue/me</c> again. A user who stops polling loses their place.
    /// Null when admitted.
    /// </summary>
    /// <example>5</example>
    public required int? PollAfterSeconds { get; init; }

    /// <summary>The response for a queue answer, or null when the user isn't in the queue.</summary>
    public static WaitingQueueStatusResponse? From(WaitingQueueEntry entry, int pollSeconds) => entry.Outcome switch
    {
        WaitingQueueOutcome.Admitted or WaitingQueueOutcome.Unavailable => new()
        {
            Status = WaitingQueueStatus.Admitted,
            Position = null,
            AheadOfYou = null,
            WaitingCount = entry.WaitingCount,
            PassExpiresAt = entry.PassExpiresAt,
            PollAfterSeconds = null
        },
        WaitingQueueOutcome.Waiting => new()
        {
            Status = WaitingQueueStatus.Waiting,
            Position = entry.Position,
            AheadOfYou = entry.Position - 1,
            WaitingCount = entry.WaitingCount,
            PassExpiresAt = null,
            PollAfterSeconds = pollSeconds
        },
        _ => null
    };
}
