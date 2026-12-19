namespace Workslip.Api.Telemetry;

/// <summary>
/// Resolves the Application Insights cloud role name. ADR 0020 requires a stable
/// role name per service and environment so a shared workspace can tell Workslip
/// apart from the other products that report to the same resource.
/// </summary>
public static class TelemetryRole
{
    public const string ProductionDefault = "ca-workslip-prod";
    public const string Default = "workslip-api";
    public const string RoleNameConfigurationKey = "Azure:ApplicationInsights:RoleName";

    public static string Resolve(
        IConfiguration configuration,
        IHostEnvironment environment,
        Func<string, string?>? getEnvironmentVariable = null)
    {
        getEnvironmentVariable ??= Environment.GetEnvironmentVariable;

        foreach (var candidate in new[]
                 {
                     getEnvironmentVariable("APPLICATIONINSIGHTS_ROLE_NAME"),
                     getEnvironmentVariable("OTEL_SERVICE_NAME"),
                     configuration[RoleNameConfigurationKey],
                     getEnvironmentVariable("CONTAINER_APP_NAME")
                 })
        {
            if (TryNormalize(candidate, out var roleName))
                return roleName;
        }

        return environment.IsProduction() ? ProductionDefault : Default;
    }

    public static string? ResolveInstance(Func<string, string?>? getEnvironmentVariable = null)
    {
        getEnvironmentVariable ??= Environment.GetEnvironmentVariable;
        return TryNormalize(getEnvironmentVariable("CONTAINER_APP_REPLICA_NAME"), out var instance)
            ? instance
            : null;
    }

    public static bool TryNormalize(string? value, out string roleName)
    {
        roleName = string.Empty;
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var trimmed = value.Trim();
        if (trimmed.Length is 0 or > 128)
            return false;

        foreach (var character in trimmed)
        {
            if (!char.IsAsciiLetterOrDigit(character) && character is not '-' and not '_' and not '.')
                return false;
        }

        roleName = trimmed;
        return true;
    }
}
