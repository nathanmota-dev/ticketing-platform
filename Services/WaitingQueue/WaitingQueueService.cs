using Microsoft.Extensions.Options;
using ticketing_platform.Common;
using ticketing_platform.DTOs;

namespace ticketing_platform.Services.WaitingQueue;

public sealed class WaitingQueueService(
    IWaitingQueue queue,
    IOptions<WaitingQueueSettings> settings,
    ILogger<WaitingQueueService> logger) : IWaitingQueueService
{
    public async Task<ServiceResult<WaitingQueueStatusResponse>> EnterAsync(Guid userId)
    {
        var entry = await queue.EnterAsync(userId);
        return ServiceResult<WaitingQueueStatusResponse>.Success(ToResponse(entry)!);
    }

    public async Task<ServiceResult<WaitingQueueStatusResponse>> GetStatusAsync(Guid userId)
    {
        var response = ToResponse(await queue.PollAsync(userId));
        return response is null
            ? ServiceResult<WaitingQueueStatusResponse>.Failure(ErrorCode.NotInWaitingQueue)
            : ServiceResult<WaitingQueueStatusResponse>.Success(response);
    }

    public async Task<ServiceResult> LeaveAsync(Guid userId)
    {
        await queue.ReleaseAsync(userId);
        logger.LogInformation("User {UserId} left the waiting queue", userId);
        return ServiceResult.Success();
    }

    private WaitingQueueStatusResponse? ToResponse(WaitingQueueEntry entry) =>
        WaitingQueueStatusResponse.From(entry, settings.Value.PollSeconds);
}
