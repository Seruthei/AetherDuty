using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using AetherDuty.Game;
using Dalamud.Game.ClientState.Conditions;
using ECommons.Automation;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using Lumina.Excel.Sheets;

namespace AetherDuty.Cleanup;

/// <summary>Getting ready for a run: gear, repairs, materia and food.</summary>
internal static class Upkeep
{
    private const uint HighQuality = 1_000_000, Meal = 46, WellFed = 48, MenderTalk = 720915;

    // Menders in the Grand Company cities: territory, object ID and where they stand.
    private static readonly Dictionary<byte, (uint Territory, uint Npc, Vector3 At)> Menders = new()
    {
        [1] = (128, 1003251, new(17.7f, 40.2f, 4.0f)),
        [2] = (132, 1000394, new(24.9f, -8.0f, 93.2f)),
        [3] = (130, 1004416, new(32.9f, 7.0f, -81.3f)),
    };

    /// <summary>Repairs, if it's time for them.</summary>
    public static async Task RepairIfWorn(Configuration cfg, Action<string> status, CancellationToken ct)
    {
        if (cfg.Repair == RepairMode.Off) return;
        await Wait.Must(() => GameUi.Ready && !GameUi.InCombat, 60_000, "Your character is busy", ct);
        if (LowestCondition() < cfg.RepairBelow || cfg.RepairEverything && WornSpares().Any(b => Percent(b) < cfg.RepairBelow)) await Repair(cfg, status, ct);
    }

    public static async Task ExtractIfReady(Configuration cfg, Action<string> status, CancellationToken ct)
    {
        if (!cfg.ExtractMateria) return;
        await Wait.Must(() => GameUi.Ready && !GameUi.InCombat, 60_000, "Your character is busy", ct);
        if (ReadyForMateria() > 0) await Extract(status, ct);
    }

    /// <summary>Food, potions and manuals. Last, so that their time isn't spent on anything else.</summary>
    public static async Task Supplies(Configuration cfg, Action<string> status, CancellationToken ct)
    {
        await Wait.Must(() => GameUi.Ready && !GameUi.InCombat, 60_000, "Your character is busy", ct);
        if (cfg.Food != 0 && MinutesFed() < cfg.FoodMinutes) await Eat(cfg.Food, status, ct);
        var have = Boosts();
        foreach (var gone in cfg.Boosts.Where(id => !have.Exists(b => b.Id == id) && Minutes(BoostStatus(id)) < 5))
            RunLog.Add($"You're out of {MealName(gone)}, carrying on without it", LogKind.Warning);
        foreach (var b in have.Where(b => cfg.Boosts.Contains(b.Id) && Minutes(BoostStatus(b.Id)) < 5).ToList())
        {
            if (Minutes(BoostStatus(b.Id)) >= 5) continue;               // only one medicine works at a time
            status($"Using {b.Name}");
            await Boost(b.Id, b.Name, ct);
            await Wait.For(() => GameUi.Ready, 5000, ct);
        }
    }

    private static List<(string Name, int Count)> low = [];
    private static long nextLow;

    /// <summary>The food and potions AetherDuty is set to use that are gone or nearly, fewest first. Looked up once a second.</summary>
    public static List<(string Name, int Count)> Low(Configuration cfg)
    {
        if (Environment.TickCount64 < nextLow) return low;
        nextLow = Environment.TickCount64 + 1000;
        if (!Services.PlayerState.IsLoaded) return low = [];
        // The bags can't be read while an area loads, which would look like everything is gone.
        if (Services.ObjectTable.LocalPlayer == null || GameUi.Loading) return low;
        var have = Boosts().Where(b => cfg.Boosts.Contains(b.Id)).ToDictionary(b => b.Id, b => b.Count);
        var used = cfg.Boosts.Select(id => (Name: MealName(id), Count: have.GetValueOrDefault(id)));
        if (cfg.Food != 0) used = used.Append((MealName(cfg.Food), Meals().FirstOrDefault(m => m.Id == cfg.Food).Count));
        return low = used.Where(s => s.Count <= cfg.SuppliesLow).OrderBy(s => s.Count).ThenBy(s => s.Name).ToList();
    }

    /// <summary>In a few words: "Out of Durability Draught", "Durability Draught: 2 left" or "3 supplies low".</summary>
    public static string LowText(List<(string Name, int Count)> low) =>
        low.Count == 0 ? "" : low.Count == 1 ? LowText(low[0]) : low.All(s => s.Count == 0) ? $"Out of {low.Count} supplies" : $"{low.Count} supplies low";

