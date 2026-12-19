using MintServer.GameServer.Game.MintServer;
using MintServer.GameServer.Game.MintServer.Player;
using MintServer.GameServer.Server.MintServer;
using MintServer.GameServer.Server.Packet.Send.Inventory;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;

namespace MintServer.GameServer.Server.Packet.Send.Player;

internal static class PlayerCustomizationSender
{
    internal static void RestoreProfile(MintServerWorld world)
    {
        if (PlayerProfileState.Read(world.Player.Persistence?.Current) is not { } profile) return;
        if (profile.AvatarFrameId.Length > 0)
            Profile(world, EditPlayerInfoSToC.UpdateCurAvatarFrameInfo, [SocialAndGachaWire.WrapName(profile.AvatarFrameId)]);
        if (profile.BusinessCardId.Length > 0)
            Profile(world, EditPlayerInfoSToC.UpdateCurBusinessInfo, [SocialAndGachaWire.WrapName(profile.BusinessCardId)]);
        if (profile.TitleId.Length > 0)
            Profile(world, EditPlayerInfoSToC.UpdateCurTitleSystemInfo, [SocialAndGachaWire.WrapName(profile.TitleId)]);
        if (profile.Birthday.Length > 0)
        {
            var value = profile.BirthdayType switch
            {
                ParameterWrapperType.Int32 when int.TryParse(profile.Birthday, out var i) => SocialAndGachaWire.WrapInt32(i),
                ParameterWrapperType.Int64 when long.TryParse(profile.Birthday, out var l) => SocialAndGachaWire.WrapInt64(l),
                ParameterWrapperType.Name => SocialAndGachaWire.WrapName(profile.Birthday),
                _ => SocialAndGachaWire.WrapString(profile.Birthday)
            };
            Profile(world, EditPlayerInfoSToC.UpdatePlayerInfoBirthday, [value]);
        }
        Profile(world, EditPlayerInfoSToC.UpdateBirthDayShow, [SocialAndGachaWire.WrapBool(profile.ShowBirthday)]);
        Profile(world, EditPlayerInfoSToC.UpdateRoleInfoShow, [SocialAndGachaWire.WrapBool(profile.ShowRoleInfo)]);
    }

    internal static void Profile(MintServerWorld world, EditPlayerInfoSToC type, IReadOnlyList<ParameterWrapperEntry> args)
    {
        if (!world.Profile.TryRpc(MintServerRpc.ClientEditPlayerInfoRPC, out var index)) return;
        world.ActorObject(world.Player.StateGuid).Rpcs.Add(PlayerRpcPackets.Build(index, w =>
        {
            w.U32((uint)type);
            SocialAndGachaWire.WriteWrapperArray(w, args);
        }));
    }

    internal static void Fashion(MintServerSession session, string id, string fashion, int? dye)
    {
        var world = session.World;
        var snapshot = world.Player.GetActorItemsSnapshot();
        var item = snapshot.Details.Single(detail => detail.ItemId == id);
        world.ActorObject(session.Connection.Controller).Rpcs.Add(
            InventoryRpcPackets.UpdateCharacterItems(snapshot.Inventory, [item], world.Profile));
        var args = new List<ParameterWrapperEntry> { SocialAndGachaWire.WrapName(id), SocialAndGachaWire.WrapName(fashion) };
        if (dye.HasValue) args.Add(SocialAndGachaWire.WrapInt32(dye.Value));
        Appearance(world, dye.HasValue ? AppearanceMsgSToC.UnlockFashionDye : AppearanceMsgSToC.EquipRsp, args);
    }

    internal static void Appearance(MintServerWorld world, AppearanceMsgSToC type, IReadOnlyList<ParameterWrapperEntry> args)
    {
        if (!world.Profile.TryRpc(MintServerRpc.ClientAppearanceRpc, out var index)) return;
        world.ActorObject(world.Player.StateGuid).Rpcs.Add(PlayerRpcPackets.Build(index, w =>
        {
            w.Write(MintServerProtocolProfiles.AppearanceMsgSToCBits, (ulong)type);
            SocialAndGachaWire.WriteWrapperArray(w, args);
        }));
    }
}
