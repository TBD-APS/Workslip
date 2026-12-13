namespace Workslip.Application.ModuleAccess;

public interface IOrganizationModuleEntitlementReader
{
    Task<IReadOnlyList<string>> ListAsync(Guid organizationId, CancellationToken cancellationToken);
}
