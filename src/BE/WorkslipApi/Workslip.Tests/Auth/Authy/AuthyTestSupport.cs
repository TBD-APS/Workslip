using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Workslip.Application.Auth.Authy;
using Workslip.Infrastructure.Schema;
using Workslip.Tests.Infrastructure;

namespace Workslip.Tests.Auth.Authy;

/// <summary>Synthetic identifiers only; none of these is a registered Authy or Workslip id.</summary>
internal static class AuthyTestIds
{
    public const string ClientId = "a5400000-0000-4000-8000-0000000000c1";
    public static readonly Guid AuthyOrganizationA = Guid.Parse("a5400000-0000-4000-8000-0000000000a1");
    public static readonly Guid AuthyOrganizationB = Guid.Parse("a5400000-0000-4000-8000-0000000000a2");
    public static readonly Guid AuthyOrganizationUnmapped = Guid.Parse("a5400000-0000-4000-8000-0000000000a9");
    public static readonly Guid WorkslipOrganizationA = Guid.Parse("a5400000-0000-4000-8000-0000000000b1");
    public static readonly Guid WorkslipOrganizationB = Guid.Parse("a5400000-0000-4000-8000-0000000000b2");
    public static readonly Guid Person = Guid.Parse("a5400000-0000-4000-8000-0000000000d1");

    public static AuthyLoginSettings Settings(bool twoOrganizations = true)
    {
        var values = new Dictionary<string, string?>
        {
            ["AuthyLogin:ClientId"] = ClientId,
            ["AuthyLogin:RedirectUri"] = "https://app.example.test/auth/callback",
            ["AuthyLogin:Organizations:0:AuthyOrganizationId"] = AuthyOrganizationA.ToString("D"),
            ["AuthyLogin:Organizations:0:WorkslipOrganizationId"] = WorkslipOrganizationA.ToString("D")
        };
        if (twoOrganizations)
        {
            values["AuthyLogin:Organizations:1:AuthyOrganizationId"] = AuthyOrganizationB.ToString("D");
            values["AuthyLogin:Organizations:1:WorkslipOrganizationId"] = WorkslipOrganizationB.ToString("D");
        }

        var settings = AuthyLoginSettings.Read(new ConfigurationBuilder().AddInMemoryCollection(values).Build(), isDevelopment: false);
        if (!settings.Enabled)
        {
            throw new InvalidOperationException(settings.Problem);
        }

        return settings;
    }
}

/// <summary>Claims as IdentityModel produces them for a validated Authy workforce token.</summary>
internal static class AuthyClaims
{
    public static Dictionary<string, object> Payload(
        IEnumerable<(Guid Organization, string Role)> roles,
        bool superadmin = false,
        Guid? person = null,
        DateTimeOffset? issuedAt = null,
        string issuer = AuthyLoginSettings.Issuer,
        string audience = AuthyTestIds.ClientId,
        TimeSpan? lifetime = null)
    {
        var issued = issuedAt ?? DateTimeOffset.UtcNow;
        return new Dictionary<string, object>
        {
            ["iss"] = issuer,
            ["aud"] = audience,
            ["sub"] = (person ?? AuthyTestIds.Person).ToString("D"),
            ["iat"] = issued.ToUnixTimeSeconds(),
            ["exp"] = issued.Add(lifetime ?? TimeSpan.FromMinutes(15)).ToUnixTimeSeconds(),
            ["authy_superadmin"] = superadmin,
            ["authy_access_version"] = 3,
            ["authy_security_epoch"] = "epoch-1",
            ["authy_roles"] = roles
                .Select(role => new Dictionary<string, string> { ["org"] = role.Organization.ToString("D"), ["role"] = role.Role })
                .ToArray()
        };
    }

    /// <summary>The principal JsonWebTokenHandler would return for this payload.</summary>
    public static ClaimsPrincipal Principal(Dictionary<string, object> payload)
    {
        var token = new JsonWebToken(new JsonWebTokenHandler().CreateToken(JsonSerializer.Serialize(payload)));
        return new ClaimsPrincipal(new ClaimsIdentity(token.Claims, "AuthenticationTypes.Federation"));
    }
}

