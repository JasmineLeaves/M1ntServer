using MintServer.GameData.Models;
using MintServer.GameData.Catalogs;
using MintServer.GameData.Loaders;
using MintServer.GameServer.Game.MintServer.State;
using MintServer.NteProtocol.Wire;

namespace MintServer.GameServer.Game.MintServer.Player;

public sealed record DamageResult(double Requested, double Absorbed, double HealthLost, bool Killed);
public sealed record ActiveEffect(long Id, string Definition, NetworkGuid Source, int Stacks, double? ExpiresAt);

/// <summary>Authoritative combat values and timers, advanced exclusively by the world receive thread.</summary>
public sealed class CombatService(CombatCatalog catalog, TimeProvider? timeProvider = null,
    Func<NetworkGuid, string, uint?>? abilityLevel = null)
{
    private sealed class EffectInstance(long id, EffectDefinition definition, NetworkGuid source, double now)
    {
        public long Id { get; } = id;
        public EffectDefinition Definition { get; set; } = definition;
        public NetworkGuid Source { get; } = source;
        public int Stacks { get; set; } = 1;
        public double? Expires { get; set; } = definition.DurationType == EffectDuration.Timed ? now + definition.Duration : null;
        public double NextPeriod { get; set; } = now + definition.Period;
    }
    private const double DefaultStrengthMax = 100.0;
    private const double StrengthRecoveryPerSecond = 25.0;
    private const double StrengthRecoveryDelaySeconds = 2.0;

    private sealed class Combatant
    {
        public Dictionary<string, double> Base { get; } = new(StringComparer.Ordinal);
        public Dictionary<long, EffectInstance> Effects { get; } = [];
        public Dictionary<string, double> Cooldowns { get; } = new(StringComparer.Ordinal);
        public HashSet<(NetworkGuid Source, long Hit)> Hits { get; } = [];
        public Queue<(NetworkGuid Source, long Hit)> HitOrder { get; } = [];
        public ReplicatedLayout? AbilitySystem { get; set; }
        public ReplicatedLayout? Attributes { get; set; }
        public ReplicatedLayout? PlayerState { get; set; }
        public double TimedShield { get; set; }
        public double ShieldExpiresAt { get; set; }
        public double StrengthMax { get; set; } = DefaultStrengthMax;
        public double LastStrengthTick { get; set; }
        public double StrengthRecoverAfter { get; set; }
    }
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private readonly Dictionary<NetworkGuid, Combatant> _actors = [];
    private readonly int _ownerThread = Environment.CurrentManagedThreadId;
    private long _nextEffect;
    private long _nextHit;
    private double Now => (double)_time.GetTimestamp() / _time.TimestampFrequency;
    public event Action<NetworkGuid>? Died;
    public event Action<NetworkGuid>? Revived;

    public void Register(NetworkGuid actor, IReadOnlyDictionary<string, double> attributes,
        ReplicatedLayout? abilitySystem = null, ReplicatedLayout? attributeSet = null, ReplicatedLayout? playerState = null)
    {
        EnsureOwner();
        if (!actor.Valid || _actors.ContainsKey(actor)) throw new InvalidOperationException("Combat actor already registered or invalid.");
        if (attributes.Any(pair => !double.IsFinite(pair.Value))) throw new InvalidDataException("Nonfinite combat attribute.");
        var combatant = new Combatant
        {
            AbilitySystem = abilitySystem,
            Attributes = attributeSet,
            PlayerState = playerState,
            LastStrengthTick = Now
        };
        foreach (var value in attributes) combatant.Base.Add(value.Key, value.Value);
        if (combatant.Base.TryGetValue("Strength", out var strength))
            combatant.StrengthMax = Math.Max(DefaultStrengthMax, strength);
        if (combatant.Base.TryGetValue("Health", out var health))
        {
            var maximum = combatant.Base.GetValueOrDefault("HealthMax", health);
            if (maximum < 0) throw new InvalidDataException("Combat maximum health cannot be negative.");
            combatant.Base["HealthMax"] = maximum;
            combatant.Base["Health"] = Math.Clamp(health, 0, maximum);
        }
        _actors.Add(actor, combatant);
    }

    public bool Contains(NetworkGuid actor) => _actors.ContainsKey(actor);
    internal void SyncPlayerState(NetworkGuid actor, ReplicatedLayout? playerState, double strength)
    {
        EnsureOwner();
        if (!double.IsFinite(strength)) throw new InvalidDataException("Nonfinite combat strength.");
        if (!_actors.TryGetValue(actor, out var state)) return;
        state.PlayerState = playerState;
        state.Base["Strength"] = strength;
        state.StrengthMax = Math.Max(state.StrengthMax, strength);
        TouchStrengthTick(state, Now);
        Publish(actor);
    }

    internal void UpdateCharacterAttributes(NetworkGuid actor, CharacterAttributes attributes)
    {
        EnsureOwner();
        if (!_actors.TryGetValue(actor, out var state)) return;
        var oldMax = Attribute(actor, "HealthMax");
        var healthFraction = oldMax > 0 ? Math.Clamp(Attribute(actor, "Health") / oldMax, 0, 1) : 0;
        state.Base["HealthMax"] = attributes.MaxHealth;
        state.Base["Attack"] = attributes.Attack;
        state.Base["Defense"] = attributes.Defense;
        state.Base["CritChance"] = attributes.CritChance;
        state.Base["CritDamage"] = attributes.CritDamage;
        state.Base["ChargeMax"] = attributes.ChargeMax;
        state.Base["Charge"] = Math.Min(state.Base.GetValueOrDefault("Charge"), attributes.ChargeMax);
        state.Base["Health"] = healthFraction * Math.Max(0, Attribute(actor, "HealthMax"));
        Publish(actor, attributes);
    }
    public bool IsAlive(NetworkGuid actor) => _actors.TryGetValue(actor, out var state) && state.Base.GetValueOrDefault("Health") > 0;
    public double Attribute(NetworkGuid actor, string name)
    {
        var state = _actors[actor];
        var value = state.Base.GetValueOrDefault(name);
        if (name == "Health") return value;
        if (name == "Shield") return Math.Max(0, value) + (Now < state.ShieldExpiresAt ? state.TimedShield : 0);
        var modifiers = state.Effects.Values.Where(effect => effect.Definition.Period == 0)
            .SelectMany(effect => effect.Definition.Modifiers.Where(modifier => modifier.Attribute == name)
                .Select(modifier => (modifier, effect.Stacks))).ToArray();
        var replace = modifiers.LastOrDefault(pair => pair.modifier.Operation == EffectModifierOperation.Override);
        if (replace.modifier != null) return replace.modifier.Magnitude;
        value += modifiers.Where(pair => pair.modifier.Operation == EffectModifierOperation.AddBase)
            .Sum(pair => pair.modifier.Magnitude * pair.Stacks);
        var multiply = 1 + modifiers.Where(pair => pair.modifier.Operation == EffectModifierOperation.MultiplyAdditive)
            .Sum(pair => (pair.modifier.Magnitude - 1) * pair.Stacks);
        var divide = 1 + modifiers.Where(pair => pair.modifier.Operation == EffectModifierOperation.DivideAdditive)
            .Sum(pair => (pair.modifier.Magnitude - 1) * pair.Stacks);
        if (Math.Abs(divide) < 1e-12) throw new InvalidDataException("Effect modifier division by zero.");
        value *= multiply / divide;
        foreach (var pair in modifiers.Where(pair => pair.modifier.Operation == EffectModifierOperation.MultiplyCompound))
            value *= Math.Pow(pair.modifier.Magnitude, pair.Stacks);
        value += modifiers.Where(pair => pair.modifier.Operation == EffectModifierOperation.AddFinal)
            .Sum(pair => pair.modifier.Magnitude * pair.Stacks);
        return value;
    }

    public IReadOnlyList<ActiveEffect> Effects(NetworkGuid actor) => _actors[actor].Effects.Values
        .Select(effect => new ActiveEffect(effect.Id, effect.Definition.Id, effect.Source, effect.Stacks, effect.Expires)).ToArray();

    public bool HasTag(NetworkGuid actor, string tag) => _actors[actor].Effects.Values.Any(effect =>
        effect.Definition.Tags.Any(value => TagMatches(value, tag)));

    public double CooldownRemaining(NetworkGuid actor, string tag) =>
        Math.Max(0, _actors[actor].Cooldowns.GetValueOrDefault(tag) - Now);

    private double? Cooldown(NetworkGuid actor, AbilityDefinition ability, AbilityCombatDefinition definition)
    {
        if (definition.CooldownCurve == null) return definition.Cooldown;
        var level = abilityLevel?.Invoke(actor, MintServerPlayerService.AbilityId(ability.Name));
        return level is > 0 ? definition.CooldownAt(level.Value) : null;
    }

    public bool CanActivate(NetworkGuid actor, AbilityDefinition ability)
    {
        if (!IsAlive(actor)) return false;
        var state = _actors[actor];
        var tag = ability.Action?.Kind switch
        {
            AbilityActionKind.BasicAttack => "Ability.Melee",
            AbilityActionKind.Evade => "Ability.Evade",
            AbilityActionKind.Skill => "Ability.Skill",
            AbilityActionKind.Ultimate => "Ability.UltraSkill",
            _ => ""
        };
        if (state.Effects.Values.Any(effect => effect.Definition.BlockedAbilities.Any(blocked => TagMatches(tag, blocked)))) return false;
        if (!catalog.Abilities.TryGetValue(ability.ReflectedClass, out var definition)) return true;
        if (definition.UnsupportedCost != null) return false;
        if (definition.CooldownTags.Count > 0 && (Cooldown(actor, ability, definition) is not { } duration
            || !double.IsFinite(duration) || duration < 0 || definition.CooldownTags.Any(tag => CooldownRemaining(actor, tag) > 0)))
            return false;
        foreach (var group in definition.Costs.GroupBy(cost => cost.Attribute, StringComparer.Ordinal))
        {
            if (group.Any(cost => cost.Operation != EffectModifierOperation.AddBase || !double.IsFinite(cost.Magnitude) || cost.Magnitude > 0))
                return false;
            var total = -group.Sum(cost => cost.Magnitude);
            if (!double.IsFinite(total) || state.Base.GetValueOrDefault(group.Key) < total || Attribute(actor, group.Key) < total)
                return false;
        }
        return true;
    }

    public void CommitKnownAbilityValues(NetworkGuid actor, AbilityDefinition ability)
    {
        EnsureOwner();
        if (!catalog.Abilities.TryGetValue(ability.ReflectedClass, out var definition)) return;
        if (!CanActivate(actor, ability)) throw new InvalidOperationException("Ability no longer satisfies combat requirements.");
        var state = _actors[actor];
        foreach (var group in definition.Costs.GroupBy(cost => cost.Attribute, StringComparer.Ordinal))
            SetBase(actor, group.Key, state.Base.GetValueOrDefault(group.Key) + group.Sum(cost => cost.Magnitude));
        if (Cooldown(actor, ability, definition) is { } duration && duration > 0)
        {
            var end = Now + duration;
            foreach (var tag in definition.CooldownTags) state.Cooldowns[tag] = end;
        }
        foreach (var effect in definition.ApplyOnStart) TryApplyEffect(actor, actor, effect, out _);
    }

    public void EndAbility(NetworkGuid actor, AbilityDefinition ability)
    {
        EnsureOwner();
        if (!catalog.Abilities.TryGetValue(ability.ReflectedClass, out var definition) || !_actors.ContainsKey(actor)) return;
        foreach (var effect in definition.RemoveOnEnd)
            foreach (var instance in _actors[actor].Effects.Values.Where(value => value.Definition.Id == effect).ToArray())
                RemoveEffect(actor, instance.Id);
    }

    public bool TryApplyOwnerAbilityEvent(NetworkGuid source, AbilityDefinition ability, string tag)
    {
        EnsureOwner();
        if (!catalog.Abilities.TryGetValue(ability.ReflectedClass, out var definition)
            || !definition.OwnerEvents.Contains(tag) || !definition.Events.TryGetValue(tag, out var effects)) return false;
        // Resolve the complete event before mutating health or buffs.
        if (effects.Any(id => ResolveEffect(source, id) is not { } effect || !CanApply(source, source, effect))) return false;
        foreach (var effect in effects) TryApplyEffect(source, source, effect, out _);
        return true;
    }

    private EffectDefinition? ResolveEffect(NetworkGuid source, string effectId)
    {
        if (!catalog.Effects.TryGetValue(effectId, out var effect)) return null;
        if (!effect.Executions.Any(ex => ex.HasLevelRates)) return effect;
        var executions = effect.Executions.ToArray();
        for (var i = 0; i < executions.Length; i++)
        {
            var execution = executions[i];
            if (!execution.HasLevelRates) continue;
            if (execution.AbilityId is not { Length: > 0 } id || id == "None"
                || abilityLevel?.Invoke(source, id) is not { } level || execution.AtLevel(level) is not { } resolved)
                return null;
            executions[i] = resolved;
        }
        // Snapshot per application so a periodic effect never borrows a switched-in character's level.
        return effect with { Executions = executions };
    }

    public bool TryApplyEffect(NetworkGuid source, NetworkGuid target, string effectId, out long instanceId)
    {
        EnsureOwner();
        instanceId = 0;
        if (ResolveEffect(source, effectId) is not { } definition || !CanApply(source, target, definition)) return false;
        var state = _actors[target];
        foreach (var old in state.Effects.Values.Where(effect => definition.RemoveTags.Any(tag =>
            effect.Definition.Tags.Any(value => TagMatches(value, tag)))).ToArray()) RemoveEffect(target, old.Id);
        if (definition.DurationType == EffectDuration.Instant)
        {
            ApplyInstantAndExecutions(source, target, definition, 1);
            return true;
        }
        var now = Now;
        var existing = definition.StackType == 0 ? null : state.Effects.Values.FirstOrDefault(effect =>
            effect.Definition.Id == definition.Id && (definition.StackType == 2 || effect.Source == source));
        if (existing != null)
        {
            if (existing.Source == source) existing.Definition = definition;
            existing.Stacks = Math.Min(existing.Stacks + 1, definition.StackLimit > 0 ? definition.StackLimit : int.MaxValue);
            if (definition.RefreshDuration && definition.DurationType == EffectDuration.Timed) existing.Expires = now + definition.Duration;
            if (definition.ResetPeriod) existing.NextPeriod = now + definition.Period;
            instanceId = existing.Id;
        }
        else
        {
            var instance = new EffectInstance(++_nextEffect, definition, source, now);
            state.Effects.Add(instance.Id, instance);
            instanceId = instance.Id;
        }
        if (definition.Period > 0 && definition.ExecuteOnApplication) ApplyInstantAndExecutions(source, target, definition, 1);
        Publish(target);
        return true;
    }

    public bool RemoveEffect(NetworkGuid actor, long instanceId)
    {
        EnsureOwner();
        if (!_actors[actor].Effects.Remove(instanceId)) return false;
        Publish(actor);
        return true;
    }

    public DamageResult Damage(NetworkGuid source, NetworkGuid target, double amount, long hitId)
    {
        EnsureOwner();
        if (!_actors.ContainsKey(source) || !_actors.TryGetValue(target, out var state)
            || !double.IsFinite(amount) || amount < 0) throw new InvalidDataException("Invalid trusted damage operation.");
        var key = (source, hitId);
        if (state.Hits.Contains(key) || !IsAlive(target) || HasTag(target, "State.Property.ImmuneDamage")) return new(amount, 0, 0, false);
        state.Hits.Add(key); state.HitOrder.Enqueue(key);
        while (state.HitOrder.Count > 4096) state.Hits.Remove(state.HitOrder.Dequeue());
        var health = Attribute(target, "Health");
        var absorbed = Math.Min(amount, Math.Max(0, Attribute(target, "Shield")));
        var temporaryAbsorbed = Now < state.ShieldExpiresAt ? Math.Min(state.TimedShield, absorbed) : 0;
        state.TimedShield -= temporaryAbsorbed;
        state.Base["Shield"] = Math.Max(0, state.Base.GetValueOrDefault("Shield") - (absorbed - temporaryAbsorbed));
        var lost = Math.Min(health, amount - absorbed);
        state.Base["Health"] = health - lost;
        var killed = lost >= health;
        if (killed) Defeat(target, state);
        else Publish(target);
        return new(amount, absorbed, lost, killed);
    }

    // Server-created hits use a range separate from externally supplied idempotency keys.
    internal DamageResult ApplyCalculatedDamage(NetworkGuid source, NetworkGuid target, double amount) =>
        Damage(source, target, amount, --_nextHit);

    internal void GrantTimedShield(NetworkGuid actor, double amount, double duration)
    {
        EnsureOwner();
        if (!double.IsFinite(amount) || amount < 0 || !double.IsFinite(duration) || duration <= 0)
            throw new InvalidDataException("Invalid timed shield.");
        if (!IsAlive(actor)) return;
        var state = _actors[actor];
        state.TimedShield = amount;
        state.ShieldExpiresAt = Now + duration;
    }

    internal void ClearTimedShield(NetworkGuid actor)
    {
        EnsureOwner();
        _actors[actor].TimedShield = 0;
        _actors[actor].ShieldExpiresAt = 0;
    }

    public bool Revive(NetworkGuid actor)
    {
        EnsureOwner();
        if (!_actors.TryGetValue(actor, out var state) || IsAlive(actor) || Attribute(actor, "HealthMax") <= 0) return false;
        state.Base["Health"] = Attribute(actor, "HealthMax");
        Publish(actor);
        Revived?.Invoke(actor);
        return true;
    }

    public double Heal(NetworkGuid actor, double amount)
    {
        EnsureOwner();
        if (!double.IsFinite(amount) || amount < 0) throw new InvalidDataException("Invalid healing.");
        if (!IsAlive(actor)) return 0;
        var state = _actors[actor];
        var health = Attribute(actor, "Health");
        var added = Math.Min(amount, Math.Max(0, Attribute(actor, "HealthMax") - health));
        state.Base["Health"] = health + added;
        Publish(actor);
        return added;
    }

    public void SetBase(NetworkGuid actor, string name, double value)
    {
        EnsureOwner();
        if (!double.IsFinite(value)) throw new InvalidDataException("Nonfinite combat value.");
        var state = _actors[actor];
        if (name == "Health")
        {
            if (!IsAlive(actor)) return;
            value = Math.Clamp(value, 0, Math.Max(0, Attribute(actor, "HealthMax")));
        }
        var previousStrength = name == "Strength" ? state.Base.GetValueOrDefault("Strength", value) : 0;
        state.Base[name] = value;
        if (name == "Strength")
            TouchStrengthTick(state, Now, value < previousStrength ? Now + StrengthRecoveryDelaySeconds : null);
        if (name == "Health" && value == 0)
        {
            Defeat(actor, state);
            return;
        }
        Publish(actor);
    }

    private void Defeat(NetworkGuid actor, Combatant state)
    {
        state.Base["Shield"] = 0;
        ClearTimedShield(actor);
        state.Cooldowns.Clear();
        state.Effects.Clear();
        Publish(actor);
        Died?.Invoke(actor);
    }

    public bool Tick()
    {
        EnsureOwner();
        var changed = false;
        var now = Now;
        HashSet<ReplicatedLayout>? recoveredStates = null;
        foreach (var (actor, state) in _actors)
        {
            foreach (var effect in state.Effects.Values.ToArray())
            {
                if (!state.Effects.ContainsKey(effect.Id)) continue;
                var definition = effect.Definition;
                var limit = Math.Min(now, effect.Expires ?? now);
                if (definition.Period > 0)
                {
                    // Bounded catch-up retains the next due time for subsequent owner-thread ticks.
                    for (var i = 0; i < 64 && effect.NextPeriod <= limit && IsAlive(actor); i++)
                    {
                        ApplyInstantAndExecutions(effect.Source, actor, definition, effect.Stacks);
                        effect.NextPeriod += definition.Period;
                        changed = true;
                    }
                }
                if (effect.Expires is not { } expiry || now < expiry || definition.Period > 0 && effect.NextPeriod <= expiry) continue;
                if (definition.ExpirationPolicy == 1 && effect.Stacks > 1)
                {
                    effect.Stacks--;
                    effect.Expires = expiry + definition.Duration;
                }
                else if (definition.ExpirationPolicy == 2) effect.Expires = expiry + definition.Duration;
                else state.Effects.Remove(effect.Id);
                Publish(actor);
                changed = true;
            }
            foreach (var tag in state.Cooldowns.Where(pair => pair.Value <= now).Select(pair => pair.Key).ToArray())
                state.Cooldowns.Remove(tag);
            if (IsAlive(actor) && state.PlayerState is { } playerState && state.Base.TryGetValue("Strength", out var strength)
                && (recoveredStates ??= new(ReferenceEqualityComparer.Instance)).Add(playerState))
            {
                var start = Math.Max(state.LastStrengthTick, state.StrengthRecoverAfter);
                var dt = now - start;
                TouchStrengthTick(state, now);
                if (dt > 0 && strength < state.StrengthMax && !HasTag(actor, "State.Property.ZeroPauseRecoverStrength"))
                {
                    state.Base["Strength"] = Math.Min(state.StrengthMax, strength + dt * StrengthRecoveryPerSecond);
                    Publish(actor);
                    changed = true;
                }
            }
        }
        return changed;
    }

    private void TouchStrengthTick(Combatant state, double timestamp, double? recoverAfter = null)
    {
        state.LastStrengthTick = timestamp;
        if (recoverAfter is { } delay && delay > state.StrengthRecoverAfter)
            state.StrengthRecoverAfter = delay;
        if (state.PlayerState is not { } playerState) return;
        foreach (var other in _actors.Values)
        {
            if (!ReferenceEquals(other.PlayerState, playerState)) continue;
            other.LastStrengthTick = timestamp;
            if (recoverAfter is { } sharedDelay && sharedDelay > other.StrengthRecoverAfter)
                other.StrengthRecoverAfter = sharedDelay;
        }
    }

    private bool CanApply(NetworkGuid source, NetworkGuid target, EffectDefinition effect) =>
        _actors.ContainsKey(source) && (IsAlive(target) || effect.Executions.Any(ex => ex.CalculationClass.EndsWith(".ReliveExecution", StringComparison.OrdinalIgnoreCase)))
        && effect.UnsupportedReason == null
        && effect.Duration >= 0 && effect.Period >= 0 && double.IsFinite(effect.Duration) && double.IsFinite(effect.Period)
        && effect.RequiredTags.All(tag => HasTag(target, tag)) && !effect.IgnoredTags.Any(tag => HasTag(target, tag))
        && effect.Modifiers.All(modifier => double.IsFinite(modifier.Magnitude)
            && modifier.Operation is >= EffectModifierOperation.AddBase and <= EffectModifierOperation.AddFinal
            && (modifier.Attribute != "Health" || (effect.DurationType == EffectDuration.Instant || effect.Period > 0)
                && modifier.Operation is EffectModifierOperation.AddBase or EffectModifierOperation.AddFinal)
            && (modifier.Attribute != "Shield" || effect.DurationType == EffectDuration.Instant || effect.Period > 0)
            && (modifier.Operation != EffectModifierOperation.DivideAdditive || modifier.Magnitude > 0));

    private void ApplyInstantAndExecutions(NetworkGuid source, NetworkGuid target, EffectDefinition definition, int stacks)
    {
        if (definition.Modifiers.Count > 0)
            ApplyInstant(source, target, definition.Modifiers, stacks);
        if (definition.Executions.Count > 0)
            ApplyExecutions(source, target, definition.Executions, stacks);
    }

    private void ApplyExecutions(NetworkGuid source, NetworkGuid target, IReadOnlyList<EffectExecutionDefinition> executions, int stacks)
    {
        if (!_actors.TryGetValue(source, out var src) || !_actors.TryGetValue(target, out var dst)) return;
        foreach (var ex in executions)
        {
            var cls = ex.CalculationClass;
            if (cls.EndsWith(".ReliveExecution", StringComparison.OrdinalIgnoreCase))
            {
                if (!IsAlive(target)) Revive(target);
                continue;
            }
            if (!IsAlive(target)) continue;

            if (cls.EndsWith(".DamageExecutionCalculation", StringComparison.OrdinalIgnoreCase)
                || cls.EndsWith(".VehicleCollisionDamageExecution", StringComparison.OrdinalIgnoreCase)
                || cls.EndsWith(".DrivingCollisionDamageExecution", StringComparison.OrdinalIgnoreCase)
                || cls.EndsWith(".VehicleSkillDamageExecution", StringComparison.OrdinalIgnoreCase)
                || cls.EndsWith(".FadiaTransferDamageExecution", StringComparison.OrdinalIgnoreCase)
                || cls.EndsWith(".BP_ChiiChanCostCoinDamExecution_C", StringComparison.OrdinalIgnoreCase)
                || cls.EndsWith(".BP_ChiiChanExtraDamExecution_C", StringComparison.OrdinalIgnoreCase)
                || cls.EndsWith(".BP_GingerbreadDuelDamageExecution_C", StringComparison.OrdinalIgnoreCase))
            {
                var atkRate = ex.HasLevelRates || ex.AtkRate != 0 ? ex.AtkRate : (ex.ScaleFor("SkillCoefficient") != 0 ? ex.ScaleFor("SkillCoefficient") : ex.ScaleFor("SkillCoefficientMult", 1.0));
                var critChance = Math.Clamp(Attribute(source, "CritChance") + ex.FixedCritRate, 0.0, 1.0);
                var crit = critChance >= 1.0 || Random.Shared.NextDouble() < critChance;
                var dmg = CombatRules.CalculateNativeDamage(
                    atk: Attribute(source, "Attack"),
                    atkRate: atkRate,
                    def: Attribute(source, "Defense"),
                    defRate: ex.DefRate,
                    maxHp: Attribute(source, "HealthMax"),
                    hpRate: ex.HpRate,
                    skillExtraDmg: ex.ScaleFor("SkillCoefficientAdd") + ex.ScaleFor("PParameter1"),
                    skillDmgMult: ex.ScaleFor("SkillDmgMult"),
                    skillDmgAdd: ex.ScaleFor("SkillDmgAdd"),
                    genericDmgUp: Attribute(source, "DamageUpGeneral"),
                    element: ex.ElementType,
                    targetDef: Attribute(target, "Defense"),
                    crit: crit,
                    critDamage: Attribute(source, "CritDamage"));
                ApplyCalculatedDamage(source, target, dmg * stacks);
                if (ex.ChargeAdd > 0)
                {
                    var maxC = Math.Max(0, Attribute(source, "ChargeMax"));
                    SetBase(source, "Charge", Math.Clamp(src.Base.GetValueOrDefault("Charge") + ex.ChargeAdd * stacks, 0, maxC > 0 ? maxC : double.MaxValue));
                }
                if (ex.UnbalValue != 0)
                    dst.Base["Unbal"] = Math.Max(0, dst.Base.GetValueOrDefault("Unbal") + ex.UnbalValue * stacks);
                if (ex.HeterochromeAdd != 0)
                    src.Base["Heterochrome"] = Math.Max(0, src.Base.GetValueOrDefault("Heterochrome") + ex.HeterochromeAdd * stacks);
            }
            else if (cls.EndsWith(".CurrentHPDamageExecution", StringComparison.OrdinalIgnoreCase))
            {
                var pct = ex.ScaleFor("SkillCoefficient", ex.ScaleFor("SkillCoefficientMult", ex.ScaleFor("PParameter1")));
                if (pct > 0) ApplyCalculatedDamage(source, target, Attribute(target, "Health") * pct * stacks);
            }
            else if (cls.EndsWith(".MaxHPDamageExecution", StringComparison.OrdinalIgnoreCase))
            {
                var pct = ex.ScaleFor("SkillCoefficient", ex.ScaleFor("SkillCoefficientMult", ex.ScaleFor("PParameter1")));
                if (pct > 0) ApplyCalculatedDamage(source, target, Attribute(target, "HealthMax") * pct * stacks);
            }
            else if (cls.EndsWith(".FixedDamageExecution", StringComparison.OrdinalIgnoreCase))
            {
                var flat = ex.ScaleFor("FixedDamageValue", ex.ScaleFor("Damage", ex.ScaleFor("SkillCoefficient", ex.ScaleFor("PParameter1"))));
                if (flat > 0) ApplyCalculatedDamage(source, target, flat * stacks);
            }
            else if (cls.EndsWith(".ChargeExecution", StringComparison.OrdinalIgnoreCase))
            {
                var delta = ex.ScaleFor("PParameter1", ex.ScaleFor("SkillCoefficient", ex.ChargeAdd)) * stacks;
                var maxC = Math.Max(0, Attribute(target, "ChargeMax"));
                SetBase(target, "Charge", Math.Clamp(dst.Base.GetValueOrDefault("Charge") + delta, 0, maxC > 0 ? maxC : double.MaxValue));
            }
            else if (cls.EndsWith(".StrengthExecution", StringComparison.OrdinalIgnoreCase))
            {
                var delta = ex.ScaleFor("SkillCoefficient", ex.ScaleFor("PParameter1")) * stacks;
                SetBase(target, "Strength", Math.Clamp(dst.Base.GetValueOrDefault("Strength") + delta, 0, dst.StrengthMax));
            }
            else if (cls.EndsWith(".UnbalExecution", StringComparison.OrdinalIgnoreCase))
            {
                var delta = ex.ScaleFor("PParameter1", ex.ScaleFor("SkillCoefficient")) * stacks;
                dst.Base["Unbal"] = Math.Max(0, dst.Base.GetValueOrDefault("Unbal") + delta);
            }
            else if (cls.EndsWith(".HeterochromeExecution", StringComparison.OrdinalIgnoreCase))
            {
                var delta = ex.ScaleFor("PParameter1", ex.ScaleFor("SkillCoefficient")) * stacks;
                dst.Base["Heterochrome"] = Math.Max(0, dst.Base.GetValueOrDefault("Heterochrome") + delta);
            }
            else if (cls.EndsWith(".MaxHPRecoverHPExecution", StringComparison.OrdinalIgnoreCase)
                || cls.EndsWith(".CustomReplyHealthExecution", StringComparison.OrdinalIgnoreCase)
                || cls.EndsWith(".FoodReplyHealthExecution", StringComparison.OrdinalIgnoreCase)
                || cls.EndsWith(".DamageRecoverHPExecution", StringComparison.OrdinalIgnoreCase)
                || cls.EndsWith(".StowageTussleDirectHealExecution", StringComparison.OrdinalIgnoreCase)
                || cls.EndsWith(".BP_LacrimosaCureLevel5Execution_C", StringComparison.OrdinalIgnoreCase))
            {
                var hpRatio = ex.ScaleFor("SkillCoefficientMult", ex.ScaleFor("SkillCoefficient"));
                var flatHeal = ex.ScaleFor("PParameter1");
                var healAmount = Math.Max(0, (Attribute(target, "HealthMax") * hpRatio + flatHeal) * stacks);
                if (healAmount > 0) Heal(target, healAmount);
            }
            // SkillEffectExecution and custom script markers commit without throwing
        }
    }

    private void ApplyInstant(NetworkGuid source, NetworkGuid target, IReadOnlyList<EffectModifier> modifiers, int stacks)
    {
        foreach (var modifier in modifiers)
        {
            if (!IsAlive(target)) break;
            var state = _actors[target];
            var value = state.Base.GetValueOrDefault(modifier.Attribute);
            var amount = modifier.Magnitude * stacks;
            if (modifier.Attribute == "Health" && modifier.Operation is EffectModifierOperation.AddBase or EffectModifierOperation.AddFinal)
            {
                if (amount < 0) ApplyCalculatedDamage(source, target, -amount);
                else Heal(target, amount);
                continue;
            }
            var result = modifier.Operation switch
            {
                EffectModifierOperation.AddBase or EffectModifierOperation.AddFinal => value + amount,
                EffectModifierOperation.Override => modifier.Magnitude,
                EffectModifierOperation.MultiplyAdditive => value * (1 + (modifier.Magnitude - 1) * stacks),
                EffectModifierOperation.DivideAdditive when modifier.Magnitude != 0 => value / (1 + (modifier.Magnitude - 1) * stacks),
                EffectModifierOperation.MultiplyCompound => value * Math.Pow(modifier.Magnitude, stacks),
                _ => throw new InvalidDataException("Invalid instant effect operation.")
            };
            if (modifier.Attribute == "Strength") SetBase(target, "Strength", Math.Clamp(result, 0, state.StrengthMax));
            else if (modifier.Attribute == "Charge" && state.Base.ContainsKey("ChargeMax"))
                SetBase(target, "Charge", Math.Clamp(result, 0, Math.Max(0, Attribute(target, "ChargeMax"))));
            else state.Base[modifier.Attribute] = result;
        }
        Publish(target);
    }

    private void Publish(NetworkGuid actor, CharacterAttributes? growth = null)
    {
        var state = _actors[actor];
        foreach (var (attribute, field) in new[] { ("Health", "hp_current"), ("HealthMax", "max_hp"),
            ("Attack", "atk"), ("Charge", "charge_current") })
        {
            if (state.AbilitySystem is { } layout && state.Base.ContainsKey(attribute)
                && layout.Fields.Any(value => value.Name == field)) layout.Set(field, (float)Attribute(actor, attribute));
        }
        if (growth != null && state.AbilitySystem is { } abilitySystem)
        {
            if (abilitySystem.Fields.Any(field => field.Name == "max_hp_temp")) abilitySystem.Set("max_hp_temp", growth.MaxHealth);
            if (abilitySystem.Fields.Any(field => field.Name == "unbal_speed")) abilitySystem.Set("unbal_speed", growth.UnbalanceReset);
        }
        if (state.PlayerState is { } playerState && state.Base.TryGetValue("Strength", out var baseStrength))
        {
            var strength = Attribute(actor, "Strength");
            if (playerState.Fields.Any(field => field.Name == "strength_current"))
                playerState.Set("strength_current", (float)strength);
            foreach (var other in _actors.Values)
                if (ReferenceEquals(other.PlayerState, playerState)) other.Base["Strength"] = baseStrength;
        }
        if (state.Attributes is { } attributes)
        {
            foreach (var field in attributes.Fields)
            {
                var prefix = field.Name[..field.Name.LastIndexOf('_')];
                var attribute = prefix switch
                {
                    "hp_max" => "HealthMax",
                    "atk" => "Attack",
                    "def" => "Defense",
                    "crit" => "CritChance",
                    "crit_damage" => "CritDamage",
                    "charge_max" => "ChargeMax",
                    _ => null
                };
                if (attribute == null)
                {
                    if (growth != null) field.Set(growth.ReplicatedValue(field.Name));
                }
                else if (state.Base.TryGetValue(attribute, out var value))
                {
                    field.Set((float)(field.Name.EndsWith("_base", StringComparison.Ordinal) ? value : Attribute(actor, attribute)));
                }
            }
        }
    }

    internal void EnsureOwner()
    {
        if (Environment.CurrentManagedThreadId != _ownerThread)
            throw new InvalidOperationException("Combat state must be mutated by its owning world thread.");
    }

    private static bool TagMatches(string value, string required) => value == required || value.StartsWith(required + ".", StringComparison.Ordinal);
}
