using Serilog;
using Workslip.Api.Middleware;
using Workslip.Api.Endpoints;

namespace Workslip.Api.Configuration;

public static class PipelineConfiguration
{
    public static WebApplication ConfigurePipeline(this WebApplication app)
    {
        app.UseSecurityHeaders();

        if (!app.Environment.IsDevelopment())
        {
            app.UseHsts();
            app.UseHttpsRedirection();
        }


        app.UseMiddleware<CorrelationIdMiddleware>();

        app.UseSerilogRequestLogging(options =>
        {
            options.MessageTemplate = "{RequestMethod} {RequestPath} responded {StatusCode} in {Elapsed:0.0000} ms";
            options.EnrichDiagnosticContext = (diagnosticContext, httpContext) =>
            {
                diagnosticContext.Set("TraceId", httpContext.TraceIdentifier);
                diagnosticContext.Set("RequestId", httpContext.Request.Headers.TryGetValue("X-Request-ID", out var requestId) ? requestId.ToString() : httpContext.TraceIdentifier);
                diagnosticContext.Set("CorrelationId", httpContext.Items["CorrelationId"]?.ToString() ?? httpContext.TraceIdentifier);
                diagnosticContext.Set("Host", httpContext.Request.Host.Value);
                diagnosticContext.Set("Endpoint", httpContext.GetEndpoint()?.DisplayName);
                diagnosticContext.Set("QueryKeys", string.Join(",", httpContext.Request.Query.Keys));
            };
        });

        app.UseMiddleware<GlobalExceptionMiddleware>();

        // Native identity and optional customer/report responses remain private when
        // authentication or authorization short-circuits before an endpoint.
        app.Use(async (context, next) =>
        {
            if (context.Request.Path.StartsWithSegments("/api/auth/me") ||
                context.Request.Path.StartsWithSegments("/api/customer-features") ||
                context.Request.Path.StartsWithSegments("/api/power-bi") ||
                context.Request.Path.StartsWithSegments("/api/worksheets/all/report/power-bi"))
                HttpCacheHeaders.SetNoStore(context);
            await next(context);
        });

        app.UseRouting();
        app.UseCors("Frontend");
        app.UseRateLimiter();
        app.UseAuthentication();
        app.UseAuthorization();

        return app;
    }
}
