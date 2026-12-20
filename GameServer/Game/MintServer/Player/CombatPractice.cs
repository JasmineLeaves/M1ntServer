using MintServer.GameData.Catalogs;
using MintServer.GameData.Loaders;
using MintServer.NteProtocol.Wire;

namespace MintServer.GameServer.Game.MintServer.Player;

/// <summary>A session-local sparring encounter using explicit MintServer rules.</summary>
public sealed class CombatPractice(MintServerWorld world, TimeProvider clock)
{
    private enum Mechanic { None, BuildMomentum, SpendMomentum, Shield }
    private sealed record Strike(double Multiplier, double Reach, double Radius, double Windup, double Cooldown,
        double Speed = 0, string Element = "Physical", Mechanic Mechanic = Mechanic.None);
    private sealed record Windup(NetworkGuid Source, NetworkGuid Target, UnrealVector Direction,
        Strike Strike, double Due, uint Handle, short Prediction);
    private sealed record Flight(NetworkGuid Source, NetworkGuid Target, UnrealVector Origin, UnrealVector Direction,
        Strike Strike, double LaunchedAt, double Traveled, double Amount);

    private const string Mint = "/Game/Blueprints/Abilities/Player/Ability_019_Mint/";
    private const string Adler = "/Game/Blueprints/Abilities/Player/Ability_033_Adler/";
    private static readonly Dictionary<string, Strike> PlayerStrikes = new(StringComparer.Ordinal)
    {
        [Mint + "GA_Mint019_Melee.GA_Mint019_Melee_C"] = new(1.1, 240, 44, 0.18, 0.4, Mechanic: Mechanic.BuildMomentum),
        [Mint + "GA_Mint019_Skill.GA_Mint019_Skill_C"] = new(1.8, 390, 80, 0.24, 1.8, Element: "Anima", Mechanic: Mechanic.SpendMomentum),
        [Mint + "GA_Mint019_UltraSkill.GA_Mint019_UltraSkill_C"] = new(3.1, 480, 115, 0.4, 6, Element: "Anima"),
        [Adler + "GA_Adler_Skill.GA_Adler_Skill_C"] = new(1.4, 330, 64, 0.25, 2.5, Element: "Incantation", Mechanic: Mechanic.Shield),
        [Adler + "GA_Adler_UltraSkill.GA_Adler_UltraSkill_C"] = new(2.8, 1250, 20, 0.28, 6, 1400, "Incantation"),
    };
    private static readonly Strike OpponentStrike = new(1, 325, 32, 0.45, 1.65);

    private readonly List<Windup> _windups = [];
    private readonly List<Flight> _flights = [];
    private readonly Dictionary<(NetworkGuid Actor, string Ability), double> _cooldowns = [];
    private NetworkGuid _opponent;
    private UnrealVector _opponentPosition;
    private bool _running;
    private double _nextOpponentAttack;
    private double _opponentReviveAt;
    private NetworkGuid _fallenPlayer;
    private double _playerReviveAt;
    private int _momentum;
    private string _lastOutcome = "—";
    private double Now => (double)clock.GetTimestamp() / clock.TimestampFrequency;
    public bool Enabled => world.Config.CombatPracticeEnabled && !world.Profile.UsesReferenceLayouts;
    public bool Running => _running;
    public NetworkGuid Opponent => _running ? _opponent : default;
    public int ActiveProjectiles => _flights.Count;

    public string Start()
    {
        world.Combat.EnsureOwner();
        var pawn = world.Player.PawnGuid;
        if (!Enabled) return "战斗演练需要当前协议及 CombatPracticeEnabled=true。";
        if (_running) return Describe();
        if (!world.Player.PossessionAcknowledged || !world.Combat.IsAlive(pawn) || world.Player.PendingTeleport != null)
            return "角色尚未就绪，无法开始演练。";
        if (!world.Assets.Characters[world.Player.CharacterKey].Abilities.Any(ability =>
            ability.Action != null && PlayerStrikes.ContainsKey(ability.ReflectedClass)))
            return "当前角色没有配置演练招式。";
        var (origin, yaw) = PlayerPose();
        var target = CombatRules.Along(origin, CombatRules.Facing(yaw), 240);
        if (!WorldMovement.CanOccupy(world.MovementDefinition, target)
            || double.IsFinite(CombatRules.WallHit(origin, target, 38, world.MovementDefinition.CollisionBoxes)))
            return "前方没有足够空间放置演练对手。";
        if (!_opponent.Valid)
        {
            // Reserve an identity in the same world, but never export a synthetic actor or layout.
            _opponent = world.Guids.Dynamic();
            world.Combat.Register(_opponent, new Dictionary<string, double>
            {
                ["Health"] = 360, ["HealthMax"] = 360, ["Attack"] = 145, ["Defense"] = 45,
                ["Resist.Incantation"] = 0.15, ["Resist.Anima"] = 0.1
            });
        }
        world.Combat.Revive(_opponent);
        world.Combat.Heal(_opponent, world.Combat.Attribute(_opponent, "HealthMax"));
        _opponentPosition = target;
        _opponentReviveAt = 0;
        _nextOpponentAttack = Now + 1.5;
        _lastOutcome = "演练开始";
        _running = true;
        return Describe();
    }

