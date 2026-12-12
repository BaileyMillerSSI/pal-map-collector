using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Palmap.CollectorApi.Configuration;
using Palmap.Protocol;

namespace Palmap.CollectorApi.Services.Internal;

internal sealed class IdleSnapshotPolicy(TimeProvider timeProvider)
{
    private sealed record Baseline(
        int SchemaVersion,
        string CollectorVersion,
        PublicServerDetails Server,
        byte[] DeliveryDigest,
        DateTimeOffset AcceptedAt);

    private Baseline? _accepted;

    public bool ShouldDeliver(SnapshotEnvelopeV1 snapshot, PalmapIngestSettings current)
    {
        if (_accepted is { } baseline &&
            current.SuppressIdleSnapshots &&
            IsCompleteHealthyEmpty(snapshot) &&
            timeProvider.GetUtcNow() < baseline.AcceptedAt.AddMilliseconds(current.IdleSnapshotHeartbeatIntervalMs) &&
            Matches(baseline, snapshot, current))
        {
            return false;
        }

        Reset();
        return true;
    }

    public void MarkAccepted(SnapshotEnvelopeV1 snapshot, PalmapIngestSettings current)
    {
        Reset();
        if (current.SuppressIdleSnapshots && IsCompleteHealthyEmpty(snapshot))
        {
            _accepted = new Baseline(
                snapshot.SchemaVersion,
                snapshot.CollectorVersion,
                snapshot.Snapshot.Server.Data!,
                DeliveryConfigurationDigest(current),
                timeProvider.GetUtcNow());
        }
    }

    private static bool IsCompleteHealthyEmpty(SnapshotEnvelopeV1 snapshot) =>
        IsFreshAndHealthy(snapshot.Snapshot.Players.Status) &&
        snapshot.Snapshot.Players.Data is { Count: 0 } &&
        IsFreshAndHealthy(snapshot.Snapshot.World.Status) &&
        snapshot.Snapshot.World.Data is not null &&
        IsFreshAndHealthy(snapshot.Snapshot.Server.Status) &&
        snapshot.Snapshot.Server.Data is not null;

    private static bool Matches(Baseline baseline, SnapshotEnvelopeV1 snapshot, PalmapIngestSettings current)
    {
        var server = snapshot.Snapshot.Server.Data!;
        var digest = DeliveryConfigurationDigest(current);
        try
        {
            return snapshot.SchemaVersion == baseline.SchemaVersion &&
                snapshot.CollectorVersion == baseline.CollectorVersion &&
                CryptographicOperations.FixedTimeEquals(digest, baseline.DeliveryDigest) &&
                SameServer(server, baseline.Server);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(digest);
        }
    }

    // Record equality covers every scalar and rule, but platform lists need value comparison.
    private static bool SameServer(PublicServerDetails current, PublicServerDetails accepted) =>
        ReferenceEquals(current, accepted) ||
        current.SupportedPlatforms.SequenceEqual(accepted.SupportedPlatforms, StringComparer.Ordinal) &&
        current with { SupportedPlatforms = accepted.SupportedPlatforms } == accepted;

    private static bool IsFreshAndHealthy(SourceStatus status) =>
        status.State == SnapshotSourceState.Healthy && !status.IsStale;

    private static byte[] DeliveryConfigurationDigest(PalmapIngestSettings current)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Append(hash, current.Endpoint);
        Append(hash, current.ClientId);
        Append(hash, current.ClientSecret);
        Append(hash, current.PrivacyKey);
        Span<byte> fixedValues = stackalloc byte[9];
        fixedValues[0] = current.AllowInsecureHttp ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteInt64BigEndian(fixedValues[1..], current.IdleSnapshotHeartbeatIntervalMs);
        hash.AppendData(fixedValues);
        return hash.GetHashAndReset();
    }

    private static void Append(IncrementalHash hash, string? value)
    {
        var bytes = Encoding.UTF8.GetBytes(value ?? string.Empty);
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, bytes.Length);
        hash.AppendData(length);
        try
        {
            hash.AppendData(bytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    private void Reset()
    {
        if (_accepted is not null)
        {
            CryptographicOperations.ZeroMemory(_accepted.DeliveryDigest);
            _accepted = null;
        }
    }
}
