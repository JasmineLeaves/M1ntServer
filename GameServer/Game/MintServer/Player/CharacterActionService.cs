using System.Collections.ObjectModel;
using System.Diagnostics;
using MintServer.GameData.Catalogs;
using MintServer.GameData.Loaders;
using MintServer.GameServer.Game.MintServer.State;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;
using MintServer.Util;

namespace MintServer.GameServer.Game.MintServer.Player;

public sealed class AbilityExecution(uint handle, CurrentPredictionKey predictionKey, AbilityActionDefinition action, bool inputPressed)
{
    public uint Handle { get; } = handle;
    public CurrentPredictionKey PredictionKey { get; } = predictionKey;
    public AbilityActionKind Kind { get; } = action.Kind;
    public string Section { get; internal set; } = action.DefaultSection;
    public bool InputPressed { get; internal set; } = inputPressed;
    public AbilityEventData? EventData { get; internal set; }
    public float LastSectionTime { get; internal set; }
    public byte? LastEvent { get; internal set; }
    internal HashSet<string> AppliedOwnerEvents { get; } = new(StringComparer.Ordinal);
}

/// <summary>Session action state; only the world's receive thread may mutate it.</summary>
public sealed class CharacterActionService(MintServerWorld world)
{
    public const uint GaitNone = 0U;
    public const uint GaitWalking = 1U;
    public const uint GaitRunning = 2U;
    public const uint GaitSpriting = 3U;
    private static readonly Logger Logger = new("MintServerActions");
    private readonly Dictionary<uint, AbilityDefinition> _abilities = [];
    private readonly Dictionary<uint, AbilityExecution> _active = [];
    private readonly Dictionary<uint, (AbilityEventData Data, long Received)> _pendingData = [];
    private readonly Dictionary<CharacterState, float> _stateTimes = [];
    private readonly Dictionary<CharacterState, CurrentPredictionKey> _statePredictions = [];
    private readonly HashSet<CharacterState> _states = [];
    private readonly HashSet<(uint Handle, short Key)> _completed = [];
    private readonly Queue<(uint Handle, short Key)> _completionOrder = [];
    private readonly Dictionary<string, (uint Gait, int Priority, int Order)> _gaitHoldRequests = new(StringComparer.Ordinal);
    private uint _gait = GaitRunning;
    private uint _desiredGait = GaitRunning;
    private int _gaitHoldOrder;
    private NetworkGuid _abilitySystem;
    private NetworkGuid _stateManager;
    private short _latestPredictionKey;
    private readonly HashSet<uint> _reportedRejectedHandles = [];
    private int _reportedOwnershipDrops;
    private int _reportedRejectedStates;

    public IReadOnlyDictionary<uint, AbilityExecution> ActiveAbilities => new ReadOnlyDictionary<uint, AbilityExecution>(_active);
    public NetworkGuid AbilitySystemGuid => _abilitySystem;
    public NetworkGuid StateManagerGuid => _stateManager;
    public long ExecutionsStarted { get; private set; }
    public uint Gait => _gait;
    public uint DesiredGait => _desiredGait;
    public bool IsInState(CharacterState state) => _states.Contains(state)
        || state == CharacterState.UseAbilities && _active.Count != 0;

