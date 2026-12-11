using Microsoft.Extensions.Configuration;
using Workslip.Application.Auth.Authy;
using Xunit;

namespace Workslip.Tests.Auth.Authy;

public sealed class AuthyLoginSettingsTests
{
    [Fact]
    public void Read_WithoutAuthyConfiguration_LeavesAuthyLoginOff()
    {
        var settings = AuthyLoginSettings.Read(Configuration([]), isDevelopment: false);

        Assert.False(settings.Enabled);
        Assert.Null(settings.Problem);
        Assert.Empty(settings.Organizations);
    }

    [Fact]
    public void Read_WithExplicitClientCallbackAndMapping_TurnsAuthyLoginOn()
    {
        var settings = AuthyLoginSettings.Read(Configuration(Complete()), isDevelopment: false);

        Assert.True(settings.Enabled);
        Assert.Equal(AuthyTestIds.ClientId, settings.ClientId);
        Assert.Equal("https://app.example.test/auth/callback", settings.RedirectUri!.AbsoluteUri);
        Assert.Equal("https://authy.mrsoftware.dk/authorize", settings.AuthorizationEndpoint.AbsoluteUri);
        Assert.Equal(AuthyTestIds.WorkslipOrganizationA, settings.Organizations[AuthyTestIds.AuthyOrganizationA]);
    }

    [Theory]
    [InlineData("AuthyLogin:ClientId", null)]
    [InlineData("AuthyLogin:ClientId", "not-a-client")]
    [InlineData("AuthyLogin:RedirectUri", null)]
    [InlineData("AuthyLogin:RedirectUri", "http://app.example.test/auth/callback")]
    [InlineData("AuthyLogin:RedirectUri", "https://app.example.test/auth/callback?next=/")]
    [InlineData("AuthyLogin:Organizations:0:WorkslipOrganizationId", null)]
    [InlineData("AuthyLogin:Organizations:0:AuthyOrganizationId", "MR Software")]
    [InlineData("AuthyLogin:Authority", "https://evil.example.test")]
    [InlineData("AuthyLogin:Authority", "http://127.0.0.1:5999")]
    [InlineData("AuthyLogin:Unknown", "value")]
    public void Read_WithPartialOrUnsafeConfiguration_KeepsAuthyLoginOffAndSaysWhy(string key, string? value)
    {
        var values = Complete();
        values[key] = value;

        var settings = AuthyLoginSettings.Read(Configuration(values), isDevelopment: false);

        Assert.False(settings.Enabled);
        Assert.NotNull(settings.Problem);
        Assert.DoesNotContain(AuthyTestIds.ClientId, settings.Problem);
    }

    [Fact]
    public void Read_WithoutAnyOrganizationMapping_KeepsAuthyLoginOff()
    {
        var values = Complete();
        values.Remove("AuthyLogin:Organizations:0:AuthyOrganizationId");
        values.Remove("AuthyLogin:Organizations:0:WorkslipOrganizationId");

        var settings = AuthyLoginSettings.Read(Configuration(values), isDevelopment: false);

        Assert.False(settings.Enabled);
        Assert.NotNull(settings.Problem);
    }

    [Fact]
    public void Read_InDevelopment_AllowsOnlyALoopbackTestProvider()
    {
        var values = Complete();
        values["AuthyLogin:Authority"] = "http://127.0.0.1:5999";
        values["AuthyLogin:RedirectUri"] = "http://localhost:5270/auth/callback";

        var settings = AuthyLoginSettings.Read(Configuration(values), isDevelopment: true);

        Assert.True(settings.Enabled);
        Assert.Equal("http://127.0.0.1:5999/authorize", settings.AuthorizationEndpoint.AbsoluteUri);
    }

    private static Dictionary<string, string?> Complete() => new()
    {
        ["AuthyLogin:ClientId"] = AuthyTestIds.ClientId,
        ["AuthyLogin:RedirectUri"] = "https://app.example.test/auth/callback",
        ["AuthyLogin:Organizations:0:AuthyOrganizationId"] = AuthyTestIds.AuthyOrganizationA.ToString("D"),
        ["AuthyLogin:Organizations:0:WorkslipOrganizationId"] = AuthyTestIds.WorkslipOrganizationA.ToString("D")
    };

    private static IConfiguration Configuration(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();
}

public sealed class AuthyPersonTests
{
    [Fact]
    public void TryRead_KeepsAnUnknownRoleAsDataInsteadOfRejectingTheToken()
    {
        var principal = AuthyClaims.Principal(AuthyClaims.Payload(
        [
            (AuthyTestIds.AuthyOrganizationA, "employee"),
            (AuthyTestIds.AuthyOrganizationB, "dispatcher")
        ]));

        Assert.True(AuthyPerson.TryRead(principal, DateTimeOffset.UtcNow, out var person));
        Assert.Equal(AuthyTestIds.Person, person.ObjectId);
        Assert.Contains(person.Grants, grant => grant.AuthyOrganizationId == AuthyTestIds.AuthyOrganizationB && grant.Role == "dispatcher");
    }

    [Fact]
    public void TryRead_RefusesMachineAndPublicAccountTokens()
    {
        var payload = AuthyClaims.Payload([(AuthyTestIds.AuthyOrganizationA, "admin")]);
        payload["authy_kind"] = "machine";

        Assert.False(AuthyPerson.TryRead(AuthyClaims.Principal(payload), DateTimeOffset.UtcNow, out _));
    }

    [Fact]
    public void TryRead_RefusesTwoRolesInTheSameOrganization()
    {
        var principal = AuthyClaims.Principal(AuthyClaims.Payload(
        [
            (AuthyTestIds.AuthyOrganizationA, "employee"),
            (AuthyTestIds.AuthyOrganizationA, "admin")
        ]));

        Assert.False(AuthyPerson.TryRead(principal, DateTimeOffset.UtcNow, out _));
    }

    [Fact]
    public void TryRead_RefusesAnotherIssuerAndALifetimeOverFifteenMinutes()
    {
        var foreign = AuthyClaims.Payload([(AuthyTestIds.AuthyOrganizationA, "admin")], issuer: "https://authy.example.test");
        var longLived = AuthyClaims.Payload([(AuthyTestIds.AuthyOrganizationA, "admin")], lifetime: TimeSpan.FromHours(1));

        Assert.False(AuthyPerson.TryRead(AuthyClaims.Principal(foreign), DateTimeOffset.UtcNow, out _));
        Assert.False(AuthyPerson.TryRead(AuthyClaims.Principal(longLived), DateTimeOffset.UtcNow, out _));
    }

    [Theory]
    [InlineData("admin", "Admin")]
    [InlineData("employee", "User")]
    [InlineData("dispatcher", null)]
    [InlineData("agent", null)]
    [InlineData("owner", null)]
    public void RoleMap_AdmitsOnlyAdministratorAndEmployee(string authyRole, string? workslipRole)
    {
        Assert.Equal(workslipRole, AuthyRoleMap.ToWorkslipRole(authyRole));
    }
}
