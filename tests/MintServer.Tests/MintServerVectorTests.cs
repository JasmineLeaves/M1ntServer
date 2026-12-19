using System.Net;
using System.Text.Json.Nodes;
using MintServer.Configuration;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;
using MintServer.GameServer.Game.MintServer;
using MintServer.GameData.Catalogs;
using MintServer.GameData.Loaders;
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
        var assets = GameAssets.Load(TestAssets.Directory);
        var world = new MintServerWorld(assets, new MintServerConfiguration { PlayerCharacter = "Player_039_Fadia" }, ReferenceProtocol.Profile);
        var state = world.ActorObject(world.GameState).Layout;
        state.Set("hotta_server_date_time_now", 123456789UL);
        state.Set("hotta_server_date_time_utc_now", 112656789UL);
        var connection = new MintServerConnection(new(1, 2, new(IPAddress.Loopback, 12345)), 100, 200, _ => { });
        var session = new MintServerSession(connection, world);
        session.Login("9_1337"); session.Join();
        var playerStateId = world.ActorObject(connection.Controller).Layout.Get<NetworkGuid>("player_state");
        world.ActorObject(playerStateId).Layout.Set("player_id", 256U);
        var count = Compare(world, vectors["spawn"]!.AsArray(), "spawn");
        PlayerInitializationSender.QueueActorItems(world, connection);
        count += Compare(world, vectors["initialized"]!.AsArray(), "initialized");
        Console.WriteLine($"[RESULT] Rust/C# differential: primitive + {count} object snapshots match; two unordered unlock arrays compared by elements");
    }

    private static int Compare(MintServerWorld world, JsonArray expected, string stage)
    {
        var objects = world.Objects.Where(pair => pair.Value.Layout.Name != "NullLayout").ToDictionary(pair => pair.Key.Value, pair => pair.Value);
        if (objects.Count != expected.Count) throw new InvalidOperationException($"{stage}: object count differs from Rust");
        foreach (var row in expected)
        {
            var guid = row!["guid"]!.GetValue<uint>();
            var name = row["name"]!.GetValue<string>();
            var value = objects[guid];
            Equal(name, value.Layout.Name, $"{stage}/{guid} layout name");
            var writer = new BitWriter();
            ReplicationPackets.WriteLayout(writer, value.Layout, full: true);
            Equal(row["layout"]!.GetValue<string>(), Hex(writer.Buffer), $"{stage}/{name}/{guid} properties");
            var custom = new JsonArray();
            foreach (var property in value.Layout.Fields.Where(property => property.Index != 0))
            {
                var data = new BitWriter(); ReplicationPackets.WriteProperty(data, property);
                custom.Add(new JsonArray(JsonValue.Create(property.Index), JsonValue.Create(Hex(data.Buffer))));
            }
            if (!JsonNode.DeepEquals(custom, row["custom"])) throw new InvalidOperationException($"{stage}/{name}: custom properties differ from Rust");
            var rpcs = new JsonArray();
            foreach (var rpc in value.Rpcs.Where(rpc => rpc.Index != 470))
                rpcs.Add(new JsonArray(JsonValue.Create(rpc.Index), JsonValue.Create(Hex(rpc.Data))));
            if (!JsonNode.DeepEquals(rpcs, row["rpcs"])) throw new InvalidOperationException($"{stage}/{name}: RPCs differ from Rust: {rpcs} != {row["rpcs"]}");
            if (row["hotta"] is { } hotta)
                CompareHotta(value.Rpcs.Single(rpc => rpc.Index == 470).Data.Reader(), hotta);
            Console.WriteLine($"[PASS] Rust/C# {stage}/{guid}/{name}");
        }
        return expected.Count;
    }

    private static void CompareHotta(BitReader reader, JsonNode expected)
    {
        if (!reader.Bit() || reader.Read(16) != 1 || reader.Bit() || reader.U32() != 0
            || reader.Packed() != expected["owner"]!.GetValue<uint>())
            throw new InvalidOperationException("Hotta container addressing differs from Rust.");
        var properties = expected["properties"]!.AsObject();
        var count = reader.U32();
        if (count != properties.Count) throw new InvalidOperationException("Hotta property count differs from Rust.");
        var names = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < count; i++)
        {
            var name = reader.Name().Text ?? throw new InvalidOperationException("Missing Hotta property name.");
            var bytes = reader.Bytes(checked((int)reader.U32()));
            if (reader.U32() != 0 || !names.Add(name)) throw new InvalidOperationException("Invalid Hotta property compression/name.");
            var hex = properties[name]!.GetValue<string>();
            if (name is "UnlockAvartaIds" or "FunctionUnlockArray")
            {
                // Rust iterates HashMaps here; the two array orders carry no identity.
                static string[] Strings(byte[] data)
                {
                    var input = new BitReader(data);
                    var values = new string[input.Read(16)];
                    for (var j = 0; j < values.Length; j++) values[j] = input.String();
                    return values.Order(StringComparer.Ordinal).ToArray();
                }
                if (!Strings(bytes).SequenceEqual(Strings(Convert.FromHexString(hex))))
                    throw new InvalidOperationException($"{name} values differ from Rust.");
            }
            else Equal(hex, Convert.ToHexString(bytes).ToLowerInvariant(), $"Hotta/{name}");
        }
        if (reader.Remaining != 0) throw new InvalidOperationException("Unexpected Hotta payload tail.");
    }

    private static void Equal(string expected, string actual, string label)
    {
        if (expected == actual) return;
        var first = Enumerable.Range(0, Math.Min(expected.Length, actual.Length)).FirstOrDefault(i => expected[i] != actual[i], -1);
        throw new InvalidOperationException($"{label} differs from Rust at hex index {first}: expected {expected}, actual {actual}");
    }
}
