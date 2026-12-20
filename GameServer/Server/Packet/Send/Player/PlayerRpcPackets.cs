using MintServer.Configuration;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;
using MintServer.GameData.Catalogs;
using MintServer.GameData.Loaders;
using MintServer.GameServer.Game.MintServer.State;

namespace MintServer.GameServer.Server.Packet.Send.Player;

public static class PlayerRpcPackets
{
    public static (uint Index, BitBuffer Data) Build(uint index, Action<BitWriter>? argument = null)
    {
        var writer = new BitWriter();
        if (argument != null) { writer.Bit(true); argument(writer); }
        return (index, writer.Buffer);
    }

    public static (uint Index, BitBuffer Data) Object(uint index, NetworkGuid guid) =>
        Build(index, writer => writer.Packed(guid.Value));

    public static (uint Index, BitBuffer Data) Object(MintServerRpc rpc, NetworkGuid guid, MintServerProtocolProfile profile) =>
        Object(profile.Rpc(rpc), guid);

    public static (uint Index, BitBuffer Data) AcknowledgeMove(float timestamp, MintServerProtocolProfile profile) =>
        Build(profile.Rpc(MintServerRpc.ClientMoveResponsePacked), writer =>
        {
            writer.Packed(33); // One acknowledgement bit and one 32-bit timestamp.
            writer.Bit(true);
            writer.F32(timestamp);
        });

    public static IEnumerable<(uint Index, BitBuffer Data)> Initialization(MintServerProtocolProfile profile,
        IReadOnlyList<string>? unlockedFunctions = null, IReadOnlyList<int>? uiSwitches = null)
    {
        yield return Build(profile.Rpc(MintServerRpc.ClientDataLayer), writer => { writer.Write(16, 0); writer.U32(0); writer.U32(0x2B); });
        yield return Build(profile.Rpc(MintServerRpc.ClientSubmittedQuest), writer => writer.Write(16, 0));
        yield return Build(profile.Rpc(MintServerRpc.ClientQuestInfo), writer =>
        {
            writer.Write(16, 0);
            for (var i = 0; i < 4; i++) writer.Bit(false);
            // RPC bool parameters have no preceding optional-presence bit.
            // Current ClientReliableQuestInfo appends bFromGM after the four names.
            if (!profile.UsesReferenceLayouts) writer.Bit(false);
        });
        if (!profile.UsesReferenceLayouts && uiSwitches is { Count: > 0 })
        {
            // The menu reads this snapshot while processing unlock events.
            yield return Build(profile.Rpc(MintServerRpc.ClientSyncSwitches), writer =>
            {
                writer.Write(16, checked((ushort)uiSwitches.Count));
                foreach (var id in uiSwitches)
                {
                    writer.U32(checked((uint)id));
                    writer.U32(1); // SwitchState: the client treats nonzero as open.
                }
            });
        }
        if (!profile.UsesReferenceLayouts && unlockedFunctions != null)
        {
            // ClientFunctionUnlock both inserts the ID and broadcasts the native
            // delegates; the generic property snapshot does not replay these events.
            foreach (var function in unlockedFunctions)
            {
                yield return Build(profile.Rpc(MintServerRpc.ClientFunctionUnlock),
                    writer => writer.Name(UnrealName.Custom(function)));
            }
        }
        yield return Build(profile.Rpc(MintServerRpc.ClientInitialRpcsFinished));
    }

    public static (uint Index, BitBuffer Data) PlayerProperties(NetworkGuid owner, GameAssets assets,
        MintServerProtocolProfile profile, bool showAllGameUi = true, uint worldLevel = 5, uint maximumWorldLevel = 5)
    {
        return Build(profile.Rpc(MintServerRpc.ClientPlayerProperties), writer =>
        {
            writer.Write(16, 1);
            // Current HTReplicatedObjectPropertyContainer::NetSerialize (0x14870bf30)
            // encodes two routing flags; zero selects the replicated owner object.
            writer.Write(profile.UsesReferenceLayouts ? 1 : 2, 0);
            writer.U32(0); writer.Packed(owner.Value);
            writer.U32((uint)MintServerLayouts.HottaProperties.Length);
            foreach (var (name, kind) in MintServerLayouts.HottaProperties)
            {
                writer.Name(UnrealName.Custom(name));
                var property = new BitWriter();
                WriteHotta(property, name, kind, assets, profile, showAllGameUi, worldLevel, maximumWorldLevel);
                var bytes = property.Buffer.Data;
                writer.U32((uint)bytes.Length); writer.Bytes(bytes); writer.U32(0);
            }
        });
    }

    private static void WriteHotta(BitWriter writer, string name, string kind, GameAssets assets,
        MintServerProtocolProfile profile, bool showAllGameUi, uint worldLevel, uint maximumWorldLevel)
    {
        if (!profile.UsesReferenceLayouts && name is "FunctionUnlockArray" or "FinishedGuide" or "TrigGuide")
        {
            // Current HTPlayerState declares TArray<FName> for all three properties
            // (FunctionUnlockArray, FinishedGuide at 0x3AC0, TrigGuide at 0x3AD0 in 1.6.5 Types.hpp).
            // When ShowAllGameUi unlocks all features on entry (e.g. CityTycoon), mark one-time force
            // guides finished so CanGuide skips their 10s input-blocking guard (Can't GuideInteract).
            IReadOnlyList<string> values = !showAllGameUi ? [] : name switch
            {
                "FunctionUnlockArray" => assets.FunctionIds,
                "FinishedGuide" => assets.ForceGuideIds,
                _ => []
            };
            if (values.Count >= ushort.MaxValue)
            {
                throw new InvalidDataException($"Current {name} must contain fewer than 65,535 names.");
            }
            writer.Write(16, (ushort)values.Count);
            foreach (var value in values)
            {
                writer.Name(UnrealName.Custom(value));
            }
            return;
        }
        if (kind == "Vec<String>")
        {
            IReadOnlyList<string> values = name switch
            {
                "UnlockAvartaIds" => assets.AvatarIds,
                "FunctionUnlockArray" => showAllGameUi ? assets.FunctionIds : Array.Empty<string>(),
                "MedalIds" => ["None", "None", "None", "None"],
                "PlayerInfoSelections" => ["None", "None", "None", "None", "None"],
                _ => []
            };
            writer.Write(16, checked((ushort)values.Count));
            foreach (var value in values) writer.String(value);
        }
        else if (kind.StartsWith("Vec<", StringComparison.Ordinal)) writer.Write(16, 0);
        else switch (kind)
        {
            case "bool": writer.Write(8, name == "HasNamed" ? 1UL : 0UL); break;
            case "u32": writer.U32(name switch { "WorldLevel" => worldLevel, "MaxWorldLevel" => maximumWorldLevel, _ => 0 }); break;
            case "u64": writer.Write(64, 0); break;
            case "String": writer.String(name == "WeathervaneID" ? "1004" : ""); break;
            case "Transform": writer.Vector(default); writer.Vector(default); writer.Vector(new(1, 1, 1)); break;
            case "SocialSetting": for (var i = 0; i < 6; i++) writer.Write(8, 1); break;
            default: throw new InvalidOperationException($"Unsupported Hotta property: {name}: {kind}");
        }
    }
}
