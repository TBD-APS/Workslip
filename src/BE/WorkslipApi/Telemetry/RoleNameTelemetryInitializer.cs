using Microsoft.ApplicationInsights.Channel;
using Microsoft.ApplicationInsights.Extensibility;

namespace Workslip.Api.Telemetry;

/// <summary>
/// Stamps every telemetry item, including startup traces that have no HTTP context.
/// </summary>
public sealed class RoleNameTelemetryInitializer(string roleName, string? roleInstance) : ITelemetryInitializer
{
    public void Initialize(ITelemetry telemetry)
    {
        telemetry.Context.Cloud.RoleName = roleName;
        if (!string.IsNullOrWhiteSpace(roleInstance))
            telemetry.Context.Cloud.RoleInstance = roleInstance;
    }
}