    public static string LowText((string Name, int Count) s) => s.Count == 0 ? $"Out of {s.Name}" : $"{s.Name}: {s.Count} left";

    /// <summary>Up to three tries, since the game can refuse for a moment, as right after changing gear. Never a second one once one is used up.</summary>
    private static async Task Boost(uint id, string name, CancellationToken ct)
    {
        int Left() => Boosts().FirstOrDefault(b => b.Id == id).Count;
        int had = Left();
        string why = "";
        for (int i = 0; i < 3; i++)
        {
            if (i > 0) await Wait.Ms(1500, ct);
            await Wait.For(() => GameUi.Ready, 5000, ct);
            // One used late, after the last try stopped waiting for it.
            if (Minutes(BoostStatus(id)) >= 5) return;
            if (Left() < had) break;
            why = Refusal(id);
            UseItem(id);
            // Refused: no use waiting long for it.
            if (await Wait.For(() => Minutes(BoostStatus(id)) >= 5, why.Length > 0 ? 1500 : 6000, ct)) return;
        }
        RunLog.Add(Left() < had ? $"Used {name}, but its effect didn't show up"
            : $"Couldn't use {name}: {(why.Length > 0 ? why : "the game gave no reason")}", LogKind.Warning);
    }

    /// <summary>Why the game won't let you use an item right now, in its own words. Empty when it would.</summary>
    private static unsafe string Refusal(uint id)
    {
        uint message = ActionManager.Instance()->GetActionStatus(ActionType.Item, id);
        if (message == 0) return "";
        string text = Services.Data.GetExcelSheet<LogMessage>().GetRowOrDefault(message)?.Text.ExtractText() ?? "";
        return text.Length > 0 ? $"{text} ({message})" : $"the game's reason {message}";
    }

    /// <summary>Why the chosen upkeep can't work, or null.</summary>
    public static unsafe string? Problem(Configuration cfg)
    {
        if (cfg.EquipBest && GearProblem(cfg) is { } gear) return gear;
        if (cfg.Repair != RepairMode.Mender) return null;
        if (cfg.Mender is { } m) return Services.ClientState.TerritoryType == m.Territory || Travel.CanReach(m.Territory) ? null : "There's no aetheryte to get to the mender you picked";
        if (!Menders.ContainsKey(PlayerState.Instance()->GrandCompany)) return "Repairs at a mender need a Grand Company, since AetherDuty uses the mender in its city";
        return Ipc.LifestreamInstalled ? null : "Repairs at a mender need the Lifestream plugin to get there";
    }

    // ---------------- gear ----------------

    /// <summary>Also called before anything is desynthesized or turned in, so an upgrade is worn (and safe) by then.</summary>
    public static async Task Equip(Configuration cfg, Action<string> status, CancellationToken ct)
    {
        await Wait.Must(() => GameUi.Ready && !GameUi.InCombat, 60_000, "Your character is busy", ct);
        status("Putting on your best gear");
        var wore = Wearing();
        if (cfg.GearFrom == GearSource.Stylist)
        {
            if (!Ipc.StylistEquip()) { RunLog.Add("Stylist couldn't be asked for gear", LogKind.Warning); return; }
            await Wait.For(() => Ipc.StylistBusy, 1000, ct);
            if (!await Wait.For(() => !Ipc.StylistBusy, 20_000, ct)) RunLog.Add("Stylist didn't finish in 20 seconds", LogKind.Warning);
            await Wait.Ms(500, ct);
        }
        else
        {
            if (cfg.GearFrom == GearSource.Gearsetter) await FromGearsetter(ct);
            else
            {
                if (!AskForBest()) return;
                await Wait.For(() => !Asking(), 5000, ct);
                await Wait.Ms(300, ct);
                PutOn();
                await Wait.Ms(1500, ct);
            }
            if (cfg.SaveGearset) Save();
            await Wait.Ms(300, ct);
        }
        if (cfg.TakenOff != TakenOffTo.AsTheGame) await MoveTakenOff(wore, cfg.TakenOff == TakenOffTo.Bags, ct);
    }

    /// <summary>What you're wearing, by equipment slot, without the soul crystal.</summary>
    private static Dictionary<int, uint> Wearing() =>
        Inventory.Read([InventoryType.EquippedItems]).Where(b => b.Slot != 13).ToDictionary(b => b.Slot, b => b.ItemId);

