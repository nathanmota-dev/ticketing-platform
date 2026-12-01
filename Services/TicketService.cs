using ticketing_platform.Common;
using ticketing_platform.DTOs;
using ticketing_platform.Models;
using ticketing_platform.Repositories;
using ticketing_platform.Services.Security;

namespace ticketing_platform.Services;

public sealed class TicketService(
    ITicketRepository ticketRepository,
    IEventRepository eventRepository,
    IVenueRepository venueRepository,
    TimeProvider timeProvider,
    ILogger<TicketService> logger) : ITicketService
{
    public async Task<ServiceResult<IReadOnlyList<TicketBatchResponse>>> GenerateAsync(
        Guid eventId, CurrentUser caller, GenerateTicketsRequest request, CancellationToken cancellationToken = default)
    {
        var ev = await eventRepository.GetByIdAsync(eventId, cancellationToken);
        if (ev is null)
        {
            return Fail(ErrorCode.EventNotFound);
        }

        if (!caller.CanManage(ev.OrganizerId))
        {
            return Fail(ErrorCode.Forbidden);
        }

        if (ev.Status == EventStatus.Cancelled)
        {
            return Fail(ErrorCode.InvalidEventStatus);
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        if (ev.StartsAt <= now)
        {
            return Fail(ErrorCode.EventAlreadyStarted);
        }

        var venue = await venueRepository.GetByIdAsync(ev.VenueId, cancellationToken);
        if (venue is null)
        {
            return Fail(ErrorCode.EventNotFound);
        }

        var sections = venue.Sections.ToDictionary(s => s.Id);
        var stocks = await ticketRepository.GetBatchStocksAsync(ev.Id, now, cancellationToken: cancellationToken);

        IReadOnlyList<SeatRowSummary>? rowSummaries = null;
        var plans = new List<(TicketBatch Batch, VenueSection Section, IReadOnlyCollection<string>? Rows)>();

        foreach (var item in request.Sections)
        {
            if (!sections.TryGetValue(item.SectionId!.Value, out var section))
            {
                return Fail(ErrorCode.InvalidSection);
            }

            var sectionStocks = stocks.Where(s => s.SectionId == section.Id).ToList();
            var batch = new TicketBatch
            {
                EventId = ev.Id,
                SectionId = section.Id,
                Number = sectionStocks.Count == 0 ? 1 : sectionStocks.Max(s => s.Number) + 1,
                Price = item.Price!.Value,
                CreatedAt = now
            };

            if (section.Type == VenueSectionType.GeneralAdmission)
            {
                if (item.Rows is not null)
                {
                    return Fail(ErrorCode.InvalidTicketBatch);
                }

                var remaining = section.Capacity - sectionStocks.Sum(s => s.Quantity);
                var quantity = item.Quantity ?? remaining;
                if (remaining <= 0 || quantity > remaining)
                {
                    return Fail(ErrorCode.SectionCapacityExceeded);
                }

                batch.Quantity = quantity;
                plans.Add((batch, section, null));
            }
            else
            {
                if (item.Quantity is not null)
                {
                    return Fail(ErrorCode.InvalidTicketBatch);
                }

                rowSummaries ??= await venueRepository.GetRowSummariesAsync(venue.Id, cancellationToken);
                var sectionRows = rowSummaries.Where(r => r.SectionId == section.Id).Select(r => r.RowLabel).ToList();

                var rows = ResolveRows(sectionRows, item.Rows);
                if (rows is null)
                {
                    return Fail(ErrorCode.InvalidTicketBatch);
                }

                var free = await ticketRepository.CountSeatsWithoutTicketAsync(ev.Id, section.Id, rows, cancellationToken);
                if (free == 0)
                {
                    return Fail(ErrorCode.SectionCapacityExceeded);
                }

                batch.Quantity = free;
                plans.Add((batch, section, rows));
            }
        }

        // The batches are saved first (their unique number catches a concurrent generation of the same section),
        // then the tickets are inserted in bulk. Both commit together.
        await using var transaction = await ticketRepository.BeginTransactionAsync(cancellationToken);

        foreach (var (batch, _, _) in plans)
        {
            ticketRepository.AddBatch(batch);
        }

        await ticketRepository.SaveChangesAsync(cancellationToken);

        foreach (var (batch, _, rows) in plans)
        {
            var inserted = rows is null
                ? await ticketRepository.InsertGeneralAdmissionTicketsAsync(batch, cancellationToken)
                : await ticketRepository.InsertSeatedTicketsAsync(batch, rows, cancellationToken);

            // Seats taken between the count and the insert: give up and roll back (dispose without commit).
            if (inserted != batch.Quantity)
            {
                return Fail(ErrorCode.Conflict);
            }
        }

        await transaction.CommitAsync(cancellationToken);

        logger.LogInformation(
            "{TicketCount} tickets in {BatchCount} batches generated for event {EventId} by user {UserId}",
            plans.Sum(p => p.Batch.Quantity), plans.Count, ev.Id, caller.UserId);

        IReadOnlyList<TicketBatchResponse> response = plans
            .Select(p => TicketBatchResponse.From(p.Batch, p.Section.Name))
            .ToList();

        return ServiceResult<IReadOnlyList<TicketBatchResponse>>.Success(response);
    }

    public async Task<ServiceResult<EventTicketsResponse>> GetAvailabilityAsync(
        Guid eventId, CurrentUser? caller, CancellationToken cancellationToken = default)
    {
        var (ev, venue) = await GetVisibleAsync(eventId, caller, cancellationToken);
        if (ev is null || venue is null)
        {
            return ServiceResult<EventTicketsResponse>.Failure(ErrorCode.EventNotFound);
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var stocks = await ticketRepository.GetBatchStocksAsync(ev.Id, now, cancellationToken: cancellationToken);

        return ServiceResult<EventTicketsResponse>.Success(new EventTicketsResponse
        {
            EventId = ev.Id,
            Sections = venue.Sections
                .OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(s => s.Id)
                .Select(s => ToSectionResponse(s, stocks.Where(b => b.SectionId == s.Id).ToList()))
                .ToList()
        });
    }

    public async Task<ServiceResult<SectionSeatsResponse>> GetSectionSeatsAsync(
        Guid eventId, Guid sectionId, CurrentUser? caller, CancellationToken cancellationToken = default)
    {
        var (ev, venue) = await GetVisibleAsync(eventId, caller, cancellationToken);
        if (ev is null || venue is null)
        {
            return ServiceResult<SectionSeatsResponse>.Failure(ErrorCode.EventNotFound);
        }

        var section = venue.Sections.FirstOrDefault(s => s.Id == sectionId);
        if (section is null)
        {
            return ServiceResult<SectionSeatsResponse>.Failure(ErrorCode.VenueSectionNotFound);
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var stocks = await ticketRepository.GetBatchStocksAsync(ev.Id, now, section.Id, cancellationToken);
        var sectionResponse = ToSectionResponse(section, stocks);

        IReadOnlyList<SeatTicketResponse> seats = [];
        if (section.Type == VenueSectionType.Seated)
        {
            var batchNumbers = stocks.ToDictionary(b => b.BatchId, b => b.Number);
            var currentBatch = sectionResponse.CurrentBatch?.Number;
            var seatMap = await ticketRepository.GetSeatMapAsync(ev.Id, section.Id, now, cancellationToken);

            seats = seatMap
                .Select(s =>
                {
                    int? batchNumber = s.BatchId is { } batchId && batchNumbers.TryGetValue(batchId, out var n) ? n : null;
                    return new SeatTicketResponse
                    {
                        SeatId = s.SeatId,
                        Row = s.RowLabel,
                        Number = s.Number,
                        TicketId = s.TicketId,
                        BatchNumber = batchNumber,
                        Price = s.Price,
                        Status = SeatStatus(s.Status, batchNumber, currentBatch)
                    };
                })
                .ToList();
        }

        return ServiceResult<SectionSeatsResponse>.Success(new SectionSeatsResponse
        {
            EventId = ev.Id,
            Section = sectionResponse,
            Seats = seats
        });
    }

    /// <summary>
    /// Loads the event and its venue (with sections) when the caller can see it: a draft is answered as missing
    /// to anyone who can't manage it, like <c>GET /api/events/{id}</c>.
    /// </summary>
    private async Task<(Event? Event, Venue? Venue)> GetVisibleAsync(
        Guid eventId, CurrentUser? caller, CancellationToken cancellationToken)
    {
        var ev = await eventRepository.GetByIdAsync(eventId, cancellationToken);
        if (ev is null || (ev.Status == EventStatus.Draft && caller?.CanManage(ev.OrganizerId) != true))
        {
            return (null, null);
        }

        var venue = await venueRepository.GetByIdAsync(ev.VenueId, cancellationToken);
        return (ev, venue);
    }

    /// <summary>
    /// The stored labels of the rows to include, or null when a requested row isn't in the section.
    /// Without <paramref name="requested"/>, every row of the section.
    /// </summary>
    private static IReadOnlyCollection<string>? ResolveRows(IReadOnlyList<string> sectionRows, List<string>? requested)
    {
        if (requested is null)
        {
            return sectionRows;
        }

        var byLabel = sectionRows.ToDictionary(r => r, StringComparer.OrdinalIgnoreCase);
        var rows = new List<string>(requested.Count);

        foreach (var label in requested)
        {
            if (!byLabel.TryGetValue(label.Trim(), out var stored))
            {
                return null;
            }

            rows.Add(stored);
        }

        return rows;
    }

    private static SeatAvailability SeatStatus(TicketStatus? status, int? batchNumber, int? currentBatch) => status switch
    {
        null => SeatAvailability.NotOnSale,
        TicketStatus.Available when batchNumber is not null && batchNumber == currentBatch => SeatAvailability.Available,
        TicketStatus.Available => SeatAvailability.NotOnSale,
        _ => SeatAvailability.Taken
    };

    private static SectionTicketsResponse ToSectionResponse(VenueSection section, IReadOnlyList<TicketBatchStock> stocks)
    {
        var batches = stocks
            .OrderBy(b => b.Number)
            .Select(b => new TicketBatchStockResponse
            {
                Number = b.Number,
                Price = b.Price,
                Quantity = b.Quantity,
                Available = b.Available
            })
            .ToList();

        return new SectionTicketsResponse
        {
            SectionId = section.Id,
            Name = section.Name,
            Type = section.Type,
            Capacity = section.Capacity,
            TicketCount = batches.Sum(b => b.Quantity),
            CurrentBatch = batches.FirstOrDefault(b => b.Available > 0),
            Batches = batches
        };
    }

    private static ServiceResult<IReadOnlyList<TicketBatchResponse>> Fail(ErrorCode code) =>
        ServiceResult<IReadOnlyList<TicketBatchResponse>>.Failure(code);
}
