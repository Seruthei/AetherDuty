using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AetherDuty.Duty;

public sealed record PathStep(string Name, HashSet<string> Tags, Vector3 Position, List<string> Args, List<JsonElement> Conditions, string Note)
{
    /// <summary>The step is done again as long as While holds and until Until does.</summary>
    public List<JsonElement> While { get; init; } = [];
    public List<JsonElement> Until { get; init; } = [];
    public string Arg(int i) => i < Args.Count ? Args[i].Trim() : "";
    public bool HasPosition => Position != Vector3.Zero;
}

/// <summary>One route through a duty, read from a path file in the user's own folder.</summary>
public sealed partial class PathFile
{
    public required string FileName { get; init; }
    public required uint Territory { get; init; }
    public required List<PathStep> Steps { get; init; }
    /// <summary>Step types in this file that AetherDuty can't do yet. A route with any is never started.</summary>
    public required List<string> Missing { get; init; }
    public string Label => TerritoryPrefix().Replace(Path.GetFileNameWithoutExtension(FileName), "");

    [GeneratedRegex(@"^\((\d+)\)\s*")] private static partial Regex TerritoryPrefix();

    /// <summary>The routes that come with AetherDuty.</summary>
    public static string DefaultFolder => Path.Combine(Services.PluginInterface.AssemblyLocation.DirectoryName!, "Routes");

    // ---------------- what kind of route it is, from a name like "\u300cTank W2W - ...\u300d The Vault" ----------------

    [GeneratedRegex("^\u300c([^\u300d]*)\u300d")] private static partial Regex Marker();
    private string Mark => Marker().Match(Label).Groups[1].Value;
    public bool ForTanks => Mark.StartsWith("Tank", StringComparison.OrdinalIgnoreCase);
    public bool ForOthers => Mark.StartsWith("Other", StringComparison.OrdinalIgnoreCase);
    /// <summary>The whole route is made for big pulls.</summary>
    public bool WallToWall => Mark.Contains("W2W", StringComparison.OrdinalIgnoreCase);
    /// <summary>A normal route with extra steps that turn it into a wall-to-wall one.</summary>
    public bool HasWallToWallSteps => Steps.Exists(s => s.Tags.Contains("W2W"));

    public static Dictionary<uint, List<PathFile>> LoadAll(string folder)
    {
        var res = new Dictionary<uint, List<PathFile>>();
        if (!Directory.Exists(folder)) return res;
        foreach (var f in Directory.EnumerateFiles(folder, "*.json").Order())
        {
            try
            {
                if (Load(f) is not { } p) continue;
                if (!res.TryGetValue(p.Territory, out var list)) res[p.Territory] = list = [];
                list.Add(p);
            }
            catch (Exception ex) { Services.Log.Warning($"Path file {Path.GetFileName(f)} couldn't be read: {ex.Message}"); }
        }
        return res;
    }

    private static PathFile? Load(string file)
    {
        var name = Path.GetFileName(file);
        var m = TerritoryPrefix().Match(name);
        if (!m.Success) return null;
        uint territory = uint.Parse(m.Groups[1].Value);
        using var doc = JsonDocument.Parse(File.ReadAllText(file));
        var steps = new List<PathStep>();
        var missing = new SortedSet<string>();
        foreach (var a in List(doc.RootElement, "Actions"))
        {
            var p = Get(a, "Position") ?? throw new InvalidDataException("a step has no position");
            var step = new PathStep(
                Get(a, "Name")?.GetString() ?? "",
                (Get(a, "Tag")?.ToString() ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.OrdinalIgnoreCase),
                new Vector3(p.GetProperty("X").GetSingle(), p.GetProperty("Y").GetSingle(), p.GetProperty("Z").GetSingle()),
                List(a, "Arguments").Select(x => x.ToString()).ToList(),
                List(a, "Conditions"),
                Get(a, "Note")?.GetString() ?? "") { While = List(a, "ConditionsWhile"), Until = List(a, "ConditionsUntil") };
            steps.Add(step);
            if (PathRules.IsMarker(step)) continue;
            if (PathRules.Unsupported(step, territory) is { } why) missing.Add(why);
        }
        if (steps.Count == 0) missing.Add("an empty route");
        return new PathFile { FileName = name, Territory = territory, Steps = steps, Missing = [.. missing] };
    }

    /// <summary>Older files write "actions" and "name" where newer ones write "Actions" and "Name".</summary>
    private static JsonElement? Get(JsonElement e, string name)
    {
        foreach (var p in e.EnumerateObject())
            if (p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return p.Value;
        return null;
    }

    private static List<JsonElement> List(JsonElement e, string name) =>
        Get(e, name) is { ValueKind: JsonValueKind.Array } v ? v.EnumerateArray().Select(x => x.Clone()).ToList() : [];

    /// <summary>Reads "1.2, 3, -4" with or without &lt;&gt; around it.</summary>
    public static Vector3? ParsePoint(string s)
    {
        var v = s.Trim('<', '>', ' ').Split(',', StringSplitOptions.TrimEntries);
        return v.Length == 3 && F(v[0], out var x) && F(v[1], out var y) && F(v[2], out var z) ? new Vector3(x, y, z) : null;
        static bool F(string t, out float f) => float.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out f);
    }
}
