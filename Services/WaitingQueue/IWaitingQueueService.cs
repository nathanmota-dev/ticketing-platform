using ticketing_platform.Common;
using ticketing_platform.DTOs;

namespace ticketing_platform.Services.WaitingQueue;

/// <summary>
/// The caller's side of the waiting queue (<see cref="IWaitingQueue"/>): join, poll the place, leave. The reserve
/// itself checks the pass in a filter (<c>[RequiresWaitingQueuePass]</c>).
/// </summary>
public interface IWaitingQueueService
{
    /// <summary>
    /// Joins the queue, or admits the user at once when there's room. Joining again keeps the place. Never fails: with
    /// the queue off or unavailable, the user is admitted.
    /// </summary>
    Task<ServiceResult<WaitingQueueStatusResponse>> EnterAsync(Guid userId);

    /// <summary>
    /// The user's place, which also keeps them in line and admits whoever fits. Fails with
    /// <see cref="ErrorCode.NotInWaitingQueue"/> when they never joined, left, or were dropped for not polling.
    /// </summary>
    Task<ServiceResult<WaitingQueueStatusResponse>> GetStatusAsync(Guid userId);

    /// <summary>Leaves the queue, or gives back the pass, so the next user is admitted. Never fails.</summary>
    Task<ServiceResult> LeaveAsync(Guid userId);
}
