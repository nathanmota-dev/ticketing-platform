using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using ticketing_platform.Common;
using ticketing_platform.DTOs;
using ticketing_platform.Services.WaitingQueue;

namespace TicketingPlatform.Tests.Services.WaitingQueue;

/// <summary>How the queue's answers become responses. The queue itself is tested against Redis (RedisWaitingQueueTests).</summary>
public class WaitingQueueServiceTests
{
    private static readonly Guid UserId = Guid.NewGuid();
    private static readonly DateTime PassEnd = new(2026, 12, 1, 12, 15, 0, DateTimeKind.Utc);

    private readonly Mock<IWaitingQueue> _queue = new();
    private readonly WaitingQueueService _service;

    public WaitingQueueServiceTests()
    {
        _service = new WaitingQueueService(
            _queue.Object, Options.Create(new WaitingQueueSettings { PollSeconds = 7 }), NullLogger<WaitingQueueService>.Instance);
    }

    // ---- Enter ----

    [Fact]
    public async Task Enter_ReturnsThePlaceAndWhenToPoll_WhenWaiting()
    {
        _queue.Setup(q => q.EnterAsync(UserId)).ReturnsAsync(new WaitingQueueEntry(WaitingQueueOutcome.Waiting, null, 12, 40));

        var result = await _service.EnterAsync(UserId);

        Assert.True(result.IsSuccess);
        Assert.Equal(WaitingQueueStatus.Waiting, result.Data!.Status);
        Assert.Equal(12, result.Data.Position);
        Assert.Equal(11, result.Data.AheadOfYou);
        Assert.Equal(40, result.Data.WaitingCount);
        Assert.Null(result.Data.PassExpiresAt);
        Assert.Equal(7, result.Data.PollAfterSeconds);
    }

    [Fact]
    public async Task Enter_ReturnsThePass_WhenAdmitted()
    {
        _queue.Setup(q => q.EnterAsync(UserId)).ReturnsAsync(new WaitingQueueEntry(WaitingQueueOutcome.Admitted, PassEnd, 0, 3));

        var result = await _service.EnterAsync(UserId);

        Assert.Equal(WaitingQueueStatus.Admitted, result.Data!.Status);
        Assert.Equal(PassEnd, result.Data.PassExpiresAt);
        Assert.Null(result.Data.Position);
        Assert.Null(result.Data.AheadOfYou);
        Assert.Null(result.Data.PollAfterSeconds);
    }

    [Fact]
    public async Task Enter_Admits_WhenTheQueueIsUnavailable()
    {
        _queue.Setup(q => q.EnterAsync(UserId)).ReturnsAsync(WaitingQueueEntry.Unavailable);

        var result = await _service.EnterAsync(UserId);

        Assert.Equal(WaitingQueueStatus.Admitted, result.Data!.Status);
        Assert.Null(result.Data.PassExpiresAt);
    }

    // ---- GetStatus ----

    [Fact]
    public async Task GetStatus_FailsWithNotInWaitingQueue_WhenNotInTheQueue()
    {
        _queue.Setup(q => q.PollAsync(UserId)).ReturnsAsync(new WaitingQueueEntry(WaitingQueueOutcome.NotInQueue, null, 0, 40));

        var result = await _service.GetStatusAsync(UserId);

        Assert.Equal(ErrorCode.NotInWaitingQueue, result.Error);
    }

    [Fact]
    public async Task GetStatus_ReturnsThePlace_AndNeverJoins()
    {
        _queue.Setup(q => q.PollAsync(UserId)).ReturnsAsync(new WaitingQueueEntry(WaitingQueueOutcome.Waiting, null, 1, 1));

        var result = await _service.GetStatusAsync(UserId);

        Assert.Equal(0, result.Data!.AheadOfYou);
        _queue.Verify(q => q.EnterAsync(It.IsAny<Guid>()), Times.Never);
    }

    // ---- Leave ----

    [Fact]
    public async Task Leave_ReleasesThePlace()
    {
        var result = await _service.LeaveAsync(UserId);

        Assert.True(result.IsSuccess);
        _queue.Verify(q => q.ReleaseAsync(UserId), Times.Once);
    }
}
