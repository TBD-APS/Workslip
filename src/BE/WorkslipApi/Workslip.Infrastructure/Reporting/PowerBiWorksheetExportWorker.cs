using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Workslip.Application.Worksheets;
using Workslip.Application.ModuleAccess;

namespace Workslip.Infrastructure.Reporting;

public sealed class PowerBiWorksheetExportWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<PowerBiExportOptions> options,
    ILogger<PowerBiWorksheetExportWorker> logger) : BackgroundService
{
    private static readonly TimeSpan InitialDelay = TimeSpan.FromMinutes(1);
    private readonly PowerBiExportOptions _options = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            logger.LogInformation("Power BI worksheet export is disabled.");
            return;
        }

        ValidateOptions();

        try
        {
            await Task.Delay(InitialDelay, stoppingToken);
            var interval = TimeSpan.FromMinutes(_options.RefreshIntervalMinutes);
            using var timer = new PeriodicTimer(interval);

            do
            {
                try
                {
                    await ExportAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    logger.LogError(
                        exception,
                        "Power BI worksheet export failed. Next attempt in {RetryInterval}.",
                        interval);
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    internal async Task ExportAsync(CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var scopeResolver = scope.ServiceProvider.GetRequiredService<PowerBiWorksheetExportScopeResolver>();
        var features = scope.ServiceProvider.GetRequiredService<IWorkslipCustomerFeatures>();

        var normalizedEmail = _options.ReaderEmail.Trim().ToLowerInvariant();
        var normalizedEntraObjectId = _options.ReaderEntraObjectId.Trim();
        var organizationId = await scopeResolver.ResolveOrganizationIdAsync(
            normalizedEmail,
            normalizedEntraObjectId,
            cancellationToken);
        if (organizationId is null)
        {
            logger.LogError(
                "Power BI worksheet export requires exactly one Workslip organization for the configured Entra identity.");
            return;
        }

        async Task<bool> AdmittedAsync()
        {
            // A configured reader email is never an Authy customer identity.
            // Resolve its current native Admin/Entra binding around the SDK wait.
            if (await scopeResolver.ResolveOrganizationIdAsync(normalizedEmail, normalizedEntraObjectId, cancellationToken) != organizationId)
                return false;
            var available = await features.ReadAsync(organizationId.Value, cancellationToken);
            return available.IsSuccess && available.Value.PowerBiReporting &&
                await scopeResolver.ResolveOrganizationIdAsync(normalizedEmail, normalizedEntraObjectId, cancellationToken) == organizationId;
        }
        if (!await AdmittedAsync()) return;
        var worksheets = scope.ServiceProvider.GetRequiredService<IWorksheetRepository>();

        var currentMonth = new DateOnly(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1);
        var firstMonth = currentMonth.AddMonths(-(_options.HistoryMonths - 1));
        var entries = new List<MyWorksheetEntryResponse>();

        for (var month = firstMonth; month <= currentMonth; month = month.AddMonths(1))
        {
            if (!await AdmittedAsync()) return;
            var monthEnd = month.AddMonths(1).AddDays(-1);
            entries.AddRange(await worksheets.GetAllWorksheetsAsync(
                organizationId.Value,
                month,
                monthEnd,
                cancellationToken));
        }

        var exportedAtUtc = DateTimeOffset.UtcNow;
        var content = PowerBiWorksheetCsvSerializer.Serialize(entries, exportedAtUtc);
        if (!await AdmittedAsync()) return;
        var storage = scope.ServiceProvider.GetRequiredService<IPowerBiWorksheetExportStorage>();
        await storage.UploadAsync(content, exportedAtUtc, cancellationToken);

        logger.LogInformation(
            "Power BI worksheet export completed. RowCount: {RowCount}; HistoryMonths: {HistoryMonths}.",
            entries.Count,
            _options.HistoryMonths);
    }

    private void ValidateOptions()
    {
        if (string.IsNullOrWhiteSpace(_options.ReaderEmail))
        {
            throw new InvalidOperationException("PowerBiExport:ReaderEmail is required when export is enabled.");
        }

        if (!Guid.TryParse(_options.ReaderEntraObjectId, out var readerObjectId))
        {
            throw new InvalidOperationException(
                "PowerBiExport:ReaderEntraObjectId must be a valid Microsoft Entra object ID when export is enabled.");
        }

        var expectedContainerName = $"powerbi-{readerObjectId:N}"[..20];
        if (!string.Equals(_options.ContainerName, expectedContainerName, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "PowerBiExport:ContainerName does not match the configured Microsoft Entra reader identity.");
        }

        if (_options.HistoryMonths is < 1 or > 120)
        {
            throw new InvalidOperationException("PowerBiExport:HistoryMonths must be between 1 and 120.");
        }

        if (_options.RefreshIntervalMinutes is < 15 or > 1440)
        {
            throw new InvalidOperationException(
                "PowerBiExport:RefreshIntervalMinutes must be between 15 and 1440.");
        }
    }
}
