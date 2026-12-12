using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using AetherDuty.Game;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Excel.Sheets;

namespace AetherDuty.Duty;

/// <summary>Where EXP comes from. The names are saved with the history.</summary>
public enum ExpKind { Base, Armoury, Rested, Gear, Food, Battle, Mentor, Road, Other }

/// <summary>A bonus that's active.</summary>
/// <param name="Listed">The percent the game gives for it.</param>
/// <param name="Boss">Percent of a boss's EXP that it adds in the end, with what makes it count for more.</param>
/// <param name="Finish">Percent of the EXP for finishing that it adds. Most add nothing there.</param>
public sealed record ExpBonus(ExpKind Kind, string Name, int Listed, double Boss, double Finish = 0);

/// <summary>
/// The EXP bonuses you have right now. What each one counts for and how they stack is from the community wiki; the numbers for
/// food, gear and statuses are from the game's data.
/// </summary>
public static class ExpBonuses
{
    private const uint WellFed = 48, HeatOfBattle = 365, MentorParty = 1050, BattleManual = 1080, PreferredWorld = 1411;
    private const int ExpParam = 52, CappedSet = 6;

    public static string Label(ExpKind k) => k switch
    {
        ExpKind.Base => "Without bonuses", ExpKind.Armoury => "Armoury Bonus", ExpKind.Rested => "Rested EXP", ExpKind.Gear => "EXP gear", ExpKind.Food => "Food",
        ExpKind.Battle => "Free Company or manual", ExpKind.Mentor => "Mentor party", ExpKind.Road => "Preferred world", _ => "Other bonuses",
    };

    // ---------------- how they add up ----------------

    /// <summary>
    /// Food, gear and rested EXP are added up. The Free Company's action and the manual count on top of the Armoury Bonus.
    /// A preferred world doubles all of them and adds 100% of its own, also for finishing.
    /// </summary>
    public static List<ExpBonus> Stack(int armoury, (string Name, int Percent)? battle, IEnumerable<(string Name, int Percent)> gear, int food, bool rested, bool mentor, bool road)
    {
        int times = road ? 2 : 1;
        var res = new List<ExpBonus>();
        if (armoury > 0) res.Add(new(ExpKind.Armoury, Label(ExpKind.Armoury), armoury, armoury * times));
        if (rested) res.Add(new(ExpKind.Rested, Label(ExpKind.Rested), 50, 50 * times));
        foreach (var (name, percent) in gear) res.Add(new(ExpKind.Gear, name, percent, percent * times));
        if (food > 0) res.Add(new(ExpKind.Food, Label(ExpKind.Food), food, food * times));
        if (battle is { } b) res.Add(new(ExpKind.Battle, b.Name, b.Percent, b.Percent * (100 + armoury) / 100.0 * times));
        if (mentor) res.Add(new(ExpKind.Mentor, Label(ExpKind.Mentor), 50, 50 * times, 50 * times));
        if (road) res.Add(new(ExpKind.Road, Label(ExpKind.Road), 100, 100, 100));
        return res;
    }

    /// <summary>For jobs below your highest one.</summary>
    public static int Armoury(int level, int highest) => level >= highest ? 0 : level < 90 ? 100 : 50;

    /// <summary>The action has one status for all three grades. Which number tells them apart isn't documented, so each sensible one is understood.</summary>
    public static int HeatPercent(int param) => param switch { 10 or 2 or 31 => 10, 15 or 3 or 61 => 15, _ => 5 };

    /// <summary>What a run gives, by where it comes from.</summary>
    /// <param name="pool">Rested EXP that's left; its bonus ends when that's used up.</param>
    public static Dictionary<ExpKind, double> Run(long boss, long finish, IReadOnlyCollection<ExpBonus> bonuses, double pool)
    {
        var res = new Dictionary<ExpKind, double> { [ExpKind.Base] = boss + finish };
        double all = boss * (1 + bonuses.Sum(b => b.Boss) / 100);
        double share = all <= 0 ? 0 : Math.Clamp(pool / all, 0, 1);
        foreach (var b in bonuses)
            res[b.Kind] = res.GetValueOrDefault(b.Kind) + boss * b.Boss / 100 * (b.Kind == ExpKind.Rested ? share : 1) + finish * b.Finish / 100;
        return res;
    }

