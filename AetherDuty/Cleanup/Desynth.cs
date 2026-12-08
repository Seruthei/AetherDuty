using System;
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
        while (true)
        {
            await Wait.Must(() => GameUi.Ready && !GameUi.InCombat, 60_000, "Couldn't start desynthesis", ct);
            if (Inventory.FreeSlots() < 3) { status("Not enough free bag slots to desynthesize"); break; }
            var next = protection.Candidates(Fits).FirstOrDefault(i => !skipped.Contains((i.Bag, i.Slot)));
            if (next.ItemId == 0) break;
            status($"Desynthesizing {Inventory.Name(next.ItemId)}");

            if (Begin(next))
            {
                await Wait.Ms(400, ct);
                // Checked again: the slot still holds this item, and it hasn't just been marked as kept.
                if (Holds(next) && Fits(next.ItemId) && protection.WhyKept(next.ItemId) == null) Confirm();
                else { GameUi.Close("SalvageDialog"); continue; }
                await Wait.For(() => Services.Condition[ConditionFlag.Occupied39], 3000, ct);
                await Wait.For(() => !Services.Condition[ConditionFlag.Occupied39], 15_000, ct);
            }
            if (await Wait.For(() => !Holds(next), 2000, ct)) done++;
            else skipped.Add((next.Bag, next.Slot));                     // didn't work; don't try it forever
            GameUi.Close("SalvageResult");
            await Wait.Ms(600, ct);
        }
        GameUi.Close("SalvageDialog");
        return done;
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
