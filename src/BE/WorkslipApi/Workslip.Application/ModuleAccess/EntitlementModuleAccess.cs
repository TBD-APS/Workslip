using Workslip.Application.Auth;

namespace Workslip.Application.ModuleAccess;

/// <summary>
/// Reads the organisation's stored module grants. An organisation with no rows keeps every
/// module, so existing tenants do not change. A shop account writes an allowlist, and only
/// those keys (plus Foundation) stay on.
/// </summary>
public sealed class EntitlementModuleAccess(
    IOrganizationModuleEntitlementReader entitlements,
    ICurrentUserContext currentUser) : IWorkslipModuleAccess
{
    public async ValueTask<ModuleAccessDecision> EvaluateAsync(
        WorkslipModuleKey module,
        CancellationToken cancellationToken = default)
    {
        var enabled = await GetEnabledModulesAsync(cancellationToken);
        return WorkslipModuleKey.IsAlwaysOn(module) || enabled.Contains(module)
            ? ModuleAccessDecision.Enabled(module)
            : ModuleAccessDecision.Denied(module, ModuleAvailability.Disabled, "module_not_entitled");
    }

    public async ValueTask<IReadOnlyCollection<WorkslipModuleKey>> GetEnabledModulesAsync(
        CancellationToken cancellationToken = default)
    {
        if (currentUser.OrganizationId is not Guid organizationId)
            return WorkslipModuleKey.All;

        var stored = await entitlements.ListAsync(organizationId, cancellationToken);
        if (stored.Count == 0)
            return WorkslipModuleKey.All;

        var enabled = new HashSet<WorkslipModuleKey> { WorkslipModuleKey.Foundation };
        foreach (var key in stored)
            enabled.Add(new WorkslipModuleKey(key));
        return enabled;
    }
}
