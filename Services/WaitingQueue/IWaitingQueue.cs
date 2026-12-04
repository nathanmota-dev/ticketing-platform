namespace ticketing_platform.Services.WaitingQueue;

/// <summary>Where a user stands in the waiting queue, as seen by one call.</summary>
public enum WaitingQueueOutcome
{
    /// <summary>The user holds a valid pass and can reserve.</summary>
    Admitted,

    /// <summary>The user is in the queue, behind <see cref="WaitingQueueEntry.Position"/> - 1 people.</summary>
    Waiting,

    /// <summary>The user is neither in the queue nor admitted (never joined, left, or dropped for not polling).</summary>
    NotInQueue,

    /// <summary>The queue store couldn't be reached. The user goes on as if admitted (fail open).</summary>
    Unavailable
}

/// <summary>
/// One answer of the queue: the outcome, the pass's end when admitted (null when the queue is off or down), the
/// 1-based position when waiting, and how many people are waiting.
/// </summary>
public sealed record WaitingQueueEntry(WaitingQueueOutcome Outcome, DateTime? PassExpiresAt, long Position, long WaitingCount)
{
    /// <summary>Admitted without a pass to show: the queue is off.</summary>
    public static readonly WaitingQueueEntry AlwaysAdmitted = new(WaitingQueueOutcome.Admitted, null, 0, 0);

    public static readonly WaitingQueueEntry Unavailable = new(WaitingQueueOutcome.Unavailable, null, 0, 0);
}

/// <summary>
/// The virtual waiting queue in front of the reserve: at most <c>WaitingQueue:MaxActiveBuyers</c> users hold a pass at
/// once, for the whole platform, because the limit is the database's. While there's room, joining admits at once and
/// the queue never shows; when it's full, users wait in arrival order and are admitted as passes end (purchase done,
/// user left, pass expired). There's no job: every join and poll cleans up and admits the next users. No method throws
/// for the store being down: they fail open.
/// </summary>
public interface IWaitingQueue
{
    /// <summary>Joins the queue (keeping the place of a user already in it) and admits whoever fits.</summary>
    Task<WaitingQueueEntry> EnterAsync(Guid userId);

    /// <summary>
    /// The user's place, without joining: also the heartbeat that keeps them in the queue, and admits whoever fits.
    /// </summary>
    Task<WaitingQueueEntry> PollAsync(Guid userId);

    /// <summary>Whether the user holds a valid pass. True when the store is down (fail open).</summary>
    Task<bool> HasPassAsync(Guid userId);

    /// <summary>
    /// Moves the end of the user's pass to <paramref name="until"/> when that's later, so the place stays taken while
    /// they pay. Does nothing without a pass.
    /// </summary>
    Task ExtendPassAsync(Guid userId, DateTime until);

    /// <summary>Takes the user out of the queue and gives back their pass, so the next user can be admitted.</summary>
    Task ReleaseAsync(Guid userId);
}
