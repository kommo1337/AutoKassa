using AutoKassa.Models;
using Microsoft.EntityFrameworkCore;

namespace AutoKassa.Services.Receipts;

public sealed class OrganizationProfileService : IOrganizationProfileService
{
    private readonly IDbContextFactory<AppDbContext> _contextFactory;
    private readonly IDebtReceiptService _receiptService;

    public OrganizationProfileService(IDbContextFactory<AppDbContext> contextFactory, IDebtReceiptService receiptService)
    {
        _contextFactory = contextFactory;
        _receiptService = receiptService;
    }

    public async Task<OrganizationProfile> GetAsync(CancellationToken ct = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await context.OrganizationProfiles.AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == 1, ct).ConfigureAwait(false) ?? new OrganizationProfile();
    }

    public async Task SaveAsync(OrganizationProfile profile, CancellationToken ct = default)
    {
        profile.Id = 1;
        await using var context = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var existing = await context.OrganizationProfiles.FirstOrDefaultAsync(p => p.Id == 1, ct).ConfigureAwait(false);
        if (existing == null)
            context.OrganizationProfiles.Add(profile);
        else
            context.Entry(existing).CurrentValues.SetValues(profile);
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
        await _receiptService.RefreshPartyDetailsAsync(ct: ct).ConfigureAwait(false);
    }
}
