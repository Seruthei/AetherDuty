using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AetherDuty;

/// <param name="Result">Empty when the run was completed, otherwise why it ended.</param>
public sealed record RunRecord(DateTime Time, uint Duty, string Job, int Level, double Seconds, int Deaths, string Result)
{
    [JsonIgnore] public bool Completed => Result.Length == 0;
    /// <summary>What you got in it, also when it failed. 0 at the highest level and in runs from before 0.9.2.</summary>
    public long Exp { get; init; }
    /// <summary>From the entrance to the end, so its EXP says what a run gives.</summary>
    public bool Whole { get; init; }
    /// <summary>
    /// Counted after leaving, so the EXP for finishing is in it. Runs from before 0.9.31 were counted a second after the end,
    /// which missed it: that's half of what a dungeon gives, so they don't say what a run gives.
    /// </summary>
    public bool WithFinish { get; init; }
    /// <summary>How much of the EXP came from which bonus. Null when the game didn't say, and before 0.9.3.</summary>
    public Dictionary<Duty.ExpKind, long>? Bonuses { get; init; }
    [JsonIgnore] public long BonusExp => Bonuses?.Values.Sum() ?? 0;
    /// <summary>The SkipCutscene plugin was on, so Castrum Meridianum and The Praetorium went without their long cutscenes. From 0.9.26.</summary>
    public bool Skipped { get; init; }
}

/// <summary>Every run AetherDuty did, kept in its own file so the settings stay small.</summary>
public sealed class History
{
    private const int Most = 5000;
    private static string FilePath => Path.Combine(Services.PluginInterface.GetPluginConfigDirectory(), "history.json");

    public List<RunRecord> Runs { get; private set; } = [];

    public void Load()
    {
        try { if (File.Exists(FilePath)) Runs = JsonSerializer.Deserialize<List<RunRecord>>(File.ReadAllText(FilePath)) ?? []; }
        catch (Exception ex)
        {
            // Set the unreadable file aside, so the next run doesn't write over it.
            RunLog.Add("The run history couldn't be read: " + ex.Message, LogKind.Warning);
            try { File.Move(FilePath, FilePath + ".unreadable", true); } catch (Exception e) { Services.Log.Warning(e.Message); }
        }
    }

    public void Add(RunRecord r)
    {
        Runs.Add(r);
        if (Runs.Count > Most) Runs = Runs.Skip(Runs.Count - Most).ToList();
        Save();
    }

    /// <summary>For what's only known once you're outside.</summary>
    public void Replace(RunRecord was, RunRecord now)
    {
        int at = Runs.FindLastIndex(r => ReferenceEquals(r, was));
        if (at < 0) return;
        Runs[at] = now;
        Save();
    }

    public void Clear()
    {
        Runs.Clear();
        Save();
    }

    private void Save()
    {
        try
        {
            File.WriteAllText(FilePath + ".new", JsonSerializer.Serialize(Runs));
            File.Move(FilePath + ".new", FilePath, true);
        }
        catch (Exception ex) { RunLog.Add("The run history couldn't be saved: " + ex.Message, LogKind.Warning); }
    }
}
