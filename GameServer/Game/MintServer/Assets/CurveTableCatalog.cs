using System.Collections.Frozen;
using System.Text.Json;
using System.Text.Json.Nodes;
using MintServer.NteProtocol;

namespace MintServer.GameServer.Game.MintServer.Assets;

public sealed record CurveKey(double Time, double Value, string InterpMode = "RCIM_Linear",
    string TangentMode = "RCTM_Auto", double ArriveTangent = 0, double LeaveTangent = 0);

public sealed record RealCurveDefinition(string InterpMode, IReadOnlyList<CurveKey> Keys,
    double? DefaultValue, string PreInfinityExtrap, string PostInfinityExtrap)
{
    public double? Evaluate(double time)
    {
        if (Keys.Count == 0)
            return DefaultValue is { } d && Math.Abs(d) < 1e30 ? d : null;
        if (Keys.Count == 1)
            return Keys[0].Value;

        var first = Keys[0];
        var last = Keys[^1];
        if (time < first.Time)
            return Extrapolate(time, first, last, Keys.Count > 1 ? Keys[1] : null, PreInfinityExtrap, isPre: true);
        if (time > last.Time)
            return Extrapolate(time, last, first, Keys.Count > 1 ? Keys[^2] : null, PostInfinityExtrap, isPre: false);

        for (int i = 0; i < Keys.Count - 1; i++)
        {
            var a = Keys[i];
            var b = Keys[i + 1];
            if (time <= a.Time) return a.Value;
            if (time > b.Time && i + 1 < Keys.Count - 1) continue;
            var dt = b.Time - a.Time;
            if (dt <= 0) return b.Value;
            var alpha = Math.Clamp((time - a.Time) / dt, 0.0, 1.0);
            var mode = string.IsNullOrEmpty(a.InterpMode) ? InterpMode : a.InterpMode;
            if (mode.EndsWith("RCIM_Constant", StringComparison.Ordinal))
                return a.Value;
            if (mode.EndsWith("RCIM_Cubic", StringComparison.Ordinal))
            {
                var a2 = alpha * alpha;
                var a3 = a2 * alpha;
                return (2 * a3 - 3 * a2 + 1) * a.Value
                     + (a3 - 2 * a2 + alpha) * a.LeaveTangent * dt
                     + (-2 * a3 + 3 * a2) * b.Value
                     + (a3 - a2) * b.ArriveTangent * dt;
            }
            return a.Value + (b.Value - a.Value) * alpha;
        }
        return last.Value;
    }

    private double? Extrapolate(double time, CurveKey edge, CurveKey otherEdge, CurveKey? neighbor, string mode, bool isPre)
    {
        var span = Keys[^1].Time - Keys[0].Time;
        if (mode.EndsWith("RCCE_Linear", StringComparison.Ordinal) && neighbor != null)
        {
            var dt = isPre ? neighbor.Time - edge.Time : edge.Time - neighbor.Time;
            var slope = dt != 0 ? (isPre ? (neighbor.Value - edge.Value) / dt : (edge.Value - neighbor.Value) / dt) : 0;
            return edge.Value + slope * (time - edge.Time);
        }
        if (span > 0 && (mode.EndsWith("RCCE_Cycle", StringComparison.Ordinal) ||
                         mode.EndsWith("RCCE_CycleWithOffset", StringComparison.Ordinal) ||
                         mode.EndsWith("RCCE_Oscillate", StringComparison.Ordinal)))
        {
            var deltaT = time - Keys[0].Time;
            var cycles = Math.Floor(deltaT / span);
            var wrapped = Keys[0].Time + (deltaT - cycles * span);
            if (mode.EndsWith("RCCE_Oscillate", StringComparison.Ordinal) && ((long)Math.Abs(cycles) % 2 == 1))
                wrapped = Keys[^1].Time - (wrapped - Keys[0].Time);
            var val = EvaluateInner(wrapped);
            if (mode.EndsWith("RCCE_CycleWithOffset", StringComparison.Ordinal) && val.HasValue)
                return val.Value + cycles * (Keys[^1].Value - Keys[0].Value);
            return val;
        }
        return edge.Value;
    }

    private double? EvaluateInner(double wrapped)
    {
        for (int i = 0; i < Keys.Count - 1; i++)
        {
            var a = Keys[i];
            var b = Keys[i + 1];
            if (wrapped <= a.Time) return a.Value;
            if (wrapped > b.Time && i + 1 < Keys.Count - 1) continue;
            var dt = b.Time - a.Time;
            if (dt <= 0) return b.Value;
            return a.Value + (b.Value - a.Value) * ((wrapped - a.Time) / dt);
        }
        return Keys[^1].Value;
    }
}

public sealed class CurveTableCatalog
{
    private const string CatalogFile = "CurveTables.json";
    private readonly FrozenDictionary<string, FrozenDictionary<string, RealCurveDefinition>> _tables;
    private readonly FrozenDictionary<string, FrozenDictionary<string, RealCurveDefinition>> _byShortName;

