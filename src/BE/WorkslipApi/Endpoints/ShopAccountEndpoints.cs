using Workslip.Api.Helpers;
using Workslip.Application.Organizations;

namespace Workslip.Api.Endpoints;

public sealed record ShopAccountRequest(string? Cvr, string? CompanyName, string? Email);

public static class ShopAccountEndpoints
{
    public const string SecretHeader = "X-Workslip-Shop-Secret";

    public static IEndpointRouteBuilder MapShopAccountEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/shop/accounts", async (
            ShopAccountRequest? body,
            IShopAccountService service,
            IConfiguration configuration,
            HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            HttpCacheHeaders.SetNoStore(httpContext);
            var configured = configuration["Workslip:ShopAccount:SharedSecret"];
            if (!ShopAccountSecret.IsConfigured(configured))
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            if (!ShopAccountSecret.Matches(httpContext.Request.Headers[SecretHeader], configured!))
                return Results.Unauthorized();

            var opened = await service.OpenAsync(body?.Cvr, body?.CompanyName, body?.Email, cancellationToken);
            if (!opened.Ready || string.IsNullOrEmpty(opened.Email))
                return Results.StatusCode(opened.Status == 200 ? StatusCodes.Status503ServiceUnavailable : opened.Status);
            return Results.Ok(new { loginReady = true, email = opened.Email });
        }).AllowAnonymous();

        return app;
    }
}
