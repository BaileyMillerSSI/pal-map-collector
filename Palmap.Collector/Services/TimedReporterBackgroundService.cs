using System.Net;
using Microsoft.Extensions.Options;
using Palmap.Collector.Health;
using Palmap.CollectorApi.Configuration;
using Palmap.CollectorApi.Services;

namespace Palmap.Collector.Services;

internal abstract class TimedReporterBackgroundService(
    CollectorSourceSection section,
    string reportDescription,
    ICollectorApiService collector,
    IOptionsMonitor<CollectorSettings> settings,
    IPalworldApiHealthService palworldHealthService,
    ICollectorDelay collectorDelay,
    ILogger logger) : BackgroundService
{
    private int _consecutiveSourceFailures;

    protected ICollectorApiService Collector { get; } = collector;
    protected CollectorSettings Settings => settings.CurrentValue;

    protected abstract int ReportIntervalMs { get; }

    internal abstract Task ReportOnce(CancellationToken cancellationToken);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogDebug("{Service} is starting.", GetType().Name);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await palworldHealthService.WaitUntilHealthy(stoppingToken);
                await ReportOnce(stoppingToken);
                LogSourceRecovery();
                await WaitAfterSuccessfulReport(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                if (exception is HttpRequestException)
                {
                    palworldHealthService.MarkUnhealthy();
                    logger.LogDebug(
                        "Skipped {ReportDescription} after a Palworld REST failure ({ExceptionType}); " +
                        "the shared health gate paused polling.",
                        reportDescription,
                        exception.GetType().Name);
                }
                else
                {
                    LogSourceFailure(exception);
                }

                Collector.ReportFailure(section, ClassifySourceFailure(exception));

                try
                {
                    await collectorDelay.Delay(Settings.FailureRetryIntervalMs, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
            }
        }

        logger.LogDebug("{Service} is stopping.", GetType().Name);
    }

    internal void LogSourceFailure(Exception exception)
    {
        _consecutiveSourceFailures++;
        if (_consecutiveSourceFailures == 1)
        {
            logger.LogWarning(
                "Collecting {ReportDescription} failed ({ExceptionType}); the related snapshot section " +
                "may be stale. The collector will retry; update or restart the collector if this persists.",
                reportDescription,
                exception.GetType().Name);
            return;
        }

        logger.LogDebug(
            "Collecting {ReportDescription} is still failing ({ExceptionType}, attempt {FailureCount}).",
            reportDescription,
            exception.GetType().Name,
            _consecutiveSourceFailures);
    }

    internal void LogSourceRecovery()
    {
        if (_consecutiveSourceFailures == 0)
        {
            return;
        }

        logger.LogInformation(
            "Collecting {ReportDescription} recovered after {FailureCount} failed attempts; " +
            "fresh data is available again.",
            reportDescription,
            _consecutiveSourceFailures);
        _consecutiveSourceFailures = 0;
    }

    internal static CollectorSourceFailure ClassifySourceFailure(Exception exception) =>
        exception is HttpRequestException
        {
            StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
        }
            ? CollectorSourceFailure.Unauthorized
            : CollectorSourceFailure.Unavailable;

    protected virtual Task WaitAfterSuccessfulReport(CancellationToken cancellationToken) =>
        collectorDelay.Delay(ReportIntervalMs, cancellationToken);
}
