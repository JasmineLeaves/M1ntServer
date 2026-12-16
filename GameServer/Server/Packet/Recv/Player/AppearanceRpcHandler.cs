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
            // fadia-rs real-capture framing: [leading parameter send bit=1][msgType 3 bits]
            // [InParams presence bit][u32 count][wrappers][byte-align padding].
            // M1nt used to start at msgType, so EquipReq(1) read as EquipFashionMask(3)
            // and the wrapper presence bit read as 0 ("params=0 remaining=449").
            if (!reader.Bit()) throw new InvalidDataException("Missing ServerAppearanceRpc parameter send bit.");
            var msgType = (AppearanceMsgCToS)reader.Read(3);
            var args = SocialAndGachaWire.ReadWrapperArray(reader);
            Logger.Debug($"ServerAppearanceRpc: msgType={msgType} ({(int)msgType}), params={args.Count} [{string.Join(",", args.Select(a => a.Type))}] remaining={reader.Remaining}.");
            // fadia-rs p28a capture: the real client byte-aligns the UFunction payload;
            // up to 7 padding bits remain after the wrappers (no trailing ReadParameterIndex).
            if (reader.Remaining >= 8) throw new InvalidDataException($"Trailing data in ServerAppearanceRpc (remaining={reader.Remaining}).");

            switch (msgType)
            {
                case AppearanceMsgCToS.EquipReq:
                case AppearanceMsgCToS.EquipDyeReq:
                {
                    var dyeRequest = msgType == AppearanceMsgCToS.EquipDyeReq;
                    var currentId = world.Assets.Characters[world.Player.CharacterKey].CharacterId;
                    string id, fashion;
                    int? dye = null;
                    if (dyeRequest)
                    {
                        if (args.Count == 2)
                        {
                            id = currentId;
                            fashion = SocialAndGachaWire.UnwrapNameOrString(args[0]).Trim();
                            dye = checked((int)SocialAndGachaWire.UnwrapInt64(args[1]));
                        }
                        else if (args.Count == 3)
                        {
                            id = SocialAndGachaWire.UnwrapNameOrString(args[0]).Trim();
                            fashion = SocialAndGachaWire.UnwrapNameOrString(args[1]).Trim();
                            dye = checked((int)SocialAndGachaWire.UnwrapInt64(args[2]));
                        }
                        else throw new InvalidDataException("Invalid number of fashion parameters.");
                    }
                    else
                    {
                        switch (args.Count)
                        {
                            case 1:
                                id = currentId;
                                fashion = SocialAndGachaWire.UnwrapNameOrString(args[0]).Trim();
                                break;
                            case 2:
                                id = SocialAndGachaWire.UnwrapNameOrString(args[0]).Trim();
                                fashion = SocialAndGachaWire.UnwrapNameOrString(args[1]).Trim();
                                break;
                            case 3:
                                // 1.5.14 EquipReq carries [character, fashion, extra] (fadia-rs IT-17).
                                id = SocialAndGachaWire.UnwrapNameOrString(args[0]).Trim();
                                var secondIsName = IsNameOrString(args[1]);
                                var thirdIsName = IsNameOrString(args[2]);
                                if (secondIsName) fashion = SocialAndGachaWire.UnwrapNameOrString(args[1]).Trim();
                                else if (thirdIsName) fashion = SocialAndGachaWire.UnwrapNameOrString(args[2]).Trim();
                                else throw new InvalidDataException("EquipReq has no fashion name wrapper.");
                                var extra = secondIsName ? args[2] : args[1];
                                if (IsInteger(extra)) dye = checked((int)SocialAndGachaWire.UnwrapInt64(extra));
                                break;
                            default:
                                throw new InvalidDataException("Invalid number of fashion parameters.");
                        }
                    }
                    var result = world.Player.EquipFashion(id, fashion, dye);
                    // fadia-rs: EquipDyeReq answers UnlockFashionDye(3 args); EquipReq
                    // (including the 3-arg 1.5.14 form) answers EquipRsp(2 args).
                    PlayerCustomizationSender.Fashion(session, result.CharacterId, result.FashionId, dyeRequest ? dye : null);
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

    private static bool IsNameOrString(ParameterWrapperEntry entry) =>
        entry.Type is ParameterWrapperType.Name or ParameterWrapperType.String;

    private static bool IsInteger(ParameterWrapperEntry entry) =>
        entry.Type is ParameterWrapperType.Int32 or ParameterWrapperType.Int64
            or ParameterWrapperType.UInt32 or ParameterWrapperType.UInt64;
}
