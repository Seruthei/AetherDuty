using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using AetherDuty.Game;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using ECommons.UIHelpers.AtkReaderImplementations;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using Lumina.Excel;

namespace AetherDuty.Duty;

/// <summary>
/// What's worth having on a Crucible board, and when to use it. Gear and feed are judged by what the game says they do.
/// </summary>
internal sealed partial class CrucibleItems(Configuration cfg)
{
    public enum Kind { None, Gear, Item, Feed }

    private const int Slots = CrucibleGame.Slots, Spare = 2;
    /// <summary>Revives a familiar, on the board only.</summary>
    public const uint Horn = 96;

    // ---------------- what things are ----------------

    /// <summary>How much of your health each potion or ash restores, in percent.</summary>
    private static readonly Dictionary<uint, int> Heals = new() { [76] = 10, [77] = 23, [78] = 36, [79] = 50, [80] = 10, [81] = 25, [82] = 40 };
    /// <summary>They last until needed, so one is enough. With the status they give.</summary>
    private static readonly (uint Item, uint Status)[] Lifelines = [(138, 4870), (99, 4846), (98, 4846)];
    /// <summary>More loot and more tokens from the fight they're used in.</summary>
    private static readonly (uint Item, uint Status)[] Bonuses = [(101, 4856), (100, 4855)];
    /// <summary>They hit everything around your target. The Fang of Wind isn't here: it throws enemies out of reach.</summary>
    private static readonly uint[] Bombs = [139, 128, 131, 129, 130, 132, 134];
    /// <summary>They only help, for a while. The feral potions stun, blind or petrify you too, so they're left alone.</summary>
    private static readonly uint[] Boosts = [140, 102, 137, 112, 114, 135, 103, 104, 108];

    private static readonly string[] Kin = ["", "beastkin", "vilekin", "cloudkin", "seedkin", "wavekin", "scalekin", "soulkin", "ashkin"];

    /// <summary>What a percent of each is worth, next to a percent of damage.</summary>
    private static readonly Dictionary<string, float> Weights = new()
    {
        ["Damage Dealt"] = 1, ["Physical Damage Dealt"] = 0.7f, ["Magic Damage Dealt"] = 0.4f, ["Aetheric Burst Potency"] = 0.3f,
        ["Critical Hit Rate"] = 0.5f, ["Critical Hit Power"] = 0.15f, ["Haste"] = 1, ["Slow"] = -1, ["Rapid Recast"] = 0.4f, ["TP Accumulation"] = 0.3f,
        ["Maximum HP"] = 0.5f, ["Damage Taken"] = -1.2f, ["Physical Vulnerability"] = -0.7f, ["Magic Vulnerability"] = -0.6f, ["Evasion"] = 0.7f,
        ["Block Strength"] = 0.05f, ["Movement Speed"] = 0.1f, ["Loot Drop Rate"] = 0.1f, ["Territory Tokens Earned"] = 0.3f,
    };

    [GeneratedRegex(@"^(?<what>[A-Za-z ]+) (?<much>[+-]\d+)%?$")]
    private static partial Regex Change();

    private static readonly Dictionary<uint, float> worth = new();

    private static ExcelSheet<RawRow> Sheet(bool english) => Services.Data.GetExcelSheet<RawRow>(english ? Dalamud.Game.ClientLanguage.English : null, "XBMItem");
    private static string Read(RawRow? row, int column) => row?.ReadStringColumn(column).ExtractText() ?? "";
    /// <summary>In English whatever the game's language is, because this is read, not shown.</summary>
    private static string Describe(uint item) => Read(Sheet(true).GetRowOrDefault(item), 12);

    public static string Name(uint item) => Read(Sheet(false).GetRowOrDefault(item), 11) is { Length: > 0 } n ? n : $"item {item}";
    public static Kind KindOf(uint item) => Sheet(true).GetRowOrDefault(item) is { } row ? (Kind)Convert.ToInt32(row.ReadColumn(0)) : Kind.None;
    public static int Heal(uint item) => Heals.GetValueOrDefault(item);