    internal void Initialize(NetworkGuid abilitySystem, NetworkGuid stateManager, IReadOnlyList<AbilityDefinition> abilities)
    {
        _abilitySystem = abilitySystem;
        _stateManager = stateManager;
        _abilities.Clear();
        for (var i = 0; i < abilities.Count; i++) _abilities.Add((uint)(10000 + i), abilities[i]);
        _active.Clear();
        _pendingData.Clear();
        _states.Clear();
        _stateTimes.Clear();
        _statePredictions.Clear();
        _completed.Clear();
        _completionOrder.Clear();
        _latestPredictionKey = 0;
        _reportedRejectedHandles.Clear();
        _reportedOwnershipDrops = 0;
        _reportedRejectedStates = 0;
        ExecutionsStarted = 0;
        var pawn = world.Player.PawnGuid;
        var playerState = world.Player.StateGuid.Valid ? world.ActorObject(world.Player.StateGuid).Layout : null;
        var strength = playerState != null && playerState.Fields.Any(field => field.Name == "strength_current")
            ? playerState.Get<float>("strength_current") : 100F;
        if (pawn.Valid && !world.Combat.Contains(pawn))
        {
            var layout = world.Objects[abilitySystem].Layout;
            var stats = world.Objects[world.Objects[pawn].Children.First(guid =>
                world.Objects[guid].Layout.Name == "HTAttributeSet")].Layout;
            if (!world.Profile.UsesReferenceLayouts && world.Player.CharacterKey is { Length: > 0 } characterKey
                && world.Assets.Characters.ContainsKey(characterKey))
            {
                var charAttributes = world.Player.GetCharacterAttributes(characterKey);
                var charLevel = world.Player.Data?.Characters.SingleOrDefault(row => row.Key == characterKey)?.Level ?? 1U;
                world.Combat.Register(pawn, charAttributes, charLevel,
                    layout.Get<float>("hp_current"), layout.Get<float>("charge_current"), strength,
                    layout, stats, playerState);
            }
            else
            {
                world.Combat.Register(pawn, new Dictionary<string, double>
                {
                    ["Health"] = layout.Get<float>("hp_current"), ["HealthMax"] = layout.Get<float>("max_hp"),
                    ["Attack"] = layout.Get<float>("atk"), ["Charge"] = layout.Get<float>("charge_current"),
                    ["Strength"] = strength,
                    ["Defense"] = ReadStat(stats, "DefBase.CurrentValue", "def_cur"),
                    ["CritChance"] = ReadStat(stats, "CritBase.CurrentValue", "crit_cur"),
                    ["CritDamage"] = ReadStat(stats, "CritDamageBase.CurrentValue", "crit_damage_cur"),
                    ["ChargeMax"] = ReadStat(stats, "ChargeMax.CurrentValue", "charge_max_cur"),
                    ["Shield"] = 0
                }, layout, stats, playerState);
            }
        }
        else if (pawn.Valid)
        {
            world.Combat.SyncPlayerState(pawn, playerState, strength);
        }
        ApplySavedAwakeningEffects(world.Player.CharacterKey);
    }

    internal void RefreshAwakeningEffects(string characterKey) => ApplySavedAwakeningEffects(characterKey);

    private void ApplySavedAwakeningEffects(string characterKey)
    {
        if (!world.Combat.Contains(world.Player.PawnGuid) || world.Player.Data?.Characters.SingleOrDefault(row => row.Key == characterKey) is not { } saved
            || !world.Assets.Characters.TryGetValue(characterKey, out var character)
            || !world.Assets.Cultivation.Characters.TryGetValue(character.CharacterId, out var definition)) return;

        foreach (var selected in saved.AwakenEffects)
        {
            if (!definition.AwakenEffects.TryGetValue(selected, out var awaken)) continue;
            foreach (var effectId in awaken.BuffEffects)
            {
                if (world.Combat.Effects(world.Player.PawnGuid).Any(effect =>
                    string.Equals(effect.Definition, effectId, StringComparison.OrdinalIgnoreCase))) continue;
                // Unsupported/conditional effects remain fail-closed at the loader;
                // a runtime application failure therefore leaves the saved choice intact
                // while avoiding a duplicate stack on reconnect or cultivation refresh.
                world.Combat.TryApplyEffect(world.Player.PawnGuid, world.Player.PawnGuid, effectId, out _);
            }
        }
    }

    private static float ReadStat(ReplicatedLayout layout, string nativeName, string referenceName) =>
        layout.Fields.Any(field => field.Name == nativeName) ? layout.Get<float>(nativeName)
        : layout.Fields.Any(field => field.Name == referenceName) ? layout.Get<float>(referenceName) : 0;

    public bool Owns(NetworkGuid controller, NetworkGuid actor, NetworkGuid target, bool ability)
    {
        var player = world.Player;
        return player.PossessionAcknowledged && actor == player.PawnGuid && actor.Valid
            && target == (ability ? _abilitySystem : _stateManager) && target.Valid
            && world.ActorObject(actor).Layout.Get<NetworkGuid>("controller") == controller;
    }

    public bool OwnsPawn(NetworkGuid controller, NetworkGuid actor, NetworkGuid target)
    {
        var player = world.Player;
        return player.PossessionAcknowledged && actor == player.PawnGuid && actor.Valid
            && (target == world.Actors[actor].Archetype || target == actor)
            && world.ActorObject(actor).Layout.Get<NetworkGuid>("controller") == controller;
    }

    private bool CanAct => world.Combat.IsAlive(world.Player.PawnGuid)
        && !IsInState(CharacterState.Dead) && !IsInState(CharacterState.HitStun);

