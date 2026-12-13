using System.Collections.Frozen;
using System.Text.Json.Nodes;
using MintServer.GameServer.Game.MintServer.Activities;

namespace MintServer.GameServer.Game.MintServer.Assets;

public enum AbilityActionKind { BasicAttack, Evade, Skill, Ultimate }
public sealed record AbilityActionDefinition(AbilityActionKind Kind, string DefaultSection, IReadOnlySet<string> Sections);
public sealed record AbilityDefinition(string OuterPath, string Name, uint InputId)
{
    public AbilityActionDefinition? Action { get; init; }
    public string ReflectedClass => OuterPath + "." + (Name.StartsWith("Default__", StringComparison.Ordinal) ? Name[9..] : Name);
}
public sealed record CharacterDefinition(string Key, string ClassPath, string Name, string CharacterId,
    IReadOnlyList<AbilityDefinition> Abilities)
{
    public bool AbilitiesCaptured { get; init; } = true;
    public bool WeaponAssociationCaptured { get; init; } = true;
    public bool IsPublic { get; init; } = true;
    public bool ActorConfigurationCaptured => AbilitiesCaptured && WeaponAssociationCaptured;
    public string? SourceFile { get; init; }
    public string? WeaponKey { get; init; }
    public CharacterGrowthDefinition? Growth { get; init; }
    public string ReflectedClass => ClassPath + "." + (Name.StartsWith("Default__", StringComparison.Ordinal) ? Name[9..] : Name);
}
public sealed record WeaponDefinition(string ClassPath, string Name)
{
    public string ReflectedClass => ClassPath + "." + (Name.StartsWith("Default__", StringComparison.Ordinal) ? Name[9..] : Name);
}

/// <summary>MintServer assets are loaded completely before the UDP listener starts.</summary>
public sealed partial class GameAssets
{
    public FrozenDictionary<string, CharacterDefinition> Characters { get; }
    public FrozenDictionary<string, WeaponDefinition> Weapons { get; }
    public IReadOnlyList<string> AvatarIds { get; }
    public IReadOnlyList<string> FunctionIds { get; }
    public IReadOnlyList<string> FunctionActivationIds { get; }
    public IReadOnlyList<int> UiSwitchIds { get; private init; } = [];
    public WorldCatalog Worlds { get; }
    public IReadOnlyList<string> InitialCharacters { get; }
    public IReadOnlyList<string> Diagnostics { get; }
    public string SourceFormat { get; }
    public CombatCatalog Combat { get; private init; } = CombatCatalog.Empty;
    public CharacterAttributeCatalog CharacterAttributes { get; private init; } = CharacterAttributeCatalog.Empty;
    public CharacterCultivationCatalog Cultivation { get; private init; } = CharacterCultivationCatalog.Empty;
    internal CharacterAppearanceCatalog Appearance { get; private set; } = CharacterAppearanceCatalog.Empty;
    public MapRecordCatalog MapRecords { get; private init; } = MapRecordCatalog.Empty;
    public InventoryCatalog Inventory { get; private set; } = InventoryCatalog.Empty;
    public ActivityCatalog Activities { get; private set; } = ActivityCatalog.Empty;
    public CurveTableCatalog CurveTables { get; private init; } = CurveTableCatalog.Empty;
    public LocalizationCatalog Localization { get; private set; } = LocalizationCatalog.Empty;
    public WorldEntityCatalog WorldEntities { get; private set; } = WorldEntityCatalog.Empty;
    public GachaCatalog Gacha { get; private set; } = GachaCatalog.Empty;

