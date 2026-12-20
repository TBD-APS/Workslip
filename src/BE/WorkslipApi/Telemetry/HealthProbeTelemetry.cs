using Microsoft.ApplicationInsights.Channel;
using Microsoft.ApplicationInsights.DataContracts;

namespace Workslip.Api.Telemetry;

/// <summary>
/// Identifies Container Apps and local liveness/readiness probes so successful
/// probe noise can be kept out of Application Insights. Failed probes stay.
/// </summary>
public static class HealthProbeTelemetry
{
    private static readonly PathString[] ProbePaths =
    [
        "/health",
        "/healthz",
        "/live",
        "/livez",
        "/ready",
        "/readyz"
    ];

    public static bool IsProbePath(PathString path)
    {
        if (!path.HasValue)
            return false;

        var normalized = NormalizeProbePath(path.Value);
        foreach (var probePath in ProbePaths)
        {
            if (string.Equals(normalized, probePath.Value, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static string NormalizeProbePath(string? path)
    {
        if (string.IsNullOrEmpty(path))
            return string.Empty;

        return path.Length > 1 ? path.TrimEnd('/') : path;
    }

    public static bool IsSuccessfulProbeRequest(RequestTelemetry request)
    {
        if (request.Success != true)
            return false;

        if (request.Url is not null && IsProbePath(request.Url.AbsolutePath))
            return true;

        return IsProbeOperationName(request.Name) || IsProbeOperationName(request.Context.Operation.Name);
    }

    public static bool IsProbeOperationName(string? operationName)
    {
        if (string.IsNullOrWhiteSpace(operationName))
            return false;

        var trimmed = operationName.Trim();
        var separator = trimmed.IndexOf(' ');
        var path = separator >= 0 ? trimmed[(separator + 1)..] : trimmed;
        return IsProbePath(path);
    }

    public static bool ShouldDrop(ITelemetry telemetry, HttpContext? httpContext)
    {
        if (telemetry is ExceptionTelemetry)
            return false;

        if (telemetry is RequestTelemetry request)
            return IsSuccessfulProbeRequest(request);

        if (httpContext is null || !IsProbePath(httpContext.Request.Path))
            return false;

        // Drop probe children while the request is in flight and after a healthy
        // response. Failed probe requests themselves are kept above; a 499/5xx
        // during cold start is the useful signal.
        return !httpContext.Response.HasStarted
            || httpContext.Response.StatusCode is >= 200 and < 400;
    }
}
