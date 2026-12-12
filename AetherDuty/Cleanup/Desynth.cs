using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AetherDuty.Game;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;

namespace AetherDuty.Cleanup;

/// <summary>Desynthesizes gear from your bags, one piece at a time.</summary>
internal static class Desynth
{
    private const uint UnlockQuest = 65688;

    public static unsafe bool Unlocked => QuestManager.IsQuestComplete(UnlockQuest);

    public static unsafe bool CanDesynth(uint id) =>
        Services.Data.GetExcelSheet<Item>().GetRowOrDefault(id) is { } i && i.Desynth > 0 &&
        i.ClassJobRepair.ValueNullable is { } job && Services.PlayerState.GetClassJobLevel(job) >= 30;

    /// <summary>The highest the skill goes: the item level of the best gear that can be desynthesized.</summary>
    private static readonly Lazy<uint> SkillCap = new(() => Services.Data.GetExcelSheet<Item>().Where(i => i.Desynth > 0).Max(i => i.LevelItem.RowId));

    /// <summary>True while desynthesizing the item would still raise your skill.</summary>
    public static bool GivesExp(uint id, int range)
    {
        if (Services.Data.GetExcelSheet<Item>().GetRowOrDefault(id) is not { } i || i.Desynth == 0 || i.ClassJobRepair.ValueNullable is not { } job) return false;
        float skill = Services.PlayerState.GetDesynthesisLevel(job);
        return skill < SkillCap.Value && skill < i.LevelItem.RowId + range;
    }

    /// <summary>Whether it's a kind of gear you want desynthesized.</summary>
    public static bool Wanted(Configuration cfg, uint id)
    {
        if (Services.Data.GetExcelSheet<Item>().GetRowOrDefault(id)?.EquipSlotCategory.ValueNullable is not { } s) return false;
        if (s.MainHand > 0 || s.OffHand > 0) return cfg.DesynthWeapons;
        return s.Ears > 0 || s.Neck > 0 || s.Wrists > 0 || s.FingerL > 0 || s.FingerR > 0 ? cfg.DesynthAccessories : cfg.DesynthArmor;
    }

    public static async Task<int> Run(Configuration cfg, Protection protection, Action<string> status, CancellationToken ct)
    {
        if (!Unlocked) { status("Desynthesis isn't unlocked on this character"); return 0; }
        int done = 0;
        // Asked again for every item, since each one can raise the skill. When it's for experience, that comes before
        // seals; otherwise, with turn-ins on, anything the Grand Company takes is left for it.
        bool Fits(uint id) => CanDesynth(id) && Wanted(cfg, id) &&
            (cfg.DesynthOnlyForExp ? GivesExp(id, cfg.DesynthExpRange) : !(cfg.TurnIn && Protection.CanTurnIn(id)));
        var skipped = new System.Collections.Generic.HashSet<(InventoryType, int)>();
        var again = new System.Collections.Generic.HashSet<(InventoryType, int)>();
        while (true)
        {
            await Wait.Must(() => GameUi.Ready && !GameUi.InCombat, 60_000, "Couldn't start desynthesis", ct);
            if (Inventory.FreeSlots() < 3) { status("Not enough free bag slots to desynthesize"); break; }
            var next = protection.Candidates(Fits).FirstOrDefault(i => !skipped.Contains((i.Bag, i.Slot)));
            if (next.ItemId == 0) break;
            status($"Desynthesizing {Inventory.Name(next.ItemId)}");

            var before = Inventory.Counts();
            var job = Services.Data.GetExcelSheet<Item>().GetRowOrDefault(next.ItemId)?.ClassJobRepair.ValueNullable;
            float skill = job is { } j0 ? Services.PlayerState.GetDesynthesisLevel(j0) : 0;
            if (Begin(next))
            {
                await Wait.Ms(400, ct);
                // Checked again: the slot still holds this item, and it hasn't just been marked as kept.
                if (Holds(next) && Fits(next.ItemId) && protection.WhyKept(next.ItemId) == null) Confirm();
                else { GameUi.Close("SalvageDialog"); continue; }
                await Wait.For(() => Services.Condition[ConditionFlag.Occupied39], 3000, ct);
                await Wait.For(() => !Services.Condition[ConditionFlag.Occupied39], 15_000, ct);
            }
            if (await Wait.For(() => !Holds(next), 2000, ct))
            {
                done++;
                // What it gave can come in a moment after the item goes.
                await Wait.For(() => Gained(before, next.ItemId).Count > 0, 1500, ct);
                var got = Gained(before, next.ItemId);
                float gain = job is { } j1 ? Services.PlayerState.GetDesynthesisLevel(j1) - skill : 0;
                DesynthLog.Add(new Desynthesis(DateTime.Now, next.ItemId, job?.Abbreviation.ExtractText() ?? "", gain, got));
                RunLog.Add($"Desynthesized {Inventory.Name(next.ItemId)}: {DesynthLog.Describe(got)}" + (gain > 0 ? $", +{gain:0.##} skill" : ""), LogKind.Detail);
            }
            // Didn't work. The window can open too late for the click, so once more, but not forever.
            else if (!again.Add((next.Bag, next.Slot))) skipped.Add((next.Bag, next.Slot));
            else { RunLog.Add($"{Inventory.Name(next.ItemId)} wasn't desynthesized, trying once more", LogKind.Detail); GameUi.Close("SalvageDialog"); }
            GameUi.Close("SalvageResult");
            await Wait.Ms(600, ct);
        }
        GameUi.Close("SalvageDialog");
        Leftovers(cfg, protection, skipped);
        return done;
    }

