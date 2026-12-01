using System.ComponentModel.DataAnnotations;
using ticketing_platform.Models;
using ticketing_platform.Repositories;

namespace ticketing_platform.DTOs;

/// <summary>
/// Body of <c>POST /api/bookings</c>: the tickets to reserve, all of one event.
/// </summary>
/// <remarks>
/// Seats are picked by ticket id (from the seat map). General admission tickets aren't listed one by one, so they're
/// asked by section and quantity, and the API takes them from the batch on sale.
/// </remarks>
public sealed class CreateBookingRequest : IValidatableObject
{
    /// <summary>Most tickets a booking can hold.</summary>
    public const int MaxTickets = 10;

    /// <summary>The event. It has to be published and not started.</summary>
    /// <example>0193a1b2-0000-7000-8000-000000000001</example>
    [Required]
    public Guid? EventId { get; init; }

    /// <summary>Tickets of seats, from <c>GET /api/events/{id}/tickets/sections/{sectionId}</c>. Each at most once.</summary>
    /// <example>["0193a1b2-0000-7000-8000-000000000010"]</example>
    public List<Guid> TicketIds { get; init; } = [];

    /// <summary>Tickets of general admission sections, by quantity. Each section at most once.</summary>
    public List<GeneralAdmissionItem> GeneralAdmission { get; init; } = [];

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        var total = TicketIds.Count + GeneralAdmission.Sum(g => g?.Quantity ?? 0);
        if (total is < 1 or > MaxTickets)
        {
            yield return new ValidationResult(
                $"A booking has from 1 to {MaxTickets} tickets.", [nameof(TicketIds), nameof(GeneralAdmission)]);
        }

        if (TicketIds.Distinct().Count() != TicketIds.Count)
        {
            yield return new ValidationResult("Each ticket can appear only once.", [nameof(TicketIds)]);
        }

        var duplicatedSection = GeneralAdmission
            .Where(g => g?.SectionId is not null)
            .GroupBy(g => g.SectionId)
            .Any(g => g.Count() > 1);

        if (duplicatedSection)
        {
            yield return new ValidationResult("Each section can appear only once.", [nameof(GeneralAdmission)]);
        }
    }
}

/// <summary>
/// How many tickets to reserve in a general admission section.
/// </summary>
public sealed class GeneralAdmissionItem
{
    /// <summary>A <c>general_admission</c> section of the event's venue.</summary>
    /// <example>0193a1b2-0000-7000-8000-000000000002</example>
    [Required]
    public Guid? SectionId { get; init; }

    /// <summary>From 1 to 10.</summary>
    /// <example>2</example>
    [Required, Range(1, CreateBookingRequest.MaxTickets)]
    public int? Quantity { get; init; }
}

/// <summary>
/// Body of <c>POST /api/bookings/{id}/confirm</c>. The payment is fake for now and always approved.
/// </summary>
public sealed class ConfirmBookingRequest
{
    [Required]
    public PaymentDetailsRequest? PaymentDetails { get; init; }
}

/// <summary>
/// Card data. Sent straight to the payment service, never stored or logged.
/// </summary>
public sealed class PaymentDetailsRequest
{
    /// <summary>12 to 19 characters.</summary>
    /// <example>4242424242424242</example>
    [Required, StringLength(19, MinimumLength = 12)]
    public string CardNumber { get; init; } = string.Empty;

    /// <example>Maria Silva</example>
    [Required, StringLength(100)]
    public string HolderName { get; init; } = string.Empty;
}

/// <summary>
/// Query string of <c>GET /api/bookings/me</c>.
/// </summary>
public sealed class BookingQuery
{
    /// <summary>Filters by status (<c>pending</c>, <c>confirmed</c>, <c>cancelled</c> or <c>expired</c>). All when empty.</summary>
    public BookingStatus? Status { get; init; }

    /// <summary>Page number, starting at 1.</summary>
    [Range(1, int.MaxValue)]
    public int Page { get; init; } = 1;

