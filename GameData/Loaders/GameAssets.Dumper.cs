using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MintServer.NteProtocol;

namespace MintServer.GameData.Loaders;

public sealed partial class GameAssets
{
    private sealed record DumpBody(string Object, string Class, string Kind, string File, JsonObject? Values, bool Default);

    private static GameAssets LoadDumper(string directory, string? expectedClientSha256 = null)
    {
        directory = Path.GetFullPath(directory);
        var statePath = Path.Combine(directory, "resource_state.json");
        if (File.Exists(statePath))
        {
            var state = JsonNode.Parse(File.ReadAllText(statePath));
            if (state?["status"]?.GetValue<string>() is "collecting" or "discovering")
                throw Error(statePath, "Dumper capture is still running");
        }
        // The projection helper owns the temporary JSON trees and lookup indexes.
        // Drop those roots before deserializing the independent catalogs, even in Debug.
        var assets = ProjectDump(directory, expectedClientSha256);
        assets.Localization = LocalizationCatalog.Load(directory);
        assets.WorldEntities = WorldEntityCatalog.Load(directory);
        assets.Gacha = GachaCatalog.Load(directory);
        return assets;
    }

    private static GameAssets ProjectDump(string directory, string? expectedClientSha256)
    {
        var bodies = new List<DumpBody>();
        var tables = new Dictionary<string, (JsonObject Rows, string File)>(StringComparer.Ordinal);
        var diagnostics = new List<string>();
        ReadDumpInputs(directory, bodies, tables, expectedClientSha256 ?? MintServerProtocolProfiles.Client165.ClientSha256);
        ReadCultivationResources(directory, tables, diagnostics, expectedClientSha256);
        LoadOfflineCombatSupplement(directory, bodies, tables, out var offlineWeapons, diagnostics);
        var curves = CurveTableCatalog.Load(directory);
        (JsonObject Rows, string File) FindTable(string asset, bool required)
        {
            var matches = tables.Where(pair => pair.Key.EndsWith("." + asset, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length == 1) return matches[0].Value;
            if (matches.Length > 1 || required) throw Error(directory, $"Expected one captured {asset} table, found {matches.Length}");
            return (new JsonObject(), directory);
        }
        var characterRows = FindTable("DT_Character", required: false).Rows;
        var byClass = bodies.GroupBy(body => body.Class, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.OrderByDescending(body => body.Default)
                .ThenByDescending(body => body.Kind == "RuntimeActor")
                .ThenBy(body => body.Object, StringComparer.Ordinal).First(), StringComparer.OrdinalIgnoreCase);
        var byObject = new Dictionary<string, DumpBody>(StringComparer.OrdinalIgnoreCase);
        foreach (var b in bodies) byObject.TryAdd(b.Object, b);
        var characters = new Dictionary<string, CharacterDefinition>(StringComparer.Ordinal);
        var weapons = new Dictionary<string, WeaponDefinition>(StringComparer.Ordinal);
        var characterPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in characterRows)
        {
            var element = row.Value?["ElementData"];
            if (element?["_type"]?.GetValue<string>() != "/Script/HTGame.CharacterItemData") continue;
            var reference = Reference(element["value"]?["CharacterActorClass"]);
            if (reference != null) characterPaths[reference] = row.Key;
        }
        // A focused capture may omit DT_Character but still contains actual
        // player actors. Their DefaultCharacterID is an independent source.
        foreach (var body in bodies)
        {
            if (!body.Class.StartsWith("/Game/Blueprints/Character/Player/", StringComparison.Ordinal)) continue;
            var id = Field(body.Values, "DefaultCharacterID")?.GetValue<string>();
            if (!string.IsNullOrEmpty(id) && id != "None") characterPaths.TryAdd(body.Class, id);
        }
        foreach (var (path, id) in characterPaths.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            var (package, name) = SplitClass(path, directory);
            var key = name[..^2];
            byClass.TryGetValue(path, out var body);
            var abilities = new List<AbilityDefinition>();
            var abilityFieldsCaptured = body != null;
            if (body != null)
            {
                foreach (var fieldName in new[] { "GrantedAbilities", "PassiveAbilities" })
                {
                    if (Field(body.Values, fieldName) is not JsonArray array)
                    {
                        abilityFieldsCaptured = false;
                        continue;
                    }
                    foreach (var entry in array)
                    {
                        var abilityPath = Reference(entry?["AbilityClass"]);
                        if (abilityPath == null)
                        {
                            abilityFieldsCaptured = false;
                            continue;
                        }
                        var (abilityPackage, abilityClass) = SplitClass(abilityPath, body.File);
                        var input = entry?["InputID"]?["value"];
                        if (input == null || !uint.TryParse(input.ToJsonString(), out var inputId))
                            throw Error(body.File, "Ability InputID has no captured numeric value");
                        byClass.TryGetValue(abilityPath, out var abilityBody);
                        abilities.Add(new(abilityPackage, "Default__" + abilityClass, inputId)
                        {
                            Action = inputId == 255 || abilityBody == null ? null : ReadDumpAction(abilityBody, bodies, inputId)
                        });
                    }
                }
            }
            var (weaponPath, weaponCaptured) = ReadCharacterWeapon(id, body, bodies, byObject, offlineWeapons, diagnostics);
            string? weaponKey = null;
            if (weaponPath != null)
            {
                var (weaponPackage, weaponClass) = SplitClass(weaponPath, body?.File ?? directory);
                weaponKey = weaponClass[..^2];
                weapons.TryAdd(weaponKey, new(weaponPackage, "Default__" + weaponClass));
            }
            characters.Add(key, new(key, package, "Default__" + name, id, abilities.AsReadOnly())
            {
                AbilitiesCaptured = abilityFieldsCaptured, WeaponAssociationCaptured = weaponCaptured,
                IsPublic = ReadCharacterIsPublic(characterRows, id),
                SourceFile = body?.File, WeaponKey = weaponKey,
                Growth = ReadGrowth(characterRows, id)
            });
        }
        if (characters.Count == 0) throw Error(directory, "No DT_Character rows or captured player actors");
        var functionTable = FindTable("FunctionUnlockDataTable", required: true);
        var functions = ReadFunctionIds(functionTable.Rows, functionTable.File, diagnostics);
        var menuTable = FindTable("DT_MenuButton", required: false);
        var uiSwitches = ReadUiSwitchIds(diagnostics, functionTable, menuTable);
        var guideTable = FindTable("DT_GuideDataTable", required: false);
        var forceGuides = ReadForceGuideIds(guideTable.Rows, guideTable.File);
        var avatars = FindTable("AvatarDataTable", required: false).Rows.Select(row => row.Key).ToArray();
        if (avatars.Length == 0) diagnostics.Add("AvatarDataTable was not captured; avatar unlock list is empty.");
        diagnostics.Add($"{characters.Values.Count(character => !character.AbilitiesCaptured)} character definitions have no captured ability list; they can be owned but cannot be spawned.");
        var starterPath = Path.Combine(directory, "StarterRoster.json");
        var starters = File.Exists(starterPath)
            ? JsonSerializer.Deserialize<string[]>(File.ReadAllText(starterPath)) ?? throw Error(starterPath, "Empty starter roster")
            : [];
        foreach (var key in starters)
            if (!characters.ContainsKey(key)) throw Error(starterPath, $"Starter character {key} was not captured");
        var combat = LoadCombat(bodies, tables, curves, byObject);
        diagnostics.Add($"Combat catalog: {combat.Effects.Count} effects, {combat.Abilities.Count} abilities; " +
            $"{combat.Effects.Values.Count(effect => effect.UnsupportedReason != null)} effects need native formulas or missing data.");
        if (combat.Diagnostics.Count > 0)
            diagnostics.Add($"{combat.Diagnostics.Count} combat data gaps remain; no guessed cooldown or resource costs are applied.");
        var attributeCatalog = ReadAttributeCatalog(tables, diagnostics);
        var cultivation = ReadCultivation(tables, combat, characters, directory, diagnostics, expectedClientSha256);
        var worlds = WorldCatalog.Load(Path.Combine(directory, "Maps/Worlds.json"));
        var mapRecords = ReadMapRecords(tables, worlds, diagnostics);
        return new(characters, weapons, avatars, functions, worlds,
            starters.Distinct(StringComparer.Ordinal).ToArray(), diagnostics.ToArray(), "dumper-jsonl")
        {
            Equipment = EquipmentCatalog.Read(FindTable("DT_ForkItemData", false).Rows, FindTable("DT_Equipment", false).Rows),
            Combat = combat,
            CharacterAttributes = attributeCatalog,
            Cultivation = cultivation,
            MapRecords = mapRecords,
            UiSwitchIds = uiSwitches,
            ForceGuideIds = forceGuides,
            CurveTables = curves,
        };
    }

