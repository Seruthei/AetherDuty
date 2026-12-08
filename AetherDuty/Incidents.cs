using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace AetherDuty;

/// <summary>A run where something went wrong, with everything that did.</summary>
public sealed class Incident
{
    /// <summary>Also the name of the file with its log.</summary>
    public string Id { get; set; } = "";
    public DateTime Time { get; set; }
    public string Duty { get; set; } = "";
    public List<string> Events { get; set; } = new();
    /// <summary>How the run ended. Empty while it's going, or when the game closed in the middle of it.</summary>
    public string Outcome { get; set; } = "";
}

/// <summary>
/// The logs of runs that had trouble, each in its own file. They're saved right when it happens, so they can still be shared
/// long after the log itself has moved on, and after a crash. Names and folders are taken out, as in reports.
/// </summary>
public sealed class Incidents
{
    private const int Most = 40;
    private static int made;
    private static string Folder => Path.Combine(Services.PluginInterface.GetPluginConfigDirectory(), "Trouble");
    private static string ListPath => Path.Combine(Folder, "list.json");
    private static string LogPath(Incident i) => Path.Combine(Folder, i.Id + ".txt");

    /// <summary>Oldest first.</summary>
    public List<Incident> All { get; private set; } = [];

    public static Incidents Load()
    {
        var res = new Incidents();
        try { if (File.Exists(ListPath)) res.All = JsonSerializer.Deserialize<List<Incident>>(File.ReadAllText(ListPath)) ?? []; }
        catch (Exception ex) { RunLog.Add("The list of runs with trouble couldn't be read: " + ex.Message, LogKind.Warning); }
        return res;
    }

    public List<Incident> Since(DateTime when) => All.Where(i => i.Time >= when).ToList();

    public Incident New(string duty)
    {
        var now = DateTime.Now;
        // Never one that was used before: its file would be taken for the older run's.
        var id = now.ToString("yyyy-MM-dd HH.mm.ss.fff", System.Globalization.CultureInfo.InvariantCulture) + "-" + ++made;
        var res = new Incident { Id = id, Time = now, Duty = duty };
        All.Add(res);
        return res;
    }

    /// <param name="log">Null keeps the one that's there.</param>
    public void Save(Incident i, string? log)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            if (log != null) File.WriteAllText(LogPath(i), log);
            while (All.Count > Most) { File.Delete(LogPath(All[0])); All.RemoveAt(0); }
            File.WriteAllText(ListPath + ".new", JsonSerializer.Serialize(All));
            File.Move(ListPath + ".new", ListPath, true);
        }
        catch (Exception ex) { RunLog.Add("The log of this run couldn't be saved: " + ex.Message, LogKind.Warning); }
    }

    /// <summary>The log as it's shared, or null when it's gone.</summary>
    public static string? Log(Incident i)
    {
        try { return File.Exists(LogPath(i)) ? File.ReadAllText(LogPath(i)) : null; }
        catch (Exception ex) { Services.Log.Warning("A saved log couldn't be read: " + ex.Message); return null; }
    }

    public void Clear()
    {
        try
        {
            foreach (var i in All) File.Delete(LogPath(i));
            All.Clear();
            File.Delete(ListPath);
        }
        catch (Exception ex) { RunLog.Add("The saved logs couldn't be deleted: " + ex.Message, LogKind.Warning); }
    }
}