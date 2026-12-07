using System.Collections.Generic;
using System.IO;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel.Sheets;

namespace AetherDuty.Duty;

public sealed record DutyInfo(uint Id, string Name, int Level, int ItemLevel, uint Territory, uint Instance, uint Image, int Expansion, bool DutySupport, bool AllowsUnsynced, List<PathFile> Paths)
{
    public bool Runnable => Paths.Exists(p => p.Missing.Count == 0);
}

/// <summary>One way to run a duty: a route file, with or without its wall-to-wall steps.</summary>
public sealed record RouteOption(PathFile File, bool WallToWall, string Label)
{
    public string Key => File.FileName + (WallToWall ? "|w2w" : "");
}

/// <summary>Whether your character, on its current job, can run a duty right now.</summary>
/// <param name="Mode">How to get in, or null when neither way works.</param>
/// <param name="Short">Why not, in a word or two for the list.</param>
/// <param name="Why">Why not, in a sentence.</param>
public sealed record Fit(EntryMode? Mode, string Short, string Why)
{
    public bool Ok => Mode != null;
}

/// <summary>Every duty there's a path file for.</summary>
public sealed class Catalog(Configuration cfg)
{
    public List<DutyInfo> Duties { get; private set; } = [];
    public string Folder => cfg.PathsFolder.Length > 0 ? System.Environment.ExpandEnvironmentVariables(cfg.PathsFolder) : PathFile.DefaultFolder;
    public bool FolderFound => Directory.Exists(Folder);

    public void Load()
    {
        var paths = PathFile.LoadAll(Folder);
        var support = Services.Data.GetExcelSheet<DawnContent>().Select(d => d.Content.RowId).ToHashSet();
        Duties = Services.Data.GetExcelSheet<ContentFinderCondition>()
            .Where(c => c.RowId != 0 && paths.ContainsKey(c.TerritoryType.RowId) && c.Name.ExtractText().Length > 0)
            .Select(c => new DutyInfo(c.RowId, Title(c.Name.ExtractText()), c.ClassJobLevelRequired, c.ItemLevelRequired, c.TerritoryType.RowId,
                c.ContentLinkType == 1 ? c.Content.RowId : 0, c.Image, (int)c.RequiredExVersion.RowId, support.Contains(c.RowId), c.AllowUndersized, paths[c.TerritoryType.RowId]))
            .OrderBy(d => d.Level).ThenBy(d => d.ItemLevel).ThenBy(d => d.Name).ToList();
        Services.Log.Information($"{paths.Sum(p => p.Value.Count)} routes for {Duties.Count} duties, {Duties.Count(d => d.Runnable)} of them fully supported");
    }

    public DutyInfo? Find(uint id) => Duties.Find(d => d.Id == id);
    public DutyInfo? Selected => Find(cfg.SelectedDuty);

    /// <summary>The highest dungeon your current job can do with Duty Support. At the same level, the one with the lowest gear requirement.</summary>
    public DutyInfo? ForLeveling() => Duties
        .Where(d => FitOf(d).Mode == EntryMode.DutySupport && RouteFor(d) is { File.Missing.Count: 0 })
        .OrderByDescending(d => d.Level).ThenBy(d => d.ItemLevel).FirstOrDefault();

    // ---------------- routes ----------------

    /// <summary>The ways to run a duty on a tank or on any other job. Most have one; some add wall-to-wall.</summary>
    public static List<RouteOption> Options(DutyInfo d, bool tank)
    {
        var res = new List<RouteOption>();
        var mine = d.Paths.Where(p => tank ? !p.ForOthers : !p.ForTanks).ToList();
        bool several = mine.Count(p => !p.WallToWall && !p.ForOthers) > 1;   // variant dungeons: one file per ending
        foreach (var p in mine.Where(p => !p.WallToWall).OrderBy(p => p.ForOthers))
            res.Add(new RouteOption(p, false, several ? p.Label : p.ForOthers ? "Normal pulls, route for non-tanks" : "Normal pulls"));
        foreach (var p in mine.Where(p => p.WallToWall).OrderByDescending(p => p.ForTanks || p.ForOthers))
            res.Add(new RouteOption(p, true, p.ForTanks ? "Wall-to-wall, route for tanks" : p.ForOthers ? "Wall-to-wall, route for non-tanks" : "Wall-to-wall, route for any job"));
        // Extra steps in a normal route are meant for tanks.
        if (tank)
            foreach (var p in mine.Where(p => !p.WallToWall && p.HasWallToWallSteps))
                res.Add(new RouteOption(p, true, several ? p.Label + ", wall-to-wall" : "Wall-to-wall"));
        return res;
    }

