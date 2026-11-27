using AutoKassa.Models;

namespace AutoKassa.Services.Receipts;

public interface IOrganizationProfileService
{
    Task<OrganizationProfile> GetAsync(CancellationToken ct = default);
    Task SaveAsync(OrganizationProfile profile, CancellationToken ct = default);
}