    /// <summary>How a run's EXP comes about, a line for each part.</summary>
    public static string Explain(long boss, long finish, IReadOnlyCollection<ExpBonus> bonuses, double pool)
    {
        var run = Run(boss, finish, bonuses, pool);
        bool road = bonuses.Any(b => b.Kind == ExpKind.Road), armoury = bonuses.Any(b => b.Kind == ExpKind.Armoury);
        var lines = new List<string> { $"Bosses: {Experience.Short(boss)}", $"Finishing: {Experience.Short(finish)}" };
        foreach (var b in bonuses)
        {
            double amount = b.Kind == ExpKind.Rested ? run[ExpKind.Rested] : boss * b.Boss / 100 + finish * b.Finish / 100;
            var of = b.Finish > 0 ? "everything" : b.Kind == ExpKind.Battle && armoury ? "the boss EXP with the Armoury Bonus" : "the boss EXP";
            lines.Add($"{b.Name}: +{Experience.Short((long)amount)}, {b.Listed}% of {of}" + (road && b.Kind != ExpKind.Road ? ", doubled by your world" : "") + (b.Kind == ExpKind.Rested && amount < boss * b.Boss / 100 - 1 ? ", until it runs out" : ""));
        }
        lines.Add($"Together: {Experience.Short((long)run.Values.Sum())}");
        return string.Join("\n", lines);
    }

    /// <summary>Runs until this much EXP is there. Rested EXP runs out along the way, so later runs give less.</summary>
    /// <param name="factor">How your own runs compare with the game's data.</param>
    public static int Runs(double need, long boss, long finish, IReadOnlyCollection<ExpBonus> bonuses, double pool, double factor = 1)
    {
        if (boss + finish <= 0 || factor <= 0) return 0;
        int n = 0;
        while (need > 0 && n < 9999)
        {
            var run = Run(boss, finish, bonuses, pool);
            need -= run.Values.Sum() * factor;
            pool = Math.Max(0, pool - boss * (1 + bonuses.Sum(b => b.Boss) / 100));
            n++;
        }
        return n;
    }

    // ---------------- what's active ----------------

    /// <summary>How much more EXP gets the rested bonus.</summary>
    public static unsafe long RestedPool => AgentHUD.Instance() is var hud && hud != null ? hud->ExpRestedExperience : 0;

    public static List<ExpBonus> Active()
    {
        var p = Services.PlayerState;
        if (Services.ObjectTable.LocalPlayer is not { } me || !p.IsLoaded) return [];
        int level = p.Level, food = 0;
        bool mentor = false, road = false;
        (string, int)? battle = null;
        foreach (var s in me.StatusList)
        {
            switch (s.StatusId)
            {
                // High quality meals are 10,000 further on.
                case WellFed: food = Services.Data.GetExcelSheet<ItemFood>().GetRowOrDefault((uint)(s.Param % 10_000))?.EXPBonusPercent ?? 3; break;
                // Both at once count as the better one.
                case HeatOfBattle: if (battle is not (_, 15)) battle = (NameOf(s.StatusId), HeatPercent(s.Param)); break;
                case BattleManual: battle = (NameOf(s.StatusId), 15); break;
                case MentorParty: mentor = level < 90; break;
                case PreferredWorld: road = level < (s.Param is > 0 and <= 100 ? s.Param : 90); break;
            }
        }
        int highest = Services.Data.GetExcelSheet<ClassJob>().Where(j => j.RowId != 0 && j.DohDolJobIndex < 0 && !j.IsLimitedJob).Max(j => (int)p.GetClassJobLevel(j));
        return Stack(Armoury(level, highest), battle, Gear(level, Inventory.Read([InventoryType.EquippedItems]).Select(i => i.ItemId % 1_000_000)), food, RestedPool > 0, mentor, road);
    }

    /// <summary>For the log: how the game marks the statuses, to check the numbers against.</summary>
    public static string Marks() => string.Join(", ", Services.ObjectTable.LocalPlayer?.StatusList.Where(s => s.StatusId is WellFed or HeatOfBattle or BattleManual or MentorParty or PreferredWorld).Select(s => $"{s.StatusId}:{s.Param}") ?? []);

    private static string NameOf(uint status) => Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Status>().GetRowOrDefault(status)?.Name.ExtractText() ?? "";

    // ---------------- gear ----------------

    private sealed record Worn(int Percent, int UpTo);
    private static readonly Dictionary<uint, Worn?> Single = new();
    private static readonly Dictionary<uint, int> SetSize = new();

