using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;
using MintServer.GameServer.Game.MintServer.State;

namespace MintServer.GameServer.Server.Packet.Send;

public static class ReplicationPackets
{
    public static void WriteProperty(BitWriter writer, ReplicatedField field)
    {
        switch (field.Kind)
        {
            case "PropertyNetRole": writer.Write(3, Convert.ToUInt64(field.Value)); break;
            case "PropertyWeaponHoldState": writer.Write(MintServerProtocolProfiles.WeaponHoldStateBits, Convert.ToUInt64(field.Value)); break;
            case "PropertyGait": writer.Write(MintServerProtocolProfiles.GaitBits, Convert.ToUInt64(field.Value)); break;
            case "PropertyBool": writer.Bit((bool)field.Value); break;
            case "PropertyU8": writer.Write(8, Convert.ToUInt64(field.Value)); break;
            case "PropertyU32": case "GameplayAbilityHandle": writer.U32(Convert.ToUInt32(field.Value)); break;
            case "PropertyI32": writer.U32(unchecked((uint)Convert.ToInt32(field.Value))); break;
            case "PropertyU64": writer.Write(64, Convert.ToUInt64(field.Value)); break;
            case "PropertyI64": writer.Write(64, unchecked((ulong)Convert.ToInt64(field.Value))); break;
            case "PropertyF32": writer.F32(Convert.ToSingle(field.Value)); break;
            case "PropertyF64": writer.F64(Convert.ToDouble(field.Value)); break;
            case "PropertyString": writer.String((string)field.Value); break;
            case "PropertyName": writer.Name((UnrealName)field.Value); break;
            case "PropertyObject": case "PropertyWeakObject": writer.Packed(((NetworkGuid)field.Value).Value); break;
            case "PropertyVector": writer.Vector((UnrealVector)field.Value); break;
            case "PropertyVectorQuantize100": writer.PackedVector((UnrealVector)field.Value, 100); break;
            case "PlayerUniqueID": writer.Write(8, 0); writer.String((string)field.Value); break;
            case "GameplayTagContainer": writer.Bit(true); break;
            case "PropertyArray<PropertyObject>":
                var objects = (NetworkGuid[])field.Value;
                WriteArray(writer, objects, (w, value) => w.Packed(value.Value));
                break;
            case "PropertyArray<PropertyName>":
                WriteArray(writer, (UnrealName[])field.Value, (w, value) => w.Name(value));
                break;
            case "PropertyArray<CampPlanNameData>":
                WriteArray(writer, (CampPlanNameValue[])field.Value, (w, value) =>
                {
                    w.Packed(1); w.Name(value.RoomId);
                    w.Packed(2); w.U32(unchecked((uint)value.PlanIndex));
                    w.Packed(3); w.String(value.PlanName);
                    w.Packed(0);
                });
                break;
            case "FastArraySerializer<GameplayAbilitySpec>":
            case "FastArraySerializerClassic<GameplayAbilitySpec>":
                var abilities = (AbilityArray)field.Value;
                // ReceiveCustomDeltaProperty reads bSupportsFastArrayDeltaStructSerialization.
                // True sets DeltaFlags |= 5 (2 -> 7) and dispatches FastArrayDeltaSerialize_DeltaSerializeStructs
                // (sub_1450A9060), which consumes the 4-int32 header plus RepID, checksum bit and RepLayout fields.
                // False sets DeltaFlags = 3 and takes the non-delta raw struct item reader (no checksum/handles).
                var supportsDeltaStructs = field.Kind == "FastArraySerializer<GameplayAbilitySpec>";
                writer.Bit(supportsDeltaStructs);
                writer.U32(abilities.ArrayReplicationKey); writer.U32(0); writer.U32(0);
                writer.U32((uint)abilities.Items.Count);
                for (var i = 0; i < abilities.Items.Count; i++)
                {
                    writer.U32((uint)(i + 1)); writer.Bit(true);
                    WriteLayout(writer, abilities.Items[i], full: true);
                }
                break;
            default: throw new InvalidOperationException($"Unimplemented replicated property type: {field.Kind}");
        }
    }

    private static void WriteArray<T>(BitWriter writer, T[] values, Action<BitWriter, T> serialize)
    {
        writer.Write(16, checked((ushort)values.Length));
        for (var i = 0; i < values.Length; i++)
        {
            writer.Packed((uint)(i + 1)); serialize(writer, values[i]);
        }
        writer.Packed(0);
    }

    public static void WriteLayout(BitWriter writer, ReplicatedLayout layout, bool full)
    {
        foreach (var field in layout.Fields)
        {
            if (field.Handle == 0 || !full && !field.HasChanges) continue;
            writer.Packed(field.Handle);
            WriteProperty(writer, field);
        }
        writer.Packed(0);
    }

    public static void WriteObject(BitWriter writer, NetworkGuid guid, ReplicatedObject value, bool actor, bool full)
    {
        var layout = value.Layout;
        var hasLayout = layout.HasProperties && (full || layout.PropertiesChanged);
        writer.Bit(hasLayout); writer.Bit(actor);
        if (!actor) { writer.Packed(guid.Value); writer.Bit(true); }
        var payload = new BitWriter();
        if (hasLayout) { payload.Bit(false); WriteLayout(payload, layout, full); }
        foreach (var field in layout.Fields.Where(f => f.Index != 0 && (full || f.HasChanges)))
        {
            var custom = new BitWriter();
            WriteProperty(custom, field);
            WriteRpc(payload, layout.MaximumIndex, field.Index, custom.Buffer);
        }
        foreach (var rpc in value.Rpcs) WriteRpc(payload, layout.MaximumIndex, rpc.Index, rpc.Data);
        writer.Packed((uint)payload.Position); writer.Bits(payload.Buffer);
    }

    private static void WriteRpc(BitWriter writer, uint maximum, uint index, BitBuffer data)
    {
        writer.Compressed(index, maximum + 1);
        writer.Packed((uint)data.Length); writer.Bits(data);
    }

    public static void WriteSpawn(BitWriter writer, WorldActor actor)
    {
        writer.Packed(actor.Guid.Value);
        if (actor.Guid.Dynamic)
        {
            writer.Packed(actor.Archetype.Value); writer.Packed(3);
            var position = actor.Position != default;
            writer.Bit(position);
            if (position) { writer.Bit(true); writer.PackedVector(actor.Position, 10); }
            writer.Bit(actor.Rotation.ShouldSerialize);
            if (actor.Rotation.ShouldSerialize) writer.Rotation(actor.Rotation);
            writer.Bit(false); writer.Bit(false);
        }
        if (actor.ControlsPlayer) { writer.Write(8, 0); writer.U32(0); }
        if (actor.PlayerStateChannelOpenFlag is bool initializationFlag)
        {
            // Current PlayerState.OnActorChannelOpen reads this before any
            // content block, then passes it to GameplayManager initialization.
            writer.Bit(initializationFlag);
        }
    }
}
