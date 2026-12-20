using MintServer.Configuration;
using MintServer.Database;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;
using MintServer.GameServer.Game.MintServer.State;

namespace MintServer.GameServer.Server.Packet.Send.Inventory;

public static class InventoryRpcPackets
{
    public static (uint Index, BitBuffer Data) StackItem(NetworkGuid inventory, InventoryItemData item,
        bool setAmount, MintServerProtocolProfile profile)
    {
        if (profile.UsesReferenceLayouts || item.InstanceId <= 0 || item.Quantity < 0 || item.Quantity == 0 && !setAmount || item.Container != "backpack")
            throw new InvalidDataException("Invalid current ordinary inventory item.");
        return Send.Player.PlayerRpcPackets.Build(profile.Rpc(MintServerRpc.ClientInventoryNotifyMessage), writer =>
        {
            writer.Packed(inventory.Value);
            writer.Bit(true);
            writer.Write(MintServerProtocolProfiles.InventoryNotifyTypeBits, setAmount ? 8UL : 1UL);
            writer.Bit(true);
            WriteInventoryPayload(writer, profile, itemWriter =>
            {
                itemWriter.Write(16, 1);
                itemWriter.Name(UnrealName.Custom(item.TemplateId));
                // Ordinary persistent instances use a separate serial namespace from character instances.
                itemWriter.U32(unchecked((uint)item.InstanceId));
                itemWriter.U32(unchecked((uint)(item.InstanceId >> 32)) | 0x80000000);
                itemWriter.Write(64, checked((ulong)item.Quantity));
                itemWriter.U32(0);
                itemWriter.Write(64, 0);
                itemWriter.Write(64, 0);
                for (var index = 0; index < 6; index++) itemWriter.Write(16, 0);
                itemWriter.F64(0);
                itemWriter.Write(64, 0);
                itemWriter.Bit(false);
                itemWriter.U32(0);
                itemWriter.String("");
            });
            // ParameterWrapperArray argument: native ADD reads int32 flags; SETAMOUNT reads int64.
            SocialAndGachaWire.WriteWrapperArray(writer,
                [setAmount ? SocialAndGachaWire.WrapInt64(item.Quantity) : SocialAndGachaWire.WrapInt32(0)]);
        });
    }

    public static (uint Index, BitBuffer Data) Inventory(string characterId, uint slot, uint serial,
        MintServerProtocolProfile profile) =>
        Inventory(new[] { (characterId, slot, serial) }, profile);

    public static (uint Index, BitBuffer Data) Inventory(
        IReadOnlyList<(string CharacterId, uint Slot, uint Serial)> items,
        MintServerProtocolProfile profile)
    {
        return Send.Player.PlayerRpcPackets.Build(profile.Rpc(MintServerRpc.ClientSetCharacterItems), writer =>
        {
            writer.Write(16, checked((ushort)items.Count));
            foreach (var (characterId, slot, serial) in items)
            {
                writer.Name(UnrealName.Custom(characterId)); writer.U32(slot); writer.U32(serial);
            }
        });
    }

    public static (uint Index, BitBuffer Data) CharacterFormations(
        IReadOnlyList<CharacterFormationSnapshot> formations, MintServerProtocolProfile profile)
    {
        return Send.Player.PlayerRpcPackets.Build(profile.Rpc(MintServerRpc.ClientSetCharacterFormations), writer =>
        {
            writer.Write(16, checked((ushort)formations.Count));
            foreach (var formation in formations)
            {
                writer.String(formation.Name);
                writer.String(formation.UgcId);
                if (profile.ClientVersion == "1.6.5")
                {
                    // 1.6.5 FCharacterFormationData (0x40) inserts Persistent (bool) and
                    // PersistentOrder (int64) between UgcId and FormationItems.
                    writer.Bit(formation.Persistent);
                    writer.Write(64, unchecked((ulong)formation.PersistentOrder));
                }
                writer.Write(16, checked((ushort)formation.Slots.Count));
                foreach (var character in formation.Slots)
                {
                    writer.Name(UnrealName.Custom(character?.CharacterId ?? "None"));
                    writer.U32(character?.Slot ?? 0);
                    writer.U32(character?.Serial ?? 0);
                }
            }
        });
    }

