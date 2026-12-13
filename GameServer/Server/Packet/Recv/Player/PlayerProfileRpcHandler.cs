using System.Text.Json;
using MintServer.GameServer.Game.MintServer;
using MintServer.GameServer.Server.MintServer;
using MintServer.GameServer.Server.Packet.Send.Player;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;
using MintServer.Util;

namespace MintServer.GameServer.Server.Packet.Recv.Player;

public static class PlayerProfileRpcHandler
{
    private const string ProfileFeatureKey = "player.profile.v1";
    private static readonly Logger Logger = new("MintServerProfile");

    private sealed class ProfileState
    {
        public string AvatarFrameId { get; set; } = "";
        public string Signature { get; set; } = "";
        public string Birthday { get; set; } = "";
        public bool ShowBirthday { get; set; } = true;
        public bool ShowRoleInfo { get; set; } = true;
        public string BusinessCardId { get; set; } = "";
        public string TitleId { get; set; } = "";
    }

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
                    QueueReply(world, EditPlayerInfoSToC.SynAllAvatarInfo, [
                        SocialAndGachaWire.WrapName(current),
                        SocialAndGachaWire.WrapNameArray(world.Assets.AvatarIds)
                    ]);
                    break;
                }

                case EditPlayerInfoCToS.SetCurAvatarInfo:
                {
                    if (args.Count < 1) throw new InvalidDataException("SetCurAvatarInfo requires avatar ID.");
                    var avatarId = SocialAndGachaWire.UnwrapNameOrString(args[0]).Trim();
                    if (string.IsNullOrEmpty(avatarId) || avatarId.Length > 128 || avatarId.Any(char.IsControl))
                        throw new InvalidDataException("Invalid avatar ID.");
                    if (world.Assets.AvatarIds.Count > 0 && !world.Assets.AvatarIds.Contains(avatarId, StringComparer.Ordinal))
                        throw new InvalidDataException($"Unknown avatar ID '{avatarId}'.");
                    world.Player.Persistence?.Update(data => data.AvatarId = avatarId);
                    var stateLayout = world.ActorObject(world.Player.StateGuid).Layout;
                    if (stateLayout.Fields.Any(f => f.Name == "avatar_id"))
                        stateLayout.Set("avatar_id", UnrealName.Custom(avatarId));
                    QueueReply(world, EditPlayerInfoSToC.UpdateCurAvatarInfo, [SocialAndGachaWire.WrapName(avatarId)]);
                    break;
                }

                case EditPlayerInfoCToS.SetCurAvatarFrameInfo:
                {
                    if (args.Count < 1) throw new InvalidDataException("SetCurAvatarFrameInfo requires frame ID.");
                    var frameId = SocialAndGachaWire.UnwrapNameOrString(args[0]).Trim();
                    if (frameId.Length > 128 || frameId.Any(char.IsControl)) throw new InvalidDataException("Invalid avatar frame ID.");
                    UpdateProfile(world, p => p.AvatarFrameId = frameId);
                    QueueReply(world, EditPlayerInfoSToC.UpdateCurAvatarFrameInfo, [SocialAndGachaWire.WrapName(frameId)]);
                    break;
                }

                case EditPlayerInfoCToS.EditPlayerInfoSign:
                {
                    if (args.Count < 1) throw new InvalidDataException("EditPlayerInfoSign requires signature text.");
                    var sign = SocialAndGachaWire.UnwrapNameOrString(args[0]);
                    if (sign.Length > 200 || sign.Any(c => char.IsControl(c) && c != '\n'))
                        throw new InvalidDataException("Invalid player signature.");
                    UpdateProfile(world, p => p.Signature = sign);
                    QueueReply(world, EditPlayerInfoSToC.UpdatePlayerInfoSign, [SocialAndGachaWire.WrapString(sign)]);
                    break;
                }

                case EditPlayerInfoCToS.EditPlayerInfoBirthday:
                case EditPlayerInfoCToS.GMSetBirthday:
                {
                    if (args.Count < 1) throw new InvalidDataException("EditPlayerInfoBirthday requires birthday value.");
                    var birthday = args[0].Type is ParameterWrapperType.Int32 or ParameterWrapperType.Int64
                        ? SocialAndGachaWire.UnwrapInt64(args[0]).ToString()
                        : SocialAndGachaWire.UnwrapNameOrString(args[0]).Trim();
                    if (birthday.Length > 32 || birthday.Any(char.IsControl)) throw new InvalidDataException("Invalid birthday.");
                    UpdateProfile(world, p => p.Birthday = birthday);
                    QueueReply(world, EditPlayerInfoSToC.UpdatePlayerInfoBirthday, [args[0]]);
                    break;
                }

                case EditPlayerInfoCToS.ChangeBirthDayShow:
                {
                    var show = args.Count >= 1 && SocialAndGachaWire.UnwrapBool(args[0]);
                    UpdateProfile(world, p => p.ShowBirthday = show);
                    QueueReply(world, EditPlayerInfoSToC.UpdateBirthDayShow, [SocialAndGachaWire.WrapBool(show)]);
                    break;
                }

                case EditPlayerInfoCToS.ChangeRoleInfoShow:
                {
                    var show = args.Count >= 1 && SocialAndGachaWire.UnwrapBool(args[0]);
                    UpdateProfile(world, p => p.ShowRoleInfo = show);
                    QueueReply(world, EditPlayerInfoSToC.UpdateRoleInfoShow, [SocialAndGachaWire.WrapBool(show)]);
                    break;
                }

                case EditPlayerInfoCToS.SetCurBusinessCardInfo:
                {
                    if (args.Count < 1) throw new InvalidDataException("SetCurBusinessCardInfo requires card ID.");
                    var cardId = SocialAndGachaWire.UnwrapNameOrString(args[0]).Trim();
                    if (cardId.Length > 128 || cardId.Any(char.IsControl)) throw new InvalidDataException("Invalid business card ID.");
                    UpdateProfile(world, p => p.BusinessCardId = cardId);
                    QueueReply(world, EditPlayerInfoSToC.UpdateCurBusinessInfo, [SocialAndGachaWire.WrapName(cardId)]);
                    break;
                }

                case EditPlayerInfoCToS.SetCurTitleSystemInfo:
                case EditPlayerInfoCToS.ClearCurTitleSystemInfo:
                {
                    var titleId = msgType == EditPlayerInfoCToS.ClearCurTitleSystemInfo || args.Count < 1
                        ? ""
                        : SocialAndGachaWire.UnwrapNameOrString(args[0]).Trim();
                    if (titleId.Length > 128 || titleId.Any(char.IsControl)) throw new InvalidDataException("Invalid title ID.");
                    UpdateProfile(world, p => p.TitleId = titleId);
                    QueueReply(world, EditPlayerInfoSToC.UpdateCurTitleSystemInfo, [SocialAndGachaWire.WrapName(titleId)]);
                    break;
                }

                default:
                    Logger.Debug($"Unhandled ServerEditPlayerInfoRPC msgType={msgType}.");
                    break;
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or ArgumentException
            or OverflowException or System.Data.DBConcurrencyException or Microsoft.Data.Sqlite.SqliteException)
        {
            Logger.Warn($"Rejected ServerEditPlayerInfoRPC: {ex.Message}");
        }
    }

    private static void UpdateProfile(MintServerWorld world, Action<ProfileState> mutate)
    {
        if (world.Player.Persistence is not { } persistence) return;
        var profile = persistence.Snapshot.Features.TryGetValue(ProfileFeatureKey, out var el)
            ? el.Deserialize<ProfileState>() ?? new ProfileState()
            : new ProfileState();
        mutate(profile);
        persistence.SetFeature(ProfileFeatureKey, JsonSerializer.SerializeToElement(profile));
    }

    private static void QueueReply(MintServerWorld world, EditPlayerInfoSToC msgType, IReadOnlyList<ParameterWrapperEntry> args)
    {
        if (!world.Profile.TryRpc(MintServerRpc.ClientEditPlayerInfoRPC, out var idx)) return;
        world.ActorObject(world.Player.StateGuid).Rpcs.Add(PlayerRpcPackets.Build(idx, w =>
        {
            w.U32(unchecked((uint)(int)msgType));
            SocialAndGachaWire.WriteWrapperArray(w, args);
        }));
    }
}
