using Microsoft.ApplicationInsights.Channel;
using Microsoft.ApplicationInsights.Extensibility;

namespace Workslip.Api.Telemetry;

public sealed class HealthProbeTelemetryProcessor(
    ITelemetryProcessor next,
    IHttpContextAccessor httpContextAccessor) : ITelemetryProcessor
{
    public void Process(ITelemetry item)
    {
        if (HealthProbeTelemetry.ShouldDrop(item, httpContextAccessor.HttpContext))
            return;

        next.Process(item);
    }
}