    private static bool ReadCharacterIsPublic(JsonObject rows, string id)
    {
        var element = rows[id]?["ElementData"];
        if (element?["_type"]?.GetValue<string>() != "/Script/HTGame.CharacterItemData") return true;
        return element["value"]?["bIsPublic"] is JsonValue value && value.TryGetValue<bool>(out var isPublic)
            ? isPublic : true;
    }

    private static (string? ClassPath, bool Captured) ReadCharacterWeapon(string characterId, DumpBody? character,
        IReadOnlyList<DumpBody> bodies, IReadOnlyDictionary<string, DumpBody> byObject,
        IReadOnlyDictionary<string, string[]> offlineWeapons, List<string> diagnostics)
    {
        if (character == null) return (null, false);
        var defaults = Field(character.Values, "DefaultWeaponList") as JsonArray;
        if (defaults is { Count: > 0 })
        {
            // Preserve list order; an unresolved first weapon must not select a different entry.
            if (Reference(defaults[0]) is { } path) return (path, true);
            diagnostics.Add($"{character.File}: First DefaultWeaponList entry is unresolved.");
            return (null, false);
        }
        if (TryReadRuntimeWeapon(character, out var currentPath, out var currentCaptured))
            return (currentPath, currentCaptured);
        if (character.Default)
        {
            foreach (var candidate in bodies
                .Where(body => body.Kind == "RuntimeActor" && !body.Default && string.Equals(body.Class, character.Class, StringComparison.OrdinalIgnoreCase))
                .OrderBy(body => body.Object, StringComparer.Ordinal))
            {
                if (TryReadRuntimeWeapon(candidate, out var runtimePath, out _) && runtimePath != null)
                    return (runtimePath, true);
            }
        }
        if (offlineWeapons.TryGetValue(characterId, out var offlineList) && offlineList.Length > 0)
            return (offlineList[0], true);
        return (null, defaults != null);

        bool TryReadRuntimeWeapon(DumpBody owner, out string? classPath, out bool captured)
        {
            if (Reference(Field(owner.Values, "CurrentWeapon")) is { } current)
            {
                // Adler's captured list is empty. Its runtime weapon is identified by object,
                // class and reciprocal ownership, never by an actor-name suffix or object index.
                if (byObject.TryGetValue(current, out var weapon) && weapon.Kind == "RuntimeActor"
                    && string.Equals(Reference(Field(weapon.Values, "OwnerCharacter")), owner.Object, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(Reference(Field(weapon.Values, "Owner")), owner.Object, StringComparison.OrdinalIgnoreCase))
                {
                    diagnostics.Add($"{owner.File}: Weapon class {weapon.Class} resolved from CurrentWeapon and reciprocal ownership ({weapon.File}).");
                    classPath = weapon.Class;
                    captured = true;
                    return true;
                }
                if (owner == character)
                {
                    diagnostics.Add($"{owner.File}: CurrentWeapon has no captured actor with reciprocal Owner/OwnerCharacter.");
                    classPath = null;
                    captured = false;
                    return true;
                }
            }
            if (!owner.Default && owner == character && Field(owner.Values, "CurrentWeapon") != null)
            {
                diagnostics.Add($"{owner.File}: CurrentWeapon is unresolved.");
                classPath = null;
                captured = false;
                return true;
            }
            classPath = null;
            captured = false;
            return false;
        }
    }

    private static IReadOnlyList<int> ReadUiSwitchIds(List<string> diagnostics,
        params (JsonObject Rows, string File)[] tables)
    {
        var seen = new HashSet<int>();
        var ids = new List<int>();
        foreach (var (rows, file) in tables)
        {
            foreach (var (name, row) in rows)
            {
                if (row?["SwitchID"] is not { } field) continue;
                // Use the captured enum value. The current client treats zero as None
                // and its switch lookup only accepts IDs 1 through 121.
                if (field is not JsonObject captured || captured["value"] is not JsonValue value
                    || !value.TryGetValue<int>(out var id) || id is < 0 or > 121)
                {
                    diagnostics.Add($"{file}: UI row '{name}' has no verified numeric SwitchID; skipped.");
                    continue;
                }
                if (id != 0 && seen.Add(id)) ids.Add(id);
            }
        }
        return ids.AsReadOnly();
    }

    private static IReadOnlyList<string> ReadForceGuideIds(JsonObject rows, string file)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var ids = new List<string>();
        foreach (var (name, row) in rows)
        {
            if (string.IsNullOrWhiteSpace(name) || string.Equals(name, "None", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("//", StringComparison.Ordinal) || name.StartsWith("---", StringComparison.Ordinal))
                continue;
            if (row is not JsonObject values) continue;
            var isForce = values["bForceGuide"] is JsonValue force && force.TryGetValue<bool>(out var f) && f;
            var canRepeat = values["bCanRepeat"] is JsonValue repeat && repeat.TryGetValue<bool>(out var r) && r;
            if (isForce && !canRepeat && seen.Add(name)) ids.Add(name);
        }
        if (ids.Count >= ushort.MaxValue)
            throw Error(file, $"Guide table has {ids.Count} one-time force guides, exceeding the {ushort.MaxValue} entry count limit");
        return ids.AsReadOnly();
    }

    private static JsonNode? Field(JsonObject? values, string name)
    {
        if (values == null) return null;
        if (values.TryGetPropertyValue(name, out var value)) return value;
        return values["_super"] is JsonObject parent ? Field(parent, name) : null;
    }

    private static AbilityActionDefinition? ReadDumpAction(DumpBody ability, IReadOnlyList<DumpBody> bodies, uint inputId)
    {
        var tags = (Field(ability.Values, "AbilityTags")?["GameplayTags"] as JsonArray ?? [])
            .Select(row => row?["TagName"]?.GetValue<string>())
            .Where(name => !string.IsNullOrEmpty(name))
            .Select(name => name!)
            .ToHashSet(StringComparer.Ordinal);
        AbilityActionKind? kind = HasTagPrefix(tags, "Ability.Melee") ? AbilityActionKind.BasicAttack
            : HasTagPrefix(tags, "Ability.Evade") ? AbilityActionKind.Evade
            : HasTagPrefix(tags, "Ability.UltraSkill") ? AbilityActionKind.Ultimate
            : HasTagPrefix(tags, "Ability.Skill") || HasTagPrefix(tags, "Ability.GSkill") || HasTagPrefix(tags, "Ability.JumpSkill")
                ? AbilityActionKind.Skill
            : inputId switch
            {
                0 => AbilityActionKind.BasicAttack,
                1 => AbilityActionKind.Evade,
                2 or 18 or 35 or 41 => AbilityActionKind.Skill,
                3 or 20 or 43 => AbilityActionKind.Ultimate,
                _ => null
            };
        if (kind == null) return null;
        var sections = (Field(ability.Values, "MontageToPlays") as JsonArray ?? [])
            .Select(row => row?["key"]?.GetValue<string>())
            .Where(name => !string.IsNullOrEmpty(name) && name != "DissolveMontage")
            .Select(name => name!).ToHashSet(StringComparer.Ordinal);
        var prefix = ability.Object + ".";
        var defaults = bodies.Where(body => string.Equals(body.Class, "/Script/HTGame.HTMontageSelect_Default", StringComparison.OrdinalIgnoreCase)
                && body.Object.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .OrderBy(body => body.Object, StringComparer.Ordinal)
            .Select(body => Field(body.Values, "PlayMontageName")?.GetValue<string>())
            .Where(name => name != null && sections.Contains(name))
            .Select(name => name!)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var defaultSection = defaults.Length > 0
            ? SelectPreferredSection(kind.Value, defaults)
            : sections.Count > 0
                ? SelectPreferredSection(kind.Value, sections.OrderBy(name => name, StringComparer.Ordinal).ToArray())
                : "Default";
        return new(kind.Value, defaultSection, sections);
    }

    private static bool HasTagPrefix(HashSet<string> tags, string prefix) =>
        tags.Any(tag => tag == prefix || tag.StartsWith(prefix + ".", StringComparison.Ordinal));

    private static string SelectPreferredSection(AbilityActionKind kind, IReadOnlyList<string> candidates)
    {
        if (candidates.Count == 1) return candidates[0];
        string[] preferred = kind switch
        {
            AbilityActionKind.BasicAttack => ["Melee1", "Default"],
            AbilityActionKind.Evade => ["BackEvade", "FrontEvade", "Default"],
            AbilityActionKind.Skill or AbilityActionKind.Ultimate => ["Default", "Skill", "Skill1"],
            _ => ["Default"]
        };
        foreach (var name in preferred)
            if (candidates.Contains(name, StringComparer.Ordinal)) return name;
        return candidates[0];
    }

    private static string? Reference(JsonNode? node)
    {
        if (node is not JsonObject value) return null;
        var target = (value["asset_path"]?.GetValue<string>() ?? value["object"]?.GetValue<string>())?.Trim();
        return string.IsNullOrEmpty(target) || string.Equals(target, "None", StringComparison.OrdinalIgnoreCase) ? null : target;
    }

    private static (string Package, string Class) SplitClass(string path, string source)
    {
        var separator = path.LastIndexOf('.');
        if (!path.StartsWith("/Game/", StringComparison.Ordinal) || separator < 6 ||
            !path.EndsWith("_C", StringComparison.Ordinal) || path.Contains("..", StringComparison.Ordinal))
            throw Error(source, $"Invalid captured class path {path}");
        return (path[..separator], path[(separator + 1)..]);
    }

    private static string SafeDumpPath(string directory, string relative)
    {
        if (Path.IsPathRooted(relative)) throw Error(directory, "Absolute resource manifest path");
        var path = Path.GetFullPath(Path.Combine(directory, relative));
        if (!Path.GetRelativePath(directory, path).Replace('\\', '/').StartsWith("data/", StringComparison.Ordinal))
            throw Error(directory, "Resource body path escapes data/");
        return path;
    }
}
