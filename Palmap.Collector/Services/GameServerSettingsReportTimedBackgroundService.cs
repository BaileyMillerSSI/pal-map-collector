using Microsoft.Extensions.Options;
using Palmap.Collector.Health;
using Palmap.CollectorApi.Configuration;
using Palmap.CollectorApi.Services;
using Palmap.PalworldApi.Services;

namespace Palmap.Collector.Services;

internal sealed class GameServerSettingsReportTimedBackgroundService(
    IPalworldApiServiceFactory palworldApiServiceFactory,
    ICollectorApiService collectorApiService,
    IOptionsMonitor<CollectorSettings> collectorSettings,
    IPalworldApiHealthService palworldHealthService,
    ICollectorDelay collectorDelay,
    ILogger<GameServerSettingsReportTimedBackgroundService> logger)
    : TimedReporterBackgroundService(
        CollectorSourceSection.Server, "server settings",
        collectorApiService, collectorSettings, palworldHealthService, collectorDelay, logger)
{
    protected override int ReportIntervalMs => Settings.ServerSettingsUpdateIntervalMs;

    internal override async Task ReportOnce(CancellationToken cancellationToken)
    {
        using var palworldApiService = palworldApiServiceFactory.Create();
        var settings = await palworldApiService.ServerSettings(cancellationToken);
        Collector.ReportServerSettings(settings);
        logger.LogDebug("Collected server settings.");
    }
}
