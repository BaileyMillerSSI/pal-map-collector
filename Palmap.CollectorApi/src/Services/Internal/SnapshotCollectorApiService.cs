using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Palmap.CollectorApi.Configuration;
using Palmap.PalworldApi.Models;
using Palmap.Protocol;

namespace Palmap.CollectorApi.Services.Internal;

internal sealed class SnapshotCollectorApiService(
    SnapshotSanitizer sanitizer,
    LatestSnapshotQueue queue,
    GameDataRefreshSignal gameDataRefreshSignal,
    IOptionsMonitor<CollectorSettings> collectorSettings,
    TimeProvider timeProvider,
    ILogger<SnapshotCollectorApiService> logger) : ICollectorApiService
{
    private static readonly string CollectorVersion =
        typeof(SnapshotCollectorApiService).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";
    private readonly object _gate = new();
    private readonly Guid _collectorEpoch = Guid.NewGuid();
    private readonly SourceSlot _playersSlot = new("players");
    private readonly SourceSlot _worldSlot = new("world");
    private readonly SourceSlot _serverSlot = new("server");
    private readonly HashSet<string> _stageRefreshPending = [];
    private IReadOnlyList<SanitizedPlayer>? _players;
    private SanitizedWorld? _world;
    private PublicServerDetails? _server;
    private long _stageRevision;
    private long _sequence;

    public void ReportPlayerLocations(PlayerListResponse players) =>
        Update(_playersSlot, () =>
        {
            var nextPlayers = sanitizer.Players(players);
            var previous = _players?.ToDictionary(player => player.Id, StringComparer.Ordinal);
            var threshold = collectorSettings.CurrentValue.StageRefreshDistance;
            var thresholdSquared = (double)threshold * threshold;
            var refreshWorld = false;
            foreach (var player in nextPlayers)
            {
                if (previous is null || !previous.TryGetValue(player.Id, out var oldPlayer) ||
                    Math.Pow(player.X - oldPlayer.X, 2) + Math.Pow(player.Y - oldPlayer.Y, 2) >= thresholdSquared)
                {
                    refreshWorld |= _stageRefreshPending.Add(player.Id);
                }
            }

            _stageRefreshPending.IntersectWith(nextPlayers.Select(player => player.Id));
            if (refreshWorld)
            {
                gameDataRefreshSignal.Request(++_stageRevision);
            }

            _players = nextPlayers;
        });

    public long CaptureWorldRevision()
    {
        lock (_gate)
        {
            return _stageRevision;
        }
    }

    public void ReportGameData(WorldActorSnapshotResponse snapshot, long requestedRevision) =>
        Update(_worldSlot, () =>
        {
            _world = sanitizer.World(snapshot);
            if (requestedRevision == _stageRevision)
            {
                _stageRefreshPending.Clear();
            }
        });

    public void ReportServerSettings(ServerSettingsResponse settings) =>
        Update(_serverSlot, () => _server = sanitizer.Server(settings));

    public void ReportFailure(CollectorSourceSection section, CollectorSourceFailure failure)
    {
        var slot = section switch
        {
            CollectorSourceSection.Players => _playersSlot,
            CollectorSourceSection.World => _worldSlot,
            CollectorSourceSection.Server => _serverSlot,
            _ => throw new ArgumentOutOfRangeException(nameof(section), section, null)
        };
        var state = failure == CollectorSourceFailure.Unauthorized
            ? SnapshotSourceState.Unauthorized
            : SnapshotSourceState.Unavailable;
        lock (_gate)
        {
            var now = timeProvider.GetUtcNow();
            slot.Fail(now, state);
            Publish(now);
        }
    }

    private void Update(SourceSlot slot, Action update)
    {
        lock (_gate)
        {
            try
            {
                update();
                slot.Succeed(timeProvider.GetUtcNow());
                if (slot.Invalid)
                {
                    slot.Invalid = false;
                    logger.LogInformation(
                        "The {Section} source data recovered; fresh sanitized data is available again.",
                        slot.Name);
                }
            }
            catch (Exception exception) when (exception is InvalidDataException or ArgumentException or OverflowException)
            {
                slot.Fail(timeProvider.GetUtcNow(), SnapshotSourceState.Unavailable);
                if (!slot.Invalid)
                {
                    slot.Invalid = true;
                    logger.LogWarning(
                        "Rejected invalid {Section} source data ({ExceptionType}); the related snapshot section " +
                        "may be stale. The collector will retry; update Palworld or the collector if this persists.",
                        slot.Name,
                        exception.GetType().Name);
                }
                else
                {
                    logger.LogDebug(
                        "Still rejecting invalid {Section} source data ({ExceptionType}); retained the last sanitized value.",
                        slot.Name,
                        exception.GetType().Name);
                }
            }

            Publish(timeProvider.GetUtcNow());
        }
    }

    private void Publish(DateTimeOffset now)
    {
        var composition = sanitizer.Compose(_players, _world, _stageRefreshPending);
        var envelope = new SnapshotEnvelopeV1(
            SnapshotSchemaVersions.V1,
            CollectorVersion,
            now,
            _collectorEpoch,
            _sequence++,
            new LiveSnapshotV1(
                new(_playersSlot.Status, composition.Players),
                new(_worldSlot.Status, composition.World),
                new(_serverSlot.Status, _server)));

        SnapshotContractV1.Validate(envelope);
        // Enqueue under the same lock so a slower reporter cannot overwrite a newer sequence.
        queue.Publish(envelope);
    }

    private sealed class SourceSlot(string name)
    {
        public string Name { get; } = name;
        public bool Invalid { get; set; }
        public SourceStatus Status { get; private set; } = new(SnapshotSourceState.Pending, false, null, null);

        public void Succeed(DateTimeOffset now) =>
            Status = new(SnapshotSourceState.Healthy, false, now, now);

        public void Fail(DateTimeOffset now, SnapshotSourceState state) =>
            Status = new(state, Status.LastSuccessfulAt.HasValue, now, Status.LastSuccessfulAt);
    }
}
