using System.Net;
using MintServer.Configuration;
using MintServer.GameServer.Game.MintServer.Player;
using MintServer.GameServer.Game.MintServer;
using MintServer.GameData.Catalogs;
using MintServer.GameData.Loaders;
using MintServer.GameServer.Server.MintServer;
using MintServer.GameServer.Server.Packet.Recv;
using MintServer.GameServer.Server.Packet.Send;
using MintServer.GameServer.Server.Packet.Send.Player;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;

namespace MintServer.Tests;

internal static class CharacterActionTests
{
    public static void Run()
    {
        var assets = GameAssets.Load(TestAssets.Directory);
        var passed = 0;
        void Check(string name, Action test) { test(); passed++; Console.WriteLine($"[PASS] Character actions {name}"); }
        static void Require(bool value) { if (!value) throw new InvalidOperationException("Character action assertion failed."); }

        Check("profile resolves component RPCs with their actual owners", () =>
        {
            var profile = MintServerProtocolProfiles.CurrentClient;
            Require(profile.TryServerRpc("AbilitySystemComponent", 49, out var ability) && ability == MintServerRpc.ServerTryActivateAbility);
            Require(profile.TryServerRpc("StateManagerComponent", 6, out var state) && state == MintServerRpc.SendEnterStateRequestToServer);
            Require(!profile.TryServerRpc("HTPlayerCharacter", 49, out _));
            Require(!profile.TryServerRpc("AbilitySystemComponent", 18, out _));
        });
        Check("activation responses match independent bit vectors", () =>
        {
            var ok = CharacterActionPackets.Activation(MintServerProtocolProfiles.CurrentClient, 10000, new(7, false), true);
            var fail = CharacterActionPackets.Activation(MintServerProtocolProfiles.CurrentClient, 10000, new(7, false), false);
            Require(ok.Index == 18 && ok.Data.Length == 52 && Convert.ToHexString(ok.Data.Data) == "214E0000760000");
            Require(fail.Index == 17 && fail.Data.Length == 50 && Convert.ToHexString(fail.Data.Data) == "214E00001E0000");
        });
        Check("empty state request consumes a fixed independent wire fixture", () =>
        {
            var reader = new BitBuffer(Convert.FromHexString("0F00000000000000000000000001"), 109).Reader();
            var request = CharacterActionWire.StateRequest(reader, true);
            Require(request.State == CharacterState.Sprinting && request.Policy == StateExecutionPolicy.Server && request.Time == 0);
            Require(!reader.Bit() && reader.Remaining == 0);
        });
        Check("non-empty native ParameterWrapperArray state enter decodes and echoes exact bits", () =>
        {
            using var session = Session(assets);
            var writer = new BitWriter();
            writer.Bit(true);
            writer.Write(7, (byte)CharacterState.UseAbilities);
            writer.U32(0); // empty FVarList
            writer.U32(4); // FParameterWrapperArray::NetSerialize (0x6bdc980): 4 items
            // 1) Int32 primitive (type 6): uint32 byteLen=4 + 4 bytes
            writer.Write(8, 6); writer.U32(4); writer.U32(42);
            // 2) Object (type 35): PackedGuid
            writer.Write(8, 35); writer.Packed(session.World.Player.PawnGuid.Value);
            // 3) ObjectArray (type 37): FName + uint32 count + PackedGuids
            writer.Write(8, 37); writer.Name(UnrealName.Custom("UObject")); writer.U32(1); writer.Packed(session.World.Player.PawnGuid.Value);
            // 4) Custom (type 38): FName + uint32 byteLen + bytes
            writer.Write(8, 38); writer.Name(UnrealName.Custom("FCustomStateParam")); writer.U32(2); writer.Bytes([0xAA, 0x55]);
            writer.F32(1.5F); writer.Write(2, 1); new CurrentPredictionKey(12, false).Write(writer);
            writer.Bit(false);
            Dispatch(session, MintServerRpc.SendEnterStateRequestToServer, writer.Buffer);
            Require(session.World.Actions.IsInState(CharacterState.UseAbilities));
            var response = session.World.Objects[session.World.Actions.StateManagerGuid].Rpcs.Single();
            Require(response.Index == 5);
            var echo = response.Data.Reader();
            var decoded = CharacterActionWire.StateRequest(echo, true);
            Require(decoded.State == CharacterState.UseAbilities && decoded.Time == 1.5F
                && decoded.PredictionKey.Current == 12 && echo.Bit() && echo.Remaining == 0);
        });
        Check("current-client player pawn replicates Authority role and AutonomousProxy remote role", () =>
        {
            using var session = Session(assets);
            var world = session.World;
            var layout = world.ActorObject(world.Player.PawnGuid).Layout;
            Require(layout.Get<uint>("role") == 3U && layout.Get<uint>("remote_role") == 2U);
            Require(layout.Get<uint>("weapon_hold_state") == 0U);
            var asc = world.Objects[world.Actions.AbilitySystemGuid].Layout;
            var attrGuid = world.Objects[world.Player.PawnGuid].Children.Single(g => world.Objects[g].Layout.Name == "HTAttributeSet");
            Require(asc.Get<NetworkGuid[]>("spawned_attributes").SequenceEqual([attrGuid]));
        });
        Check("event-data activation replies with ClientActivateAbilitySucceedWithEventData", () =>
        {
            using var session = Session(assets);
            var writer = new BitWriter();
            writer.Bit(true); writer.U32(10000); writer.Bit(true);
            writer.Bit(true); new CurrentPredictionKey(7, false).Write(writer);
            writer.Bit(true); // TriggerEventData present
            writer.Bit(false); writer.Bit(false); writer.Name(UnrealName.Custom("Event.Ability.Trigger"));
            for (var i = 0; i < 4; i++) writer.Packed(0);
            writer.Bit(false); writer.Bit(true); writer.Bit(true); writer.F32(1.0F);
            writer.Write(8, 1); writer.Write(8, 0);
            Dispatch(session, MintServerRpc.ServerTryActivateAbilityWithEventData, writer.Buffer);
            var response = session.World.Objects[session.World.Actions.AbilitySystemGuid].Rpcs.Single(rpc => rpc.Index == 19);
            Require(response.Index == 19);
            var reader = response.Data.Reader();
            Require(CharacterActionWire.Handle(reader) == 10000 && CharacterActionWire.Prediction(reader).Current == 7);
            var echoed = CharacterActionWire.GameplayEvent(reader);
            Require(echoed.Tag == "Event.Ability.Trigger" && reader.Remaining == 0);
        });
        Check("montage, root-motion, hybrid-mode, target-data and weapon-hold RPCs decode and apply state", () =>
        {
            using var session = Session(assets);
            var world = session.World;
            var pawn = world.Player.PawnGuid;
            var layout = world.ActorObject(pawn).Layout;
            Dispatch(session, MintServerRpc.ServerTryActivateAbility, Activate(10000, 7));

            // ServerTriggerRootMotionNotifyArgs (85): NotifyType=3 (section), TaskType=3 (JumpForce)
            var rm = new BitWriter();
            rm.Bits(Handle(10000)); rm.Bit(true);
            rm.Write(8, 3); rm.Write(8, 3); rm.F32(0.25F);
            rm.Name(UnrealName.Custom("Melee3")); rm.F32(350F);
            Dispatch(session, MintServerRpc.ServerTriggerRootMotionNotifyArgs, rm.Buffer);
            Require(world.Actions.ActiveAbilities[10000].Section == "Melee3");

            // ServerCurrentMontageJumpToSectionName (37)
            var jump = new BitWriter(); jump.Bit(false); jump.Bit(true); jump.Name(UnrealName.Custom("Melee4"));
            Dispatch(session, MintServerRpc.ServerCurrentMontageJumpToSectionName, jump.Buffer);
            Require(world.Actions.ActiveAbilities[10000].Section == "Melee4");

            // ServerAbilityFunction_HybridMode (78) with non-empty ParameterWrapperArray
            var hybrid = new BitWriter();
            hybrid.Bit(true); hybrid.U32(1); hybrid.Write(8, 6); hybrid.U32(4); hybrid.U32(99);
            Dispatch(session, MintServerRpc.ServerAbilityFunction_HybridMode, hybrid.Buffer);

            // ServerSetReplicatedTargetData (47) & Cancelled (48)
            var td = new BitWriter();
            td.Bits(Handle(10000));
            td.Bit(true); new CurrentPredictionKey(7, false).Write(td);
            td.Bit(true); td.Write(8, 1); td.Write(8, 0);
            td.Bit(false); // empty ApplicationTag
            td.Bit(true); new CurrentPredictionKey(8, false).Write(td);
            Dispatch(session, MintServerRpc.ServerSetReplicatedTargetData, td.Buffer);

            // ServerSetCurrentWeaponHoldState (86 on HTPlayerCharacter) & ServerCheckEquipWeapon (80)
            var hold = new BitWriter(); hold.Bit(true); hold.Write(3, 2);
            DispatchPawn(session, MintServerRpc.ServerSetCurrentWeaponHoldState, hold.Buffer);
            Require(layout.Get<uint>("weapon_hold_state") == 2U);

            var holdBack = new BitWriter(); holdBack.Bit(true); holdBack.Write(3, 4);
            DispatchPawn(session, MintServerRpc.ServerSetCurrentWeaponHoldState, holdBack.Buffer);
            Require(layout.Get<uint>("weapon_hold_state") == 4U);

            var holdEncoded = new BitWriter();
            ReplicationPackets.WriteProperty(holdEncoded, layout["weapon_hold_state"]);
            Require(holdEncoded.Position == 3);
            var holdDecoded = holdEncoded.Buffer.Reader();
            Require(holdDecoded.Read(3) == 4U);

            var holdInvalid = new BitWriter(); holdInvalid.Bit(true); holdInvalid.Write(3, 5);
            DispatchPawn(session, MintServerRpc.ServerSetCurrentWeaponHoldState, holdInvalid.Buffer);
            Require(layout.Get<uint>("weapon_hold_state") == 4U);

            var unequip = new BitWriter(); unequip.Bit(false); unequip.Bit(true); unequip.Bit(false);
            DispatchPawn(session, MintServerRpc.ServerCheckEquipWeapon, unequip.Buffer);
            Require(layout.Get<uint>("weapon_hold_state") == 0U);

            // ServerMontage_JumpToSection (50 on HTPlayerCharacter)
            var charJump = new BitWriter();
            charJump.Bit(true); charJump.Name(UnrealName.Custom("Melee5"));
            charJump.Bit(false); charJump.Bit(false); charJump.Bit(false);
            DispatchPawn(session, MintServerRpc.ServerMontage_JumpToSection, charJump.Buffer);
            Require(world.Actions.ActiveAbilities[10000].Section == "Melee5");

            // ServerOnSkillEffectEnd (80 on HTPlayerCharacter)
            var effEnd = new BitWriter();
            effEnd.Bit(true); effEnd.Write(4, 1);
            effEnd.Bit(true); effEnd.Packed(pawn.Value); effEnd.Vector(new(1, 2, 3)); effEnd.Rotation(default); effEnd.Vector(default);
            effEnd.Bit(false);
            DispatchPawn(session, MintServerRpc.ServerOnSkillEffectEnd, effEnd.Buffer);

            // ServerAbilityFunction (191 on 1.6.5 HTPlayerCharacter)
            DispatchPawn(session, MintServerRpc.ServerAbilityFunction, hybrid.Buffer);

            // ServerActivateGameEffectsWithClassByActor (79): state enum accepts 65 (Swing) and 68 (InCableCar)
            foreach (var stateValue in new[] { 65UL, 68UL })
            {
                var buff = new BitWriter();
                buff.Bit(false); buff.Bit(false); buff.Bit(false);
                buff.Bit(true); buff.Write(7, stateValue);
                buff.Bit(false);
                DispatchPawn(session, MintServerRpc.ServerActivateGameEffectsWithClassByActor, buff.Buffer);
            }
        });
        Check("1.6.5 extended character states up to InCableCar (68) enter and break cleanly", () =>
        {
            using var session = Session(assets);
            Dispatch(session, MintServerRpc.SendEnterStateRequestToServer, State(CharacterState.InCableCar, true, 1));
            Require(session.World.Actions.IsInState(CharacterState.InCableCar));
            Dispatch(session, MintServerRpc.SendBreakStateRequestToServer, State(CharacterState.InCableCar, false, 2));
            Require(!session.World.Actions.IsInState(CharacterState.InCableCar));
        });
        Check("ServerSetGaitRPC updates sprint gait, honors holds, rejects invalid values and emits NetMulticastSetGaitRPC", () =>
        {
            var profile = MintServerProtocolProfiles.CurrentClient;
            Require(profile.TryServerRpc("PlayerState", 827, out var gaitRpc) && gaitRpc == MintServerRpc.ServerSetGaitRPC);
            Require(profile.TryRpc(MintServerRpc.NetMulticastSetGaitRPC, out var multicastIndex) && multicastIndex == 493);
            Require(CharacterActionPackets.GaitChanged(ReferenceProtocol.Profile, 3, 3) == null);

            using var session = Session(assets);
            var world = session.World;
            var stateGuid = world.Player.StateGuid;
            var stateObj = world.ActorObject(stateGuid);
            var stateLayout = stateObj.Layout;
            Require(stateLayout.Get<uint>("gait") == 2U && stateLayout.Get<uint>("desired_gait") == 2U);

            BitBuffer EncodeGait(uint gait, uint mode, string source, int priority, bool trailing = false)
            {
                var w = new BitWriter();
                w.Bit(true); w.Write(MintServerProtocolProfiles.GaitBits, gait);
                w.Bit(true); w.Write(MintServerProtocolProfiles.GaitRequestModeBits, mode);
                w.Bit(true); w.Name(UnrealName.Custom(source));
                w.Bit(true); w.U32(unchecked((uint)priority));
                if (trailing) w.Bit(false);
                return w.Buffer;
            }
            void DispatchState(BitBuffer data) =>
                RpcDispatcher.Dispatch(session, stateGuid, world.Actors[stateGuid].Archetype,
                    world.Profile.Rpc(MintServerRpc.ServerSetGaitRPC), data.Reader());
            void RequireMulticast(uint expectedGait, uint expectedDesired)
            {
                var last = stateObj.Rpcs.Last();
                Require(last.Index == 493);
                var r = last.Data.Reader();
                Require(r.Bit() && r.Read(3) == expectedGait && r.Bit() && r.Read(3) == expectedDesired && r.Remaining == 0);
            }

            // Desired sprint (3).
            DispatchState(EncodeGait(3, 0, "Sprint", 0));
            Require(world.Actions.Gait == 3U && world.Actions.DesiredGait == 3U
                && stateLayout.Get<uint>("gait") == 3U && stateLayout.Get<uint>("desired_gait") == 3U);
            RequireMulticast(3U, 3U);

            var encoded = new BitWriter();
            ReplicationPackets.WriteProperty(encoded, stateLayout["gait"]);
            Require(encoded.Position == 3 && encoded.Buffer.Reader().Read(3) == 3U);

            // Wrong actor is dropped.
            var countBefore = stateObj.Rpcs.Count;
            RpcDispatcher.Dispatch(session, world.Player.PawnGuid, world.Actors[world.Player.PawnGuid].Archetype,
                world.Profile.Rpc(MintServerRpc.ServerSetGaitRPC), EncodeGait(1, 0, "Wrong", 0).Reader());
            Require(world.Actions.Gait == 3U && stateObj.Rpcs.Count == countBefore);

            // Hold walk (1) with priority 10, then higher hold run (2) with priority 20, then release both.
            DispatchState(EncodeGait(1, 1, "Aim", 10));
            Require(world.Actions.Gait == 1U && world.Actions.DesiredGait == 3U);
            RequireMulticast(1U, 3U);
            DispatchState(EncodeGait(2, 1, "Script", 20));
            Require(world.Actions.Gait == 2U && world.Actions.DesiredGait == 3U);
            RequireMulticast(2U, 3U);
            DispatchState(EncodeGait(0, 2, "Script", 0));
            Require(world.Actions.Gait == 1U && world.Actions.DesiredGait == 3U);
            RequireMulticast(1U, 3U);
            DispatchState(EncodeGait(0, 2, "Aim", 0));
            Require(world.Actions.Gait == 3U && world.Actions.DesiredGait == 3U);
            RequireMulticast(3U, 3U);

            // Invalid enum value (4 = MoveAnim_MAX / 5 = out of range) and trailing bit are ignored.
            countBefore = stateObj.Rpcs.Count;
            DispatchState(EncodeGait(4, 0, "Invalid", 0));
            DispatchState(EncodeGait(5, 0, "OutOfRange", 0));
            DispatchState(EncodeGait(1, 0, "Trailing", 0, trailing: true));
            Require(world.Actions.Gait == 3U && world.Actions.DesiredGait == 3U && stateObj.Rpcs.Count == countBefore);
        });
        Check("action metadata comes from tags and actual montage names", () =>
        {
            var abilities = assets.Characters["player_033_adler"].Abilities;
            Require(abilities[0].Action is { Kind: AbilityActionKind.BasicAttack, DefaultSection: "Melee1" });
            Require(abilities[0].Action!.Sections.Contains("Melee5"));
            Require(abilities[1].Action is { Kind: AbilityActionKind.Evade });
            Require(abilities[2].Action is { Kind: AbilityActionKind.Skill });
            Require(abilities[3].Action is { Kind: AbilityActionKind.Ultimate });
            Require(abilities.Skip(4).All(ability => ability.Action == null));
        });
        Check("state and ability requests cannot run before possession", () =>
        {
            using var session = Session(assets, ready: false);
            Dispatch(session, MintServerRpc.SendEnterStateRequestToServer, State(CharacterState.Sprinting, true, 1));
            Dispatch(session, MintServerRpc.ServerTryActivateAbility, Activate(10000, 7));
            Require(!session.World.Actions.IsInState(CharacterState.Sprinting) && session.World.Actions.ExecutionsStarted == 0);
        });
        Check("state enter and exit apply to the owning session", () =>
        {
            using var session = Session(assets);
            Dispatch(session, MintServerRpc.SendEnterStateRequestToServer, State(CharacterState.Sprinting, true, 1));
            Require(session.World.Actions.IsInState(CharacterState.Sprinting));
            var response = session.World.Objects[session.World.Actions.StateManagerGuid].Rpcs.Single();
            Require(response.Index == 5);
            var reader = response.Data.Reader();
            Require(CharacterActionWire.StateRequest(reader, true).State == CharacterState.Sprinting && reader.Bit() && reader.Remaining == 0);
            Dispatch(session, MintServerRpc.SendBreakStateRequestToServer, State(CharacterState.Sprinting, false, 2));
            Require(!session.World.Actions.IsInState(CharacterState.Sprinting));
            Dispatch(session, MintServerRpc.SendEnterStateRequestToServer, State(CharacterState.Sprinting, true, 1));
            Require(!session.World.Actions.IsInState(CharacterState.Sprinting));
            Dispatch(session, MintServerRpc.SendEnterStateRequestToServer, State(CharacterState.Sprinting, true, 0));
            Require(session.World.Actions.IsInState(CharacterState.Sprinting));
        });
        Check("predicted state confirmations avoid duplicate successful echoes and reject death injection", () =>
        {
            using var session = Session(assets);
            Dispatch(session, MintServerRpc.SendEnterStateRequestToServer, State(CharacterState.Jumping, true, 1, applied: true));
            Require(session.World.Actions.IsInState(CharacterState.Jumping));
            var rpcs = session.World.Objects[session.World.Actions.StateManagerGuid].Rpcs;
            Require(rpcs.Count == 0);
            Dispatch(session, MintServerRpc.SendEnterStateRequestToServer, State(CharacterState.Dead, true, 2, applied: true));
            Require(!session.World.Actions.IsInState(CharacterState.Dead) && rpcs.Single().Index == 3);
            var reader = rpcs[0].Data.Reader();
            Require(CharacterActionWire.StateRequest(reader, false).State == CharacterState.Dead && reader.Bit());
        });
        Check("basic attack, evade, skill and ultimate have complete distinct lifecycles", () =>
        {
            using var session = Session(assets);
            for (var i = 0; i < 4; i++)
            {
                var handle = (uint)(10000 + i);
                var key = (short)(7 + i);
                Dispatch(session, MintServerRpc.ServerTryActivateAbility, Activate(handle, key));
                Require(session.World.Actions.ActiveAbilities.ContainsKey(handle) && session.World.Actions.IsInState(CharacterState.UseAbilities));
                Dispatch(session, MintServerRpc.ServerEndAbility, End(handle, key));
                Require(session.World.Actions.ActiveAbilities.Count == 0 && !session.World.Actions.IsInState(CharacterState.UseAbilities));
            }
            Require(session.World.Actions.ExecutionsStarted == 4);
        });
        Check("landing clears airborne states, cancels a stuck attack and restores running gait", () =>
        {
            using var session = Session(assets);
            Dispatch(session, MintServerRpc.SendEnterStateRequestToServer, State(CharacterState.Flying, true, 1));
            Dispatch(session, MintServerRpc.ServerTryActivateAbility, Activate(10000, 7));
            Require(session.World.Actions.IsInState(CharacterState.Flying)
                && session.World.Actions.ActiveAbilities.Count == 1);

            var pawn = session.World.Player.PawnGuid;
            var controller = session.Connection.Controller;
            var location = session.World.Actors[pawn].Position;
            session.World.Player.AcceptMove(controller, pawn, new(1, location, 3));
            session.World.Player.AcceptMove(controller, pawn, new(2, location, 1));

            Require(!session.World.Actions.IsInState(CharacterState.Flying)
                && session.World.Actions.ActiveAbilities.Count == 0
                && session.World.Actions.Gait == CharacterActionService.GaitRunning
                && session.World.Actions.DesiredGait == CharacterActionService.GaitRunning
                && session.World.Player.LastMove?.MovementMode == 1);
            var cancel = session.World.Objects[session.World.Actions.AbilitySystemGuid].Rpcs.Last(rpc =>
                rpc.Index == session.World.Profile.Rpc(MintServerRpc.ClientCancelAbility));
            var cancelReader = cancel.Data.Reader();
            Require(cancelReader.Bit() && cancelReader.U32() == 10000 && cancelReader.Bit()
                && cancelReader.Read(3) == 0 && !cancelReader.Bit()
                && CurrentPredictionKey.Read(cancelReader) == new CurrentPredictionKey(7, false)
                && cancelReader.Remaining == 0);
            var breaks = session.World.Objects[session.World.Actions.StateManagerGuid].Rpcs
                .Where(rpc => rpc.Index == session.World.Profile.Rpc(MintServerRpc.SendBreakStateRequestToClient))
                .Select(rpc =>
                {
                    var reader = rpc.Data.Reader();
                    var state = CharacterActionWire.StateRequest(reader, enter: false).State;
                    return (State: state, Accepted: reader.Bit(), Remaining: reader.Remaining);
                }).ToArray();
            Require(breaks.Any(breakState => breakState.State == CharacterState.Flying
                    && breakState.Accepted && breakState.Remaining == 0)
                && breaks.Any(breakState => breakState.State == CharacterState.UseAbilities
                    && breakState.Accepted && breakState.Remaining == 0));
        });
        Check("walking after a tracked flying state recovers even without a falling movement sample", () =>
        {
            using var session = Session(assets);
            var pawn = session.World.Player.PawnGuid;
            var controller = session.Connection.Controller;
            var location = session.World.Actors[pawn].Position;
            session.World.Player.AcceptMove(controller, pawn, new(1, location, 1));
            Dispatch(session, MintServerRpc.SendEnterStateRequestToServer, State(CharacterState.Flying, true, 1));
            Dispatch(session, MintServerRpc.ServerTryActivateAbility, Activate(10000, 7));

            // Flight can be represented by a character state without a sampled 3 -> 1 movement edge.
            session.World.Player.AcceptMove(controller, pawn, new(2, location, 1));

            Require(!session.World.Actions.IsInState(CharacterState.Flying)
                && !session.World.Actions.IsInState(CharacterState.UseAbilities)
                && session.World.Actions.ActiveAbilities.Count == 0);
        });
        Check("duplicate activation is idempotent and ended prediction keys cannot replay", () =>
        {
            using var session = Session(assets);
            Dispatch(session, MintServerRpc.ServerTryActivateAbility, Activate(10000, 7));
            Dispatch(session, MintServerRpc.ServerTryActivateAbility, Activate(10000, 7));
            Require(session.World.Actions.ExecutionsStarted == 1);
            Dispatch(session, MintServerRpc.ServerEndAbility, End(10000, 7));
            Dispatch(session, MintServerRpc.ServerTryActivateAbility, Activate(10000, 7));
            Require(session.World.Actions.ActiveAbilities.Count == 0 && session.World.Actions.ExecutionsStarted == 1);
            Require(session.World.Objects[session.World.Actions.AbilitySystemGuid].Rpcs[^1].Index == 17);
        });
        Check("prediction key wrap is accepted while older keys remain rejected", () =>
        {
            using var session = Session(assets);
            foreach (var key in new short[] { 32766, 32767, 1 })
            {
                Dispatch(session, MintServerRpc.ServerTryActivateAbility, Activate(10000, key));
                Require(session.World.Actions.ActiveAbilities.ContainsKey(10000));
                Dispatch(session, MintServerRpc.ServerEndAbility, End(10000, key));
            }
            Dispatch(session, MintServerRpc.ServerTryActivateAbility, Activate(10000, 32000));
            Require(session.World.Actions.ActiveAbilities.Count == 0 && session.World.Actions.ExecutionsStarted == 3);
        });
        Check("malformed and unknown activations cannot start an execution", () =>
        {
            using var session = Session(assets);
            Dispatch(session, MintServerRpc.ServerTryActivateAbility, Activate(99999, 7));
            Dispatch(session, MintServerRpc.ServerTryActivateAbility, Activate(10004, 8));
            Dispatch(session, MintServerRpc.ServerTryActivateAbility, Activate(10000, 0));
            Dispatch(session, MintServerRpc.ServerTryActivateAbility, Activate(10000, 9, trailing: true));
            var truncated = Activate(10000, 10);
            Dispatch(session, MintServerRpc.ServerTryActivateAbility, new(truncated.Data, truncated.Length - 1));
            Require(session.World.Actions.ExecutionsStarted == 0);
            Dispatch(session, MintServerRpc.ServerTryActivateAbility, Activate(10000, 11));
            Require(session.World.Actions.ExecutionsStarted == 1);
        });
        Check("foreign actor or component cannot invoke the owned ability system", () =>
        {
            using var session = Session(assets);
            var world = session.World;
            RpcDispatcher.Dispatch(session, session.Connection.Controller, world.Actions.AbilitySystemGuid,
                world.Profile.Rpc(MintServerRpc.ServerTryActivateAbility), Activate(10000, 7).Reader());
            Require(world.Actions.ExecutionsStarted == 0);
            using var other = Session(assets);
            Dispatch(session, MintServerRpc.ServerTryActivateAbility, Activate(10000, 8));
            Require(other.World.Actions.ExecutionsStarted == 0);
        });
        Check("input events require the active prediction key and stale ends cannot finish a new cast", () =>
        {
            using var session = Session(assets);
            Dispatch(session, MintServerRpc.ServerTryActivateAbility, Activate(10000, 7));
            Dispatch(session, MintServerRpc.ServerSetInputReleased, Handle(10000));
            Require(!session.World.Actions.ActiveAbilities[10000].InputPressed);
            Dispatch(session, MintServerRpc.ServerSetReplicatedEvent, Event(10000, 7, 8, 2));
            Require(session.World.Actions.ActiveAbilities[10000].InputPressed);
            Dispatch(session, MintServerRpc.ServerSetReplicatedEvent, Event(10000, 6, 8, 3));
            Require(session.World.Actions.ActiveAbilities[10000].InputPressed);
            Dispatch(session, MintServerRpc.ServerCancelAbility, End(10000, 7, cancel: true));
            Dispatch(session, MintServerRpc.ServerTryActivateAbility, Activate(10000, 9));
            Dispatch(session, MintServerRpc.ServerEndAbility, End(10000, 7));
            Require(session.World.Actions.ActiveAbilities[10000].PredictionKey.Current == 9);
        });
        Check("HT activation data and combo sections are validated before changing the action", () =>
        {
            using var session = Session(assets);
            Dispatch(session, MintServerRpc.HTServerTryActivateAbilityWithData, Data(10000, "Melee1", 1, playRate: 0F, selectedActor: 999999));
            Dispatch(session, MintServerRpc.ServerTryActivateAbility, Activate(10000, 7));
            Require(session.World.Actions.ActiveAbilities[10000].EventData is { TriggerTime: 1, PlayRate: 1F, SelectedActor.Valid: false });
            Dispatch(session, MintServerRpc.ServerTriggerAbilityNextSection, Data(10000, "Melee2", 2, sectionTime: 2));
            Require(session.World.Actions.ActiveAbilities[10000].Section == "Melee2");
            Dispatch(session, MintServerRpc.ServerTriggerAbilityNextSection, Data(10000, "Melee1", 1, sectionTime: 1));
            Dispatch(session, MintServerRpc.ServerTriggerAbilityNextSection, Data(10000, "UnobservedSection", 3, sectionTime: 3));
            Require(session.World.Actions.ActiveAbilities[10000].Section == "Melee2");
        });
        Check("end fallback key and newer prediction keys recover active ability slots", () =>
        {
            using var session = Session(assets);
            Dispatch(session, MintServerRpc.ServerTryActivateAbility, Activate(10000, 7));
            // Empty ActivationInfo prediction key falls back to ServerEndAbility's explicit prediction key.
            var endFallback = new BitWriter();
            endFallback.Bits(Handle(10000));
            endFallback.Bit(false); // default ActivationInfo (PredictionKey = 0)
            endFallback.Bit(true); new CurrentPredictionKey(7, false).Write(endFallback);
            Dispatch(session, MintServerRpc.ServerEndAbility, endFallback.Buffer);
            Require(session.World.Actions.ActiveAbilities.Count == 0);
            // A strictly newer valid key recovers a slot whose ServerEndAbility was missed.
            Dispatch(session, MintServerRpc.ServerTryActivateAbility, Activate(10000, 8));
            Dispatch(session, MintServerRpc.ServerTryActivateAbility, Activate(10000, 9));
            Require(session.World.Actions.ActiveAbilities[10000].PredictionKey.Current == 9
                && session.World.Actions.ExecutionsStarted == 3);
        });
        Check("modal states prevent new abilities and exiting UseAbilities cancels existing executions", () =>
        {
            using var session = Session(assets);
            Dispatch(session, MintServerRpc.SendEnterStateRequestToServer, State(CharacterState.Dialogue, true, 1));
            Dispatch(session, MintServerRpc.ServerTryActivateAbility, Activate(10000, 7));
            Require(session.World.Actions.ExecutionsStarted == 0);
            Dispatch(session, MintServerRpc.SendBreakStateRequestToServer, State(CharacterState.Dialogue, false, 2));
            Dispatch(session, MintServerRpc.ServerTryActivateAbility, Activate(10000, 8));
            Dispatch(session, MintServerRpc.SendBreakStateRequestToServer, State(CharacterState.UseAbilities, false, 3));
            Require(session.World.Actions.ActiveAbilities.Count == 0);
        });
        Check("unsupported or truncated state arguments leave the state unchanged", () =>
        {
            using var session = Session(assets);
            var request = State(CharacterState.Sprinting, true, 1);
            Dispatch(session, MintServerRpc.SendEnterStateRequestToServer, new(request.Data, request.Length - 1));
            var unsupported = new BitWriter(); unsupported.Bit(true); unsupported.Write(7, 7);
            unsupported.U32(1); unsupported.Write(8, 15);
            Dispatch(session, MintServerRpc.SendEnterStateRequestToServer, unsupported.Buffer);
            Require(!session.World.Actions.IsInState(CharacterState.Sprinting));
        });
        Check("every truncation of a fixed state packet is rejected", () =>
        {
            var data = Convert.FromHexString("0F00000000000000000000000001");
            for (var length = 0; length < 109; length++)
            {
                var reader = new BitBuffer(data, length).Reader();
                try
                {
                    CharacterActionWire.StateRequest(reader, true);
                    reader.Bit();
                    throw new InvalidOperationException($"Accepted truncated state request of {length} bits.");
                }
                catch (InvalidDataException) { }
            }
        });
        Console.WriteLine($"[RESULT] Character actions {passed} passed; no real client exercised");
    }

