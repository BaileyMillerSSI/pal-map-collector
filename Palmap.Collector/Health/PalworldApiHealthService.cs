using Microsoft.Extensions.Options;
using Palmap.Collector.Services;
using Palmap.CollectorApi.Configuration;
using Palmap.PalworldApi.Services;

namespace Palmap.Collector.Health;

internal sealed class PalworldApiHealthService(
    IPalworldApiServiceFactory palworldApiServiceFactory,
    IOptionsMonitor<CollectorSettings> collectorSettings,
    ICollectorDelay collectorDelay,
    TimeProvider timeProvider,
    ILogger<PalworldApiHealthService> logger) : IPalworldApiHealthService, IDisposable
{
    private readonly SemaphoreSlim _probeLock = new(1, 1);
    private Probe? _lastProbe;

    private sealed record Probe(bool Healthy, long Timestamp);

    public async Task<bool> IsHealthy(CancellationToken cancellationToken = default)
    {
        if (CachedHealth() is { } cached)
        {
            return cached;
        }

        await _probeLock.WaitAsync(cancellationToken);

        try
        {
            if (CachedHealth() is { } refreshed)
            {
                return refreshed;
            }

            using var palworldApiService = palworldApiServiceFactory.Create();
            var isHealthy = await palworldApiService.Ping(cancellationToken);
            SetState(isHealthy);
            return isHealthy;
        }
        finally
        {
            _probeLock.Release();
        }
    }

    public async Task WaitUntilHealthy(CancellationToken cancellationToken = default)
    {
        while (!await IsHealthy(cancellationToken))
        {
            await collectorDelay.Delay(
                collectorSettings.CurrentValue.FailureRetryIntervalMs,
                cancellationToken);
        }
    }

    public void MarkUnhealthy() => SetState(false);

    public void Dispose() => _probeLock.Dispose();

    private bool? CachedHealth()
    {
        var probe = Volatile.Read(ref _lastProbe);
        var cacheDuration = TimeSpan.FromMilliseconds(collectorSettings.CurrentValue.PalworldHealthCacheDurationMs);
        return probe is not null && timeProvider.GetElapsedTime(probe.Timestamp) < cacheDuration
            ? probe.Healthy
            : null;
    }

    private void SetState(bool healthy)
    {
        var previous = Interlocked.Exchange(ref _lastProbe, new Probe(healthy, timeProvider.GetTimestamp()));
        if (previous?.Healthy == healthy)
        {
            return;
        }

        if (!healthy)
        {
            logger.LogWarning(
                "Palworld REST API became unavailable; polling is paused and snapshots retain the last known data. " +
                "Check that Palworld is running and the REST credentials are correct; the collector will retry.");
        }
        else if (previous is null)
        {
            logger.LogDebug("Palworld REST API is available.");
        }
        else
        {
            logger.LogInformation("Palworld REST API recovered; polling resumed and fresh data is available again.");
        }
    }
}