    private static string ChoiceKey(DutyInfo d, bool tank) => $"{d.Id} {(tank ? "tank" : "other")}";

    /// <summary>What you picked for this duty on this kind of job. Unless you pick otherwise, pulls are normal.</summary>
    public RouteOption? RouteFor(DutyInfo d, bool tank)
    {
        var all = Options(d, tank);
        if (cfg.Routes.TryGetValue(ChoiceKey(d, tank), out var key) && all.Find(o => o.Key == key) is { } chosen) return chosen;
        return all.Find(o => o.File.Missing.Count == 0 && !o.WallToWall) ?? all.FirstOrDefault();
    }

    public RouteOption? RouteFor(DutyInfo d) => RouteFor(d, OnTank);
    public static bool OnTank => Services.PlayerState.IsLoaded && PathRules.InRole("Tanks");
    public void Choose(DutyInfo d, RouteOption o) => cfg.Routes[ChoiceKey(d, OnTank)] = o.Key;

    // ---------------- what this character can run ----------------

    /// <summary>Alone and unsynced, you need to outlevel a duty by about this much for it to be realistic.</summary>
    private const int SoloLevels = 10;
    private Dictionary<uint, Fit> fits = new();

    public Fit FitOf(DutyInfo d) => fits.GetValueOrDefault(d.Id) ?? new Fit(null, "Checking", "Still checking your character.");
    public int CanRun => Duties.Count(d => FitOf(d).Ok);

    /// <summary>Checked again every second while the window is open, so changing job or gear shows up.</summary>
    public void CheckCharacter()
    {
        int itemLevel = Game.Inventory.EquippedItemLevel();
        fits = Duties.ToDictionary(d => d.Id, d => Check(d, itemLevel));
    }

    private static Fit Check(DutyInfo d, int itemLevel)
    {
        static Fit No(string s, string why) => new(null, s, why);
        if (!Services.PlayerState.IsLoaded || Services.PlayerState.ClassJob.ValueNullable is not { } job) return No("Not logged in", "Log in to a character first.");
        if (job.Role == 0) return No("Combat job", "Switch to a combat job.");
        if (!Unlocked(d)) return No("Not unlocked", "This character hasn't unlocked it.");
        int level = Services.PlayerState.Level;
        if (level < d.Level) return No($"Needs level {d.Level}", $"Your current job is level {level}; this needs {d.Level}.");
        var routes = Options(d, OnTank);
        if (routes.Count == 0) return No("No route yet", "There's no route for your current job.");
        if (routes.TrueForAll(o => o.File.Missing.Count > 0))
            return No("No route yet", "The routes for your current job need steps AetherDuty can't do yet: " + string.Join(", ", routes.SelectMany(o => o.File.Missing).Distinct()));

        // Limited jobs can't use Duty Support.
        bool support = d.DutySupport && !job.IsLimitedJob;
        if (support && itemLevel >= d.ItemLevel) return new Fit(EntryMode.DutySupport, "", "");
        if (d.AllowsUnsynced && level >= d.Level + SoloLevels) return new Fit(EntryMode.Unsynced, "", "");
        if (support) return No($"Needs item level {d.ItemLevel}", $"Your gear averages item level {itemLevel}; this needs {d.ItemLevel}.");
        return d.AllowsUnsynced
            ? No("Too hard alone", $"It has no Duty Support for you, and going in alone is only realistic from about level {d.Level + SoloLevels}.")
            : No("Needs a party", "It can't be entered with Duty Support or alone.");
    }

    public static bool Unlocked(DutyInfo d) => d.Instance != 0 && UIState.IsInstanceContentUnlocked(d.Instance);

    private static string Title(string s) => char.ToUpperInvariant(s[0]) + s[1..];
}
