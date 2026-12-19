using System.Diagnostics;
using System.Text.Json;
using MintServer.GameData.Catalogs;
using MintServer.GameData.Loaders;
using MintServer.GameServer.Game.MintServer.State;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;
using MintServer.Util;

namespace MintServer.GameServer.Game.MintServer.Player;

internal sealed class PlayerTeleportService(MintServerPlayerService player) : IPlayerModule
{
    private readonly MintServerPlayerService _player = player;
    private static readonly Logger Logger = new("MintServerTeleport");
    private UnrealVector? _teleportDestination;
    private SceneDefinition? _teleportScene;
    private (uint Index, BitBuffer Data)? _preparedSceneTeleport;
    private NetworkGuid _sceneTeleportController;
    private double _teleportConfirmationRadius = 500;
    private long _teleportStarted;
    private string? _nativeTeleportId;
    private UnrealRotation? _nativeTeleportRotation;
    private bool _nativeTransferExited;
    private bool _nativeLandingCorrected;
    private CurrentPackedMovement? _nativeArrival;
    private (uint Index, BitBuffer Data)? _preparedNativeTransfer;
    private (NetworkGuid Controller, (uint Index, BitBuffer Data) Packet)? _preparedNativeLocation;
    internal UnrealVector? Destination { get => _teleportDestination; set => _teleportDestination = value; }
    internal SceneDefinition? Scene { get => _teleportScene; set => _teleportScene = value; }
    internal (uint Index, BitBuffer Data)? PreparedSceneTeleport { get => _preparedSceneTeleport; set => _preparedSceneTeleport = value; }
    internal NetworkGuid SceneTeleportController { get => _sceneTeleportController; set => _sceneTeleportController = value; }
    internal double ConfirmationRadius { get => _teleportConfirmationRadius; set => _teleportConfirmationRadius = value; }
    internal long TeleportStarted { get => _teleportStarted; set => _teleportStarted = value; }
    internal string? NativeTeleportId { get => _nativeTeleportId; set => _nativeTeleportId = value; }
    internal UnrealRotation? NativeTeleportRotation { get => _nativeTeleportRotation; set => _nativeTeleportRotation = value; }
    internal bool NativeTransferExited { get => _nativeTransferExited; set => _nativeTransferExited = value; }
    internal bool NativeLandingCorrected { get => _nativeLandingCorrected; set => _nativeLandingCorrected = value; }
    internal CurrentPackedMovement? NativeArrival { get => _nativeArrival; set => _nativeArrival = value; }
    internal (uint Index, BitBuffer Data)? PreparedNativeTransfer { get => _preparedNativeTransfer; set => _preparedNativeTransfer = value; }
    internal (NetworkGuid Controller, (uint Index, BitBuffer Data) Packet)? PreparedNativeLocation { get => _preparedNativeLocation; set => _preparedNativeLocation = value; }

    public bool Teleport(NetworkGuid controller, UnrealVector destination, out string result) =>
        RequestTeleport(controller, destination, _player.World.Scene, 500, out result);

    internal bool RequestTeleport(NetworkGuid controller, UnrealVector destination, SceneDefinition? scene,
        double confirmationRadius, out string result, bool native = false, UnrealRotation? rotation = null)
    {
        if (!_player.PossessionAcknowledged || !_player.PawnGuid.Valid ||
            _player.World.ActorObject(_player.PawnGuid).Layout.Get<NetworkGuid>("controller") != controller)
        {
            result = "The player has not acknowledged possession yet.";
            return false;
        }
        if (!WorldCatalog.IsValidPosition(destination))
        {
            result = "Coordinates must be finite and within the world bounds.";
            return false;
        }
        if (!WorldMovement.CanOccupy(scene?.Movement ?? _player.World.Map.Movement, destination))
        {
            result = "Coordinates are invalid or intersect configured server collision.";
            return false;
        }
        if (_teleportDestination != null)
        {
            result = "A teleport is already awaiting client movement confirmation.";
            return false;
        }
        // Build before changing state: an unsupported profile must leave the player untouched.
        var packet = _player.World.PacketProjection.SetLocation(_player.World.Profile, destination, rotation);
        _player.World.Practice.Interrupt();
        if (scene != _player.World.Scene) _player.World.PrepareScene(scene);
        _teleportDestination = destination;
        _teleportScene = scene;
        _teleportConfirmationRadius = confirmationRadius;
        _teleportStarted = Stopwatch.GetTimestamp();
        _player._moveAckPending = false;
        if (native)
        {
            _preparedNativeLocation = (controller, packet);
        }
        else if (scene != _player.World.Scene)
        {
            _preparedSceneTeleport = packet;
            _sceneTeleportController = controller;
        }
        else _player.World.ActorObject(controller).Rpcs.Add(packet);
        result = $"Teleport queued to {destination}; waiting for client movement confirmation.";
        return true;
    }


