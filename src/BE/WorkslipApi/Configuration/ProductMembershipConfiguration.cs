using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using Workslip.Application.Memberships;
using Workslip.Infrastructure.Memberships;

namespace Workslip.Api.Configuration;

public sealed record ProductMembershipOptions(string Issuer, string ClientId, string IdentityIssuer, IReadOnlyList<MembershipScope> Scopes)
{
    public const string Scheme = "AuthyProductMembership";
    public const string Purpose = "product-memberships:read";
    public string Audience => "urn:authy:product-memberships:v1:" + ClientId;

    public static ProductMembershipOptions? Read(IConfiguration configuration)
    {
        var section = configuration.GetSection("Authy:ProductMemberships");
        if (!section.Exists()) return null;

        var issuer = section["Issuer"];
        if (!Uri.TryCreate(issuer, UriKind.Absolute, out var origin) || origin.Scheme != "https"
            || !origin.IsDefaultPort || origin.HostNameType != UriHostNameType.Dns || origin.IsLoopback
            || origin.UserInfo.Length != 0 || issuer != origin.GetLeftPart(UriPartial.Authority)
            || !Guid.TryParseExact(configuration["Azure:AdOAuth:TenantId"], "D", out var tenant) || tenant == Guid.Empty)
            throw new InvalidOperationException("Workslip memberships require a verified Authy origin and a single native Entra tenant.");

        var scopes = section.GetSection("Installations").GetChildren()
            .Select(item => new MembershipScope(ReadId(item, "InstallationId"), ReadId(item, "OrganizationId"),
                ReadId(item, "NativeOrganizationId"))).ToArray();
        if (scopes.Length is < 1 or > 128 || scopes.Select(scope => scope.InstallationId).Distinct().Count() != scopes.Length
            || scopes.Select(scope => scope.NativeOrganizationId).Distinct().Count() != scopes.Length)
            throw new InvalidOperationException("Each native organization must map to exactly one membership installation on this Workslip deployment.");

        return new(issuer, ReadId(section, "ClientId").ToString("D"), $"https://login.microsoftonline.com/{tenant:D}/v2.0", scopes);
    }

    private static Guid ReadId(IConfiguration section, string field) =>
        Guid.TryParseExact(section[field], "D", out var id) && id != Guid.Empty ? id
            : throw new InvalidOperationException("Invalid Workslip membership binding ID.");
}

public static class ProductMembershipConfiguration
{
    public static void ConfigureProductMemberships(this WebApplicationBuilder builder)
    {
        var options = ProductMembershipOptions.Read(builder.Configuration);
        if (options is null) return;

        builder.Services.AddSingleton(options);
        builder.Services.AddScoped<IProductMembershipReader, EfProductMembershipReader>();
        builder.Services.AddAuthentication().AddJwtBearer(ProductMembershipOptions.Scheme, bearer =>
        {
            bearer.MapInboundClaims = false;
            bearer.Authority = options.Issuer;
            bearer.BackchannelTimeout = TimeSpan.FromSeconds(5);
            bearer.BackchannelHttpHandler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false };
            bearer.TokenValidationParameters = new TokenValidationParameters
            {
                ValidIssuer = options.Issuer,
                ValidateIssuer = true,
                IssuerValidator = (issuer, _, _) => issuer == options.Issuer ? issuer : throw new SecurityTokenInvalidIssuerException(),
                ValidAudience = options.Audience,
                ValidateAudience = true,
                AudienceValidator = (audiences, _, _) => audiences.SequenceEqual([options.Audience], StringComparer.Ordinal),
                ValidateIssuerSigningKey = true,
                RequireSignedTokens = true,
                ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
                ValidateLifetime = true,
                RequireExpirationTime = true,
                ClockSkew = TimeSpan.Zero,
            };
        });
    }
}
