namespace Workslip.Api.Configuration;

/// <summary>
/// HTTPS redirection needs a known HTTPS port. Azure Container Apps terminate TLS
/// at ingress and the API listens on HTTP only, so enabling redirection there
/// only produces "Failed to determine the https port for redirect".
/// </summary>
public static class HttpsRedirection
{
    public static bool IsHttpsPortConfigured(
        IConfiguration configuration,
        Func<string, string?>? getEnvironmentVariable = null)
    {
        getEnvironmentVariable ??= Environment.GetEnvironmentVariable;

        if (HasPort(configuration["HTTPS_PORT"])
            || HasPort(configuration["ASPNETCORE_HTTPS_PORT"])
            || HasPort(getEnvironmentVariable("HTTPS_PORT"))
            || HasPort(getEnvironmentVariable("ASPNETCORE_HTTPS_PORT")))
        {
            return true;
        }

        return ContainsHttpsUrl(configuration["ASPNETCORE_URLS"])
            || ContainsHttpsUrl(configuration["urls"])
            || ContainsHttpsUrl(getEnvironmentVariable("ASPNETCORE_URLS"));
    }

    private static bool HasPort(string? value) =>
        int.TryParse(value, out var port) && port is > 0 and <= 65535;

    private static bool ContainsHttpsUrl(string? urls) =>
        !string.IsNullOrWhiteSpace(urls)
        && urls.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(url => url.StartsWith("https://", StringComparison.OrdinalIgnoreCase));
}
