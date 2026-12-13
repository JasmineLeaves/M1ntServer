using System.Text.Json;
using MintServer.GameServer.Server.MintServer;
using MintServer.GameServer.Server.Packet.Send.Player;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;
using MintServer.Util;

namespace MintServer.GameServer.Server.Packet.Recv.Player;

public static class PlayerProfileRpcHandler
{
    private static readonly Logger Logger = new("MintServerProfile");

    public static void Handle(MintServerSession session, NetworkGuid actor, NetworkGuid target, BitReader reader)
    {
        var world = session.World;
        if (!world.Player.PossessionAcknowledged || !world.Player.StateGuid.Valid || actor != world.Player.StateGuid
            || target != world.Actors[world.Player.StateGuid].Archetype)
            return;

        try
        {
            var msgType = (EditPlayerInfoCToS)unchecked((int)reader.U32());
            var args = SocialAndGachaWire.ReadWrapperArray(reader);
            if (reader.Remaining != 0) throw new InvalidDataException("Trailing data in ServerEditPlayerInfoRPC.");
            Logger.Debug($"ServerEditPlayerInfoRPC: msgType={msgType} ({(int)msgType}), params={args.Count} [{string.Join(",", args.Select(a => a.Type))}].");

            switch (msgType)
            {
                case EditPlayerInfoCToS.QueryCurAvatarInfo:
                {
                    var current = world.Player.Persistence?.Snapshot.AvatarId ?? "";
                    PlayerCustomizationSender.Profile(world, EditPlayerInfoSToC.SynAllAvatarInfo, [
                        SocialAndGachaWire.WrapName(current),
                        SocialAndGachaWire.WrapNameArray(world.Assets.AvatarIds)
                    ]);
                    break;
                }

                case EditPlayerInfoCToS.SetCurAvatarInfo:
                {
                    if (args.Count != 1) throw new InvalidDataException("SetCurAvatarInfo requires avatar ID.");
                    var avatarId = SocialAndGachaWire.UnwrapNameOrString(args[0]).Trim();
                    if (string.IsNullOrEmpty(avatarId) || avatarId.Length > 128 || avatarId.Any(char.IsControl))
                        throw new InvalidDataException("Invalid avatar ID.");
                    world.Player.SetAvatar(avatarId);
                    PlayerCustomizationSender.Profile(world, EditPlayerInfoSToC.UpdateCurAvatarInfo, [SocialAndGachaWire.WrapName(avatarId)]);
                    break;
                }

                case EditPlayerInfoCToS.SetCurAvatarFrameInfo:
                {
                    if (args.Count != 1) throw new InvalidDataException("SetCurAvatarFrameInfo requires frame ID.");
                    var frameId = SocialAndGachaWire.UnwrapNameOrString(args[0]).Trim();
                    if (frameId.Length > 128 || frameId.Any(char.IsControl)) throw new InvalidDataException("Invalid avatar frame ID.");
                    world.Player.UpdateProfile(p => p.AvatarFrameId = frameId);
                    PlayerCustomizationSender.Profile(world, EditPlayerInfoSToC.UpdateCurAvatarFrameInfo, [SocialAndGachaWire.WrapName(frameId)]);
                    break;
                }

                case EditPlayerInfoCToS.EditPlayerInfoSign:
                {
                    if (args.Count != 1) throw new InvalidDataException("EditPlayerInfoSign requires signature text.");
                    var sign = SocialAndGachaWire.UnwrapNameOrString(args[0]);
                    if (sign.Length > 200 || sign.Any(c => char.IsControl(c) && c != '\n'))
                        throw new InvalidDataException("Invalid player signature.");
                    world.Player.UpdateProfile(p => p.Signature = sign);
                    PlayerCustomizationSender.Profile(world, EditPlayerInfoSToC.UpdatePlayerInfoSign, [SocialAndGachaWire.WrapString(sign)]);
                    break;
                }

                case EditPlayerInfoCToS.EditPlayerInfoBirthday:
                case EditPlayerInfoCToS.GMSetBirthday:
                {
                    if (args.Count != 1) throw new InvalidDataException("EditPlayerInfoBirthday requires birthday value.");
                    var birthday = args[0].Type is ParameterWrapperType.Int32 or ParameterWrapperType.Int64
                        ? SocialAndGachaWire.UnwrapInt64(args[0]).ToString()
                        : SocialAndGachaWire.UnwrapNameOrString(args[0]).Trim();
                    if (birthday.Length > 32 || birthday.Any(char.IsControl)) throw new InvalidDataException("Invalid birthday.");
                    world.Player.UpdateProfile(p =>
                    {
                        p.Birthday = birthday;
                        p.BirthdayType = args[0].Type;
                    });
                    PlayerCustomizationSender.Profile(world, EditPlayerInfoSToC.UpdatePlayerInfoBirthday, [args[0]]);
                    break;
                }

                case EditPlayerInfoCToS.ChangeBirthDayShow:
                {
                    if (args.Count != 1) throw new InvalidDataException("Expected one visibility flag.");
                    var show = SocialAndGachaWire.UnwrapBool(args[0]);
                    world.Player.UpdateProfile(p => p.ShowBirthday = show);
                    PlayerCustomizationSender.Profile(world, EditPlayerInfoSToC.UpdateBirthDayShow, [SocialAndGachaWire.WrapBool(show)]);
                    break;
                }

                case EditPlayerInfoCToS.ChangeRoleInfoShow:
                {
                    if (args.Count != 1) throw new InvalidDataException("Expected one visibility flag.");
                    var show = SocialAndGachaWire.UnwrapBool(args[0]);
                    world.Player.UpdateProfile(p => p.ShowRoleInfo = show);
                    PlayerCustomizationSender.Profile(world, EditPlayerInfoSToC.UpdateRoleInfoShow, [SocialAndGachaWire.WrapBool(show)]);
                    break;
                }

                case EditPlayerInfoCToS.SetCurBusinessCardInfo:
                {
                    if (args.Count != 1) throw new InvalidDataException("SetCurBusinessCardInfo requires card ID.");
                    var cardId = SocialAndGachaWire.UnwrapNameOrString(args[0]).Trim();
                    if (cardId.Length > 128 || cardId.Any(char.IsControl)) throw new InvalidDataException("Invalid business card ID.");
                    world.Player.UpdateProfile(p => p.BusinessCardId = cardId);
                    PlayerCustomizationSender.Profile(world, EditPlayerInfoSToC.UpdateCurBusinessInfo, [SocialAndGachaWire.WrapName(cardId)]);
                    break;
                }

                case EditPlayerInfoCToS.SetCurTitleSystemInfo:
                case EditPlayerInfoCToS.ClearCurTitleSystemInfo:
                {
                    if (args.Count != (msgType == EditPlayerInfoCToS.SetCurTitleSystemInfo ? 1 : 0))
                        throw new InvalidDataException("Unexpected title parameters.");
                    var titleId = msgType == EditPlayerInfoCToS.ClearCurTitleSystemInfo
                        ? ""
                        : SocialAndGachaWire.UnwrapNameOrString(args[0]).Trim();
                    if (titleId.Length > 128 || titleId.Any(char.IsControl)) throw new InvalidDataException("Invalid title ID.");
                    world.Player.UpdateProfile(p => p.TitleId = titleId);
                    PlayerCustomizationSender.Profile(world, EditPlayerInfoSToC.UpdateCurTitleSystemInfo, [SocialAndGachaWire.WrapName(titleId)]);
                    break;
                }

                default:
                    Logger.Debug($"Unhandled ServerEditPlayerInfoRPC msgType={msgType}.");
                    break;
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or ArgumentException
            or OverflowException or JsonException or System.Data.DBConcurrencyException or Microsoft.Data.Sqlite.SqliteException)
        {
            Logger.Warn($"Rejected ServerEditPlayerInfoRPC: {ex.Message}");
        }
    }
}
