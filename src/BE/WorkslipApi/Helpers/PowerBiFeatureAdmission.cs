using System.Security.Claims;
using Ardalis.Result;
using IResult = Microsoft.AspNetCore.Http.IResult;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Workslip.Application.Auth;
using Workslip.Application.ModuleAccess;
using Workslip.Application.Users;
using Workslip.Api.Endpoints;
using Workslip.Domain;
using Workslip.Infrastructure.Schema;

namespace Workslip.Api.Helpers;

/// <summary>Revalidates the native actor around an external metadata wait.
/// Customer choices cannot grant a person, role or tenant access.</summary>
public sealed class PowerBiFeatureAdmission(
    ICurrentUserContext currentUser, IUserRepository users, SqlDbContext db,
    IAuthorizationService authorization, IWorkslipCustomerFeatures features)
{
    public async ValueTask<Result<WorkslipCustomerFeatureSnapshot>> ReadAsync(HttpContext context)
    {
        var cancellationToken = context.RequestAborted;
        if (currentUser.UserId is null || currentUser.OrganizationId is null)
            return Result<WorkslipCustomerFeatureSnapshot>.Unauthorized();
        if (!await NativeAccessAsync(context)) return Result<WorkslipCustomerFeatureSnapshot>.Forbidden();
        var organization = currentUser.OrganizationId.Value;
        var result = await features.ReadAsync(organization, cancellationToken);
        if (!await NativeAccessAsync(context) || currentUser.OrganizationId != organization)
            return Result<WorkslipCustomerFeatureSnapshot>.Forbidden();
        return result;
    }

    private async Task<bool> NativeAccessAsync(HttpContext context)
    {
        if (currentUser.UserId is not Guid userId || currentUser.OrganizationId is not Guid organization)
            return false;
        var actor = await users.GetAuthenticatedActorAsync(userId, context.RequestAborted);
        if (actor is null) return false;
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, actor.Role)], "current-native-role"));
        if (!(await authorization.AuthorizeAsync(principal, null, AuthPolicies.RequireAdmin)).Succeeded) return false;
        if (actor.OrganizationId == organization) return true;
        // Preserve the existing signed, expiring Superadmin organization session.
        // A stale role or a forged tenant header cannot enter this branch.
        return actor.Role == Roles.Superadmin &&
            context.User.FindFirstValue(JwtHelper.DelegatedOrganizationSessionClaim) == "true" &&
            Guid.TryParse(context.User.FindFirstValue(JwtHelper.HomeOrganizationIdClaim), out var home) && home == actor.OrganizationId &&
            await db.Organizations.AsNoTracking().AnyAsync(row => row.Id == organization, context.RequestAborted);
    }

    public static IResult Metadata(Result<WorkslipCustomerFeatureSnapshot> result) => result.IsSuccess
        ? Results.Ok(result.Value) : Failure(result);

    public static IResult Failure(Result<WorkslipCustomerFeatureSnapshot> result) => result.Status switch
    {
        ResultStatus.Unauthorized or ResultStatus.Forbidden => ResultExtensions.ToHttpResult(result),
        _ => Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable,
            title: "Kundemodulet kunne ikke kontrolleres.", extensions: new Dictionary<string, object?> { ["error"] = "customer_features_unavailable" }),
    };

    public static IResult Disabled() => Results.Problem(statusCode: StatusCodes.Status403Forbidden,
        title: "Power BI-rapportering er slået fra for arbejdsområdet.",
        extensions: new Dictionary<string, object?> { ["error"] = "customer_feature_disabled", ["feature"] = "power-bi-reporting" });
}

public sealed class PowerBiFeatureFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        HttpCacheHeaders.SetNoStore(http);
        if (http.Request.Query.Keys.Any(key => key.Equals("organizationId", StringComparison.OrdinalIgnoreCase) ||
            key.Equals("organization", StringComparison.OrdinalIgnoreCase) || key.Equals("customer", StringComparison.OrdinalIgnoreCase)))
            return Results.BadRequest();
        var admission = http.RequestServices.GetRequiredService<PowerBiFeatureAdmission>();
        var before = await admission.ReadAsync(http);
        if (!before.IsSuccess) return PowerBiFeatureAdmission.Failure(before);
        if (!before.Value.PowerBiReporting) return PowerBiFeatureAdmission.Disabled();
        var response = await next(context);
        var after = await admission.ReadAsync(http);
        if (!after.IsSuccess) return PowerBiFeatureAdmission.Failure(after);
        return after.Value.PowerBiReporting ? response : PowerBiFeatureAdmission.Disabled();
    }
}
