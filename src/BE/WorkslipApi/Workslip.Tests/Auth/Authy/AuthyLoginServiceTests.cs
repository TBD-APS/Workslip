using Ardalis.Result;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Workslip.Application.Auth;
using Workslip.Application.Auth.Authy;
using Workslip.Domain;
using Workslip.Domain.Models;
using Workslip.Infrastructure.Repositories;
using Xunit;

namespace Workslip.Tests.Auth.Authy;

public sealed class AuthyLoginServiceTests : IAsyncLifetime
{
    private AuthyTestDatabase database = null!;
    private readonly FakeTokenValidator tokens = new();
    private readonly FakeAccessProbe access = new();
    private readonly FakeProfileReader profiles = new();
    private readonly RecordingClaimsCache claimsCache = new();

    public async Task InitializeAsync()
    {
        database = await AuthyTestDatabase.CreateAsync();
        await using var context = database.NewContext();
        context.Organizations.AddRange(
            new OrganizationRow { Id = AuthyTestIds.WorkslipOrganizationA, Name = "Alfa El", Cvr = "10000011" },
            new OrganizationRow { Id = AuthyTestIds.WorkslipOrganizationB, Name = "Beta VVS", Cvr = "10000012" });
        await context.SaveChangesAsync();
    }

    public async Task DisposeAsync() => await database.DisposeAsync();

    [Fact]
    public async Task Login_WithoutAuthyConfiguration_IsRefusedAsNotFound()
    {
        var result = await Service(AuthyLoginSettings.Disabled).LoginAsync(Request(), CancellationToken.None);

        Assert.Equal(ResultStatus.NotFound, result.Status);
        Assert.Equal(AuthyLoginErrors.Disabled, Assert.Single(result.Errors));
        Assert.Equal(0, tokens.Calls);
        Assert.False(Service(AuthyLoginSettings.Disabled).GetClientConfiguration().Enabled);
    }

    [Fact]
    public async Task Login_WithAnInvalidToken_IsRefusedBeforeAuthyOrTheDatabaseIsAsked()
    {
        tokens.Status = AuthyTokenStatus.Invalid;

        var result = await Service().LoginAsync(Request(), CancellationToken.None);

        AssertRefused(result, ResultStatus.Unauthorized, AuthyLoginErrors.TokenInvalid);
        Assert.Equal(0, access.Calls);
    }

    [Fact]
    public async Task Login_WhenAuthysKeysAreUnavailable_ReportsUnavailable()
    {
        tokens.Status = AuthyTokenStatus.Unavailable;

        var result = await Service().LoginAsync(Request(), CancellationToken.None);

        AssertRefused(result, ResultStatus.Unavailable, AuthyLoginErrors.Unavailable);
    }

    [Fact]
    public async Task Login_WhenIntrospectionSaysInactive_IsRefused()
    {
        tokens.Roles = [(AuthyTestIds.AuthyOrganizationA, "admin")];
        access.State = AuthyAccessState.Inactive;

        var result = await Service().LoginAsync(Request(), CancellationToken.None);

        AssertRefused(result, ResultStatus.Unauthorized, AuthyLoginErrors.AccessInactive);
        Assert.Empty(await Users());
    }

    [Fact]
    public async Task Login_WhenIntrospectionIsUnavailable_NeverFallsBackToTheToken()
    {
        tokens.Roles = [(AuthyTestIds.AuthyOrganizationA, "admin")];
        access.State = AuthyAccessState.Unavailable;

        var result = await Service().LoginAsync(Request(), CancellationToken.None);

        AssertRefused(result, ResultStatus.Unavailable, AuthyLoginErrors.Unavailable);
        Assert.Empty(await Users());
    }

    [Fact]
    public async Task Login_WithRolesOnlyInUnmappedOrganizations_IsRefused()
    {
        tokens.Roles = [(AuthyTestIds.AuthyOrganizationUnmapped, "admin")];

        var result = await Service().LoginAsync(Request(), CancellationToken.None);

        AssertRefused(result, ResultStatus.Unauthorized, AuthyLoginErrors.NoWorkslipAccess);
    }

    [Theory]
    [InlineData("dispatcher")]
    [InlineData("agent")]
    [InlineData("owner")]
    public async Task Login_WithARoleWorkslipDoesNotAdmit_IsRefused(string authyRole)
    {
        tokens.Roles = [(AuthyTestIds.AuthyOrganizationA, authyRole)];

        var result = await Service().LoginAsync(Request(), CancellationToken.None);

        AssertRefused(result, ResultStatus.Unauthorized, AuthyLoginErrors.RoleNotAllowed);
        Assert.Empty(await Users());
    }