    public static CurveTableCatalog Empty { get; } = new(
        FrozenDictionary<string, FrozenDictionary<string, RealCurveDefinition>>.Empty,
        FrozenDictionary<string, FrozenDictionary<string, RealCurveDefinition>>.Empty);

    public int TableCount => _tables.Count;
    public bool Available => _tables.Count > 0;

    private CurveTableCatalog(
        FrozenDictionary<string, FrozenDictionary<string, RealCurveDefinition>> tables,
        FrozenDictionary<string, FrozenDictionary<string, RealCurveDefinition>> byShortName)
    {
        _tables = tables;
        _byShortName = byShortName;
    }

    public double? Evaluate(string? tablePathOrName, string? rowName, double time = 1.0)
    {
        if (string.IsNullOrWhiteSpace(tablePathOrName) || string.IsNullOrWhiteSpace(rowName) || rowName == "None")
            return null;
        var norm = NormalizePackagePath(tablePathOrName);
        if (!_tables.TryGetValue(norm, out var rows))
        {
            var shortName = norm[(norm.LastIndexOf('/') + 1)..];
            if (!_byShortName.TryGetValue(shortName, out rows))
                return null;
        }
        return rows.TryGetValue(rowName, out var curve) ? curve.Evaluate(time) : null;
    }

    public static string NormalizePackagePath(string path)
    {
        var p = path.Trim();
        var q = p.IndexOf('\'');
        if (q >= 0 && p.EndsWith('\''))
            p = p[(q + 1)..^1];
        var dot = p.LastIndexOf('.');
        if (dot > 0)
            p = p[..dot];
        return p;
    }

    public static CurveTableCatalog Load(string directory)
    {
        var path = Path.Combine(directory, CatalogFile);
        if (!File.Exists(path)) return Empty;
        var root = GameAssets.ReadCatalog(path) as JsonObject
            ?? throw new InvalidDataException($"Invalid CurveTables catalog: {path}");
        if (root["Format"]?.GetValue<string>() != "MintServerCurveTables-v1"
            || (root["BuildSha256"]?.GetValue<string>() is { } sha && !MintServerProtocolProfiles.IsKnownClientSha256(sha))
            || root["CurveTables"] is not JsonObject curveTablesNode)
            throw new InvalidDataException($"Invalid or unrecognized CurveTables catalog header: {path}");

        var tables = new Dictionary<string, FrozenDictionary<string, RealCurveDefinition>>(StringComparer.OrdinalIgnoreCase);
        var byShort = new Dictionary<string, FrozenDictionary<string, RealCurveDefinition>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (pkg, tblNode) in curveTablesNode)
        {
            if (tblNode?["Rows"] is not JsonObject rowsObj) continue;
            var defaultInterp = tblNode["CurveTableMode"]?.GetValue<string>() ?? "SimpleCurves";
            var rows = new Dictionary<string, RealCurveDefinition>(StringComparer.OrdinalIgnoreCase);
            foreach (var (rowName, rowNode) in rowsObj)
            {
                if (rowNode is not JsonObject rObj) continue;
                var interp = rObj["InterpMode"]?.GetValue<string>() ?? defaultInterp;
                var pre = rObj["PreInfinityExtrap"]?.GetValue<string>() ?? "RCCE_Constant";
                var post = rObj["PostInfinityExtrap"]?.GetValue<string>() ?? "RCCE_Constant";
                double? defVal = rObj["DefaultValue"] is JsonValue dv && dv.TryGetValue<double>(out var d) ? d : null;
                var keys = new List<CurveKey>();
                foreach (var kNode in rObj["Keys"] as JsonArray ?? [])
                {
                    if (kNode is not JsonObject kObj) continue;
                    var kt = kObj["Time"]?.GetValue<double>() ?? 0;
                    var kv = kObj["Value"]?.GetValue<double>() ?? 0;
                    var km = kObj["InterpMode"]?.GetValue<string>() ?? interp;
                    var ktm = kObj["TangentMode"]?.GetValue<string>() ?? "RCTM_Auto";
                    var at = kObj["ArriveTangent"]?.GetValue<double>() ?? 0;
                    var lt = kObj["LeaveTangent"]?.GetValue<double>() ?? 0;
                    keys.Add(new(kt, kv, km, ktm, at, lt));
                }
                keys.Sort((a, b) => a.Time.CompareTo(b.Time));
                rows[rowName] = new(interp, keys.AsReadOnly(), defVal, pre, post);
            }
            var frozen = rows.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
            var norm = NormalizePackagePath(pkg);
            tables[norm] = frozen;
            byShort.TryAdd(norm[(norm.LastIndexOf('/') + 1)..], frozen);
        }
        return new(tables.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase),
                   byShort.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase));
    }
}
