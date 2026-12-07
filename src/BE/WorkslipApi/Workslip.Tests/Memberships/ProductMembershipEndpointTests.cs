using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Workslip.Api.Configuration;
using Workslip.Api.Endpoints;
using Workslip.Application.Memberships;
using Workslip.Infrastructure.Schema;

namespace Workslip.Tests.Memberships;

public sealed class ProductMembershipEndpointTests
{
    private const string Issuer = "https://authy.example";
    private const string Path = "/api/integrations/authy/memberships/v1";
    private const string Tenant = "a1000000-0000-4000-8000-000000000001";
    private const string Workforce = "https://login.microsoftonline.com/" + Tenant + "/v2.0";
    private static readonly Guid Client = Guid.NewGuid();
    private static readonly Guid Actor = Guid.NewGuid();
    private static readonly Guid Person = Guid.NewGuid();
    private static readonly Guid Branch = Guid.NewGuid();
    private static readonly Guid ForeignBranch = Guid.NewGuid();
    private static readonly Guid ForeignOrganization = Guid.NewGuid();
    private static readonly MembershipScope Scope = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

    [Fact]
    public async Task Native_read_uses_current_admin_and_never_exposes_foreign_or_internal_rows()
    {
        await using var fixture = await Fixture.StartAsync();
        using var response = await fixture.Read();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var snapshot = Assert.IsType<NativeMembershipSnapshot>(await response.Content.ReadFromJsonAsync<NativeMembershipSnapshot>());
        Assert.Equal(Scope.InstallationId, snapshot.InstallationId);
        Assert.Equal(Scope.NativeOrganizationId, snapshot.NativeOrganizationId);
        Assert.Equal(Scope.OrganizationId, snapshot.OrganizationId);
        var member = Assert.Single(snapshot.Members, row => row.IdentitySubject == Person);
        Assert.Equal("effective", member.Status);
        Assert.Equal(Workforce, member.IdentityIssuer);
        Assert.Equal(Branch, member.FilialId);
        Assert.Equal("North", member.Filial);
        Assert.Equal(new[] { "User" }, member.Roles);
        Assert.Single(snapshot.Members, row => row.Status == "invited");
        Assert.Equal(2, snapshot.Members.Count(row => row.Status == "denied"));
        Assert.Single(snapshot.Members, row => row.Status == "unknown");
        Assert.DoesNotContain(snapshot.Members, row => row.Name is "Foreign" or "Internal" or "Platform");
        Assert.DoesNotContain("synthetic-secret", await response.Content.ReadAsStringAsync());

        await fixture.ExecuteAsync($"UPDATE Users SET Role = 'User' WHERE EntraId = {Actor.ToString("D")}");
        using var revoked = await fixture.Read();
        Assert.Equal(HttpStatusCode.Forbidden, revoked.StatusCode);
        Assert.True(revoked.Headers.CacheControl?.NoStore);
    }

