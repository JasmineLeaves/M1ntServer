using MintServer.GameServer.Game.MintServer.Assets;

namespace MintServer.Tests;

/// <summary>Freeze the legacy byte fixtures; runtime Dumper data is tested separately.</summary>
internal static class TestAssets
{
    public static string Directory { get; } = Create();

    internal static InventoryCatalog InventoryFixture(IEnumerable<string> ids, int capacity = 1000, long maxAmount = long.MaxValue) =>
        new(ids.ToDictionary(id => id, _ => new InventoryItemDefinition("STACK", maxAmount, true)),
            new() { ["CONSUMABLE"] = new(capacity, false, ["STACK"]) }, [], []);

    public static string ResolveResourcesDirectory()
    {
        var envSource = Environment.GetEnvironmentVariable("MINTSERVER_RESOURCES");
        if (!string.IsNullOrWhiteSpace(envSource) && System.IO.Directory.Exists(Path.Combine(envSource, "Blueprints")))
            return Path.GetFullPath(envSource);
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !System.IO.Directory.Exists(Path.Combine(root.FullName, "Resources", "Blueprints")))
            root = root.Parent;
        return Path.Combine(root?.FullName
            ?? throw new DirectoryNotFoundException("Reference assets not found. Clone https://github.com/JasmineLeaves/NTE-Resources into 'Resources' or set MINTSERVER_RESOURCES."), "Resources");
    }

    public static string Create(params string[] rootFiles)
    {
        var source = ResolveResourcesDirectory();
        var target = System.IO.Directory.CreateTempSubdirectory("mintserver-reference-assets-").FullName;
        foreach (var file in rootFiles)
            File.Copy(Path.Combine(source, file), Path.Combine(target, file));
        foreach (var folder in new[] { "Blueprints", "DataAssets", "DataTable", "Maps", "patchersdk" })
        {
            var directory = Path.Combine(source, folder);
            if (!System.IO.Directory.Exists(directory)) continue;
            foreach (var file in System.IO.Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            {
                var output = Path.Combine(target, Path.GetRelativePath(source, file));
                System.IO.Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                File.Copy(file, output);
            }
        }
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { System.IO.Directory.Delete(target, recursive: true); }
            catch (IOException) { /* Test artifacts may still be held at process exit. */ }
        };
        return target;
    }
}