    internal void ReportDroppedRpc(MintServerRpc rpc, NetworkGuid controller, NetworkGuid actor, NetworkGuid target, bool pawn)
    {
        if (_reportedOwnershipDrops >= 32) return;
        _reportedOwnershipDrops++;
        var player = world.Player;
        var expectedTarget = pawn ? (actor.Valid && world.Actors.TryGetValue(actor, out var actorState) ? actorState.Archetype : default)
            : rpc is MintServerRpc.SendEnterStateRequestToServer or MintServerRpc.SendBreakStateRequestToServer ? _stateManager : _abilitySystem;
        Logger.Warn($"Dropped {rpc}: possessed={player.PossessionAcknowledged}, actor={actor.Value}/{player.PawnGuid.Value}, target={target.Value}/{expectedTarget.Value}, controller={controller.Value}.");
    }

    public bool ChangeState(CharacterStateRequest request, bool enter, bool alreadyApplied)
    {
        var valid = request.State is > CharacterState.Invalid and <= CharacterState.InCableCar
            && request.State is not (CharacterState.Dead or CharacterState.HitStun)
            && request.Requester <= CharacterState.InCableCar && !request.PredictionKey.IsServerInitiated
            && (request.Time == 0 || !_stateTimes.TryGetValue(request.State, out var previous) || request.Time >= previous);
        if (enter) valid &= CanAct;
        if (!valid && _reportedRejectedStates < 32)
        {
            _reportedRejectedStates++;
            Logger.Warn($"Rejected {(enter ? "enter" : "break")} state {request.State} (requester={request.Requester}, time={request.Time}, serverKey={request.PredictionKey.IsServerInitiated}, canAct={CanAct}, alreadyApplied={alreadyApplied}).");
        }
        if (valid)
        {
            if (request.Time != 0) _stateTimes[request.State] = request.Time;
            if (enter)
            {
                _states.Add(request.State);
                _statePredictions[request.State] = request.PredictionKey;
            }
            else
            {
                if (request.State != CharacterState.LevelTransfer || !world.Player.AwaitingMapTransfer) _states.Remove(request.State);
                _statePredictions.Remove(request.State);
                if (request.State == CharacterState.UseAbilities) EndAll(cancelled: true);
            }
        }
        // Already-applied predicted changes need no successful echo. A failure must roll them back.
        if (!alreadyApplied || !valid)
            world.Objects[_stateManager].Rpcs.Add(world.PacketProjection.CharacterActionState(world.Profile, request, enter, valid));
        if (valid && !enter && request.State == CharacterState.LevelTransfer)
            world.Player.ConfirmLevelTransferExit();
        return valid;
    }

    internal void BeginLevelTransfer()
    {
        EndAll(cancelled: true);
        _states.Add(CharacterState.LevelTransfer);
    }
    internal void CompleteLevelTransfer() => _states.Remove(CharacterState.LevelTransfer);
    internal void CancelLevelTransfer()
    {
        _states.Remove(CharacterState.LevelTransfer);
        world.Objects[_stateManager].Rpcs.Add(world.PacketProjection.CancelLevelTransfer(world.Profile));
    }

