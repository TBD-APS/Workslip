using Microsoft.EntityFrameworkCore;
using Workslip.Application.ModuleAccess;
using Workslip.Infrastructure.Schema;

namespace Workslip.Infrastructure.ModuleAccess;

public sealed class EfOrganizationModuleEntitlementReader(SqlDbContext db) : IOrganizationModuleEntitlementReader
{
    public async Task<IReadOnlyList<string>> ListAsync(Guid organizationId, CancellationToken cancellationToken) =>
        await db.OrganizationModuleEntitlements.AsNoTracking()
            .Where(row => row.OrganizationId == organizationId)
            .Select(row => row.ModuleKey)
            .ToListAsync(cancellationToken);
}