    public static (uint Index, BitBuffer Data) CurrentFormationIndex(int oldIndex, int newIndex,
        MintServerProtocolProfile profile) =>
        Send.Player.PlayerRpcPackets.Build(profile.Rpc(MintServerRpc.ClientSetCurrCharacterFormationIndex), writer =>
        {
            writer.Write(32, unchecked((uint)oldIndex));
            writer.Bit(true); writer.Write(32, unchecked((uint)newIndex));
        });

    public static (uint Index, BitBuffer Data) CharacterEquippedFormation(string characterId, int formationIndex,
        MintServerProtocolProfile profile) =>
        Send.Player.PlayerRpcPackets.Build(profile.Rpc(MintServerRpc.ClientSetCharacterEquipedFormation), writer =>
        {
            writer.Name(UnrealName.Custom(characterId));
            writer.Bit(formationIndex != 0);
            if (formationIndex != 0) writer.U32(unchecked((uint)formationIndex));
        });

    public static (uint Index, BitBuffer Data) InitialInventoryItems(NetworkGuid inventory,
        IReadOnlyList<CharacterInventoryItem> items, MintServerProtocolProfile profile)
        => CharacterItems(inventory, items, profile, 3);

    public static (uint Index, BitBuffer Data) UpdateCharacterItems(NetworkGuid inventory,
        IReadOnlyList<CharacterInventoryItem> items, MintServerProtocolProfile profile)
        => CharacterItems(inventory, items, profile, 43);

    private static (uint Index, BitBuffer Data) CharacterItems(NetworkGuid inventory,
        IReadOnlyList<CharacterInventoryItem> items, MintServerProtocolProfile profile, uint notifyType)
    {
        if (profile.UsesReferenceLayouts)
        {
            throw new InvalidDataException("Character item details require the current client profile.");
        }
        ValidateCharacterItems(inventory, items);
        return Send.Player.PlayerRpcPackets.Build(profile.Rpc(MintServerRpc.ClientInventoryNotifyMessage), writer =>
        {
            writer.Packed(inventory.Value);
            writer.Bit(true);
            // Type 3 only registers absent items. Type 43 invokes the same full
            // item loader on the existing identity.
            writer.Write(MintServerProtocolProfiles.InventoryNotifyTypeBits, notifyType);
            writer.Bit(true);
            WriteInventoryPayload(writer, profile, itemWriter =>
            {
                itemWriter.Write(16, checked((ushort)items.Count));
                foreach (var item in items)
                {
                    itemWriter.Name(UnrealName.Custom(item.ItemId));
                    itemWriter.U32(item.Slot);
                    itemWriter.U32(item.Serial);
                    itemWriter.Write(64, 1); // One owned character item.
                    itemWriter.U32(0); // Durable.
                    itemWriter.Write(64, 0); // CreateTime.
                    itemWriter.Write(64, 0); // ExpireTime.
                    // The character item loader skips all character fields when this
                    // array is empty. One complete reflected record is required.
                    itemWriter.Write(16, 1);
                    WriteCharacterItem(itemWriter, item, profile);
                    for (var i = 0; i < 5; i++) itemWriter.Write(16, 0);
                    itemWriter.F64(0); // ShortcutUseTimer.
                    itemWriter.Write(64, 0); // CanUseUtcTimeTicks.
                    itemWriter.Bit(false); // bIsTemporary.
                    itemWriter.U32(0); // IsEquiped; formation and actor state are sent separately.
                    itemWriter.String(""); // ExtraJsonData.
                }
            });
            writer.Bit(false); // Default, empty ParameterWrapperArray argument.
        });
    }

    private static bool UsesItemPayloadFraming(MintServerProtocolProfile profile) =>
        profile.ClientVersion == "1.6.5";

    private static void WriteInventoryPayload(BitWriter writer, MintServerProtocolProfile profile, Action<BitWriter> writeItems)
    {
        if (!UsesItemPayloadFraming(profile))
        {
            writeItems(writer);
            return;
        }
        var inner = new BitWriter();
        writeItems(inner);
        var payload = InventoryPayloadCodec.EncodeUncompressed(inner.Buffer);
        writer.Write(16, checked((ushort)payload.Length));
        writer.Bytes(payload);
    }

