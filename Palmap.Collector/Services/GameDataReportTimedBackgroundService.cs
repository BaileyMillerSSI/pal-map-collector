using Microsoft.Extensions.Options;
using Palmap.Collector.Health;
using Palmap.CollectorApi.Configuration;
using Palmap.CollectorApi.Services;
using Palmap.CollectorApi.Services.Internal;
using Palmap.PalworldApi.Services;

namespace Palmap.Collector.Services;

internal sealed class GameDataReportTimedBackgroundService(
    IPalworldApiServiceFactory palworldApiServiceFactory,
    ICollectorApiService collectorApiService,
    GameDataRefreshSignal refreshSignal,
    IOptionsMonitor<CollectorSettings> collectorSettings,
    IPalworldApiHealthService palworldHealthService,
    ICollectorDelay collectorDelay,
    ILogger<GameDataReportTimedBackgroundService> logger)
    : TimedReporterBackgroundService(
        CollectorSourceSection.World, "game data",
        collectorApiService, collectorSettings, palworldHealthService, collectorDelay, logger)
{
    private long _completedRevision = -1;

    protected override int ReportIntervalMs => Settings.GameDataUpdateIntervalMs;

    internal override async Task ReportOnce(CancellationToken cancellationToken)
    {
        var requestedRevision = Collector.CaptureWorldRevision();
        using var palworldApiService = palworldApiServiceFactory.Create();
        var snapshot = await palworldApiService.WorldActorSnapshot(cancellationToken);
        Collector.ReportGameData(snapshot, requestedRevision);
        _completedRevision = requestedRevision;
        logger.LogDebug("Collected {ActorCount} world actors.", snapshot.ActorData.Count);
    }

    protected override async Task WaitAfterSuccessfulReport(CancellationToken cancellationToken)
    {
        using var waitCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var interval = base.WaitAfterSuccessfulReport(waitCancellation.Token);
        var refresh = refreshSignal
            .WaitForRevisionAfter(_completedRevision, waitCancellation.Token)
            .AsTask();
        await Task.WhenAny(interval, refresh);
        await waitCancellation.CancelAsync();
        try
        {
            await Task.WhenAll(interval, refresh);
        }
        catch (OperationCanceledException) when (waitCancellation.IsCancellationRequested)
        {
            // The other wait completed first, or the reporter is stopping.
        }
    }
}
