using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Workslip.Api.Telemetry;

namespace Workslip.Tests.Telemetry;

public sealed class TelemetryRoleTests
{
    [Fact]
    public void Resolve_PrefersApplicationInsightsRoleName()
    {
        var roleName = TelemetryRole.Resolve(
            Config(("Azure:ApplicationInsights:RoleName", "from-config")),
            new StubEnvironment(Environments.Production),
            key => key switch
            {
                "APPLICATIONINSIGHTS_ROLE_NAME" => "ca-workslip-prod",
                "OTEL_SERVICE_NAME" => "from-otel",
                "CONTAINER_APP_NAME" => "from-container",
                _ => null
            });

        Assert.Equal("ca-workslip-prod", roleName);
    }

    [Fact]
    public void Resolve_FallsBackToProductionContainerAppName()
    {
        var roleName = TelemetryRole.Resolve(
            Config(),
            new StubEnvironment(Environments.Production),
            _ => null);

        Assert.Equal("ca-workslip-prod", roleName);
    }

    [Fact]
    public void Resolve_FallsBackToWorkslipApiOutsideProduction()
    {
        var roleName = TelemetryRole.Resolve(
            Config(),
            new StubEnvironment(Environments.Development),
            _ => null);

        Assert.Equal("workslip-api", roleName);
    }

    [Fact]
    public void Resolve_RejectsUnsafeRoleNames()
    {
        var roleName = TelemetryRole.Resolve(
            Config(),
            new StubEnvironment(Environments.Production),
            key => key == "APPLICATIONINSIGHTS_ROLE_NAME" ? "bad role; drop" : null);

        Assert.Equal("ca-workslip-prod", roleName);
    }

    [Fact]
    public void ResolveInstance_UsesContainerAppReplicaName()
    {
        var instance = TelemetryRole.ResolveInstance(key =>
            key == "CONTAINER_APP_REPLICA_NAME" ? "ca-workslip-prod-abc123" : null);

        Assert.Equal("ca-workslip-prod-abc123", instance);
    }

    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values.ToDictionary(pair => pair.Key, pair => (string?)pair.Value))
            .Build();

    private sealed class StubEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = "Workslip.Api";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