    private static List<(uint Id, string Name, Kind Kind)>? everything;
    /// <summary>Everything a board can give you.</summary>
    public static List<(uint Id, string Name, Kind Kind)> Everything => everything ??= Sheet(false).Where(r => r.RowId > 0 && Read(r, 11).Length > 0).Select(r => (r.RowId, Name(r.RowId), KindOf(r.RowId))).Where(i => i.Item3 != Kind.None).ToList();
    /// <summary>What the game says about it, in the game's language.</summary>
    public static string About(uint item) => Read(Sheet(false).GetRowOrDefault(item), 12);
    public static uint Icon(uint item) => Sheet(true).GetRowOrDefault(item) is { } row ? Convert.ToUInt32(row.ReadColumn(1)) : 0;

    /// <summary>Whether a familiar can eat it. The game knows each familiar by its number in the bestiary.</summary>
    public static bool Suits(uint feed, uint familiar)
    {
        if (Services.Data.GetExcelSheet<RawRow>(null, "XBMPet").GetRowOrDefault(familiar) is not { } pet) return true;
        int kin = Convert.ToInt32(pet.ReadColumn(1));
        return kin <= 0 || kin >= Kin.Length || Describe(feed).Contains(Kin[kin], StringComparison.Ordinal);
    }

    /// <summary>How good gear or feed is, roughly in percent of damage. Below 0 does more harm than good.</summary>
    public static float Worth(uint item)
    {
        if (!worth.TryGetValue(item, out float w)) worth[item] = w = Judge(Describe(item));
        return w;
    }

    public static float Judge(string description)
    {
        float sum = 0;
        foreach (var line in description.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (Change().Match(line) is { Success: true } m)
            {
                var what = m.Groups["what"].Value;
                sum += what.EndsWith("Resistance", StringComparison.Ordinal) ? 1 : Weights.GetValueOrDefault(what) * int.Parse(m.Groups["much"].Value, CultureInfo.InvariantCulture);
            }
            // These always happen, unlike the ones with a chance further down.
            else if ((line.StartsWith("Inflicts", StringComparison.Ordinal) || line.StartsWith("Additional Effect: Inflicts", StringComparison.Ordinal)) && line.Contains("on self", StringComparison.Ordinal)) sum -= 25;
            // What an effect mentioned above does, not something on top.
            else if (line.Contains("Effect:", StringComparison.Ordinal)) continue;
            else if (line.Contains("Doom on self", StringComparison.Ordinal)) sum -= 100;
            else if (line.Contains("on self", StringComparison.Ordinal)) sum -= 12;
            else if (line.StartsWith("Recovers", StringComparison.Ordinal) || line.StartsWith("Deals additional", StringComparison.Ordinal)) sum += 18;
            else if (line.StartsWith("Grants", StringComparison.Ordinal) || line.StartsWith("Deals", StringComparison.Ordinal) || line.StartsWith("Delivers", StringComparison.Ordinal)) sum += 8;
            else if (line.StartsWith("Revives", StringComparison.Ordinal)) sum += 10;
            else if (line.Contains("% chance", StringComparison.Ordinal) || line.StartsWith("Increases", StringComparison.Ordinal)) sum += 4;
        }
        return sum;
    }

    /// <summary>Only one axe that adds to auto-attacks works at a time.</summary>
    private static bool Axe(uint gear) => gear is >= 38 and <= 43;

    /// <summary>Whether there's room for it and it's any good. What you asked for is always good.</summary>
    public static bool Fits(uint item, List<uint> items, HashSet<uint> gear, CrucibleWishes wishes)
    {
        if (wishes.Never.Contains(item)) return false;
        bool good = wishes.First.Contains(item) || Worth(item) > 0;
        return KindOf(item) switch
        {
            Kind.Gear => gear.Count < Slots && !gear.Contains(item) && !(Axe(item) && gear.Any(Axe)) && good,
            Kind.Item => items.Count < Slots,
            Kind.Feed => good,
            _ => false,
        };
    }

    /// <summary>For choosing between treasures, which cost nothing.</summary>
    public static float Value(uint item, List<uint> items, CrucibleWishes wishes)
    {
        if (wishes.First.IndexOf(item) is >= 0 and var place) return 10_000 - place;
        if (KindOf(item) != Kind.Item) return KindOf(item) == Kind.Feed ? Worth(item) * 0.5f : Worth(item);
        if (Lifelines.Any(l => l.Item == item)) return items.Contains(item) ? 5 : 30;
        if (Heals.TryGetValue(item, out int h)) return items.Count(Heals.ContainsKey) < 3 ? h * 0.6f : h * 0.2f;
        return item == Horn ? 8 : Bombs.Contains(item) ? 10 : Boosts.Contains(item) ? 6 : 1;
    }