    /// <summary>The armoury chest's section for an equipment slot. Both ring slots share one.</summary>
    private static InventoryType? ArmouryFor(int slot) => slot switch
    {
        0 => InventoryType.ArmoryMainHand, 1 => InventoryType.ArmoryOffHand, 2 => InventoryType.ArmoryHead, 3 => InventoryType.ArmoryBody,
        4 => InventoryType.ArmoryHands, 6 => InventoryType.ArmoryLegs, 7 => InventoryType.ArmoryFeets, 8 => InventoryType.ArmoryEar,
        9 => InventoryType.ArmoryNeck, 10 => InventoryType.ArmoryWrist, 11 or 12 => InventoryType.ArmoryRings, _ => null,
    };

    /// <summary>
    /// What was taken off goes back where the new piece was: the armoury chest or the bags. This puts it all in one of them.
    /// The bags only get a piece no gear set uses, since cleanup can reach them.
    /// </summary>
    private static async Task MoveTakenOff(Dictionary<int, uint> wore, bool toBags, CancellationToken ct)
    {
        var now = Wearing();
        var off = wore.Where(w => !now.ContainsValue(w.Value)).ToList();
        if (off.Count == 0 || Inventory.GearsetItems() is not { } sets) return;
        string where = toBags ? "your bags" : "the armoury chest";
        foreach (var (slot, id) in off)
        {
            if (toBags && sets.Contains(id)) { RunLog.Add($"{Inventory.Name(id)} stays in the armoury chest: a gear set uses it", LogKind.Detail); continue; }
            var from = (toBags ? Inventory.InArmoury() : Inventory.InBags()).FirstOrDefault(b => b.ItemId == id);
            if (from.ItemId == 0) continue;   // already there
            var to = toBags ? Inventory.EmptyBagSlot() : ArmouryFor(slot) is { } a && Inventory.EmptySlot(a) is { } s ? (a, s) : null;
            if (to is not { } t) { RunLog.Add($"No room in {where} for {Inventory.Name(id)}", LogKind.Warning); continue; }
            await Wait.For(() => GameUi.Ready, 5000, ct);
            MoveTo(from, t.Bag, t.Slot);
            bool moved = await Wait.For(() => !Inventory.Holds(from), 3000, ct);
            RunLog.Add(moved ? $"Moved {Inventory.Name(id)} to {where}" : $"Couldn't move {Inventory.Name(id)} to {where}", moved ? LogKind.Detail : LogKind.Warning);
            await Wait.Ms(300, ct);
        }
    }

    private static unsafe void MoveTo(BagItem from, InventoryType bag, int slot) =>
        InventoryManager.Instance()->MoveItemSlot(from.Bag, (ushort)from.Slot, bag, (ushort)slot, true);

    public static string? GearProblem(Configuration cfg) => cfg.GearFrom switch
    {
        GearSource.Gearsetter when !Ipc.GearsetterInstalled => "Best gear from Gearsetter needs that plugin; pick another under Between runs",
        GearSource.Stylist when !Ipc.StylistInstalled => "Best gear from Stylist needs that plugin; pick another under Between runs",
        _ => null,
    };

    private static async Task FromGearsetter(CancellationToken ct)
    {
        if (CurrentSet() is not { } set) { RunLog.Add("Gearsetter needs a gear set for your job, so your gear stays as it is", LogKind.Warning); return; }
        if (Ipc.GearFor(set) is not { } all) { RunLog.Add("Gearsetter couldn't be asked for gear", LogKind.Warning); return; }
        foreach (var (item, bag, slot, to) in all)
        {
            // Without a place it's already worn, and only the gear set doesn't know yet.
            if (bag is not { } b || slot is not { } n || b == InventoryType.EquippedItems || !HasItem(b, n, item)) continue;
            await Wait.For(() => GameUi.Ready, 5000, ct);
            MoveOn(b, n, (int)to);
            bool on = await Wait.For(() => HasItem(InventoryType.EquippedItems, (int)to, item), 3000, ct);
            RunLog.Add(on ? $"Put on {Inventory.Name(item)}" : $"Couldn't put on {Inventory.Name(item)}", on ? LogKind.Detail : LogKind.Warning);
            await Wait.Ms(300, ct);
        }
    }

    private static unsafe bool HasItem(InventoryType bag, int slot, uint item)
    {
        var s = Inventory.Slot(bag, slot);
        return s != null && s->ItemId == item;
    }

    private static unsafe void MoveOn(InventoryType bag, int slot, int to) =>
        InventoryManager.Instance()->MoveItemSlot(bag, (ushort)slot, InventoryType.EquippedItems, (ushort)to, true);

