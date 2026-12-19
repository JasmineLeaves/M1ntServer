namespace MintServer.Database;

public sealed record PlayerPositionCheckpoint(long AccountId, long ExpectedRevision,
    double X, double Y, double Z, string? Map, string? Scene);

public interface IPlayerCheckpointStore
{
    Task<long> QueuePositionCheckpointAsync(PlayerPositionCheckpoint checkpoint);
}