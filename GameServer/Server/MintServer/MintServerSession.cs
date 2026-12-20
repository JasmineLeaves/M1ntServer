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
public sealed class MintServerSession : IDisposable
{
    private readonly IReadOnlyCollection<MintServerSession>? peers;
    public MintServerSession(MintServerConnection connection, MintServerWorld world,
        IReadOnlyCollection<MintServerSession>? peers = null)
    {
        Connection = connection;
        World = world;
        this.peers = peers;
        _replicationProjector = new(world, connection);
    }
    private static readonly Logger Logger = new("MintServerRecords");
    private readonly PlayerReplicationProjector _replicationProjector;
    private bool _disposed;
    private bool _queuedActorItems;
    private bool _sentUiUnlocks;
    private bool _trackUiUnlocksOnTick;
    private IReadOnlyList<string> _pendingUiUnlocks = [];
    private long? _lastRecordFailure;
    public bool CloseRequested { get; private set; }
    public MintServerConnection Connection { get; }
    public MintServerWorld World { get; }

    // The live view is owned and enumerated only by the UDP receive thread.
    internal bool IsAccountOnline(long id) => id == global::MintServer.Database.SocialDefaults.GmAccountId || FindOnlinePeer(id) != null;

    internal MintServerSession? FindOnlinePeer(long id) =>
        IsPresent(id) ? this : peers?.FirstOrDefault(peer => peer.IsPresent(id));

    private bool IsPresent(long id) => !_disposed && !CloseRequested && World.Player.StateGuid.Valid && World.AccountId == id;

    public void Receive(BitReader reader)
    {
        if (!Connection.Receive(this, reader)) return;
        World.Player.RecordUiUnlockNotifications(_pendingUiUnlocks);
        _pendingUiUnlocks = [];
    }

    public void QueueActorItems()
    {
        if (!World.Player.StateGuid.Valid) return;
        IReadOnlyList<string> notifications = _sentUiUnlocks ? [] : World.Player.UnseenUiUnlocks();
        World.Maps.Initialize();
        World.Mail.Refresh();
        PlayerInitializationSender.QueueActorItems(World, Connection, notifications, reloadExistingCharacters: _queuedActorItems);
        if (!_queuedActorItems && World.Profile == MintServerProtocolProfiles.Client165)
            Logger.Info($"{World.Profile.ClientVersion} 已收到角色物品请求，库存和 PlayerState 首次初始化已入队。");
        _queuedActorItems = true;
        World.Maps.QueueSync();
        SocialInitializationSender.PublishInitialFriendList(this);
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
        if (World.Profile == MintServerProtocolProfiles.Client165)
            Logger.Info($"{World.Profile.ClientVersion} UDP 登录已接受，已发送 Welcome。");
    }

    public void Join()
    {
        if (Connection.Controller.Valid || Connection.UniqueId == null) return;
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
        if (World.Profile == MintServerProtocolProfiles.Client165)
            Logger.Info($"{World.Profile.ClientVersion} Join 已处理，已建立角色通道并排队首次接管。");
    }

    public void Tick()
    {
        World.PlayerInstance.Tick(TimeSpan.FromMilliseconds(50), Stopwatch.GetTimestamp());
        Connection.DispatchIncomingRpcs(this);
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
        _replicationProjector.Dispose();
        World.Dispose();
    }
}