    public string Stop()
    {
        world.Combat.EnsureOwner();
        if (!_running) return "当前没有战斗演练。";
        _running = false;
        Interrupt();
        _cooldowns.Clear();
        _momentum = 0;
        world.Combat.ClearTimedShield(world.Player.PawnGuid);
        return "战斗演练已结束。";
    }

    public string Describe()
    {
        world.Combat.EnsureOwner();
        var pawn = world.Player.PawnGuid;
        if (!_running) return _fallenPlayer.Valid ? "演练已结束；角色正在等待复活。" : "当前没有战斗演练。";
        return FormattableString.Invariant($"演练：角色 HP {world.Combat.Attribute(pawn, "Health"):0.##}，护盾 {world.Combat.Attribute(pawn, "Shield"):0.##}，蓄势 {_momentum}/3；对手 HP {world.Combat.Attribute(_opponent, "Health"):0.##}，坐标 {_opponentPosition}；飞行投射物 {_flights.Count}；{_lastOutcome}。");
    }

    internal bool CanCommit(NetworkGuid actor, AbilityDefinition ability) => !_running
        || !PlayerStrikes.ContainsKey(ability.ReflectedClass)
        || world.Player.PendingTeleport == null && _windups.Count + _flights.Count < 24
            && (world.Config.ZeroSkillCooldowns || _cooldowns.GetValueOrDefault((actor, ability.ReflectedClass)) <= Now);

    internal void Commit(NetworkGuid actor, AbilityDefinition ability, uint handle, short prediction)
    {
        if (!_running || !PlayerStrikes.TryGetValue(ability.ReflectedClass, out var strike)) return;
        var now = Now;
        if (!world.Config.ZeroSkillCooldowns)
            _cooldowns[(actor, ability.ReflectedClass)] = now + strike.Cooldown;
        _windups.Add(new(actor, _opponent, CombatRules.Facing(PlayerPose().Yaw), strike, now + strike.Windup, handle, prediction));
    }

    internal void Cancel(NetworkGuid actor, uint handle, short prediction) =>
        _windups.RemoveAll(value => value.Source == actor && value.Handle == handle && value.Prediction == prediction);

    internal void Interrupt()
    {
        _windups.Clear();
        _flights.Clear();
    }

    internal void LeaveCharacter(NetworkGuid actor)
    {
        RemoveAttacks(actor);
        _momentum = 0;
        if (_running) world.Combat.ClearTimedShield(actor);
    }

    internal void Died(NetworkGuid actor)
    {
        if (!_running) return;
        RemoveAttacks(actor);
        if (actor == _opponent)
        {
            _opponentReviveAt = Now + 4;
        }
        else if (actor == world.Player.PawnGuid)
        {
            _fallenPlayer = actor;
            _momentum = 0;
            foreach (var key in _cooldowns.Keys.Where(key => key.Actor == actor).ToArray())
                _cooldowns.Remove(key);
            _playerReviveAt = Now + 3;
            world.Player.MarkCombatDeath();
        }
    }

    internal bool Tick()
    {
        var changed = false;
        var now = Now;
        if (_fallenPlayer.Valid && now >= _playerReviveAt)
        {
            var pawn = _fallenPlayer;
            _fallenPlayer = default;
            if (pawn == world.Player.PawnGuid && world.Combat.Revive(pawn))
            {
                world.Player.RestartAfterCombat();
                _nextOpponentAttack = now + 1.5;
                _lastOutcome = "角色已复活，等待接管确认";
                changed = true;
            }
        }
        if (!_running) return changed;
        var player = world.Player.PawnGuid;
        if (world.Player.PendingTeleport != null || !world.Player.PossessionAcknowledged)
        {
            RemoveAttacks(player);
            _nextOpponentAttack = Math.Max(_nextOpponentAttack, now + OpponentStrike.Windup);
            return changed;
        }
        if (!world.Combat.IsAlive(_opponent) && now >= _opponentReviveAt)
        {
            changed |= world.Combat.Revive(_opponent);
            _nextOpponentAttack = now + 1.5;
        }
        foreach (var attack in _windups.Where(value => value.Due <= now).OrderBy(value => value.Due).ToArray())
        {
            if (!_windups.Remove(attack) || !world.Combat.IsAlive(attack.Source)) continue;
            changed |= Release(attack, now);
        }
        foreach (var flight in _flights.ToArray())
        {
            if (!_flights.Remove(flight) || !world.Combat.IsAlive(flight.Source)) continue;
            var traveled = Math.Min(flight.Strike.Reach, Math.Max(flight.Traveled, (now - flight.LaunchedAt) * flight.Strike.Speed));
            var origin = CombatRules.Along(flight.Origin, flight.Direction, flight.Traveled);
            var end = CombatRules.Along(flight.Origin, flight.Direction, traveled);
            var impact = Trace(flight.Target, flight.Strike, origin, end);
            if (impact)
            {
                Resolve(flight.Source, flight.Target, flight.Strike, flight.Amount);
                changed = true;
            }
            else if (traveled < flight.Strike.Reach && !Blocked(origin, end, flight.Strike.Radius))
            {
                _flights.Add(flight with { Traveled = traveled });
            }
        }
        if (now >= _nextOpponentAttack && world.Combat.IsAlive(_opponent) && world.Combat.IsAlive(player))
        {
            var position = Position(player);
            if (CombatRules.LengthSquared(_opponentPosition, position) <= OpponentStrike.Reach * OpponentStrike.Reach)
            {
                _windups.Add(new(_opponent, player, CombatRules.Direction(_opponentPosition, position),
                    OpponentStrike, now + OpponentStrike.Windup, 0, 0));
                _nextOpponentAttack = now + OpponentStrike.Cooldown;
            }
        }
        return changed;
    }

