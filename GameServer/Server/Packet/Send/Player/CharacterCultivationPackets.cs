using MintServer.GameServer.Game.MintServer.Player;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;

namespace MintServer.GameServer.Server.Packet.Send.Player;

public static class CharacterCultivationPackets
{
    public static (uint Index, BitBuffer Data)? Result(CharacterCultivationResult result, MintServerProtocolProfile profile)
    {
        var rpc = result.Operation switch
        {
            MintServerRpc.ServerCharacterUpgrade or MintServerRpc.ServerCharacterUpgradeWithFullExps => MintServerRpc.ClientCharacterUpgrade,
            MintServerRpc.ServerCharacterBreakthrough => MintServerRpc.ClientCharacterBreakthrough,
            MintServerRpc.ServerCharacterAwaken => MintServerRpc.ClientCharacterAwaken,
            _ => (MintServerRpc?)null
        };
        if (rpc == null || !result.Changed) return null;
        return PlayerRpcPackets.Build(profile.Rpc(rpc.Value), writer =>
        {
            writer.U32(result.After.Slot); writer.U32(result.After.Serial);
            if (rpc == MintServerRpc.ClientCharacterUpgrade)
            {
                writer.Bit(true); writer.U32(result.Before.Level); writer.Bit(true); writer.U32(result.After.Level);
                writer.Bit(true); writer.U32(checked((uint)result.Before.Experience)); writer.Bit(true); writer.U32(checked((uint)result.After.Experience));
                if (result.ReturnedCards is { Count: > 0 } cards)
                {
                    writer.Bit(true);
                    writer.Write(16, checked((ushort)cards.Count));
                    foreach (var card in cards)
                    {
                        writer.U32(card.Id.Slot);
                        writer.U32(card.Id.Serial);
                        writer.Write(64, checked((ulong)card.Quantity));
                    }
                }
                else
                {
                    writer.Bit(false);
                }
            }
            else if (rpc == MintServerRpc.ClientCharacterBreakthrough)
            {
                writer.Bit(true); writer.U32(result.Before.BreakthroughLevel); writer.Bit(true); writer.U32(result.After.BreakthroughLevel);
            }
            else
            {
                writer.Bit(true); writer.U32(result.After.AwakenLevel);
                writer.Bit(true); writer.Name(UnrealName.Custom(result.After.AwakenEffects.Except(result.Before.AwakenEffects, StringComparer.Ordinal).Single()));
                // Resolved awaken drops are committed and announced through the
                // ordinary inventory SETAMOUNT/ADD stream; this optional native
                // award payload remains absent until its reflected item-array
                // layout is captured.
                writer.Bit(false);
            }
        });
    }
}