    public bool Activate(uint handle, bool inputPressed, CurrentPredictionKey key, BitBuffer? eventData = null)
    {
        if (_active.TryGetValue(handle, out var existing) && existing.PredictionKey == key)
        {
            QueueActivation(handle, key, true, eventData);
            return true;
        }
        string? rejectReason = null;
        if (!CanAct) rejectReason = "character cannot act (dead or hit-stun)";
        else if (!key.IsValid || key.IsServerInitiated) rejectReason = $"invalid prediction key ({key.Current}, server={key.IsServerInitiated})";
        else if (!IsRecentKey(key.Current)) rejectReason = $"stale prediction key {key.Current} (latest={_latestPredictionKey})";
        else if (_completed.Contains((handle, key.Current))) rejectReason = $"replayed completed prediction key {key.Current}";
        else if (!_abilities.TryGetValue(handle, out var definition)) rejectReason = "unknown ability handle";
        else if (definition.Action == null) rejectReason = $"ability {definition.Name} has no active action definition";
        else if (IsInState(CharacterState.Dialogue) || IsInState(CharacterState.Sequence)
            || IsInState(CharacterState.Driving) || IsInState(CharacterState.LevelTransfer))
            rejectReason = "blocked by modal character state";
        else if (!world.Combat.CanActivate(world.Player.PawnGuid, definition))
            rejectReason = $"combat requirements not met for {definition.Name} (cooldown, blocked tag or resource)";
        else if (!world.Practice.CanCommit(world.Player.PawnGuid, definition))
            rejectReason = $"practice cooldown active for {definition.Name}";

        var accepted = rejectReason == null;
        if (accepted)
        {
            // Recover from a missed ServerEndAbility when a strictly newer valid prediction key arrives.
            if (existing != null) End(handle, existing.PredictionKey);
            world.Combat.CommitKnownAbilityValues(world.Player.PawnGuid, _abilities[handle]);
            accepted = CanAct;
            if (!accepted) rejectReason = "character became unable to act after committing ability values";
        }
        if (accepted)
        {
            var action = _abilities[handle].Action!;
            var execution = new AbilityExecution(handle, key, action, inputPressed);
            if (_pendingData.Remove(handle, out var pending) && Stopwatch.GetElapsedTime(pending.Received).TotalSeconds <= 5)
            {
                execution.EventData = pending.Data;
                execution.Section = ResolveSection(action, pending.Data.Section)!;
            }
            _active.Add(handle, execution);
            world.Practice.Commit(world.Player.PawnGuid, _abilities[handle], handle, key.Current);
            _latestPredictionKey = key.Current;
            ExecutionsStarted++;
            Logger.Debug($"Ability {handle} ({_abilities[handle].Name}) accepted for {world.Player.CharacterKey}, key={key.Current}, pressed={inputPressed}.");
        }
        else
        {
            _pendingData.Remove(handle);
            if (_reportedRejectedHandles.Count < 32 && _reportedRejectedHandles.Add(handle))
                Logger.Warn($"Ability {handle} rejected for {world.Player.CharacterKey}: {rejectReason}.");
        }
        QueueActivation(handle, key, accepted, accepted ? eventData : null);
        return accepted;
    }

    public bool SetEventData(uint handle, AbilityEventData data, float? sectionTime = null)
    {
        if (!CanAct || !_abilities.TryGetValue(handle, out var definition) || definition.Action is not { } action
            || ResolveSection(action, data.Section) is not { } section) return false;
        if (data.SelectedActor.Valid && !world.Actors.ContainsKey(data.SelectedActor))
            data = data with { SelectedActor = default };
        if (_active.TryGetValue(handle, out var execution))
        {
            if (execution.EventData is { } previous && data.TriggerTime < previous.TriggerTime
                || sectionTime is { } time && (!float.IsFinite(time) || time < execution.LastSectionTime)) return false;
            execution.EventData = data;
            execution.Section = section;
            if (sectionTime is { } nextTime) execution.LastSectionTime = nextTime;
            return true;
        }
        if (sectionTime != null) return false;
        // HTServerTryActivateAbilityWithData may precede the reliable activation RPC.
        if (_pendingData.TryGetValue(handle, out var previousData) && data.TriggerTime < previousData.Data.TriggerTime) return false;
        _pendingData[handle] = (data, Stopwatch.GetTimestamp());
        return true;
    }

    public bool SetInput(uint handle, bool pressed)
    {
        if (!_active.TryGetValue(handle, out var execution)) return false;
        execution.InputPressed = pressed;
        return true;
    }

    public bool ReplicatedEvent(uint handle, byte eventType, CurrentPredictionKey original, CurrentPredictionKey current)
    {
        if (!_active.TryGetValue(handle, out var execution) || execution.PredictionKey != original
            || !current.IsValid || current.IsServerInitiated || eventType > 11) return false;
        execution.LastEvent = eventType;
        if (eventType == 2) execution.InputPressed = true;
        else if (eventType == 3) execution.InputPressed = false;
        else if (eventType == 1) return End(handle, original);
        return true;
    }

    public bool End(uint handle, CurrentPredictionKey key, bool cancelled = false)
    {
        if (!_active.TryGetValue(handle, out var execution) || execution.PredictionKey != key) return false;
        if (cancelled) world.Practice.Cancel(world.Player.PawnGuid, handle, key.Current);
        world.Combat.EndAbility(world.Player.PawnGuid, _abilities[handle]);
        _active.Remove(handle);
        _pendingData.Remove(handle);
        var completed = (handle, key.Current);
        _completed.Add(completed);
        _completionOrder.Enqueue(completed);
        while (_completionOrder.Count > 256) _completed.Remove(_completionOrder.Dequeue());
        if (_active.Count == 0) _states.Remove(CharacterState.UseAbilities);
        return true;
    }

