using Microsoft.Extensions.Options;
using Palmap.Collector.Health;
using Palmap.CollectorApi.Configuration;
using Palmap.CollectorApi.Services;
using Palmap.PalworldApi.Services;

namespace Palmap.Collector.Services;

internal sealed class PlayerLocationReporterTimedBackgroundService(
    IPalworldApiServiceFactory palworldApiServiceFactory,
    ICollectorApiService collectorApiService,
    IOptionsMonitor<CollectorSettings> collectorSettings,
    IPalworldApiHealthService palworldHealthService,
    ICollectorDelay collectorDelay,
    ILogger<PlayerLocationReporterTimedBackgroundService> logger)
    : TimedReporterBackgroundService(
        CollectorSourceSection.Players, "player locations",
        collectorApiService, collectorSettings, palworldHealthService, collectorDelay, logger)
{
    protected override int ReportIntervalMs => Settings.PlayerLocationUpdateIntervalMs;

    internal override async Task ReportOnce(CancellationToken cancellationToken)
    {
        using var palworldApiService = palworldApiServiceFactory.Create();
        var players = await palworldApiService.PlayerList(cancellationToken);
        Collector.ReportPlayerLocations(players);
        logger.LogDebug("Collected {PlayerCount} player locations.", players.Players.Count);
    }
}
