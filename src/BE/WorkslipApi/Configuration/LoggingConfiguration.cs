using Microsoft.ApplicationInsights.Extensibility;
using Serilog;
using Serilog.Events;
using Workslip.Api.Telemetry;

namespace Workslip.Api.Configuration;

public static class LoggingConfiguration
{
    public static WebApplicationBuilder ConfigureLogging(this WebApplicationBuilder builder, string? applicationInsightsConnectionString)
    {
        if (!string.IsNullOrWhiteSpace(applicationInsightsConnectionString))
        {
            var roleName = TelemetryRole.Resolve(builder.Configuration, builder.Environment);
            var roleInstance = TelemetryRole.ResolveInstance();

            builder.Services.AddApplicationInsightsTelemetry(options =>
            {
                options.ConnectionString = applicationInsightsConnectionString;
            });

            builder.Services.AddSingleton<ITelemetryInitializer>(_ =>
                new RoleNameTelemetryInitializer(roleName, roleInstance));
            builder.Services.AddSingleton<ITelemetryInitializer, CorrelationTelemetryInitializer>();
            builder.Services.AddApplicationInsightsTelemetryProcessor<HealthProbeTelemetryProcessor>();
        }

        builder.Host.UseSerilog((context, services, configuration) =>
        {
            configuration
                .ReadFrom.Configuration(context.Configuration)
                .ReadFrom.Services(services)
                .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
                .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
                .MinimumLevel.Override("Microsoft.Hosting.Lifetime", LogEventLevel.Information)
                .MinimumLevel.Override("System", LogEventLevel.Warning)
                .MinimumLevel.Override("Azure", LogEventLevel.Warning)
                .MinimumLevel.Override("Microsoft.EntityFrameworkCore", LogEventLevel.Warning)
                .MinimumLevel.Override("System.Net.Http.HttpClient", LogEventLevel.Warning)
                .Enrich.FromLogContext()
                .Enrich.WithProperty("Application", "Workslip.Api")
                .Enrich.WithProperty("Environment", context.HostingEnvironment.EnvironmentName)
                .WriteTo.Console();

            if (context.HostingEnvironment.IsDevelopment())
            {
                configuration.WriteTo.Seq("http://localhost:5341");
            }

            if (!string.IsNullOrWhiteSpace(applicationInsightsConnectionString))
            {
                configuration.WriteTo.Logger(ai => ai
                    .Filter.ByExcluding(IsApplicationInsightsNoise)
                    .WriteTo.ApplicationInsights(
                        services.GetRequiredService<TelemetryConfiguration>(),
                        TelemetryConverter.Traces));
            }
        });

        return builder;
    }

    internal static bool IsApplicationInsightsNoise(LogEvent logEvent)
    {
        if (!logEvent.Properties.TryGetValue("SourceContext", out var sourceContextValue))
            return false;

        var sourceContext = sourceContextValue.ToString().Trim('"');
        if (!sourceContext.StartsWith("Microsoft.AspNetCore.DataProtection", StringComparison.Ordinal))
            return false;

        // Ephemeral container keys are expected until a persisted key ring exists.
        // Keep DataProtection errors; drop the repeated startup warnings from traces.
        return logEvent.Level < LogEventLevel.Error;
    }
}
