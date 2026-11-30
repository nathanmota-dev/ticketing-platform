namespace ticketing_platform.DTOs;

/// <summary>
/// One page of a paginated list.
/// </summary>
public sealed class PagedResponse<T>
{
    public required IReadOnlyList<T> Items { get; init; }

    public required int Page { get; init; }

    public required int PageSize { get; init; }

    /// <summary>Total number of items across all pages.</summary>
    public required int Total { get; init; }
}
