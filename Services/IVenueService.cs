using ticketing_platform.Common;
using ticketing_platform.DTOs;
using ticketing_platform.Services.Security;

namespace ticketing_platform.Services;

/// <summary>
/// Business rules for venues and their sections. Anyone can read a venue. Only its creator or an admin
/// can change it: anyone else gets <see cref="ErrorCode.Forbidden"/>.
/// </summary>
public interface IVenueService
{
    /// <summary>Gets a venue with its sections and rows. Fails with <see cref="ErrorCode.VenueNotFound"/>.</summary>
    Task<ServiceResult<VenueResponse>> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Lists venues one page at a time, ordered by name.</summary>
    Task<ServiceResult<PagedResponse<VenueSummaryResponse>>> ListAsync(VenueQuery query, CancellationToken cancellationToken = default);

    /// <summary>Creates a venue owned by <paramref name="caller"/>, with its sections and the seats of the seated ones.</summary>
    Task<ServiceResult<VenueResponse>> CreateAsync(
        CurrentUser caller, CreateVenueRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces the venue data. Sections don't change.
    /// Fails with <see cref="ErrorCode.VenueNotFound"/> or <see cref="ErrorCode.Forbidden"/>.
    /// </summary>
    Task<ServiceResult<VenueResponse>> UpdateAsync(
        Guid id, CurrentUser caller, UpdateVenueRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Soft deletes a venue. Its sections, seats and past events are hidden with it. Not allowed while it has
    /// upcoming events that aren't cancelled. Fails with <see cref="ErrorCode.VenueNotFound"/>,
    /// <see cref="ErrorCode.Forbidden"/> or <see cref="ErrorCode.VenueHasUpcomingEvents"/>.
    /// </summary>
    Task<ServiceResult> DeleteAsync(Guid id, CurrentUser caller, CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds a section to a venue. Fails with <see cref="ErrorCode.VenueNotFound"/>, <see cref="ErrorCode.Forbidden"/>
    /// or <see cref="ErrorCode.SectionNameInUse"/>.
    /// </summary>
    Task<ServiceResult<VenueSectionResponse>> AddSectionAsync(
        Guid venueId, CurrentUser caller, VenueSectionRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces a section's name, type and capacity or rows. The section keeps its id; its seats are recreated.
    /// Fails with <see cref="ErrorCode.VenueNotFound"/>, <see cref="ErrorCode.Forbidden"/>,
    /// <see cref="ErrorCode.VenueSectionNotFound"/>, <see cref="ErrorCode.SectionNameInUse"/> or
    /// <see cref="ErrorCode.SectionHasTickets"/>.
    /// </summary>
    Task<ServiceResult<VenueSectionResponse>> UpdateSectionAsync(
        Guid venueId, Guid sectionId, CurrentUser caller, VenueSectionRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes a section and its seats. Fails with <see cref="ErrorCode.VenueNotFound"/>, <see cref="ErrorCode.Forbidden"/>,
    /// <see cref="ErrorCode.VenueSectionNotFound"/>, <see cref="ErrorCode.LastVenueSection"/> or
    /// <see cref="ErrorCode.SectionHasTickets"/>.
    /// </summary>
    Task<ServiceResult> DeleteSectionAsync(
        Guid venueId, Guid sectionId, CurrentUser caller, CancellationToken cancellationToken = default);
}
