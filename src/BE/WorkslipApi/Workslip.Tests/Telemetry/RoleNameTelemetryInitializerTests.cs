using Microsoft.ApplicationInsights.DataContracts;
using Workslip.Api.Telemetry;

namespace Workslip.Tests.Telemetry;

public sealed class RoleNameTelemetryInitializerTests
{
    [Fact]
    public void Initialize_StampsRoleNameOnTelemetryRaisedOutsideARequest()
    {
        var telemetry = new TraceTelemetry("started");
        var initializer = new RoleNameTelemetryInitializer("ca-workslip-prod", "replica-1");

        initializer.Initialize(telemetry);

        Assert.Equal("ca-workslip-prod", telemetry.Context.Cloud.RoleName);
        Assert.Equal("replica-1", telemetry.Context.Cloud.RoleInstance);
    }
}
