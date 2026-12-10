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
        bought = [];
        own = [];
        owner = Services.PlayerState.ContentId;
        left = null;
    }

    private ulong owner;
    private Dictionary<uint, int>? left;

    /// <summary>The runs are over. Whatever comes in from here on is your own doing.</summary>
    public void Rest()
    {
        if (Services.PlayerState.IsLoaded) left = Inventory.Counts();
    }

    /// <summary>Before a chore outside the runs: what you got on your own since then isn't loot, and on another character nothing is.</summary>
    public void Wake()
    {
        if (owner == 0 || owner != Services.PlayerState.ContentId) Start();
        else if (left != null) Came(left, own);
    }

    /// <summary>You asked for the discard list to be cleared now, whether or not that's on between runs.</summary>
    public bool DiscardNow { get; set; }

    private HashSet<uint> bought = [];
    /// <summary>Picked up on your own, outside the runs.</summary>
    private HashSet<uint> own = [];

    /// <summary>Whatever there's more of than before was bought, so it stays, and doesn't count as loot.</summary>
    public void Bought(Dictionary<uint, int> before) => Came(before, bought);

    private void Came(Dictionary<uint, int> before, HashSet<uint> how)
    {
        foreach (var (id, n) in Inventory.Counts())
        {
            int more = n - before.GetValueOrDefault(id);
            if (more <= 0) continue;
            how.Add(id);
            held[id] = held.GetValueOrDefault(id) + more;
        }
    }

    /// <summary>Drops from this duty may go too. Playlists and leveling add one after the other.</summary>
    public void Add(uint duty) => table.UnionWith(loot.ItemIds(duty));

    /// <summary>Null when the item may go, otherwise why it stays.</summary>
    /// <param name="everything">Not only what the runs brought in. All other protection still counts.</param>
    public string? WhyKept(uint id, bool everything = false)
    {
        if (cfg.IsKept(id)) return "on your keep list";
        if (bought.Contains(id)) return "you bought one";
        if (!everything && own.Contains(id)) return "you got one yourself";
        if (Services.Data.GetExcelSheet<Item>().GetRowOrDefault(id) is not { } item || item.EquipSlotCategory.RowId == 0) return "not gear";
        if (cfg.KeepColours.Contains(item.Rarity)) return $"{Colour(item.Rarity)} gear, which you keep";
        if (Inventory.GearsetItems() is not { } sets) return "gear sets couldn't be read";
        if (sets.Contains(id)) return "in a gear set";
        // A piece in the armoury chest can only go if you had none at Start and a duty you ran drops it, whatever the other settings say.
        bool isNew = cfg.ArmouryToo && held.GetValueOrDefault(id) == 0 && table.Contains(id);
        if (Inventory.HasPersonalCopy(id, armoury: !isNew)) return "you're using one";
        if (Ipc.ProtectedByAutoRetainer(id)) return "protected in AutoRetainer";
        // For every copy of it: the delivery list doesn't say which one it hands over.
        if (cfg.KeepHighQuality && Places().Any(b => b.ItemId == id && Inventory.IsHighQuality(b))) return "you have a high-quality one";
        if (WhyUpgrade(id) is { } up) return up;
        if (everything || !cfg.OnlyThisDutysLoot) return null;
        if (!table.Contains(id)) return "not from a duty you ran";
        return Inventory.Counts().GetValueOrDefault(id) > held.GetValueOrDefault(id) ? null : "you had it before";
    }

    // Asked again whenever your items change.
    private HashSet<uint>? upgrades;
    private int upgradesFor;

    private string? WhyUpgrade(uint id)
    {
        if (!cfg.KeepUpgrades) return null;
        var hash = new System.HashCode();
        foreach (var (item, n) in Inventory.Counts().OrderBy(c => c.Key)) { hash.Add(item); hash.Add(n); }
        int now = hash.ToHashCode();
        if (upgrades == null || now != upgradesFor) (upgrades, upgradesFor) = (Upgrades(), now);
        // No answer means no permission.
        return upgrades == null ? "Gearsetter couldn't be asked" : upgrades.Contains(id) ? "an upgrade for one of your gear sets" : null;
    }

    private static HashSet<uint>? Upgrades()
    {
        var res = new HashSet<uint>();
        foreach (var set in Inventory.Gearsets())
        {
            if (Ipc.UpgradesFor(set) is not { } items) return null;
            res.UnionWith(items);
        }
        return res;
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
        : Ipc.ProtectedByAutoRetainer(b.ItemId) ? "protected in AutoRetainer" : WhyUpgrade(b.ItemId));

    /// <summary>The part that depends only on your settings and the numbers.</summary>
    public string? WhyNotDiscarded(uint id, int stack, int added)
    {
        if (!(cfg.Discard || DiscardNow) || !cfg.DiscardItems.Contains(id)) return "not on your discard list";
        if (cfg.IsKept(id)) return "on your keep list";
        if (bought.Contains(id) || own.Contains(id)) return "you bought some";
        if (Services.Data.GetExcelSheet<Item>().GetRowOrDefault(id) is not { IsIndisposable: false }) return "can't be discarded";
        // Only whole stacks can go, so one that also holds some you had before stays.
        return cfg.OnlyThisDutysLoot && stack > added ? "you had some before" : null;
    }

    /// <summary>The colours gear can be kept by, with the game's rarity for each.</summary>
    public static readonly (byte Rarity, string Name)[] Colours = [(2, "green"), (3, "blue"), (4, "purple")];
    public static string Colour(byte rarity) => Colours.FirstOrDefault(c => c.Rarity == rarity).Name ?? "this colour of";

    public static bool CanTurnIn(uint id) => Services.Data.GetExcelSheet<Item>().GetRowOrDefault(id) is { } i && i.Rarity is 2 or 3 or 4;

    /// <summary>Where gear may be taken from: the bags, and the armoury chest when that's on.</summary>
    internal List<BagItem> Places() => cfg.ArmouryToo ? [.. Inventory.InBags(), .. Inventory.InArmoury()] : Inventory.InBags();

    /// <summary>Items that may go and fit the filter.</summary>
    internal List<BagItem> Candidates(System.Func<uint, bool> fits) =>
        Places().Where(b => fits(b.ItemId) && WhyKept(b.ItemId) == null).ToList();

    public string? WhyNotTurnedIn(uint id) => WhyKept(id, cfg.TurnInEverything);

    /// <summary>Gear the Grand Company may get.</summary>
    internal List<BagItem> ToTurnIn() => Places().Where(b => CanTurnIn(b.ItemId) && WhyNotTurnedIn(b.ItemId) == null).ToList();
}
