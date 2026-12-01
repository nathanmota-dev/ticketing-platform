using System.ComponentModel.DataAnnotations;
using ticketing_platform.Models;

namespace ticketing_platform.DTOs;

/// <summary>
/// Limits shared by the venue requests.
/// </summary>
public static class VenueLimits
{
    /// <summary>Most seats one request can generate, so a single call can't insert millions of rows.</summary>
    public const int MaxSeatsPerRequest = 200_000;
}

/// <summary>
/// Body of <c>POST /api/venues</c>. The venue and its sections are created together.
/// </summary>
public sealed class CreateVenueRequest : IValidatableObject
{
    /// <example>Allianz Parque</example>
    [Required, StringLength(200)]
    public string Name { get; init; } = string.Empty;

    /// <example>Av. Francisco Matarazzo, 1705</example>
    [Required, StringLength(300)]
    public string Address { get; init; } = string.Empty;

    /// <example>São Paulo</example>
    [Required, StringLength(100)]
    public string City { get; init; } = string.Empty;

    /// <example>SP</example>
    [Required, StringLength(100)]
    public string State { get; init; } = string.Empty;

    /// <example>BR</example>
    [Required, StringLength(100)]
    public string Country { get; init; } = string.Empty;

    /// <summary>Between 1 and 100 sections, with different names (ignoring case).</summary>
    [Required, MinLength(1), MaxLength(100)]
    public List<VenueSectionRequest> Sections { get; init; } = [];

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        // Null items and names are already reported by the [Required] checks.
        var sections = Sections.Where(s => s is not null).ToList();

        var duplicated = sections
            .GroupBy(s => s.Name?.Trim() ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .Any(g => g.Count() > 1);

        if (duplicated)
        {
            yield return new ValidationResult("Section names must be different.", [nameof(Sections)]);
        }

        if (sections.Sum(s => s.SeatCount) > VenueLimits.MaxSeatsPerRequest)
        {
            yield return new ValidationResult(
                $"A venue can have at most {VenueLimits.MaxSeatsPerRequest} seats per request.", [nameof(Sections)]);
        }
    }
}

/// <summary>
/// Body of <c>PUT /api/venues/{id}</c>. Replaces the venue data. Sections change through <c>/api/venues/{id}/sections</c>.
/// </summary>
public sealed class UpdateVenueRequest
{
    /// <example>Allianz Parque</example>
    [Required, StringLength(200)]
    public string Name { get; init; } = string.Empty;

    /// <example>Av. Francisco Matarazzo, 1705</example>
    [Required, StringLength(300)]
    public string Address { get; init; } = string.Empty;

    /// <example>São Paulo</example>
    [Required, StringLength(100)]
    public string City { get; init; } = string.Empty;

    /// <example>SP</example>
    [Required, StringLength(100)]
    public string State { get; init; } = string.Empty;

    /// <example>BR</example>
    [Required, StringLength(100)]
    public string Country { get; init; } = string.Empty;
}

/// <summary>
/// A section of a venue. Used inside <c>POST /api/venues</c> and as the body of
/// <c>POST /api/venues/{id}/sections</c> and <c>PUT /api/venues/{id}/sections/{sectionId}</c>.
/// </summary>
/// <remarks>
/// <c>general_admission</c> needs <c>capacity</c> and no <c>rows</c>.
/// <c>seated</c> needs <c>rows</c> and no <c>capacity</c>: the capacity is the number of seats.
/// </remarks>
public sealed class VenueSectionRequest : IValidatableObject
{
    /// <example>Pista</example>
    [Required, StringLength(100)]
    public string Name { get; init; } = string.Empty;

    /// <summary><c>seated</c> or <c>general_admission</c>.</summary>
    /// <example>general_admission</example>
    [Required]
    public VenueSectionType? Type { get; init; }

    /// <summary>Only for <c>general_admission</c>: how many tickets fit, from 1 to 1,000,000.</summary>
    /// <example>15000</example>
    [Range(1, 1_000_000)]
    public int? Capacity { get; init; }

    /// <summary>Only for <c>seated</c>: 1 to 500 rows with different labels. Seats are numbered from 1 in each row.</summary>
    [MaxLength(500)]
    public List<VenueRowRequest>? Rows { get; init; }

    /// <summary>How many seats the rows generate. Zero for <c>general_admission</c>.</summary>
    internal int SeatCount =>
        Type == VenueSectionType.Seated && Rows is not null ? Rows.Where(r => r is not null).Sum(r => r.SeatCount) : 0;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        var hasRows = Rows is { Count: > 0 };

        switch (Type)
        {
            case VenueSectionType.GeneralAdmission:
                if (Capacity is null)
                {
                    yield return new ValidationResult(
                        "Capacity is required for general_admission sections.", [nameof(Capacity)]);
                }
                if (hasRows)
                {
                    yield return new ValidationResult(
                        "General_admission sections have no rows.", [nameof(Rows)]);
                }
                break;

            case VenueSectionType.Seated:
                if (Capacity is not null)
                {
                    yield return new ValidationResult(
                        "Seated sections don't take a capacity: it's the number of seats.", [nameof(Capacity)]);
                }
                if (!hasRows)
                {
                    yield return new ValidationResult("Seated sections need at least one row.", [nameof(Rows)]);
                    break;
                }

                var duplicated = Rows!
                    .Where(r => r is not null)
                    .GroupBy(r => r.Label?.Trim() ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                    .Any(g => g.Count() > 1);
                if (duplicated)
                {
                    yield return new ValidationResult("Row labels must be different.", [nameof(Rows)]);
                }

                if (SeatCount > VenueLimits.MaxSeatsPerRequest)
                {
                    yield return new ValidationResult(
                        $"A section can have at most {VenueLimits.MaxSeatsPerRequest} seats.", [nameof(Rows)]);
                }
                break;
        }
    }
}

