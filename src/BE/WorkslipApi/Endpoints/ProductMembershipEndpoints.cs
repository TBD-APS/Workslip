using System.Globalization;
using System.Security.Claims;
using Workslip.Api.Configuration;
using Workslip.Api.Helpers;
using Workslip.Application.Memberships;

namespace Workslip.Api.Endpoints;

public static class ProductMembershipEndpoints
{
    public static void MapProductMembershipEndpoints(this WebApplication app)
    {
        if (app.Services.GetService<ProductMembershipOptions>() is null) return;
        app.MapGet("/api/integrations/authy/memberships/v1", Read)
            .RequireAuthorization(policy => policy.AddAuthenticationSchemes(ProductMembershipOptions.Scheme).RequireAuthenticatedUser())
            .ExcludeFromDescription();
    }

    private static async Task<IResult> Read(HttpContext context, ProductMembershipOptions options,
        IProductMembershipReader reader, CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "private, no-store";
        if (context.Request.QueryString.HasValue) return Results.BadRequest();
        var user = context.User;
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (Single(user, "purpose") != ProductMembershipOptions.Purpose
            || Single(user, "identity_issuer") != options.IdentityIssuer
            || !long.TryParse(Single(user, "iat"), NumberStyles.None, CultureInfo.InvariantCulture, out var issued)
            || !long.TryParse(Single(user, "exp"), NumberStyles.None, CultureInfo.InvariantCulture, out var expiry)
            || issued < now - 30 || issued > now + 5 || expiry <= now || expiry > issued + 30
            || !ReadId(user, "sub", out var actor)
            || !ReadId(user, "installation", out var installation)
            || !ReadId(user, "organization", out var organization)
            || !ReadId(user, "native_organization", out var nativeOrganization))
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        var scope = new MembershipScope(installation, organization, nativeOrganization);
        if (!options.Scopes.Contains(scope)) return Results.StatusCode(StatusCodes.Status403Forbidden);

        var result = await reader.ReadAsync(scope, options.ClientId, options.IdentityIssuer, actor, cancellationToken);
        return result.Status == Ardalis.Result.ResultStatus.Unavailable
            ? Results.StatusCode(StatusCodes.Status503ServiceUnavailable) : ResultExtensions.ToHttpResult(result);
    }

    private static string? Single(ClaimsPrincipal user, string type)
    {
        var values = user.FindAll(type).Take(2).ToArray();
        return values.Length == 1 ? values[0].Value : null;
    }

    private static bool ReadId(ClaimsPrincipal user, string type, out Guid id) =>
        Guid.TryParseExact(Single(user, type), "D", out id) && id != Guid.Empty;
}
