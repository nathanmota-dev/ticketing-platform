namespace ticketing_platform.Services.WaitingQueue;

/// <summary>The queue with <c>Features:WaitingQueue</c> off: everyone is admitted, and nothing touches Redis.</summary>
public sealed class DisabledWaitingQueue : IWaitingQueue
{
    public Task<WaitingQueueEntry> EnterAsync(Guid userId) => Task.FromResult(WaitingQueueEntry.AlwaysAdmitted);

    public Task<WaitingQueueEntry> PollAsync(Guid userId) => Task.FromResult(WaitingQueueEntry.AlwaysAdmitted);

    public Task<bool> HasPassAsync(Guid userId) => Task.FromResult(true);

    public Task ExtendPassAsync(Guid userId, DateTime until) => Task.CompletedTask;

    public Task ReleaseAsync(Guid userId) => Task.CompletedTask;
}
