using System.Collections.Generic;
using System.IO;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel.Sheets;

namespace AetherDuty.Duty;

/// <summary>What the Duties page can filter by.</summary>
public enum DutyKind { Dungeon, Trial, Raid, AllianceRaid, Variant, Novice, Crucible, Other }
public enum Difficulty { Normal, Hard, Extreme, Savage, Unreal, Ultimate }

public sealed record DutyInfo(uint Id, string Name, int Level, int ItemLevel, uint Territory, uint Instance, uint Image, int Expansion, bool DutySupport, bool AllowsUnsynced, List<PathFile> Paths)
{
    public bool Trust { get; init; }
    /// <summary>Level a squadron needs for it, or 0 when squadrons can't do it.</summary>
    public int SquadronLevel { get; init; }
    public int SquadronSeals { get; init; }
    public int SquadronItemLevel { get; init; }
    public bool InDutyFinder { get; init; }
    public bool Variant { get; init; }
    /// <summary>Which Hall of the Novice exercise it is, or 0.</summary>
    public uint Exercise { get; init; }
    public DutyKind Kind { get; init; }
    public Difficulty Difficulty { get; init; }
    /// <summary>How many players it's made for.</summary>
    public int Players { get; init; }
    /// <summary>What its bosses and finishing it give together.</summary>
    public long Exp { get; init; }
    /// <summary>The part of it that's for finishing, which most bonuses don't count for.</summary>
    public long FinishExp { get; init; }

    /// <summary>Every way in that the game offers for it.</summary>
    public List<EntryMode> Ways { get; } = [];

    public bool Runnable => Paths.Exists(p => p.Missing.Count == 0);
}

