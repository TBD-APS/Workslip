using Ardalis.Result;

namespace Workslip.Application.ModuleAccess;

public sealed record WorkslipCustomerFeatureSnapshot(
    Guid OrganizationId, long Revision, bool PowerBiReporting, string ManagementUrl);

/// <summary>Read-only customer choices. Callers supply a native, authorized
/// Workslip organization, never an Authy organization selected by an HTTP client.
/// User, role, resource and background-service admission remain Workslip-owned.</summary>
public interface IWorkslipCustomerFeatures
{
    ValueTask<Result<WorkslipCustomerFeatureSnapshot>> ReadAsync(
        Guid organizationId, CancellationToken cancellationToken);
}
