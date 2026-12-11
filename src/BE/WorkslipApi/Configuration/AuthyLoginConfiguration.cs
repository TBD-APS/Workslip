using Serilog;
using Workslip.Application.Auth.Authy;
using Workslip.Infrastructure.Auth;

namespace Workslip.Api.Configuration;

/// <summary>
/// Wires "Log ind med Authy" (ADR 0022). Off unless the <c>AuthyLogin</c> section
/// names the registered client, its callback and at least one explicit
/// organization mapping.
/// </summary>
public static class AuthyLoginConfiguration
{
    public static WebApplicationBuilder ConfigureAuthyLogin(this WebApplicationBuilder builder)
    {
        var settings = AuthyLoginSettings.Read(builder.Configuration, builder.Environment.IsDevelopment());
        if (settings.Problem is not null)
        {
            // The optional login stays off; Microsoft and one-time-code login are unaffected.
            Log.Warning("[STARTUP] Authy login is off because its configuration is incomplete: {Problem}", settings.Problem);
        }
        else
        {
            Log.Information(
                "[STARTUP] Authy login is {State}. MappedOrganizations={MappedOrganizations}",
                settings.Enabled ? "on" : "off",
                settings.Organizations.Count);
        }

        builder.Services.AddSingleton(settings);
        builder.Services.AddSingleton<AuthySigningKeys>();
        builder.Services
            .AddHttpClient<AuthyProtocolClient>(AuthyProtocolClient.HttpClientName, client =>
            {
                client.Timeout = TimeSpan.FromSeconds(5);
            })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
        builder.Services.AddTransient<IAuthyTokenValidator>(provider => provider.GetRequiredService<AuthyProtocolClient>());
        builder.Services.AddTransient<IAuthyAccessProbe>(provider => provider.GetRequiredService<AuthyProtocolClient>());
        builder.Services.AddTransient<IAuthyCodeExchange>(provider => provider.GetRequiredService<AuthyProtocolClient>());

        return builder;
    }
}
