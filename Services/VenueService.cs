using ticketing_platform.Common;
using ticketing_platform.DTOs;
using ticketing_platform.Models;
using ticketing_platform.Repositories;
using ticketing_platform.Services.Security;

namespace ticketing_platform.Services;

public sealed class VenueService(
    IVenueRepository venueRepository,
    IEventRepository eventRepository,
    ITicketRepository ticketRepository,
    TimeProvider timeProvider,
    ILogger<VenueService> logger) : IVenueService
{
    public async Task<ServiceResult<VenueResponse>> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var venue = await venueRepository.GetByIdAsync(id, cancellationToken);
        if (venue is null)
        {
            return ServiceResult<VenueResponse>.Failure(ErrorCode.VenueNotFound);
        }

        return ServiceResult<VenueResponse>.Success(await ToResponseAsync(venue, cancellationToken));
    }

    public async Task<ServiceResult<PagedResponse<VenueSummaryResponse>>> ListAsync(
        VenueQuery query, CancellationToken cancellationToken = default)
    {
        var skip = (query.Page - 1) * query.PageSize;
        var (venues, total) = await venueRepository.ListAsync(query.Search, query.City, skip, query.PageSize, cancellationToken);

        return ServiceResult<PagedResponse<VenueSummaryResponse>>.Success(new PagedResponse<VenueSummaryResponse>
        {
            Items = venues.Select(VenueSummaryResponse.From).ToList(),
            Page = query.Page,
            PageSize = query.PageSize,
            Total = total
        });
    }

    public async Task<ServiceResult<VenueResponse>> CreateAsync(
        CurrentUser caller, CreateVenueRequest request, CancellationToken cancellationToken = default)
    {
        var venue = new Venue
        {
            Name = request.Name.Trim(),
            Address = request.Address.Trim(),
            City = request.City.Trim(),
            State = request.State.Trim(),
            Country = request.Country.Trim(),
            CreatedById = caller.UserId
        };

        foreach (var sectionRequest in request.Sections)
        {
            var section = new VenueSection { Name = string.Empty };
            ApplySection(section, sectionRequest);
            section.Seats = BuildSeats(sectionRequest).ToList();
            venue.Sections.Add(section);
        }

        venueRepository.Add(venue);
        await venueRepository.SaveChangesAsync(cancellationToken);

        logger.LogInformation("Venue {VenueId} created by user {UserId}", venue.Id, caller.UserId);

        var rows = venue.Sections.ToDictionary(s => s.Id, s => RowsFromSeats(s.Seats));
        return ServiceResult<VenueResponse>.Success(VenueResponse.From(venue, rows));
    }

    public async Task<ServiceResult<VenueResponse>> UpdateAsync(
        Guid id, CurrentUser caller, UpdateVenueRequest request, CancellationToken cancellationToken = default)
    {
        var (venue, error) = await GetManageableAsync(id, caller, cancellationToken);
        if (venue is null)
        {
            return ServiceResult<VenueResponse>.Failure(error!.Value);
        }

        venue.Name = request.Name.Trim();
        venue.Address = request.Address.Trim();
        venue.City = request.City.Trim();
        venue.State = request.State.Trim();
        venue.Country = request.Country.Trim();
        venueRepository.MarkUpdated(venue);

        await venueRepository.SaveChangesAsync(cancellationToken);

        logger.LogInformation("Venue {VenueId} updated by user {UserId}", venue.Id, caller.UserId);

        return ServiceResult<VenueResponse>.Success(await ToResponseAsync(venue, cancellationToken));
    }

    public async Task<ServiceResult> DeleteAsync(Guid id, CurrentUser caller, CancellationToken cancellationToken = default)
    {
        var (venue, error) = await GetManageableAsync(id, caller, cancellationToken);
        if (venue is null)
        {
            return ServiceResult.Failure(error!.Value);
        }

        if (await eventRepository.HasUpcomingEventsAsync(venue.Id, timeProvider.GetUtcNow().UtcDateTime, cancellationToken))
        {
            return ServiceResult.Failure(ErrorCode.VenueHasUpcomingEvents);
        }

        venue.IsDeleted = true;
        await venueRepository.SaveChangesAsync(cancellationToken);

        logger.LogInformation("Venue {VenueId} deleted by user {UserId}", venue.Id, caller.UserId);

        return ServiceResult.Success();
    }

    public async Task<ServiceResult<VenueSectionResponse>> AddSectionAsync(
        Guid venueId, CurrentUser caller, VenueSectionRequest request, CancellationToken cancellationToken = default)
    {
        var (venue, error) = await GetManageableAsync(venueId, caller, cancellationToken);
        if (venue is null)
        {
            return ServiceResult<VenueSectionResponse>.Failure(error!.Value);
        }

        if (SectionNameInUse(venue, request.Name, exceptSectionId: null))
        {
            return ServiceResult<VenueSectionResponse>.Failure(ErrorCode.SectionNameInUse);
        }

        var section = new VenueSection { Name = string.Empty, VenueId = venue.Id };
        ApplySection(section, request);
        section.Seats = BuildSeats(request).ToList();

        venueRepository.AddSection(section);
        venueRepository.MarkUpdated(venue);
        await venueRepository.SaveChangesAsync(cancellationToken);

        logger.LogInformation("Section {SectionId} added to venue {VenueId}", section.Id, venue.Id);

        return ServiceResult<VenueSectionResponse>.Success(VenueSectionResponse.From(section, RowsFromSeats(section.Seats)));
    }

    public async Task<ServiceResult<VenueSectionResponse>> UpdateSectionAsync(
        Guid venueId, Guid sectionId, CurrentUser caller, VenueSectionRequest request, CancellationToken cancellationToken = default)
    {
        var (venue, error) = await GetManageableAsync(venueId, caller, cancellationToken);
        if (venue is null)
        {
            return ServiceResult<VenueSectionResponse>.Failure(error!.Value);
        }

        var section = venue.Sections.FirstOrDefault(s => s.Id == sectionId);
        if (section is null)
        {
            return ServiceResult<VenueSectionResponse>.Failure(ErrorCode.VenueSectionNotFound);
        }

        if (SectionNameInUse(venue, request.Name, exceptSectionId: section.Id))
        {
            return ServiceResult<VenueSectionResponse>.Failure(ErrorCode.SectionNameInUse);
        }

        if (await ticketRepository.SectionHasTicketsAsync(section.Id, cancellationToken))
        {
            return ServiceResult<VenueSectionResponse>.Failure(ErrorCode.SectionHasTickets);
        }

        ApplySection(section, request);

        // Seats are rebuilt from the rows. The delete and the inserts are saved together.
        await venueRepository.RemoveSeatsAsync(section.Id, cancellationToken);
        var seats = BuildSeats(request).ToList();
        foreach (var seat in seats)
        {
            seat.SectionId = section.Id;
        }
        venueRepository.AddSeats(seats);

        venueRepository.MarkUpdated(venue);
        await venueRepository.SaveChangesAsync(cancellationToken);

        logger.LogInformation("Section {SectionId} of venue {VenueId} updated", section.Id, venue.Id);

        return ServiceResult<VenueSectionResponse>.Success(VenueSectionResponse.From(section, RowsFromSeats(seats)));
    }

    public async Task<ServiceResult> DeleteSectionAsync(
        Guid venueId, Guid sectionId, CurrentUser caller, CancellationToken cancellationToken = default)
    {
        var (venue, error) = await GetManageableAsync(venueId, caller, cancellationToken);
        if (venue is null)
        {
            return ServiceResult.Failure(error!.Value);
        }

        var section = venue.Sections.FirstOrDefault(s => s.Id == sectionId);
        if (section is null)
        {
            return ServiceResult.Failure(ErrorCode.VenueSectionNotFound);
        }

        if (venue.Sections.Count == 1)
        {
            return ServiceResult.Failure(ErrorCode.LastVenueSection);
        }

        if (await ticketRepository.SectionHasTicketsAsync(section.Id, cancellationToken))
        {
            return ServiceResult.Failure(ErrorCode.SectionHasTickets);
        }

        venueRepository.RemoveSection(section);
        venueRepository.MarkUpdated(venue);
        await venueRepository.SaveChangesAsync(cancellationToken);

        logger.LogInformation("Section {SectionId} deleted from venue {VenueId}", section.Id, venue.Id);

        return ServiceResult.Success();
    }

    /// <summary>
    /// Loads a venue the caller may change. Returns <see cref="ErrorCode.VenueNotFound"/> when it doesn't exist,
    /// or <see cref="ErrorCode.Forbidden"/> when the caller is neither its creator nor an admin.
    /// </summary>
    private async Task<(Venue? Venue, ErrorCode? Error)> GetManageableAsync(
        Guid id, CurrentUser caller, CancellationToken cancellationToken)
    {
        var venue = await venueRepository.GetByIdAsync(id, cancellationToken);

        if (venue is null)
        {
            return (null, ErrorCode.VenueNotFound);
        }

        return caller.CanManage(venue.CreatedById) ? (venue, null) : (null, ErrorCode.Forbidden);
    }

    private static bool SectionNameInUse(Venue venue, string name, Guid? exceptSectionId)
    {
        var trimmed = name.Trim();
        return venue.Sections.Any(s =>
            s.Id != exceptSectionId && string.Equals(s.Name, trimmed, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Copies name, type and capacity from the request. A seated section's capacity is its number of seats.</summary>
    private static void ApplySection(VenueSection section, VenueSectionRequest request)
    {
        section.Name = request.Name.Trim();
        section.Type = request.Type!.Value;
        section.Capacity = section.Type == VenueSectionType.Seated
            ? request.SeatCount
            : request.Capacity!.Value;
    }

    /// <summary>Generates the seats of a seated section: row "A" with 40 seats becomes A-1 to A-40.</summary>
    private static IEnumerable<Seat> BuildSeats(VenueSectionRequest request)
    {
        if (request.Type != VenueSectionType.Seated || request.Rows is null)
        {
            return [];
        }

        return request.Rows.SelectMany((row, position) => Enumerable
            .Range(1, row.SeatCount)
            .Select(number => new Seat { RowLabel = row.Label.Trim(), RowPosition = position, Number = number }));
    }

    private static IReadOnlyList<VenueRowResponse> RowsFromSeats(IEnumerable<Seat> seats) =>
        seats
            .GroupBy(s => new { s.RowPosition, s.RowLabel })
            .OrderBy(g => g.Key.RowPosition)
            .Select(g => new VenueRowResponse { Label = g.Key.RowLabel, SeatCount = g.Count() })
            .ToList();

    private async Task<VenueResponse> ToResponseAsync(Venue venue, CancellationToken cancellationToken)
    {
        var summaries = await venueRepository.GetRowSummariesAsync(venue.Id, cancellationToken);

        var rows = summaries
            .GroupBy(r => r.SectionId)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyList<VenueRowResponse>)g
                    .OrderBy(r => r.RowPosition)
                    .Select(r => new VenueRowResponse { Label = r.RowLabel, SeatCount = r.SeatCount })
                    .ToList());

        return VenueResponse.From(venue, rows);
    }
}
