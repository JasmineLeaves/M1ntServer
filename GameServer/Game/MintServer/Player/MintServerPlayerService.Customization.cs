using System.Text.Json;
using System.Text.Json.Serialization;
using MintServer.Database;
using MintServer.GameData.Catalogs;
using MintServer.GameData.Loaders;
using MintServer.GameServer.Game.MintServer.State;
using MintServer.NteProtocol.Wire;

namespace MintServer.GameServer.Game.MintServer.Player;

internal sealed class PlayerProfileState
{
    internal const string Key = "player.profile.v1";
    public string AvatarFrameId { get; set; } = "";
    public string Signature { get; set; } = "";
    public string Birthday { get; set; } = "";
    public ParameterWrapperType? BirthdayType { get; set; }
    public bool ShowBirthday { get; set; } = true;
    public bool ShowRoleInfo { get; set; } = true;
    public string BusinessCardId { get; set; } = "";
    public string TitleId { get; set; } = "";
    [JsonExtensionData] public Dictionary<string, JsonElement>? AdditionalData { get; set; }

    internal static PlayerProfileState? Read(PlayerData? data) =>
        data != null && data.Features.TryGetValue(Key, out var value) ? value.Deserialize<PlayerProfileState>() : null;

    // Older profile edits only wrote the extension. Unrelated edits also stored an empty default there.
    internal static string SignatureFor(PlayerData data) =>
        Read(data)?.Signature is { Length: > 0 } legacy ? legacy : data.Signature;
}

public sealed partial class MintServerPlayerService
{
    private const string MasksFeatureKey = "appearance.masks.v1";
    private PlayerPersistence CustomizationStore => _persistence
        ?? throw new InvalidOperationException("Player customization requires a saved account.");

    internal void UpdateProfile(Action<PlayerProfileState> mutate)
    {
        CustomizationStore.Update(data =>
        {
            var profile = PlayerProfileState.Read(data) ?? new();
            if (string.IsNullOrEmpty(profile.Signature)) profile.Signature = data.Signature;
            mutate(profile);
            data.Signature = profile.Signature;
            data.Features[PlayerProfileState.Key] = JsonSerializer.SerializeToElement(profile);
        });
        world.ActorObject(StateGuid).Layout.Set("sign_content", CustomizationStore.Current.Signature);
    }

    internal void SetAvatar(string id)
    {
        if (!world.Assets.AvatarIds.Contains(id, StringComparer.Ordinal)) throw new InvalidDataException("Unknown avatar ID.");
        CustomizationStore.Update(data => data.AvatarId = id);
        world.ActorObject(StateGuid).Layout.Set("avatar_id", UnrealName.Custom(id));
    }

    private CharacterDefinition OwnedCharacter(string id)
    {
        var owned = CustomizationStore.Current.Characters.SingleOrDefault(c =>
            string.Equals(world.Assets.Characters[c.Key].CharacterId, id, StringComparison.OrdinalIgnoreCase)
            || string.Equals(c.Key, id, StringComparison.OrdinalIgnoreCase));
        return owned == null ? throw new InvalidDataException("Unknown or unowned character.") : world.Assets.Characters[owned.Key];
    }

    internal (string CharacterId, string FashionId) EquipFashion(string id, string fashion, int? dye)
    {
        var character = OwnedCharacter(id);
        var catalog = world.Assets.Appearance;
        if (dye < -1) throw new InvalidDataException("Invalid dye ID.");
        var resolved = PlayerAppearanceState.EquipId(catalog, character.CharacterId, fashion);
        CustomizationStore.Update(data =>
        {
            var row = data.Characters.Single(c => c.Key == character.Key);
            var previous = PlayerAppearanceState.Selection(catalog, character.CharacterId, row);
            row.FashionDyes[previous.FashionId] = previous.DyeId;
            row.FashionId = resolved;
            row.DyeId = dye ?? PlayerAppearanceState.DyeFor(catalog, character.CharacterId, resolved, row);
            row.FashionDyes[resolved] = row.DyeId;
        });
        if (_spawnedCharacters.TryGetValue(character.Key, out var actor))
        {
            var saved = CustomizationStore.Current.Characters.Single(c => c.Key == character.Key);
            var appearance = PlayerAppearanceState.ActorSelection(catalog, character.CharacterId, saved);
            var layout = world.ActorObject(actor.Pawn).Layout;
            layout.Set("fashion_id", UnrealName.Custom(appearance.FashionId));
            layout.Set("dye_id", appearance.DyeId);
        }
        return (character.CharacterId, resolved);
    }

    private static Dictionary<string, ulong> ReadMasks(PlayerData data) =>
        data.Features.TryGetValue(MasksFeatureKey, out var value) ? value.Deserialize<Dictionary<string, ulong>>() ?? [] : [];

    internal string SetAppearanceMask(string id, ulong mask)
    {
        var character = OwnedCharacter(id);
        CustomizationStore.Update(data =>
        {
            var masks = ReadMasks(data);
            masks[character.CharacterId] = mask;
            data.Features[MasksFeatureKey] = JsonSerializer.SerializeToElement(masks);
        });
        if (_spawnedCharacters.TryGetValue(character.Key, out var actor))
        {
            var layout = world.ActorObject(actor.Pawn).Layout;
            if (layout.Fields.Any(f => f.Name == "appearance_option_mask")) layout.Set("appearance_option_mask", mask);
        }
        return character.CharacterId;
    }
}