    public readonly record struct Offer(int Index, uint Item, int Price);

    /// <summary>
    /// What to buy next, or null when nothing is worth it: what you asked for, a potion, then gear, a horn if a familiar is down, something against
    /// being knocked out yourself, more potions, bombs, and feed.
    /// </summary>
    public static Offer? NextBuy(List<Offer> stock, int coins, List<uint> items, HashSet<uint> gear, Func<uint, bool> edible, bool fallen, CrucibleWishes wishes)
    {
        var can = stock.Where(o => o.Item != 0 && o.Price > 0 && o.Price <= coins && Fits(o.Item, items, gear, wishes)).ToList();
        // Some room stays free for rewards.
        bool room = items.Count < Slots - Spare;
        int heals = items.Count(Heals.ContainsKey);
        Offer? Best(Func<Offer, bool> which, Func<Offer, float> by) => can.Where(which).OrderByDescending(by).ThenBy(o => o.Price).Select(o => (Offer?)o).FirstOrDefault();
        Offer? Potion() => Best(o => Heals.ContainsKey(o.Item), o => Heal(o.Item));
        var asked = Best(o => wishes.First.Contains(o.Item) && KindOf(o.Item) switch { Kind.Item => room, Kind.Feed => edible(o.Item), _ => true }, o => -wishes.First.IndexOf(o.Item));
        if (asked != null || wishes.Only) return asked;
        return (room && heals == 0 ? Potion() : null)
            ?? Best(o => KindOf(o.Item) == Kind.Gear && Worth(o.Item) >= 8, o => Worth(o.Item))
            ?? (room && fallen && !items.Contains(Horn) ? Best(o => o.Item == Horn, _ => 0) : null)
            ?? (room && !items.Exists(i => Lifelines.Any(l => l.Item == i)) ? Best(o => Lifelines.Any(l => l.Item == o.Item), o => -Array.FindIndex(Lifelines, l => l.Item == o.Item)) : null)
            ?? (room && heals < 3 ? Potion() : null)
            ?? (room && items.Count(Bombs.Contains) < 2 ? Best(o => Bombs.Contains(o.Item), o => -Array.IndexOf(Bombs, o.Item)) : null)
            ?? Best(o => KindOf(o.Item) == Kind.Feed && Worth(o.Item) >= 10 && edible(o.Item), o => Worth(o.Item));
    }

    // ---------------- using them ----------------

    /// <param name="Seconds">How long the fight has been going, or -1 outside of one.</param>
    /// <param name="Enemies">How many a bomb would hit. 0 without a target.</param>
    public readonly record struct Moment(float Health, float Seconds, int Enemies);

    /// <summary>Which of the usable items to use now, or 0.</summary>
    /// <param name="spent">Already used in this fight, or didn't work.</param>
    public static uint Choose(Moment now, List<uint> usable, int held, HashSet<uint> spent, Func<uint, bool> status)
    {
        bool fighting = now.Seconds >= 0;
        if (now.Health < (fighting ? 0.45f : 0.5f))
        {
            // The smallest that's enough, or else the biggest.
            var heals = usable.Where(i => Heals.ContainsKey(i) && !spent.Contains(i)).OrderBy(Heal).ToList();
            if (heals.Count > 0) return heals.Find(i => now.Health * 100 + Heal(i) >= 70) is var enough and > 0 ? enough : heals[^1];
        }
        if (!fighting) return 0;
        bool Can(uint item) => usable.Contains(item) && !spent.Contains(item);
        foreach (var (item, gives) in Bonuses) if (Can(item) && !status(gives)) return item;
        // Short fights don't need more than that.
        bool serious = now.Seconds > 15 || now.Health < 0.5f;
        if (serious) foreach (var (item, gives) in Lifelines) if (Can(item) && !status(gives)) return item;
        if (now.Enemies >= 3 || now.Enemies > 0 && (now.Seconds > 30 || held >= Slots - 1)) foreach (var b in Bombs) if (Can(b)) return b;
        if (serious) foreach (var b in Boosts) if (Can(b)) return b;
        return 0;
    }

