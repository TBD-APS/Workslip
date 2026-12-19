using Serilog.Events;
using Serilog.Parsing;
using Workslip.Api.Configuration;

namespace Workslip.Tests.Telemetry;

public sealed class LoggingConfigurationTests
{
    [Fact]
    public void IsApplicationInsightsNoise_DropsDataProtectionWarnings()
    {
        var warning = CreateEvent(
            LogEventLevel.Warning,
            "Microsoft.AspNetCore.DataProtection.KeyManagement.XmlKeyManager");

        Assert.True(LoggingConfiguration.IsApplicationInsightsNoise(warning));
    }

    [Fact]
    public void IsApplicationInsightsNoise_KeepsDataProtectionErrorsAndApplicationLogs()
    {
        var error = CreateEvent(
            LogEventLevel.Error,
            "Microsoft.AspNetCore.DataProtection.KeyManagement.XmlKeyManager");
        var application = CreateEvent(LogEventLevel.Warning, "Workslip.Api.Startup");

        Assert.False(LoggingConfiguration.IsApplicationInsightsNoise(error));
        Assert.False(LoggingConfiguration.IsApplicationInsightsNoise(application));
    }

    private static LogEvent CreateEvent(LogEventLevel level, string sourceContext) =>
        new(
            DateTimeOffset.UtcNow,
            level,
            exception: null,
            new MessageTemplateParser().Parse("message"),
            [new LogEventProperty("SourceContext", new ScalarValue(sourceContext))]);
}
