using Palmap.CollectorApi.Services;
using Palmap.PalworldApi.Models;

namespace Palmap.UnitTests;

internal sealed class RecordingCollectorApiService : ICollectorApiService
{
    public PlayerListResponse? Players { get; private set; }

    public WorldActorSnapshotResponse? Snapshot { get; private set; }

    public ServerSettingsResponse? Settings { get; private set; }

    public List<(CollectorSourceSection Section, CollectorSourceFailure Failure)> Failures { get; } = [];

    public List<long> ReportedWorldRevisions { get; } = [];

    public TaskCompletionSource SecondWorldReport { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public long WorldRevision { get; set; }

    public void ReportPlayerLocations(PlayerListResponse players) =>
        Players = players;

    public long CaptureWorldRevision() => WorldRevision;

    public void ReportGameData(WorldActorSnapshotResponse snapshot, long requestedRevision)
    {
        Snapshot = snapshot;
        ReportedWorldRevisions.Add(requestedRevision);
        if (ReportedWorldRevisions.Count >= 2)
        {
            SecondWorldReport.TrySetResult();
        }
    }

    public void ReportServerSettings(ServerSettingsResponse settings) =>
        Settings = settings;

    public void ReportFailure(CollectorSourceSection section, CollectorSourceFailure failure) =>
        Failures.Add((section, failure));
}