    private bool Release(Windup attack, double now)
    {
        var strike = attack.Strike;
        var shield = strike.Mechanic == Mechanic.Shield;
        if (shield) world.Combat.GrantTimedShield(attack.Source, world.Combat.Attribute(attack.Source, "HealthMax") * 0.15, 4);
        var multiplier = strike.Multiplier;
        if (strike.Mechanic == Mechanic.SpendMomentum)
        {
            multiplier *= 1 + _momentum * 0.2;
            _momentum = 0;
        }
        var origin = Position(attack.Source);
        if (strike.Speed > 0)
        {
            if (!world.Combat.IsAlive(attack.Target)) return false;
            _flights.Add(new(attack.Source, attack.Target, origin, attack.Direction, strike, now, 0,
                Calculate(attack.Source, attack.Target, strike, multiplier)));
            return true;
        }
        var end = CombatRules.Along(origin, attack.Direction, strike.Reach);
        // A sweep starting in an overlapping target must still be aimed toward it.
        var target = Position(attack.Target);
        if ((target.X - origin.X) * attack.Direction.X + (target.Y - origin.Y) * attack.Direction.Y
                + (target.Z - origin.Z) * attack.Direction.Z < 0 || !Trace(attack.Target, strike, origin, end))
        {
            _lastOutcome = "挥击未命中";
            return shield;
        }
        Resolve(attack.Source, attack.Target, strike, Calculate(attack.Source, attack.Target, strike, multiplier));
        return true;
    }

    private bool Trace(NetworkGuid target, Strike strike, UnrealVector from, UnrealVector to) =>
        world.Combat.IsAlive(target) && CombatRules.SphereHit(from, to, Position(target), 42 + strike.Radius)
            < CombatRules.WallHit(from, to, strike.Radius, world.MovementDefinition.CollisionBoxes);

    private bool Blocked(UnrealVector from, UnrealVector to, double radius) =>
        double.IsFinite(CombatRules.WallHit(from, to, radius, world.MovementDefinition.CollisionBoxes));

    private double Calculate(NetworkGuid source, NetworkGuid target, Strike strike, double multiplier)
    {
        var combat = world.Combat;
        return CombatRules.Damage(combat.Attribute(source, "Attack"), multiplier, combat.Attribute(target, "Defense"),
            combat.Attribute(source, "CritChance"), combat.Attribute(source, "CritDamage"),
            combat.Attribute(source, "DamageBonus." + strike.Element), combat.Attribute(target, "Resist." + strike.Element),
            Random.Shared.NextDouble());
    }

    private void Resolve(NetworkGuid source, NetworkGuid target, Strike strike, double amount)
    {
        var result = world.Combat.ApplyCalculatedDamage(source, target, amount);
        if (strike.Mechanic == Mechanic.BuildMomentum && (result.Absorbed > 0 || result.HealthLost > 0))
            _momentum = Math.Min(3, _momentum + 1);
        var side = target == _opponent ? "对手" : "角色";
        _lastOutcome = FormattableString.Invariant($"{side}受到 {result.HealthLost:0.##} 伤害（护盾吸收 {result.Absorbed:0.##}）{(result.Killed ? "并倒下" : "")}");
    }

    private void RemoveAttacks(NetworkGuid actor)
    {
        _windups.RemoveAll(value => value.Source == actor || value.Target == actor);
        _flights.RemoveAll(value => value.Source == actor || value.Target == actor);
    }

    private (UnrealVector Position, double Yaw) PlayerPose()
    {
        var player = world.Actors[world.Player.PawnGuid];
        return (player.Position, world.Player.LastMove?.ControlRotation.Yaw ?? player.Rotation.Yaw);
    }

    private UnrealVector Position(NetworkGuid actor) => actor == _opponent ? _opponentPosition : world.Actors[actor].Position;
}
