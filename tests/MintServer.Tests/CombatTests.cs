using System.Net;
using MintServer.Configuration;
using MintServer.Database;
using MintServer.GameServer.Game.MintServer;
using MintServer.GameData.Catalogs;
using MintServer.GameData.Loaders;
using MintServer.GameServer.Game.MintServer.Player;
using MintServer.GameServer.Game.MintServer.State;
using MintServer.GameServer.Server.MintServer;
using MintServer.GameServer.Server.Packet.Recv;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;

namespace MintServer.Tests;

internal static class CombatTests
{
    private sealed class Clock : TimeProvider
    {
        public double Seconds { get; set; }
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => checked((long)(Seconds * 1000));
    }

    public static void Run()
    {
        var count = 0;
        void Check(string name, Action action) { action(); count++; Console.WriteLine("[PASS] Combat " + name); }
        static void Require(bool condition, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(condition))] string? expression = null)
        {
            if (!condition) throw new InvalidOperationException("Combat assertion failed: " + expression);
        }
        static CombatService Create(Clock clock, params EffectDefinition[] effects)
        {
            var service = new CombatService(new CombatCatalog(effects.ToDictionary(effect => effect.Id),
                new Dictionary<string, AbilityCombatDefinition>(), []), clock);
            service.Register(new(100), new Dictionary<string, double> { ["Health"] = 100, ["HealthMax"] = 100, ["Attack"] = 10, ["Shield"] = 20, ["Charge"] = 40 });
            service.Register(new(102), new Dictionary<string, double> { ["Health"] = 100, ["HealthMax"] = 100, ["Attack"] = 10, ["Shield"] = 0 });
            return service;
        }
        Check("trusted damage consumes shield, clamps health, deduplicates hits and reports death once", () =>
        {
            var service = Create(new());
            var deaths = 0;
            service.Died += _ => deaths++;
            var first = service.Damage(new(102), new(100), 30, 1);
            Require(first.Absorbed == 20 && first.HealthLost == 10 && service.Attribute(new(100), "Health") == 90);
            Require(service.Damage(new(102), new(100), 30, 1).HealthLost == 0);
            Require(service.Heal(new(100), 999) == 10);
            Require(service.Damage(new(102), new(100), 999, 2).Killed && deaths == 1);
            Require(!service.Damage(new(102), new(100), 999, 3).Killed && deaths == 1);
        });
        Check("timed modifiers stack, refresh and revert without changing base values", () =>
        {
            var clock = new Clock();
            var buff = Effect("attack", EffectDuration.Timed, 5, modifiers: [new("Attack", EffectModifierOperation.AddBase, 3)]);
            var service = Create(clock, buff);
            Require(service.TryApplyEffect(new(100), new(102), buff.Id, out var id));
            Require(service.Attribute(new(102), "Attack") == 13);
            clock.Seconds = 3;
            Require(service.TryApplyEffect(new(100), new(102), buff.Id, out var again) && again == id);
            Require(service.Attribute(new(102), "Attack") == 16 && service.Effects(new(102)).Single().Stacks == 2);
            clock.Seconds = 7; service.Tick();
            Require(service.Attribute(new(102), "Attack") == 16);
            clock.Seconds = 8; service.Tick();
            Require(service.Attribute(new(102), "Attack") == 10 && service.Effects(new(102)).Count == 0);
        });
        Check("periodic effects tick at due times and stop after expiry", () =>
        {
            var clock = new Clock();
            var dot = Effect("dot", EffectDuration.Timed, 3, period: 1,
                modifiers: [new("Health", EffectModifierOperation.AddBase, -10)]);
            var service = Create(clock, dot);
            Require(service.TryApplyEffect(new(100), new(102), dot.Id, out _));
            Require(service.Attribute(new(102), "Health") == 90);
            clock.Seconds = 2.5; service.Tick();
            Require(service.Attribute(new(102), "Health") == 70);
            clock.Seconds = 4; service.Tick();
            Require(service.Attribute(new(102), "Health") == 60 && service.Effects(new(102)).Count == 0);
        });
        Check("immunity tags block damage and removing a buff restores damage", () =>
        {
            var immunity = Effect("immune", EffectDuration.Infinite, 0, tags: ["State.Property.ImmuneDamage"]);
            var service = Create(new(), immunity);
            Require(service.TryApplyEffect(new(102), new(102), immunity.Id, out var id));
            Require(service.Damage(new(100), new(102), 10, 1).HealthLost == 0);
            service.RemoveEffect(new(102), id);
            Require(service.Damage(new(100), new(102), 10, 1).HealthLost == 10);
        });
        Check("resolved cooldown and cost are checked before committing and timers expire", () =>
        {
            var clock = new Clock();
            var ability = new AbilityDefinition("/Game/A", "Default__A_C", 2)
            { Action = new(AbilityActionKind.Skill, "Default", new HashSet<string> { "Default" }) };
            var definition = new AbilityCombatDefinition("/Game/A.A_C", 3, new HashSet<string> { "CoolDown.Skill" },
                [new("Charge", EffectModifierOperation.AddBase, -10)], [], [], new Dictionary<string, IReadOnlyList<string>>());
            var service = new CombatService(new CombatCatalog(new Dictionary<string, EffectDefinition>(),
                new Dictionary<string, AbilityCombatDefinition> { [definition.Id] = definition }, []), clock);
            service.Register(new(100), new Dictionary<string, double> { ["Health"] = 100, ["Charge"] = 15 });
            Require(service.CanActivate(new(100), ability));
            service.CommitKnownAbilityValues(new(100), ability);
            Require(service.Attribute(new(100), "Charge") == 5 && service.CooldownRemaining(new(100), "CoolDown.Skill") == 3);
            Require(!service.CanActivate(new(100), ability));
            clock.Seconds = 4; service.Tick();
            Require(service.CooldownRemaining(new(100), "CoolDown.Skill") == 0 && !service.CanActivate(new(100), ability));
            service.SetBase(new(100), "Charge", 20);
            Require(service.CanActivate(new(100), ability));
        });
        Check("aggregate costs, unknown costs and missing cooldowns reject before any mutation", () =>
        {
            var clock = new Clock();
            var ability = new AbilityDefinition("/Game/A", "Default__A_C", 2);
            var definition = new AbilityCombatDefinition(ability.ReflectedClass, 3, new HashSet<string> { "CoolDown.Skill" },
                [new("Charge", EffectModifierOperation.AddBase, -10), new("Charge", EffectModifierOperation.AddBase, -8)],
                [], [], new Dictionary<string, IReadOnlyList<string>>());
            var rules = new Dictionary<string, AbilityCombatDefinition> { [definition.Id] = definition };
            var service = new CombatService(new CombatCatalog(new Dictionary<string, EffectDefinition>(), rules, []), clock,
                (source, id) => source == new NetworkGuid(100) && id == "A" ? 2u : null);
            NetworkGuid actor = new(100);
            service.Register(actor, new Dictionary<string, double> { ["Health"] = 100, ["Charge"] = 15 });
            Require(!service.CanActivate(actor, ability));
            service.SetBase(actor, "Charge", 20);
            foreach (var invalid in new[] { definition with { UnsupportedCost = "native" }, definition with { Cooldown = null },
                         definition with { Cooldown = double.NaN }, definition with { Cooldown = -1 } })
            {
                rules[definition.Id] = invalid;
                Require(!service.CanActivate(actor, ability));
                var rejected = false;
                try { service.CommitKnownAbilityValues(actor, ability); }
                catch (InvalidOperationException) { rejected = true; }
                Require(rejected && service.Attribute(actor, "Charge") == 20 && service.CooldownRemaining(actor, "CoolDown.Skill") == 0);
            }
            rules[definition.Id] = definition with { CooldownCurve = level => 3 * level };
            service.CommitKnownAbilityValues(actor, ability);
            Require(service.Attribute(actor, "Charge") == 2 && service.CooldownRemaining(actor, "CoolDown.Skill") == 6);
            clock.Seconds = 5; service.Tick();
            Require(service.CooldownRemaining(actor, "CoolDown.Skill") == 1);
        });
        Check("damage reads the source skill level, preserves explicit zeros and rejects incomplete level data", () =>
        {
            var level = 1u;
            var hit = Effect("scaled", EffectDuration.Instant, 0) with
            {
                Executions = [new("/Script/HTGame.DamageExecutionCalculation", [])
                    { AbilityId = "GA_Test", AtkRateByLevel = [1, 2, 0], DefRateByLevel = [0, 0, 1] }]
            };
            var service = new CombatService(new CombatCatalog(new Dictionary<string, EffectDefinition> { [hit.Id] = hit },
                new Dictionary<string, AbilityCombatDefinition>(), []), abilityLevel: (source, id) =>
                    source == new NetworkGuid(100) && id == "GA_Test" ? level : null);
            NetworkGuid attacker = new(100), target = new(102);
            service.Register(attacker, new Dictionary<string, double> { ["Health"] = 100, ["Attack"] = 10, ["Defense"] = 5 });
            service.Register(target, new Dictionary<string, double> { ["Health"] = 100 });
            foreach (var expected in new[] { 90, 70, 65 })
            {
                Require(service.TryApplyEffect(attacker, target, hit.Id, out _));
                Require(service.Attribute(target, "Health") == expected);
                level++;
            }
            Require(!service.TryApplyEffect(attacker, target, hit.Id, out _) && service.Attribute(target, "Health") == 65);
            Require(!service.TryApplyEffect(target, attacker, hit.Id, out _) && service.Attribute(attacker, "Health") == 100);
        });
        Check("damage execution changes target unbalance and resource effects obey maxima", () =>
        {
            var hit = Effect("hit", EffectDuration.Instant, 0) with
            {
                Executions = [new("/Script/HTGame.DamageExecutionCalculation", []) { AtkRate = 1, UnbalValue = 4 }]
            };
            var restore = Effect("restore", EffectDuration.Instant, 0,
                modifiers: [new("Charge", EffectModifierOperation.AddBase, 50), new("Strength", EffectModifierOperation.AddBase, 150)]);
            var service = Create(new(), hit, restore);
            service.SetBase(new(100), "ChargeMax", 45);
            service.SetBase(new(102), "Unbal", 3);
            Require(service.TryApplyEffect(new(100), new(102), "hit", out _));
            Require(service.Attribute(new(102), "Unbal") == 7 && service.Attribute(new(100), "Unbal") == 0);
            Require(service.TryApplyEffect(new(100), new(100), "restore", out _));
            Require(service.Attribute(new(100), "Charge") == 45 && service.Attribute(new(100), "Strength") == 100);
        });
        Check("unsupported native effects fail without partial mutation", () =>
        {
            var unsupported = Effect("native", EffectDuration.Instant, 0) with { UnsupportedReason = "native formula" };
            var service = Create(new(), unsupported);
            Require(!service.TryApplyEffect(new(100), new(102), unsupported.Id, out _));
            Require(service.Attribute(new(102), "Health") == 100 && service.Effects(new(102)).Count == 0);
        });
        Check("declared gameplay events use server effects and respect owner targeting", () =>
        {
            var ability = new AbilityDefinition("/Game/A", "Default__A_C", 0);
            var hit = Effect("hit", EffectDuration.Instant, 0,
                modifiers: [new("Health", EffectModifierOperation.AddBase, -10)]);
            var definition = new AbilityCombatDefinition("/Game/A.A_C", 0, new HashSet<string>(), [], [], [],
                new Dictionary<string, IReadOnlyList<string>> { ["Event.Hit"] = ["hit"], ["Event.Target"] = ["hit"] })
                { OwnerEvents = new HashSet<string> { "Event.Hit" } };
            var service = new CombatService(new CombatCatalog(new Dictionary<string, EffectDefinition> { ["hit"] = hit },
                new Dictionary<string, AbilityCombatDefinition> { [definition.Id] = definition }, []));
            service.Register(new(100), new Dictionary<string, double> { ["Health"] = 100, ["HealthMax"] = 100 });
            service.Register(new(102), new Dictionary<string, double> { ["Health"] = 100, ["HealthMax"] = 100 });
            Require(service.TryApplyOwnerAbilityEvent(new(100), ability, "Event.Hit"));
            Require(service.Attribute(new(100), "Health") == 90 && service.Attribute(new(102), "Health") == 100);
            Require(!service.TryApplyOwnerAbilityEvent(new(100), ability, "Event.Forged"));
            Require(!service.TryApplyOwnerAbilityEvent(new(100), ability, "Event.Target"));
        });
        Check("world thread ownership and invalid effects protect combat state", () =>
        {
            var invalid = Effect("invalid", EffectDuration.Timed, 1,
                modifiers: [new("Attack", EffectModifierOperation.DivideAdditive, 0)]);
            var service = Create(new(), invalid);
            Require(!service.TryApplyEffect(new(100), new(102), invalid.Id, out _));
            var rejected = Task.Run(() =>
            {
                try { service.SetBase(new(100), "Health", 0); return false; }
                catch (InvalidOperationException) { return true; }
            }).GetAwaiter().GetResult();
            Require(rejected && service.Attribute(new(100), "Health") == 100);
        });
        Check("actual current Mint definitions load and resolve curves and costs", () =>
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root != null && !File.Exists(Path.Combine(root.FullName, "Resources/resource_manifest.jsonl"))) root = root.Parent;
            var assets = GameAssets.Load(Path.Combine(root!.FullName, "Resources"));
            var mint = assets.Characters["Player_019_Mint"];
            Require(mint.Abilities.Take(4).All(ability => ability.Action != null));
            Require(mint.Abilities.Select(ability => ability.InputId).Take(4).SequenceEqual(new uint[] { 0, 1, 2, 3 }));
            var skill = assets.Combat.Abilities["/Game/Blueprints/Abilities/Player/Ability_019_Mint/GA_Mint019_Skill.GA_Mint019_Skill_C"];
            Require(skill.Cooldown is > 0 && skill.CooldownTags.Count == 2);
            var mintUlt = assets.Combat.Abilities["/Game/Blueprints/Abilities/Player/Ability_019_Mint/GA_Mint019_UltraSkill.GA_Mint019_UltraSkill_C"];
            var mintEvade = assets.Combat.Abilities["/Game/Blueprints/Abilities/Player/Ability_019_Mint/GA_Mint019_Evade.GA_Mint019_Evade_C"];
            var mintQte = assets.Combat.Abilities["/Game/Blueprints/Abilities/Player/Ability_019_Mint/GA_Mint019_QTE.GA_Mint019_QTE_C"];
            Require(mintUlt.UnsupportedCost == null && mintUlt.Costs.Single() == new EffectModifier("Charge", EffectModifierOperation.AddBase, -100));
            Require(mintEvade.UnsupportedCost == null && mintEvade.Costs.Single() == new EffectModifier("Strength", EffectModifierOperation.AddBase, -15));
            Require(mintQte.UnsupportedCost != null && mintQte.Costs.Count == 0);
            var adlerUlt = assets.Combat.Abilities["/Game/Blueprints/Abilities/Player/Ability_033_Adler/GA_Adler_UltraSkill.GA_Adler_UltraSkill_C"];
            var hanielUlt = assets.Combat.Abilities["/Game/Blueprints/Abilities/Player/Ability_020_haniel/GA_Haniel_UltraSkill.GA_Haniel_UltraSkill_C"];
            var maleUlt = assets.Combat.Abilities["/Game/Blueprints/Abilities/Player/Ability_046_Male/GA_Female046_UltraSkill.GA_Female046_UltraSkill_C"];
            Require(adlerUlt.Costs.Single() == new EffectModifier("Charge", EffectModifierOperation.AddBase, -120));
            Require(hanielUlt.Costs.Single() == new EffectModifier("Charge", EffectModifierOperation.AddBase, -120));
            Require(maleUlt.Costs.Single() == new EffectModifier("Charge", EffectModifierOperation.AddBase, -100));
            Require(assets.Combat.Effects.Count > 20);
            // Multi-selector, prefix-tagged, zero-selector and GSkill/JumpSkill granted abilities resolve actions and true InputIDs.
            Require(assets.Characters["player_033_adler"].Abilities.Take(4).All(ability => ability.Action != null));
            Require(assets.Characters["player_046_male"].Abilities.Take(4).All(ability => ability.Action != null));
            Require(assets.Characters["Player_003_Sagiri"].Abilities.Take(4).All(ability => ability.Action != null));
            Require(assets.Characters["Player_052_Jin"].Abilities.Take(4).All(ability => ability.Action != null));
            Require(assets.Characters["Player_004_Lacrimosa"].Abilities.Any(a => a.InputId == 35 && a.Action is { Kind: AbilityActionKind.Skill }));
            Require(assets.Characters["Player_070_Mitsuki"].Abilities.Any(a => a.InputId == 41 && a.Action is { Kind: AbilityActionKind.Skill }));
        });
        Check("actual ability charge and shared PlayerState strength costs enforce checks and survive character switches", () =>
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root != null && !File.Exists(Path.Combine(root.FullName, "Resources/resource_manifest.jsonl"))) root = root.Parent;
            var assets = GameAssets.Load(Path.Combine(root!.FullName, "Resources"));
            var directory = Directory.CreateTempSubdirectory("mintserver-ability-cost-");
            try
            {
                using var database = new MintServerDatabase(Path.Combine(directory.FullName, "test.sqlite3"));
                var id = database.CreatePasswordAccount("ability-cost", "test-password", 19002);
                var persistence = new PlayerPersistence(database, assets, id, "Player_019_Mint");
                persistence.AddCharacter("player_033_adler");
                persistence.Update(data => data.Formations[0].CharacterKeys[1] = "player_033_adler");
                using var session = Session(assets, database, id);
                var world = session.World;
                var stateLayout = world.ActorObject(world.Player.StateGuid).Layout;
                var evadeHandle = ActionHandle(world, AbilityActionKind.Evade);
                var ultHandle = ActionHandle(world, AbilityActionKind.Ultimate);
                Require(stateLayout.Get<float>("strength_current") == 100F);
                Require(world.Actions.Activate(evadeHandle, true, new(1, false)));
                Require(world.Combat.Attribute(world.Player.PawnGuid, "Strength") == 85 && stateLayout.Get<float>("strength_current") == 85F);
                Require(world.Actions.End(evadeHandle, new(1, false)));
                Require(world.Actions.Activate(ultHandle, true, new(2, false)));
                Require(world.Combat.Attribute(world.Player.PawnGuid, "Charge") == 0
                    && world.Objects[world.Actions.AbilitySystemGuid].Layout.Get<float>("charge_current") == 0F);
                Require(world.Actions.End(ultHandle, new(2, false)));
                Require(!world.Actions.Activate(ultHandle, true, new(3, false)));

                var target = world.Player.GetActorItemsSnapshot().Items.Single(item => item.CharacterId == "1033");
                Require(world.Player.ChangeCharacter(session.Connection, target.Slot, target.Serial, "1033", out _));
                world.Player.AcknowledgePossession(session.Connection.Controller, world.Player.PawnGuid);
                Require(world.Combat.Attribute(world.Player.PawnGuid, "Strength") == 85 && stateLayout.Get<float>("strength_current") == 85F);
                var adlerUlt = ActionHandle(world, AbilityActionKind.Ultimate);
                Require(world.Combat.Attribute(world.Player.PawnGuid, "Charge") == 120);
                Require(world.Actions.Activate(adlerUlt, true, new(4, false)));
                Require(world.Combat.Attribute(world.Player.PawnGuid, "Charge") == 0);
                Require(world.Actions.End(adlerUlt, new(4, false)));
                Require(!world.Actions.Activate(adlerUlt, true, new(5, false)));

                Require(world.Player.ChangeCharacter(session.Connection, 1, 1, "1019", out _));
                world.Player.AcknowledgePossession(session.Connection.Controller, world.Player.PawnGuid);
                Require(world.Combat.Attribute(world.Player.PawnGuid, "Strength") == 85 && stateLayout.Get<float>("strength_current") == 85F);
                Require(world.Actions.Activate(evadeHandle, true, new(6, false)));
                Require(world.Combat.Attribute(world.Player.PawnGuid, "Strength") == 70 && stateLayout.Get<float>("strength_current") == 70F);
                Require(world.Actions.End(evadeHandle, new(6, false)));
                world.Combat.SetBase(world.Player.PawnGuid, "Strength", 10);
                Require(!world.Actions.Activate(evadeHandle, true, new(7, false)));
                Require(world.Combat.Attribute(world.Player.PawnGuid, "Strength") == 10 && stateLayout.Get<float>("strength_current") == 10F);
            }
            finally { directory.Delete(true); }
        });
        Check("batch activation and mapped dependencies reach the owned ability component", () =>
        {
            var assets = GameAssets.Load(TestAssets.Directory);
            using var session = Session(assets);
            var batch = new BitWriter(); batch.Bit(true); batch.U32(10000);
            new CurrentPredictionKey(7, false).Write(batch); batch.Write(8, 1); batch.Write(8, 0); batch.Bit(true); batch.Bit(false);
            Dispatch(session, MintServerRpc.ServerAbilityRPCBatch, batch.Buffer);
            Require(session.World.Actions.ActiveAbilities.ContainsKey(10000));
            var key = session.World.Actions.AbilitySystemGuid;
            var body = new BitWriter(); body.Compressed(44, 87); body.Packed(33); body.Bit(true); body.U32(10000);
            var block = new BitWriter(); block.Write(16, 1); block.Packed(key.Value);
            block.Bit(false); block.Bit(false); block.Packed(key.Value); block.Packed((uint)body.Position); block.Bits(body.Buffer);
            var channel = session.Connection.Channels[4];
            channel.Receive(session.World, new Bunch { HasMappedGuids = true, Data = block.Buffer });
            session.Connection.DispatchIncomingRpcs(session);
            Require(!session.World.Actions.ActiveAbilities[10000].InputPressed);
        });
        Check("event-data activation rejects truncation before publishing an execution", () =>
        {
            using var session = Session(GameAssets.Load(TestAssets.Directory));
            var writer = new BitWriter();
            writer.Bit(true); writer.U32(10000); writer.Bit(true);
            writer.Bit(true); new CurrentPredictionKey(7, false).Write(writer);
            writer.Bit(true); // GameplayEventData present.
            writer.Bit(false); writer.Bit(false); writer.Name(UnrealName.Custom("None"));
            for (var i = 0; i < 4; i++) writer.Packed(0);
            writer.Bit(false); writer.Bit(true); writer.Bit(true); writer.F32(0);
            writer.Write(8, 1); writer.Write(8, 0);
            Dispatch(session, MintServerRpc.ServerTryActivateAbilityWithEventData,
                new(writer.Buffer.Data, writer.Position - 1));
            Require(session.World.Actions.ExecutionsStarted == 0);
            Dispatch(session, MintServerRpc.ServerTryActivateAbilityWithEventData, writer.Buffer);
            Require(session.World.Actions.ExecutionsStarted == 1);
            // Uncompressed non-None event tag also activates without throwing.
            var tagged = new BitWriter();
            tagged.Bit(true); tagged.U32(10000); tagged.Bit(true);
            tagged.Bit(true); new CurrentPredictionKey(8, false).Write(tagged);
            tagged.Bit(true);
            tagged.Bit(false); tagged.Bit(false); tagged.Name(UnrealName.Custom("Event.Ability.Trigger"));
            for (var i = 0; i < 4; i++) tagged.Packed(0);
            tagged.Bit(false); tagged.Bit(true); tagged.Bit(true); tagged.F32(0);
            tagged.Write(8, 1); tagged.Write(8, 0);
            Dispatch(session, MintServerRpc.ServerTryActivateAbilityWithEventData, tagged.Buffer);
            Require(session.World.Actions.ExecutionsStarted == 2);
        });
        Check("stamina passively regenerates over server ticks after the 2s post-spend delay", () =>
        {
            var clock = new Clock();
            using var session = PracticeSession(clock, "Player_019_Mint");
            var world = session.World;
            var pawn = world.Player.PawnGuid;
            var stateLayout = world.ActorObject(world.Player.StateGuid).Layout;
            var evade = ActionHandle(world, AbilityActionKind.Evade);
            Require(world.Actions.Activate(evade, true, new(1, false)));
            Require(world.Actions.End(evade, new(1, false)));
            Require(world.Combat.Attribute(pawn, "Strength") == 85 && stateLayout.Get<float>("strength_current") == 85F);
            // Within the 2.0s post-spend recovery delay (Buff_Player_StrengthDelayRecover), strength does not regenerate.
            clock.Seconds = 1.5;
            world.TickCombat();
            Require(world.Combat.Attribute(pawn, "Strength") == 85 && stateLayout.Get<float>("strength_current") == 85F);
            // 0.4s after the 2.0s delay recovers 10 strength (85 -> 95).
            clock.Seconds = 2.4;
            Require(world.TickCombat());
            Require(Math.Abs(world.Combat.Attribute(pawn, "Strength") - 95) < 1e-6 && Math.Abs(stateLayout.Get<float>("strength_current") - 95F) < 1e-4F);
            clock.Seconds = 3.0;
            Require(world.TickCombat());
            Require(world.Combat.Attribute(pawn, "Strength") == 100 && stateLayout.Get<float>("strength_current") == 100F);
        });
        Check("character change transfers possession, rejects stale ownership, preserves account and reuses pawns", () =>
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root != null && !File.Exists(Path.Combine(root.FullName, "Resources/resource_manifest.jsonl"))) root = root.Parent;
            var assets = GameAssets.Load(Path.Combine(root!.FullName, "Resources"));
            var directory = Directory.CreateTempSubdirectory("mintserver-switch-");
            try
            {
                using var database = new MintServerDatabase(Path.Combine(directory.FullName, "test.sqlite3"));
                var id = database.CreatePasswordAccount("switch", "test-password", 19001);
                var persistence = new PlayerPersistence(database, assets, id, "Player_019_Mint");
                persistence.AddCharacter("player_033_adler");
                persistence.Update(data => data.Formations[0].CharacterKeys[1] = "player_033_adler");
                if (assets.WeaponFor("player_033_adler") is { } weapon)
                {
                    var weaponKey = assets.Weapons.Single(pair => pair.Value == weapon).Key;
                    persistence.EquipWeapon("player_033_adler", persistence.AddWeapon(weaponKey));
                }
                var uncaptured = assets.Characters.Values.FirstOrDefault(c => !c.AbilitiesCaptured);
                if (uncaptured != null) persistence.AddCharacter(uncaptured.Key);
                using var session = Session(assets, database, id);
                var world = session.World;
                var oldPawn = world.Player.PawnGuid;
                var target = world.Player.GetActorItemsSnapshot().Items.Single(item => item.CharacterId == "1033");
                var change = new BitWriter(); change.Bit(true); change.U32(target.Slot); change.U32(target.Serial); change.Bit(true); change.Name(UnrealName.Custom("1033"));
                RpcDispatcher.Dispatch(session, oldPawn, world.Actors[oldPawn].Archetype,
                    world.Profile.Rpc(MintServerRpc.ServerChangeCharacter), change.Buffer.Reader());
                Require(world.Player.CharacterKey == "player_033_adler" && world.Player.PawnGuid != oldPawn && !world.Player.PossessionAcknowledged);
                Require(world.ActorObject(oldPawn).Layout.Get<bool>("hidden") && database.LoadPlayer(id)!.ActiveCharacter == "player_033_adler");
                world.Player.AcknowledgePossession(session.Connection.Controller, oldPawn);
                Require(!world.Player.PossessionAcknowledged);
                world.Player.AcknowledgePossession(session.Connection.Controller, world.Player.PawnGuid);
                Require(world.Player.PossessionAcknowledged);
                var elyms = assets.Characters["player_090_elyms"];
                Require(elyms.AbilitiesCaptured && elyms.WeaponAssociationCaptured);
                if (uncaptured != null)
                {
                    var missing = world.Player.GetActorItemsSnapshot().Items.Single(item => item.CharacterId == uncaptured.CharacterId);
                    Require(!world.Player.ChangeCharacter(session.Connection, missing.Slot, missing.Serial, uncaptured.CharacterId, out var missingReason)
                        && missingReason.Contains("captured ability", StringComparison.Ordinal));
                }
                Require(!world.Player.ChangeCharacter(session.Connection, 999, 1, "1019", out _));
                Require(world.Player.ChangeCharacter(session.Connection, 1, 1, "1019", out _));
                Require(world.Player.PawnGuid == oldPawn && !world.ActorObject(oldPawn).Layout.Get<bool>("hidden"));
            }
            finally { directory.Delete(true); }
        });
        Check("practice formula evaluates crit, defense, outgoing bonus and elemental resistance separately", () =>
        {
            Require(Math.Abs(CombatRules.Damage(100, 2, 100, 0.25, 0.5, 0.2, 0.25, 0.1) - 135) < 1e-9);
            Require(Math.Abs(CombatRules.Damage(100, 2, 100, 0.25, 0.5, 0.2, 0.25, 0.8) - 90) < 1e-9);
            Require(CombatRules.Damage(100, 2, -100, 0, 0, -1, 0, 0) == 0);
            var from = new UnrealVector(0, 0, 0);
            var to = new UnrealVector(1000, 0, 0);
            var body = CombatRules.SphereHit(from, to, new(300, 0, 0), 20);
            var wall = CombatRules.WallHit(from, to, 10, [new(new(180, -50, -50), new(195, 50, 50))]);
            Require(wall < body && body is > 0.27 and < 0.29);
            Require(double.IsPositiveInfinity(CombatRules.SphereHit(from, to, new(300, 21, 0), 20)));
            Require(double.IsPositiveInfinity(CombatRules.SphereHit(from, to, new(-100, 0, 0), 20)));
            Require(double.IsPositiveInfinity(CombatRules.SphereHit(from, to, new(1200, 0, 0), 20)));
        });
        Check("a batched Mint attack lands once, uses the server clock, and builds momentum only on hit", () =>
        {
            var clock = new Clock();
            using var session = PracticeSession(clock, "Player_019_Mint");
            var world = session.World;
            var pawn = world.Player.PawnGuid;
            var controller = session.Connection.Controller;
            world.Combat.SetBase(pawn, "CritChance", 0);
            world.Practice.Start();
            Require(world.Practice.Running && world.Practice.Opponent.Valid && !world.Actors.ContainsKey(world.Practice.Opponent));
            var target = world.Practice.Opponent;
            var batch = new BitWriter(); batch.Bit(true); batch.U32(10000);
            new CurrentPredictionKey(7, false).Write(batch); batch.Write(8, 1); batch.Write(8, 0); batch.Bit(true); batch.Bit(true);
            Dispatch(session, MintServerRpc.ServerAbilityRPCBatch, batch.Buffer);
            Dispatch(session, MintServerRpc.ServerAbilityRPCBatch, batch.Buffer);
            clock.Seconds = 0.1; world.TickCombat();
            Require(world.Combat.Attribute(target, "Health") == 360);
            clock.Seconds = 0.25; world.TickCombat();
            var afterHit = world.Combat.Attribute(target, "Health");
            Require(Math.Abs(afterHit - (360 - CombatRules.Damage(75, 1.1, 45, 0, 0, 0, 0, 1))) < 1e-8);
            Require(world.Practice.Describe().Contains("蓄势 1/3", StringComparison.Ordinal));
            Require(!world.Actions.Activate(10000, true, new(8, false)));
            Require(world.Actions.Activate(10002, true, new(9, false)));
            clock.Seconds = 0.51; world.TickCombat();
            Require(Math.Abs(world.Combat.Attribute(target, "Health") -
                (afterHit - CombatRules.Damage(75, 1.8 * 1.2, 45, 0, 0, 0, 0.1, 1))) < 1e-8);
            Require(world.Practice.Describe().Contains("蓄势 0/3", StringComparison.Ordinal));
            var position = world.Actors[pawn].Position;
            world.Player.AcceptMove(controller, pawn, new(1, position, 1) { ControlRotation = new(0, 180, 0) });
            var afterSkill = world.Combat.Attribute(target, "Health");
            Require(world.Actions.Activate(10000, true, new(10, false)));
            clock.Seconds = 0.75; world.TickCombat();
            Require(world.Combat.Attribute(target, "Health") == afterSkill);
            Require(world.Actions.End(10000, new(10, false)));
            clock.Seconds = 1.1;
            world.Player.AcceptMove(controller, pawn, new(2, position, 1));
            Require(world.Actions.Activate(10000, true, new(11, false)));
            Require(world.Actions.End(10000, new(11, false), cancelled: true));
            clock.Seconds = 1.4; world.TickCombat();
            Require(world.Combat.Attribute(target, "Health") == afterSkill);
        });
        Check("Adler's projectile sweeps after travel time and his shield absorbs a counterattack before expiring", () =>
        {
            var clock = new Clock();
            using var session = PracticeSession(clock, "player_033_adler");
            var world = session.World;
            var pawn = world.Player.PawnGuid;
            world.Combat.SetBase(pawn, "CritChance", 0);
            world.Practice.Start();
            Require(world.Practice.Running);
            var opponent = world.Practice.Opponent;
            var ultimate = ActionHandle(world, AbilityActionKind.Ultimate);
            Require(world.Actions.Activate(ultimate, true, new(1, false)));
            Require(world.Actions.End(ultimate, new(1, false)));
            clock.Seconds = 0.3; world.TickCombat();
            Require(world.Practice.ActiveProjectiles == 1 && world.Combat.Attribute(opponent, "Health") == 360);
            clock.Seconds = 0.8; world.TickCombat();
            Require(world.Practice.ActiveProjectiles == 0 && world.Combat.Attribute(opponent, "Health") < 360);
            var incoming = world.Combat.Attribute(pawn, "Health");
            Require(world.Actions.Activate(ActionHandle(world, AbilityActionKind.Skill), true, new(2, false)));
            clock.Seconds = 1.1; world.TickCombat();
            Require(world.Combat.Attribute(pawn, "Shield") == incoming * 0.15);
            clock.Seconds = 1.55; world.TickCombat();
            clock.Seconds = 2.01; world.TickCombat();
            Require(world.Combat.Attribute(pawn, "Health") == incoming && world.Combat.Attribute(pawn, "Shield") < incoming * 0.15);
            clock.Seconds = 5.2; world.TickCombat();
            Require(world.Combat.Attribute(pawn, "Shield") == 0);
            clock.Seconds = 21.0;
            world.TickCombat();
            world.Combat.Heal(pawn, 9999);
            var position = world.Actors[pawn].Position;
            world.Player.AcceptMove(session.Connection.Controller, pawn,
                new(1, position, 1) { ControlRotation = new(0, 180, 0) });
            var previousHealth = world.Combat.Attribute(opponent, "Health");
            world.Combat.SetBase(pawn, "Charge", world.Combat.Attribute(pawn, "ChargeMax"));
            Require(world.Actions.Activate(ultimate, true, new(3, false)));
            clock.Seconds = 21.3; world.TickCombat();
            Require(world.Practice.ActiveProjectiles == 1);
            clock.Seconds = 22.3; world.TickCombat();
            Require(world.Practice.ActiveProjectiles == 0 && world.Combat.Attribute(opponent, "Health") == previousHealth);
        });
        Check("a lethal counterattack blocks movement and actions until the respawn is acknowledged", () =>
        {
            var clock = new Clock();
            using var session = PracticeSession(clock, "Player_019_Mint");
            var world = session.World;
            var pawn = world.Player.PawnGuid;
            var controller = session.Connection.Controller;
            world.Practice.Start();
            Require(world.Practice.Running);
            var original = world.Actors[pawn].Position;
            var ability = world.Actions.AbilitySystemGuid;
            world.Combat.SetBase(pawn, "Health", 1);
            clock.Seconds = 1.6; world.TickCombat();
            clock.Seconds = 2.1; world.TickCombat();
            Require(world.Actions.IsInState(CharacterState.Dead) && !world.Player.PossessionAcknowledged);
            Require(world.Objects[ability].Layout.Get<float>("hp_current") == 0 && !world.Combat.Revive(default));
            world.Player.AcknowledgePossession(controller, pawn);
            Require(!world.Player.PossessionAcknowledged && !world.Actions.Activate(10000, true, new(1, false)));
            world.Player.AcceptMove(controller, pawn, new(1, CombatRules.Along(original, new(1, 0, 0), 30), 1));
            Require(world.Actors[pawn].Position == original);
            world.Practice.Stop();
            clock.Seconds = 5; world.TickCombat();
            Require(!world.Combat.IsAlive(pawn));
            clock.Seconds = 5.2; world.TickCombat();
            Require(world.Combat.IsAlive(pawn) && !world.Actions.IsInState(CharacterState.Dead));
            Require(!world.Player.PossessionAcknowledged && world.Actors[pawn].Position == original);
            Require(world.Objects[ability].Layout.Get<float>("hp_current") == world.Combat.Attribute(pawn, "HealthMax"));
            var restart = world.Profile.Rpc(MintServerRpc.ClientRestart);
            Require(world.ActorObject(controller).Rpcs.Count(rpc => rpc.Index == restart) == 2);
            world.Player.AcknowledgePossession(controller, pawn);
            Require(world.Actions.Owns(controller, pawn, ability, ability: true));
            Require(world.Actions.Activate(10000, true, new(2, false)));
        });
        Console.WriteLine($"[RESULT] Combat {count} passed; server and synthetic packets only.");
    }

    private static EffectDefinition Effect(string id, EffectDuration duration, double seconds, double period = 0,
        IReadOnlyList<EffectModifier>? modifiers = null, string[]? tags = null) => new(id, duration, seconds, period,
            true, 1, 3, true, true, 0, modifiers ?? [], new HashSet<string>(tags ?? []),
            new HashSet<string>(), new HashSet<string>(), new HashSet<string>(), new HashSet<string>());

    private static MintServerSession Session(GameAssets assets, MintServerDatabase? database = null, long? id = null)
    {
        var world = new MintServerWorld(assets, new MintServerConfiguration(), database,
            packetProjection: new MintServer.GameServer.Server.Packet.Send.Player.PlayerPacketProjection());
        return Join(world, database, id);
    }

    private static MintServerSession PracticeSession(Clock clock, string character)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "Resources/resource_manifest.jsonl"))) root = root.Parent;
        var resDir = Path.Combine(root!.FullName, "Resources");
        var assets = GameAssets.Load(resDir);
        var invPath = Path.Combine(resDir, "InventoryCatalog.json");
        var invSha = File.Exists(invPath) ? System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(invPath))?["ModuleSha256"]?.GetValue<string>() : null;
        var profileName = string.Equals(invSha, MintServerProtocolProfiles.Client165.ClientSha256, StringComparison.OrdinalIgnoreCase)
            ? MintServerProtocolProfiles.Client165.ClientVersion
            : MintServerConfiguration.DefaultProtocolProfile;
        var config = new MintServerConfiguration { CombatPracticeEnabled = true, PlayerCharacter = character, ProtocolProfile = profileName };
        return Join(new MintServerWorld(assets, config, MintServerProtocolProfiles.Select(config.ProtocolProfile, false),
            combatClock: clock, packetProjection: new MintServer.GameServer.Server.Packet.Send.Player.PlayerPacketProjection()));
    }

    private static uint ActionHandle(MintServerWorld world, AbilityActionKind kind) =>
        world.Assets.Characters[world.Player.CharacterKey].Abilities.Select((ability, index) => (ability, index))
            .Where(row => row.ability.Action?.Kind == kind).Select(row => 10000U + (uint)row.index).First();

    private static MintServerSession Join(MintServerWorld world, MintServerDatabase? database = null, long? id = null)
    {
        if (id is { } account) world.Player.LoadAccount(database!, account);
        var connection = new MintServerConnection(new(1, 2, new(IPAddress.Loopback, 12345)), 100, 200, _ => { });
        var session = new MintServerSession(connection, world);
        session.Login("combat-test"); session.Join();
        world.Player.AcknowledgePossession(connection.Controller, world.Player.PawnGuid);
        return session;
    }

    private static void Dispatch(MintServerSession session, MintServerRpc rpc, BitBuffer data) =>
        RpcDispatcher.Dispatch(session, session.World.Player.PawnGuid, session.World.Actions.AbilitySystemGuid,
            session.World.Profile.Rpc(rpc), data.Reader());
}
