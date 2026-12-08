using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace AetherDuty;

/// <summary>Something to do about a problem: change a setting, open a page, or look for a plugin.</summary>
/// <param name="Page">The name of a page in the main window.</param>
/// <param name="Plugin">What to search for in the plugin installer.</param>
public sealed record Fix(string Label, Action<Configuration>? Change = null, string? Page = null, string? Plugin = null);

public sealed record Problem(string Text, Fix? Fix = null)
{
    public static implicit operator Problem(string text) => new(text);

    /// <summary>What to offer when the runs ended with this message and nothing better is known.</summary>
    public static Fix ForEnd(string message) =>
        message.Contains("bag slots are free") ? new Fix("Clear my bags", Page: "Cleanup")
        : message.StartsWith("Died ") ? new Fix("Change the limit", Page: "Goals")
        : new Fix("Report it", Page: "Report");
}

/// <summary>What one press of Start came to, for when you come back to it.</summary>
public sealed class SessionSummary
{
    public DateTime Started { get; set; }
    public DateTime Ended { get; set; }
    /// <summary>Without the time it was paused.</summary>
    public double Seconds { get; set; }
    public int Runs { get; set; }
    public int FailedRuns { get; set; }
    public int Deaths { get; set; }
    public double AverageRun { get; set; }
    /// <summary>Null when it ended on another character, where a difference would mean nothing.</summary>
    public long? Gil { get; set; }
    public int? Seals { get; set; }
    public long Exp { get; set; }
    /// <summary>The part of it that came from bonuses, by where from.</summary>
    public Dictionary<Duty.ExpKind, long> ExpBonuses { get; set; } = new();
    /// <summary>"WAR 78 to 80", or empty when no level was gained.</summary>
    public string Levels { get; set; } = "";
    public int Desynthesized { get; set; }
    public int TurnedIn { get; set; }
    public Dictionary<uint, int> Loot { get; set; } = new();
    public List<string> Duties { get; set; } = new();
    public string End { get; set; } = "";
    public bool Failed { get; set; }
    public bool Hidden { get; set; }

    private static string FilePath => Path.Combine(Services.PluginInterface.GetPluginConfigDirectory(), "summary.json");

    public static SessionSummary? Load()
    {
        try { return File.Exists(FilePath) ? JsonSerializer.Deserialize<SessionSummary>(File.ReadAllText(FilePath)) : null; }
        catch (Exception ex)
        {
            RunLog.Add("The last summary couldn't be read: " + ex.Message, LogKind.Warning);
            return null;
        }
    }

    public void Save()
    {
        try
        {
            File.WriteAllText(FilePath + ".new", JsonSerializer.Serialize(this));
            File.Move(FilePath + ".new", FilePath, true);
        }
        catch (Exception ex) { RunLog.Add("The summary couldn't be saved: " + ex.Message, LogKind.Warning); }
    }
}
