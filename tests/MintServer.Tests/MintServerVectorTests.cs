using System.Net;
using System.Text.Json.Nodes;
using MintServer.Configuration;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;
using MintServer.GameServer.Game.MintServer;
using MintServer.GameServer.Game.MintServer.Assets;
using MintServer.GameServer.Server.MintServer;
using MintServer.GameServer.Server.Packet.Send;
using MintServer.GameServer.Server.Packet.Send.Player;

namespace MintServer.Tests;

internal static class MintServerVectorTests
{
    private static string Hex(BitBuffer value)
    {
        var writer = new BitWriter(); writer.Bits(value);
        return Convert.ToHexString(writer.Terminate()).ToLowerInvariant();
    }

    public static void Run(string? fixturePath = null)
    {
        var source = fixturePath ?? Path.Combine(AppContext.BaseDirectory, "Fixtures/mintserver-wire.json");
        var vectors = JsonNode.Parse(File.ReadAllText(source)) ?? throw new InvalidDataException(source);
        var writer = new BitWriter(); writer.Write(3, 5);
        foreach (var value in new uint[] { 0, 1, 127, 128, 16383, 16384, uint.MaxValue }) writer.Packed(value);
        // Keep the fixture's primitive string stable; the value is wire test data, not branding.
        writer.String("EbonCore 测试"); writer.PackedVector(new(-79551.5, 158422.4, 4939.1), 10);
        Equal(vectors["primitive"]!.GetValue<string>(), Hex(writer.Buffer), "primitive bit stream");
        foreach (var (name, stem, number) in new (string, string, uint)[]
        {
            ("Fashion_1039_0", "Fashion_1039", 1),
            ("Fashion_a_b_2147483646", "Fashion_a_b", int.MaxValue),
            ("Fashion_a_2147483647", "Fashion_a_2147483647", 0),
            ("Fashion_a_01", "Fashion_a_01", 0),
            ("Fashion_1039_nighty", "Fashion_1039_nighty", 0),
            ("Fashion__1", "Fashion__1", 0),
            ("Other_a_1", "Other_a_1", 0)
        })
        {
            var encoded = new BitWriter();
            encoded.Name(UnrealName.Custom(name));
            var raw = encoded.Buffer.Reader();
            if (raw.Bit() || raw.String() != stem || raw.U32() != number || raw.Remaining != 0
                || encoded.Buffer.Reader().Name().Text != name)
                throw new InvalidOperationException($"Invalid FName encoding for {name}.");
        }
        var assets = GameAssets.Load(TestAssets.Create("CharacterAppearances.json"));
        using var world = new MintServerWorld(assets, new MintServerConfiguration { PlayerCharacter = "Player_039_Fadia", ProtocolProfile = "current", ShowAllGameUi = true });
        var state = world.ActorObject(world.GameState).Layout;
        state.Set("hotta_server_date_time_now", 123456789UL);
        state.Set("hotta_server_date_time_utc_now", 112656789UL);
        var connection = new MintServerConnection(new(1, 2, new(IPAddress.Loopback, 12345)), 100, 200, _ => { });
        var session = new MintServerSession(connection, world);
        session.Login("9_1337"); session.Join();
        var playerStateId = world.ActorObject(connection.Controller).Layout.Get<NetworkGuid>("player_state");
        world.ActorObject(playerStateId).Layout.Set("player_id", 256U);
        var differences = new List<string>();
        if (vectors["initialized"]!.AsArray().Count(row => row!["name"]!.GetValue<string>() == "PlayerState"
                && row["hotta"] != null) != 1)
            throw new InvalidOperationException("Expected one initialized PlayerState with RPC 486.");
        var count = Compare(world, vectors["spawn"]!.AsArray(), "spawn", differences);
        PlayerInitializationSender.QueueActorItems(world, connection);
        count += Compare(world, vectors["initialized"]!.AsArray(), "initialized", differences);
        if (differences.Count != 0)
            throw new InvalidOperationException("Rust/C# snapshot differences:" + Environment.NewLine
                + string.Join(Environment.NewLine, differences));
        Console.WriteLine($"[RESULT] Rust/C# differential: primitive + {count} object snapshots match; three unordered unlock arrays compared by elements");
    }

