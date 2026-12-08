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

/// <summary>One route through a duty, read from a path file.</summary>
public sealed partial class PathFile
{
    public required string FileName { get; init; }
    public required uint Territory { get; init; }
    public required List<PathStep> Steps { get; init; }
    /// <summary>Step types in this file that AetherDuty can't do yet. A route with any is never started.</summary>
    public required List<string> Missing { get; init; }
    /// <summary>Made in the route builder, so it can be changed there.</summary>
    public bool Own { get; init; }
    /// <summary>Who changed what, from the original file. Kept in copies.</summary>
    public JsonElement? Meta { get; init; }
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

    public static Dictionary<uint, List<PathFile>> LoadAll(string folder, bool own = false)
    {
        var res = new Dictionary<uint, List<PathFile>>();
        if (!Directory.Exists(folder)) return res;
        foreach (var f in Directory.EnumerateFiles(folder, "*.json").Order())
        {
            try
            {
                if (Load(f, own) is not { } p) continue;
                if (!res.TryGetValue(p.Territory, out var list)) res[p.Territory] = list = [];
                list.Add(p);
            }
            catch (Exception ex) { RunLog.Add($"Path file {Path.GetFileName(f)} couldn't be read: {ex.Message}", LogKind.Warning); }
        }
        return res;
    }

    /// <param name="called">Its real name, when it has another for now.</param>
    internal static PathFile? Load(string file, bool own, string? called = null)
    {
        var name = called ?? Path.GetFileName(file);
        var m = TerritoryPrefix().Match(name);
        if (!m.Success) return null;
        uint territory = uint.Parse(m.Groups[1].Value);
        using var doc = JsonDocument.Parse(File.ReadAllText(file));
        return Of(name, territory, Read(doc.RootElement), Get(doc.RootElement, "Meta")?.Clone(), own);
    }

    public static PathFile Of(string name, uint territory, List<PathStep> steps, JsonElement? meta, bool own)
    {
        var missing = new SortedSet<string>(steps.Where(s => !PathRules.IsMarker(s)).Select(s => PathRules.Unsupported(s, territory)).OfType<string>());
        if (steps.Count == 0) missing.Add("an empty route");
        return new PathFile { FileName = name, Territory = territory, Steps = steps, Missing = [.. missing], Meta = meta, Own = own };
    }

    private static List<PathStep> Read(JsonElement root)
    {
        var steps = new List<PathStep>();
        foreach (var a in List(root, "Actions"))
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
        }
        return steps;
    }

    // ---------------- writing ----------------

    /// <summary>In the same format as the files it was read from.</summary>
    /// <param name="shareAs">For the clipboard: also say what it's called and which duty it's for, which a file has in its name.</param>
    public string ToJson(string? shareAs = null)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            void All(string name, List<JsonElement> list, bool always = false)
            {
                if (list.Count == 0 && !always) return;
                w.WriteStartArray(name);
                foreach (var e in list) e.WriteTo(w);
                w.WriteEndArray();
            }
            w.WriteStartObject();
            if (shareAs != null) { w.WriteString("RouteName", shareAs); w.WriteNumber("Territory", Territory); }
            w.WriteStartArray("Actions");
            foreach (var s in Steps)
            {
                w.WriteStartObject();
                var tags = string.Join(", ", s.Tags.Where(t => t is not ("None" or "0")));
                w.WriteString("Tag", tags.Length > 0 ? tags : "None");
                w.WriteString("Name", s.Name);
                w.WriteStartObject("Position");
                w.WriteNumber("X", MathF.Round(s.Position.X, 2));
                w.WriteNumber("Y", MathF.Round(s.Position.Y, 2));
                w.WriteNumber("Z", MathF.Round(s.Position.Z, 2));
                w.WriteEndObject();
                w.WriteStartArray("Arguments");
                foreach (var a in s.Args) w.WriteStringValue(a);
                w.WriteEndArray();
                All("Conditions", s.Conditions, true);
                All("ConditionsWhile", s.While);
                All("ConditionsUntil", s.Until);
                w.WriteString("Note", s.Note);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WritePropertyName("Meta");
            if (Meta is { } m) m.WriteTo(w);
            else
            {
                w.WriteStartObject();
                w.WriteNumber("CreatedAt", 0);
                w.WriteStartArray("Changelog");
                w.WriteEndArray();
                w.WriteStartArray("Notes");
                w.WriteStringValue("Made with AetherDuty");
                w.WriteEndArray();
                w.WriteEndObject();
            }
            w.WriteEndObject();
        }
        return System.Text.Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>Reads a route from the clipboard. The territory is 0 when it doesn't say.</summary>
    public static (uint Territory, string Name, PathFile File) FromShared(string text)
    {
        using var doc = JsonDocument.Parse(text);
        var steps = Read(doc.RootElement);
        if (steps.Count == 0) throw new InvalidDataException("no steps");
        uint t = Get(doc.RootElement, "Territory")?.GetUInt32() ?? 0;
        return (t, Get(doc.RootElement, "RouteName")?.GetString() ?? "", Of("", t, steps, Get(doc.RootElement, "Meta")?.Clone(), true));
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