/// <summary>A synthetic Authy: discovery, JWKS, /introspect and /token on a fake handler.</summary>
internal sealed class FakeAuthyServer : HttpMessageHandler, IDisposable
{
    private readonly RSA rsa = RSA.Create(2048);
    private readonly RsaSecurityKey signingKey;

    public FakeAuthyServer()
    {
        signingKey = new RsaSecurityKey(rsa) { KeyId = "authy-test-key" };
    }

    public bool JwksAvailable { get; set; } = true;

    public string DiscoveryIssuer { get; set; } = AuthyLoginSettings.Issuer;

    public HttpStatusCode IntrospectionStatus { get; set; } = HttpStatusCode.OK;

    public string IntrospectionBody { get; set; } = """{"active":true}""";

    public HttpStatusCode TokenStatus { get; set; } = HttpStatusCode.OK;

    public string TokenBody { get; set; } = """{"access_token":"synthetic-access","refresh_token":"synthetic-refresh","token_type":"Bearer","expires_in":900}""";

    public List<string> IntrospectedTokens { get; } = [];

    public List<Dictionary<string, string>> TokenRequests { get; } = [];

    public string Sign(Dictionary<string, object> payload, SecurityKey? key = null) =>
        new JsonWebTokenHandler().CreateToken(
            JsonSerializer.Serialize(payload),
            new SigningCredentials(key ?? signingKey, SecurityAlgorithms.RsaSha256));

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        switch (path)
        {
            case "/.well-known/openid-configuration":
                return JwksAvailable
                    ? Json(HttpStatusCode.OK, $$"""{"issuer":"{{DiscoveryIssuer}}","jwks_uri":"{{AuthyLoginSettings.Issuer}}/jwks","authorization_endpoint":"{{AuthyLoginSettings.Issuer}}/authorize","token_endpoint":"{{AuthyLoginSettings.Issuer}}/token"}""")
                    : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            case "/jwks":
            {
                var parameters = rsa.ExportParameters(false);
                var jwk = new Dictionary<string, string>
                {
                    ["kty"] = "RSA",
                    ["use"] = "sig",
                    ["alg"] = "RS256",
                    ["kid"] = signingKey.KeyId,
                    ["n"] = Base64UrlEncoder.Encode(parameters.Modulus),
                    ["e"] = Base64UrlEncoder.Encode(parameters.Exponent)
                };
                return Json(HttpStatusCode.OK, JsonSerializer.Serialize(new { keys = new[] { jwk } }));
            }
            case "/introspect":
            {
                var form = await ReadFormAsync(request, cancellationToken);
                IntrospectedTokens.Add(form.GetValueOrDefault("token") ?? string.Empty);
                return Json(IntrospectionStatus, IntrospectionBody);
            }
            case "/token":
                TokenRequests.Add(await ReadFormAsync(request, cancellationToken));
                return Json(TokenStatus, TokenBody);
            default:
                return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            rsa.Dispose();
        }

        base.Dispose(disposing);
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static async Task<Dictionary<string, string>> ReadFormAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = await request.Content!.ReadAsStringAsync(cancellationToken);
        return body.Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(pair => pair.Split('=', 2))
            .ToDictionary(pair => Uri.UnescapeDataString(pair[0]), pair => Uri.UnescapeDataString(pair[1].Replace('+', ' ')));
    }
}

/// <summary>An in-memory SQLite database with the full EF model.</summary>
internal sealed class AuthyTestDatabase : IAsyncDisposable
{
    private readonly SqliteConnection connection;
    private readonly DbContextOptions<SqlDbContext> options;

    private AuthyTestDatabase(SqliteConnection connection, DbContextOptions<SqlDbContext> options)
    {
        this.connection = connection;
        this.options = options;
    }

    public static async Task<AuthyTestDatabase> CreateAsync()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        try
        {
            await connection.OpenAsync();
            var options = new DbContextOptionsBuilder<SqlDbContext>()
                .UseSqlite(connection)
                .AddInterceptors(SqliteSchemaCompatibilityInterceptor.Instance, new TenantIntegrityInterceptor())
                .Options;
            await using (var context = new SqlDbContext(options))
            {
                await context.Database.EnsureCreatedAsync();
            }

            // The database owns the connection from here and disposes it.
            return new AuthyTestDatabase(connection, options);
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    public SqlDbContext NewContext() => new(options);

    public async ValueTask DisposeAsync() => await connection.DisposeAsync();
}
