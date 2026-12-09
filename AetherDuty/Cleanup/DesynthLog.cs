using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace AetherDuty.Cleanup;

/// <param name="Got">What came out of it, by item.</param>
/// <param name="Skill">How much the crafter's desynthesis skill went up.</param>
public sealed record Desynthesis(DateTime Time, uint Item, string Crafter, float Skill, Dictionary<uint, int> Got);

/// <summary>Everything AetherDuty desynthesized and what it gave, in its own file, on all characters.</summary>
public static class DesynthLog
{
    private const int Most = 3000;
    private static string FilePath => Path.Combine(Services.PluginInterface.GetPluginConfigDirectory(), "desynthesis.json");

    private static List<Desynthesis>? all;

    public static List<Desynthesis> All
    {
        get
        {
            if (all != null) return all;
            all = [];
            try { if (File.Exists(FilePath)) all = JsonSerializer.Deserialize<List<Desynthesis>>(File.ReadAllText(FilePath)) ?? []; }
            catch (Exception ex)
            {
                RunLog.Add("The desynthesis history couldn't be read: " + ex.Message, LogKind.Warning);
                try { File.Move(FilePath, FilePath + ".unreadable", true); } catch (Exception e) { Services.Log.Warning(e.Message); }
            }
            return all;
        }
    }

    /// <summary>The gear the last desynthesis left in your bags, and why. Not saved.</summary>
    public static List<(string Why, int Count)> Left { get; set; } = [];
    public static DateTime LeftAt { get; set; }

    public static void Add(Desynthesis d)
    {
        All.Add(d);
        if (all!.Count > Most) all = all.Skip(all.Count - Most).ToList();
        Save();
    }

    public static void Clear()
    {
        All.Clear();
        Save();
    }

    /// <summary>What everything gave together, most first.</summary>
    public static List<(uint Item, int Count)> Totals() =>
        All.SelectMany(d => d.Got).GroupBy(g => g.Key).Select(g => (g.Key, g.Sum(x => x.Value))).OrderByDescending(x => x.Item2).ToList();

    /// <summary>"3 Wind Crystal, 1 Hardened Sap".</summary>
    public static string Describe(Dictionary<uint, int> got) =>
        got.Count == 0 ? "nothing seen" : string.Join(", ", got.OrderByDescending(g => g.Value).Select(g => $"{g.Value} {Game.Inventory.Name(g.Key)}"));

    private static void Save()
    {
        try
        {
            File.WriteAllText(FilePath + ".new", JsonSerializer.Serialize(all));
            File.Move(FilePath + ".new", FilePath, true);
        }
        catch (Exception ex) { RunLog.Add("The desynthesis history couldn't be saved: " + ex.Message, LogKind.Warning); }
    }
}