    /// <summary>Items per page, from 1 to 100.</summary>
    [Range(1, 100)]
    public int PageSize { get; init; } = 20;
}

/// <summary>
/// A booking with its tickets.
/// </summary>
public sealed class BookingResponse
{
    public required Guid Id { get; init; }
    public required Guid EventId { get; init; }
    public required string EventName { get; init; }

    /// <summary>UTC.</summary>
    public required DateTime EventStartsAt { get; init; }

    public required BookingStatus Status { get; init; }
    public required decimal TotalAmount { get; init; }

    /// <summary>UTC. Until when a pending booking holds its tickets.</summary>
    public required DateTime ExpiresAt { get; init; }

    /// <summary>UTC. Null until the booking is confirmed.</summary>
    public required DateTime? ConfirmedAt { get; init; }

    /// <summary>UTC.</summary>
    public required DateTime CreatedAt { get; init; }

    /// <summary>The tickets, by section, row and seat number.</summary>
    public required IReadOnlyList<BookingItemResponse> Items { get; init; }

    public static BookingResponse From(Booking booking, IReadOnlyList<BookingItemDetail> items) => new()
    {
        Id = booking.Id,
        EventId = booking.EventId,
        EventName = booking.Event.Name,
        EventStartsAt = booking.Event.StartsAt,
        Status = booking.Status,
        TotalAmount = booking.TotalAmount,
        ExpiresAt = booking.ExpiresAt,
        ConfirmedAt = booking.ConfirmedAt,
        CreatedAt = booking.CreatedAt,
        Items = items
            .OrderBy(i => i.SectionName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(i => i.RowPosition)
            .ThenBy(i => i.SeatNumber)
            .ThenBy(i => i.TicketId)
            .Select(i => new BookingItemResponse
            {
                TicketId = i.TicketId,
                SectionId = i.SectionId,
                SectionName = i.SectionName,
                SeatId = i.SeatId,
                Row = i.RowLabel,
                SeatNumber = i.SeatNumber,
                Price = i.Price
            })
            .ToList()
    };
}

/// <summary>
/// A ticket of a booking, with the price paid for it.
/// </summary>
public sealed class BookingItemResponse
{
    public required Guid TicketId { get; init; }
    public required Guid SectionId { get; init; }
    public required string SectionName { get; init; }

    /// <summary>Null in a general admission section.</summary>
    public required Guid? SeatId { get; init; }

    /// <summary>Null in a general admission section.</summary>
    public required string? Row { get; init; }

    /// <summary>Null in a general admission section.</summary>
    public required int? SeatNumber { get; init; }

    /// <summary>Price at the time of the reserve.</summary>
    public required decimal Price { get; init; }
}

/// <summary>
/// A booking in <c>GET /api/bookings/me</c>, without its tickets.
/// </summary>
public sealed class BookingSummaryResponse
{
    public required Guid Id { get; init; }
    public required Guid EventId { get; init; }
    public required string EventName { get; init; }

    /// <summary>UTC.</summary>
    public required DateTime EventStartsAt { get; init; }

    public required BookingStatus Status { get; init; }
    public required decimal TotalAmount { get; init; }
    public required int TicketCount { get; init; }

    /// <summary>UTC.</summary>
    public required DateTime ExpiresAt { get; init; }

    /// <summary>UTC.</summary>
    public required DateTime? ConfirmedAt { get; init; }

    /// <summary>UTC.</summary>
    public required DateTime CreatedAt { get; init; }

    public static BookingSummaryResponse From(Booking booking) => new()
    {
        Id = booking.Id,
        EventId = booking.EventId,
        EventName = booking.Event.Name,
        EventStartsAt = booking.Event.StartsAt,
        Status = booking.Status,
        TotalAmount = booking.TotalAmount,
        TicketCount = booking.Items.Count,
        ExpiresAt = booking.ExpiresAt,
        ConfirmedAt = booking.ConfirmedAt,
        CreatedAt = booking.CreatedAt
    };
}