    private void EndAll(bool cancelled = false, bool notifyClient = false)
    {
        foreach (var execution in _active.Values.ToArray())
        {
            if (notifyClient && _abilitySystem.Valid && world.Objects.ContainsKey(_abilitySystem))
                world.Objects[_abilitySystem].Rpcs.Add(world.PacketProjection.CharacterActionEndOrCancel(
                    world.Profile, execution.Handle, execution.PredictionKey, cancelled));
            End(execution.Handle, execution.PredictionKey, cancelled);
        }
        _pendingData.Clear();
    }

    internal void ObserveMovementMode(byte? previous, byte current)
    {
        // Movement mode alone can miss a landing when the client uses a custom/flying
        // mode or sends no accepted Falling sample. An accepted Walking sample plus a
        // server-tracked airborne state is sufficient to confirm that the state is stale.
        if (current != 1) return;

        var airborneStates = _states.Where(state => state is CharacterState.Falling or CharacterState.Flying
            or CharacterState.Jumping or CharacterState.Gliding or CharacterState.GlideLaunch
            or CharacterState.Surmount).ToArray();
        var recoverUseAbilities = _active.Count != 0 || _states.Contains(CharacterState.UseAbilities);
        var landedFromFalling = previous == 3;
        if (airborneStates.Length == 0 && !(landedFromFalling && recoverUseAbilities)) return;

        EndAll(cancelled: true, notifyClient: true);
        foreach (var state in airborneStates)
        {
            var prediction = _statePredictions.GetValueOrDefault(state);
            if (_stateManager.Valid && world.Objects.ContainsKey(_stateManager))
                world.Objects[_stateManager].Rpcs.Add(world.PacketProjection.CharacterActionStateBreak(
                    world.Profile, state, prediction));
            _states.Remove(state);
            _stateTimes.Remove(state);
            _statePredictions.Remove(state);
        }
        if (recoverUseAbilities)
        {
            var prediction = _statePredictions.GetValueOrDefault(CharacterState.UseAbilities);
            if (_stateManager.Valid && world.Objects.ContainsKey(_stateManager))
                world.Objects[_stateManager].Rpcs.Add(world.PacketProjection.CharacterActionStateBreak(
                    world.Profile, CharacterState.UseAbilities, prediction));
            _states.Remove(CharacterState.UseAbilities);
            _stateTimes.Remove(CharacterState.UseAbilities);
            _statePredictions.Remove(CharacterState.UseAbilities);
        }

        var gaitChanged = _gait != GaitRunning || _desiredGait != GaitRunning || _gaitHoldRequests.Count > 0;
        _gaitHoldRequests.Clear();
        _desiredGait = GaitRunning;
        _gait = GaitRunning;
        if (gaitChanged) PublishGait(sendRpc: true);
        Logger.Info($"Recovered airborne action state on landing: cleared {airborneStates.Length} states and active abilities.");
    }

    internal void LeaveCharacter()
    {
        EndAll();
        world.Practice.LeaveCharacter(world.Player.PawnGuid);
    }

    public bool GameplayEvent(AbilityGameplayEvent payload, string tag, CurrentPredictionKey prediction,
        int section, int loop)
    {
        var source = world.Player.PawnGuid;
        if (!CanAct || payload.Instigator.Valid && payload.Instigator != source || section < 0 || loop < 0) return false;
        var matches = _active.Values.Where(value => value.PredictionKey == prediction).ToArray();
        if (matches.Length != 1 || payload.Tag is not ("None" or "") && payload.Tag != tag) return false;
        var execution = matches[0];
        // Section/loop come from the client; they cannot turn one supported event into repeated effects.
        if (execution.AppliedOwnerEvents.Contains(tag)) return true;
        if (!world.Combat.TryApplyOwnerAbilityEvent(source, _abilities[execution.Handle], tag)) return false;
        execution.AppliedOwnerEvents.Add(tag);
        return true;
    }

    internal void ActorDied(NetworkGuid actor)
    {
        if (actor != world.Player.PawnGuid) return;
        EndAll();
        _states.Clear();
        _states.Add(CharacterState.Dead);
        var gaitChanged = _gait != GaitRunning || _desiredGait != GaitRunning || _gaitHoldRequests.Count > 0;
        _gaitHoldRequests.Clear();
        _desiredGait = GaitRunning;
        _gait = GaitRunning;
        if (gaitChanged) PublishGait(sendRpc: true);
    }

