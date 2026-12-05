using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ticketing_platform.Common;
using ticketing_platform.Common.Telemetry;
using ticketing_platform.Controllers;
using ticketing_platform.DTOs;
using ticketing_platform.Models;
using ticketing_platform.Services;
using ticketing_platform.Services.SeatChanges;
using ticketing_platform.Services.Security;
using TicketingPlatform.Tests.Common;

namespace TicketingPlatform.Tests.Controllers;

/// <summary>
/// The SSE route: which events can be streamed, and what the client reads. The hub itself is covered in
/// SeatChangeHubTests.
/// </summary>
public class SeatStreamControllerTests : IDisposable
{
    private readonly Mock<IEventService> _events = new();
    private readonly TestMeterFactory _meterFactory = new();
    private readonly SeatChangeHub _hub;
    private readonly SeatStreamController _controller;

    public SeatStreamControllerTests()
    {
        _hub = new SeatChangeHub(new TicketingMetrics(_meterFactory), NullLogger<SeatChangeHub>.Instance);
        _controller = new SeatStreamController(_events.Object, _hub)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
    }

    public void Dispose() => _meterFactory.Dispose();

    private Guid GivenEvent(EventStatus status)
    {
        var id = Guid.NewGuid();
        _events
            .Setup(e => e.GetByIdAsync(id, It.IsAny<CurrentUser?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<EventResponse>.Success(new EventResponse
            {
                Id = id,
                Name = "Coldplay",
                Description = null,
                Category = "show",
                StartsAt = DateTime.UtcNow.AddDays(30),
                EndsAt = null,
                Status = status,
                OrganizerId = Guid.NewGuid(),
                Venue = new EventVenueResponse
                {
                    Id = Guid.NewGuid(),
                    Name = "Allianz Parque",
                    City = "São Paulo",
                    State = "SP",
                    Country = "BR"
                },
                FlyerKey = null,
                FlyerUrl = null,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            }));
        return id;
    }

    private static void AssertError(IActionResult result, ErrorCode code, int expectedStatus)
    {
        var error = Assert.IsType<ObjectResult>(result);
        Assert.Equal(expectedStatus, error.StatusCode);
        Assert.Equal(code, Assert.IsType<ErrorResponse>(error.Value).Code);
    }

    [Fact]
    public async Task Stream_Returns404_ForAnEventTheCallerCantSee()
    {
        var id = Guid.NewGuid();
        _events
            .Setup(e => e.GetByIdAsync(id, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<EventResponse>.Failure(ErrorCode.EventNotFound));

        var result = await _controller.Stream(id, CancellationToken.None);

        AssertError(result, ErrorCode.EventNotFound, StatusCodes.Status404NotFound);
        Assert.Equal(0, _hub.SubscriberCount);
    }

    [Theory]
    [InlineData(EventStatus.Draft)]
    [InlineData(EventStatus.Cancelled)]
    public async Task Stream_Returns409_WhenTheEventIsNotPublished(EventStatus status)
    {
        var id = GivenEvent(status);

        var result = await _controller.Stream(id, CancellationToken.None);

        AssertError(result, ErrorCode.InvalidEventStatus, StatusCodes.Status409Conflict);
    }

    [Fact]
    public async Task Stream_WritesReady_ThenTheSeatChanges_UntilTheClientLeaves()
    {
        var id = GivenEvent(EventStatus.Published);
        var body = new SharedStream();
        using var client = new CancellationTokenSource();
        var context = new DefaultHttpContext
        {
            RequestServices = new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider(),
            RequestAborted = client.Token
        };
        context.Response.Body = body;

        var result = await _controller.Stream(id, client.Token);
        var streaming = result.ExecuteResultAsync(new ActionContext { HttpContext = context });

        await WaitUntilAsync(() => body.Text.Contains("event: ready"));
        Assert.Equal(1, _hub.SubscriberCount);
        var seat = new SeatChangeItem(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), SeatAvailability.Taken);
        _hub.Dispatch(new SeatChange(id, DateTime.UtcNow, [seat]));
        await WaitUntilAsync(() => body.Text.Contains("event: seats"));

        await client.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => streaming.WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.Equal("text/event-stream", context.Response.ContentType);
        Assert.Contains($"data: {{\"eventId\":\"{id}\"}}", body.Text);
        Assert.Contains($"\"ticketId\":\"{seat.TicketId}\",\"status\":\"taken\"", body.Text);
        // The client left: it no longer receives anything.
        Assert.Equal(0, _hub.SubscriberCount);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting for the stream.");
            await Task.Delay(10);
        }
    }

    /// <summary>A response body the test can read while the result is still writing to it.</summary>
    private sealed class SharedStream : MemoryStream
    {
        private readonly Lock _gate = new();

        public string Text
        {
            get
            {
                lock (_gate)
                {
                    return Encoding.UTF8.GetString(ToArray());
                }
            }
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            lock (_gate)
            {
                base.Write(buffer, offset, count);
            }
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                base.Write(buffer.Span);
            }

            return ValueTask.CompletedTask;
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            Write(buffer, offset, count);
            return Task.CompletedTask;
        }
    }
}