    /// <summary>What there's more of than before, apart from the item itself.</summary>
    private static System.Collections.Generic.Dictionary<uint, int> Gained(System.Collections.Generic.Dictionary<uint, int> before, uint item) =>
        Inventory.Counts().Where(c => c.Key != item && c.Value > before.GetValueOrDefault(c.Key)).ToDictionary(c => c.Key, c => c.Value - before.GetValueOrDefault(c.Key));

    /// <summary>Why the gear that's still there stayed, so "it kept more than I wanted" has an answer.</summary>
    private static void Leftovers(Configuration cfg, Protection protection, System.Collections.Generic.HashSet<(InventoryType, int)> skipped)
    {
        var why = new List<(uint Id, string Why)>();
        foreach (var b in protection.Places())
            if (WhyLeft(cfg, protection, b.ItemId) is { } w) why.Add((b.ItemId, skipped.Contains((b.Bag, b.Slot)) ? "the game didn't desynthesize it" : w));
        DesynthLog.Left = why.GroupBy(w => w.Why).Select(g => (g.Key, g.Count())).OrderByDescending(g => g.Item2).ToList();
        DesynthLog.LeftAt = DateTime.Now;
        if (why.Count == 0) return;
        RunLog.Add($"Left {why.Count} piece{(why.Count == 1 ? "" : "s")} of gear: " + string.Join(", ", DesynthLog.Left.Select(l => $"{l.Count} {l.Why}")));
        // Each kind of item once, so a shared log says which pieces.
        foreach (var g in why.GroupBy(w => (w.Id, w.Why)).OrderBy(g => g.Key.Why).ThenBy(g => Inventory.Name(g.Key.Id)))
            RunLog.Add($"  {Inventory.Name(g.Key.Id)}{(g.Count() > 1 ? $" ×{g.Count()}" : "")}: {g.Key.Why}", LogKind.Detail);
    }

    /// <summary>Null for gear that isn't the kind you desynthesize. Otherwise why this piece stays.</summary>
    internal static string? WhyLeft(Configuration cfg, Protection protection, uint id)
    {
        if (Services.Data.GetExcelSheet<Item>().GetRowOrDefault(id) is not { } i || i.Desynth == 0 || !Wanted(cfg, id)) return null;
        if (i.ClassJobRepair.ValueNullable is not { } job || Services.PlayerState.GetClassJobLevel(job) < 30)
            return $"your {i.ClassJobRepair.ValueNullable?.Abbreviation.ExtractText() ?? "crafter"} is below level 30";
        if (protection.WhyKept(id) is { } kept) return kept;
        if (cfg.DesynthOnlyForExp) return GivesExp(id, cfg.DesynthExpRange) ? "not desynthesized yet" : "gives no more experience";
        if (cfg.TurnIn && Protection.CanTurnIn(id)) return "left for your Grand Company";
        return Inventory.FreeSlots() < 3 ? "not enough free bag slots" : "not desynthesized yet";
    }

    private static unsafe bool Holds(BagItem i)
    {
        var s = Inventory.Slot(i.Bag, i.Slot);
        return s != null && s->ItemId == i.ItemId;
    }

    private static unsafe bool Begin(BagItem i)
    {
        if (!Holds(i)) return false;
        AgentSalvage.Instance()->SalvageItem(Inventory.Slot(i.Bag, i.Slot));
        return true;
    }

    private static unsafe void Confirm()
    {
        var args = stackalloc AtkValue[2];
        args[0].SetInt(0);
        args[1].SetBool(true);
        AtkValue result = default;
        AgentSalvage.Instance()->AgentInterface.ReceiveEvent(&result, args, 2, 1);
    }
}