    private static unsafe bool AskForBest() => RecommendEquipModule.Instance()->SetupForClassJob((byte)Services.PlayerState.ClassJob.RowId);
    private static unsafe bool Asking() => RecommendEquipModule.Instance()->IsUpdating;
    private static unsafe void PutOn() => RecommendEquipModule.Instance()->EquipRecommendedGear();

    /// <summary>The gear set you're using, if it's for the job you're on.</summary>
    private static unsafe byte? CurrentSet()
    {
        var m = RaptureGearsetModule.Instance();
        int i = m->CurrentGearsetIndex;
        return i >= 0 && m->IsValidGearset(i) && m->GetGearset(i)->ClassJob == Services.PlayerState.ClassJob.RowId ? (byte)i : null;
    }

    private static unsafe void Save()
    {
        if (CurrentSet() is { } i) RaptureGearsetModule.Instance()->UpdateGearset(i);
    }

    // ---------------- repairs ----------------

    private static unsafe IEnumerable<(int Condition, int Spiritbond)> Worn()
    {
        var res = new List<(int, int)>();
        var c = InventoryManager.Instance()->GetInventoryContainer(InventoryType.EquippedItems);
        if (c == null) return res;
        for (int i = 0; i < c->Size; i++)
        {
            var s = c->GetInventorySlot(i);
            if (s != null && s->ItemId != 0 && i != 13) res.Add((s->Condition, s->SpiritbondOrCollectability));   // 13 = soul crystal
        }
        return res;
    }

    /// <summary>How worn the worst piece is, in percent.</summary>
    public static int LowestCondition() => Worn().Select(w => w.Condition / 300).DefaultIfEmpty(100).Min();

    public static async Task Repair(Configuration cfg, Action<string> status, CancellationToken ct)
    {
        int before = LowestCondition();
        status($"Repairing your gear ({before}%)");
        if (cfg.Repair == RepairMode.Myself)
        {
            if (before < 100)
            {
                RepairWorn();
                await Wait.For(() => LowestCondition() > before, 8000, ct);
                await Wait.For(() => !Services.Condition[ConditionFlag.Occupied39], 10_000, ct);
            }
            if (cfg.RepairEverything) await RepairSpares(false, WornSpares(), status, ct);
        }
        else await VisitMender(cfg, status, ct);

        if (before >= 100 || LowestCondition() > before) return;
        var why = cfg.Repair == RepairMode.Myself ? "Couldn't repair your gear. Check that you have dark matter and a high enough crafter" : "The mender didn't repair your gear. Check that you have enough gil";
        if (before <= 5) throw new RunStopped(why);
        RunLog.Add(why, LogKind.Warning);
    }

    private static unsafe void RepairWorn() => RepairManager.Instance()->RepairEquipped(false);

    /// <summary>Gear in the bags and armoury chest that isn't at 100%.</summary>
    public static List<BagItem> WornSpares()
    {
        var sheet = Services.Data.GetExcelSheet<Item>();
        return [.. Inventory.InBags().Concat(Inventory.InArmoury())
            .Where(b => sheet.GetRowOrDefault(b.ItemId) is { } i && i.EquipSlotCategory.RowId != 0 && i.ItemUICategory.RowId != SoulCrystal && Condition(b) < Full)];
    }

    private const int Full = 30_000;
    private const uint SoulCrystal = 62;
    private static unsafe int Condition(BagItem b) => Inventory.Slot(b.Bag, b.Slot) is var s && s != null && s->ItemId == b.ItemId ? s->Condition : Full;
    private static int Percent(BagItem b) => Condition(b) / 300;

    /// <summary>Repairs the worn ones of these items yourself, e.g. right before they go in the armoire. Nothing when you don't repair yourself.</summary>
    public static async Task RepairBeforeStoring(Configuration cfg, Func<uint, bool> going, Action<string> status, CancellationToken ct)
    {
        if (cfg.Repair != RepairMode.Myself || !cfg.RepairEverything) return;
        // Only the bags: that's where storing takes it from.
        var worn = WornSpares().Where(b => Inventory.Bags.Contains(b.Bag) && going(b.ItemId)).ToList();
        if (worn.Count > 0) await RepairSpares(false, worn, status, ct);
    }

