using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ticketing_platform.Common;
using ticketing_platform.DTOs;
using ticketing_platform.Models;
using ticketing_platform.Repositories;
using ticketing_platform.Services;
using ticketing_platform.Services.Security;

namespace TicketingPlatform.Tests.Services;

public class VenueServiceTests
{
    private static readonly Guid OwnerId = Guid.NewGuid();
    private static readonly CurrentUser Owner = new(OwnerId, IsAdmin: false);
    private static readonly CurrentUser OtherOrganizer = new(Guid.NewGuid(), IsAdmin: false);
    private static readonly CurrentUser Admin = new(Guid.NewGuid(), IsAdmin: true);

    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly Mock<IVenueRepository> _venues = new();
    private readonly Mock<IEventRepository> _events = new();
    private readonly Mock<ITicketRepository> _tickets = new();
    private readonly VenueService _service;

    public VenueServiceTests()
    {
        _venues
            .Setup(v => v.GetRowSummariesAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        var time = new Mock<TimeProvider>();
        time.Setup(t => t.GetUtcNow()).Returns(Now);

        _service = new VenueService(_venues.Object, _events.Object, _tickets.Object, time.Object, NullLogger<VenueService>.Instance);
    }

    private static VenueSection GeneralAdmission(string name = "Pista", int capacity = 1000) => new()
    {
        Name = name,
        Type = VenueSectionType.GeneralAdmission,
        Capacity = capacity
    };

    private static Venue ExistingVenue(params VenueSection[] sections)
    {
        var venue = new Venue
        {
            Name = "Allianz Parque",
            Address = "Av. Francisco Matarazzo, 1705",
            City = "São Paulo",
            State = "SP",
            Country = "BR",
            CreatedById = OwnerId
        };

        foreach (var section in sections.Length > 0 ? sections : [GeneralAdmission()])
        {
            section.VenueId = venue.Id;
            section.Venue = venue;
            venue.Sections.Add(section);
        }

        return venue;
    }

    private void GivenVenue(Venue venue) =>
        _venues.Setup(v => v.GetByIdAsync(venue.Id, It.IsAny<CancellationToken>())).ReturnsAsync(venue);

    private void GivenSectionTickets(VenueSection section) =>
        _tickets.Setup(t => t.SectionHasTicketsAsync(section.Id, It.IsAny<CancellationToken>())).ReturnsAsync(true);

    private static VenueSectionRequest SeatedRequest(string name, params (string Label, int Seats)[] rows) => new()
    {
        Name = name,
        Type = VenueSectionType.Seated,
        Rows = rows.Select(r => new VenueRowRequest { Label = r.Label, SeatCount = r.Seats }).ToList()
    };

    private static VenueSectionRequest GeneralAdmissionRequest(string name, int capacity) => new()
    {
        Name = name,
        Type = VenueSectionType.GeneralAdmission,
        Capacity = capacity
    };

    private static UpdateVenueRequest ValidUpdateRequest() => new()
    {
        Name = "  Novo Nome  ",
        Address = "Rua Nova, 1",
        City = "Rio de Janeiro",
        State = "RJ",
        Country = "BR"
    };

    // ---- GetById ----

    [Fact]
    public async Task GetById_ReturnsVenueWithRowsInOrder()
    {
        var seated = new VenueSection { Name = "Cadeira A", Type = VenueSectionType.Seated, Capacity = 5 };
        var venue = ExistingVenue(GeneralAdmission(), seated);
        GivenVenue(venue);
        _venues
            .Setup(v => v.GetRowSummariesAsync(venue.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync([new SeatRowSummary(seated.Id, 1, "B", 2), new SeatRowSummary(seated.Id, 0, "A", 3)]);

        var result = await _service.GetByIdAsync(venue.Id);

        Assert.True(result.IsSuccess);
        Assert.Equal(1005, result.Data!.Capacity);
        var section = result.Data.Sections.Single(s => s.Id == seated.Id);
        Assert.Equal(["A", "B"], section.Rows.Select(r => r.Label));
        Assert.Equal([3, 2], section.Rows.Select(r => r.SeatCount));
        Assert.Empty(result.Data.Sections.Single(s => s.Type == VenueSectionType.GeneralAdmission).Rows);
    }

    [Fact]
    public async Task GetById_FailsWithVenueNotFound_WhenItDoesNotExist()
    {
        var result = await _service.GetByIdAsync(Guid.NewGuid());

        Assert.Equal(ErrorCode.VenueNotFound, result.Error);
    }

    // ---- Create ----

    [Fact]
    public async Task Create_GeneratesSeatsFromRows_AndMakesTheCallerTheOwner()
    {
        Venue? saved = null;
        _venues.Setup(v => v.Add(It.IsAny<Venue>())).Callback<Venue>(v => saved = v);

        var request = new CreateVenueRequest
        {
            Name = "  Allianz Parque ",
            Address = "Av. Francisco Matarazzo, 1705",
            City = " São Paulo ",
            State = "SP",
            Country = "BR",
            Sections = [SeatedRequest(" Cadeira A ", ("A", 3), (" B ", 2)), GeneralAdmissionRequest("Pista", 100)]
        };

        var result = await _service.CreateAsync(Owner, request);

        Assert.True(result.IsSuccess);
        Assert.NotNull(saved);
        Assert.Equal("Allianz Parque", saved.Name);
        Assert.Equal("São Paulo", saved.City);
        Assert.Equal(OwnerId, saved.CreatedById);

        var seated = saved.Sections.Single(s => s.Type == VenueSectionType.Seated);
        Assert.Equal("Cadeira A", seated.Name);
        Assert.Equal(5, seated.Capacity);
        Assert.Equal(
            ["A-1", "A-2", "A-3", "B-1", "B-2"],
            seated.Seats.OrderBy(s => s.RowPosition).ThenBy(s => s.Number).Select(s => $"{s.RowLabel}-{s.Number}"));
        Assert.Equal([0, 0, 0, 1, 1], seated.Seats.OrderBy(s => s.RowPosition).Select(s => s.RowPosition));

        var floor = saved.Sections.Single(s => s.Type == VenueSectionType.GeneralAdmission);
        Assert.Equal(100, floor.Capacity);
        Assert.Empty(floor.Seats);

        Assert.Equal(105, result.Data!.Capacity);
        Assert.Equal(["A", "B"], result.Data.Sections.Single(s => s.Name == "Cadeira A").Rows.Select(r => r.Label));
        _venues.Verify(v => v.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    // ---- Update ----

    [Fact]
    public async Task Update_ReplacesVenueData_WhenCallerIsTheOwner()
    {
        var venue = ExistingVenue();
        GivenVenue(venue);

        var result = await _service.UpdateAsync(venue.Id, Owner, ValidUpdateRequest());

        Assert.True(result.IsSuccess);
        Assert.Equal("Novo Nome", venue.Name);
        Assert.Equal("Rio de Janeiro", venue.City);
        _venues.Verify(v => v.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Update_Succeeds_WhenCallerIsAnAdminWhoIsNotTheOwner()
    {
        var venue = ExistingVenue();
        GivenVenue(venue);

        var result = await _service.UpdateAsync(venue.Id, Admin, ValidUpdateRequest());

        Assert.True(result.IsSuccess);
        _venues.Verify(v => v.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Update_FailsWithForbidden_AndDoesNotSave_WhenCallerIsAnotherOrganizer()
    {
        var venue = ExistingVenue();
        GivenVenue(venue);

        var result = await _service.UpdateAsync(venue.Id, OtherOrganizer, ValidUpdateRequest());

        Assert.Equal(ErrorCode.Forbidden, result.Error);
        Assert.Equal("Allianz Parque", venue.Name);
        _venues.Verify(v => v.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Update_FailsWithVenueNotFound_WhenItDoesNotExist()
    {
        var result = await _service.UpdateAsync(Guid.NewGuid(), Admin, ValidUpdateRequest());

        Assert.Equal(ErrorCode.VenueNotFound, result.Error);
        _venues.Verify(v => v.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    // ---- Delete ----

    [Fact]
    public async Task Delete_SoftDeletesTheVenue_WhenCallerIsTheOwner()
    {
        var venue = ExistingVenue();
        GivenVenue(venue);

        var result = await _service.DeleteAsync(venue.Id, Owner);

        Assert.True(result.IsSuccess);
        Assert.True(venue.IsDeleted);
        _venues.Verify(v => v.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Delete_FailsWithForbidden_AndDoesNotSave_WhenCallerIsAnotherOrganizer()
    {
        var venue = ExistingVenue();
        GivenVenue(venue);

        var result = await _service.DeleteAsync(venue.Id, OtherOrganizer);

        Assert.Equal(ErrorCode.Forbidden, result.Error);
        Assert.False(venue.IsDeleted);
        _venues.Verify(v => v.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Delete_FailsWithVenueHasUpcomingEvents_AndDoesNotSave()
    {
        var venue = ExistingVenue();
        GivenVenue(venue);
        _events
            .Setup(e => e.HasUpcomingEventsAsync(venue.Id, Now.UtcDateTime, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var result = await _service.DeleteAsync(venue.Id, Owner);

        Assert.Equal(ErrorCode.VenueHasUpcomingEvents, result.Error);
        Assert.False(venue.IsDeleted);
        _venues.Verify(v => v.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    // ---- AddSection ----

    [Fact]
    public async Task AddSection_AddsSeatedSectionWithItsSeats()
    {
        var venue = ExistingVenue();
        GivenVenue(venue);
        VenueSection? added = null;
        _venues.Setup(v => v.AddSection(It.IsAny<VenueSection>())).Callback<VenueSection>(s => added = s);

        var result = await _service.AddSectionAsync(venue.Id, Owner, SeatedRequest("Cadeira B", ("A", 10)));

        Assert.True(result.IsSuccess);
        Assert.NotNull(added);
        Assert.Equal(venue.Id, added.VenueId);
        Assert.Equal(10, added.Capacity);
        Assert.Equal(10, added.Seats.Count);
        Assert.Equal(10, result.Data!.Rows.Single().SeatCount);
        _venues.Verify(v => v.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AddSection_FailsWithSectionNameInUse_IgnoringCase()
    {
        var venue = ExistingVenue(GeneralAdmission("Pista"));
        GivenVenue(venue);

        var result = await _service.AddSectionAsync(venue.Id, Owner, GeneralAdmissionRequest(" PISTA ", 50));

        Assert.Equal(ErrorCode.SectionNameInUse, result.Error);
        _venues.Verify(v => v.AddSection(It.IsAny<VenueSection>()), Times.Never);
        _venues.Verify(v => v.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AddSection_FailsWithForbidden_WhenCallerIsAnotherOrganizer()
    {
        var venue = ExistingVenue();
        GivenVenue(venue);

        var result = await _service.AddSectionAsync(venue.Id, OtherOrganizer, GeneralAdmissionRequest("Camarote", 50));

        Assert.Equal(ErrorCode.Forbidden, result.Error);
        _venues.Verify(v => v.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    // ---- UpdateSection ----

    [Fact]
    public async Task UpdateSection_RecreatesSeats_AndKeepsTheSectionId()
    {
        var section = GeneralAdmission("Pista");
        var venue = ExistingVenue(section);
        GivenVenue(venue);
        List<Seat> addedSeats = [];
        _venues.Setup(v => v.AddSeats(It.IsAny<IEnumerable<Seat>>())).Callback<IEnumerable<Seat>>(s => addedSeats = s.ToList());

        var result = await _service.UpdateSectionAsync(venue.Id, section.Id, Owner, SeatedRequest("Pista", ("A", 2), ("B", 3)));

        Assert.True(result.IsSuccess);
        Assert.Equal(section.Id, result.Data!.Id);
        Assert.Equal(VenueSectionType.Seated, section.Type);
        Assert.Equal(5, section.Capacity);
        Assert.Equal(5, addedSeats.Count);
        Assert.All(addedSeats, s => Assert.Equal(section.Id, s.SectionId));
        _venues.Verify(v => v.RemoveSeatsAsync(section.Id, It.IsAny<CancellationToken>()), Times.Once);
        _venues.Verify(v => v.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task UpdateSection_ChangesToGeneralAdmission_WithoutSeats()
    {
        var section = new VenueSection { Name = "Cadeira A", Type = VenueSectionType.Seated, Capacity = 40 };
        var venue = ExistingVenue(section);
        GivenVenue(venue);
        List<Seat> addedSeats = [new Seat { RowLabel = "X" }];
        _venues.Setup(v => v.AddSeats(It.IsAny<IEnumerable<Seat>>())).Callback<IEnumerable<Seat>>(s => addedSeats = s.ToList());

        var result = await _service.UpdateSectionAsync(venue.Id, section.Id, Owner, GeneralAdmissionRequest("Cadeira A", 300));

        Assert.True(result.IsSuccess);
        Assert.Equal(VenueSectionType.GeneralAdmission, section.Type);
        Assert.Equal(300, section.Capacity);
        Assert.Empty(addedSeats);
        Assert.Empty(result.Data!.Rows);
        _venues.Verify(v => v.RemoveSeatsAsync(section.Id, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task UpdateSection_FailsWithSectionNameInUse_WhenAnotherSectionHasTheName()
    {
        var section = GeneralAdmission("Pista");
        var venue = ExistingVenue(section, GeneralAdmission("Camarote"));
        GivenVenue(venue);

        var result = await _service.UpdateSectionAsync(venue.Id, section.Id, Owner, GeneralAdmissionRequest("camarote", 10));

        Assert.Equal(ErrorCode.SectionNameInUse, result.Error);
        Assert.Equal("Pista", section.Name);
        _venues.Verify(v => v.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task UpdateSection_FailsWithVenueSectionNotFound_WhenTheSectionIsNotInTheVenue()
    {
        var venue = ExistingVenue();
        GivenVenue(venue);

        var result = await _service.UpdateSectionAsync(venue.Id, Guid.NewGuid(), Owner, GeneralAdmissionRequest("Pista", 10));

        Assert.Equal(ErrorCode.VenueSectionNotFound, result.Error);
        _venues.Verify(v => v.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task UpdateSection_FailsWithSectionHasTickets_AndDoesNotSave_WhenTheSectionHasTickets()
    {
        var section = GeneralAdmission("Pista");
        var venue = ExistingVenue(section);
        GivenVenue(venue);
        GivenSectionTickets(section);

        var result = await _service.UpdateSectionAsync(venue.Id, section.Id, Owner, GeneralAdmissionRequest("Pista", 10));

        Assert.Equal(ErrorCode.SectionHasTickets, result.Error);
        Assert.Equal(1000, section.Capacity);
        _venues.Verify(v => v.RemoveSeatsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _venues.Verify(v => v.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    // ---- DeleteSection ----

    [Fact]
    public async Task DeleteSection_FailsWithSectionHasTickets_AndDoesNotSave_WhenTheSectionHasTickets()
    {
        var section = GeneralAdmission("Camarote");
        var venue = ExistingVenue(GeneralAdmission("Pista"), section);
        GivenVenue(venue);
        GivenSectionTickets(section);

        var result = await _service.DeleteSectionAsync(venue.Id, section.Id, Owner);

        Assert.Equal(ErrorCode.SectionHasTickets, result.Error);
        _venues.Verify(v => v.RemoveSection(It.IsAny<VenueSection>()), Times.Never);
        _venues.Verify(v => v.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task DeleteSection_RemovesTheSection()
    {
        var section = GeneralAdmission("Camarote");
        var venue = ExistingVenue(GeneralAdmission("Pista"), section);
        GivenVenue(venue);

        var result = await _service.DeleteSectionAsync(venue.Id, section.Id, Owner);

        Assert.True(result.IsSuccess);
        _venues.Verify(v => v.RemoveSection(section), Times.Once);
        _venues.Verify(v => v.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task DeleteSection_FailsWithLastVenueSection_WhenItIsTheOnlySection()
    {
        var section = GeneralAdmission("Pista");
        var venue = ExistingVenue(section);
        GivenVenue(venue);

        var result = await _service.DeleteSectionAsync(venue.Id, section.Id, Owner);

        Assert.Equal(ErrorCode.LastVenueSection, result.Error);
        _venues.Verify(v => v.RemoveSection(It.IsAny<VenueSection>()), Times.Never);
        _venues.Verify(v => v.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task DeleteSection_FailsWithForbidden_WhenCallerIsAnotherOrganizer()
    {
        var section = GeneralAdmission("Camarote");
        var venue = ExistingVenue(GeneralAdmission("Pista"), section);
        GivenVenue(venue);

        var result = await _service.DeleteSectionAsync(venue.Id, section.Id, OtherOrganizer);

        Assert.Equal(ErrorCode.Forbidden, result.Error);
        _venues.Verify(v => v.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }
}