    private GameAssets(Dictionary<string, CharacterDefinition> characters, Dictionary<string, WeaponDefinition> weapons,
        string[] avatarIds, string[] functionIds, WorldCatalog worlds,
        string[]? initialCharacters = null, string[]? diagnostics = null, string sourceFormat = "legacy-json")
    {
        Characters = characters.ToFrozenDictionary(StringComparer.Ordinal);
        Weapons = weapons.ToFrozenDictionary(StringComparer.Ordinal);
        AvatarIds = Array.AsReadOnly(avatarIds);
        FunctionIds = Array.AsReadOnly(functionIds);
        FunctionActivationIds = Array.AsReadOnly(functionIds
            .Where(id => !string.Equals(id, "None", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.Ordinal).ToArray());
        Worlds = worlds;
        InitialCharacters = Array.AsReadOnly(initialCharacters ?? []);
        Diagnostics = Array.AsReadOnly(diagnostics ?? []);
        SourceFormat = sourceFormat;
    }

    public WeaponDefinition? WeaponFor(string character)
    {
        if (Characters.TryGetValue(character, out var definition) && definition.WeaponKey is { } key)
            return Weapons.GetValueOrDefault(key);
        if (SourceFormat == "dumper-jsonl") return null;
        var suffix = character.Split('_')[^1];
        var name = suffix.Length == 0 ? suffix : char.ToUpperInvariant(suffix[0]) + suffix[1..];
        return Weapons.GetValueOrDefault(name);
    }

    public IReadOnlyList<string> StartingRoster(string activeCharacter, bool includeAllPublicCharacters = false)
    {
        IEnumerable<string> sequence = new[] { activeCharacter }.Concat(InitialCharacters);
        if (includeAllPublicCharacters)
        {
            sequence = sequence.Concat(Characters.Values
                .Where(character => character.IsPublic)
                .OrderBy(character => character.CharacterId, StringComparer.Ordinal)
                .ThenBy(character => character.Key, StringComparer.Ordinal)
                .Select(character => character.Key));
        }
        var keys = sequence.Distinct(StringComparer.Ordinal).ToArray();
        foreach (var key in keys)
            if (!Characters.ContainsKey(key)) throw new InvalidDataException($"Unknown initial character: {key}");
        return keys;
    }

    public static GameAssets Load(string directory, string? expectedClientSha256 = null)
    {
        if (!Directory.Exists(directory))
        {
            throw new DirectoryNotFoundException(
                $"Game assets directory not found: '{directory}'. " +
                "Clone https://github.com/JasmineLeaves/NTE-Resources into 'Resources' " +
                "(or set AssetsPath in Config/MintServer.json).");
        }
        var assets = LoadCore(directory, expectedClientSha256);
        assets.Inventory = InventoryCatalog.Load(directory, expectedClientSha256);
        assets.Activities = ActivityCatalog.Load(Path.Combine(directory, "Activities.json"), assets.Inventory);
        assets.Appearance = CharacterAppearanceCatalog.Load(Path.Combine(directory, "CharacterAppearances.json"));
        return assets;
    }

    private static GameAssets LoadCore(string directory, string? expectedClientSha256 = null)
    {
        if (File.Exists(Path.Combine(directory, "resource_manifest.jsonl")) || Directory.Exists(Path.Combine(directory, "data")))
            return LoadDumper(directory, expectedClientSha256);
        var characters = new Dictionary<string, CharacterDefinition>(StringComparer.Ordinal);
        foreach (var path in Directory.EnumerateFiles(Path.Combine(directory, "Blueprints/Character/Player"), "*.json").Order(StringComparer.Ordinal))
        {
            var key = Path.GetFileNameWithoutExtension(path);
            var config = Blueprint(path, key);
            var properties = config["Properties"]?.AsObject() ?? throw Error(path, "Missing Properties");
            var abilities = new List<AbilityDefinition>();
            foreach (var entry in new[] { "GrantedAbilities", "PassiveAbilities" }
                .SelectMany(name => properties[name]?.AsArray().AsEnumerable() ?? []))
            {
                var assetPath = entry?["AbilityClass"]?["AssetPathName"]?.GetValue<string>() ?? "";
                if (assetPath.Length == 0) continue;
                var parts = assetPath.Split('.');
                if (parts.Length != 2 || !parts[0].StartsWith("/Game/", StringComparison.Ordinal) || !parts[1].EndsWith("_C", StringComparison.Ordinal))
                    throw Error(path, $"Invalid ability reference: {assetPath}");
                var outer = parts[0];
                var relative = Path.GetDirectoryName(outer[6..]) ?? throw Error(path, "Invalid ability path");
                var name = parts[1][..^2];
                var abilityPath = Path.Combine(directory, relative, name + ".json");
                var ability = Blueprint(abilityPath, name);
                var input = Required(entry, "InputID", path) switch
                {
                    "ESkillInputIDType::InputID_None" => 0U,
                    "ESkillInputIDType::InputID_Melee" => 1U,
                    "ESkillInputIDType::InputID_Evade" => 2U,
                    "ESkillInputIDType::InputID_Skill" => 3U,
                    "ESkillInputIDType::255" => 255U,
                    var unknown => throw Error(path, $"Unknown ability input: {unknown}")
                };
                abilities.Add(new(outer, Required(ability, "Name", abilityPath), input)
                {
                    Action = input == 255 ? null : ReadAction(abilityPath, ability)
                });
            }
            characters.Add(key, new(key, ClassPath(config, path), Required(config, "Name", path),
                properties["DefaultCharacterID"]?.GetValue<string>() ?? "", abilities.AsReadOnly()));
        }
        var weapons = new Dictionary<string, WeaponDefinition>(StringComparer.Ordinal);
        foreach (var path in Directory.EnumerateFiles(Path.Combine(directory, "Blueprints/Weapon/Player"), "*.json").Order(StringComparer.Ordinal))
        {
            var key = Path.GetFileNameWithoutExtension(path);
            var config = Blueprint(path, key);
            // The Rust catalog keys weapons by the last underscore component and keeps the last entry.
            weapons[key.Split('_')[^1]] = new(ClassPath(config, path), Required(config, "Name", path));
        }
        var avatars = Rows(Path.Combine(directory, "DataTable/Avatar/AvatarDataTable.json"));
        var functionPath = Path.GetFullPath(Path.Combine(directory, "DataAssets/DataAssetSet/FunctionUnlock/FunctionUnlockDataTable.json"));
        var diagnostics = new List<string>();
        var functions = ReadFunctionIds(Rows(functionPath), functionPath, diagnostics);
        var worlds = WorldCatalog.Load(Path.Combine(directory, "Maps/Worlds.json"));
        var mapRecords = ReadMapRecords(new Dictionary<string, (JsonObject, string)>(), worlds, diagnostics);
        var gacha = GachaCatalog.Load(directory);
        return new(characters, weapons, avatars.Select(pair => pair.Key).ToArray(), functions,
            worlds, diagnostics: diagnostics.ToArray()) { MapRecords = mapRecords, Gacha = gacha };
    }

    private static string[] ReadFunctionIds(JsonObject rows, string path, List<string> diagnostics)
    {
        // The initialization message stores this list's count in 16 bits.
        if (rows.Count > ushort.MaxValue)
        {
            throw Error(path, $"Function unlock table has {rows.Count} rows, exceeding the {ushort.MaxValue} entry count limit");
        }

        var ids = new string[rows.Count];
        var rowsById = new Dictionary<string, string>(StringComparer.Ordinal);
        var index = 0;
        foreach (var (name, row) in rows)
        {
            if (row is not JsonObject values || values["ID"] is not JsonValue value
                || !value.TryGetValue<string>(out var id) || string.IsNullOrWhiteSpace(id))
            {
                throw Error(path, $"Function unlock row '{name}' must have a nonblank string ID");
            }
            if (!rowsById.TryAdd(id, name))
            {
                diagnostics.Add($"{path}: Function unlock rows '{rowsById[id]}' and '{name}' share ID '{id}'. Both entries are kept.");
            }
            ids[index++] = id;
        }
        return ids;
    }

    private static JsonArray Read(string path)
    {
        try
        {
            return JsonNode.Parse(File.ReadAllText(path)) as JsonArray ?? throw Error(path, "Expected root array");
        }
        catch (System.Text.Json.JsonException exception)
        {
            throw new InvalidDataException($"Invalid MintServer asset JSON: {path}", exception);
        }
    }

    private static AbilityActionDefinition? ReadAction(string path, JsonObject ability)
    {
        var properties = ability["Properties"];
        var tags = properties?["AbilityTags"]?.AsArray().Select(node => node?.GetValue<string>()).ToArray() ?? [];
        AbilityActionKind? kind = tags.Contains("Ability.Melee") ? AbilityActionKind.BasicAttack
            : tags.Contains("Ability.Skill") ? AbilityActionKind.Skill
            : tags.Contains("Ability.UltraSkill") ? AbilityActionKind.Ultimate
            : tags.Contains("Ability.Evade") ? AbilityActionKind.Evade : null;
        if (kind == null) return null;
        var sections = (properties?["MontageToPlays"]?.AsArray() ?? [])
            .Select(row => row?["Key"]?.GetValue<string>())
            .Where(name => !string.IsNullOrEmpty(name) && name != "DissolveMontage")
            .Select(name => name!).ToHashSet(StringComparer.Ordinal);
        var defaults = Read(path).OfType<JsonObject>()
            .Where(row => row["Type"]?.GetValue<string>() == "HTMontageSelect_Default")
            .Select(row => row["Properties"]?["PlayMontageName"]?.GetValue<string>())
            .Where(name => name != null && sections.Contains(name)).ToArray();
        if (defaults.Length != 1) return null;
        return new(kind.Value, defaults[0]!, sections.ToFrozenSet(StringComparer.Ordinal));
    }
    private static JsonObject Blueprint(string path, string key) => Read(path)
        .OfType<JsonObject>().SingleOrDefault(row => row["Type"]?.GetValue<string>() == key + "_C")
        ?? throw Error(path, $"Missing Type={key}_C");
    private static JsonObject Rows(string path)
    {
        var data = Read(path);
        return data.Count == 1 && data[0]?["Rows"] is JsonObject rows ? rows : throw Error(path, "Expected one Rows table");
    }
    private static string ClassPath(JsonObject config, string path)
    {
        var value = Required(config, "Class", path);
        var parts = value.Split('\'');
        if (parts.Length != 3 || !parts[1].Contains('.')) throw Error(path, "Invalid blueprint Class");
        return parts[1].Split('.')[0];
    }
    private static string Required(JsonNode? node, string key, string path) => node?[key]?.GetValue<string>()
        ?? throw Error(path, $"Missing {key}");
    private static InvalidDataException Error(string path, string reason) => new($"MintServer asset {path}: {reason}");
}