    /// <summary>One piece at a time. Each can need its own crafter level and dark matter, so one that won't is left and the rest go on.</summary>
    private static async Task RepairSpares(bool mender, List<BagItem> worn, Action<string> status, CancellationToken ct)
    {
        int done = 0, failed = 0;
        foreach (var b in worn)
        {
            int was = Condition(b);
            if (was >= Full) continue;
            status($"Repairing {Inventory.Name(b.ItemId)}");
            if (!mender) await Wait.For(() => GameUi.Ready, 5000, ct);
            RepairOne(b, mender);
            if (await Wait.For(() => { GameUi.YesNo(true); return Condition(b) > was; }, 3000, ct)) done++;
            else failed++;
            await Wait.For(() => !Services.Condition[ConditionFlag.Occupied39], 5000, ct);
            await Wait.Ms(mender ? 300 : 500, ct);
        }
        if (done > 0) RunLog.Add($"Repaired {done} piece{(done == 1 ? "" : "s")} of gear in your bags and armoury chest", LogKind.Detail);
        if (failed > 0) RunLog.Add($"Couldn't repair {failed} piece{(failed == 1 ? "" : "s")} in your bags and armoury chest" +
                                   (mender ? "" : ". Check that you have dark matter and a high enough crafter"), LogKind.Warning);
    }

    private static unsafe void RepairOne(BagItem b, bool mender) => RepairManager.Instance()->RepairItem(b.Bag, (ushort)b.Slot, mender);

    /// <summary>Whether an NPC repairs gear: the same menu entry as at the Grand Company's.</summary>
    public static bool IsMender(uint npc) => Services.Data.GetExcelSheet<ENpcBase>().GetRowOrDefault(npc) is { } b && b.ENpcData.Any(d => d.RowId == MenderTalk);

    private static async Task VisitMender(Configuration cfg, Action<string> status, CancellationToken ct)
    {
        (uint Territory, uint Npc, Vector3 At) m;
        if (cfg.Mender is { } mine)
        {
            m = (mine.Territory, mine.Id, mine.Position);
            status("Going to the mender");
            await Travel.ToSpot(mine, 3, "the mender you picked", ct);
        }
        else
        {
            if (!Menders.TryGetValue(Company(), out m)) return;
            status("Going to the mender");
            if (Services.ClientState.TerritoryType != m.Territory) await Travel.ToGrandCompany(ct);
            await Travel.WalkTo(m.At, 3, "Couldn't reach the mender", ct);
        }

        long nextTry = 0;
        await Wait.Must(() =>
        {
            if (GameUi.IsReady("Repair")) return true;
            if (Pause.Now < nextTry) return false;
            nextTry = Pause.Now + 800;
            if (GameUi.ClickTalk() || GameUi.SelectString(MenuText()) || GameUi.SelectIconString(MenuText())) return false;
            if (GameUi.Ready && GameUi.Find(m.Npc) is { } o) GameUi.Interact(o);
            return false;
        }, 20_000, "The mender's window didn't open", ct);
        int before = LowestCondition();
        await Wait.Ms(500, ct);
        if (before < 100)
        {
            RepairAll();
            await Wait.For(() => GameUi.YesNo(true), 3000, ct);
            await Wait.For(() => LowestCondition() > before, 8000, ct);
            await Wait.Ms(500, ct);
        }
        // The window's Repair All only covers the list it shows, which is what you're wearing.
        if (cfg.RepairEverything) await RepairSpares(true, WornSpares(), status, ct);
        GameUi.Close("Repair");
        await Wait.For(() => { GameUi.ClickTalk(); return GameUi.Ready; }, 10_000, ct);
    }

    private static unsafe byte Company() => PlayerState.Instance()->GrandCompany;
    private static unsafe void RepairAll() => new AddonMaster.Repair(GameUi.Get("Repair")).RepairAll();
    private static string MenuText() => Services.Data.GetExcelSheet<CustomTalk>().GetRowOrDefault(MenderTalk)?.MainOption.ExtractText() ?? "";

    // ---------------- materia ----------------

    public static int ReadyForMateria() => Worn().Count(w => w.Spiritbond >= 10_000);

