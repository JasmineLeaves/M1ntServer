using System.Text.Json;
using MintServer.GameServer.Game.MintServer;
using MintServer.GameServer.Server.MintServer;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;
using MintServer.Util;

namespace MintServer.GameServer.Server.Packet.Recv.Player;

public static class EquipmentRpcHandler
{
    internal const string EquipmentFeatureKey = "equipment.state.v1";
    private static readonly Logger Logger = new("MintServerEquipment");

    public sealed class EquipmentState
    {
        public Dictionary<string, string> EquippedForks { get; set; } = new(StringComparer.Ordinal);
        public HashSet<string> LockedEquipments { get; set; } = new(StringComparer.Ordinal);
        public HashSet<string> LockedForks { get; set; } = new(StringComparer.Ordinal);
    }

    public static void Handle(MintServerSession session, NetworkGuid actor, NetworkGuid target,
        MintServerRpc rpc, BitReader reader)
    {
        var world = session.World;
        if (!world.Player.PossessionAcknowledged || !world.Player.StateGuid.Valid || actor != world.Player.StateGuid
            || target != world.Actors[world.Player.StateGuid].Archetype)
            return;

        try
        {
            switch (rpc)
            {
                case MintServerRpc.ServerCharacterForkChange:
                {
                    var character = ReadItemNetId(reader);
                    var fork = ReadItemNetId(reader);
                    CharacterActionWire.End(reader);
                    var charKey = FormatNetId(character, "character");
                    var forkKey = FormatNetId(fork, "fork");
                    UpdateState(world, state =>
                    {
                        foreach (var owner in state.EquippedForks.Where(pair => pair.Value == forkKey).Select(pair => pair.Key).ToArray())
                            state.EquippedForks.Remove(owner);
                        state.EquippedForks[charKey] = forkKey;
                    });
                    Logger.Debug($"Equipped fork {forkKey} on character {charKey}.");
                    break;
                }

                case MintServerRpc.ServerCharacterForkUnequiped:
                {
                    var character = ReadItemNetId(reader);
                    var fork = ReadItemNetId(reader);
                    CharacterActionWire.End(reader);
                    var charKey = FormatNetId(character, "character");
                    var forkKey = FormatNetId(fork, "fork");
                    UpdateState(world, state =>
                    {
                        if (state.EquippedForks.TryGetValue(charKey, out var current) && current == forkKey)
                            state.EquippedForks.Remove(charKey);
                    });
                    Logger.Debug($"Unequipped fork {forkKey} from character {charKey}.");
                    break;
                }

                case MintServerRpc.ServerEquipmentItemLocked:
                {
                    var item = ReadItemNetId(reader);
                    var locked = reader.Bit();
                    CharacterActionWire.End(reader);
                    var itemKey = FormatNetId(item, "equipment");
                    UpdateState(world, state =>
                    {
                        if (locked) state.LockedEquipments.Add(itemKey);
                        else state.LockedEquipments.Remove(itemKey);
                    });
                    Logger.Debug($"Equipment {itemKey} lock={locked}.");
                    break;
                }

                case MintServerRpc.ServerForkItemLocked:
                {
                    var fork = ReadItemNetId(reader);
                    var locked = reader.Bit();
                    CharacterActionWire.End(reader);
                    var forkKey = FormatNetId(fork, "fork");
                    UpdateState(world, state =>
                    {
                        if (locked) state.LockedForks.Add(forkKey);
                        else state.LockedForks.Remove(forkKey);
                    });
                    Logger.Debug($"Fork {forkKey} lock={locked}.");
                    break;
                }
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or ArgumentException
            or OverflowException or System.Data.DBConcurrencyException or Microsoft.Data.Sqlite.SqliteException)
        {
            Logger.Warn($"Rejected {rpc}: {ex.Message}");
        }
    }

    private static (uint Slot, uint Serial) ReadItemNetId(BitReader reader) =>
        reader.Bit() ? (reader.U32(), reader.U32()) : (0U, 0U);

    private static string FormatNetId((uint Slot, uint Serial) id, string label)
    {
        if (id.Slot == 0 && id.Serial == 0)
            throw new InvalidDataException($"Missing {label} HTItemNetID.");
        return $"{id.Slot}:{id.Serial}";
    }

    private static void UpdateState(MintServerWorld world, Action<EquipmentState> mutate)
    {
        if (world.Player.Persistence is not { } persistence) return;
        var state = persistence.Snapshot.Features.TryGetValue(EquipmentFeatureKey, out var el)
            ? el.Deserialize<EquipmentState>() ?? new EquipmentState()
            : new EquipmentState();
        mutate(state);
        persistence.SetFeature(EquipmentFeatureKey, JsonSerializer.SerializeToElement(state));
    }
}