    [Theory]
    [InlineData("admin", Roles.Admin)]
    [InlineData("employee", Roles.User)]
    public async Task Login_ForANewPerson_CreatesTheNativeUserInTheMappedOrganization(string authyRole, string workslipRole)
    {
        tokens.Roles = [(AuthyTestIds.AuthyOrganizationA, authyRole)];

        var result = await Service().LoginAsync(Request(), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, result.Status);
        var signedIn = result.Value.User!;
        Assert.Equal(AuthyTestIds.WorkslipOrganizationA, signedIn.OrganizationId);
        Assert.Equal(workslipRole, signedIn.Role);
        var user = Assert.Single(await Users());
        Assert.Equal(signedIn.UserId, user.Id);
        Assert.Equal(AuthyTestIds.Person.ToString("D"), user.EntraId);
        Assert.Equal("ny.medarbejder@example.test", user.Email);
        Assert.Equal("Ny Medarbejder", user.DisplayName);
        Assert.Equal(workslipRole, user.Role);
        Assert.Equal(UserKinds.Member, user.UserKind);
    }

    [Fact]
    public async Task Login_ForAnAuthySuperadmin_NeverGrantsWorkslipSuperadmin()
    {
        tokens.Superadmin = true;
        tokens.Roles = [(AuthyTestIds.AuthyOrganizationA, "employee")];

        var result = await Service().LoginAsync(Request(), CancellationToken.None);

        Assert.Equal(Roles.User, result.Value.User!.Role);
        Assert.Equal(Roles.User, Assert.Single(await Users()).Role);
    }

    [Fact]
    public async Task Login_ForANewPersonWithoutAMicrosoftProfile_IsRefusedWithoutInventingData()
    {
        tokens.Roles = [(AuthyTestIds.AuthyOrganizationA, "admin")];
        profiles.Profile = new EntraProfile(EntraProfileStatus.Found, null, "Uden Mail", null);

        var result = await Service().LoginAsync(Request(), CancellationToken.None);

        AssertRefused(result, ResultStatus.Unauthorized, AuthyLoginErrors.ProfileMissing);
        Assert.Empty(await Users());
    }

    [Fact]
    public async Task Login_WhenMicrosoftGraphIsUnavailable_ReportsUnavailable()
    {
        tokens.Roles = [(AuthyTestIds.AuthyOrganizationA, "admin")];
        profiles.Profile = new EntraProfile(EntraProfileStatus.Unavailable, null, null, null);

        var result = await Service().LoginAsync(Request(), CancellationToken.None);

        AssertRefused(result, ResultStatus.Unavailable, AuthyLoginErrors.Unavailable);
    }

    [Fact]
    public async Task Login_WhenAnotherUserAlreadyHasTheEmail_IsRefusedInsteadOfLinkingByEmail()
    {
        tokens.Roles = [(AuthyTestIds.AuthyOrganizationA, "admin")];
        await AddUserAsync(Roles.User, AuthyTestIds.WorkslipOrganizationA, entraId: "", email: "ny.medarbejder@example.test");

        var result = await Service().LoginAsync(Request(), CancellationToken.None);

        AssertRefused(result, ResultStatus.Conflict, AuthyLoginErrors.EmailInUse);
        Assert.Single(await Users());
    }

    [Fact]
    public async Task Login_WhenASimultaneousFirstLoginHoldsTheLock_AsksThePersonToTryAgain()
    {
        tokens.Roles = [(AuthyTestIds.AuthyOrganizationA, "admin")];

        var result = await Service(users: new BusyUserStore(new EfAuthyUserStore(database.NewContext())))
            .LoginAsync(Request(), CancellationToken.None);

        AssertRefused(result, ResultStatus.Unavailable, AuthyLoginErrors.Unavailable);
        Assert.Empty(await Users());
    }

    [Fact]
    public async Task Login_ForAnExistingUser_SetsTheRoleFromAuthy()
    {
        var existing = await AddUserAsync(Roles.User, AuthyTestIds.WorkslipOrganizationA);
        tokens.Roles = [(AuthyTestIds.AuthyOrganizationA, "admin")];

        var result = await Service().LoginAsync(Request(), CancellationToken.None);

        Assert.Equal(existing.Id, result.Value.User!.UserId);
        Assert.Equal(Roles.Admin, result.Value.User.Role);
        Assert.Equal(Roles.Admin, Assert.Single(await Users()).Role);
        Assert.Equal(existing.EntraId, Assert.Single(claimsCache.Invalidated));
    }

    [Fact]
    public async Task Login_ForAnExistingAdminDemotedInAuthy_LowersTheRole()
    {
        await AddUserAsync(Roles.Admin, AuthyTestIds.WorkslipOrganizationA);
        tokens.Roles = [(AuthyTestIds.AuthyOrganizationA, "employee")];

        var result = await Service().LoginAsync(Request(), CancellationToken.None);

        Assert.Equal(Roles.User, result.Value.User!.Role);
        Assert.Equal(Roles.User, Assert.Single(await Users()).Role);
    }

