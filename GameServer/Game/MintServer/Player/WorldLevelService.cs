using System.Buffers.Binary;
using MintServer.Database;
using MintServer.GameData.Loaders;
using MintServer.GameServer.Game.MintServer.State;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;

namespace MintServer.GameServer.Game.MintServer.Player;

public sealed record WorldLevelResult(bool Changed, int MessageType, uint OldWorldLevel,
    uint NewWorldLevel, uint OldMaximumWorldLevel, uint NewMaximumWorldLevel);

/// <summary>Durable world-level progression. The catalog supplies the highest observed native gate.</summary>
public sealed class WorldLevelService(PlayerPersistence persistence, GameAssets assets)
{
    public WorldLevelResult Execute(int messageType, IReadOnlyList<ParameterWrapperEntry> arguments)
    {
        var saved = persistence.Snapshot;
        var requested = RequestedLevel(arguments);
        var maximum = assets.Cultivation.Characters.Values
            .SelectMany(definition => definition.Breakthroughs.Values)
            .Select(stage => stage.RequiredWorldLevel)
            .DefaultIfEmpty(0U)
            .Max();
        if (requested == 0) requested = checked(saved.MaximumWorldLevel + 1);
        if (requested > maximum && maximum != 0)
            throw new InvalidDataException("Requested world level exceeds the captured breakthrough gates.");
        if (requested <= saved.MaximumWorldLevel && requested <= saved.WorldLevel)
            return new(false, messageType, saved.WorldLevel, saved.WorldLevel, saved.MaximumWorldLevel, saved.MaximumWorldLevel);

        var beforeWorld = saved.WorldLevel;
        var beforeMaximum = saved.MaximumWorldLevel;
        var targetMaximum = Math.Max(saved.MaximumWorldLevel, requested);
        var targetWorld = Math.Min(targetMaximum, Math.Max(saved.WorldLevel, requested));
        persistence.Update(data =>
        {
            data.MaximumWorldLevel = targetMaximum;
            data.WorldLevel = targetWorld;
        });
        return new(true, messageType, beforeWorld, targetWorld, beforeMaximum, targetMaximum);
    }

    private static uint RequestedLevel(IReadOnlyList<ParameterWrapperEntry> arguments)
    {
        if (arguments.Count == 0) return 0;
        var first = arguments[0];
        if (first.Type is not (ParameterWrapperType.Int32 or ParameterWrapperType.UInt32 or ParameterWrapperType.Enum))
            throw new InvalidDataException("World level request must carry an integer target level.");
        var value = first.BinaryData.Length switch
        {
            4 => BinaryPrimitives.ReadUInt32LittleEndian(first.BinaryData),
            _ => throw new InvalidDataException("World level integer payload has an invalid size.")
        };
        return value;
    }
}
