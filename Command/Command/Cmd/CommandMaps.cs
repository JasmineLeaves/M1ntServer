using System.Text.Json;
using MintServer.NteProtocol.Wire;

namespace MintServer.Command.Command.Cmd;

[CommandInfo("maps", "查询地图")]
public sealed class CommandMaps : ICommand
{
    [CommandDefault("/maps", "列出地图、默认出生点及已登记传送点。")]
    public string Maps(CommandArg arg)
    {
        var lines = new List<string>();
        foreach (var map in arg.Context.Assets.Worlds.Maps)
        {
            lines.Add($"{map.Id}: {map.Path}; spawn {map.Spawn}; {map.Teleports.Count} registered teleport points");
            foreach (var (id, position) in map.Teleports.OrderBy(point => point.Key, StringComparer.Ordinal))
            {
                lines.Add(DescribePoint(id, position));
            }
            foreach (var scene in map.Scenes.Values.OrderBy(scene => scene.Id, StringComparer.Ordinal))
            {
                var sceneId = scene.Id.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
                lines.Add($"  scene \"{sceneId}\"; spawn {scene.Spawn}; {scene.Teleports.Count} registered teleport points");
                foreach (var (id, position) in scene.Teleports.OrderBy(point => point.Key, StringComparer.Ordinal))
                {
                    lines.Add(DescribePoint(id, position));
                }
            }
        }
        return string.Join(Environment.NewLine, lines);
    }

    private static string DescribePoint(string id, UnrealVector position)
    {
        var coordinates = FormattableString.Invariant($"{position.X:R} {position.Y:R} {position.Z:R}");
        if (id.Any(char.IsControl))
        {
            // The interactive console cannot enter control characters in an ID.
            return $"  {JsonSerializer.Serialize(id)} (use coordinates) -> {coordinates}";
        }
        var argument = id.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
        return $"  \"{argument}\" -> {coordinates}";
    }
}
