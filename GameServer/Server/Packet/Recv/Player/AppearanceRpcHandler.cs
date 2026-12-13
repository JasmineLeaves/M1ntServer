using System.Text.Json;
using MintServer.GameServer.Server.MintServer;
using MintServer.GameServer.Server.Packet.Send.Player;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;
using MintServer.Util;

namespace MintServer.GameServer.Server.Packet.Recv.Player;

public static class AppearanceRpcHandler
{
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
                case AppearanceMsgCToS.EquipDyeReq:
                {
                    var dyeRequest = msgType == AppearanceMsgCToS.EquipDyeReq;
                    var required = dyeRequest ? 2 : 1;
                    if (args.Count != required && args.Count != required + 1)
                        throw new InvalidDataException("Invalid number of fashion parameters.");
                    var id = args.Count > required ? SocialAndGachaWire.UnwrapNameOrString(args[0]).Trim()
                        : world.Assets.Characters[world.Player.CharacterKey].CharacterId;
                    var fashion = SocialAndGachaWire.UnwrapNameOrString(args[^required]).Trim();
                    int? dye = dyeRequest ? checked((int)SocialAndGachaWire.UnwrapInt64(args[^1])) : null;
                    var result = world.Player.EquipFashion(id, fashion, dye);
                    PlayerCustomizationSender.Fashion(session, result.CharacterId, result.FashionId, dye);
                    break;
                }
                case AppearanceMsgCToS.EquipFashionMask:
                {
                    if (args.Count is < 1 or > 2) throw new InvalidDataException("Invalid fashion mask parameters.");
                    var id = args.Count == 2 ? SocialAndGachaWire.UnwrapNameOrString(args[0]).Trim()
                        : world.Assets.Characters[world.Player.CharacterKey].CharacterId;
                    var mask = unchecked((ulong)SocialAndGachaWire.UnwrapInt64(args[^1]));
                    var characterId = world.Player.SetAppearanceMask(id, mask);
                    PlayerCustomizationSender.Appearance(world, AppearanceMsgSToC.EquipRsp, [
                        SocialAndGachaWire.WrapName(characterId), SocialAndGachaWire.WrapInt64(unchecked((long)mask))]);
                    break;
                }
                case AppearanceMsgCToS.BuyReq:
                case AppearanceMsgCToS.EquipDecorationReq:
                    throw new InvalidOperationException("Decoration ownership and purchase rules are not available.");

                default:
                    Logger.Debug($"Unhandled ServerAppearanceRpc msgType={msgType}.");
                    break;
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or ArgumentException
            or OverflowException or JsonException or System.Data.DBConcurrencyException or Microsoft.Data.Sqlite.SqliteException)
        {
            Logger.Warn($"Rejected ServerAppearanceRpc: {ex.Message}");
        }
    }
}