    /// <summary>The same steps as AetherTweaks' Auto Materia Extraction: open the window, press the first ready item, confirm.</summary>
    public static async Task Extract(Action<string> status, CancellationToken ct)
    {
        status("Extracting materia");
        int tries = 0, left = ReadyForMateria();
        while (left > 0 && tries < 12 && Inventory.FreeSlots() > 0)
        {
            tries++;
            if (Services.Condition[ConditionFlag.Occupied39]) { await Wait.For(() => !Services.Condition[ConditionFlag.Occupied39], 8000, ct); continue; }
            if (GameUi.IsReady("MaterializeDialog")) { Fire("MaterializeDialog", 0); await Wait.For(() => ReadyForMateria() < left, 5000, ct); }
            else if (GameUi.IsReady("Materialize")) { Fire("Materialize", 2, 0); await Wait.For(() => GameUi.IsReady("MaterializeDialog"), 1500, ct); }
            else { GameUi.UseGeneralAction(14); await Wait.For(() => GameUi.IsReady("Materialize"), 2000, ct); await Wait.Ms(400, ct); }
            int now = ReadyForMateria();
            if (now < left) (left, tries) = (now, 0);
        }
        await Wait.For(() => !Services.Condition[ConditionFlag.Occupied39], 8000, ct);
        GameUi.Close("Materialize");
        await Wait.For(() => GameUi.Ready, 5000, ct);
    }

    private static unsafe void Fire(string window, params object[] values)
    {
        var a = GameUi.Get(window);
        if (a != null) Callback.Fire(a, true, values);
    }

    // ---------------- potions and manuals ----------------

    private const uint Medicated = 49, MedicineAction = 846;
    private static readonly Dictionary<uint, uint> Manuals = new()
        { [14945] = 1086, [14948] = 1080, [14949] = 1081, [14950] = 1082, [14951] = 1083, [14952] = 1084, [14953] = 1085 };

    private static uint BoostStatus(uint id) => Manuals.GetValueOrDefault(id % HighQuality, Medicated);

    /// <summary>Squadron manuals, and medicine that lasts for hours, such as spiritbond potions.</summary>
    public static bool IsBoost(uint id) => Manuals.ContainsKey(id) ||
        Services.Data.GetExcelSheet<Item>().GetRowOrDefault(id)?.ItemAction.ValueNullable is { } a && a.Action.RowId == MedicineAction && a.Data[0] == Medicated && a.Data[2] >= 3600;

    public static List<(uint Id, string Name, int Count)> Boosts() => Inventory.InBags().Where(b => b.Quantity > 0 && IsBoost(b.ItemId))
        .GroupBy(b => b.ItemId + (IsHq(b) ? HighQuality : 0)).Select(g => (g.Key, MealName(g.Key), g.Sum(b => b.Quantity))).OrderBy(m => m.Item2).ToList();

    private static float Minutes(uint effect)
    {
        var s = Services.ObjectTable.LocalPlayer?.StatusList.FirstOrDefault(s => s.StatusId == effect);
        // Effects without a time limit count as lasting.
        return s == null ? 0 : s.RemainingTime <= 0 ? 999 : s.RemainingTime / 60;
    }

    // ---------------- food ----------------

    /// <summary>Every meal in your bags, high quality separately.</summary>
    public static List<(uint Id, string Name, int Count)> Meals()
    {
        var sheet = Services.Data.GetExcelSheet<Item>();
        return Inventory.InBags().Where(b => sheet.GetRowOrDefault(b.ItemId)?.ItemUICategory.RowId == Meal)
            .GroupBy(b => b.ItemId + (IsHq(b) ? HighQuality : 0))
            .Select(g => (g.Key, MealName(g.Key), g.Sum(b => b.Quantity))).OrderBy(m => m.Item2).ToList();
    }

    private static unsafe bool IsHq(BagItem b)
    {
        var s = Inventory.Slot(b.Bag, b.Slot);
        return s != null && s->IsHighQuality();
    }

    public static string MealName(uint id) => Inventory.Name(id % HighQuality) + (id >= HighQuality ? " (HQ)" : "");

    private static float MinutesFed() =>
        (Services.ObjectTable.LocalPlayer?.StatusList.FirstOrDefault(s => s.StatusId == WellFed)?.RemainingTime ?? 0) / 60;

    private static async Task Eat(uint food, Action<string> status, CancellationToken ct)
    {
        if (!Meals().Exists(m => m.Id == food)) { RunLog.Add($"You're out of {MealName(food)}, carrying on without it", LogKind.Warning); return; }
        status($"Eating {MealName(food)}");
        float before = MinutesFed();
        for (int i = 0; i < 3 && MinutesFed() <= before; i++)
        {
            await Wait.For(() => GameUi.Ready, 5000, ct);
            UseItem(food);
            await Wait.For(() => MinutesFed() > before, 5000, ct);
        }
        await Wait.For(() => GameUi.Ready, 5000, ct);
    }

    public static unsafe void UseItem(uint id) => ActionManager.Instance()->UseAction(ActionType.Item, id, 0xE0000000, 65535);
}