    internal bool BeginMapTeleport(NetworkGuid controller, MapTeleportDefinition point)
    {
        if (_player.World.Profile.UsesReferenceLayouts || !_player.PawnGuid.Valid || !_player.World.Combat.IsAlive(_player.PawnGuid)) return false;
        var packet = _player.World.PacketProjection.EnterLevelTransfer(_player.World.Profile, point.Level, point.Position,
            point.Rotation, point.Scale, point.Camera);
        var scene = _player.World.Map.Scenes.Values.FirstOrDefault(value => value.Teleports.ContainsKey(point.Id));
        if (!RequestTeleport(controller, point.Position, scene, 2000, out _, native: true, rotation: point.Rotation)) return false;
        // On a networked client, UHTCharacterLevelTransferState (FadeMode=1) handles the loading
        // screen and World Partition streaming but never calls DoPlayerTeleportToLocation locally;
        // the server must move the pawn via ClientSetLocation alongside LevelTransfer.
        _nativeTeleportId = point.Id; _nativeTeleportRotation = point.Rotation; _nativeTransferExited = false; _nativeLandingCorrected = false; _nativeArrival = null;
        _player.World.Actions.BeginLevelTransfer();
        _preparedNativeTransfer = packet;
        Logger.Info($"Map teleport started: {point.Id} -> {point.Position}");
        return true;
    }


    internal NetworkGuid QueuePreparedNativeTransfer()
    {
        if (_preparedNativeTransfer is not { } packet) return default;
        _player.World.Objects[_player.World.Actions.StateManagerGuid].Rpcs.Add(packet);
        _preparedNativeTransfer = null;
        if (_preparedNativeLocation is { } location)
        {
            _player.World.ActorObject(location.Controller).Rpcs.Add(location.Packet);
            _preparedNativeLocation = null;
        }
        return _player.PawnGuid;
    }


    internal void ConfirmLevelTransferExit()
    {
        if (_nativeTeleportId == null || _teleportDestination is not { } destination) return;
        if (ExpireTeleport()) return;
        _nativeTransferExited = true;
        var controller = _player.World.ActorObject(_player.PawnGuid).Layout.Get<NetworkGuid>("controller");
        if (_nativeArrival is { } move && Math.Abs(move.Location.Z - destination.Z) <= 100)
        {
            _player.MovementService.AcceptMoveCore(controller, _player.PawnGuid, move, checkExpiry: true);
        }
        else if (controller.Valid)
        {
            // Streaming is now complete; re-send ClientSetLocation so the pawn lands cleanly on loaded ground
            // (and recovers if it fell underground before World Partition finished streaming).
            _nativeArrival = null;
            _player.World.ActorObject(controller).Rpcs.Add(
                _player.World.PacketProjection.SetLocation(_player.World.Profile, destination, _nativeTeleportRotation));
        }
    }