/// <summary>
/// A row of a <c>seated</c> section. Row <c>A</c> with 40 seats becomes seats A-1 to A-40.
/// </summary>
public sealed class VenueRowRequest
{
    /// <example>A</example>
    [Required, StringLength(10)]
    public string Label { get; init; } = string.Empty;

    /// <summary>From 1 to 1000.</summary>
    /// <example>40</example>
    [Range(1, 1000)]
    public int SeatCount { get; init; }
}

/// <summary>
/// Query string of <c>GET /api/venues</c>.
/// </summary>
public sealed class VenueQuery
{
    /// <summary>Filters by name (case-insensitive, partial match).</summary>
    public string? Search { get; init; }

    /// <summary>Filters by city (case-insensitive, exact match).</summary>
    public string? City { get; init; }

    /// <summary>Page number, starting at 1.</summary>
    [Range(1, int.MaxValue)]
    public int Page { get; init; } = 1;

    /// <summary>Items per page, from 1 to 100.</summary>
    [Range(1, 100)]
    public int PageSize { get; init; } = 20;
}

/// <summary>
/// A venue in a list, without its sections.
/// </summary>
public sealed class VenueSummaryResponse
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public required string Address { get; init; }
    public required string City { get; init; }
    public required string State { get; init; }
    public required string Country { get; init; }

    /// <summary>Sum of the capacity of every section.</summary>
    public required int Capacity { get; init; }

    public required Guid CreatedById { get; init; }
    public required DateTime CreatedAt { get; init; }
    public required DateTime UpdatedAt { get; init; }

    /// <summary>Needs <see cref="Venue.Sections"/> loaded.</summary>
    public static VenueSummaryResponse From(Venue venue) => new()
    {
        Id = venue.Id,
        Name = venue.Name,
        Address = venue.Address,
        City = venue.City,
        State = venue.State,
        Country = venue.Country,
        Capacity = venue.Sections.Sum(s => s.Capacity),
        CreatedById = venue.CreatedById,
        CreatedAt = venue.CreatedAt,
        UpdatedAt = venue.UpdatedAt
    };
}

/// <summary>
/// A venue with its sections and the rows of each seated section.
/// </summary>
public sealed class VenueResponse
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public required string Address { get; init; }
    public required string City { get; init; }
    public required string State { get; init; }
    public required string Country { get; init; }

    /// <summary>Sum of the capacity of every section.</summary>
    public required int Capacity { get; init; }

    public required Guid CreatedById { get; init; }
    public required DateTime CreatedAt { get; init; }
    public required DateTime UpdatedAt { get; init; }

    /// <summary>Sorted by name.</summary>
    public required IReadOnlyList<VenueSectionResponse> Sections { get; init; }

    /// <summary>Needs <see cref="Venue.Sections"/> loaded.</summary>
    /// <param name="venue">The venue.</param>
    /// <param name="rowsBySection">Rows of each seated section. Sections missing from it get no rows.</param>
    public static VenueResponse From(Venue venue, IReadOnlyDictionary<Guid, IReadOnlyList<VenueRowResponse>> rowsBySection) => new()
    {
        Id = venue.Id,
        Name = venue.Name,
        Address = venue.Address,
        City = venue.City,
        State = venue.State,
        Country = venue.Country,
        Capacity = venue.Sections.Sum(s => s.Capacity),
        CreatedById = venue.CreatedById,
        CreatedAt = venue.CreatedAt,
        UpdatedAt = venue.UpdatedAt,
        Sections = venue.Sections
            .OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(s => s.Id)
            .Select(s => VenueSectionResponse.From(s, rowsBySection.GetValueOrDefault(s.Id, [])))
            .ToList()
    };
}

/// <summary>
/// A section of a venue.
/// </summary>
public sealed class VenueSectionResponse
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }

    /// <summary><c>seated</c> or <c>general_admission</c>.</summary>
    public required VenueSectionType Type { get; init; }

    /// <summary>For <c>seated</c> sections, the number of seats.</summary>
    public required int Capacity { get; init; }

    /// <summary>Rows in the order they were sent. Empty for <c>general_admission</c>.</summary>
    public required IReadOnlyList<VenueRowResponse> Rows { get; init; }

    public static VenueSectionResponse From(VenueSection section, IReadOnlyList<VenueRowResponse> rows) => new()
    {
        Id = section.Id,
        Name = section.Name,
        Type = section.Type,
        Capacity = section.Capacity,
        Rows = rows
    };
}

/// <summary>
/// A row of a seated section and how many seats it has (numbered from 1).
/// </summary>
public sealed class VenueRowResponse
{
    public required string Label { get; init; }
    public required int SeatCount { get; init; }
}
