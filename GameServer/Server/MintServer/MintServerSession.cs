using System.Diagnostics;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Unreal;
using MintServer.NteProtocol.Wire;
using MintServer.GameServer.Game.MintServer;
using MintServer.GameServer.Server.Packet.Send.Movement;
using MintServer.GameServer.Server.Packet.Send.Player;
using MintServer.Util;

namespace MintServer.GameServer.Server.MintServer;

/// <summary>Owns the server-side orchestration between one UDP connection and one game world.</summary>
public sealed class MintServerSession(MintServerConnection connection, MintServerWorld world) : IDisposable
{
    private static readonly Logger Logger = new("MintServerRecords");
    private bool _disposed;
    private bool _queuedActorItems;
    private bool _sentUiUnlocks;
    private bool _trackUiUnlocksOnTick;
    private IReadOnlyList<string> _pendingUiUnlocks = [];
    private long? _lastRecordFailure;
    private int _readyStage;
    private long _readyDue;
    public bool CloseRequested { get; private set; }
    public MintServerConnection Connection { get; } = connection;
    public MintServerWorld World { get; } = world;

    public void Receive(BitReader reader)
    {
        if (!Connection.Receive(this, reader)) return;
        World.Player.RecordUiUnlockNotifications(_pendingUiUnlocks);
        _pendingUiUnlocks = [];
    }

    public void QueueActorItems()
    {
        if (!World.Player.StateGuid.Valid) return;
        // Self-bootstrap already queued the initial state; a late 208 from the
        // client must not replay PlayerProperties/initialization RPCs again.
        if (_readyStage > 0 && _queuedActorItems) return;
        IReadOnlyList<string> notifications = _sentUiUnlocks ? [] : World.Player.UnseenUiUnlocks();
        World.Maps.Initialize();
        World.Mail.Refresh();
        PlayerInitializationSender.QueueActorItems(World, Connection, notifications, reloadExistingCharacters: _queuedActorItems);
        if (!_queuedActorItems && World.Profile == MintServerProtocolProfiles.Client1514)
            Logger.Info($"{World.Profile.ClientVersion} 已收到角色物品请求，库存和 PlayerState 首次初始化已入队。");
        _queuedActorItems = true;
        World.Maps.QueueSync();
        if (notifications.Count == 0) return;

        _sentUiUnlocks = true;
        if (!World.Player.HasPersistentAccount) return;
        _pendingUiUnlocks = notifications;
        _trackUiUnlocksOnTick = true;
    }

    public void Login(string unique, string? requestUrl = null)
    {
        if (!World.Login(unique, Connection.Id.Remote.Address, requestUrl)) return;
        Connection.UniqueId = World.UniqueId ?? unique;
        Connection.SendControl(ControlMessageId.Welcome, writer =>
        {
            writer.String(World.Map.Path);
            writer.String(World.Config.GameName);
            writer.String(World.Config.RedirectUrl);
        });
        if (World.Profile == MintServerProtocolProfiles.Client1514)
            Logger.Info($"{World.Profile.ClientVersion} UDP 登录已接受，已发送 Welcome。");
    }

    public void Join()
    {
        if (Connection.Controller.Valid || Connection.UniqueId == null) return;
        if (!World.Profile.UsesReferenceLayouts) World.Player.DeferReadyFlag = true;
        var spawn = World.Join();
        if (spawn is not { } value) return;

        Connection.Controller = value.Controller;
        Connection.Open(3, value.Controller, World);
        Connection.Open(4, value.Pawn, World);
        Connection.Open(5, value.State, World);
        if (value.Weapon.Valid) Connection.Open(11, value.Weapon, World);
        Connection.Open(6, World.GameState, World);
        Connection.Open(7, World.DataLayers, World);
        World.Player.OpenCharacterChannels(Connection);
        PlayerLifecycleSender.QueueSpawn(World, value);
        if (World.Profile == MintServerProtocolProfiles.Client1514)
            Logger.Info($"{World.Profile.ClientVersion} Join 已处理，已建立角色通道并排队首次接管。");
    }

