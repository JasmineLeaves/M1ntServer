using System.Text;
using System.Text.Json;
using MintServer.GameServer.Game.MintServer;
using MintServer.GameServer.Server.MintServer;
using MintServer.GameServer.Server.Packet.Send.Player;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;
using MintServer.Util;

namespace MintServer.GameServer.Server.Packet.Recv.Player;

/// <summary>
/// Quick-bar RPCs from the client (bag UI save/customize flows).
/// The 567 (ServerChangeEquippedQuickBarItems) save is persisted and replayed back to the client as
/// 393 (ClientRepQuickBarInfoChanged) so the world quick-bar fills in. The 393 wire format was
/// recovered from an official-server capture: 393 data = [Build flag bit][u32 reason = 2]
/// [the 567 payload's TArray&lt;EquippedQuickBarData&gt;, trimmed to the array's true end].
/// See QueueEquipped / TrimEquippedArray. The 549/550/763 signatures are still not captured, so
/// those are stored raw and replayed the same way.
/// </summary>
public static class QuickBarRpcHandler
{
    private static readonly Logger Logger = new("MintServerQuickBar");
    internal const string EquippedFeatureKey = "quickbar.equipped.v1";

    public static void Handle(MintServerSession session, NetworkGuid actor, NetworkGuid target,
        MintServerRpc rpc, BitReader reader)
    {
        var world = session.World;
        if (actor != world.Player.StateGuid) return;
        try
        {
            var payload = reader.Bits(reader.Remaining);
            var hex = ToHex(payload);
            Logger.Info($"{rpc} from {actor}: {payload.Length} bits [{hex}]");

            if (rpc == MintServerRpc.ServerChangeEquippedQuickBarItems)
            {
                world.Player.Persistence?.SetFeature(EquippedFeatureKey,
                    JsonSerializer.SerializeToElement(new { version = 1, bits = payload.Length, hex }));
                // Echo the saved bits straight back so the client applies them to the
                // replicated quick-bar state while the bag UI is still open.
                QueueEquipped(world, actor, payload);
            }
        }
        catch (Exception exception) when (exception is InvalidDataException or OverflowException)
        {
            Logger.Warn($"Rejected {rpc}: {exception.Message}");
        }
    }

    /// <summary>Replays the last saved 567 payload when the player enters the world.</summary>
    public static void QueueSavedEquipped(MintServerWorld world, NetworkGuid state)
    {
        if (world.Profile.UsesReferenceLayouts) return;
        if (world.Player.Persistence?.Snapshot.Features.TryGetValue(EquippedFeatureKey, out var saved) != true
            || saved.ValueKind != JsonValueKind.Object
            || !saved.TryGetProperty("hex", out var hex) || hex.ValueKind != JsonValueKind.String
            || !saved.TryGetProperty("bits", out var bits) || bits.ValueKind != JsonValueKind.Number) return;
        try
        {
            QueueEquipped(world, state, FromHex(hex.GetString()!, bits.GetInt32()));
            Logger.Info($"Replayed saved quick-bar payload ({bits.GetInt32()} bits) for {state}.");
        }
        catch (Exception exception) when (exception is InvalidDataException or FormatException or OverflowException)
        {
            Logger.Warn($"Skipping saved quick-bar payload: {exception.Message}");
        }
    }

    private static void QueueEquipped(MintServerWorld world, NetworkGuid state, BitBuffer payload)
    {
        // Official 393 wire format, verified bit-for-bit against capture pkt#14406 (server->client):
        //   [Build flag bit = 1] [u32 reason = 2] [TArray<EquippedQuickBarData>]
        // The 567 payload is that same array. Some captures carry one extra trailing parameter bit
        // after it, so trim to the array's true end rather than blindly dropping the last bit — which
        // would truncate the final item's FName and make the client's RPC reader hit EOF
        // (ReceivePropertiesForRPC / Reader.IsError) and drop the whole 393.
        // Build() already emits the leading flag bit, so the lambda supplies the u32 + the body.
        var body = TrimEquippedArray(payload);
        world.ActorObject(state).Rpcs.Add(PlayerRpcPackets.Build(
            world.Profile.Rpc(MintServerRpc.ClientRepQuickBarInfoChanged),
            writer =>
            {
                writer.U32(2);
                writer.Bits(body);
            }));
        Logger.Info($"{MintServerRpc.ClientRepQuickBarInfoChanged} to {state}: {body.Length} bits + u32 reason 2.");
    }

    /// <summary>
    /// Returns the leading TArray&lt;EquippedQuickBarData&gt; portion of a 567 payload:
    /// [bit hasAny][u16 count][count x { u32 SlotIndex, FName ItemID }]. Any bits after the array
    /// (a trailing parameter bit seen in some official captures) are trimmed off. Payloads that do
    /// not parse as that array are returned unchanged.
    /// </summary>
    private static BitBuffer TrimEquippedArray(BitBuffer payload)
    {
        try
        {
            var reader = payload.Reader();
            if (reader.Bit())
            {
                var count = (int) reader.Read(16);
                for (var i = 0; i < count; i++)
                {
                    reader.Read(32);   // SlotIndex
                    reader.Name();     // ItemID
                }
            }
            if (reader.Position > 0 && reader.Position < payload.Length)
                return new BitBuffer(payload.Data, reader.Position);
        }
        catch (InvalidDataException)
        {
            // Not a recognizable array; forward the payload untouched.
        }
        return payload;
    }

    private static string ToHex(BitBuffer buffer)
    {
        var builder = new StringBuilder(buffer.Data.Length * 2);
        foreach (var value in buffer.Data) builder.Append(value.ToString("x2"));
        return builder.ToString();
    }

    private static BitBuffer FromHex(string hex, int bits)
    {
        if (bits <= 0 || bits > hex.Length * 8) throw new InvalidDataException("Saved quick-bar payload is malformed.");
        var data = new byte[(hex.Length + 1) / 2];
        for (var i = 0; i < hex.Length; i += 2)
            data[i / 2] = Convert.ToByte(hex.Substring(i, Math.Min(2, hex.Length - i)), 16);
        return new BitBuffer(data, bits);
    }
}