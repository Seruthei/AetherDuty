using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AetherDuty;

public enum TroubleKind { Death, Stuck, Failed }

public sealed class TroubleSpot
{
    public string Duty { get; set; } = "";
    public string File { get; set; } = "";
    /// <summary>Counting from 0.</summary>
    public int Step { get; set; }
    public string Name { get; set; } = "";
    public int Deaths { get; set; }
    public int Stuck { get; set; }
    public int Failed { get; set; }
    public DateTime Last { get; set; }

    [JsonIgnore] public int Weight => Failed * 3 + Stuck * 2 + Deaths;

    [JsonIgnore]
    public string Counts
    {
        get
        {
            static string N(int n, string one, string many) => n == 0 ? "" : $"{n} {(n == 1 ? one : many)}";
            return string.Join(", ", new[] { N(Deaths, "death", "deaths"), N(Stuck, "time stuck", "times stuck"), N(Failed, "run ended", "runs ended") }.Where(s => s.Length > 0));
        }
    }
}

/// <summary>Where on which route things went wrong, so the worst steps can be found and fixed first.</summary>
public sealed class Trouble
{
    private static string FilePath => Path.Combine(Services.PluginInterface.GetPluginConfigDirectory(), "trouble.json");

    public Dictionary<string, TroubleSpot> Spots { get; set; } = new();
    /// <summary>Runs per route file, to tell a bad step from a route that's run a lot.</summary>
    public Dictionary<string, int> Runs { get; set; } = new();

    public static Trouble Load()
    {
        try { if (File.Exists(FilePath)) return JsonSerializer.Deserialize<Trouble>(File.ReadAllText(FilePath)) ?? new(); }
        catch (Exception ex) { RunLog.Add("The list of trouble spots couldn't be read: " + ex.Message, LogKind.Warning); }
        return new();
    }

    public void Add(TroubleKind kind, string duty, string file, int step, string name)
    {
        var key = $"{file}|{step}|{name}";
        if (!Spots.TryGetValue(key, out var spot)) Spots[key] = spot = new TroubleSpot { Duty = duty, File = file, Step = step, Name = name };
        switch (kind)
        {
            case TroubleKind.Death: spot.Deaths++; break;
            case TroubleKind.Stuck: spot.Stuck++; break;
            default: spot.Failed++; break;
        }
        spot.Last = DateTime.Now;
        // Old ones that never came back make room.
        if (Spots.Count > 400) foreach (var old in Spots.OrderBy(s => s.Value.Weight).ThenBy(s => s.Value.Last).Take(100).Select(s => s.Key).ToList()) Spots.Remove(old);
        Save();
    }

    public void Ran(string file)
    {
        Runs[file] = Runs.GetValueOrDefault(file) + 1;
        Save();
    }

    public List<TroubleSpot> Worst(int most, string? file = null) =>
        Spots.Values.Where(s => file == null || s.File == file).OrderByDescending(s => s.Weight).ThenByDescending(s => s.Last).Take(most).ToList();

    public void Clear()
    {
        Spots.Clear();
        Runs.Clear();
        Save();
    }

    private void Save()
    {
        try
        {
            File.WriteAllText(FilePath + ".new", JsonSerializer.Serialize(this));
            File.Move(FilePath + ".new", FilePath, true);
        }
        catch (Exception ex) { RunLog.Add("The list of trouble spots couldn't be saved: " + ex.Message, LogKind.Warning); }
    }
}