    public bool TeleportTo(NetworkGuid controller, string id, out string result)
    {
        if (id == "spawn") return Teleport(controller, _player.World.Scene?.Spawn ?? _player.World.Map.Spawn, out result);
        if (_player.World.Map.Teleports.TryGetValue(id, out var position))
            return RequestTeleport(controller, position, null, 500, out result);
        foreach (var scene in _player.World.Map.Scenes.Values)
        {
            if (scene.Teleports.TryGetValue(id, out position))
                return RequestTeleport(controller, position, scene, 500, out result);
        }
        result = $"Teleport '{id}' has no verified coordinates for map '{_player.World.Map.Id}'.";
        return false;
    }


    public bool TravelToScene(NetworkGuid controller, string id, out string result)
    {
        if (id == "world") return RequestTeleport(controller, _player.World.Map.Spawn, null, 500, out result);
        if (_player.World.Map.Scenes.TryGetValue(id, out var scene))
            return RequestTeleport(controller, scene.Spawn, scene, 500, out result);
        result = $"Scene '{id}' has no verified definition in persistent world '{_player.World.Map.Id}'.";
        return false;
    }


    internal NetworkGuid QueuePreparedSceneTeleport()
    {
        if (_preparedSceneTeleport is not { } packet) return default;
        _player.World.ActorObject(_sceneTeleportController).Rpcs.Add(packet);
        _preparedSceneTeleport = null;
        return _sceneTeleportController;
    }


    public bool ExpireTeleport()
    {
        if (_teleportDestination == null) return false;
        var elapsed = Stopwatch.GetElapsedTime(_teleportStarted).TotalSeconds;
        var timeoutSeconds = _nativeTeleportId != null ? 30.0 : 10.0;
        // World Partition streaming typically finishes 2-3s after LevelTransfer starts.
        // Re-apply ClientSetLocation once after streaming settles so a pawn that fell
        // into unloaded terrain/buildings is placed cleanly on top of the loaded floor.
        if (_nativeTeleportId != null && !_nativeLandingCorrected && elapsed >= 2.5 && elapsed < timeoutSeconds)
        {
            _nativeLandingCorrected = true;
            _nativeArrival = null;
            var landingController = _player.World.ActorObject(_player.PawnGuid).Layout.Get<NetworkGuid>("controller");
            if (landingController.Valid)
            {
                _player.World.ActorObject(landingController).Rpcs.Add(
                    _player.World.PacketProjection.SetLocation(_player.World.Profile, _teleportDestination.Value, _nativeTeleportRotation));
                return true;
            }
        }
        if (elapsed < timeoutSeconds) return false;
        if (_nativeTeleportId != null && _nativeArrival is { } arrival)
        {
            // Client already reached the destination even though state-exit RPC was not observed;
            // commit the arrival instead of snapping the player back to the pre-teleport position.
            _nativeTransferExited = true;
            _nativeArrival = null;
            var arrivalController = _player.World.ActorObject(_player.PawnGuid).Layout.Get<NetworkGuid>("controller");
            _player.MovementService.AcceptMoveCore(arrivalController, _player.PawnGuid, arrival, checkExpiry: false);
            if (_teleportDestination == null) return false;
        }
        var native = _nativeTeleportId != null;
        if (native) _player.World.Actions.CancelLevelTransfer();
        _nativeTeleportId = null; _nativeTeleportRotation = null; _nativeArrival = null; _nativeTransferExited = false; _nativeLandingCorrected = false;
        _preparedNativeTransfer = null;
        _preparedNativeLocation = null;
        _teleportDestination = null;
        _teleportScene = null;
        _preparedSceneTeleport = null;
        _player.World.ActivateScene(_player.World.Scene);
        // Every timed-out transfer needs a strict return confirmation, including
        // coordinate teleports; otherwise a late target move becomes an ordinary move.
        var controller = _player.World.ActorObject(_player.PawnGuid).Layout.Get<NetworkGuid>("controller");
        RequestTeleport(controller, _player.World.Actors[_player.PawnGuid].Position, _player.World.Scene, 1, out _);
        Logger.Warn("Teleport was not confirmed within 10 seconds; saved position was not changed.");
        return true;
    }


}
