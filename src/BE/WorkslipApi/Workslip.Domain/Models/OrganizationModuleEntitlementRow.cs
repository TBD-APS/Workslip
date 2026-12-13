namespace Workslip.Domain.Models;

/// <summary>
/// One explicit module grant for an organisation. No rows means every module stays on,
/// which is how organisations created before the shop account were entitled.
/// </summary>
public sealed class OrganizationModuleEntitlementRow
{
    public Guid OrganizationId { get; set; }
    public string ModuleKey { get; set; } = "";
}
