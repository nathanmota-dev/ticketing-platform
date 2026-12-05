using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ticketing_platform.Common;
using ticketing_platform.DTOs;
using ticketing_platform.Models;
using ticketing_platform.Repositories;
using ticketing_platform.Services;
using ticketing_platform.Services.Security;
using ticketing_platform.Services.Storage;

namespace TicketingPlatform.Tests.Services;

public class EventServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid OwnerId = Guid.NewGuid();
    private static readonly CurrentUser Owner = new(OwnerId, IsAdmin: false);
    private static readonly CurrentUser OtherOrganizer = new(Guid.NewGuid(), IsAdmin: false);
    private static readonly CurrentUser Admin = new(Guid.NewGuid(), IsAdmin: true);

    private readonly Mock<IEventRepository> _events = new();
    private readonly Mock<IVenueRepository> _venues = new();
    private readonly Mock<ITicketRepository> _tickets = new();
    private readonly Mock<IFileAttacher> _flyers = new();
    private readonly Mock<IFileUrls> _fileUrls = new();
    private readonly List<string> _calls = [];
    private readonly EventService _service;

    private const string OldFlyer = "uploads/owner/old.png";
    private const string NewFlyer = "uploads/owner/new.png";

    public EventServiceTests()
    {
        var time = new Mock<TimeProvider>();
        time.Setup(t => t.GetUtcNow()).Returns(Now);

        _fileUrls
            .Setup(u => u.GetPublicUrl(It.IsAny<string?>()))
            .Returns<string?>(key => key is null ? null : $"https://files.example.com/{key}");

        // By default the attacher accepts the key it gets; the rules are in FileAttacherTests.
        _flyers
            .Setup(f => f.AttachAsync(It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CurrentUser>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string? _, string? newKey, CurrentUser _, CancellationToken _) =>
                ServiceResult<FileAttachment>.Success(Attachment(newKey)));
        _flyers.Setup(f => f.Detach(It.IsAny<string?>())).Returns(() => Attachment(null));
        _events.Setup(e => e.SaveChangesAsync(It.IsAny<CancellationToken>())).Callback(() => _calls.Add("save"));

        _service = new EventService(
            _events.Object, _venues.Object, _tickets.Object, _flyers.Object, _fileUrls.Object, time.Object,
            NullLogger<EventService>.Instance);
    }

    private static Venue NewVenue(string name = "Allianz Parque") => new()
    {
        Name = name,
        Address = "Av. Francisco Matarazzo, 1705",
        City = "São Paulo",
        State = "SP",
        Country = "BR",
        CreatedById = Guid.NewGuid()
    };

    private static Event ExistingEvent(EventStatus status = EventStatus.Draft, DateTime? startsAt = null)
    {
        var venue = NewVenue();
        return new Event
        {
            OrganizerId = OwnerId,
            VenueId = venue.Id,
            Venue = venue,
            Name = "Show",
            Category = "show",
            StartsAt = startsAt ?? Now.UtcDateTime.AddDays(30),
            Status = status
        };
    }

    private void GivenVenue(Venue venue) =>
        _venues.Setup(v => v.GetByIdAsync(venue.Id, It.IsAny<CancellationToken>())).ReturnsAsync(venue);

    private void GivenEvent(Event ev) =>
        _events.Setup(e => e.GetByIdAsync(ev.Id, It.IsAny<CancellationToken>())).ReturnsAsync(ev);

    private void GivenTickets(Event ev, bool hasTickets = true) =>
        _tickets.Setup(t => t.EventHasTicketsAsync(ev.Id, It.IsAny<CancellationToken>())).ReturnsAsync(hasTickets);

    /// <summary>An attachment whose commit is recorded in <see cref="_calls"/>.</summary>
    private FileAttachment Attachment(string? key) => new(key, () =>
    {
        _calls.Add("commit");
        return Task.CompletedTask;
    });

    private void GivenFlyerRefused(string? currentKey, string newKey, ErrorCode error) =>
        _flyers
            .Setup(f => f.AttachAsync(currentKey, newKey, It.IsAny<CurrentUser>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult<FileAttachment>.Failure(error));

    private void VerifyNothingCommitted() => Assert.DoesNotContain("commit", _calls);

    private void VerifySaved(Func<Times> times) =>
        _events.Verify(e => e.SaveChangesAsync(It.IsAny<CancellationToken>()), times);

    // ---- GetById ----

    [Theory]
    [InlineData(EventStatus.Published)]
    [InlineData(EventStatus.Cancelled)]
    public async Task GetById_ReturnsTheEvent_ToAnonymousCallers_WhenItIsNotADraft(EventStatus status)
    {
        var ev = ExistingEvent(status);
        GivenEvent(ev);

        var result = await _service.GetByIdAsync(ev.Id, caller: null);

        Assert.True(result.IsSuccess);
        Assert.Equal(ev.Id, result.Data!.Id);
    }

    [Fact]
    public async Task GetById_FailsWithEventNotFound_WhenADraftIsReadAnonymously()
    {
        var ev = ExistingEvent(EventStatus.Draft);
        GivenEvent(ev);

        var result = await _service.GetByIdAsync(ev.Id, caller: null);

        Assert.Equal(ErrorCode.EventNotFound, result.Error);
    }

    [Fact]
    public async Task GetById_FailsWithEventNotFound_WhenADraftIsReadByAnotherOrganizer()
    {
        var ev = ExistingEvent(EventStatus.Draft);
        GivenEvent(ev);

        var result = await _service.GetByIdAsync(ev.Id, OtherOrganizer);

        Assert.Equal(ErrorCode.EventNotFound, result.Error);
    }

    [Fact]
    public async Task GetById_ReturnsADraft_ToItsOrganizerAndToAdmins()
    {
        var ev = ExistingEvent(EventStatus.Draft);
        GivenEvent(ev);

        Assert.True((await _service.GetByIdAsync(ev.Id, Owner)).IsSuccess);
        Assert.True((await _service.GetByIdAsync(ev.Id, Admin)).IsSuccess);
    }

    [Fact]
    public async Task GetById_FailsWithEventNotFound_WhenItDoesNotExist()
    {
        var result = await _service.GetByIdAsync(Guid.NewGuid(), Admin);

        Assert.Equal(ErrorCode.EventNotFound, result.Error);
    }

    // ---- List ----

    [Fact]
    public async Task List_StartsAtNow_WhenFromIsMissing_AndConvertsPageToSkip()
    {
        _events
            .Setup(e => e.ListPublishedAsync(
                It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<DateTime>(),
                It.IsAny<DateTime?>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(([ExistingEvent(EventStatus.Published)], 21));

        var result = await _service.ListAsync(new EventQuery { City = "São Paulo", Category = "show", Page = 2, PageSize = 20 });

        Assert.True(result.IsSuccess);
        Assert.Single(result.Data!.Items);
        Assert.Equal(21, result.Data.Total);
        _events.Verify(e => e.ListPublishedAsync(
            null, "São Paulo", "show", Now.UtcDateTime, null, 20, 20, It.IsAny<CancellationToken>()));
    }

    [Fact]
    public async Task List_ConvertsTheDateRangeToUtc()
    {
        var from = new DateTimeOffset(2027, 3, 1, 0, 0, 0, TimeSpan.FromHours(-3));
        var to = new DateTimeOffset(2027, 4, 1, 0, 0, 0, TimeSpan.FromHours(-3));
        _events
            .Setup(e => e.ListPublishedAsync(
                It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<DateTime>(),
                It.IsAny<DateTime?>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(([], 0));

        await _service.ListAsync(new EventQuery { From = from, To = to });

        _events.Verify(e => e.ListPublishedAsync(
            null, null, null,
            new DateTime(2027, 3, 1, 3, 0, 0, DateTimeKind.Utc),
            new DateTime(2027, 4, 1, 3, 0, 0, DateTimeKind.Utc),
            0, 20, It.IsAny<CancellationToken>()));
    }

    // ---- ListMine ----

    [Fact]
    public async Task ListMine_ListsTheCallersEvents_WithTheStatusFilter()
    {
        _events
            .Setup(e => e.ListByOrganizerAsync(
                It.IsAny<Guid>(), It.IsAny<EventStatus?>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(([ExistingEvent()], 1));

        var result = await _service.ListMineAsync(Owner, new MyEventsQuery { Status = EventStatus.Draft });

        Assert.Single(result.Data!.Items);
        _events.Verify(e => e.ListByOrganizerAsync(OwnerId, EventStatus.Draft, 0, 20, It.IsAny<CancellationToken>()));
    }

    // ---- Create ----

    [Fact]
    public async Task Create_SavesADraft_OrganizedByTheCaller_WithTrimmedFields()
    {
        var venue = NewVenue();
        GivenVenue(venue);
        Event? added = null;
        _events.Setup(e => e.Add(It.IsAny<Event>())).Callback<Event>(e => added = e);

        var request = new CreateEventRequest
        {
            Name = "  Coldplay  ",
            Description = "   ",
            Category = "  Show ",
            VenueId = venue.Id,
            StartsAt = new DateTimeOffset(2027, 3, 15, 21, 0, 0, TimeSpan.FromHours(-3))
        };

        var result = await _service.CreateAsync(Owner, request);

        Assert.True(result.IsSuccess);
        Assert.NotNull(added);
        Assert.Equal(EventStatus.Draft, added.Status);
        Assert.Equal(OwnerId, added.OrganizerId);
        Assert.Equal(venue.Id, added.VenueId);
        Assert.Equal("Coldplay", added.Name);
        Assert.Null(added.Description);
        Assert.Equal("Show", added.Category);
        Assert.Equal(new DateTime(2027, 3, 16, 0, 0, 0, DateTimeKind.Utc), added.StartsAt);
        Assert.Equal(venue.Name, result.Data!.Venue.Name);
        VerifySaved(Times.Once);
    }

    [Fact]
    public async Task Create_FailsWithInvalidVenue_AndDoesNotSave_WhenTheVenueDoesNotExist()
    {
        var request = new CreateEventRequest
        {
            Name = "Show",
            Category = "show",
            VenueId = Guid.NewGuid(),
            StartsAt = Now.AddDays(10)
        };

        var result = await _service.CreateAsync(Owner, request);

        Assert.Equal(ErrorCode.InvalidVenue, result.Error);
        _events.Verify(e => e.Add(It.IsAny<Event>()), Times.Never);
        VerifySaved(Times.Never);
    }

    [Fact]
    public async Task Create_SavesTheAttachedFlyer_AndReturnsItsPublicUrl()
    {
        var venue = NewVenue();
        GivenVenue(venue);
        Event? added = null;
        _events.Setup(e => e.Add(It.IsAny<Event>())).Callback<Event>(e => added = e);

        var request = new CreateEventRequest
        {
            Name = "Show",
            Category = "show",
            VenueId = venue.Id,
            StartsAt = Now.AddDays(10),
            FlyerKey = NewFlyer
        };

        var result = await _service.CreateAsync(Owner, request);

        Assert.True(result.IsSuccess);
        Assert.Equal(NewFlyer, added!.FlyerKey);
        Assert.Equal(NewFlyer, result.Data!.FlyerKey);
        Assert.Equal($"https://files.example.com/{NewFlyer}", result.Data.FlyerUrl);
        _flyers.Verify(f => f.AttachAsync(null, NewFlyer, Owner, It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal(["save", "commit"], _calls);
    }

    [Fact]
    public async Task Create_HasNoFlyer_WhenNoKeyIsSent()
    {
        var venue = NewVenue();
        GivenVenue(venue);

        var request = new CreateEventRequest { Name = "Show", Category = "show", VenueId = venue.Id, StartsAt = Now.AddDays(10) };

        var result = await _service.CreateAsync(Owner, request);

        Assert.True(result.IsSuccess);
        Assert.Null(result.Data!.FlyerKey);
        Assert.Null(result.Data.FlyerUrl);
    }

    [Theory]
    [InlineData(ErrorCode.InvalidUpload)]
    [InlineData(ErrorCode.FileStorageUnavailable)]
    [InlineData(ErrorCode.FileStorageNotConfigured)]
    public async Task Create_FailsWithTheUploadError_AndDoesNotSave_WhenTheFlyerIsRefused(ErrorCode error)
    {
        var venue = NewVenue();
        GivenVenue(venue);
        GivenFlyerRefused(null, NewFlyer, error);

        var request = new CreateEventRequest
        {
            Name = "Show",
            Category = "show",
            VenueId = venue.Id,
            StartsAt = Now.AddDays(10),
            FlyerKey = NewFlyer
        };

        var result = await _service.CreateAsync(Owner, request);

        Assert.Equal(error, result.Error);
        _events.Verify(e => e.Add(It.IsAny<Event>()), Times.Never);
        VerifySaved(Times.Never);
        VerifyNothingCommitted();
    }

    // ---- Update ----

    private static UpdateEventRequest UpdateRequest(Guid venueId, string? flyerKey = null) => new()
    {
        FlyerKey = flyerKey,
        Name = "Novo Nome",
        Description = " Nova descrição ",
        Category = "theater",
        VenueId = venueId,
        StartsAt = Now.AddDays(60),
        EndsAt = Now.AddDays(60).AddHours(3)
    };

    [Theory]
    [InlineData(EventStatus.Draft)]
    [InlineData(EventStatus.Published)]
    public async Task Update_ReplacesTheData_WhenTheEventIsNotCancelled(EventStatus status)
    {
        var ev = ExistingEvent(status);
        GivenEvent(ev);

        var result = await _service.UpdateAsync(ev.Id, Owner, UpdateRequest(ev.VenueId));

        Assert.True(result.IsSuccess);
        Assert.Equal("Novo Nome", ev.Name);
        Assert.Equal("Nova descrição", ev.Description);
        Assert.Equal("theater", ev.Category);
        Assert.Equal(Now.AddDays(60).UtcDateTime, ev.StartsAt);
        Assert.Equal(status, ev.Status);
        VerifySaved(Times.Once);
    }

    [Fact]
    public async Task Update_MovesTheEventToAnotherVenue()
    {
        var ev = ExistingEvent();
        GivenEvent(ev);
        var newVenue = NewVenue("Estádio do Morumbi");
        GivenVenue(newVenue);

        var result = await _service.UpdateAsync(ev.Id, Admin, UpdateRequest(newVenue.Id));

        Assert.True(result.IsSuccess);
        Assert.Equal(newVenue.Id, ev.VenueId);
        Assert.Equal("Estádio do Morumbi", result.Data!.Venue.Name);
    }

    [Fact]
    public async Task Update_FailsWithEventHasTickets_AndDoesNotSave_WhenTheVenueChangesAndTheEventHasTickets()
    {
        var ev = ExistingEvent();
        var oldVenueId = ev.VenueId;
        GivenEvent(ev);
        GivenTickets(ev);
        var newVenue = NewVenue("Estádio do Morumbi");
        GivenVenue(newVenue);

        var result = await _service.UpdateAsync(ev.Id, Owner, UpdateRequest(newVenue.Id));

        Assert.Equal(ErrorCode.EventHasTickets, result.Error);
        Assert.Equal(oldVenueId, ev.VenueId);
        VerifySaved(Times.Never);
    }

    [Fact]
    public async Task Update_KeepsTheVenue_WhenTheEventHasTickets()
    {
        var ev = ExistingEvent(EventStatus.Published);
        GivenEvent(ev);
        GivenTickets(ev);

        var result = await _service.UpdateAsync(ev.Id, Owner, UpdateRequest(ev.VenueId));

        Assert.True(result.IsSuccess);
        VerifySaved(Times.Once);
    }

    [Fact]
    public async Task Update_FailsWithInvalidVenue_AndDoesNotSave_WhenTheNewVenueDoesNotExist()
    {
        var ev = ExistingEvent();
        GivenEvent(ev);

        var result = await _service.UpdateAsync(ev.Id, Owner, UpdateRequest(Guid.NewGuid()));

        Assert.Equal(ErrorCode.InvalidVenue, result.Error);
        VerifySaved(Times.Never);
    }

    [Fact]
    public async Task Update_FailsWithInvalidEventStatus_AndDoesNotSave_WhenTheEventIsCancelled()
    {
        var ev = ExistingEvent(EventStatus.Cancelled);
        GivenEvent(ev);

        var result = await _service.UpdateAsync(ev.Id, Owner, UpdateRequest(ev.VenueId));

        Assert.Equal(ErrorCode.InvalidEventStatus, result.Error);
        Assert.Equal("Show", ev.Name);
        VerifySaved(Times.Never);
    }

    [Fact]
    public async Task Update_FailsWithForbidden_AndDoesNotSave_WhenCallerIsAnotherOrganizer()
    {
        var ev = ExistingEvent();
        GivenEvent(ev);

        var result = await _service.UpdateAsync(ev.Id, OtherOrganizer, UpdateRequest(ev.VenueId));

        Assert.Equal(ErrorCode.Forbidden, result.Error);
        VerifySaved(Times.Never);
    }

    [Fact]
    public async Task Update_FailsWithEventNotFound_WhenItDoesNotExist()
    {
        var result = await _service.UpdateAsync(Guid.NewGuid(), Admin, UpdateRequest(Guid.NewGuid()));

        Assert.Equal(ErrorCode.EventNotFound, result.Error);
        VerifySaved(Times.Never);
    }

    [Fact]
    public async Task Update_StoresTheAttachedFlyer_AndCommitsAfterTheSave()
    {
        var ev = ExistingEvent();
        ev.FlyerKey = OldFlyer;
        GivenEvent(ev);

        var result = await _service.UpdateAsync(ev.Id, Owner, UpdateRequest(ev.VenueId, NewFlyer));

        Assert.True(result.IsSuccess);
        Assert.Equal(NewFlyer, ev.FlyerKey);
        Assert.Equal($"https://files.example.com/{NewFlyer}", result.Data!.FlyerUrl);
        _flyers.Verify(f => f.AttachAsync(OldFlyer, NewFlyer, Owner, It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal(["save", "commit"], _calls);
    }

    [Fact]
    public async Task Update_RemovesTheFlyer_WhenTheKeyIsNull()
    {
        var ev = ExistingEvent();
        ev.FlyerKey = OldFlyer;
        GivenEvent(ev);

        var result = await _service.UpdateAsync(ev.Id, Owner, UpdateRequest(ev.VenueId));

        Assert.True(result.IsSuccess);
        Assert.Null(ev.FlyerKey);
        Assert.Null(result.Data!.FlyerUrl);
        _flyers.Verify(f => f.AttachAsync(OldFlyer, null, Owner, It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal(["save", "commit"], _calls);
    }

    [Theory]
    [InlineData(ErrorCode.InvalidUpload)]
    [InlineData(ErrorCode.FileStorageUnavailable)]
    [InlineData(ErrorCode.FileStorageNotConfigured)]
    public async Task Update_FailsWithTheUploadError_AndKeepsTheOldFlyer_WhenTheNewOneIsRefused(ErrorCode error)
    {
        var ev = ExistingEvent();
        ev.FlyerKey = OldFlyer;
        GivenEvent(ev);
        GivenFlyerRefused(OldFlyer, NewFlyer, error);

        var result = await _service.UpdateAsync(ev.Id, Owner, UpdateRequest(ev.VenueId, NewFlyer));

        Assert.Equal(error, result.Error);
        Assert.Equal(OldFlyer, ev.FlyerKey);
        VerifySaved(Times.Never);
        VerifyNothingCommitted();
    }

    [Fact]
    public async Task Update_DoesNotCommitTheFlyer_WhenTheSaveFails()
    {
        var ev = ExistingEvent();
        ev.FlyerKey = OldFlyer;
        GivenEvent(ev);
        _events
            .Setup(e => e.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("save failed"));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _service.UpdateAsync(ev.Id, Owner, UpdateRequest(ev.VenueId, NewFlyer)));

        VerifyNothingCommitted();
    }

    // ---- Delete ----

    [Fact]
    public async Task Delete_SoftDeletesADraft()
    {
        var ev = ExistingEvent(EventStatus.Draft);
        GivenEvent(ev);

        var result = await _service.DeleteAsync(ev.Id, Owner);

        Assert.True(result.IsSuccess);
        Assert.True(ev.IsDeleted);
        _tickets.Verify(t => t.DeleteForEventAsync(ev.Id, It.IsAny<CancellationToken>()), Times.Once);
        VerifySaved(Times.Once);
    }

    [Fact]
    public async Task Delete_DetachesTheFlyerOfTheDraft_AndCommitsAfterTheSave()
    {
        var ev = ExistingEvent(EventStatus.Draft);
        ev.FlyerKey = OldFlyer;
        GivenEvent(ev);

        var result = await _service.DeleteAsync(ev.Id, Owner);

        Assert.True(result.IsSuccess);
        Assert.Null(ev.FlyerKey);
        _flyers.Verify(f => f.Detach(OldFlyer), Times.Once);
        Assert.Equal(["save", "commit"], _calls);
    }

    [Theory]
    [InlineData(EventStatus.Published)]
    [InlineData(EventStatus.Cancelled)]
    public async Task Delete_FailsWithInvalidEventStatus_AndDoesNotSave_WhenTheEventIsNotADraft(EventStatus status)
    {
        var ev = ExistingEvent(status);
        GivenEvent(ev);

        var result = await _service.DeleteAsync(ev.Id, Owner);

        Assert.Equal(ErrorCode.InvalidEventStatus, result.Error);
        Assert.False(ev.IsDeleted);
        _tickets.Verify(t => t.DeleteForEventAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        VerifySaved(Times.Never);
        VerifyNothingCommitted();
    }

    [Fact]
    public async Task Delete_FailsWithForbidden_AndDoesNotSave_WhenCallerIsAnotherOrganizer()
    {
        var ev = ExistingEvent();
        GivenEvent(ev);

        var result = await _service.DeleteAsync(ev.Id, OtherOrganizer);

        Assert.Equal(ErrorCode.Forbidden, result.Error);
        Assert.False(ev.IsDeleted);
        VerifySaved(Times.Never);
    }

    // ---- Publish ----

    [Fact]
    public async Task Publish_MovesADraftToPublished()
    {
        var ev = ExistingEvent(EventStatus.Draft);
        GivenEvent(ev);
        GivenTickets(ev);

        var result = await _service.PublishAsync(ev.Id, Owner);

        Assert.True(result.IsSuccess);
        Assert.Equal(EventStatus.Published, ev.Status);
        Assert.Equal(EventStatus.Published, result.Data!.Status);
        VerifySaved(Times.Once);
    }

    [Theory]
    [InlineData(EventStatus.Published)]
    [InlineData(EventStatus.Cancelled)]
    public async Task Publish_FailsWithInvalidEventStatus_AndDoesNotSave_WhenTheEventIsNotADraft(EventStatus status)
    {
        var ev = ExistingEvent(status);
        GivenEvent(ev);

        var result = await _service.PublishAsync(ev.Id, Owner);

        Assert.Equal(ErrorCode.InvalidEventStatus, result.Error);
        Assert.Equal(status, ev.Status);
        VerifySaved(Times.Never);
    }

    [Fact]
    public async Task Publish_FailsWithEventAlreadyStarted_AndDoesNotSave_WhenTheStartIsInThePast()
    {
        var ev = ExistingEvent(EventStatus.Draft, startsAt: Now.UtcDateTime.AddMinutes(-1));
        GivenEvent(ev);

        var result = await _service.PublishAsync(ev.Id, Owner);

        Assert.Equal(ErrorCode.EventAlreadyStarted, result.Error);
        Assert.Equal(EventStatus.Draft, ev.Status);
        VerifySaved(Times.Never);
    }

    [Fact]
    public async Task Publish_FailsWithEventHasNoTickets_AndDoesNotSave_WhenNoTicketWasGenerated()
    {
        var ev = ExistingEvent(EventStatus.Draft);
        GivenEvent(ev);
        GivenTickets(ev, hasTickets: false);

        var result = await _service.PublishAsync(ev.Id, Owner);

        Assert.Equal(ErrorCode.EventHasNoTickets, result.Error);
        Assert.Equal(EventStatus.Draft, ev.Status);
        VerifySaved(Times.Never);
    }

    [Fact]
    public async Task Publish_FailsWithForbidden_AndDoesNotSave_WhenCallerIsAnotherOrganizer()
    {
        var ev = ExistingEvent();
        GivenEvent(ev);

        var result = await _service.PublishAsync(ev.Id, OtherOrganizer);

        Assert.Equal(ErrorCode.Forbidden, result.Error);
        VerifySaved(Times.Never);
    }

    // ---- Cancel ----

    [Theory]
    [InlineData(EventStatus.Draft)]
    [InlineData(EventStatus.Published)]
    public async Task Cancel_MovesTheEventToCancelled(EventStatus status)
    {
        var ev = ExistingEvent(status);
        GivenEvent(ev);

        var result = await _service.CancelAsync(ev.Id, Admin);

        Assert.True(result.IsSuccess);
        Assert.Equal(EventStatus.Cancelled, ev.Status);
        VerifySaved(Times.Once);
    }

    [Fact]
    public async Task Cancel_FailsWithInvalidEventStatus_AndDoesNotSave_WhenItIsAlreadyCancelled()
    {
        var ev = ExistingEvent(EventStatus.Cancelled);
        GivenEvent(ev);

        var result = await _service.CancelAsync(ev.Id, Owner);

        Assert.Equal(ErrorCode.InvalidEventStatus, result.Error);
        VerifySaved(Times.Never);
    }

    [Fact]
    public async Task Cancel_FailsWithForbidden_AndDoesNotSave_WhenCallerIsAnotherOrganizer()
    {
        var ev = ExistingEvent(EventStatus.Published);
        GivenEvent(ev);

        var result = await _service.CancelAsync(ev.Id, OtherOrganizer);

        Assert.Equal(ErrorCode.Forbidden, result.Error);
        Assert.Equal(EventStatus.Published, ev.Status);
        VerifySaved(Times.Never);
    }
}