    /// <summary>Earrings, rings and hats that say so in their description, and whole sets that do.</summary>
    public static List<(string Name, int Percent)> Gear(int level, IEnumerable<uint> worn)
    {
        var items = Services.Data.GetExcelSheet<Item>();
        var rows = worn.Where(i => i != 0).Select(i => items.GetRowOrDefault(i)).OfType<Item>().ToList();
        var res = new List<(string, int)>();
        foreach (var i in rows)
            if (One(i.RowId) is { } w && level <= w.UpTo) res.Add((i.Name.ExtractText(), w.Percent));
        foreach (var set in rows.Where(i => i.ItemSeries.RowId != 0 && i.ItemSpecialBonus.RowId == CappedSet).GroupBy(i => i.ItemSeries.RowId))
        {
            int percent = 0;
            foreach (var i in set)
                for (int n = 0; n < i.BaseParamSpecial.Count; n++)
                    if (i.BaseParamSpecial[n].RowId == ExpParam && level <= i.ItemSpecialBonusParam) percent += i.BaseParamValueSpecial[n];
            if (percent == 0) continue;
            if (!SetSize.TryGetValue(set.Key, out int size)) SetSize[set.Key] = size = items.Where(i => i.ItemSeries.RowId == set.Key).Select(i => i.EquipSlotCategory.RowId).Distinct().Count();
            if (set.Select(i => i.EquipSlotCategory.RowId).Distinct().Count() >= size) res.Add((set.First().ItemSeries.ValueNullable?.Name.ExtractText() ?? Label(ExpKind.Gear), percent));
        }
        return res;
    }

    /// <summary>Read from the English description, whatever language the game is in, so new ones are known right away.</summary>
    private static Worn? One(uint id)
    {
        if (Single.TryGetValue(id, out var known)) return known;
        var text = Services.Data.GetExcelSheet<Item>(Dalamud.Game.ClientLanguage.English).GetRowOrDefault(id)?.Description.ExtractText() ?? "";
        var m = Regex.Match(text, @"Increases EXP earned (?:by (\d+)%|from battle).*?when level (\d+) (?:and|or) below", RegexOptions.Singleline);
        // The old hats don't say how much.
        return Single[id] = m.Success ? new Worn(m.Groups[1].Success ? int.Parse(m.Groups[1].Value) : 20, int.Parse(m.Groups[2].Value)) : null;
    }
}

/// <summary>Adds up the EXP the game reports during a run. Each report has its amount and how many percent of it are bonuses.</summary>
public sealed class ExpMeter
{
    /// <summary>"You gain 1,234 (+103%) experience points." In a duty and outside, with the amount second and the percent third.</summary>
    public static bool IsGain(uint message) => message is 588 or 7300;

    private readonly List<(long Amount, int Percent, List<ExpBonus> Active)> gains = [];

    private int counted;                                                 // how many there were the last time the bonuses were added up

    public int Count => gains.Count;

    /// <summary>The bonuses once everything is in. When no more was reported, what came in since is without bonuses.</summary>
    public Dictionary<ExpKind, long>? After(long earnedThen, Dictionary<ExpKind, long>? then, long earned) =>
        earned == earnedThen || gains.Count == counted ? then : Bonuses(earned);
    public void Add(long amount, int percent, List<ExpBonus> active) { if (amount > 0) gains.Add((amount, Math.Max(0, percent), active)); }

    /// <summary>The bonuses in what was earned, by where they came from, or null when the game reported nothing.</summary>
    /// <param name="earned">What the job's EXP went up by. It also shows whether the reported amounts have the bonuses in them.</param>
    public Dictionary<ExpKind, long>? Bonuses(long earned)
    {
        counted = gains.Count;
        if (gains.Count == 0 || earned <= 0) return null;
        double with = gains.Sum(g => (double)g.Amount), without = gains.Sum(g => g.Amount * (1 + g.Percent / 100.0));
        bool included = Math.Abs(earned - with) <= Math.Abs(earned - without);
        var res = new Dictionary<ExpKind, double>();
        foreach (var (amount, percent, active) in gains)
        {
            if (percent == 0) continue;
            double start = included ? amount / (1 + percent / 100.0) : amount;
            // A boss or finishing: whichever the percent fits better.
            double boss = active.Sum(b => b.Boss), finish = active.Sum(b => b.Finish);
            bool end = Math.Abs(percent - finish) < Math.Abs(percent - boss);
            double known = end ? finish : boss, total = percent - known > 1 ? percent : known;
            foreach (var b in active)
                if ((end ? b.Finish : b.Boss) is > 0 and var part) res[b.Kind] = res.GetValueOrDefault(b.Kind) + start * percent / 100 * part / total;
            if (percent - known > 1) res[ExpKind.Other] = res.GetValueOrDefault(ExpKind.Other) + start * (percent - known) / 100;
        }
        return res.Where(r => r.Value >= 1).ToDictionary(r => r.Key, r => (long)r.Value);
    }
}
