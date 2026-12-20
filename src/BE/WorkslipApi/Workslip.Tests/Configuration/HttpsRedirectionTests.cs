using Microsoft.Extensions.Configuration;
using Workslip.Api.Configuration;

namespace Workslip.Tests.Configuration;

public sealed class HttpsRedirectionTests
{
    [Fact]
    public void IsHttpsPortConfigured_IsFalseWhenTheApiListensOnHttpOnly()
    {
        var configured = HttpsRedirection.IsHttpsPortConfigured(
            Config(("ASPNETCORE_HTTP_PORTS", "5262")),
            _ => null);

        Assert.False(configured);
    }

    [Fact]
    public void IsHttpsPortConfigured_IsTrueWhenAnHttpsPortIsSet()
    {
        var configured = HttpsRedirection.IsHttpsPortConfigured(
            Config(),
            key => key == "ASPNETCORE_HTTPS_PORT" ? "443" : null);

        Assert.True(configured);
    }

    [Fact]
    public void IsHttpsPortConfigured_IsTrueWhenUrlsContainHttps()
    {
        var configured = HttpsRedirection.IsHttpsPortConfigured(
            Config(("ASPNETCORE_URLS", "http://localhost:5262;https://localhost:7262")),
            _ => null);

        Assert.True(configured);
    }

    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values.ToDictionary(pair => pair.Key, pair => (string?)pair.Value))
            .Build();
}
