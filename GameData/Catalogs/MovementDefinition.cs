using System.Text.Json;
using MintServer.NteProtocol.Wire;

namespace MintServer.GameData.Catalogs;

public sealed record CollisionBox(UnrealVector Minimum, UnrealVector Maximum);
public sealed record MovementBaseDefinition(string Path, UnrealVector Position, UnrealRotation Rotation, bool Relative);
public sealed record MovementDefinition(UnrealVector HalfExtents, IReadOnlyList<CollisionBox> CollisionBoxes,
    double? GravityZ, double GravityTolerance, double MaximumMoveSeconds)
{
    public static MovementDefinition Empty { get; } = new(default, [], null, 0, 0.25);
    public double JumpVelocity { get; init; }
    public byte JumpFlagMask { get; init; }

    public static bool CanOccupy(MovementDefinition definition, UnrealVector position)
    {
        if (!WorldCatalog.IsValidPosition(position)) return false;
        var hull = definition.HalfExtents;
        return !definition.CollisionBoxes.Any(box =>
            position.X > box.Minimum.X - hull.X && position.X < box.Maximum.X + hull.X
            && position.Y > box.Minimum.Y - hull.Y && position.Y < box.Maximum.Y + hull.Y
            && position.Z > box.Minimum.Z - hull.Z && position.Z < box.Maximum.Z + hull.Z);
    }
    internal static MovementDefinition Read(JsonElement parent)
    {
        if (!parent.TryGetProperty("Movement", out var element)) return Empty;
        var half = element.TryGetProperty("HalfExtents", out var size) ? WorldCatalog.Position(size) : default;
        if (half.X < 0 || half.Y < 0 || half.Z < 0)
        {
            throw new InvalidDataException("Negative movement hull size.");
        }
        List<CollisionBox> boxes = [];
        if (element.TryGetProperty("CollisionBoxes", out var solids))
        {
            foreach (var solid in solids.EnumerateArray())
            {
                var minimum = WorldCatalog.Position(solid.GetProperty("Minimum"));
                var maximum = WorldCatalog.Position(solid.GetProperty("Maximum"));
                if (minimum.X >= maximum.X || minimum.Y >= maximum.Y || minimum.Z >= maximum.Z)
                {
                    throw new InvalidDataException("Collision boxes require positive extents.");
                }
                boxes.Add(new(minimum, maximum));
            }
        }
        double? gravity = element.TryGetProperty("GravityZ", out var g) ? g.GetDouble() : null;
        var tolerance = element.TryGetProperty("GravityTolerance", out var t) ? t.GetDouble() : 10;
        var seconds = element.TryGetProperty("MaximumMoveSeconds", out var s) ? s.GetDouble() : 0.25;
        var jump = element.TryGetProperty("JumpVelocity", out var j) ? j.GetDouble() : 0;
        var jumpMask = element.TryGetProperty("JumpFlagMask", out var mask) ? mask.GetByte() : (byte)0;
        if (gravity is { } value && (!double.IsFinite(value) || value >= 0 || value < -100_000)
            || !double.IsFinite(tolerance) || tolerance is < 0 or > 1000
            || !double.IsFinite(seconds) || seconds is <= 0 or > 1
            || !double.IsFinite(jump) || jump is < 0 or > 100_000)
        {
            throw new InvalidDataException("Invalid movement gravity, tolerance or time step.");
        }
        return new(half, boxes.AsReadOnly(), gravity, tolerance, seconds) { JumpVelocity = jump, JumpFlagMask = jumpMask };
    }
}