    [Fact]
    public async Task Login_ForANativeSuperadmin_LeavesTheSuperadminRoleUntouched()
    {
        await AddUserAsync(Roles.Superadmin, AuthyTestIds.WorkslipOrganizationA);
        tokens.Roles = [(AuthyTestIds.AuthyOrganizationA, "employee")];

        var result = await Service().LoginAsync(Request(), CancellationToken.None);

        Assert.Equal(Roles.Superadmin, result.Value.User!.Role);
        Assert.Equal(Roles.Superadmin, Assert.Single(await Users()).Role);
        Assert.Empty(claimsCache.Invalidated);
    }

    [Fact]
    public async Task Login_ForAUserOfAnotherOrganization_NeverMovesTheUser()
    {
        await AddUserAsync(Roles.User, AuthyTestIds.WorkslipOrganizationB);
        tokens.Roles = [(AuthyTestIds.AuthyOrganizationA, "admin")];

        var result = await Service().LoginAsync(Request(), CancellationToken.None);

        AssertRefused(result, ResultStatus.Forbidden, AuthyLoginErrors.OtherOrganization);
        var user = Assert.Single(await Users());
        Assert.Equal(AuthyTestIds.WorkslipOrganizationB, user.OrganizationId);
        Assert.Equal(Roles.User, user.Role);
    }

    [Fact]
    public async Task Login_ChoosingAnotherOrganizationThanTheUsersOwn_IsRefused()
    {
        await AddUserAsync(Roles.User, AuthyTestIds.WorkslipOrganizationA);
        tokens.Roles = [(AuthyTestIds.AuthyOrganizationA, "employee"), (AuthyTestIds.AuthyOrganizationB, "admin")];

        var result = await Service().LoginAsync(Request(AuthyTestIds.WorkslipOrganizationB), CancellationToken.None);

        AssertRefused(result, ResultStatus.Forbidden, AuthyLoginErrors.OtherOrganization);
        Assert.Equal(Roles.User, Assert.Single(await Users()).Role);
    }

