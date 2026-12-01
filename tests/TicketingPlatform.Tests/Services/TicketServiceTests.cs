using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ticketing_platform.Common;
using ticketing_platform.DTOs;
using ticketing_platform.Models;
using ticketing_platform.Repositories;
using ticketing_platform.Services;
using ticketing_platform.Services.Security;

namespace TicketingPlatform.Tests.Services;

public class TicketServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid OwnerId = Guid.NewGuid();
    private static readonly CurrentUser Owner = new(OwnerId, IsAdmin: false);
    private static readonly CurrentUser OtherOrganizer = new(Guid.NewGuid(), IsAdmin: false);
    private static readonly CurrentUser Admin = new(Guid.NewGuid(), IsAdmin: true);

    private readonly Mock<ITicketRepository> _tickets = new();
    private readonly Mock<IEventRepository> _events = new();
    private readonly Mock<IVenueRepository> _venues = new();
    private readonly Mock<IDbContextTransaction> _transaction = new();
    private readonly TicketService _service;

    private readonly VenueSection _pista = new() { Name = "Pista", Type = VenueSectionType.GeneralAdmission, Capacity = 1000 };
    private readonly VenueSection _cadeira = new() { Name = "Cadeira A", Type = VenueSectionType.Seated, Capacity = 6 };
    private readonly Venue _venue;

    public TicketServiceTests()
    {
        var time = new Mock<TimeProvider>();
        time.Setup(t => t.GetUtcNow()).Returns(Now);

        _venue = new Venue
        {
            Name = "Allianz Parque",
            Address = "Av. Francisco Matarazzo, 1705",
            City = "São Paulo",
            State = "SP",
            Country = "BR",
            CreatedById = Guid.NewGuid()
        };
        foreach (var section in new[] { _pista, _cadeira })
        {
            section.VenueId = _venue.Id;
            section.Venue = _venue;
            _venue.Sections.Add(section);
        }

        _venues.Setup(v => v.GetByIdAsync(_venue.Id, It.IsAny<CancellationToken>())).ReturnsAsync(_venue);
        _venues
            .Setup(v => v.GetRowSummariesAsync(_venue.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync([new SeatRowSummary(_cadeira.Id, 0, "A", 3), new SeatRowSummary(_cadeira.Id, 1, "B", 3)]);

        _tickets.Setup(t => t.BeginTransactionAsync(It.IsAny<CancellationToken>())).ReturnsAsync(_transaction.Object);
        _tickets
            .Setup(t => t.GetBatchStocksAsync(It.IsAny<Guid>(), It.IsAny<DateTime>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        _tickets
            .Setup(t => t.InsertGeneralAdmissionTicketsAsync(It.IsAny<TicketBatch>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((TicketBatch b, CancellationToken _) => b.Quantity);
        _tickets
            .Setup(t => t.InsertSeatedTicketsAsync(
                It.IsAny<TicketBatch>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((TicketBatch b, IReadOnlyCollection<string> _, CancellationToken _) => b.Quantity);

        _service = new TicketService(
            _tickets.Object, _events.Object, _venues.Object, time.Object, NullLogger<TicketService>.Instance);
    }

    private Event GivenEvent(EventStatus status = EventStatus.Draft, DateTime? startsAt = null)
    {
        var ev = new Event
        {
            OrganizerId = OwnerId,
            VenueId = _venue.Id,
            Venue = _venue,
            Name = "Show",
            Category = "show",
            StartsAt = startsAt ?? Now.UtcDateTime.AddDays(30),
            Status = status
        };
        _events.Setup(e => e.GetByIdAsync(ev.Id, It.IsAny<CancellationToken>())).ReturnsAsync(ev);
        return ev;
    }

    private void GivenStocks(Event ev, params TicketBatchStock[] stocks)
    {
        _tickets
            .Setup(t => t.GetBatchStocksAsync(ev.Id, It.IsAny<DateTime>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(stocks);
        foreach (var group in stocks.GroupBy(s => s.SectionId))
        {
            _tickets
                .Setup(t => t.GetBatchStocksAsync(ev.Id, It.IsAny<DateTime>(), group.Key, It.IsAny<CancellationToken>()))
                .ReturnsAsync(group.ToList());
        }
    }

    private void GivenFreeSeats(Event ev, int count) =>
        _tickets
            .Setup(t => t.CountSeatsWithoutTicketAsync(
                ev.Id, _cadeira.Id, It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(count);

    private static GenerateTicketsRequest Request(params TicketBatchRequest[] sections) => new() { Sections = [.. sections] };

    private TicketBatchRequest Pista(decimal price = 200m, int? quantity = null, List<string>? rows = null) =>
        new() { SectionId = _pista.Id, Price = price, Quantity = quantity, Rows = rows };

    private TicketBatchRequest Cadeira(decimal price = 350m, List<string>? rows = null, int? quantity = null) =>
        new() { SectionId = _cadeira.Id, Price = price, Rows = rows, Quantity = quantity };

    private void VerifyNothingWritten()
    {
        _tickets.Verify(t => t.AddBatch(It.IsAny<TicketBatch>()), Times.Never);
        _tickets.Verify(t => t.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
        _tickets.Verify(t => t.BeginTransactionAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    // ---- Generate ----

    [Theory]
    [InlineData(EventStatus.Draft)]
    [InlineData(EventStatus.Published)]
    public async Task Generate_CreatesTheFirstBatch_WithEveryPlaceLeft_ForGeneralAdmission(EventStatus status)
    {
        var ev = GivenEvent(status);

        var result = await _service.GenerateAsync(ev.Id, Owner, Request(Pista(price: 199.90m)));

        Assert.True(result.IsSuccess);
        var batch = Assert.Single(result.Data!);
        Assert.Equal(1, batch.Number);
        Assert.Equal(1000, batch.Quantity);
        Assert.Equal(199.90m, batch.Price);
        Assert.Equal("Pista", batch.SectionName);
        _tickets.Verify(t => t.AddBatch(It.Is<TicketBatch>(b => b.EventId == ev.Id && b.SectionId == _pista.Id)), Times.Once);
        _tickets.Verify(t => t.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
        _tickets.Verify(t => t.InsertGeneralAdmissionTicketsAsync(It.IsAny<TicketBatch>(), It.IsAny<CancellationToken>()), Times.Once);
        _transaction.Verify(t => t.CommitAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Generate_NumbersTheNextBatch_AndUsesTheQuantityLeft()
    {
        var ev = GivenEvent();
        GivenStocks(ev, new TicketBatchStock(Guid.NewGuid(), _pista.Id, 1, 150m, 600, 0));

        var result = await _service.GenerateAsync(ev.Id, Admin, Request(Pista(quantity: 400)));

        Assert.True(result.IsSuccess);
        var batch = Assert.Single(result.Data!);
        Assert.Equal(2, batch.Number);
        Assert.Equal(400, batch.Quantity);
    }

    [Theory]
    [InlineData(401)]
    [InlineData(1000)]
    public async Task Generate_FailsWithSectionCapacityExceeded_AndDoesNotSave_WhenTheQuantityIsOverWhatIsLeft(int quantity)
    {
        var ev = GivenEvent();
        GivenStocks(ev, new TicketBatchStock(Guid.NewGuid(), _pista.Id, 1, 150m, 600, 10));

        var result = await _service.GenerateAsync(ev.Id, Owner, Request(Pista(quantity: quantity)));

        Assert.Equal(ErrorCode.SectionCapacityExceeded, result.Error);
        VerifyNothingWritten();
    }

    [Fact]
    public async Task Generate_FailsWithSectionCapacityExceeded_WhenTheGeneralAdmissionSectionIsFull()
    {
        var ev = GivenEvent();
        GivenStocks(ev, new TicketBatchStock(Guid.NewGuid(), _pista.Id, 1, 150m, 1000, 0));

        var result = await _service.GenerateAsync(ev.Id, Owner, Request(Pista()));

        Assert.Equal(ErrorCode.SectionCapacityExceeded, result.Error);
        VerifyNothingWritten();
    }

    [Fact]
    public async Task Generate_TakesEveryRow_OfASeatedSection_WhenNoRowsAreSent()
    {
        var ev = GivenEvent();
        GivenFreeSeats(ev, 6);

        var result = await _service.GenerateAsync(ev.Id, Owner, Request(Cadeira()));

        Assert.True(result.IsSuccess);
        Assert.Equal(6, Assert.Single(result.Data!).Quantity);
        _tickets.Verify(t => t.InsertSeatedTicketsAsync(
            It.IsAny<TicketBatch>(),
            It.Is<IReadOnlyCollection<string>>(r => r.SequenceEqual(new[] { "A", "B" })),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Generate_UsesTheStoredRowLabels_IgnoringCase()
    {
        var ev = GivenEvent();
        GivenFreeSeats(ev, 3);

        var result = await _service.GenerateAsync(ev.Id, Owner, Request(Cadeira(rows: [" b "])));

        Assert.True(result.IsSuccess);
        _tickets.Verify(t => t.CountSeatsWithoutTicketAsync(
            ev.Id, _cadeira.Id,
            It.Is<IReadOnlyCollection<string>>(r => r.SequenceEqual(new[] { "B" })),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Generate_FailsWithSectionCapacityExceeded_WhenEverySeatHasATicket()
    {
        var ev = GivenEvent();
        GivenFreeSeats(ev, 0);

        var result = await _service.GenerateAsync(ev.Id, Owner, Request(Cadeira()));

        Assert.Equal(ErrorCode.SectionCapacityExceeded, result.Error);
        VerifyNothingWritten();
    }

    [Fact]
    public async Task Generate_FailsWithInvalidTicketBatch_WhenARowIsNotInTheSection()
    {
        var ev = GivenEvent();

        var result = await _service.GenerateAsync(ev.Id, Owner, Request(Cadeira(rows: ["A", "Z"])));

        Assert.Equal(ErrorCode.InvalidTicketBatch, result.Error);
        VerifyNothingWritten();
    }

    [Fact]
    public async Task Generate_FailsWithInvalidTicketBatch_WhenASeatedSectionGetsAQuantity()
    {
        var ev = GivenEvent();

        var result = await _service.GenerateAsync(ev.Id, Owner, Request(Cadeira(quantity: 2)));

        Assert.Equal(ErrorCode.InvalidTicketBatch, result.Error);
        VerifyNothingWritten();
    }

    [Fact]
    public async Task Generate_FailsWithInvalidTicketBatch_WhenAGeneralAdmissionSectionGetsRows()
    {
        var ev = GivenEvent();

        var result = await _service.GenerateAsync(ev.Id, Owner, Request(Pista(rows: ["A"])));

        Assert.Equal(ErrorCode.InvalidTicketBatch, result.Error);
        VerifyNothingWritten();
    }

    [Fact]
    public async Task Generate_FailsWithInvalidSection_WhenTheSectionIsNotInTheVenue()
    {
        var ev = GivenEvent();
        var request = Request(Pista(), new TicketBatchRequest { SectionId = Guid.NewGuid(), Price = 10m });

        var result = await _service.GenerateAsync(ev.Id, Owner, request);

        Assert.Equal(ErrorCode.InvalidSection, result.Error);
        VerifyNothingWritten();
    }

    [Fact]
    public async Task Generate_FailsWithEventNotFound_WhenTheEventDoesNotExist()
    {
        var result = await _service.GenerateAsync(Guid.NewGuid(), Owner, Request(Pista()));

        Assert.Equal(ErrorCode.EventNotFound, result.Error);
        VerifyNothingWritten();
    }

    [Fact]
    public async Task Generate_FailsWithForbidden_WhenCallerIsAnotherOrganizer()
    {
        var ev = GivenEvent();

        var result = await _service.GenerateAsync(ev.Id, OtherOrganizer, Request(Pista()));

        Assert.Equal(ErrorCode.Forbidden, result.Error);
        VerifyNothingWritten();
    }

    [Fact]
    public async Task Generate_FailsWithInvalidEventStatus_WhenTheEventIsCancelled()
    {
        var ev = GivenEvent(EventStatus.Cancelled);

        var result = await _service.GenerateAsync(ev.Id, Owner, Request(Pista()));

        Assert.Equal(ErrorCode.InvalidEventStatus, result.Error);
        VerifyNothingWritten();
    }

    [Fact]
    public async Task Generate_FailsWithEventAlreadyStarted_WhenTheStartIsInThePast()
    {
        var ev = GivenEvent(EventStatus.Published, startsAt: Now.UtcDateTime.AddMinutes(-1));

        var result = await _service.GenerateAsync(ev.Id, Owner, Request(Pista()));

        Assert.Equal(ErrorCode.EventAlreadyStarted, result.Error);
        VerifyNothingWritten();
    }

    [Fact]
    public async Task Generate_FailsWithConflict_AndDoesNotCommit_WhenSeatsAreTakenDuringTheInsert()
    {
        var ev = GivenEvent();
        GivenFreeSeats(ev, 6);
        _tickets
            .Setup(t => t.InsertSeatedTicketsAsync(
                It.IsAny<TicketBatch>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(5);

        var result = await _service.GenerateAsync(ev.Id, Owner, Request(Cadeira()));

        Assert.Equal(ErrorCode.Conflict, result.Error);
        _transaction.Verify(t => t.CommitAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    // ---- GetAvailability ----

    [Fact]
    public async Task GetAvailability_FailsWithEventNotFound_ForADraft_WhenCallerIsNotTheOrganizer()
    {
        var ev = GivenEvent(EventStatus.Draft);

        Assert.Equal(ErrorCode.EventNotFound, (await _service.GetAvailabilityAsync(ev.Id, caller: null)).Error);
        Assert.Equal(ErrorCode.EventNotFound, (await _service.GetAvailabilityAsync(ev.Id, OtherOrganizer)).Error);
    }

    [Fact]
    public async Task GetAvailability_ListsEverySection_WithTheLowestBatchThatHasFreeTicketsOnSale()
    {
        var ev = GivenEvent(EventStatus.Published);
        GivenStocks(ev,
            new TicketBatchStock(Guid.NewGuid(), _pista.Id, 1, 150m, 500, 0),
            new TicketBatchStock(Guid.NewGuid(), _pista.Id, 2, 200m, 300, 120),
            new TicketBatchStock(Guid.NewGuid(), _pista.Id, 3, 250m, 200, 200));

        var result = await _service.GetAvailabilityAsync(ev.Id, caller: null);

        Assert.True(result.IsSuccess);
        Assert.Equal(["Cadeira A", "Pista"], result.Data!.Sections.Select(s => s.Name));

        var cadeira = result.Data.Sections[0];
        Assert.Equal(0, cadeira.TicketCount);
        Assert.Null(cadeira.CurrentBatch);
        Assert.Empty(cadeira.Batches);

        var pista = result.Data.Sections[1];
        Assert.Equal(1000, pista.TicketCount);
        Assert.Equal(2, pista.CurrentBatch!.Number);
        Assert.Equal(200m, pista.CurrentBatch.Price);
        Assert.Equal([1, 2, 3], pista.Batches.Select(b => b.Number));
    }

    [Fact]
    public async Task GetAvailability_HasNoCurrentBatch_WhenEveryBatchIsSoldOut()
    {
        var ev = GivenEvent(EventStatus.Draft);
        GivenStocks(ev, new TicketBatchStock(Guid.NewGuid(), _pista.Id, 1, 150m, 1000, 0));

        var result = await _service.GetAvailabilityAsync(ev.Id, Owner);

        Assert.True(result.IsSuccess);
        Assert.Null(result.Data!.Sections.Single(s => s.SectionId == _pista.Id).CurrentBatch);
    }

    // ---- GetSectionSeats ----

    [Fact]
    public async Task GetSectionSeats_MarksOnlyFreeSeatsOfTheCurrentBatchAsAvailable()
    {
        var ev = GivenEvent(EventStatus.Published);
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        GivenStocks(ev,
            new TicketBatchStock(first, _cadeira.Id, 1, 400m, 3, 1),
            new TicketBatchStock(second, _cadeira.Id, 2, 300m, 2, 2));
        _tickets
            .Setup(t => t.GetSeatMapAsync(ev.Id, _cadeira.Id, It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([
                new SeatTicket(Guid.NewGuid(), "A", 1, Guid.NewGuid(), first, 400m, TicketStatus.Available),
                new SeatTicket(Guid.NewGuid(), "A", 2, Guid.NewGuid(), first, 400m, TicketStatus.Sold),
                new SeatTicket(Guid.NewGuid(), "A", 3, Guid.NewGuid(), first, 400m, TicketStatus.Reserved),
                new SeatTicket(Guid.NewGuid(), "B", 1, Guid.NewGuid(), second, 300m, TicketStatus.Available),
                new SeatTicket(Guid.NewGuid(), "B", 2, null, null, null, null)
            ]);

        var result = await _service.GetSectionSeatsAsync(ev.Id, _cadeira.Id, caller: null);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Data!.Section.CurrentBatch!.Number);
        Assert.Equal(
            [SeatAvailability.Available, SeatAvailability.Taken, SeatAvailability.Taken, SeatAvailability.NotOnSale, SeatAvailability.NotOnSale],
            result.Data.Seats.Select(s => s.Status));
        Assert.Equal([1, 1, 1, 2, null], result.Data.Seats.Select(s => s.BatchNumber));
    }

    [Fact]
    public async Task GetSectionSeats_ReturnsNoSeats_ForAGeneralAdmissionSection()
    {
        var ev = GivenEvent(EventStatus.Published);

        var result = await _service.GetSectionSeatsAsync(ev.Id, _pista.Id, caller: null);

        Assert.True(result.IsSuccess);
        Assert.Empty(result.Data!.Seats);
        _tickets.Verify(t => t.GetSeatMapAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetSectionSeats_FailsWithVenueSectionNotFound_WhenTheSectionIsNotInTheVenue()
    {
        var ev = GivenEvent(EventStatus.Published);

        var result = await _service.GetSectionSeatsAsync(ev.Id, Guid.NewGuid(), caller: null);

        Assert.Equal(ErrorCode.VenueSectionNotFound, result.Error);
    }

    [Fact]
    public async Task GetSectionSeats_FailsWithEventNotFound_ForADraft_WhenCallerIsAnonymous()
    {
        var ev = GivenEvent(EventStatus.Draft);

        var result = await _service.GetSectionSeatsAsync(ev.Id, _cadeira.Id, caller: null);

        Assert.Equal(ErrorCode.EventNotFound, result.Error);
    }
}
