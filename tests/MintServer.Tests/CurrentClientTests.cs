using System.Net;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Unreal;
using MintServer.NteProtocol.Wire;
using MintServer.GameServer.Game.MintServer.State;
using MintServer.GameServer.Server.MintServer;
using MintServer.GameServer.Server.Packet.Recv;
using MintServer.GameServer.Server.Packet.Send;
using MintServer.GameServer.Server.Packet.Send.Inventory;
using MintServer.GameServer.Server.Packet.Send.Player;
using MintServer.WebServer.MintServer;
using MintServer.GameData.Catalogs;
using MintServer.GameData.Loaders;
using MintServer.Configuration;
using MintServer.GameServer.Game.MintServer;
using MintServer.Database;
using System.Text;

namespace MintServer.Tests;

internal static class CurrentClientTests
{
    public static void Run()
    {
        var profile = MintServerProtocolProfiles.CurrentClient;
        var count = 0;
        void Check(string name, Action verify) { verify(); count++; Console.WriteLine($"[PASS] Current client {name}"); }
        static void Require(bool condition, string message = "Current-client assertion failed.") { if (!condition) throw new InvalidOperationException(message); }
        static void Reject(Action action)
        {
            try { action(); } catch (InvalidDataException) { return; }
            throw new InvalidOperationException("Unconfirmed protocol data was accepted.");
        }

        Check("RPC identities distinguish client builds, direction and owning layout", () =>
        {
            Require(profile.TryServerRpc("PlayerControllerBase", 213, out var items) && items == MintServerRpc.ServerRequestActorItems);
            Require(!profile.TryServerRpc("PlayerControllerBase", 197, out _));
            Require(profile.TryRpc(MintServerRpc.ServerSetFormationPersistent, out var persistentIndex)
                && persistentIndex == 825
                && profile.TryServerRpc("PlayerState", persistentIndex, out var persistentRpc)
                && persistentRpc == MintServerRpc.ServerSetFormationPersistent,
                "Formation persistence should resolve only through the class-cache anchored RPC index.");
            Require(profile.TryRpc(MintServerRpc.ServerRequestTPSVehicleLean, out var leanIndex)
                && leanIndex == 205
                && profile.TryRpc(MintServerRpc.ClientConfirmTPSVehicleLean, out var confirmLeanIndex)
                && confirmLeanIndex == 142
                && profile.TryRpc(MintServerRpc.ServerUpdateTPSVehicleAim, out var vehicleAimIndex)
                && vehicleAimIndex == 213,
                "TPS vehicle RPCs should resolve to their verified PlayerCharacter owner indexes.");
            Require(profile.TryRpc(MintServerRpc.ServerRequestCoverAim, out var coverAimIndex)
                && coverAimIndex == 9
                && !profile.TryRpc(MintServerRpc.ServerSwingEventReliable, out _)
                 && Enum.GetValues<MintServerRpc>().Length == 198
                && Enum.GetNames<MintServerRpc>().Count(name => name == "MulticastShowBuffReactionText") == 1
                 && Enum.GetValues<MintServerRpc>().Count(rpc => profile.TryRpc(rpc, out _)) == 168,
                "The latest direct cache captures should bind indexed RPCs and leave unindexed swing RPCs unavailable.");
            Require(profile.TryServerRpc("PlayerState", 512, out var heartbeat) && heartbeat == MintServerRpc.ServerHeartbeat);
            Require(!profile.TryServerRpc("PlayerControllerBase", 512, out _));
            Require(!profile.TryServerRpc("PlayerState", 169, out _));
            Require(profile.Rpc(MintServerRpc.ClientHeartbeatResponse) == 169);
            Require(ReferenceProtocol.Profile.Rpc(MintServerRpc.ServerHeartbeat) == 479);
        });
        Check("new combat, buff-reaction and UGC replication indices are cache-bound", () =>
        {
            Require(profile.TryRpc(MintServerRpc.MulticastShowBuffReactionText, out var buffReaction)
                && buffReaction == 72
                && profile.TryRpcBinding(MintServerRpc.MulticastShowBuffReactionText, out var buffBinding)
                && buffBinding.Layout == "HTPlayerCharacter" && !buffBinding.Server
                && profile.TryRpc(MintServerRpc.NetMulticast_NotifyOracleStoneOpen, out var oracleOpen)
                && oracleOpen == 16
                && profile.TryRpcBinding(MintServerRpc.NetMulticast_NotifyOracleStoneOpen, out var oracleBinding)
                && oracleBinding.Layout == "HTOracleStoneActor" && !oracleBinding.Server
                && !profile.TryServerRpc("HTOracleStoneActor", oracleOpen, out _));
            Require(profile.TryClassNetCache("/Script/HTGame.GameplayAttributeSet", out var attributes)
                && attributes.FieldsBase == 0 && attributes.OwnFieldCount == 198 && attributes.ExclusiveEnd == 198);
            Require(profile.TryClassNetCache("/Script/HTGame.GameExperienceComponent", out var experienceCache)
                && experienceCache.FieldsBase == 2 && experienceCache.OwnFieldCount == 1
                && profile.TryFieldNetIndex("/Script/HTGame.GameExperienceComponent", "CurrentGameExperience", out var experienceIndex)
                && experienceIndex.FieldNetIndex == 2
                && profile.TryField("GameExperienceComponent", "current_game_experience", out var experienceField)
                && experienceField.Handle == 3 && experienceField.Kind == "PropertyObject");
            Require(profile.TryFieldNetIndex("/Script/HTGame.GameplayAttributeSet", "SuperCritBase", out var superCrit)
                && superCrit.FieldNetIndex == 18
                && profile.TryField("HTAttributeSet", "SuperCritBase.BaseValue", out var superCritBase)
                && superCritBase.Handle == 37 && !superCritBase.Derived
                && profile.TryField("HTAttributeSet", "SuperCritBase.CurrentValue", out var superCritCurrent)
                && superCritCurrent.Handle == 38
                && profile.TryFieldNetIndex("/Script/HTGame.GameplayAttributeSet", "FixedSuperCritRateBase", out var fixedSuperCrit)
                && fixedSuperCrit.FieldNetIndex == 20
                && profile.TryFieldNetIndex("/Script/HTGame.GameplayAttributeSet", "ReactionGuangAnDamageUp", out var reaction)
                && reaction.FieldNetIndex == 94
                && profile.TryFieldNetIndex("/Script/HTGame.GameplayAttributeSet", "DamageImmuFist", out var fistImmunity)
                && fistImmunity.FieldNetIndex == 197
                && profile.TryField("HTAttributeSet", "DamageImmuFist.CurrentValue", out var fistImmunityCurrent)
                && fistImmunityCurrent.Handle == 396);
            Require(profile.TryReplicationLayout("/Script/HTGame.GameplayAttributeSet", out var attributeLayout)
                && attributeLayout.ParentCount == 198 && attributeLayout.CommandCount == 397
                && profile.TryReplicationLayout("/Script/HTGame.HTAbilitySystemComponent", out var ascLayout)
                && ascLayout.ParentCount == 37 && ascLayout.CommandCount == 108
                && profile.TryReplicationLayout("/Game/Blueprints/GameMode/BP_GameStateBase.BP_GameStateBase_C", out var gameStateLayout)
                && gameStateLayout.ParentCount == 39 && gameStateLayout.CommandCount == 158
                && profile.TryReplicationLayout("/Game/Blueprints/Abilities/Player/Ability_075_Oneiroi/Actor/DamageActor_OneiroiSkill_Traction.DamageActor_OneiroiSkill_Traction_C", out var tractionLayout)
                && tractionLayout.ParentCount == 19 && tractionLayout.CommandCount == 40
                && profile.TryReplicationLayout("/Script/HTGame.HTVehicleComponent", out var vehicleLayout)
                && vehicleLayout.ParentCount == 3 && vehicleLayout.CommandCount == 4 && vehicleLayout.Derived
                && profile.TryReplicationLayout("/Script/HTGame.HTAchievementComponent", out var achievementLayout)
                && achievementLayout.ParentCount == 2 && achievementLayout.CommandCount == 3 && achievementLayout.Derived);
            Require(profile.TryFieldNetIndex("/Script/HTGame.HTGameState", "UGCRacingTrackSaveData", out var trackSave)
                && trackSave.FieldNetIndex == 28
                && profile.TryField("HTGameState", "ugcracing_track_save_data", out var trackBinding)
                && trackBinding.Handle == 36 && trackBinding.Kind == null
                && profile.TryFieldNetIndex("/Script/HTGame.HTGameState", "RacingUGCInviteModeGameData", out var invite)
                && invite.FieldNetIndex == 31
                && profile.TryField("HTGameState", "racing_ugc_invite_mode_game_data", out var inviteBinding)
                && inviteBinding.Handle == 50
                && profile.TryFieldNetIndex("/Script/HTGame.HTGameState", "CachedUGCTrackModules", out var modules)
                && modules.FieldNetIndex == 33
                && profile.TryField("HTGameState", "cached_ugc_track_modules", out var modulesBinding)
                && modulesBinding.Handle == 54);
            Require(profile.TryField("DamageActor_OneiroiSkill_Traction_C", "spawn_config_id", out var spawnConfig)
                && spawnConfig.Handle == 35 && spawnConfig.Kind == "PropertyString"
                && profile.TryField("DamageActor_OneiroiSkill_Traction_C", "f_trigger_effect_radius", out var effectRadius)
                && effectRadius.Handle == 36 && effectRadius.Kind == "PropertyF32"
                && profile.TryField("DamageActor_OneiroiSkill_Traction_C", "runtime_trigger_duration", out var triggerDuration)
                && triggerDuration.Handle == 37
                && profile.TryFieldNetIndex("/Script/HTGame.HTVehicleComponent", "maintainDiscountFromCitySkill", out var vehicleDiscount)
                && vehicleDiscount.FieldNetIndex == 2
                && profile.TryField("HTVehicleComponent", "maintainDiscountFromCitySkill", out var vehicleHandle)
                && vehicleHandle.Handle == 3 && vehicleHandle.Derived
                && profile.TryField("HTVehicleComponent", "bReplicates", out var vehicleReplicates)
                && vehicleReplicates.Handle == 1 && vehicleReplicates.Derived
                && profile.TryField("HTVehicleComponent", "bIsActive", out var vehicleActive)
                && vehicleActive.Handle == 2 && vehicleActive.Derived
                && profile.TryField("HTAchievementComponent", "bReplicates", out var achievementReplicates)
                && achievementReplicates.Handle == 1 && achievementReplicates.Derived
                && profile.TryField("HTAchievementComponent", "bIsActive", out var achievementActive)
                && achievementActive.Handle == 2 && achievementActive.Derived
                && profile.TryFieldNetIndex("/Script/Engine.ActorComponent", "bReplicates", out var inheritedReplicates)
                && inheritedReplicates.FieldNetIndex == 0 && inheritedReplicates.Checksum is null && inheritedReplicates.Derived
                && profile.TryFieldNetIndex("/Script/Engine.ActorComponent", "bIsActive", out var inheritedActive)
                && inheritedActive.FieldNetIndex == 1 && inheritedActive.Checksum is null && inheritedActive.Derived);
            Require(profile.TryClassNetCache("/Script/HTGame.HTVehicleComponent", out var vehicleCache)
                && vehicleCache.FieldsBase == 2 && vehicleCache.OwnFieldCount == 7
                && !profile.TryClassNetCache("/Script/HTGame.HTAchievementComponent", out _),
                "Vehicle retains its observed cache; Achievement has no own cache and must expose inherited handles only.");
        });
        Check("current stateless challenge carries the native SDK network override", () =>
        {
            var input = new BitWriter();
            input.Bit(false); input.Write(8, 3); input.Write(8, 3); input.Write(8, 0); input.Write(8, 7);
            input.U32(0); input.Write(16, 0);
            var handshake = new StatelessHandshake(profile);
            var reply = handshake.Receive(new(1, 2, new(IPAddress.Loopback, 12345)), input.Buffer.Reader())
                ?? throw new InvalidOperationException("Current-client challenge was not generated.");
            var reader = BitBuffer.FromTerminated(reply.Data).Reader();
            Require(reader.Read(2) == 1 && reader.Read(3) == 2 && reader.Bit() && !reader.Bit());
            Require(reader.Read(8) == 3 && reader.Read(8) == 3 && reader.Read(8) == 1 && reader.Read(8) == 7);
            Require(reader.U32() == 0);
        });
        Check("attribute projection uses observed handles in increasing order", () =>
        {
            var layout = MintServerLayouts.Create("HTAttributeSet", profile);
            Require(layout.MaximumIndex == 198 && layout.Fields.Count == 396
                && layout.Fields.Select(field => field.Handle).SequenceEqual(Enumerable.Range(1, 396).Select(value => (uint)value))
                && layout.Fields.All(field => field.Kind == "PropertyF32"));
            Require(layout["AtkBase.BaseValue"].Handle == 21 && layout["CritBase.BaseValue"].Handle == 25);
            Require(layout["SatietyMax.BaseValue"].Handle == 301 && layout["SatietyMax.CurrentValue"].Handle == 302);
            Require(layout["SuperCritBase.BaseValue"].Handle == 37
                && layout["FixedSuperCritRateBase.BaseValue"].Handle == 41
                && layout["ReactionGuangAnDamageUp.BaseValue"].Handle == 189
                && layout["DamageImmuFist.BaseValue"].Handle == 395);
            layout.Set("AtkBase.BaseValue", 75F);
            var output = new BitWriter(); ReplicationPackets.WriteLayout(output, layout, full: false);
            // Packed handle 21 (0x2a), IEEE-754 75 (0x42960000), terminator 0.
            Require(Convert.ToHexString(output.Buffer.Data) == "2A0000964200" && output.Position == 48);
        });
        Check("actual controller cache bound retains the native plus-one encoding", () =>
        {
            var layout = MintServerLayouts.Create("PlayerControllerBase", profile);
            Require(layout.MaximumIndex == 229);
            var writer = new BitWriter(); writer.Compressed(96, layout.MaximumIndex + 1);
            Require(writer.Position == 8 && writer.Buffer.Data[0] == 96);
            Require(MintServerLayouts.Create("InventoryComponent", profile).MaximumIndex == 12);
        });
        Check("expanded world layouts use current kinds and exact owner classes", () =>
        {
            var player = MintServerLayouts.Create("PlayerState", profile);
            Require(player.MaximumIndex == 907 && player["avatar_id"].Handle == 131);
            Require(player["score"].Handle == 17 && player["score"].Kind == "PropertyF32");
            Require(player["create_role_utc_time"].Handle == 28 && player["create_role_utc_time"].Kind == "PropertyI64");
            Require(player["current_spirit_resource"].Handle == 35 && player["current_spirit_resource"].Kind == "PropertyI32");
            Require(player["camp_plan_names"].Handle == 138
                && player["camp_plan_names"].Kind == "PropertyArray<CampPlanNameData>");
            var campNames = new ReplicatedField("camp_plan_names", "PropertyArray<CampPlanNameData>", 138, 0);
            campNames.Set(new CampPlanNameValue[] { new(UnrealName.Custom("RoomA"), 2, "Plan B") });
            var campWriter = new BitWriter(); ReplicationPackets.WriteProperty(campWriter, campNames);
            var campReader = campWriter.Buffer.Reader();
            Require(campReader.Read(16) == 1 && campReader.Packed() == 1);
            Require(campReader.Packed() == 1 && campReader.Name().Text == "RoomA");
            Require(campReader.Packed() == 2 && unchecked((int)campReader.U32()) == 2);
            Require(campReader.Packed() == 3 && campReader.String() == "Plan B");
            Require(campReader.Packed() == 0 && campReader.Packed() == 0 && campReader.Remaining == 0);
            Require(player["play_time_seconds"].Kind == "PropertyF64");
            Require(player["player_world_time_seconds_delta"].Kind == "PropertyF64");
            var abilities = MintServerLayouts.Create("AbilitySystemComponent", profile);
            Require(abilities.MaximumIndex == 86 && abilities["satiety_change_time"].Kind == "PropertyF64");
            Require(abilities["activatable_abilities"].Handle == 0 && abilities["activatable_abilities"].Index == 7);
            var state = MintServerLayouts.Create("HTGameState", profile);
            Require(state.MaximumIndex == 41 && state["hotta_server_date_time_now"].Kind == "PropertyI64");
            Require(MintServerLayouts.Create("WorldDataLayers", profile).MaximumIndex == 16);
            const string character = "/Game/Blueprints/Character/Player/player_033_adler.player_033_adler_C";
            var pawn = MintServerLayouts.Create("HTPlayerCharacter", profile, character);
            Require(pawn.MaximumIndex == 222 && pawn["fashion_id"].Handle == 95 && pawn["server_ready_flag"].Handle == 94);
            Require(pawn["current_interact_vehicle"].Kind == "PropertyObject"
                && pawn["current_interact_vehicle"].Handle == 107
                && pawn["tps_vehicle_lean_requested"].Handle == 113
                && pawn["tps_ability_facing"].Handle == 115
                && pawn["tps_hip_fire_facing"].Handle == 120,
                "TPS state properties should use the precise client-character replicated handles.");
            Require(profile.TryField("HTPlayerCharacter@" + character, "replicated_tps_vehicle_aim_angles", out var aimAngles)
                && aimAngles.Kind == "PropertyVector2D" && aimAngles.Handle == 114
                && !pawn.Fields.Any(field => field.Name == "replicated_tps_vehicle_aim_angles"),
                "The reflected TPS aim property is retained as evidence but not emitted before its Vector2D NetSerialize is verified.");
            const string chiichan = "/Game/Blueprints/Character/Player/Player_073_Chiichan.Player_073_Chiichan_C";
            Require(profile.TryClassNetCache("/Script/HTGame.HTPlayerCharacter", out var characterCache)
                && characterCache.FieldsBase == 87 && characterCache.OwnFieldCount == 135
                && profile.TryClassNetCache("/Script/HTGame.ChiiChanLogicObj", out var coinCache)
                && coinCache.FieldsBase == 0 && coinCache.OwnFieldCount == 5
                && MintServerLayouts.Create("HTPlayerCharacter", profile, chiichan).MaximumIndex == 222
                && profile.TryReplicationLayout(chiichan, out var chiichanLayout)
                && chiichanLayout.ParentCount == 87 && chiichanLayout.CommandCount == 152
                && profile.TryReplicationLayout("/Game/Blueprints/Weapon/Player/Weapon_Female073_Player.Weapon_Female073_Player_C", out var chiichanWeapon)
                && chiichanWeapon.ParentCount == 13 && chiichanWeapon.CommandCount == 19,
                "The latest dump must expose Chiichan, its weapon, and the 87/152 and 13/19 RepLayouts.");
        });
        Check("unobserved characters fall back cleanly to 1.6.5 Mint template while null and historical 1.5.6 reject uncaptured actors", () =>
        {
            Reject(() => MintServerLayouts.Create("HTPlayerCharacter", profile));
            Reject(() => MintServerLayouts.Create("HTPlayerCharacter", HistoricalClientProfiles.CurrentClient,
                "/Game/Blueprints/Character/Player/Player_039_Fadia.Player_039_Fadia_C"));
            var fallback = MintServerLayouts.Create("HTPlayerCharacter", profile,
                "/Game/Blueprints/Character/Player/Player_039_Fadia.Player_039_Fadia_C");
            Require(fallback.MaximumIndex == 222 && profile.CanStart);
            profile.EnsureReady();
        });
        Check("current ability FastArray selects delta-struct mode and scoped spec handles", () =>
        {
            var layout = MintServerLayouts.Create("AbilitySystemComponent", profile);
            var items = new AbilityArray();
            var spec = MintServerLayouts.Create("GameplayAbilitySpec", profile);
            spec.Set("handle", 10000);
            spec.Set("source_object", new NetworkGuid(26));
            items.Add(spec);
            layout.Set("activatable_abilities", items);
            var writer = new BitWriter();
            ReplicationPackets.WriteProperty(writer, layout["activatable_abilities"]);
            var reader = writer.Buffer.Reader();
            Require(reader.Bit());
            Require(reader.U32() == 1 && reader.U32() == 0 && reader.U32() == 0 && reader.U32() == 1);
            Require(reader.U32() == 1 && reader.Bit());
            Require(reader.Packed() == 1 && reader.U32() == 10000);
            Require(reader.Packed() == 2 && reader.Packed() == 0);
            Require(reader.Packed() == 3 && reader.U32() == 0);
            Require(reader.Packed() == 4 && reader.U32() == 0);
            Require(reader.Packed() == 5 && reader.Packed() == 26);
            Require(reader.Packed() == 6 && reader.Bit());
            Require(reader.Packed() == 7 && reader.Read(16) == 0 && reader.Packed() == 0);
            Require(reader.Packed() == 0 && reader.Remaining == 0);
            layout.Acknowledge();
            writer = new BitWriter();
            ReplicationPackets.WriteProperty(writer, layout["activatable_abilities"]);
            reader = writer.Buffer.Reader();
            Require(reader.Bit() && reader.U32() == 1); // A full snapshot must retain delta-struct mode and header even without a dirty flag.
        });
        Check("Hello accepts the profile NetworkVersion and closes on a mismatch", () =>
        {
            var assets = GameAssets.Load(TestAssets.Directory);
            var config = new MintServerConfiguration { ProtocolProfile = "native-current", PlayerCharacter = "Player_019_Mint" };
            static BitBuffer Hello(uint networkVersion)
            {
                var writer = new BitWriter();
                writer.Write(8, (byte)ControlMessageId.Hello);
                writer.Write(8, 1); writer.U32(networkVersion); writer.String(""); writer.Write(16, 0);
                return writer.Buffer;
            }
            var acceptedOutput = new List<byte[]>();
            using (var world = new MintServerWorld(assets, config, packetProjection: new PlayerPacketProjection()))
            {
                var connection = new MintServerConnection(new(1, 2, new(IPAddress.Loopback, 12471)), 100, 200, acceptedOutput.Add);
                using var session = new MintServerSession(connection, world);
                ControlDispatcher.Dispatch(session, Hello(665400085).Reader());
                Require(!session.CloseRequested, "The observed 1.6.5 Hello NetworkVersion was rejected.");
                connection.Flush();
                Require(acceptedOutput.Count == 1, "The validated Hello did not queue Challenge.");
            }
            using (var world = new MintServerWorld(assets, config, packetProjection: new PlayerPacketProjection()))
            {
                var connection = new MintServerConnection(new(1, 2, new(IPAddress.Loopback, 12472)), 100, 200, _ => { });
                using var session = new MintServerSession(connection, world);
                ControlDispatcher.Dispatch(session, Hello(1039291632).Reader());
                Require(session.CloseRequested, "A stale NetworkVersion must not receive Challenge.");
            }
        });
        Check("current world spawns and emits initialization with an observed character", () =>
        {
            var assets = GameAssets.Load(TestAssets.Directory);
            var config = new MintServerConfiguration { ProtocolProfile = "current", PlayerCharacter = "player_033_adler" };
            var world = new MintServerWorld(assets, config, packetProjection: new PlayerPacketProjection());
            var output = new List<byte[]>();
            var connection = new MintServerConnection(new(1, 2, new(IPAddress.Loopback, 12345)), 100, 200, output.Add);
            var session = new MintServerSession(connection, world);
            session.Login("9_1337"); session.Join();
            var controller = world.ActorObject(connection.Controller);
            var pawn = controller.Layout.Get<NetworkGuid>("pawn");
            Require(world.ActorObject(pawn).Layout.Get<uint>("item_net_id_solt") == 1
                && world.ActorObject(pawn).Layout.Get<uint>("item_net_id_serial") == 1);
            world.Player.AcknowledgePossession(connection.Controller, pawn);
            PlayerInitializationSender.QueueActorItems(world, connection);
            Require(controller.Rpcs.Any(rpc => rpc.Index == profile.Rpc(MintServerRpc.ClientInventoryNotifyMessage)));
            var state = world.ActorObject(controller.Layout.Get<NetworkGuid>("player_state"));
            Require(state.Layout.Get<ulong>("role_id") == 1204UL && state.Layout.Get<string>("str_role_name") == "Molly");
            var components = world.Objects[pawn].Children.Select(child => world.Objects[child].Layout);
            var abilitySystem = components.Single(layout => layout.Name == "AbilitySystemComponent");
            var attributeSet = components.Single(layout => layout.Name == "HTAttributeSet");
            Require(abilitySystem.Get<float>("hp_current") == 1000F && abilitySystem.Get<float>("max_hp") == 1000F
                && abilitySystem.Get<float>("max_hp_temp") == 1000F);
            Require(attributeSet.Get<float>("HPMaxBase.BaseValue") == 1000F
                && attributeSet.Get<float>("HPMaxBase.CurrentValue") == 1000F);
            Require(attributeSet.Fields.Count == 396);
            world.Combat.SetBase(pawn, "SuperCritBase", 0.25);
            Require(attributeSet.Get<float>("SuperCritBase.CurrentValue") == 0.25F
                && attributeSet.Get<float>("SuperCritBase.BaseValue") == 0.25F,
                $"Observed SuperCritBase projection: base={attributeSet.Get<float>("SuperCritBase.BaseValue")}, " +
                $"current={attributeSet.Get<float>("SuperCritBase.CurrentValue")}.");
            var expectedInit = new uint[]
                {
                    profile.Rpc(MintServerRpc.ClientPlayerProperties),
                    profile.Rpc(MintServerRpc.ClientDataLayer),
                    profile.Rpc(MintServerRpc.ClientSubmittedQuest),
                    profile.Rpc(MintServerRpc.ClientQuestInfo)
                }
                .Concat(Enumerable.Repeat(profile.Rpc(MintServerRpc.ClientFunctionUnlock), assets.FunctionActivationIds.Count))
                .Append(profile.Rpc(MintServerRpc.ClientInitialRpcsFinished)).ToArray();
            var postInitAllowed = new HashSet<uint>
            {
                world.Profile.Rpc(MintServerRpc.ClientInitAndReliableLotteryInfo),
                world.Profile.Rpc(MintServerRpc.ClientUpdateSaveChatEmojis),
                world.Profile.Rpc(MintServerRpc.ClientUpdateChatChannelId),
                world.Profile.Rpc(MintServerRpc.Client_Friend_RPC),
            };
            Require(state.Rpcs.Take(expectedInit.Length).Select(rpc => rpc.Index).SequenceEqual(expectedInit)
                && state.Rpcs.Skip(expectedInit.Length).All(rpc => postInitAllowed.Contains(rpc.Index)));
            session.Tick(); connection.Flush();
            Require(output.Count > 6 && output.All(packet => packet.Length <= 1200));
        });
        Check("packed moves update only the possessed pawn and ignore malformed or stale samples", () =>
        {
            var assets = GameAssets.Load(TestAssets.Directory);
            using var world = new MintServerWorld(assets, new() { ProtocolProfile = "current", PlayerCharacter = "player_033_adler" }, packetProjection: new PlayerPacketProjection());
            var connection = new MintServerConnection(new(1, 2, new(IPAddress.Loopback, 12345)), 100, 200, _ => { });
            var session = new MintServerSession(connection, world);
            session.Login("9_1337"); session.Join();
            var pawn = world.ActorObject(connection.Controller).Layout.Get<NetworkGuid>("pawn");
            var actor = world.Actors[pawn];
            var start = actor.Position;
            var landing = new UnrealVector(start.X + 5, start.Y - 3, start.Z - 20);
            var packet = PackedMove(1, landing);
            var decoded = CurrentPackedMovement.Read(packet.Reader());
            Require(decoded.Timestamp == 1 && decoded.Location == landing && decoded.MovementMode == 3
                && decoded.Rotation == new UnrealRotation(0, 90, 0) && decoded.Velocity == new UnrealVector(10, -20, 0));
            Require(CurrentPackedMovement.Read(PackedMove(1, landing, based: true).Reader()).MovementBase == new NetworkGuid(8));
            Require(!CurrentPackedMovement.Read(PackedMove(1, landing, based: true, basisGuid: 0).Reader()).MovementBase.Valid);
            Reject(() => CurrentPackedMovement.Read(PackedMove(float.NaN, landing).Reader()));

            void Receive(NetworkGuid owner, BitBuffer bits) => RpcDispatcher.Dispatch(session, owner,
                actor.Archetype, profile.Rpc(MintServerRpc.ServerMovePacked), bits.Reader());
            Receive(pawn, packet);
            Require(actor.Position == start && world.Player.LastMove == null);
            world.Player.AcknowledgePossession(connection.Controller, pawn);
            Receive(connection.Controller, packet);
            Receive(pawn, packet with { Length = packet.Length - 1 });
            Require(actor.Position == start && world.Player.LastMove == null);
            Receive(pawn, packet);
            Require(actor.Position == landing && world.Player.LastMove == decoded);
            Receive(pawn, PackedMove(1, start));
            Receive(pawn, PackedMove(0.5F, start));
            Require(actor.Position == landing && world.Player.LastMove == decoded);
        });
        Check("inventory RPC uses the generic struct sequence and observed field index", () =>
        {
            var rpc = InventoryRpcPackets.Inventory("1033", 1, 1, profile);
            var reader = rpc.Data.Reader();
            Require(rpc.Index == 6 && reader.Bit() && reader.Read(16) == 1);
            Require(reader.Name() == UnrealName.Custom("1033") && reader.U32() == 1 && reader.U32() == 1);
            Require(reader.Remaining == 0);
        });
        Check("inventory initialization loads complete details for distinct character items", () =>
        {
            var items = new CharacterInventoryItem[]
            {
                new("1033", 1, 1, 11, 1234, "DefaultFashion", -1),
                new("1019", 7, 8, 23, 5678, "SavedFashion", 2)
            };
            var rpc = InventoryRpcPackets.InitialInventoryItems(new(28), items, profile);
            var outer = rpc.Data.Reader();
            Require(rpc.Index == profile.Rpc(MintServerRpc.ClientInventoryNotifyMessage) && outer.Bit() && outer.Packed() == 28);
            Require(outer.Bit() && outer.Read(7) == 3 && outer.Bit());
            var payloadLen = checked((int)outer.Read(16));
            var payload = outer.Bytes(payloadLen);
            Require(!outer.Bit() && outer.Remaining == 0);
            var reader = InventoryPayloadCodec.DecodeUncompressed(payload).Reader();
            Require(reader.Read(16) == 2);
            foreach (var item in items)
            {
                Require(reader.Name() == UnrealName.Custom(item.ItemId) && reader.U32() == item.Slot && reader.U32() == item.Serial);
                Require(reader.Read(64) == 1 && reader.U32() == 0 && reader.Read(64) == 0 && reader.Read(64) == 0);
                Require(reader.Read(16) == 1);
                Require(reader.U32() == item.Level && reader.U32() == 0);
                Require(reader.U32() == 0 && reader.U32() == 0 && reader.U32() == 0);
                Require(reader.F32() == 1 && reader.F32() == 1000 && reader.F32() == 100);
                Require(reader.F32() == 0 && reader.F32() == 100);
                Require(reader.F64() == 0 && reader.F32() == 100 && !reader.Bit());
                Require(reader.U32() == item.Experience);
                for (var i = 0; i < 6; i++) Require(reader.Read(16) == 0);
                // 1.6.5 StolenAbilityNetInfo: 2x empty SoftObjectPath (FString SaveNum=0 at EngineNetVer=28) + float TargetAtk.
                for (var s = 0; s < 2; s++) Require(reader.U32() == 0);
                Require(reader.F32() == 0);
                Require(reader.Read(16) == 0 && reader.Read(16) == 0 && reader.Read(16) == 1);
                Require(reader.Name() == UnrealName.Custom(item.FashionId) && unchecked((int)reader.U32()) == item.DyeId);
                Require(reader.Read(16) == 0 && reader.Read(16) == 0 && reader.Read(16) == 0);
                for (var i = 0; i < 4; i++) Require(reader.U32() == 0);
                for (var i = 0; i < 5; i++) Require(reader.Read(16) == 0);
                Require(reader.F64() == 0 && reader.Read(64) == 0 && !reader.Bit() && reader.U32() == 0);
                Require(reader.String() == "");
            }
            Require(reader.Remaining == 0);
        });
        Check("character initialization projects every saved character without changing the save", () =>
        {
            var directory = Directory.CreateTempSubdirectory("mintserver-character-page-");
            try
            {
                using var database = new MintServerDatabase(Path.Combine(directory.FullName, "players.sqlite3"));
                var account = database.RegisterPhone("13800000001", Encoding.UTF8.GetBytes("test-password"), true, out _)
                    ?? throw new InvalidDataException("Missing test account");
                var assets = GameAssets.Load(TestAssets.Directory);
                var persistence = new PlayerPersistence(database, assets, account.UserId, "player_033_adler");
                persistence.Update(data =>
                {
                    data.Characters[0].Level = 11;
                    data.Characters[0].Experience = 1234;
                    data.Characters[0].FashionId = "SavedFashion";
                    data.Characters[0].DyeId = 2;
                    data.Characters.Add(new() { Key = "Player_019_Mint", Slot = 7, Serial = 8, Level = 23, Experience = 5678 });
                });
                var before = persistence.Snapshot;
                using var world = new MintServerWorld(assets, new() { ProtocolProfile = "current", PlayerCharacter = "player_033_adler" }, packetProjection: new PlayerPacketProjection());
                var connection = new MintServerConnection(new(1, 2, new(IPAddress.Loopback, 12345)), 100, 200, _ => { });
                world.Player.LoadAccount(database, account.UserId);
                var session = new MintServerSession(connection, world);
                session.Login("9_test"); session.Join();
                PlayerInitializationSender.QueueActorItems(world, connection);
                var actual = world.ActorObject(connection.Controller).Rpcs.Single(rpc => rpc.Index == profile.Rpc(MintServerRpc.ClientInventoryNotifyMessage)).Data;
                var inventory = world.Objects.Single(pair => pair.Value.Layout.Name == "InventoryComponent").Key;
                var expected = InventoryRpcPackets.InitialInventoryItems(inventory,
                    [new("1033", 1, 1, 11, 1234, "SavedFashion", 2), new("1019", 7, 8, 23, 5678, "DefaultFashion", -1)], profile).Data;
                Require(actual.Length == expected.Length && actual.Data.SequenceEqual(expected.Data));
                var after = database.LoadPlayer(account.UserId) ?? throw new InvalidDataException("Missing saved player");
                Require(after.Revision == before.Revision && after.Characters[0].Experience == 1234 && after.Characters[1].Serial == 8);
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        });
        Check("current quest initialization appends one native bool bit", () =>
        {
            var sequence = PlayerRpcPackets.Initialization(profile).ToArray();
            Require(sequence.Select(rpc => rpc.Index).SequenceEqual(new uint[]
            {
                profile.Rpc(MintServerRpc.ClientDataLayer),
                profile.Rpc(MintServerRpc.ClientSubmittedQuest),
                profile.Rpc(MintServerRpc.ClientQuestInfo),
                profile.Rpc(MintServerRpc.ClientInitialRpcsFinished)
            }));
            var quest = sequence[2].Data.Reader();
            Require(quest.Bit() && quest.Read(16) == 0);
            for (var i = 0; i < 5; i++) Require(!quest.Bit());
            Require(quest.Remaining == 0 && sequence[2].Data.Length == 22);
            var layer = sequence[0].Data.Reader();
            Require(layer.Bit() && layer.Read(16) == 0 && layer.U32() == 0 && layer.U32() == 43 && layer.Remaining == 0);
        });
        Check("new double and signed-time encoders preserve 64-bit values", () =>
        {
            var state = MintServerLayouts.Create("PlayerState", profile);
            state.Set("play_time_seconds", 1234.5D);
            var bytes = new BitWriter(); ReplicationPackets.WriteProperty(bytes, state["play_time_seconds"]);
            Require(bytes.Position == 64 && bytes.Buffer.Reader().F64() == 1234.5D);
            var gameState = MintServerLayouts.Create("HTGameState", profile);
            gameState.Set("hotta_server_date_time_now", -1L);
            bytes = new BitWriter(); ReplicationPackets.WriteProperty(bytes, gameState["hotta_server_date_time_now"]);
            Require(bytes.Position == 64 && bytes.Buffer.Reader().Read(64) == ulong.MaxValue);
        });
        Check("profile selection is explicit and rejects unknown builds", () =>
        {
            Require(ReferenceEquals(profile, MintServerProtocolProfiles.Select("current")));
            Require(ReferenceEquals(profile, MintServerProtocolProfiles.Select(profile.Id)));
            Require(ReferenceEquals(MintServerProtocolProfiles.Client165, MintServerProtocolProfiles.Select(profile.ClientSha256!)));
            Reject(() => MintServerProtocolProfiles.Select("unknown-client"));
            var before = MintServerLayouts.Create("HTAttributeSet", ReferenceProtocol.Profile)["atk_base"].Handle;
            _ = MintServerLayouts.Create("HTAttributeSet", profile);
            Require(before == 17 && MintServerLayouts.Create("HTAttributeSet", ReferenceProtocol.Profile)["atk_base"].Handle == 17);
        });
        Check("current GameSDK login accepts confirmed appended optional fields", () =>
        {
            object?[] fields = ["current", "test", "", 0, "", "", "", "", "", "", "", "", "", "Windows",
                1U, 2U, 3U, "extension"];
            var payload = FlatTable.Build(fields);
            GameSdkPackets.ValidateLogin(payload, profile);
            GameSdkPackets.ValidateLogin(FlatTable.Build(fields[..14]), profile);
            Require(new FlatTable(payload).String(17) == "extension");
            var frame = GameSdkPackets.Frame(1106, payload);
            var parsed = GameSdkPackets.Parse(frame[4..]);
            Require(parsed.MessageId == 1106 && parsed.Payload.SequenceEqual(payload));
        });
        Check("current Hotta container encodes both routing flags before owner", () =>
        {
            var assets = GameAssets.Load(TestAssets.Directory);
            var rpc = PlayerRpcPackets.PlayerProperties(new(26), assets, profile);
            Require(rpc.Index == profile.Rpc(MintServerRpc.ClientPlayerProperties));
            var reader = rpc.Data.Reader();
            Require(reader.Bit() && reader.Read(16) == 1 && reader.Read(2) == 0);
            Require(reader.U32() == 0 && reader.Packed() == 26);
            Require(reader.U32() == MintServerLayouts.HottaProperties.Length);
        });
        Check("current UI unlock payload contains complete FNames and disabling only clears that property", () =>
        {
            var assets = GameAssets.Load(TestAssets.Directory);
            Require(assets.FunctionIds.Contains("Friend", StringComparer.Ordinal)
                && assets.FunctionActivationIds.Contains("Friend", StringComparer.Ordinal));
            Dictionary<string, byte[]> ReadProperties(BitBuffer packet, uint owner)
            {
                var reader = packet.Reader();
                Require(reader.Bit() && reader.Read(16) == 1 && reader.Read(2) == 0);
                Require(reader.U32() == 0 && reader.Packed() == owner);
                var count = reader.U32();
                var properties = new Dictionary<string, byte[]>(StringComparer.Ordinal);
                for (var i = 0; i < count; i++)
                {
                    var name = reader.Name().Text ?? throw new InvalidDataException("Expected custom property name");
                    properties.Add(name, reader.Bytes(checked((int)reader.U32())));
                    Require(reader.U32() == 0);
                }
                Require(reader.Remaining == 0);
                return properties;
            }
            foreach (var showAll in new[] { true, false })
            {
                var config = new MintServerConfiguration { PlayerCharacter = "player_033_adler", ShowAllGameUi = showAll };
                using var world = new MintServerWorld(assets, config, packetProjection: new PlayerPacketProjection());
                var connection = new MintServerConnection(new(1, 2, new(IPAddress.Loopback, 12345)), 100, 200, _ => { });
                var session = new MintServerSession(connection, world);
                session.Login("ui-fixture"); session.Join();
                PlayerInitializationSender.QueueActorItems(world, connection);
                var owner = world.Player.GetActorItemsSnapshot().State;
                var packet = world.ActorObject(owner).Rpcs.Single(rpc => rpc.Index == profile.Rpc(MintServerRpc.ClientPlayerProperties));
                var properties = ReadProperties(packet.Data, owner.Value);
                var names = new BitReader(properties["FunctionUnlockArray"]);
                Require(names.Read(16) == (showAll ? (ulong)assets.FunctionIds.Count : 0));
                if (showAll)
                {
                    foreach (var id in assets.FunctionIds)
                    {
                        Require(!names.Bit() && names.String() == id && names.U32() == 0);
                    }
                }
                Require(names.Remaining < 8 && names.Read(names.Remaining) == 0);
                var defaults = ReadProperties(PlayerRpcPackets.PlayerProperties(owner, assets, world.Profile).Data, owner.Value);
                foreach (var (name, value) in properties.Where(pair => pair.Key != "FunctionUnlockArray"))
                {
                    Require(defaults[name].SequenceEqual(value));
                }
                if (showAll)
                {
                    Require(properties["FunctionUnlockArray"].SequenceEqual(defaults["FunctionUnlockArray"]));
                }
            }
        });
        Console.WriteLine($"[RESULT] Current client {count} passed, 0 failed; real client not exercised");
    }

    private static BitBuffer PackedMove(float time, UnrealVector location, bool based = false, uint basisGuid = 8)
    {
        var body = new BitWriter();
        void Sample(float timestamp)
        {
            body.Rotation(new(0, 90, 0));
            body.PackedVector(new(10, -20, 0), 10);
            body.F32(timestamp);
            body.PackedVector(new(1, 0, 0), 10);
            body.PackedVector(location, 100);
            body.Rotation(new(0, 180, 0));
            body.Bit(false);
            body.Bit(based);
            if (based) body.Packed(basisGuid);
            body.Bit(false);
            body.Bit(true); body.Write(8, 3);
        }
        Sample(time);
        body.Bit(true); body.Bit(false); Sample(0.75F); // Pending move.
        body.Bit(true); Sample(0.25F); // Old move must not overwrite the latest sample.
        body.Bit(false);
        var packet = new BitWriter();
        packet.Bit(true);
        packet.Packed((uint)body.Position);
        packet.Bits(body.Buffer);
        return packet.Buffer;
    }
}