    internal void ActorRevived(NetworkGuid actor)
    {
        if (actor == world.Player.PawnGuid) _states.Remove(CharacterState.Dead);
    }

    private bool IsRecentKey(short key)
    {
        if (_latestPredictionKey == 0) return true;
        // Reliable activation requests are ordered. GAS positive int16 keys wrap from 32767 to 1.
        var delta = (key - _latestPredictionKey + short.MaxValue) % short.MaxValue;
        return delta <= short.MaxValue / 2;
    }

    private static string? ResolveSection(AbilityActionDefinition action, UnrealName section) =>
        section.Text is null or "" or "None" ? action.DefaultSection
        : action.Sections.Contains(section.Text) ? section.Text : null;

    public bool UpdateActiveMontageSection(UnrealName section)
    {
        if (!CanAct || _active.Count != 1) return false;
        var execution = _active.Values.Single();
        if (!_abilities.TryGetValue(execution.Handle, out var definition) || definition.Action is not { } action
            || ResolveSection(action, section) is not { } resolved) return false;
        execution.Section = resolved;
        return true;
    }

    public bool ApplyRootMotion(uint handle, SkillRootMotionArgs args)
    {
        if (!CanAct || !_active.TryGetValue(handle, out var execution)
            || !_abilities.TryGetValue(handle, out var definition) || definition.Action is not { } action) return false;
        if (args.NotifyType == 3 && ResolveSection(action, args.SectionName) is { } section)
            execution.Section = section;
        return true;
    }

    public bool ReplicatedTargetData(uint handle, CurrentPredictionKey original, CurrentPredictionKey current, bool cancelled)
    {
        if (!_active.TryGetValue(handle, out var execution) || execution.PredictionKey != original
            || current.IsServerInitiated) return false;
        if (cancelled) execution.LastEvent = 1;
        return true;
    }

    public bool SetWeaponHoldState(uint holdState)
    {
        if (holdState >= MintServerProtocolProfiles.WeaponHoldStateMax || !world.Player.PawnGuid.Valid) return false;
        var layout = world.ActorObject(world.Player.PawnGuid).Layout;
        if (!layout.Fields.Any(field => field.Name == "weapon_hold_state")) return false;
        layout.Set("weapon_hold_state", holdState);
        return true;
    }

    public bool SetGait(uint newGait, uint requestMode, UnrealName source, int priority)
    {
        if (newGait > GaitSpriting || requestMode >= MintServerProtocolProfiles.GaitRequestModeMax)
            return false;
        if (!CanAct && requestMode != 2U)
            return false;
        var sourceKey = source.Text ?? $"#{source.Index}";
        switch (requestMode)
        {
            case 0U: // EHTGaitRequestMode::Desired
                if (newGait != GaitNone) _desiredGait = newGait;
                break;
            case 1U: // EHTGaitRequestMode::Hold
                if (newGait == GaitNone) _gaitHoldRequests.Remove(sourceKey);
                else _gaitHoldRequests[sourceKey] = (newGait, priority, ++_gaitHoldOrder);
                break;
            case 2U: // EHTGaitRequestMode::ReleaseHold
                _gaitHoldRequests.Remove(sourceKey);
                break;
        }
        _gait = _gaitHoldRequests.Count > 0
            ? _gaitHoldRequests.Values
                .OrderByDescending(entry => entry.Priority)
                .ThenByDescending(entry => entry.Order)
                .First().Gait
            : _desiredGait;
        PublishGait(sendRpc: true);
        return true;
    }

    private void PublishGait(bool sendRpc)
    {
        var stateGuid = world.Player.StateGuid;
        if (!stateGuid.Valid || !world.Actors.ContainsKey(stateGuid)) return;
        var stateObj = world.ActorObject(stateGuid);
        if (stateObj.Layout.Fields.Any(field => field.Name == "gait"))
            stateObj.Layout.Set("gait", _gait);
        if (stateObj.Layout.Fields.Any(field => field.Name == "desired_gait"))
            stateObj.Layout.Set("desired_gait", _desiredGait);
        if (sendRpc && world.PacketProjection.GaitChanged(world.Profile, _gait, _desiredGait) is { } rpc)
            stateObj.Rpcs.Add(rpc);
    }

    private void QueueActivation(uint handle, CurrentPredictionKey key, bool accepted, BitBuffer? eventData = null) =>
        world.Objects[_abilitySystem].Rpcs.Add(world.PacketProjection.CharacterActionActivation(world.Profile, handle, key, accepted, eventData));
}