    public void Tick()
    {
        Connection.DispatchIncomingRpcs(this);
        TickReady();
        World.TickCombat();
        World.Player.ExpireTeleport();
        TickRecords();
        PlayerLifecycleSender.QueuePossessionRetry(World, Connection);
        MovementSender.QueueAcknowledgement(World);
        World.Player.OpenCharacterChannels(Connection);
        var channels = World.Player.FormationReplicationPending
            ? Connection.Channels.Values.OrderBy(channel => channel.Actor == Connection.Controller ? 2
                : channel.Actor == World.Player.StateGuid ? 1 : 0)
            : Connection.Channels.Values.AsEnumerable();
        foreach (var channel in channels)
        {
            var track = _trackUiUnlocksOnTick && channel.Actor == World.Player.StateGuid;
            foreach (var bunch in channel.Tick(World)) Connection.Queue(bunch, track);
        }
        World.Player.CompleteFormationReplication();
        _trackUiUnlocksOnTick = false;
        var nativePawn = World.Player.QueuePreparedNativeTransfer();
        if (nativePawn.Valid)
        {
            var pawnChannel = Connection.Channels.Values.Single(channel => channel.Actor == nativePawn);
            foreach (var bunch in pawnChannel.Tick(World)) Connection.Queue(bunch);
            if (Connection.Controller.Valid)
            {
                var controllerChannel = Connection.Channels.Values.Single(channel => channel.Actor == Connection.Controller);
                foreach (var bunch in controllerChannel.Tick(World)) Connection.Queue(bunch);
            }
        }
        // The ordinary controller channel precedes WorldDataLayers. For a scene
        // transition, publish layer changes before its location RPC on that same channel.
        var sceneController = World.Player.QueuePreparedSceneTeleport();
        if (sceneController.Valid)
        {
            var controllerChannel = Connection.Channels.Values.Single(channel => channel.Actor == sceneController);
            foreach (var bunch in controllerChannel.Tick(World)) Connection.Queue(bunch);
        }
    }

    // fadia-rs P129_READY parity: do not flip server_ready_flag on receipt of
    // ServerSetLockDirectionType. Wait until the client acknowledged possession,
    // the initial bootstrap was queued, its packets drained, then 1.5 s per stage.
    private void TickReady()
    {
        if (_readyStage >= 3) return;
        // fadia-rs join_stage 8 calls run_join_bootstrap itself after possession;
        // do not depend on the client's ServerRequestActorItems(208) here.
        if (!World.Player.PossessionAcknowledged) return;
        if (Connection.HasPendingSends) return;
        var now = Stopwatch.GetTimestamp();
        if (_readyStage == 0)
        {
            if (!_queuedActorItems) QueueActorItems();
            _readyStage = 1;
            _readyDue = now + Stopwatch.Frequency * 3 / 2;
            Logger.Info("P129_READY stage=8 bootstrap queued; waiting 1.5s before PlayerState flag");
            return;
        }
        if (now < _readyDue) return;
        if (_readyStage == 1)
        {
            World.Player.BroadcastReadyFlag(9);
            _readyStage = 2;
            _readyDue = now + Stopwatch.Frequency * 3 / 2;
        }
        else if (_readyStage == 2)
        {
            World.Player.BroadcastReadyFlag(10);
            _readyStage = 3;
        }
    }

    internal bool TickRecords()
    {
        if (_lastRecordFailure is { } last && Stopwatch.GetElapsedTime(last).TotalSeconds < 1) return false;
        try
        {
            World.Player.Activities?.Tick();
            var changed = World.Mail.Tick();
            World.Maps.Tick();
            _lastRecordFailure = null;
            return changed;
        }
        catch (Exception exception) when (exception is Microsoft.Data.Sqlite.SqliteException or System.Data.DBConcurrencyException)
        {
            _lastRecordFailure = Stopwatch.GetTimestamp();
            Logger.Warn($"Player record maintenance was not committed: {exception.Message}");
            return false;
        }
    }

    public void RequestClose() => CloseRequested = true;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        World.Dispose();
    }
}