/// <summary>One way to run a duty: a route file, with or without its wall-to-wall steps.</summary>
public sealed record RouteOption(PathFile File, bool WallToWall, string Label)
{
    public string Key => (File.Own ? "own|" : "") + File.FileName + (WallToWall ? "|w2w" : "");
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
        if (cfg.PathsFolder.Length == 0)
            foreach (var p in PathFile.LoadAll(RouteUpdates.Folder).SelectMany(p => p.Value))
            {
                if (!paths.TryGetValue(p.Territory, out var list)) paths[p.Territory] = list = [];
                list.RemoveAll(x => x.FileName == p.FileName);
                list.Add(p);
            }
        Own = PathFile.LoadAll(OwnFolder, own: true).SelectMany(p => p.Value).ToList();
        foreach (var p in Own)
            if (paths.TryGetValue(p.Territory, out var list)) list.Add(p); else paths[p.Territory] = [p];
        var dawn = Services.Data.GetExcelSheet<DawnContent>().Where(d => d.Content.RowId != 0).DistinctBy(d => d.Content.RowId).ToDictionary(d => d.Content.RowId);
        var squadron = Services.Data.GetExcelSheet<GcArmyCapture>().Where(c => c.Content.RowId != 0).DistinctBy(c => c.Content.RowId).ToDictionary(c => c.Content.RowId);
        // The difficulty is only in the name, so it's read from the English one whatever language the game is in.
        var english = Services.Data.GetExcelSheet<ContentFinderCondition>(Dalamud.Game.ClientLanguage.English);
        var instances = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.InstanceContent>();
        Duties = Services.Data.GetExcelSheet<ContentFinderCondition>()
            .Where(c => c.RowId != 0 && paths.ContainsKey(c.TerritoryType.RowId) && c.Name.ExtractText().Length > 0)
            .Select(c => new DutyInfo(c.RowId, Title(c.Name.ExtractText()), c.ClassJobLevelRequired, c.ItemLevelRequired, c.TerritoryType.RowId,
                c.ContentLinkType == 1 ? c.Content.RowId : 0, c.Image, (int)c.RequiredExVersion.RowId, dawn.ContainsKey(c.RowId), c.AllowUndersized && c.IsInDutyFinder, paths[c.TerritoryType.RowId])
            {
                // Unknown13 is set for exactly the dungeons that have Trust.
                Trust = dawn.TryGetValue(c.RowId, out var t) && t.Unknown13 && t.RowId < 200,
                SquadronLevel = squadron.TryGetValue(c.RowId, out var s) ? s.ClassJobLevelRequired : 0,
                SquadronSeals = squadron.TryGetValue(c.RowId, out s) ? s.RequiredSeals : 0,
                SquadronItemLevel = squadron.TryGetValue(c.RowId, out s) ? s.ItemLevelRequired : 0,
                InDutyFinder = c.IsInDutyFinder,
                Variant = c.ContentType.RowId == VariantType,
                Exercise = c.ContentType.RowId == NoviceType ? c.Content.RowId - 15000 : 0,
                Kind = KindOf(c),
                Difficulty = DifficultyOf(c.ContentType.RowId, english.GetRowOrDefault(c.RowId)?.Name.ExtractText() ?? ""),
                Players = c.ContentMemberType.ValueNullable is { } m ? m.MembersPerParty * System.Math.Max(1, (int)m.PartyCount) : 1,
                Exp = c.ContentLinkType == 1 && instances.GetRowOrDefault(c.Content.RowId) is { } i ? i.InstanceClearExp + (long)i.FinalBossExp + i.BossExp.Sum(x => (long)x) : 0,
                FinishExp = c.ContentLinkType == 1 ? instances.GetRowOrDefault(c.Content.RowId)?.InstanceClearExp ?? 0 : 0,
            })
            .OrderBy(d => d.Level).ThenBy(d => d.ItemLevel).ThenBy(d => d.Name).ToList();
        foreach (var d in Duties) d.Ways.AddRange(WaysInto(d));
        Services.Log.Information($"{paths.Sum(p => p.Value.Count)} routes for {Duties.Count} duties, {Duties.Count(d => d.Runnable)} of them fully supported");
    }

    private const uint VariantType = 30, NoviceType = 20;

    private static DutyKind KindOf(ContentFinderCondition c) => c.ContentType.RowId switch
    {
        2 => DutyKind.Dungeon,
        4 => DutyKind.Trial,
        5 or 28 or 37 => c.ContentMemberType.ValueNullable?.PartyCount > 1 ? DutyKind.AllianceRaid : DutyKind.Raid,
        NoviceType => DutyKind.Novice,
        VariantType => DutyKind.Variant,
        40 => DutyKind.Crucible,
        _ => DutyKind.Other,
    };

    /// <summary>The Minstrel's Ballads are extreme trials without saying so.</summary>
    public static Difficulty DifficultyOf(uint contentType, string name)
    {
        bool Has(string t) => name.Contains(t, System.StringComparison.OrdinalIgnoreCase);
        return contentType == 28 || Has("(Ultimate)") ? Difficulty.Ultimate : Has("(Unreal)") ? Difficulty.Unreal : Has("(Savage)") ? Difficulty.Savage
            : Has("(Extreme)") || Has("Minstrel's Ballad") ? Difficulty.Extreme : Has("(Hard)") ? Difficulty.Hard : Difficulty.Normal;
    }

    public static string Label(DutyKind k) => k switch
    {
        DutyKind.Dungeon => "Dungeons", DutyKind.Trial => "Trials", DutyKind.Raid => "Raids", DutyKind.AllianceRaid => "Alliance raids",
        DutyKind.Variant => "Variant dungeons", DutyKind.Novice => "Hall of the Novice", DutyKind.Crucible => "Crucible", _ => "Other",
    };

    /// <summary>Whether you could go in this way right now, not just some way.</summary>
    public bool CanEnter(DutyInfo d, EntryMode way)
    {
        if (!d.Ways.Contains(way) || !FitOf(d).Ok) return false;
        if (FitOf(d).Mode == way) return true;
        int level = Services.PlayerState.Level;
        if (way == EntryMode.Unsynced) return level >= d.Level + SoloLevels || Game.Party.Size > 1;
        if (Services.PlayerState.ClassJob.ValueNullable?.IsLimitedJob == true) return false;
        int gear = Game.Inventory.EquippedItemLevel();
        return way == EntryMode.Squadron ? level >= d.SquadronLevel && gear >= d.SquadronItemLevel : gear >= d.ItemLevel;
    }

    /// <summary>Most exercises are for one role. The first, the last and the ones about markers are for everyone.</summary>
    public static bool ExerciseFits(DutyInfo d) => d.Exercise switch
    {
        >= 2 and <= 7 => PathRules.InRole("Tanks"),
        >= 8 and <= 12 => PathRules.InRole("DPS"),
        >= 13 and <= 15 => PathRules.InRole("Healers"),
        _ => true,
    };

    private static IEnumerable<EntryMode> WaysInto(DutyInfo d)
    {
        if (d.DutySupport) yield return EntryMode.DutySupport;
        if (d.Trust) yield return EntryMode.Trust;
        if (d.SquadronLevel > 0) yield return EntryMode.Squadron;
        if (d.AllowsUnsynced) yield return EntryMode.Unsynced;
        if (d.InDutyFinder) yield return EntryMode.DutyFinder;
        if (d.Variant) yield return EntryMode.Variant;
        if (d.Exercise is >= 1 and <= 19) yield return EntryMode.Novice;
        if (d.Kind == DutyKind.Crucible && Crucible.Board(d.Id) > 0) yield return EntryMode.Crucible;
    }

    public static string Label(EntryMode m) => m switch { EntryMode.DutySupport => "Duty Support", EntryMode.DutyFinder => "Duty Finder", EntryMode.Novice => "Hall of the Novice", _ => m.ToString() };

    /// <summary>The way in to start with when you pick a duty: what works now, or the first one it has.</summary>
    public EntryMode WayFor(DutyInfo d) => FitOf(d).Mode ?? d.Ways.FirstOrDefault();

    public DutyInfo? Find(uint id) => Duties.Find(d => d.Id == id);
    public DutyInfo? Selected => Find(cfg.SelectedDuty);

    /// <summary>The dungeon that levels your current job quickest: the most EXP an hour, with your own run times.</summary>
    /// <param name="not">Dungeons to pass over, because no Trust party can be made for them.</param>
    public DutyInfo? ForLeveling(IReadOnlyCollection<RunRecord> history, HashSet<uint>? not = null)
    {
        var options = LevelingOptions().Where(d => not?.Contains(d.Id) != true).ToList();
        bool skipping = Game.Ipc.SkipsCutscenes;
        bool first = PraetoriumFirst(skipping);
        var best = LevelPick.Best(options.Select(d => new LevelOption(d.Id, d.Exp, d.Level, d.ItemLevel, Loot.Estimate.LevelSeconds(history, d, skipping),
            first && d.Territory == PathRules.Praetorium)).ToList());
        return best == null ? null : options.Find(d => d.Id == best.Id);
    }

    /// <summary>
    /// With its cutscenes skipped, The Praetorium is the quickest leveling from 50 to 62, so until you've run it that way
    /// it's picked first. After that your own time decides, like for any dungeon.
    /// </summary>
    public static bool PraetoriumFirst(bool skipping) => skipping && Services.PlayerState.Level is >= 50 and <= 62;

    /// <summary>Every dungeon your current job could level in.</summary>
    public IEnumerable<DutyInfo> LevelingOptions() =>
        Duties.Where(d => d.Kind == DutyKind.Dungeon && d.Players == 4 && d.Exp > 0 && FitOf(d).Mode == EntryMode.DutySupport && RouteFor(d) is { File.Missing.Count: 0 });

    /// <summary>Not always the highest: Mt. Gulg (79) gives more than Amaurot (80). With the same EXP, the one with the lowest gear requirement.</summary>
    public static DutyInfo? MostExp(IEnumerable<DutyInfo> duties) => duties
        .Where(d => d.Kind == DutyKind.Dungeon && d.Players == 4)
        .OrderByDescending(d => d.Exp).ThenByDescending(d => d.Level).ThenBy(d => d.ItemLevel).FirstOrDefault();

    public EntryMode LevelingWay(DutyInfo d) => cfg.LevelWithTrust && d.Trust ? EntryMode.Trust : EntryMode.DutySupport;

    // ---------------- your own routes ----------------

    /// <summary>With the settings, so updating or removing the plugin doesn't touch them.</summary>
    public static string OwnFolder => Path.Combine(Services.PluginInterface.GetPluginConfigDirectory(), "Routes");
    public List<PathFile> Own { get; private set; } = [];

    /// <summary>Takes in a route that was just made or changed.</summary>
    public void Put(PathFile p)
    {
        Take(p.FileName);
        Own.Add(p);
        if (Duties.Find(d => d.Territory == p.Territory) is { } d) d.Paths.Add(p);   // duties in the same place share this list
        else Load();
    }

    private void Take(string file)
    {
        Own.RemoveAll(p => p.FileName == file);
        foreach (var d in Duties) d.Paths.RemoveAll(p => p.Own && p.FileName == file);
    }

    public void Remove(string file)
    {
        Take(file);
        foreach (var k in cfg.Routes.Where(r => r.Value.StartsWith("own|" + file)).Select(r => r.Key).ToList()) cfg.Routes.Remove(k);
        cfg.Save();
    }

    public void Renamed(string from, string to, PathFile now)
    {
        Take(from);
        Put(now);
        foreach (var (k, v) in cfg.Routes.ToList()) if (v.StartsWith("own|" + from)) cfg.Routes[k] = "own|" + to + v[("own|" + from).Length..];
        cfg.Save();
    }

    /// <summary>The name of the duty in a territory, also without a route. Empty when it isn't a duty.</summary>
    public static string NameOf(uint territory) =>
        Services.Data.GetExcelSheet<TerritoryType>().GetRowOrDefault(territory)?.ContentFinderCondition.ValueNullable?.Name.ExtractText() is { Length: > 0 } n ? Title(n) : "";

    // ---------------- routes ----------------

    /// <summary>The ways to run a duty on a tank or on any other job. Most have one; some add wall-to-wall.</summary>
    public static List<RouteOption> Options(DutyInfo d, bool tank)
    {
        var res = new List<RouteOption>();
        var mine = d.Paths.Where(p => !p.Own).Where(p => tank ? !p.ForOthers : !p.ForTanks).ToList();
        bool several = mine.Count(p => !p.WallToWall && !p.ForOthers) > 1;   // variant dungeons: one file per ending
        foreach (var p in mine.Where(p => !p.WallToWall).OrderBy(p => p.ForOthers))
            res.Add(new RouteOption(p, false, several ? p.Label : p.ForOthers ? "Normal pulls, route for non-tanks" : "Normal pulls"));
        foreach (var p in mine.Where(p => p.WallToWall).OrderByDescending(p => p.ForTanks || p.ForOthers))
            res.Add(new RouteOption(p, true, p.ForTanks ? "Wall-to-wall, route for tanks" : p.ForOthers ? "Wall-to-wall, route for non-tanks" : "Wall-to-wall, route for any job"));
        // Extra steps in a normal route are meant for tanks.
        if (tank)
            foreach (var p in mine.Where(p => !p.WallToWall && p.HasWallToWallSteps))
                res.Add(new RouteOption(p, true, several ? p.Label + ", wall-to-wall" : "Wall-to-wall"));
        foreach (var p in d.Paths.Where(p => p.Own))
        {
            res.Add(new RouteOption(p, false, "Mine: " + p.Label));
            if (p.HasWallToWallSteps) res.Add(new RouteOption(p, true, "Mine: " + p.Label + ", wall-to-wall"));
        }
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
        if (d.Kind == DutyKind.Crucible && job.RowId != Crucible.Beastmaster) return No("Beastmaster only", "Switch to Beastmaster for this.");
        int level = Services.PlayerState.Level;
        if (level < d.Level) return No($"Needs level {d.Level}", $"Your current job is level {level}; this needs {d.Level}.");
        var routes = Options(d, OnTank);
        if (routes.Count == 0) return No("No route yet", "There's no route for your current job.");
        if (routes.TrueForAll(o => o.File.Missing.Count > 0))
            return No("No route yet", "The routes for your current job need steps AetherDuty can't do yet: " + string.Join(", ", routes.SelectMany(o => o.File.Missing).Distinct()));

        if (d.Exercise != 0)
            return job.IsLimitedJob ? No("Not on this job", "Limited jobs can't enter it.")
                : ExerciseFits(d) ? new Fit(EntryMode.Novice, "", "") : No("For another role", "This exercise is for " + (d.Exercise < 8 ? "tanks." : d.Exercise < 13 ? "damage dealers." : "healers."));
        if (d.Ways.Count == 0) return No("Not supported yet", "AetherDuty can't enter this kind of duty yet.");

        // Limited jobs can only go in unsynced.
        bool support = d.DutySupport && !job.IsLimitedJob, geared = itemLevel >= d.ItemLevel;
        if (d.Kind == DutyKind.Crucible && geared) return new Fit(EntryMode.Crucible, "", "");
        if (d.Kind == DutyKind.Crucible) return No($"Needs item level {d.ItemLevel}", $"Your gear averages item level {itemLevel}; this needs {d.ItemLevel}.");
        if (support && geared) return new Fit(EntryMode.DutySupport, "", "");
        if (d.AllowsUnsynced && level >= d.Level + SoloLevels) return new Fit(EntryMode.Unsynced, "", "");
        if (d.Variant && !job.IsLimitedJob && geared) return new Fit(EntryMode.Variant, "", "");
        if (d.InDutyFinder && !job.IsLimitedJob && geared) return new Fit(EntryMode.DutyFinder, "", "");
        if (!job.IsLimitedJob) return No($"Needs item level {d.ItemLevel}", $"Your gear averages item level {itemLevel}; this needs {d.ItemLevel}.");
        return d.AllowsUnsynced
            ? No("Too hard alone", $"Limited jobs have to go in unsynced, which is only realistic from about level {d.Level + SoloLevels}.")
            : No("Not on this job", "Limited jobs can't enter it.");
    }

    // The exercises have no unlock of their own; the game refuses when the hall isn't open to you yet.
    public static bool Unlocked(DutyInfo d) => d.Exercise != 0 || d.Instance != 0 && UIState.IsInstanceContentUnlocked(d.Instance);

    private static string Title(string s) => char.ToUpperInvariant(s[0]) + s[1..];
}