    [Fact]
    public async Task Login_ForANewPersonWithRolesInTwoMappedOrganizations_AsksForAChoice()
    {
        tokens.Roles = [(AuthyTestIds.AuthyOrganizationA, "employee"), (AuthyTestIds.AuthyOrganizationB, "admin")];

        var result = await Service().LoginAsync(Request(), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Null(result.Value.User);
        Assert.Equal(["Alfa El", "Beta VVS"], result.Value.Choices.Select(choice => choice.Name));
        Assert.Empty(await Users());
    }

    [Fact]
    public async Task Login_WithTheChosenOrganization_SignsInWithThatOrganizationsRole()
    {
        tokens.Roles = [(AuthyTestIds.AuthyOrganizationA, "employee"), (AuthyTestIds.AuthyOrganizationB, "admin")];

        var result = await Service().LoginAsync(Request(AuthyTestIds.WorkslipOrganizationB), CancellationToken.None);

        Assert.Equal(AuthyTestIds.WorkslipOrganizationB, result.Value.User!.OrganizationId);
        Assert.Equal(Roles.Admin, result.Value.User.Role);
    }

    [Fact]
    public async Task Login_ChoosingAnOrganizationWithoutAnAuthyRole_IsRefused()
    {
        tokens.Roles = [(AuthyTestIds.AuthyOrganizationA, "employee")];

        var result = await Service().LoginAsync(Request(AuthyTestIds.WorkslipOrganizationB), CancellationToken.None);

        AssertRefused(result, ResultStatus.Unauthorized, AuthyLoginErrors.NoWorkslipAccess);
    }

    [Fact]
    public async Task Login_WithOneAdmittingRoleAndOneOtherMappedRole_GoesStraightIn()
    {
        tokens.Roles = [(AuthyTestIds.AuthyOrganizationA, "dispatcher"), (AuthyTestIds.AuthyOrganizationB, "employee")];

        var result = await Service().LoginAsync(Request(), CancellationToken.None);

        Assert.Equal(AuthyTestIds.WorkslipOrganizationB, result.Value.User!.OrganizationId);
        Assert.Equal(Roles.User, result.Value.User.Role);
    }

    [Fact]
    public async Task ExchangeCode_RefusesAMalformedVerifierWithoutCallingAuthy()
    {
        var exchange = new FakeCodeExchange();
        var service = Service(codes: exchange);

        var result = await service.ExchangeCodeAsync(new AuthyCodeExchangeRequest("code", "short"), CancellationToken.None);

        Assert.Equal(ResultStatus.Invalid, result.Status);
        Assert.Equal(0, exchange.Calls);
    }

    private AuthyLoginService Service(
        AuthyLoginSettings? settings = null,
        IAuthyCodeExchange? codes = null,
        IAuthyUserStore? users = null) =>
        new(
            settings ?? AuthyTestIds.Settings(),
            tokens,
            access,
            codes ?? new FakeCodeExchange(),
            users ?? new EfAuthyUserStore(database.NewContext()),
            profiles,
            claimsCache,
            TimeProvider.System,
            NullLogger<AuthyLoginService>.Instance);

    private static AuthyLoginRequest Request(Guid? organizationId = null) => new("synthetic-access-token", organizationId);

    private static void AssertRefused(Result<AuthyLoginDecision> result, ResultStatus status, string code)
    {
        Assert.Equal(status, result.Status);
        Assert.Equal(code, Assert.Single(result.Errors));
    }

    private async Task<List<UserDataRow>> Users()
    {
        await using var context = database.NewContext();
        return await context.Users.AsNoTracking().ToListAsync();
    }

    private async Task<UserDataRow> AddUserAsync(string role, Guid organizationId, string? entraId = null, string email = "eksisterende@example.test")
    {
        await using var context = database.NewContext();
        var user = new UserDataRow
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            FilialId = organizationId,
            Email = email,
            DisplayName = "Eksisterende Bruger",
            EntraId = entraId ?? AuthyTestIds.Person.ToString("D"),
            EntraEmail = email,
            Phone = string.Empty,
            Role = role,
            UserKind = UserKinds.Member,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        context.Users.Add(user);
        await context.SaveChangesAsync();
        return user;
    }

    private sealed class FakeTokenValidator : IAuthyTokenValidator
    {
        public AuthyTokenStatus Status { get; set; } = AuthyTokenStatus.Valid;

        public IReadOnlyList<(Guid Organization, string Role)> Roles { get; set; } = [];

        public bool Superadmin { get; set; }

        public int Calls { get; private set; }

        public Task<AuthyTokenCheck> ValidateAsync(string accessToken, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(Status == AuthyTokenStatus.Valid
                ? new AuthyTokenCheck(AuthyTokenStatus.Valid, AuthyClaims.Principal(AuthyClaims.Payload(Roles, Superadmin)))
                : new AuthyTokenCheck(Status, null));
        }
    }

    private sealed class FakeAccessProbe : IAuthyAccessProbe
    {
        public AuthyAccessState State { get; set; } = AuthyAccessState.Active;

        public int Calls { get; private set; }

        public Task<AuthyAccessState> CheckAsync(string accessToken, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(State);
        }
    }

    private sealed class FakeCodeExchange : IAuthyCodeExchange
    {
        public int Calls { get; private set; }

        public Task<AuthyCodeExchangeResult> ExchangeAsync(string code, string codeVerifier, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new AuthyCodeExchangeResult(AuthyCodeExchangeStatus.Exchanged, "synthetic-access-token", 900));
        }
    }

    private sealed class FakeProfileReader : IEntraProfileReader
    {
        public EntraProfile Profile { get; set; } = new(
            EntraProfileStatus.Found,
            "Ny.Medarbejder@example.test",
            "Ny Medarbejder",
            "Ny.Medarbejder@example.test");

        public Task<EntraProfile> ReadAsync(string entraObjectId, CancellationToken cancellationToken) =>
            Task.FromResult(Profile);
    }

    private sealed class RecordingClaimsCache : IUserClaimsCacheInvalidator
    {
        public List<string?> Invalidated { get; } = [];

        public void Invalidate(string? entraId, string? email, string? entraEmail) => Invalidated.Add(entraId);
    }
}

/// <summary>Reads through to the real store; every create loses the lock race.</summary>
internal sealed class BusyUserStore(IAuthyUserStore inner) : IAuthyUserStore
{
    public Task<IReadOnlyList<UserDataRow>> FindByEntraIdAsync(string entraObjectId, CancellationToken cancellationToken) =>
        inner.FindByEntraIdAsync(entraObjectId, cancellationToken);

    public Task<AuthyUserCreateResult> CreateAsync(UserDataRow user, CancellationToken cancellationToken) =>
        Task.FromResult(new AuthyUserCreateResult(AuthyUserCreateStatus.Busy, null));

    public Task<bool> SetRoleAsync(Guid userId, Guid organizationId, string role, DateTimeOffset updatedAt, CancellationToken cancellationToken) =>
        inner.SetRoleAsync(userId, organizationId, role, updatedAt, cancellationToken);

    public Task<IReadOnlyList<AuthyOrganizationChoice>> GetOrganizationsAsync(IReadOnlyCollection<Guid> organizationIds, CancellationToken cancellationToken) =>
        inner.GetOrganizationsAsync(organizationIds, cancellationToken);
}
