using Workslip.Application.Auth;
using Workslip.Application.ModuleAccess;
using Workslip.Application.Organizations;

namespace Workslip.Tests.ModuleAccess;

public sealed class EntitlementModuleAccessTests
{
    [Fact]
    public async Task An_organisation_without_rows_keeps_every_module()
    {
        var access = new EntitlementModuleAccess(new FakeReader([]), new User(Guid.NewGuid()));
        Assert.True((await access.EvaluateAsync(WorkslipModuleKey.Inventory)).IsEnabled);
        Assert.True((await access.EvaluateAsync(WorkslipModuleKey.Automations)).IsEnabled);
        Assert.True((await access.EvaluateAsync(WorkslipModuleKey.ComplianceEvidence)).IsEnabled);
    }

    [Fact]
    public async Task A_shop_allowlist_keeps_work_slips_and_turns_the_setup_modules_off()
    {
        var access = new EntitlementModuleAccess(new FakeReader(ShopAccountService.CoreModules), new User(Guid.NewGuid()));
        Assert.True((await access.EvaluateAsync(WorkslipModuleKey.Foundation)).IsEnabled);
        Assert.True((await access.EvaluateAsync(WorkslipModuleKey.WorkManagement)).IsEnabled);
        Assert.True((await access.EvaluateAsync(WorkslipModuleKey.TimeEconomics)).IsEnabled);
        Assert.False((await access.EvaluateAsync(WorkslipModuleKey.ComplianceEvidence)).IsEnabled);
        Assert.False((await access.EvaluateAsync(WorkslipModuleKey.Inventory)).IsEnabled);
        Assert.False((await access.EvaluateAsync(WorkslipModuleKey.Automations)).IsEnabled);
        Assert.False((await access.EvaluateAsync(WorkslipModuleKey.FieldCollaboration)).IsEnabled);
    }

    [Fact]
    public async Task No_signed_in_organisation_stays_on_the_legacy_set()
    {
        var access = new EntitlementModuleAccess(new FakeReader(ShopAccountService.CoreModules), new User(null));
        Assert.True((await access.EvaluateAsync(WorkslipModuleKey.ComplianceEvidence)).IsEnabled);
    }

    private sealed class FakeReader(IReadOnlyList<string> keys) : IOrganizationModuleEntitlementReader
    {
        public Task<IReadOnlyList<string>> ListAsync(Guid organizationId, CancellationToken cancellationToken) =>
            Task.FromResult(keys);
    }

    private sealed class User(Guid? organizationId) : ICurrentUserContext
    {
        public Guid? UserId => Guid.NewGuid();
        public Guid? OrganizationId => organizationId;
        public string? Role => "Admin";
    }
}
