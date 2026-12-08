using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AetherDuty.Game;
using AetherDuty.Loot;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Excel.Sheets;

namespace AetherDuty.Cleanup;

/// <summary>What happens to things that aren't gear: coffers are opened, unlocks learned, and chosen items thrown away.</summary>
internal static class Belongings
{
    private const uint Miscellany = 61;

    private static Item? Row(uint id) => Services.Data.GetExcelSheet<Item>().GetRowOrDefault(id);

    /// <summary>Opened the same way, but with minions, mounts or gifts in them: wrapped presents and materiel containers.</summary>
    private static readonly uint[] NotGear = [22357, 36635, 36636, 41667, 51268];

    /// <summary>Weapon, armor and attire coffers.</summary>
    public static bool IsCoffer(Item i) => !NotGear.Contains(i.RowId) && i.ItemAction.RowId is 388 or 1085 && i.ItemUICategory.RowId == Miscellany;

    /// <summary>Cards, minions, mounts, music and so on that you don't have yet.</summary>
    public static bool CanLearn(uint id, LearnMode mode) =>
        mode != LearnMode.Off && Row(id) is { } i && (mode == LearnMode.All || i.IsUntradable) && Roller.Known(id) == false;

    public static Task<int> Learn(Configuration cfg, Protection protection, Action<string> status, CancellationToken ct) =>
        cfg.Learn == LearnMode.Off ? Task.FromResult(0) : UseAll(id => CanLearn(id, cfg.Learn), "Learning", 1, cfg, protection, status, ct);

    public static Task<int> Open(Configuration cfg, Protection protection, Action<string> status, CancellationToken ct) =>
        !cfg.OpenCoffers ? Task.FromResult(0) : UseAll(id => Row(id) is { } i && IsCoffer(i), "Opening", 6, cfg, protection, status, ct);

    /// <summary>Uses what these runs added. What you had before, and what you keep, isn't touched.</summary>
    private static async Task<int> UseAll(Func<uint, bool> fits, string doing, int slots, Configuration cfg, Protection protection, Action<string> status, CancellationToken ct)
    {
        int done = 0;
        var failed = new HashSet<uint>();
        while (true)
        {
            await Wait.Must(() => GameUi.Ready && !GameUi.InCombat, 60_000, "Your character is busy", ct);
            var next = Inventory.InBags().FirstOrDefault(b => !failed.Contains(b.ItemId) && !cfg.IsKept(b.ItemId) && fits(b.ItemId) && protection.Added(b.ItemId) > 0);
            if (next.ItemId == 0) return done;
            if (Inventory.FreeSlots() < slots) { RunLog.Add($"Not enough free bag slots for {Inventory.Name(next.ItemId)}", LogKind.Warning); return done; }
            status($"{doing} {Inventory.Name(next.ItemId)}");
            int before = Inventory.Counts().GetValueOrDefault(next.ItemId);
            Upkeep.UseItem(next.ItemId);
            if (!await Wait.For(() => Inventory.Counts().GetValueOrDefault(next.ItemId) < before, 8000, ct))
            {
                RunLog.Add($"Couldn't use {Inventory.Name(next.ItemId)}, so it stays in your bags", LogKind.Warning);
                failed.Add(next.ItemId);
            }
            else done++;
            await Wait.Ms(800, ct);
        }
    }

    // ---------------- throwing away ----------------

    public static async Task<int> Discard(Configuration cfg, Protection protection, Action<string> status, CancellationToken ct)
    {
        if (!cfg.Discard) return 0;
        int done = 0;
        var failed = new HashSet<(FFXIVClientStructs.FFXIV.Client.Game.InventoryType, int)>();
        while (true)
        {
            await Wait.Must(() => GameUi.Ready && !GameUi.InCombat, 60_000, "Your character is busy", ct);
            var next = Inventory.InBags().FirstOrDefault(b => !failed.Contains((b.Bag, b.Slot)) && protection.WhyNotDiscarded(b) == null);
            if (next.ItemId == 0) return done;
            // Another question is open, and the answer to that one isn't ours.
            if (GameUi.IsReady("SelectYesno")) { RunLog.Add("Nothing was discarded, because the game is asking you something", LogKind.Warning); return done; }
            status($"Discarding {Inventory.Name(next.ItemId)}");
            Ask(next);
            bool asked = await Wait.For(() => GameUi.IsReady("SelectYesno"), 3000, ct);
            await Wait.Ms(300, ct);
            // Checked again: it's the question about this item, the slot still holds it, and you haven't just kept it.
            if (asked && Names(next.ItemId).Any(n => GameUi.ShowsText("SelectYesno", n)) && Inventory.Holds(next) && protection.WhyNotDiscarded(next) == null)
            {
                GameUi.YesNo(true);
                if (await Wait.For(() => !Inventory.Holds(next), 4000, ct)) { done++; await Wait.Ms(400, ct); continue; }
            }
            // Left open, a later step could say yes to it.
            if (GameUi.IsReady("SelectYesno")) { GameUi.YesNo(false); await Wait.Ms(500, ct); }
            RunLog.Add($"Couldn't discard {Inventory.Name(next.ItemId)}", LogKind.Warning);
            failed.Add((next.Bag, next.Slot));
            if (GameUi.IsReady("SelectYesno")) return done;
        }
    }

    /// <summary>The question uses the name as it's written in a sentence, for one or for several.</summary>
    private static IEnumerable<string> Names(uint id) => Row(id) is { } i
        ? new[] { i.Name.ExtractText(), i.Singular.ExtractText(), i.Plural.ExtractText() }.Where(n => n.Length > 0) : [];

    private static unsafe void Ask(BagItem b)
    {
        if (Inventory.Holds(b)) AgentInventoryContext.Instance()->DiscardItem(Inventory.Slot(b.Bag, b.Slot), b.Bag, b.Slot, 0, -1);
    }
}
