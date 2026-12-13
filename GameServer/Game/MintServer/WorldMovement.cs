using MintServer.GameServer.Game.MintServer.Assets;
using MintServer.NteProtocol.Wire;

namespace MintServer.GameServer.Game.MintServer;

public readonly record struct MovementTransform(UnrealVector Position, UnrealRotation Rotation)
{
    public bool IsValid => WorldCatalog.IsValidPosition(Position)
        && double.IsFinite(Rotation.Pitch) && double.IsFinite(Rotation.Yaw) && double.IsFinite(Rotation.Roll);

    public UnrealVector Apply(UnrealVector local)
    {
        var pitch = (Rotation.Pitch % 360) * Math.PI / 180;
        var yaw = (Rotation.Yaw % 360) * Math.PI / 180;
        var roll = (Rotation.Roll % 360) * Math.PI / 180;
        var cp = Math.Cos(pitch); var sp = Math.Sin(pitch);
        var cy = Math.Cos(yaw); var sy = Math.Sin(yaw);
        var cr = Math.Cos(roll); var sr = Math.Sin(roll);
        return new(Position.X + cp * cy * local.X + (sr * sp * cy - cr * sy) * local.Y - (cr * sp * cy + sr * sy) * local.Z,
            Position.Y + cp * sy * local.X + (sr * sp * sy + cr * cy) * local.Y + (cy * sr - cr * sp * sy) * local.Z,
            Position.Z + sp * local.X - sr * cp * local.Y + cr * cp * local.Z);
    }
}

/// <summary>Receive-thread-owned movement bases and explicit server collision policy.</summary>
public sealed class WorldMovement
{
    private sealed record BaseState(MovementTransform Transform, bool Relative,
        IReadOnlyDictionary<UnrealName, MovementTransform> Bones);
    private readonly Dictionary<NetworkGuid, BaseState> _bases = [];
    private double _verticalVelocity;
    private bool _falling;

    public void SetBase(NetworkGuid guid, MovementTransform transform, bool relative,
        IReadOnlyDictionary<UnrealName, MovementTransform>? bones = null)
    {
        if (!guid.Valid || !transform.IsValid || bones?.Values.Any(value => !value.IsValid) == true)
        {
            throw new ArgumentException("A movement base requires a known GUID and finite server transform.");
        }
        // Copy so a caller cannot mutate the registered bone transforms from another thread.
        _bases[guid] = new(transform, relative, bones?.ToDictionary(pair => pair.Key, pair => pair.Value) ?? []);
    }

    public bool RemoveBase(NetworkGuid guid) => _bases.Remove(guid);
    public bool HasBases => _bases.Count > 0;
    public void Reset()
    {
        _verticalVelocity = 0;
        _falling = false;
    }

    public bool TryResolve(CurrentPackedMovement move, out CurrentPackedMovement absolute, bool allowUnregisteredStaticBases = false)
    {
        absolute = move;
        if (!WorldCatalog.IsValidPosition(move.Location)) return false;
        if (!move.MovementBase.Valid) return move.BaseBone == null;
        if (!_bases.TryGetValue(move.MovementBase, out var basis))
        {
            if (!allowUnregisteredStaticBases || move.BaseBone != null) return false;
            absolute = move with { MovementBase = default, BaseBone = null };
            return true;
        }
        var transform = basis.Transform;
        if (move.BaseBone is { } bone && !basis.Bones.TryGetValue(bone, out transform))
        {
            return false;
        }
        // Registered bone transforms, like primitive transforms, are in world space.
        var location = basis.Relative ? transform.Apply(move.Location) : move.Location;
        if (!WorldCatalog.IsValidPosition(location)) return false;
        absolute = move with { Location = location, MovementBase = default, BaseBone = null };
        return true;
    }

    public static bool CanOccupy(MovementDefinition definition, UnrealVector position) =>
        WorldCatalog.IsValidPosition(position) && !definition.CollisionBoxes.Any(box => Inside(definition, box, position));

    public static bool CanTraverse(MovementDefinition definition, UnrealVector from, UnrealVector to) =>
        WorldCatalog.IsValidPosition(from) && CanOccupy(definition, to)
        && !definition.CollisionBoxes.Any(box => Intersects(definition, box, from, to));

    public bool TryValidate(MovementDefinition definition, UnrealVector from, CurrentPackedMovement? previous,
        CurrentPackedMovement next, out string error)
    {
        error = "Movement intersects configured server collision.";
        if (!CanTraverse(definition, from, next.Location)) return false;
        if (definition.GravityZ is not { } gravity) return true;
        // The native mode has additional navigation/custom encodings; this optional policy
        // only claims walking and falling, not those unimplemented physics modes.
        error = "Movement mode or interval is outside the configured gravity policy.";
        if (next.MovementMode is not (1 or 3)) return false;
        var dt = previous is { } old ? next.Timestamp - old.Timestamp : 0;
        if (dt < 0) dt += 240;
        if (!float.IsFinite(dt) || dt < 0 || dt > definition.MaximumMoveSeconds)
        {
            return false;
        }
        if (next.MovementMode == 3)
        {
            var velocity = _verticalVelocity;
            if (!_falling)
            {
                velocity = (next.CompressedFlags & definition.JumpFlagMask) != 0 ? definition.JumpVelocity : 0;
            }
            var expected = from.Z + velocity * dt + 0.5 * gravity * dt * dt;
            error = "Movement violates configured server gravity prediction.";
            if (Math.Abs(next.Location.Z - expected) > definition.GravityTolerance) return false;
            _verticalVelocity = velocity + gravity * dt;
            _falling = true;
        }
        else
        {
            Reset();
        }
        return true;
    }

    private static bool Inside(MovementDefinition definition, CollisionBox box, UnrealVector p)
    {
        var h = definition.HalfExtents;
        return p.X > box.Minimum.X - h.X && p.X < box.Maximum.X + h.X
            && p.Y > box.Minimum.Y - h.Y && p.Y < box.Maximum.Y + h.Y
            && p.Z > box.Minimum.Z - h.Z && p.Z < box.Maximum.Z + h.Z;
    }

    private static bool Intersects(MovementDefinition definition, CollisionBox box, UnrealVector from, UnrealVector to)
    {
        var h = definition.HalfExtents;
        var enter = 0.0; var exit = 1.0;
        bool Axis(double start, double end, double minimum, double maximum)
        {
            var delta = end - start;
            if (Math.Abs(delta) < 1e-12) return start > minimum && start < maximum;
            var a = (minimum - start) / delta; var b = (maximum - start) / delta;
            enter = Math.Max(enter, Math.Min(a, b));
            exit = Math.Min(exit, Math.Max(a, b));
            return enter < exit;
        }
        return Axis(from.X, to.X, box.Minimum.X - h.X, box.Maximum.X + h.X)
            && Axis(from.Y, to.Y, box.Minimum.Y - h.Y, box.Maximum.Y + h.Y)
            && Axis(from.Z, to.Z, box.Minimum.Z - h.Z, box.Maximum.Z + h.Z)
            && enter < 1 && exit > 0;
    }
}
