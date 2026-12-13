using Ardalis.Result;
using Microsoft.Extensions.Logging.Abstractions;
using Workslip.Application.Organizations;
using Workslip.Application.Organizations.Validators;

namespace Workslip.Tests.Organizations;

public sealed class ShopAccountServiceTests
{
    [Fact]
    public async Task Open_creates_the_core_modules_and_invites_the_checkout_email()
    {
        var repository = new FakeShopRepository();
        var organizations = new FakeOrganizations();
        var opened = await Service(repository, organizations).OpenAsync("46743091", "MR software I/S", "Buyer@Example.test", CancellationToken.None);

        Assert.True(opened.Ready);
        Assert.Equal("buyer@example.test", opened.Email);
        Assert.Equal(ShopAccountService.CoreModules, repository.Modules);
        Assert.Equal(["foundation", "work-management", "time-economics"], repository.Modules);
        Assert.DoesNotContain("compliance-evidence", repository.Modules);
        Assert.DoesNotContain("inventory", repository.Modules);
        Assert.DoesNotContain("automations", repository.Modules);
        Assert.Equal(1, repository.Creates);
        Assert.Equal(1, organizations.Invites);
    }

    [Fact]
    public async Task The_same_paid_company_does_not_invite_twice()
    {
        var repository = new FakeShopRepository
        {
            Existing = new ShopAccountOrganization(Guid.NewGuid(), "buyer@example.test", true),
        };
        var organizations = new FakeOrganizations();
        var opened = await Service(repository, organizations).OpenAsync("46743091", "MR software I/S", "buyer@example.test", CancellationToken.None);

        Assert.True(opened.Ready);
        Assert.Equal(0, repository.Creates);
        Assert.Equal(0, organizations.Invites);
    }

    [Fact]
    public async Task A_different_email_does_not_take_the_company()
    {
        var repository = new FakeShopRepository
        {
            Existing = new ShopAccountOrganization(Guid.NewGuid(), "owner@example.test", true),
        };
        var organizations = new FakeOrganizations();
        var opened = await Service(repository, organizations).OpenAsync("46743091", "MR software I/S", "buyer@example.test", CancellationToken.None);

        Assert.False(opened.Ready);
        Assert.Equal(409, opened.Status);
        Assert.Null(opened.Email);
        Assert.Equal(0, organizations.Invites);
    }

    [Fact]
    public async Task An_email_already_used_elsewhere_does_not_open_a_login()
    {
        var repository = new FakeShopRepository { EmailOwner = Guid.NewGuid() };
        var organizations = new FakeOrganizations();
        var opened = await Service(repository, organizations).OpenAsync("46743091", "MR software I/S", "buyer@example.test", CancellationToken.None);

        Assert.Equal(409, opened.Status);
        Assert.Equal(0, repository.Creates);
        Assert.Equal(0, organizations.Invites);
    }

    [Fact]
    public async Task A_failed_invite_is_tried_again_on_the_next_read()
    {
        var repository = new FakeShopRepository
        {
            Existing = new ShopAccountOrganization(Guid.NewGuid(), "buyer@example.test", false),
        };
        var organizations = new FakeOrganizations { Fail = true };
        var service = Service(repository, organizations);
        var first = await service.OpenAsync("46743091", "MR software I/S", "buyer@example.test", CancellationToken.None);
        Assert.Equal(503, first.Status);
        Assert.False(first.Ready);

        organizations.Fail = false;
        var second = await service.OpenAsync("46743091", "MR software I/S", "buyer@example.test", CancellationToken.None);
        Assert.True(second.Ready);
        Assert.Equal(2, organizations.Invites);
    }

    [Fact]
    public async Task A_short_number_is_refused()
    {
        var opened = await Service(new FakeShopRepository(), new FakeOrganizations())
            .OpenAsync("12", "MR software I/S", "buyer@example.test", CancellationToken.None);
        Assert.Equal(400, opened.Status);
    }

    [Fact]
    public void The_shop_secret_matches_only_the_configured_value()
    {
        Assert.False(ShopAccountSecret.IsConfigured("short"));
        Assert.True(ShopAccountSecret.IsConfigured("shop-secret-value"));
        Assert.True(ShopAccountSecret.Matches("shop-secret-value", "shop-secret-value"));
        Assert.False(ShopAccountSecret.Matches("shop-secret-other", "shop-secret-value"));
        Assert.False(ShopAccountSecret.Matches(null, "shop-secret-value"));
    }

    private static ShopAccountService Service(FakeShopRepository repository, FakeOrganizations organizations) =>
        new(repository, organizations, new CreateOrganizationRequestValidator(), NullLogger<ShopAccountService>.Instance);

    private sealed class FakeShopRepository : IShopAccountRepository
    {
        public ShopAccountOrganization? Existing { get; set; }
        public Guid? EmailOwner { get; set; }
        public string[] Modules { get; private set; } = [];
        public int Creates { get; private set; }

        public Task<ShopAccountOrganization?> FindByCvrAsync(string normalizedCvr, CancellationToken cancellationToken) =>
            Task.FromResult(Existing);

        public Task<Guid?> FindEmailOwnerAsync(string normalizedEmail, CancellationToken cancellationToken) =>
            Task.FromResult(EmailOwner);

        public Task<OrganizationOnboardingResponse?> CreateWithModulesAsync(
            CreateOrganizationRequest request,
            string normalizedCvr,
            IReadOnlyCollection<string> moduleKeys,
            CancellationToken cancellationToken)
        {
            Creates++;
            Modules = moduleKeys.ToArray();
            Existing = new ShopAccountOrganization(Guid.NewGuid(), request.AdminEmail, false);
            return Task.FromResult<OrganizationOnboardingResponse?>(new OrganizationOnboardingResponse(
                new OrganizationResponse(Existing.Id, request.Name, normalizedCvr, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow),
                new OrganizationUserResponse(Guid.NewGuid(), Existing.Id, request.Name, request.AdminEmail, null, "Admin", false, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow)));
        }
    }

    private sealed class FakeOrganizations : IOrganizationService
    {
        public int Invites { get; private set; }
        public bool Fail { get; set; }

        public Task<Result<IReadOnlyList<OrganizationResponse>>> ListAsync(CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Result<OrganizationOnboardingResponse>> CreateAsync(CreateOrganizationRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Result<OrganizationUserResponse>> UpsertAdminAsync(
            Guid organizationId,
            UpsertOrganizationAdminRequest request,
            CancellationToken cancellationToken)
        {
            Invites++;
            if (Fail)
                throw new InvalidOperationException("Entra is down.");
            return Task.FromResult(Result<OrganizationUserResponse>.Success(new OrganizationUserResponse(
                Guid.NewGuid(), organizationId, request.DisplayName, request.Email, null, "Admin", true, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow)));
        }
    }
}
