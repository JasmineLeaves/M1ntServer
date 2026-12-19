using System.Text;
using System.Text.Json.Nodes;

namespace MintServer.GameData.Catalogs;

internal static class CatalogJsonReader
{
    internal static JsonNode? Read(string path)
    {
        // Keep large catalog files in UTF-8; accept the BOM emitted by Windows exporters.
        ReadOnlySpan<byte> bytes = File.ReadAllBytes(path);
        return JsonNode.Parse(bytes.StartsWith(Encoding.UTF8.Preamble)
            ? bytes[Encoding.UTF8.Preamble.Length..]
            : bytes);
    }
}