    private static MintServerSession Session(GameAssets assets, bool ready = true)
    {
        var world = new MintServerWorld(assets, new MintServerConfiguration { PlayerCharacter = "player_033_adler" }, packetProjection: new PlayerPacketProjection());
        var connection = new MintServerConnection(new(1, 2, new(IPAddress.Loopback, 12345)), 100, 200, _ => { });
        var session = new MintServerSession(connection, world);
        session.Login("character-action-tests"); session.Join();
        if (ready) world.Player.AcknowledgePossession(connection.Controller, world.Player.PawnGuid);
        return session;
    }

    private static void Dispatch(MintServerSession session, MintServerRpc rpc, BitBuffer data)
    {
        var state = rpc is MintServerRpc.SendEnterStateRequestToServer or MintServerRpc.SendBreakStateRequestToServer;
        var world = session.World;
        RpcDispatcher.Dispatch(session, world.Player.PawnGuid,
            state ? world.Actions.StateManagerGuid : world.Actions.AbilitySystemGuid, world.Profile.Rpc(rpc), data.Reader());
    }

    private static void DispatchPawn(MintServerSession session, MintServerRpc rpc, BitBuffer data)
    {
        var world = session.World;
        var pawn = world.Player.PawnGuid;
        RpcDispatcher.Dispatch(session, pawn, world.Actors[pawn].Archetype,
            world.Profile.Rpc(rpc), data.Reader());
    }