    private static void ValidateCharacterItems(NetworkGuid inventory, IReadOnlyList<CharacterInventoryItem> items)
    {
        if (!inventory.Valid || items.Count > ushort.MaxValue)
        {
            throw new InvalidDataException("Invalid character inventory identity or item count.");
        }
        var identities = new HashSet<(uint Slot, uint Serial)>();
        var characters = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            if (string.IsNullOrWhiteSpace(item.ItemId) || item.ItemId.Length > 254 || !characters.Add(item.ItemId)
                || item.Slot == 0 || item.Serial == 0 || !identities.Add((item.Slot, item.Serial))
                || item.Level <= 0 || item.Experience < 0 || item.BreakthroughLevel > int.MaxValue || item.AwakenLevel > int.MaxValue
                || string.IsNullOrWhiteSpace(item.FashionId) || item.FashionId.Length > 254 || item.DyeId < -1
                || (item.EquippedFashionId is { } equipped && !ValidName(equipped))
                || item.FashionDyes.Count > ushort.MaxValue || item.Skills.Count > ushort.MaxValue
                || item.CitySkills.Count > ushort.MaxValue || item.PassiveSkills.Count > ushort.MaxValue
                || item.AwakenEffects.Count > ushort.MaxValue || item.ClaimedBreakthroughRewards.Count > ushort.MaxValue)
            {
                throw new InvalidDataException("Invalid character page item.");
            }
            var fashions = new HashSet<string>(StringComparer.Ordinal);
            foreach (var fashion in item.FashionDyes)
            {
                if (string.IsNullOrWhiteSpace(fashion.FashionId) || fashion.FashionId.Length > 254 || fashion.DyeId < -1
                    || !fashions.Add(fashion.FashionId))
                {
                    throw new InvalidDataException("Invalid character fashion dye record.");
                }
            }
            if (item.FashionDyes.Count != 0 && !item.FashionDyes.Contains(new(item.FashionId, item.DyeId)))
            {
                throw new InvalidDataException("Character fashion records omit the active selection.");
            }
            ValidateSkills(item.Skills);
            ValidateSkills(item.CitySkills);
            if (item.PassiveSkills.Any(id => !ValidName(id))
                || item.PassiveSkills.Distinct(StringComparer.Ordinal).Count() != item.PassiveSkills.Count
                || item.AwakenEffects.Any(effect => !ValidName(effect.Id))
                || item.AwakenEffects.Select(effect => effect.Id).Distinct(StringComparer.Ordinal).Count() != item.AwakenEffects.Count
                || item.ClaimedBreakthroughRewards.Any(stage => stage > int.MaxValue)
                || item.ClaimedBreakthroughRewards.Distinct().Count() != item.ClaimedBreakthroughRewards.Count)
            {
                throw new InvalidDataException("Invalid character passive, awaken or breakthrough reward records.");
            }
        }
    }

    private static bool ValidName(string value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 254 && value != "None";

    private static void ValidateSkills(IReadOnlyList<CharacterSkillLevel> skills)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var skill in skills)
        {
            if (!ValidName(skill.Id) || !ids.Add(skill.Id) || string.IsNullOrWhiteSpace(skill.Tag)
                || skill.Tag.Length > 254 || skill.Level > int.MaxValue)
            {
                throw new InvalidDataException("Invalid character skill record.");
            }
        }
    }

    private static void WriteCharacterItem(BitWriter writer, CharacterInventoryItem item, MintServerProtocolProfile profile)
    {
        var vitals = item.Vitals ?? item.Attributes.InitialVitals;
        writer.U32(checked((uint)item.Level));
        writer.U32(item.BreakthroughLevel);
        writer.U32(0); writer.U32(0); // ForkItemNetId: no unregistered weapon item.
        writer.U32(item.AwakenLevel);
        // These are session vitals, projected without persisting derived combat values.
        writer.F32(vitals.HealthPercent);
        writer.F32(vitals.MaxHealth);
        writer.F32(vitals.Charge);
        writer.F32(0); // SaveHeterochrome.
        writer.F32(vitals.Satiety);
        writer.F64(0); // SaveSatietyChangeTime.
        writer.F32(vitals.SatietyMax);
        writer.Bit(vitals.HealthPercent <= 0); // Native network bool.
        writer.U32(checked((uint)item.Experience));
        writer.Write(16, checked((ushort)item.Skills.Count));
        foreach (var skill in item.Skills)
        {
            writer.Name(UnrealName.Custom(skill.Id)); writer.Name(UnrealName.Custom(skill.Tag)); writer.U32(skill.Level);
        }
        for (var i = 0; i < 3; i++) writer.Write(16, 0); // EquipmentSlots, EquipCoreSlots, FileRead.
        writer.Write(16, checked((ushort)item.AwakenEffects.Count));
        foreach (var effect in item.AwakenEffects)
        {
            writer.Bit(effect.Unlocked); writer.Name(UnrealName.Custom(effect.Id));
        }
        writer.Write(16, checked((ushort)item.PassiveSkills.Count));
        foreach (var skill in item.PassiveSkills) writer.Name(UnrealName.Custom(skill));
        if (UsesItemPayloadFraming(profile))
        {
            // 1.6.5 FStolenAbilityNetInfo: two empty TSoftClassPtr (FString path at EngineNetVer=28) and float TargetAtk.
            WriteEmptySoftObjectPath(writer); // AbilityClass.
            WriteEmptySoftObjectPath(writer); // TargetAvatarClass.
            writer.F32(0); // TargetAtk.
        }
        else
        {
            // Legacy FStolenAbility retains the native constructor's enum/scale defaults.
            writer.Packed(0); // AbilityCfg.AbilityClass.
            writer.Write(8, 15); writer.Write(8, 2);
            writer.F32(1); // AbilityCfg.ChangeAvatarCapsuleScale.
            writer.Packed(0); writer.F32(0); // TargetAvatarClass, TargetAtk.
        }
        writer.Write(16, checked((ushort)item.CitySkills.Count));
        foreach (var skill in item.CitySkills) { writer.Name(UnrealName.Custom(skill.Id)); writer.U32(skill.Level); }
        writer.Write(16, item.EquippedFashionId == null ? 0u : 1u);
        if (item.EquippedFashionId is { } equipped) writer.Name(UnrealName.Custom(equipped));
        writer.Write(16, checked((ushort)(item.FashionDyes.Count == 0 ? 1 : item.FashionDyes.Count)));
        if (item.FashionDyes.Count == 0)
        {
            writer.Name(UnrealName.Custom(item.FashionId));
            writer.U32(unchecked((uint)item.DyeId));
        }
        else
        {
            foreach (var fashion in item.FashionDyes)
            {
                writer.Name(UnrealName.Custom(fashion.FashionId));
                writer.U32(unchecked((uint)fashion.DyeId));
            }
        }
        writer.Write(16, 0); // DecorationEquipData.
        if (UsesItemPayloadFraming(profile))
            writer.Write(16, 0); // 1.6.5 DecorationEmojiEquipData.
        writer.Write(16, checked((ushort)item.ClaimedBreakthroughRewards.Count));
        foreach (var stage in item.ClaimedBreakthroughRewards) writer.U32(stage);
        for (var i = 0; i < 4; i++) writer.U32(0);
    }

    private static void WriteEmptySoftObjectPath(BitWriter writer)
    {
        // Verified against 1.6.5 HTGame.exe (0x8a3dd91 sets EngineNetVer=28 < 29):
        // FSoftClassProperty::NetSerializeItem (0x18f6290) -> FNetBitReader::operator<<(FSoftObjectPtr&) (0x17e2630)
        // -> FArchiveUObject::SerializeSoftObjectPtr (0x1794c30) -> FNetBitReader::operator<<(FSoftObjectPath&) (0x17e25a0)
        // -> FArchive::operator<<(FString&) (0x1507480). Empty FString serializes as int32(0).
        writer.U32(0);
    }
}
