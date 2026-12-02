using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using ticketing_platform.Models;
using ticketing_platform.Services;

namespace ticketing_platform.DTOs;

/// <summary>
/// Body of <c>POST /api/events/{eventId}/tickets</c>: one new batch per section.
/// </summary>
public sealed class GenerateTicketsRequest : IValidatableObject
{
    /// <summary>1 to 100 sections, each at most once.</summary>
    [Required, MinLength(1), MaxLength(100)]
    public List<TicketBatchRequest> Sections { get; init; } = [];

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        var duplicated = Sections
            .Where(s => s?.SectionId is not null)
            .GroupBy(s => s.SectionId)
            .Any(g => g.Count() > 1);

        if (duplicated)
        {
            yield return new ValidationResult("Each section can appear only once.", [nameof(Sections)]);
        }
    }
}

/// <summary>
/// A new batch of tickets for one section of the event's venue.
/// </summary>
/// <remarks>
/// <c>general_admission</c> sections take an optional <c>quantity</c> (default: every place left).
/// <c>seated</c> sections take the seats that don't have a ticket yet, optionally only in <c>rows</c>.
/// </remarks>
public sealed class TicketBatchRequest : IValidatableObject
{
    /// <summary>A section of the event's venue.</summary>
    /// <example>0193a1b2-0000-7000-8000-000000000001</example>
    [Required]
    public Guid? SectionId { get; init; }

    /// <summary>
    /// Price of each ticket, from the configured minimum (<c>Tickets:MinPrice</c>, default 1.00) to 1,000,000, with up
    /// to 2 decimal places.
    /// </summary>
    /// <example>200.00</example>
    [Required, Range(typeof(decimal), "0", "1000000")]
    public decimal? Price { get; init; }

    /// <summary>Only for <c>general_admission</c>: how many tickets, from 1 to 1,000,000. Defaults to every place left.</summary>
    /// <example>5000</example>
    [Range(1, 1_000_000)]
    public int? Quantity { get; init; }

    /// <summary>Only for <c>seated</c>: labels of the rows to include (1 to 500). Defaults to every row.</summary>
    /// <example>["A", "B"]</example>
    [MinLength(1), MaxLength(500)]
    public List<string>? Rows { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Price is { } price && decimal.Round(price, 2) != price)
        {
            yield return new ValidationResult("Price can have at most 2 decimal places.", [nameof(Price)]);
        }

        // MVC builds the context with the request's services, so the configured minimum reaches the DTO.
        var minPrice = validationContext.GetService(typeof(IOptions<TicketSettings>)) is IOptions<TicketSettings> settings
            ? settings.Value.MinPrice
            : new TicketSettings().MinPrice;

        if (Price is { } amount && amount >= 0 && amount < minPrice)
        {
            yield return new ValidationResult(
                $"Price must be at least {minPrice.ToString("0.00", CultureInfo.InvariantCulture)}.", [nameof(Price)]);
        }

        if (Rows is null)
        {
            yield break;
        }

        if (Rows.Any(r => string.IsNullOrWhiteSpace(r) || r.Trim().Length > 10))
        {
            yield return new ValidationResult("Row labels must have 1 to 10 characters.", [nameof(Rows)]);
        }

        var duplicated = Rows
            .Where(r => r is not null)
            .GroupBy(r => r.Trim(), StringComparer.OrdinalIgnoreCase)
            .Any(g => g.Count() > 1);

        if (duplicated)
        {
            yield return new ValidationResult("Row labels must be different.", [nameof(Rows)]);
        }
    }
}

/// <summary>
/// A batch created by <c>POST /api/events/{eventId}/tickets</c>.
/// </summary>
public sealed class TicketBatchResponse
{
    public required Guid Id { get; init; }
    public required Guid SectionId { get; init; }
    public required string SectionName { get; init; }

    /// <summary>1 for the first batch of the section, then 2, 3...</summary>
    public required int Number { get; init; }

    public required decimal Price { get; init; }

    /// <summary>How many tickets the batch created.</summary>
    public required int Quantity { get; init; }

    public static TicketBatchResponse From(TicketBatch batch, string sectionName) => new()
    {
        Id = batch.Id,
        SectionId = batch.SectionId,
        SectionName = sectionName,
        Number = batch.Number,
        Price = batch.Price,
        Quantity = batch.Quantity
    };
}

/// <summary>
/// Ticket availability of an event, per section of its venue.
/// </summary>
public sealed class EventTicketsResponse
{
    public required Guid EventId { get; init; }

    /// <summary>Every section of the venue, ordered by name, including sections without tickets.</summary>
    public required IReadOnlyList<SectionTicketsResponse> Sections { get; init; }
}

/// <summary>
/// Tickets of one section of an event.
/// </summary>
public sealed class SectionTicketsResponse
{
    public required Guid SectionId { get; init; }
    public required string Name { get; init; }

    /// <summary><c>seated</c> or <c>general_admission</c>.</summary>
    public required VenueSectionType Type { get; init; }

    public required int Capacity { get; init; }

    /// <summary>How many tickets were generated for the section, in all batches.</summary>
    public required int TicketCount { get; init; }

    /// <summary>The batch on sale: the lowest-numbered one with free tickets. Null when sold out or not generated.</summary>
    public required TicketBatchStockResponse? CurrentBatch { get; init; }

    /// <summary>Every batch of the section, by number.</summary>
    public required IReadOnlyList<TicketBatchStockResponse> Batches { get; init; }
}

/// <summary>
/// A batch of a section and how many of its tickets are free.
/// </summary>
public sealed class TicketBatchStockResponse
{
    public required int Number { get; init; }
    public required decimal Price { get; init; }
    public required int Quantity { get; init; }
    public required int Available { get; init; }
}

/// <summary>
/// A section of an event with its seat map. <c>seats</c> is empty for <c>general_admission</c> sections.
/// </summary>
public sealed class SectionSeatsResponse
{
    public required Guid EventId { get; init; }
    public required SectionTicketsResponse Section { get; init; }

    /// <summary>Ordered by row, then seat number.</summary>
    public required IReadOnlyList<SeatTicketResponse> Seats { get; init; }
}

/// <summary>
/// A seat of a section and its ticket for the event, if any.
/// </summary>
public sealed class SeatTicketResponse
{
    public required Guid SeatId { get; init; }
    public required string Row { get; init; }
    public required int Number { get; init; }

    /// <summary>Null when no batch includes the seat yet.</summary>
    public required Guid? TicketId { get; init; }

    public required int? BatchNumber { get; init; }
    public required decimal? Price { get; init; }

    /// <summary><c>available</c>, <c>taken</c> or <c>not_on_sale</c>.</summary>
    public required SeatAvailability Status { get; init; }
}

/// <summary>
/// Whether a seat can be bought now. Returned as <c>available</c> / <c>taken</c> / <c>not_on_sale</c>.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<SeatAvailability>))]
public enum SeatAvailability
{
    /// <summary>Its ticket is free and belongs to the batch on sale.</summary>
    [JsonStringEnumMemberName("available")]
    Available,

    /// <summary>Its ticket is reserved or sold.</summary>
    [JsonStringEnumMemberName("taken")]
    Taken,

    /// <summary>No ticket yet, or its ticket belongs to a later batch that isn't on sale.</summary>
    [JsonStringEnumMemberName("not_on_sale")]
    NotOnSale
}
