using Workslip.Application.ModuleAccess;

namespace Workslip.Api.Helpers;

public static class ModuleEntitlement
{
    public static RouteGroupBuilder RequireModule(this RouteGroupBuilder group, WorkslipModuleKey module)
    {
        return group.AddEndpointFilter(async (context, next) =>
        {
            var access = context.HttpContext.RequestServices.GetRequiredService<IWorkslipModuleAccess>();
            var decision = await access.EvaluateAsync(module, context.HttpContext.RequestAborted);
            if (decision.IsEnabled)
                return await next(context);

            return Results.Problem(
                statusCode: StatusCodes.Status403Forbidden,
                title: "Modulet er slået fra for arbejdsområdet.",
                extensions: new Dictionary<string, object?>
                {
                    ["error"] = "module_not_entitled",
                    ["module"] = module.Value,
                });
        });
    }
}
