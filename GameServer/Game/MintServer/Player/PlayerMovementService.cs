using System.Diagnostics;
using MintServer.GameData.Catalogs;
using MintServer.GameData.Loaders;
using MintServer.GameServer.Game.MintServer.State;
using MintServer.NteProtocol.Wire;
using MintServer.Util;

namespace MintServer.GameServer.Game.MintServer.Player;

internal sealed class PlayerMovementService(MintServerPlayerService player) : IPlayerModule
{
    private readonly MintServerPlayerService _player = player;
    private const float MoveTimestampPeriod = 240F;
    private const double MoveTimestampToleranceSeconds = 1;
    private const int PositionCheckpointSeconds = 5;
    private static readonly Logger Logger = new("MintServerPlayer");
    private CurrentPackedMovement? _lastMove;
    private long _lastPositionSaveAttempt = Stopwatch.GetTimestamp();
    private long? _lastMoveReceivedAt;
    private long? _lastMoveAckSent;
    private bool _moveAckPending;
    internal CurrentPackedMovement? LastMove { get => _lastMove; set => _lastMove = value; }
    internal long LastPositionSaveAttempt { get => _lastPositionSaveAttempt; set => _lastPositionSaveAttempt = value; }
    internal long? LastMoveReceivedAt { get => _lastMoveReceivedAt; set => _lastMoveReceivedAt = value; }
    internal long? LastMoveAckSent { get => _lastMoveAckSent; set => _lastMoveAckSent = value; }
    internal bool MoveAckPending { get => _moveAckPending; set => _moveAckPending = value; }

    internal void AcceptMoveCore(NetworkGuid controller, NetworkGuid actor, CurrentPackedMovement move, bool checkExpiry)
    {
        if (!_player.PossessionAcknowledged || actor != _player.PawnGuid || !_player.World.Combat.IsAlive(actor) ||
            _player.World.ActorObject(actor).Layout.Get<NetworkGuid>("controller") != controller ||
            !float.IsFinite(move.Timestamp) || move.Timestamp <= 0 || !WorldCatalog.IsValidPosition(move.Location))
        {
            return;
        }
        // Incoming RPCs run before the maintenance tick. Enforce the deadline
        // here too so its final move cannot commit an already expired transfer.
        if (checkExpiry && _player.TeleportService.ExpireTeleport()) return;
        if (!_player.World.Movement.TryResolve(move, out move,
            allowUnregisteredStaticBases: _player.World.Map.MovementBases.Count == 0 && !_player.World.Movement.HasBases)) return;
        // The first observed move may already be near the client's 240s reset.
        // Compare elapsed time since the last accepted sample, not since login.
        var now = Stopwatch.GetTimestamp();
        if (_lastMove is { } previous)
        {
            var elapsed = _lastMoveReceivedAt is { } receivedAt
                ? Stopwatch.GetElapsedTime(receivedAt, now).TotalSeconds : 0;
            var delta = (double)move.Timestamp - previous.Timestamp;
            if (delta <= 0)
            {
                delta += MoveTimestampPeriod;
                if (delta <= 0 || delta > elapsed + MoveTimestampToleranceSeconds) return;
            }
            else if (delta > MoveTimestampPeriod / 2 && delta > elapsed + MoveTimestampToleranceSeconds)
                return; // A pre-reset packet cannot jump forward without matching server time.
        }
        if (_player._teleportDestination is { } destination)
        {
            if (_player._preparedSceneTeleport != null || _player._preparedNativeTransfer != null || _player._preparedNativeLocation != null) return;
            var dx = move.Location.X - destination.X;
            var dy = move.Location.Y - destination.Y;
            var dz = move.Location.Z - destination.Z;
            // Old queued moves must not undo the teleport or be acknowledged as accepted.
            if (dx * dx + dy * dy + dz * dz > _player._teleportConfirmationRadius * _player._teleportConfirmationRadius
                || !WorldMovement.CanOccupy(_player._teleportScene?.Movement ?? _player.World.Map.Movement, move.Location)) return;
            if (_player._nativeTeleportId != null && !_player._nativeTransferExited)
            {
                var delta = _player._nativeArrival is { } previousArrival ? move.Timestamp - previousArrival.Timestamp : 1;
                if (delta > 0 && delta < MoveTimestampPeriod / 2 || delta < -MoveTimestampPeriod / 2)
                {
                    // Keep the resolved observation: a platform may move or disappear
                    // while the client is still completing its LevelTransfer state.
                    _player._nativeArrival = move;
                }
                return;
            }
            if (!_player.TrySavePosition(move.Location, _player._teleportScene, _player._nativeTeleportId))
            {
                return;
            }
            _player._teleportDestination = null;
            _player.World.ActivateScene(_player._teleportScene);
            _player._teleportScene = null;
            if (_player._nativeTeleportId is { } completed)
            {
                _player.World.Maps.Arrived(completed);
                _player.World.Actions.CompleteLevelTransfer();
                _player._nativeTeleportId = null; _player._nativeTeleportRotation = null; _player._nativeArrival = null; _player._nativeTransferExited = false; _player._nativeLandingCorrected = false;
            }
            _player.World.Actors[controller].Position = move.Location;
            _player.World.ActorObject(controller).Layout.Set("spawn_location", move.Location);
            Logger.Info($"Teleport confirmed on {_player.World.Map.Id}: {move.Location}");
        }
        else if (!_player.World.Movement.TryValidate(_player.World.MovementDefinition, _player.World.Actors[actor].Position, _lastMove, move, out var error))
        {
            // A correction must be confirmed very close to the last accepted position;
            // the ordinary teleport radius must not create a collision bypass.
            _player.TeleportService.RequestTeleport(controller, _player.World.Actors[actor].Position, _player.World.Scene, 1, out _);
            Logger.Debug(error);
            return;
        }
        _player.World.Actions.ObserveMovementMode(_lastMove?.MovementMode, move.MovementMode);
        // Only accepted samples may be checkpointed; pending teleports never replace this position.
        _player.World.Actors[actor].Position = move.Location;
        _player.World.Actors[actor].Rotation = move.Rotation;
        _lastMoveReceivedAt = now;
        _lastMove = move;
        _moveAckPending = true;
    }


    public void CheckpointPosition(bool force = false)
    {
        if (_player.Data is not { } saved || _lastMove is not { } move)
        {
            return;
        }
        if (saved.PositionMap == _player.World.Map.Path && saved.PositionScene == _player.World.Scene?.Id && saved.Position[0] == move.Location.X &&
            saved.Position[1] == move.Location.Y && saved.Position[2] == move.Location.Z)
        {
            return;
        }
        if (!force && Stopwatch.GetElapsedTime(_lastPositionSaveAttempt).TotalSeconds < PositionCheckpointSeconds)
        {
            return;
        }
        _player.TrySavePosition(move.Location, _player.World.Scene);
        if (force) _player.Persistence?.FlushPositionCheckpoints();
    }


    internal bool TryTakeMoveAcknowledgement(out float timestamp)
    {
        timestamp = default;
        if (!_moveAckPending || _lastMove is not { } move) return false;
        var now = Stopwatch.GetTimestamp();
        // Coalesce responses on the existing reliable channel rather than enqueueing every sample.
        if (_lastMoveAckSent is { } last && Stopwatch.GetElapsedTime(last, now).TotalMilliseconds < 50) return false;
        _lastMoveAckSent = now;
        _moveAckPending = false;
        timestamp = move.Timestamp;
        return true;
    }


}
