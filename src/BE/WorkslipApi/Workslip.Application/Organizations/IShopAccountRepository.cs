namespace Workslip.Application.Organizations;

public sealed record ShopAccountOrganization(Guid Id, string? AdminEmail, bool InvitationSent);

public interface IShopAccountRepository
{
    Task<ShopAccountOrganization?> FindByCvrAsync(string normalizedCvr, CancellationToken cancellationToken);

    Task<Guid?> FindEmailOwnerAsync(string normalizedEmail, CancellationToken cancellationToken);

    Task<OrganizationOnboardingResponse?> CreateWithModulesAsync(
        CreateOrganizationRequest request,
        string normalizedCvr,
        IReadOnlyCollection<string> moduleKeys,
        CancellationToken cancellationToken);
}