    private static BitBuffer Handle(uint handle)
    {
        var writer = new BitWriter(); writer.Bit(true); writer.U32(handle); return writer.Buffer;
    }

    private static BitBuffer Activate(uint handle, short key, bool trailing = false)
    {
        var writer = new BitWriter(); writer.Bits(Handle(handle)); writer.Bit(true);
        writer.Bit(true); new CurrentPredictionKey(key, false).Write(writer);
        if (trailing) writer.Bit(false);
        return writer.Buffer;
    }

    private static BitBuffer End(uint handle, short key, bool cancel = false)
    {
        var writer = new BitWriter(); writer.Bits(Handle(handle));
        writer.Bit(true); writer.Write(3, 2); writer.Bit(false); new CurrentPredictionKey(key, false).Write(writer);
        if (!cancel) { writer.Bit(true); new CurrentPredictionKey(key, false).Write(writer); }
        return writer.Buffer;
    }

    private static BitBuffer Event(uint handle, short original, short current, byte type)
    {
        var writer = new BitWriter(); writer.Bit(true); writer.Write(4, type); writer.Bits(Handle(handle));
        writer.Bit(true); new CurrentPredictionKey(original, false).Write(writer);
        writer.Bit(true); new CurrentPredictionKey(current, false).Write(writer);
        return writer.Buffer;
    }

    private static BitBuffer Data(uint handle, string section, double triggerTime, float? sectionTime = null,
        float playRate = 1F, uint selectedActor = 0)
    {
        var writer = new BitWriter(); writer.Bits(Handle(handle)); writer.Bit(true);
        writer.Packed(selectedActor); writer.Name(UnrealName.Custom(section)); writer.Rotation(default);
        writer.Vector(new(1, 0, 0)); writer.Vector(new(10, 20, 30)); writer.Rotation(default);
        writer.F32(playRate); writer.F64(triggerTime);
        if (sectionTime is { } time) { writer.Bit(true); writer.F32(time); }
        return writer.Buffer;
    }

    private static BitBuffer State(CharacterState state, bool enter, float time, bool applied = false)
    {
        var writer = new BitWriter(); writer.Bit(true); writer.Write(7, (byte)state); writer.U32(0);
        if (enter) writer.U32(0);
        else writer.Write(7, 0);
        writer.F32(time); writer.Write(2, 1); new CurrentPredictionKey(0, false).Write(writer);
        writer.Bit(applied);
        return writer.Buffer;
    }
}
