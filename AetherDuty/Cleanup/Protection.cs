using System.Collections.Generic;
using System.Linq;
using AetherDuty.Game;
using AetherDuty.Loot;
using Lumina.Excel.Sheets;

namespace AetherDuty.Cleanup;

/// <summary>
/// The one place that decides whether an item may be destroyed. Desynthesis, turn-ins and discarding ask it again
/// right before every single item, so ticking "Keep" in the window works even in the middle of a run.
/// </summary>
public sealed class Protection(Configuration cfg, LootTables loot)
{
    private Dictionary<uint, int> held = new();
    private HashSet<uint> table = [];

    /// <summary>Remembers what you already had, so only what a run adds can go.</summary>
    public void Start()
    {
        held = Inventory.Counts();
        table = [];
    }

    /// <summary>Drops from this duty may go too. Playlists and leveling add one after the other.</summary>
    public void Add(uint duty) => table.UnionWith(loot.ItemIds(duty));

    /// <summary>Null when the item may go, otherwise why it stays.</summary>
    public string? WhyKept(uint id)
    {
        if (cfg.IsKept(id)) return "on your keep list";
        if (Services.Data.GetExcelSheet<Item>().GetRowOrDefault(id) is not { } item || item.EquipSlotCategory.RowId == 0) return "not gear";
        if (Inventory.GearsetItems() is not { } sets) return "gear sets couldn't be read";
        if (sets.Contains(id)) return "in a gear set";
        if (Inventory.HasPersonalCopy(id)) return "you're using one";
        if (Ipc.ProtectedByAutoRetainer(id)) return "protected in AutoRetainer";
        if (!cfg.OnlyThisDutysLoot) return null;
        if (!table.Contains(id)) return "not from a duty you ran";
        return Inventory.Counts().GetValueOrDefault(id) > held.GetValueOrDefault(id) ? null : "you had it before";
    }

    /// <summary>How many more of an item you have than at the start.</summary>
    public int Added(uint id) => Inventory.Counts().GetValueOrDefault(id) - held.GetValueOrDefault(id);

    /// <summary>Null when a stack may be thrown away, otherwise why it stays.</summary>
    internal string? WhyNotDiscarded(BagItem b) => WhyNotDiscarded(b.ItemId, b.Quantity, Added(b.ItemId)) ?? (
        Inventory.GearsetItems() is not { } sets ? "gear sets couldn't be read"
        : sets.Contains(b.ItemId) ? "in a gear set"
        // Counts don't tell the qualities apart, so these could be ones you had before.
        : cfg.OnlyThisDutysLoot && Inventory.IsHighQuality(b) ? "high quality"
        : Inventory.HasPersonalCopy(b.ItemId) ? "you're using one"
        : Ipc.ProtectedByAutoRetainer(b.ItemId) ? "protected in AutoRetainer" : null);

    /// <summary>The part that depends only on your settings and the numbers.</summary>
    public string? WhyNotDiscarded(uint id, int stack, int added)
    {
        if (!cfg.Discard || !cfg.DiscardItems.Contains(id)) return "not on your discard list";
        if (cfg.IsKept(id)) return "on your keep list";
        if (Services.Data.GetExcelSheet<Item>().GetRowOrDefault(id) is not { IsIndisposable: false }) return "can't be discarded";
        // Only whole stacks can go, so one that also holds some you had before stays.
        return cfg.OnlyThisDutysLoot && stack > added ? "you had some before" : null;
    }

    public static bool CanTurnIn(uint id) => Services.Data.GetExcelSheet<Item>().GetRowOrDefault(id) is { } i && i.Rarity is 2 or 3 or 4;

    /// <summary>Bag items that may go and fit the filter.</summary>
    internal List<BagItem> Candidates(System.Func<uint, bool> fits) =>
        Inventory.InBags().Where(b => fits(b.ItemId) && WhyKept(b.ItemId) == null).ToList();
}
