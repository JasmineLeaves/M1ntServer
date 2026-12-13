namespace MintServer.NteProtocol.Wire;

public readonly record struct CharacterItemId(uint Slot, uint Serial);
public sealed record CharacterExperienceMaterial(CharacterItemId Id, long Quantity);
public sealed record CharacterCultivationRequest(CharacterItemId Character,
    IReadOnlyList<CharacterExperienceMaterial> Materials, string? AbilityOrEffect = null, int? TargetLevel = null);
public sealed record CharacterSkillLevel(string Id, string Tag, uint Level);
public sealed record CharacterAwakenEffect(string Id, bool Unlocked);

public static class CharacterCultivationWire
{
    public static CharacterCultivationRequest Read(MintServerRpc rpc, BitReader reader)
    {
        if (!reader.Bit()) throw new InvalidDataException("Missing cultivation character parameter.");
        var character = new CharacterItemId(reader.U32(), reader.U32());
        if (character.Slot == 0 || character.Serial == 0) throw new InvalidDataException("Missing character item identity.");
        var materials = new List<CharacterExperienceMaterial>();
        string? name = null;
        int? level = null;
        if (rpc == MintServerRpc.ServerCharacterUpgrade)
        {
            var count = reader.Bit() ? (int)reader.Read(16) : 0;
            if (count is < 1 or > 128 || count > reader.Remaining / 128)
                throw new InvalidDataException("Invalid experience material count.");
            var ids = new HashSet<CharacterItemId>();
            for (var index = 0; index < count; index++)
            {
                var id = new CharacterItemId(reader.U32(), reader.U32());
                var quantity = unchecked((long)reader.Read(64));
                if (quantity <= 0 || !ids.Add(id)) throw new InvalidDataException("Invalid or repeated experience material.");
                materials.Add(new(id, quantity));
            }
        }
        else if (rpc is MintServerRpc.ServerCharacterAwaken or MintServerRpc.ServerUpgradeCharacterAbility
            or MintServerRpc.ServerUpgradeCharacterAbilityToLevel)
        {
            if (!reader.Bit()) throw new InvalidDataException("Missing cultivation name parameter.");
            var value = reader.Name();
            name = value.Text;
            if (string.IsNullOrEmpty(name) || name == "None" || name.Length > 254)
                throw new InvalidDataException("Unknown cultivation name.");
            if (rpc == MintServerRpc.ServerUpgradeCharacterAbilityToLevel)
            {
                level = reader.Bit() ? unchecked((int)reader.U32()) : 0;
                if (level is < 1 or > 256) throw new InvalidDataException("Invalid requested skill level.");
            }
        }
        else if (rpc == MintServerRpc.ServerCharacterBreakthroughRewardGet)
        {
            level = reader.Bit() ? unchecked((int)reader.U32()) : 0;
            if (level is < 1 or > 256) throw new InvalidDataException("Invalid reward stage.");
        }
        else if (rpc is not (MintServerRpc.ServerCharacterBreakthrough or MintServerRpc.ServerCharacterUpgradeWithFullExps))
            throw new InvalidDataException("Unsupported cultivation operation.");
        if (reader.Remaining != 0) throw new InvalidDataException("Unexpected cultivation request tail.");
        return new(character, materials, name, level);
    }
}
