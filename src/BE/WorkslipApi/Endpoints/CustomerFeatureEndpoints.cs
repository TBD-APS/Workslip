using Workslip.Api.Helpers;
using Workslip.Application.ModuleAccess;

namespace Workslip.Api.Endpoints;

public static class CustomerFeatureEndpoints
{
    public static IEndpointRouteBuilder MapCustomerFeatureEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/customer-features", async (HttpContext context, PowerBiFeatureAdmission admission) =>
        {
            HttpCacheHeaders.SetNoStore(context);
            if (context.Request.Query.Count != 0) return Results.BadRequest();
            return PowerBiFeatureAdmission.Metadata(await admission.ReadAsync(context));
        })
        .WithName("GetCustomerFeatures")
        .WithTags("customer-features")
        .Produces<WorkslipCustomerFeatureSnapshot>()
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status403Forbidden)
        .Produces(StatusCodes.Status503ServiceUnavailable)
        .RequireAuthorization(AuthPolicies.RequireAdmin);
        return app;
    }
}
