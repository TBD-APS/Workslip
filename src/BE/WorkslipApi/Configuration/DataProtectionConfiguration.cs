using Microsoft.AspNetCore.DataProtection;

namespace Workslip.Api.Configuration;

public static class DataProtectionConfiguration
{
    public const string KeysPathConfigurationKey = "Workslip:DataProtection:KeysPath";
    public const string ApplicationName = "Workslip";

    public static WebApplicationBuilder ConfigureDataProtection(this WebApplicationBuilder builder)
    {
        var dataProtection = builder.Services.AddDataProtection()
            .SetApplicationName(ApplicationName);

        var keysPath = builder.Configuration[KeysPathConfigurationKey];
        if (string.IsNullOrWhiteSpace(keysPath))
            return builder;

        var directory = Directory.CreateDirectory(keysPath);
        dataProtection.PersistKeysToFileSystem(directory);
        return builder;
    }
}
