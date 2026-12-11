using System.Net;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.Tokens;
using Workslip.Application.Auth.Authy;
using Workslip.Infrastructure.Auth;
using Xunit;

namespace Workslip.Tests.Auth.Authy;

public sealed class AuthyProtocolClientTests : IDisposable
{
    private readonly FakeAuthyServer authy = new();
    private readonly HttpClient http;
    private readonly AuthyProtocolClient client;

    public AuthyProtocolClientTests()
    {
        var settings = AuthyTestIds.Settings();
        http = new HttpClient(authy, disposeHandler: false);
        client = new AuthyProtocolClient(http, settings, new AuthySigningKeys(settings, http), NullLogger<AuthyProtocolClient>.Instance);
    }

    [Fact]
    public async Task ValidateAsync_AcceptsATokenSignedWithAuthysPublishedKey()
    {
        var token = authy.Sign(AuthyClaims.Payload([(AuthyTestIds.AuthyOrganizationA, "admin")]));

        var check = await client.ValidateAsync(token, CancellationToken.None);

        Assert.Equal(AuthyTokenStatus.Valid, check.Status);
        Assert.True(AuthyPerson.TryRead(check.Principal, DateTimeOffset.UtcNow, out var person));
        Assert.Equal("admin", Assert.Single(person.Grants).Role);
    }

    [Fact]
    public async Task ValidateAsync_RefusesAnotherIssuer()
    {
        var token = authy.Sign(AuthyClaims.Payload([(AuthyTestIds.AuthyOrganizationA, "admin")], issuer: "https://authy.example.test"));

        Assert.Equal(AuthyTokenStatus.Invalid, (await client.ValidateAsync(token, CancellationToken.None)).Status);
    }

    [Fact]
    public async Task ValidateAsync_RefusesATokenForAnotherProduct()
    {
        var token = authy.Sign(AuthyClaims.Payload([(AuthyTestIds.AuthyOrganizationA, "admin")], audience: "a5400000-0000-4000-8000-0000000000c9"));

        Assert.Equal(AuthyTokenStatus.Invalid, (await client.ValidateAsync(token, CancellationToken.None)).Status);
    }

    [Fact]
    public async Task ValidateAsync_RefusesAnExpiredToken()
    {
        var token = authy.Sign(AuthyClaims.Payload(
            [(AuthyTestIds.AuthyOrganizationA, "admin")],
            issuedAt: DateTimeOffset.UtcNow.AddMinutes(-20)));

        Assert.Equal(AuthyTokenStatus.Invalid, (await client.ValidateAsync(token, CancellationToken.None)).Status);
    }

    [Fact]
    public async Task ValidateAsync_RefusesATokenSignedWithAnotherKey()
    {
        using var other = RSA.Create(2048);
        var token = authy.Sign(
            AuthyClaims.Payload([(AuthyTestIds.AuthyOrganizationA, "admin")]),
            new RsaSecurityKey(other) { KeyId = "authy-test-key" });

        Assert.Equal(AuthyTokenStatus.Invalid, (await client.ValidateAsync(token, CancellationToken.None)).Status);
    }

    [Fact]
    public async Task ValidateAsync_WhenAuthysKeysCannotBeRead_ReportsUnavailable()
    {
        authy.JwksAvailable = false;
        var token = authy.Sign(AuthyClaims.Payload([(AuthyTestIds.AuthyOrganizationA, "admin")]));

        Assert.Equal(AuthyTokenStatus.Unavailable, (await client.ValidateAsync(token, CancellationToken.None)).Status);
    }

    [Fact]
    public async Task ValidateAsync_WhenDiscoveryNamesAnotherIssuer_TrustsNoKeys()
    {
        authy.DiscoveryIssuer = "https://authy.example.test";
        var token = authy.Sign(AuthyClaims.Payload([(AuthyTestIds.AuthyOrganizationA, "admin")]));

        Assert.Equal(AuthyTokenStatus.Unavailable, (await client.ValidateAsync(token, CancellationToken.None)).Status);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, """{"active":true}""", AuthyAccessState.Active)]
    [InlineData(HttpStatusCode.OK, """{"active":false}""", AuthyAccessState.Inactive)]
    [InlineData(HttpStatusCode.ServiceUnavailable, """{"active":true}""", AuthyAccessState.Unavailable)]
    [InlineData(HttpStatusCode.OK, """{"active":true,"sub":"x"}""", AuthyAccessState.Unavailable)]
    [InlineData(HttpStatusCode.OK, """not json""", AuthyAccessState.Unavailable)]
    public async Task CheckAsync_ReadsOnlyAStrictIntrospectionAnswer(HttpStatusCode status, string body, AuthyAccessState expected)
    {
        authy.IntrospectionStatus = status;
        authy.IntrospectionBody = body;

        Assert.Equal(expected, await client.CheckAsync("synthetic-token", CancellationToken.None));
        Assert.Equal("synthetic-token", Assert.Single(authy.IntrospectedTokens));
    }

    [Fact]
    public async Task ExchangeAsync_SendsThePublicClientCodeGrantAndDropsTheRefreshToken()
    {
        var result = await client.ExchangeAsync("synthetic-code", new string('v', 43), CancellationToken.None);

        Assert.Equal(AuthyCodeExchangeStatus.Exchanged, result.Status);
        Assert.Equal("synthetic-access", result.AccessToken);
        Assert.Equal(900, result.ExpiresIn);
        var form = Assert.Single(authy.TokenRequests);
        Assert.Equal("authorization_code", form["grant_type"]);
        Assert.Equal(AuthyTestIds.ClientId, form["client_id"]);
        Assert.Equal("https://app.example.test/auth/callback", form["redirect_uri"]);
        Assert.False(form.ContainsKey("client_secret"));
    }

    [Fact]
    public async Task ExchangeAsync_WhenAuthyRejectsTheCode_ReportsInvalidGrant()
    {
        authy.TokenStatus = HttpStatusCode.BadRequest;
        authy.TokenBody = """{"error":"invalid_grant"}""";

        var result = await client.ExchangeAsync("synthetic-code", new string('v', 43), CancellationToken.None);

        Assert.Equal(AuthyCodeExchangeStatus.InvalidGrant, result.Status);
        Assert.Null(result.AccessToken);
    }

    public void Dispose()
    {
        http.Dispose();
        authy.Dispose();
    }
}
