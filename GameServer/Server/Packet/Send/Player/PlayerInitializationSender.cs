using MintServer.NteProtocol;
using MintServer.GameServer.Game.MintServer;
using MintServer.GameServer.Server.MintServer;
using MintServer.GameServer.Server.Packet.Send.Inventory;

namespace MintServer.GameServer.Server.Packet.Send.Player;

public static class PlayerInitializationSender
{
    public static void QueueActorItems(MintServerWorld world, MintServerConnection connection,
        IReadOnlyList<string>? notifications = null, bool reloadExistingCharacters = false)
    {
        var snapshot = world.Player.GetActorItemsSnapshot();
        if (!snapshot.State.Valid) return;

        var items = snapshot.Items
            .Select(item => (item.CharacterId, item.Slot, item.Serial))
            .ToArray();
        if (world.Profile.UsesReferenceLayouts)
        {
            world.Objects[snapshot.Inventory].Rpcs.Add(InventoryRpcPackets.Inventory(items, world.Profile));
        }
        if (!world.Profile.UsesReferenceLayouts && snapshot.Details.Count != 0)
        {
            var rpcs = world.ActorObject(connection.Controller).Rpcs;
            rpcs.Add(InventoryRpcPackets.InitialInventoryItems(snapshot.Inventory, snapshot.Details, world.Profile));
            // Registration skips existing identities. Retries also need the native full loader.
            if (reloadExistingCharacters)
                rpcs.Add(InventoryRpcPackets.UpdateCharacterItems(snapshot.Inventory, snapshot.Details, world.Profile));
        }

        if (!world.Profile.UsesReferenceLayouts)
        {
            QueueFormations(world);
        }

        world.ActorObject(connection.Controller).Rpcs.Add(
            PlayerRpcPackets.Object(MintServerRpc.ClientRetryClientRestart, world.Player.PawnGuid, world.Profile));

        var state = world.ActorObject(snapshot.State);
        var showAllGameUi = world.Config.ShowAllGameUi;
        var saved = world.Profile.UsesReferenceLayouts ? null : world.Player.SavedData;
        state.Rpcs.Add(PlayerRpcPackets.PlayerProperties(snapshot.State, world.Assets, world.Profile, showAllGameUi,
            saved?.WorldLevel ?? 5, saved?.MaximumWorldLevel ?? 5));
        state.Rpcs.AddRange(PlayerRpcPackets.Initialization(world.Profile,
            showAllGameUi ? notifications ?? world.Assets.FunctionActivationIds : [],
            showAllGameUi ? world.Assets.UiSwitchIds : []));
        if (!world.Profile.UsesReferenceLayouts) PlayerCustomizationSender.RestoreProfile(world);
        // Do not emit Gacha/Social post-init RPCs (323, 465, 478, 480) during entry:
        // earlier builds sent duplicate bHasParam bits so ReceivePropertiesForRPC skipped all four
        // (135400 on 1.5.14, 151411 on 1.6.5). Once fixed to single bHasParam bits in 152516,
        // 1.6.5 stalled at 100% without sending RPC 495/604/196, and MonopolyMapData also has
        // ByteProperty vs EnumProperty mismatches and three omitted fields in 1.6.5 types.jsonl.
    }

    internal static void QueueNewCharacters(MintServerWorld world, MintServerConnection connection,
        IReadOnlyList<string> characterKeys)
    {
        if (characterKeys.Count == 0) return;
        var ids = characterKeys.Select(key => world.Assets.Characters[key].CharacterId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var snapshot = world.Player.GetActorItemsSnapshot();
        var added = snapshot.Details.Where(item => ids.Contains(item.ItemId)).ToArray();
        if (added.Length == 0 || !snapshot.Inventory.Valid) return;
        world.ActorObject(connection.Controller).Rpcs.Add(
            InventoryRpcPackets.InitialInventoryItems(snapshot.Inventory, added, world.Profile));
        QueueFormations(world);
    }
    public static void QueueFormations(MintServerWorld world, int? previousIndex = null)
    {
        if (world.Profile.UsesReferenceLayouts) return;
        var items = world.Player.GetActorItemsSnapshot();
        if (!items.Inventory.Valid) return;
        var snapshot = world.Player.GetFormationsSnapshot();
        var inventory = world.Objects[items.Inventory];
        inventory.Rpcs.Add(InventoryRpcPackets.CharacterFormations(snapshot.Formations, world.Profile));
        var current = snapshot.Formations[snapshot.CurrentIndex];
        var members = current.Slots.Select(character =>
            (character?.CharacterId ?? "None", character?.Slot ?? 0, character?.Serial ?? 0)).ToArray();
        inventory.Rpcs.Add(InventoryRpcPackets.Inventory(members, world.Profile));
        foreach (var character in items.Items)
        {
            var formationIndex = current.Slots.Any(member => member?.CharacterId == character.CharacterId)
                ? snapshot.CurrentIndex
                : Enumerable.Range(0, snapshot.Formations.Count).FirstOrDefault(index =>
                    snapshot.Formations[index].Slots.Any(member => member?.CharacterId == character.CharacterId), -1);
            inventory.Rpcs.Add(InventoryRpcPackets.CharacterEquippedFormation(character.CharacterId,
                formationIndex, world.Profile));
        }
        inventory.Rpcs.Add(InventoryRpcPackets.CurrentFormationIndex(previousIndex ?? snapshot.CurrentIndex,
            snapshot.CurrentIndex, world.Profile));
    }
}
