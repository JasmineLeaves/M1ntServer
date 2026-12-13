using System.Text.Json;
using MintServer.GameServer.Game.MintServer;
using MintServer.GameServer.Server.MintServer;
using MintServer.GameServer.Server.Packet.Send.Player;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;
using MintServer.Util;

namespace MintServer.GameServer.Server.Packet.Recv.Player;

public static class AppearanceRpcHandler
{
    private const string MasksFeatureKey = "appearance.masks.v1";
    private const string DecorationsFeatureKey = "appearance.decorations.v1";
    private static readonly Logger Logger = new("MintServerAppearance");

    public static void Handle(MintServerSession session, NetworkGuid actor, NetworkGuid target, BitReader reader)
    {
        var world = session.World;
        if (!world.Player.PossessionAcknowledged || !world.Player.StateGuid.Valid || actor != world.Player.StateGuid
            || target != world.Actors[world.Player.StateGuid].Archetype)
            return;

        try
        {
            var msgType = (AppearanceMsgCToS)reader.Read(3);
            var args = SocialAndGachaWire.ReadWrapperArray(reader);
            if (reader.Remaining != 0) throw new InvalidDataException("Trailing data in ServerAppearanceRpc.");
            Logger.Debug($"ServerAppearanceRpc: msgType={msgType} ({(int)msgType}), params={args.Count} [{string.Join(",", args.Select(a => a.Type))}].");

            switch (msgType)
            {
                case AppearanceMsgCToS.EquipReq:
                {
                    if (args.Count < 1) throw new InvalidDataException("Equip_Req requires fashion ID.");
                    var (characterId, fashionId) = args.Count >= 2
                        ? (SocialAndGachaWire.UnwrapNameOrString(args[0]).Trim(), SocialAndGachaWire.UnwrapNameOrString(args[1]).Trim())
                        : (world.Assets.Characters[world.Player.CharacterKey].CharacterId, SocialAndGachaWire.UnwrapNameOrString(args[0]).Trim());
                    var resolved = world.Assets.Appearance.ResolveId(characterId, fashionId)
                        ?? throw new InvalidDataException($"Unknown fashion '{fashionId}' for character '{characterId}'.");
                    var charKey = ResolveCharacterKey(world, characterId);
                    world.Player.Persistence?.Update(data =>
                    {
                        var ch = data.Characters.FirstOrDefault(c => string.Equals(c.Key, charKey, StringComparison.OrdinalIgnoreCase));
                        if (ch != null) ch.FashionId = resolved;
                    });
                    QueueReply(world, AppearanceMsgSToC.EquipRsp, [
                        SocialAndGachaWire.WrapName(characterId),
                        SocialAndGachaWire.WrapName(resolved)
                    ]);
                    break;
                }

                case AppearanceMsgCToS.EquipDyeReq:
                {
                    if (args.Count < 2) throw new InvalidDataException("EquipDye_Req requires fashion and dye ID.");
                    string characterId, fashionId;
                    int dyeId;
                    if (args.Count >= 3)
                    {
                        characterId = SocialAndGachaWire.UnwrapNameOrString(args[0]).Trim();
                        fashionId = SocialAndGachaWire.UnwrapNameOrString(args[1]).Trim();
                        dyeId = (int)SocialAndGachaWire.UnwrapInt64(args[2]);
                    }
                    else
                    {
                        characterId = world.Assets.Characters[world.Player.CharacterKey].CharacterId;
                        fashionId = SocialAndGachaWire.UnwrapNameOrString(args[0]).Trim();
                        dyeId = (int)SocialAndGachaWire.UnwrapInt64(args[1]);
                    }
                    var resolved = world.Assets.Appearance.ResolveId(characterId, fashionId)
                        ?? throw new InvalidDataException($"Unknown fashion '{fashionId}' for character '{characterId}'.");
                    var charKey = ResolveCharacterKey(world, characterId);
                    world.Player.Persistence?.Update(data =>
                    {
                        var ch = data.Characters.FirstOrDefault(c => string.Equals(c.Key, charKey, StringComparison.OrdinalIgnoreCase));
                        if (ch != null)
                        {
                            ch.FashionId = resolved;
                            ch.DyeId = dyeId;
                            ch.FashionDyes[resolved] = dyeId;
                        }
                    });
                    QueueReply(world, AppearanceMsgSToC.UnlockFashionDye, [
                        SocialAndGachaWire.WrapName(characterId),
                        SocialAndGachaWire.WrapName(resolved),
                        SocialAndGachaWire.WrapInt32(dyeId)
                    ]);
                    break;
                }

                case AppearanceMsgCToS.EquipFashionMask:
                {
                    if (args.Count < 1) throw new InvalidDataException("Equip_FashionMask requires mask value.");
                    var mask = unchecked((ulong)SocialAndGachaWire.UnwrapInt64(args[^1]));
                    var characterId = args.Count >= 2
                        ? SocialAndGachaWire.UnwrapNameOrString(args[0]).Trim()
                        : world.Assets.Characters[world.Player.CharacterKey].CharacterId;
                    if (world.Player.Persistence is { } persistence)
                    {
                        var masks = persistence.Snapshot.Features.TryGetValue(MasksFeatureKey, out var el)
                            ? el.Deserialize<Dictionary<string, ulong>>() ?? []
                            : [];
                        masks[characterId] = mask;
                        persistence.SetFeature(MasksFeatureKey, JsonSerializer.SerializeToElement(masks));
                    }
                    if (world.Player.PawnGuid.Valid)
                    {
                        var pawnLayout = world.ActorObject(world.Player.PawnGuid).Layout;
                        if (pawnLayout.Fields.Any(f => f.Name == "appearance_option_mask"))
                            pawnLayout.Set("appearance_option_mask", mask);
                    }
                    QueueReply(world, AppearanceMsgSToC.EquipRsp, [
                        SocialAndGachaWire.WrapName(characterId),
                        SocialAndGachaWire.WrapInt64(unchecked((long)mask))
                    ]);
                    break;
                }

                case AppearanceMsgCToS.BuyReq:
                case AppearanceMsgCToS.EquipDecorationReq:
                {
                    var itemId = args.Count >= 1 ? SocialAndGachaWire.UnwrapNameOrString(args[0]).Trim() : "";
                    if (string.IsNullOrEmpty(itemId) || itemId.Length > 128 || itemId.Any(char.IsControl))
                        throw new InvalidDataException("Invalid appearance item ID.");
                    if (world.Player.Persistence is { } persistence)
                    {
                        var list = persistence.Snapshot.Features.TryGetValue(DecorationsFeatureKey, out var el)
                            ? el.Deserialize<HashSet<string>>() ?? []
                            : [];
                        list.Add(itemId);
                        persistence.SetFeature(DecorationsFeatureKey, JsonSerializer.SerializeToElement(list));
                    }
                    var replyType = msgType == AppearanceMsgCToS.BuyReq ? AppearanceMsgSToC.BuyRsp : AppearanceMsgSToC.UnlockDecorationRsp;
                    QueueReply(world, replyType, [SocialAndGachaWire.WrapName(itemId)]);
                    break;
                }

                default:
                    Logger.Debug($"Unhandled ServerAppearanceRpc msgType={msgType}.");
                    break;
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or ArgumentException
            or OverflowException or System.Data.DBConcurrencyException or Microsoft.Data.Sqlite.SqliteException)
        {
            Logger.Warn($"Rejected ServerAppearanceRpc: {ex.Message}");
        }
    }

    private static string ResolveCharacterKey(MintServerWorld world, string characterId) =>
        world.Assets.Characters.Values.FirstOrDefault(c =>
            string.Equals(c.CharacterId, characterId, StringComparison.OrdinalIgnoreCase)
            || string.Equals(c.Key, characterId, StringComparison.OrdinalIgnoreCase))?.Key ?? characterId;

    private static void QueueReply(MintServerWorld world, AppearanceMsgSToC msgType, IReadOnlyList<ParameterWrapperEntry> args)
    {
        if (!world.Profile.TryRpc(MintServerRpc.ClientAppearanceRpc, out var idx)) return;
        world.ActorObject(world.Player.StateGuid).Rpcs.Add(PlayerRpcPackets.Build(idx, w =>
        {
            w.Write(3, (ulong)msgType);
            SocialAndGachaWire.WriteWrapperArray(w, args);
        }));
    }
}
