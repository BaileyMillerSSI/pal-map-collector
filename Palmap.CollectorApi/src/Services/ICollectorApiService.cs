using Palmap.PalworldApi.Models;

namespace Palmap.CollectorApi.Services;

internal interface ICollectorApiService
{
    void ReportPlayerLocations(PlayerListResponse players);
    long CaptureWorldRevision();
    void ReportGameData(WorldActorSnapshotResponse snapshot, long requestedRevision);
    void ReportServerSettings(ServerSettingsResponse settings);
    void ReportFailure(CollectorSourceSection section, CollectorSourceFailure failure);
}

internal enum CollectorSourceSection { Players, World, Server }
internal enum CollectorSourceFailure { Unauthorized, Unavailable }
