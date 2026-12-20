using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MintServer.GameData.Loaders;

public sealed partial class GameAssets
{
    // Tables consumed by the character, combat, UI and map catalogs. Experience items
    // can be defined in any other table, so inspect those rows before dropping them.
    private static readonly HashSet<string> RuntimeTables = new(StringComparer.OrdinalIgnoreCase)
    {
        "DT_Character", "DT_PlayerPackData", "DT_PlayerModifyPackData", "DT_CharacterBreakthroughDataTable",
        "DT_CharacterAbilityConfig", "DT_CharacterAbilityEffectConfig", "DT_CharacterUpgradeDataTable", "DT_ItemConfig",
        "DT_SkillDamageData", "DT_MonsterSkillDamageData", "DT_SkillFightPropLimit",
        "DT_SkillDamageGameplayModifyData", "DT_ReactionDamageData", "DT_ReactionData",
        "DT_GameplayAbilityCostData", "FunctionUnlockDataTable", "DT_MenuButton",
        "DT_GuideDataTable", "AvatarDataTable", "DT_MiniMapFogBlock", "DT_TeleportPoint", "DT_MiniMapFixedIcons"
    };

    private static void ReadDumpInputs(string directory, List<DumpBody> bodies,
        Dictionary<string, (JsonObject Rows, string File)> tables, string? expectedClientSha256)
    {
        var reader = new DumpReader();
        foreach (var (file, expectedObject, build) in DumpFiles(directory))
        {
            using var records = reader.Records(file).GetEnumerator();
            if (!records.MoveNext()) throw Error(file, "Empty resource body");
            var header = records.Current;
            var identity = DumpString(header, "object", file);
            if (expectedObject != null && identity != expectedObject) throw Error(file, "Manifest object differs from body");
            var kind = DumpString(header, "kind", file);
            if (kind == "DataTable")
            {
                var nameOfTable = identity[(identity.LastIndexOf('.') + 1)..];
                var equipment = nameOfTable is "DT_ForkItemData" or "DT_Equipment";
                var keepTable = RuntimeTables.Contains(nameOfTable)
                    || equipment && build != null && string.Equals(build, expectedClientSha256, StringComparison.OrdinalIgnoreCase)
                    || identity.StartsWith("/Game/DataTable/Character/Awaken/", StringComparison.Ordinal);
                var rows = new JsonObject();
                var names = new HashSet<string>(StringComparer.Ordinal);
                while (records.MoveNext())
                {
                    var row = records.Current;
                    var name = DumpString(row, "row", file);
                    if (!names.Add(name)) throw Error(file, $"Duplicate row {name}");
                    if (!row.TryGetProperty("values"u8, out var values) || values.ValueKind != JsonValueKind.Object)
                        throw Error(file, "Table row has no values");
                    if (keepTable || !equipment && MayContainExperience(values))
                        rows.Add(name, JsonObject.Create(values.Clone()));
                }
                if (!tables.TryAdd(identity, (rows, file))) throw Error(file, $"Duplicate table {identity}");
            }
            else if (header.TryGetProperty("values"u8, out var values) && values.ValueKind == JsonValueKind.Object)
            {
                var className = DumpString(header, "class", file);
                var isDefault = header.TryGetProperty("is_default"u8, out var flag)
                    && flag.ValueKind != JsonValueKind.Null && flag.GetBoolean();
                // Every identity participates in class precedence, supplement deduplication and
                // reference checks. Only keep the JSON payload when a catalog can read it.
                var payload = HasRuntimeFields(values, isDefault) ? JsonObject.Create(values.Clone()) : null;
                bodies.Add(new(identity, className, kind, file, payload, isDefault));
                if (records.MoveNext()) throw Error(file, "Object body contains extra records");
            }
        }
    }

    private static bool MayContainExperience(JsonElement values)
    {
        if (values.TryGetProperty("ToolDatas"u8, out var tools) && tools.ValueKind == JsonValueKind.Array
            && tools.GetArrayLength() != 0) return true;
        if (!values.TryGetProperty("ElementData"u8, out var element) || element.ValueKind == JsonValueKind.Null) return false;
        // Leave malformed candidates for the existing cultivation diagnostics.
        if (element.ValueKind != JsonValueKind.Object) return true;
        return element.TryGetProperty("_type"u8, out var type)
            && (type.ValueKind != JsonValueKind.String || type.ValueEquals("/Script/HTGame.ConsumableItemData"u8));
    }

