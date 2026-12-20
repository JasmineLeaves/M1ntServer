using System.Text.Json;
using MintServer.Configuration;
using MintServer.Database;
using MintServer.NteProtocol;
using MintServer.GameServer.Game.MintServer.State;

namespace MintServer.Tests;

internal static class ClientVersionTests
{
    public static void Run()
    {
        var count = 0;
        void Check(string name, Action test)
        {
            test();
            count++;
            Console.WriteLine($"[PASS] Client version {name}");
        }
        static void Require(bool condition)
        {
            if (!condition) throw new InvalidOperationException("Client version assertion failed.");
        }

        Check("new defaults select the 1.6.5 native profile and observed Mint character", () =>
        {
            var config = new MintServerConfiguration();
            var profile = MintServerProtocolProfiles.Select(config.ProtocolProfile);
            Require(config.ProtocolProfile == MintServerConfiguration.DefaultProtocolProfile);
            Require(profile == MintServerProtocolProfiles.NativeClient && profile.CanStart);
            Require(profile.ClientVersion == MintServerProtocol.ClientVersion && profile.ClientVersion == "1.6.5");
            Require(profile.NetworkVersion == 665400085 && !profile.UsesReferenceLayouts);
            Require(config.PlayerCharacter == MintServerConfiguration.DefaultPlayerCharacter && config.PlayerCharacter == "Player_019_Mint");
            Require(!config.NativeLoginEnabled);
            Require(new PlayerData().AvatarId == PlayerData.DefaultAvatarId && PlayerData.DefaultAvatarId == "1019");
        });
        Check("show-all-game-UI setting defaults on and remains configurable", () =>
        {
            var oldConfig = JsonSerializer.Deserialize<MintServerConfiguration>("{}")
                ?? throw new InvalidDataException("Empty configuration");
            var disabledConfig = JsonSerializer.Deserialize<MintServerConfiguration>("{\"ShowAllGameUi\":false}")
                ?? throw new InvalidDataException("Empty configuration");
            Require(oldConfig.ShowAllGameUi && !disabledConfig.ShowAllGameUi);
        });
        Check("release-version alias selects the same source-bound current profile", () =>
        {
            Require(MintServerProtocolProfiles.Select(MintServerProtocol.ClientVersion) == MintServerProtocolProfiles.NativeClient);
            Require(MintServerProtocolProfiles.Select(MintServerProtocol.ClientVersion, true) == MintServerProtocolProfiles.NativeClient);
            Require(MintServerProtocolProfiles.NativeClient.ClientSha256 == MintServerProtocolProfiles.CurrentClient.ClientSha256);
        });
        Check("historical 1.5.13 metadata remains only as an offline reference profile", () =>
        {
            var profile = HistoricalClientProfiles.Client1513;
            Require(profile.ClientVersion == "1.5.13" && profile.NetworkVersion == 1039291632);
            Require(profile.TryServerRpc("PlayerState", 497, out var heartbeat) && heartbeat == MintServerRpc.ServerHeartbeat);
            Require(profile.TryHandle("HTGameState", "hotta_server_date_time_now", out var now) && now == 24);
            Require(profile.TryLayoutBound("PlayerState", out var bound) && bound == 882);
            Require(!profile.TryLayoutBound("GameplayAbilitySpec", out _) && !profile.CanStart);
            var element = MintServerLayouts.Create("GameplayAbilitySpec", profile);
            Require(element.MaximumIndex == 0 && element.Fields.Select(field => field.Handle).SequenceEqual(
                new uint[] { 1, 2, 3, 4, 5, 6, 7 }) && element.Fields.All(field => field.Index == 0));
            var abilities = MintServerLayouts.Create("AbilitySystemComponent", profile)["activatable_abilities"];
            Require(abilities.Index == 7 && abilities.Kind == "FastArraySerializerClassic<GameplayAbilitySpec>");
        });
        Check("1.6.5 exposes verified metadata, NetworkVersion and is ready for startup", () =>
        {
            var profile = MintServerProtocolProfiles.Select("1.6.5");
            Require(profile == MintServerProtocolProfiles.Select("1.6.5", true));
            Require(profile == MintServerProtocolProfiles.Select("native-6417e7c8dbfb"));
            Require(profile == MintServerProtocolProfiles.Select("6417e7c8dbfb69ffe097acbb42ff972a19f5b330e6c160a8e1782a903dcb35e3"));
            Require(profile.ClientVersion == "1.6.5" && profile.NetworkVersion == 665400085);
            Require(profile.Rpc(MintServerRpc.ClientInitAndReliableLotteryInfo) > 0 && profile.CanStart);
            Require(profile.TryServerRpc("PlayerState", 512, out var heartbeat) && heartbeat == MintServerRpc.ServerHeartbeat);
            Require(profile.TryHandle("HTGameState", "hotta_server_date_time_now", out var now) && now == 24);
            Require(profile.TryLayoutBound("PlayerState", out var bound) && bound == 907);
            Require(profile.TryClassNetCache("/Script/HTGame.HTPlayerState", out var playerCache)
                && playerCache.FieldsBase == 29 && playerCache.OwnFieldCount == 878 && playerCache.ExclusiveEnd == 907);
            Require(profile.TryReplicationLayout("/Game/Blueprints/Share/Character/Player/BP_PlayerStateBase.BP_PlayerStateBase_C", out var stateLayout)
                && stateLayout.ParentCount == 155 && stateLayout.CommandCount == 355);
            foreach (var (owner, field, index) in new[]
            {
                ("/Script/Engine.PlayerState", "Score", 11U),
                ("/Script/HottaFramework.HottaPlayerState", "CreateRoleUtcTime", 22U),
                ("/Script/HTGame.HTPlayerState", "CurrentSpiritResource", 29U),
                ("/Script/HTGame.HTPlayerState", "CampPlanNames", 105U),
            })
                Require(profile.TryFieldNetIndex(owner, field, out var observed) && observed.FieldNetIndex == index);
            Require(profile.TryLayoutBound("HTPlayerCharacter@/Game/Blueprints/Character/Player/Player_019_Mint.Player_019_Mint_C", out var mintBound) && mintBound == 222);
            Require(profile.TryLayoutBound("WeaponBase@/Game/Blueprints/Weapon/Player/Weapon_Player_Mint_2.Weapon_Player_Mint_2_C", out var mintWeaponBound) && mintWeaponBound == 13);
            Require(profile.TryLayoutBound("WeaponBase@/Game/Blueprints/Weapon/Player/Weapon_Player_Adler.Weapon_Player_Adler_C", out var adlerWeaponBound) && adlerWeaponBound == 13);
            Require(profile.TryLayoutBound("WeaponBase@/Game/sequence_pack/SkillsAnimation_Live/haniel/Weapon_Player_Haniel_2.Weapon_Player_Haniel_2_C", out var hanielWeaponBound) && hanielWeaponBound == 13);
            Require(profile.TryLayoutBound("WeaponBase@/Game/Blueprints/Weapon/Player/Weapon_Female051_Player.Weapon_Female051_Player_C", out var femaleWeaponBound) && femaleWeaponBound == 13);
            profile.EnsureLayoutClass("WeaponBase", "/Game/Blueprints/Weapon/Player/Weapon_Player_Mint_2.Weapon_Player_Mint_2_C");
            profile.EnsureReady();
            var expectedPlayerStateRpcs = new (MintServerRpc Rpc, uint Index, bool Server)[]
            {
                (MintServerRpc.ClientBeginGameplayTrialTransition, 228, false),
                (MintServerRpc.ClientCampPlanOpResult, 233, false),
                (MintServerRpc.ClientCancelGameplayTrialTransition, 234, false),
                (MintServerRpc.ClientEquipmentRpc, 290, false),
                (MintServerRpc.ClientFinishGameplayEntranceUnload, 299, false),
                (MintServerRpc.ClientFinishGameplayTrialTransition, 300, false),
                (MintServerRpc.ClientGangChaseSpawnManagerByWave, 311, false),
                (MintServerRpc.ClientPaintingRewardResult, 365, false),
                (MintServerRpc.ClientResetGameplayTrialContext, 405, false),
                (MintServerRpc.ClientRoomNpcCommonBehaviorFun, 414, false),
                (MintServerRpc.ClientSetCampPlanName, 425, false),
                (MintServerRpc.ClientSyncGameplayExit, 463, false),
                (MintServerRpc.ServerConfirmGameplayTrialExit, 617, true),
                (MintServerRpc.ServerEquipmentRpc, 656, true),
                (MintServerRpc.ServerRegisterGameplayEntranceVisit, 747, true),
                (MintServerRpc.ServerReleaseGangChaseNpc, 748, true),
                (MintServerRpc.ServerRequestGameplayExitSync, 769, true),
                (MintServerRpc.ServerRequestGangChaseSpawnManager, 770, true),
                (MintServerRpc.ServerRoomNpcCommonBehaviorFun, 791, true),
                (MintServerRpc.ServerSetCampPlanName, 812, true),
                (MintServerRpc.ServerSetFormationPersistent, 825, true),
                (MintServerRpc.ServerSubmitPaintingCompletion, 867, true),
            };
            foreach (var (rpc, index, server) in expectedPlayerStateRpcs)
            {
                Require(profile.TryRpc(rpc, out var actual) && actual == index);
                Require(profile.TryServerRpc("PlayerState", index, out var routed) == server
                    && (!server || routed == rpc));
            }
            var element = MintServerLayouts.Create("GameplayAbilitySpec", profile);
            Require(element.MaximumIndex == 0 && element.Fields.Select(field => field.Handle).SequenceEqual(
                new uint[] { 1, 2, 3, 4, 5, 6, 7 }) && element.Fields.All(field => field.Index == 0));
            var abilities = MintServerLayouts.Create("AbilitySystemComponent", profile)["activatable_abilities"];
            Require(abilities.Index == 7 && abilities.Kind == "FastArraySerializer<GameplayAbilitySpec>");
        });
        Check("retired 1.3.10, 1.5.6, 1.5.13 and 1.5.14 protocols are rejected as runtime profiles", () =>
        {
            foreach (var retired in new[]
            {
                "1.3.10", "1.5.6", "64ed3cae0b5f", "native-64ed3cae0b5f",
                "64ed3cae0b5fc61f3b56cdd933b4807cb23f0ec7913590db60d1a8642de2dfec",
                "1.5.13", "native-c3d9eecfb185",
                "c3d9eecfb1854cb22e83c05ac592786123a06a573e3b73eea6f3a4dbc7bd0ff3",
                "1.5.14", "8cc26492f4d7", "native-8cc26492f4d7",
                "8cc26492f4d76a8cf4761eb8b13f853582b5feb02b86eeaca692a48c1f640657"
            })
            {
                try { _ = MintServerProtocolProfiles.Select(retired); throw new InvalidOperationException($"Retired protocol {retired} was not rejected."); }
                catch (InvalidDataException exception) when (exception.Message.Contains("no longer supported", StringComparison.Ordinal)) { }
            }
        });
        Check("existing legacy configuration bytes are not migrated or overwritten", () =>
        {
            var directory = Path.Combine(Path.GetTempPath(), "mintserver-version-config-" + Guid.NewGuid());
            Directory.CreateDirectory(directory);
            try
            {
                var path = Path.Combine(directory, "existing.json");
                File.WriteAllText(path, "{\"ProtocolProfile\":\"1.3.10\",\"PlayerCharacter\":\"Player_039_Fadia\"}\n");
                var before = File.ReadAllBytes(path);
                var config = MintServerConfiguration.Load(path);
                Require(config.ProtocolProfile == "1.3.10" && config.PlayerCharacter == "Player_039_Fadia");
                Require(File.ReadAllBytes(path).SequenceEqual(before));

                var newPath = Path.Combine(directory, "new.json");
                var created = MintServerConfiguration.Load(newPath);
                using var json = JsonDocument.Parse(File.ReadAllBytes(newPath));
                Require(json.RootElement.GetProperty("ProtocolProfile").GetString() == MintServerConfiguration.DefaultProtocolProfile);
                Require(json.RootElement.GetProperty("ShowAllGameUi").GetBoolean());
                Require(created.PlayerCharacter == MintServerConfiguration.DefaultPlayerCharacter);
            }
            finally { Directory.Delete(directory, recursive: true); }
        });
        Check("rename keeps existing config and database paths without rewriting them", () =>
        {
            var directory = Directory.CreateTempSubdirectory("mintserver-rename-");
            var originalDirectory = Environment.CurrentDirectory;
            try
            {
                Environment.CurrentDirectory = directory.FullName;
                const string legacyConfig = "Config/EbonCore.json";
                const string legacyDatabase = "PlayerData/EbonCore.sqlite3";
                const string legacyJson = "{\"AssetsPath\":\"EbonCoreAssets\"}\n";
                Require(MintServerConfiguration.DefaultConfigPath() == "Config/MintServer.json");
                Directory.CreateDirectory("Config");
                Directory.CreateDirectory("PlayerData");
                File.WriteAllText(legacyConfig, legacyJson);
                File.WriteAllText(legacyDatabase, "placeholder");
                Require(MintServerConfiguration.DefaultConfigPath() == legacyConfig);
                var config = MintServerConfiguration.Load(legacyConfig);
                Require(config.EffectiveDatabasePath == legacyDatabase);
                Require(config.AssetDirectory == Path.Combine(AppContext.BaseDirectory, "Resources"));
                Require(File.ReadAllText(legacyConfig) == legacyJson && File.ReadAllText(legacyDatabase) == "placeholder");
                File.WriteAllText("Config/MintServer.json", "{}");
                File.WriteAllText(config.DatabasePath, "new placeholder");
                Require(MintServerConfiguration.DefaultConfigPath() == "Config/MintServer.json");
                Require(config.EffectiveDatabasePath == config.DatabasePath);
                config.DatabasePath = "PlayerData/custom.sqlite3";
                Require(config.EffectiveDatabasePath == config.DatabasePath);
            }
            finally
            {
                Environment.CurrentDirectory = originalDirectory;
                directory.Delete(recursive: true);
            }
        });
        Check("explicit presets retain their own protocol and authentication behavior", () =>
        {
            var symphonic = new MintServerConfiguration();
            symphonic.ApplySymphonicPreset();
            Require(MintServerProtocolProfiles.Select(symphonic.ProtocolProfile) == MintServerProtocolProfiles.CurrentClient);
            Require(MintServerProtocolProfiles.CurrentClient.NetworkVersion == 0);
            Require(MintServerProtocolProfiles.CurrentClient.ClientVersion == MintServerProtocol.ClientVersion);
            var native = new MintServerConfiguration();
            native.ApplyNativeLoginPreset();
            Require(native.NativeLoginEnabled && MintServerProtocolProfiles.Select(native.ProtocolProfile) == MintServerProtocolProfiles.NativeClient);
        });
        Console.WriteLine($"[RESULT] Client version {count} passed, 0 failed");
    }
}
