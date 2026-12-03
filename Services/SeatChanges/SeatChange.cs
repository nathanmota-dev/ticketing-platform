using System.Text.Json;
using ticketing_platform.DTOs;

namespace ticketing_platform.Services.SeatChanges;

/// <summary>
/// Seats of one event whose ticket changed (held or released), published after the database commit. It carries the
/// ticket's state, not the seat map's: <see cref="SeatAvailability.Available"/> means the ticket is free again, and
/// the client works out whether it's on sale (the lowest batch of the section with a free ticket). It's the JSON sent
/// through RabbitMQ and in the <c>seats</c> event of the SSE stream.
/// </summary>
/// <param name="EventId">The event.</param>
/// <param name="OccurredAt">UTC, when the API committed the change.</param>
/// <param name="Seats">The seats that changed.</param>
public sealed record SeatChange(Guid EventId, DateTime OccurredAt, IReadOnlyList<SeatChangeItem> Seats)
{
    /// <summary>JSON as the API answers it: camelCase, enums as their snake_case names.</summary>
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// The change for the seated tickets among <paramref name="tickets"/>, or null when none has a seat (general
    /// admission isn't in the seat map, so it isn't streamed).
    /// </summary>
    public static SeatChange? ForSeats(
        Guid eventId, DateTime occurredAt, IEnumerable<(Guid TicketId, Guid SectionId, Guid? SeatId)> tickets,
        SeatAvailability status)
    {
        var seats = tickets
            .Where(t => t.SeatId is not null)
            .Select(t => new SeatChangeItem(t.SectionId, t.SeatId!.Value, t.TicketId, status))
            .ToList();

        return seats.Count == 0 ? null : new SeatChange(eventId, occurredAt, seats);
    }
}

/// <summary>A seat whose ticket changed.</summary>
/// <param name="SectionId">The seat's section.</param>
/// <param name="SeatId">The seat.</param>
/// <param name="TicketId">The seat's ticket for the event.</param>
/// <param name="Status"><c>taken</c> (reserved or sold) or <c>available</c> (free again).</param>
public sealed record SeatChangeItem(Guid SectionId, Guid SeatId, Guid TicketId, SeatAvailability Status);