    private static bool HasRuntimeFields(JsonElement values, bool isDefault)
    {
        // Use the same inheritance chain as Field(). References to empty cost objects
        // still resolve through DumpBody.Class even when they carry no numeric payload.
        do
        {
            if (isDefault && (values.TryGetProperty("DurationPolicy"u8, out _)
                || values.TryGetProperty("MontageToPlays"u8, out _))) return true;
            if (values.TryGetProperty("DefaultCharacterID"u8, out _) || values.TryGetProperty("GrantedAbilities"u8, out _)
                || values.TryGetProperty("PassiveAbilities"u8, out _) || values.TryGetProperty("DefaultWeaponList"u8, out _)
                || values.TryGetProperty("CurrentWeapon"u8, out _) || values.TryGetProperty("OwnerCharacter"u8, out _)
                || values.TryGetProperty("AbilityTags"u8, out _) || values.TryGetProperty("PlayMontageName"u8, out _)
                || values.TryGetProperty("ActivatedAddGEs"u8, out _) || values.TryGetProperty("EndAbilityRemoveGEs"u8, out _)
                || values.TryGetProperty("Amount"u8, out _) || values.TryGetProperty("SkillCostValue"u8, out _)
                || values.TryGetProperty("FightCalculationStaticData"u8, out _) || values.TryGetProperty("LevelSuppressData"u8, out _)) return true;
        } while (values.TryGetProperty("_super"u8, out values) && values.ValueKind == JsonValueKind.Object);
        return false;
    }

    private static IEnumerable<(string File, string? Object, string? Build)> DumpFiles(string directory)
    {
        var manifest = Path.Combine(directory, "resource_manifest.jsonl");
        if (!File.Exists(manifest))
        {
            foreach (var file in Directory.EnumerateFiles(Path.Combine(directory, "data"), "*.jsonl", SearchOption.AllDirectories)
                         .Order(StringComparer.Ordinal))
                yield return (file, null, null);
            yield break;
        }
        var identities = new HashSet<string>(StringComparer.Ordinal);
        // The manifest iterator remains open while the body reader advances independently.
        foreach (var entry in new DumpReader().Records(manifest))
        {
            var identity = DumpString(entry, "object", manifest);
            if (!identities.Add(identity)) throw Error(manifest, $"Duplicate object {identity}");
            yield return (SafeDumpPath(directory, DumpString(entry, "file", manifest)), identity,
                entry.TryGetProperty("build_sha256"u8, out var build) && build.ValueKind == JsonValueKind.String ? build.GetString() : null);
        }
    }

    private static string DumpString(JsonElement row, string key, string file) =>
        row.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()! : throw Error(file, $"Missing {key}");

    // One UTF-8 buffer per active reader, reused across files. A borrowed element
    // is valid only until MoveNext/Dispose. No full-line UTF-16 string is needed.
    private sealed class DumpReader
    {
        private const int ChunkSize = 64 * 1024;
        private byte[] _buffer = new byte[ChunkSize];

        public IEnumerable<JsonElement> Records(string file)
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1);
            var number = 0;
            var used = 0;
            var scanned = 0;
            var trailingCr = false;
            while (true)
            {
                if (used == _buffer.Length) Array.Resize(ref _buffer, checked(used * 2));
                var read = stream.Read(_buffer, used, Math.Min(ChunkSize, _buffer.Length - used));
                used += read;
                // A CRLF pair can straddle two reads. Count it as one physical line.
                var start = trailingCr && read != 0 && _buffer[0] == '\n' ? 1 : 0;
                trailingCr = false;
                scanned = Math.Max(start, scanned);
                while (start < used)
                {
                    var separator = _buffer.AsSpan(scanned, used - scanned).IndexOfAny((byte)'\n', (byte)'\r');
                    if (separator < 0 && read != 0) break;
                    var end = separator < 0 ? used : scanned + separator;
                    var line = _buffer.AsMemory(start, end - start);
                    start = end + 1;
                    if (end < used && _buffer[end] == '\r')
                    {
                        trailingCr = start == used;
                        if (!trailingCr && _buffer[start] == '\n') start++;
                    }
                    scanned = start;
                    if (++number == 1 && line.Span.StartsWith(Encoding.UTF8.Preamble))
                        line = line[Encoding.UTF8.Preamble.Length..];
                    if (line.Span.IndexOfAnyExcept((byte)' ', (byte)'\t') < 0) continue;
                    JsonDocument record;
                    try { record = JsonDocument.Parse(line); }
                    catch (JsonException exception) { throw new InvalidDataException($"Dumper JSONL {file}:{number}", exception); }
                    using (record)
                    {
                        if (record.RootElement.ValueKind != JsonValueKind.Object) throw Error(file, $"Line {number}: expected object");
                        yield return record.RootElement;
                    }
                }
                if (read == 0) yield break;
                used -= start;
                if (used != 0 && start != 0) Buffer.BlockCopy(_buffer, start, _buffer, 0, used);
                scanned = used;
            }
        }
    }
}