    [Fact]
    public async Task Wrong_tenant_filial_installation_and_proof_cannot_return_data_or_log_in()
    {
        await using var fixture = await Fixture.StartAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await fixture.Read(scope: Scope with { OrganizationId = ForeignOrganization })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await fixture.Read(scope: Scope with { NativeOrganizationId = ForeignOrganization })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await fixture.Read(scope: Scope with { InstallationId = Guid.NewGuid() })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await fixture.Read(workforce: "https://different.example")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await fixture.Read(actor: Guid.NewGuid())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await fixture.Read(purpose: "product-memberships:write")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await fixture.Read(issuedAgo: 31)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await fixture.Read(audience: Client.ToString("D"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await fixture.Read(issuer: "https://different.example")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await fixture.Read(path: Path + "?filial=" + ForeignBranch)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await fixture.Read(path: "/ordinary")).StatusCode);

        await fixture.ExecuteAsync($"UPDATE Users SET FilialId = {ForeignBranch.ToString("D").ToUpperInvariant()} WHERE EntraId = {Person.ToString("D")}");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await fixture.Read()).StatusCode);
        await fixture.ExecuteAsync($"UPDATE Users SET FilialId = {ForeignBranch.ToString("D").ToUpperInvariant()} WHERE EntraId = {Actor.ToString("D")}");
        Assert.Equal(HttpStatusCode.Forbidden, (await fixture.Read()).StatusCode);
    }

    [Fact]
    public void A_native_organization_cannot_be_mapped_to_two_installations_in_one_deployment()
    {
        var values = Settings();
        const string prefix = "Authy:ProductMemberships:Installations:1:";
        values[prefix + "InstallationId"] = Guid.NewGuid().ToString("D");
        values[prefix + "OrganizationId"] = Scope.OrganizationId.ToString("D");
        values[prefix + "NativeOrganizationId"] = Scope.NativeOrganizationId.ToString("D");
        Assert.Throws<InvalidOperationException>(() =>
            ProductMembershipOptions.Read(new ConfigurationBuilder().AddInMemoryCollection(values).Build()));
    }

    private static Dictionary<string, string?> Settings() => new()
    {
        ["Authy:ProductMemberships:Issuer"] = Issuer,
        ["Authy:ProductMemberships:ClientId"] = Client.ToString("D"),
        ["Authy:ProductMemberships:Installations:0:InstallationId"] = Scope.InstallationId.ToString("D"),
        ["Authy:ProductMemberships:Installations:0:OrganizationId"] = Scope.OrganizationId.ToString("D"),
        ["Authy:ProductMemberships:Installations:0:NativeOrganizationId"] = Scope.NativeOrganizationId.ToString("D"),
        ["Azure:AdOAuth:TenantId"] = Tenant,
    };

    private sealed class Fixture(WebApplication app, SqliteConnection connection, RSA rsa, HttpClient http) : IAsyncDisposable
    {
        public static async Task<Fixture> StartAsync()
        {
            var rsa = RSA.Create(2048);
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var now = DateTimeOffset.UtcNow;
            using (var seed = connection.CreateCommand())
            {
                seed.CommandText = """
                    CREATE TABLE Organizations (Id TEXT PRIMARY KEY);
                    CREATE TABLE OrganizationFilials (Id TEXT PRIMARY KEY, OrganizationId TEXT NOT NULL, Name TEXT NOT NULL);
                    CREATE TABLE Users (Id TEXT PRIMARY KEY, OrganizationId TEXT NOT NULL, FilialId TEXT NOT NULL, EntraId TEXT NOT NULL,
                        DisplayName TEXT NOT NULL, Role TEXT NOT NULL, UserKind TEXT NOT NULL);
                    CREATE TABLE InviteTokens (Id TEXT PRIMARY KEY, OrganizationId TEXT NOT NULL, EntraUserId TEXT NULL, Role TEXT NULL,
                        RevokedAt TEXT NULL, ExpiresAt TEXT NOT NULL, Consumed INTEGER NOT NULL, UserKind TEXT NOT NULL, Token TEXT NOT NULL);
                    INSERT INTO Organizations VALUES ($organization), ($foreign);
                    INSERT INTO OrganizationFilials VALUES ($branch, $organization, 'North'), ($foreignBranch, $foreign, 'Foreign');
                    INSERT INTO Users VALUES ('A0010000-0000-4000-8000-000000000001', $organization, $branch, $actor, 'Operator', 'Admin', 'Member');
                    INSERT INTO Users VALUES ('A0010000-0000-4000-8000-000000000002', $organization, $branch, $person, 'Member', 'User', 'Member');
                    INSERT INTO Users VALUES ('A0010000-0000-4000-8000-000000000003', $foreign, $foreignBranch, $actor, 'Foreign', 'Admin', 'Member');
                    INSERT INTO Users VALUES ('A0010000-0000-4000-8000-000000000004', $organization, $branch, '', 'Internal', 'User', 'InternalTest');
                    INSERT INTO Users VALUES ('A0010000-0000-4000-8000-000000000005', $organization, $branch, '', 'Platform', 'Superadmin', 'Member');
                    INSERT INTO Users VALUES ('A0010000-0000-4000-8000-000000000006', $organization, $branch, '', 'Unbound', 'Auditor', 'Member');
                    INSERT INTO InviteTokens VALUES ('B0010000-0000-4000-8000-000000000001', $organization, NULL, 'User', NULL, $future, 0, 'Member', 'synthetic-secret');
                    INSERT INTO InviteTokens VALUES ('B0010000-0000-4000-8000-000000000002', $organization, NULL, 'User', $past, $future, 0, 'Member', 'synthetic-secret');
                    INSERT INTO InviteTokens VALUES ('B0010000-0000-4000-8000-000000000003', $organization, NULL, 'User', NULL, $past, 0, 'Member', 'synthetic-secret');
                    INSERT INTO InviteTokens VALUES ('B0010000-0000-4000-8000-000000000004', $organization, NULL, 'User', NULL, $future, 1, 'Member', 'synthetic-secret');
                    INSERT INTO InviteTokens VALUES ('B0010000-0000-4000-8000-000000000005', $foreign, NULL, 'User', NULL, $future, 0, 'Member', 'synthetic-secret');
                    """;
                seed.Parameters.AddWithValue("$organization", Scope.NativeOrganizationId);
                seed.Parameters.AddWithValue("$foreign", ForeignOrganization);
                seed.Parameters.AddWithValue("$branch", Branch);
                seed.Parameters.AddWithValue("$foreignBranch", ForeignBranch);
                seed.Parameters.AddWithValue("$actor", Actor.ToString("D"));
                seed.Parameters.AddWithValue("$person", Person.ToString("D"));
                seed.Parameters.AddWithValue("$future", now.AddMinutes(5));
                seed.Parameters.AddWithValue("$past", now.AddMinutes(-5));
                await seed.ExecuteNonQueryAsync();
            }

            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Configuration.AddInMemoryCollection(Settings());
            builder.Services.AddDbContext<SqlDbContext>(options => options.UseSqlite(connection));
            builder.Services.AddAuthentication("Ordinary").AddJwtBearer("Ordinary", options =>
            {
                options.TokenValidationParameters = new()
                {
                    ValidIssuer = Issuer, ValidAudience = Client.ToString("D"), IssuerSigningKey = new RsaSecurityKey(rsa),
                };
            });
            builder.Services.AddAuthorization();
            builder.ConfigureProductMemberships();
            builder.Services.PostConfigure<JwtBearerOptions>(ProductMembershipOptions.Scheme, options =>
            {
                var metadata = new OpenIdConnectConfiguration { Issuer = Issuer };
                metadata.SigningKeys.Add(new RsaSecurityKey(rsa));
                options.ConfigurationManager = new Microsoft.IdentityModel.Protocols.StaticConfigurationManager<OpenIdConnectConfiguration>(metadata);
            });
            var app = builder.Build();
            app.MapProductMembershipEndpoints();
            app.MapGet("/ordinary", () => Results.Ok()).RequireAuthorization();
            await app.StartAsync();
            var url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            return new Fixture(app, connection, rsa, new HttpClient { BaseAddress = new Uri(url) });
        }

        public async Task ExecuteAsync(FormattableString statement)
        {
            await using var scope = app.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<SqlDbContext>().Database.ExecuteSqlInterpolatedAsync(statement);
        }

        public async Task<HttpResponseMessage> Read(MembershipScope? scope = null, Guid? actor = null, string workforce = Workforce,
            string purpose = ProductMembershipOptions.Purpose, int issuedAgo = 0, string? audience = null, string path = Path, string issuer = Issuer)
        {
            var requested = scope ?? Scope;
            var now = DateTimeOffset.UtcNow.AddSeconds(-issuedAgo);
            var claims = new[]
            {
                new Claim("sub", (actor ?? Actor).ToString("D")),
                new Claim("purpose", purpose),
                new Claim("identity_issuer", workforce),
                new Claim("installation", requested.InstallationId.ToString("D")),
                new Claim("organization", requested.OrganizationId.ToString("D")),
                new Claim("native_organization", requested.NativeOrganizationId.ToString("D")),
                new Claim("iat", now.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture), ClaimValueTypes.Integer64),
            };
            var token = new JwtSecurityToken(issuer, audience ?? "urn:authy:product-memberships:v1:" + Client.ToString("D"),
                claims, expires: now.AddSeconds(30).UtcDateTime, signingCredentials: new(new RsaSecurityKey(rsa), SecurityAlgorithms.RsaSha256));
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", new JwtSecurityTokenHandler().WriteToken(token));
            return await http.SendAsync(request);
        }

        public async ValueTask DisposeAsync()
        {
            http.Dispose();
            await app.DisposeAsync();
            await connection.DisposeAsync();
            rsa.Dispose();
        }
    }
}