    private bool off;
    private readonly HashSet<uint> spent = [];
    private long since = -1, next;
    private (uint Item, int Count) last;

    /// <param name="team">As it last was in a window.</param>
    public void Tick(List<CrucibleBoard.Familiar> team)
    {
        if (off) return;
        try { Use(team); }
        catch (Exception ex)
        {
            off = true;                                                  // the board goes on without items
            RunLog.Add(ex, "Using a Crucible item failed");
        }
    }

    private unsafe void Use(List<CrucibleBoard.Familiar> team)
    {
        bool fighting = GameUi.InCombat;
        if (fighting != since >= 0)
        {
            since = fighting ? Pause.Now : -1;
            spent.Clear();
            last = default;
        }
        if (Pause.Now < next || GameUi.Dead || Services.Condition[ConditionFlag.Casting] || !fighting && GameUi.Occupied) return;
        if (Services.ObjectTable.LocalPlayer is not { MaxHp: > 0 } me || !GameUi.IsReady("XBMContentsMainHUD") || !CrucibleGame.CanUse) return;
        next = Pause.Now + 500;

        var hud = new ReaderXBMContentsMainHUD(GameUi.Get("XBMContentsMainHUD"));
        var slots = hud.ItemEntries.Take(Slots).ToList();
        var held = slots.Where(s => s.Id != 0).Select(s => s.Id).ToList();
        // It's still there, so it didn't work. Don't keep trying.
        if (last.Item != 0 && held.Count(i => i == last.Item) >= last.Count) spent.Add(last.Item);
        last = default;

        int near = Services.Targets.Target is IBattleNpc { IsDead: false, BattleNpcKind: BattleNpcSubKind.Combatant } t && Vector3.Distance(t.Position, me.Position) < 25
            ? Services.ObjectTable.Count(o => o is IBattleNpc { IsTargetable: true, IsDead: false, BattleNpcKind: BattleNpcSubKind.Combatant } && Vector3.Distance(o.Position, t.Position) < 12)
            : 0;
        float health = (float)me.CurrentHp / me.MaxHp;
        uint pick = Choose(new Moment(health, since < 0 ? -1 : (Pause.Now - since) / 1000f, near), slots.Where(s => s.Id != 0 && s.Available && !cfg.CrucibleUnwanted.Contains(s.Id)).Select(s => s.Id).ToList(),
            held.Count, spent, id => me.StatusList.Any(s => s.StatusId == id));
        if (pick == 0)
        {
            if (!fighting && held.Contains(Horn) && !spent.Contains(Horn) && !cfg.CrucibleUnwanted.Contains(Horn)) Revive(team, held);
            return;
        }
        // It's looked up again by the game's own list, so one that's gone or moved is never mistaken for another.
        if (!CrucibleGame.Use(pick)) { spent.Add(pick); return; }
        last = (pick, held.Count(i => i == pick));
        if (!Heals.ContainsKey(pick)) spent.Add(pick);
        next = Pause.Now + 2500;
        RunLog.Add($"Crucible: used {Name(pick)} at {health:P0} health", LogKind.Detail);
    }

    /// <summary>The game says who the horn would work on, which is only someone in the team who's down. The best one gets it.</summary>
    private void Revive(List<CrucibleBoard.Familiar> team, List<uint> held)
    {
        next = Pause.Now + 2000;
        var tiers = CrucibleTiers.Of(cfg);
        foreach (var (number, name) in Crucible.Everyone.OrderBy(e => tiers.Bench.Contains(e.Number)).ThenBy(e => tiers.Place(e.Number)).ThenByDescending(e => team.Find(f => f.Number == e.Number)?.Rank ?? 0))
        {
            if (!CrucibleGame.WouldWork(Horn, number)) continue;
            if (!CrucibleGame.Use(Horn, number)) return;
            last = (Horn, held.Count(i => i == Horn));
            next = Pause.Now + 3000;
            RunLog.Add($"Crucible: used {Name(Horn)} on {name}", LogKind.Detail);
            return;
        }
    }
}