    private static int Compare(MintServerWorld world, JsonArray expected, string stage, List<string> differences)
    {
        var objects = world.Objects.Where(pair => pair.Value.Layout.Name != "NullLayout").ToDictionary(pair => pair.Key.Value, pair => pair.Value);
        if (objects.Count != expected.Count) differences.Add($"{stage}: object count {objects.Count} vs Rust {expected.Count}");
        foreach (var row in expected)
        {
            var guid = row!["guid"]!.GetValue<uint>();
            var name = row["name"]!.GetValue<string>();
            var before = differences.Count;
            if (!objects.TryGetValue(guid, out var value))
            {
                differences.Add($"{stage}/{guid}/{name}: missing object");
                continue;
            }
            if (name != value.Layout.Name)
                differences.Add($"{stage}/{guid}: layout {value.Layout.Name} vs Rust {name}");
            var writer = new BitWriter();
            ReplicationPackets.WriteLayout(writer, value.Layout, full: true);
            var layout = Hex(writer.Buffer);
            var rustLayout = row["layout"]!.GetValue<string>();
            if (layout != rustLayout)
            {
                var first = layout.Zip(rustLayout).TakeWhile(pair => pair.First == pair.Second).Count();
                differences.Add($"{stage}/{guid}/{name}: layout differs at hex index {first} (C# {layout.Length}, Rust {rustLayout.Length})");
            }
            var custom = new JsonArray();
            foreach (var property in value.Layout.Fields.Where(property => property.Index != 0))
            {
                var data = new BitWriter(); ReplicationPackets.WriteProperty(data, property);
                custom.Add(new JsonArray(JsonValue.Create(property.Index), JsonValue.Create(Hex(data.Buffer))));
            }
            if (!JsonNode.DeepEquals(custom, row["custom"])) differences.Add($"{stage}/{guid}/{name}: custom properties differ from Rust");
            var rpcs = new JsonArray();
            foreach (var rpc in value.Rpcs.Where(rpc => rpc.Index != 486))
                rpcs.Add(new JsonArray(JsonValue.Create(rpc.Index), JsonValue.Create(Hex(rpc.Data))));
            var rustRpcs = row["rpcs"]!.AsArray();
            if (!JsonNode.DeepEquals(rpcs, rustRpcs))
            {
                var first = rpcs.Zip(rustRpcs).TakeWhile(pair => JsonNode.DeepEquals(pair.First, pair.Second)).Count();
                static string RpcAt(JsonArray list, int i) => i < list.Count ? list[i]![0]!.ToString() : "end";
                differences.Add($"{stage}/{guid}/{name}: RPC[{first}] C# {RpcAt(rpcs, first)} vs Rust {RpcAt(rustRpcs, first)} (counts {rpcs.Count}/{rustRpcs.Count})");
            }
            if (row["hotta"] is { } hotta)
            {
                CompareHotta(value.Rpcs.Single(rpc => rpc.Index == 486).Data.Reader(), hotta);
                Console.WriteLine($"[PASS] Rust/C# {stage}/{guid}/{name} RPC 486 (54 properties + 8 native extras)");
            }
            else if (value.Rpcs.Any(rpc => rpc.Index == 486))
                differences.Add($"{stage}/{guid}/{name}: unexpected RPC 486");
            if (before == differences.Count) Console.WriteLine($"[PASS] Rust/C# {stage}/{guid}/{name}");
        }
        return expected.Count;
    }

    private static void CompareHotta(BitReader reader, JsonNode expected)
    {
        if (!reader.Bit() || reader.Read(16) != 1 || reader.Bit() || reader.Bit() || reader.U32() != 0
            || reader.Packed() != expected["owner"]!.GetValue<uint>())
            throw new InvalidOperationException("Hotta container addressing differs from Rust.");
        var properties = expected["properties"]!.AsObject();
        var count = reader.U32();
        var extras = new HashSet<string>(StringComparer.Ordinal)
        {
            "CurrentBakStamina", "LastRecoveryBakStaminaTime", "BakStaminaAutoRecoveryValue",
            "BakStaminaAutoRecoveryInterval", "WeathervaneID", "TakeOrdersSaveData",
            "Racing1V1ModeUnlocked", "UnlockedFashionDyeDataArray"
        };
        if (properties.Count != 54 || count != properties.Count + extras.Count) throw new InvalidOperationException("Hotta property count differs from Rust.");
        var names = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < count; i++)
        {
            var name = reader.Name().Text ?? throw new InvalidOperationException("Missing Hotta property name.");
            var bytes = reader.Bytes(checked((int)reader.U32()));
            if (reader.U32() != 0 || !names.Add(name)) throw new InvalidOperationException("Invalid Hotta property compression/name.");
            if (extras.Remove(name)) continue;
            var hex = properties[name]?.GetValue<string>()
                ?? throw new InvalidOperationException($"Unexpected Hotta property {name}.");
            if (name is "UnlockAppearanceIds" or "UnlockAvartaIds" or "FunctionUnlockArray")
            {
                // Rust uses roster order for appearances and HashMap order for the other two.
                // Sort without deduplicating so repeated names remain significant.
                static UnrealName[] Names(byte[] data)
                {
                    var input = new BitReader(data);
                    var values = new UnrealName[input.Read(16)];
                    for (var j = 0; j < values.Length; j++)
                    {
                        var item = input.Name();
                        // UE's hardcoded index zero and the textual name "None" denote the same name.
                        values[j] = item == new UnrealName(0, null) ? UnrealName.Custom("None") : item;
                    }
                    return values.OrderBy(v => v.Text, StringComparer.Ordinal).ThenBy(v => v.Index).ToArray();
                }
                if (!Names(bytes).SequenceEqual(Names(Convert.FromHexString(hex))))
                    throw new InvalidOperationException($"{name} values differ from Rust.");
            }
            else Equal(hex, Convert.ToHexString(bytes).ToLowerInvariant(), $"Hotta/{name}");
        }
        if (extras.Count != 0 || properties.Any(p => !names.Contains(p.Key)))
            throw new InvalidOperationException("Missing Hotta properties.");
        if (reader.Remaining != 0) throw new InvalidOperationException("Unexpected Hotta payload tail.");
    }

    private static void Equal(string expected, string actual, string label)
    {
        if (expected == actual) return;
        var first = Enumerable.Range(0, Math.Min(expected.Length, actual.Length)).FirstOrDefault(i => expected[i] != actual[i], -1);
        throw new InvalidOperationException($"{label} differs from Rust at hex index {first}: expected {expected}, actual {actual}");
    }
}
