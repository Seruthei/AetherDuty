using System.Collections.Generic;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using Lumina.Excel.Sheets;

namespace AetherDuty.Game;

internal readonly record struct BagItem(InventoryType Bag, int Slot, uint ItemId, int Quantity);

internal static unsafe class Inventory
{
    public static readonly InventoryType[] Bags =
        [InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4];

    /// <summary>Everywhere a drop can end up, so moving or equipping an item doesn't change its count.</summary>
    private static readonly InventoryType[] Everywhere =
    [
        .. Bags, InventoryType.EquippedItems,
        InventoryType.ArmoryMainHand, InventoryType.ArmoryOffHand, InventoryType.ArmoryHead, InventoryType.ArmoryBody,
        InventoryType.ArmoryHands, InventoryType.ArmoryLegs, InventoryType.ArmoryFeets, InventoryType.ArmoryEar,
        InventoryType.ArmoryNeck, InventoryType.ArmoryWrist, InventoryType.ArmoryRings,
        InventoryType.Crystals, InventoryType.Currency,
    ];

    internal static List<BagItem> Read(InventoryType[] types)
    {
        var res = new List<BagItem>();
        var inv = InventoryManager.Instance();
        if (inv == null) return res;
        foreach (var t in types)
        {
            var c = inv->GetInventoryContainer(t);
            if (c == null) continue;
            for (int i = 0; i < c->Size; i++)
            {
                var s = c->GetInventorySlot(i);
                if (s != null && s->ItemId != 0) res.Add(new BagItem(t, i, s->ItemId, (int)s->Quantity));
            }
        }
        return res;
    }

    public static List<BagItem> InBags() => Read(Bags);
    public static List<BagItem> InArmoury() => Read(System.Array.FindAll(Everywhere, t => t.ToString().StartsWith("Armory")));

    /// <summary>How many of each item you hold (normal and high quality together).</summary>
    public static Dictionary<uint, int> Counts()
    {
        var d = new Dictionary<uint, int>();
        foreach (var i in Read(Everywhere)) d[i.ItemId] = d.GetValueOrDefault(i.ItemId) + i.Quantity;
        return d;
    }

    /// <summary>True if a copy is worn, in the armoury chest, or has materia, a glamour or dye on it.</summary>
    /// <param name="armoury">Whether being in the armoury chest is enough.</param>
    public static bool HasPersonalCopy(uint id, bool armoury = true)
    {
        foreach (var i in Read(Everywhere))
        {
            if (i.ItemId != id) continue;
            if (i.Bag == InventoryType.EquippedItems || armoury && !System.Linq.Enumerable.Contains(Bags, i.Bag)) return true;
            var s = Slot(i.Bag, i.Slot);
            if (s->GlamourId != 0 || s->GetMateriaCount() > 0 || s->GetStain(0) != 0 || s->GetStain(1) != 0) return true;
        }
        return false;
    }

    /// <summary>Average item level of what you're wearing. A main hand with nothing in the off hand counts twice.</summary>
    public static int EquippedItemLevel()
    {
        var sheet = Services.Data.GetExcelSheet<Item>();
        int sum = 0, main = 0;
        bool off = false;
        foreach (var i in Read([InventoryType.EquippedItems]))
        {
            if (i.Slot is 5 or 13 || sheet.GetRowOrDefault(i.ItemId) is not { } item) continue;   // old belt slot, soul crystal
            int lv = (int)item.LevelItem.RowId;
            sum += lv;
            if (i.Slot == 0) main = lv;
            if (i.Slot == 1) off = true;
        }
        return (sum + (off ? 0 : main)) / 12;
    }

    public static long Gil => InventoryManager.Instance()->GetGil();

    public static int FreeSlots() => (int)InventoryManager.Instance()->GetEmptySlotsInBag();

    public static InventoryItem* Slot(InventoryType bag, int slot)
    {
        var c = InventoryManager.Instance()->GetInventoryContainer(bag);
        return c == null ? null : c->GetInventorySlot(slot);
    }

    /// <summary>The slot still has the same item and number of them.</summary>
    public static bool Holds(BagItem i)
    {
        var s = Slot(i.Bag, i.Slot);
        return s != null && s->ItemId == i.ItemId && s->Quantity == i.Quantity;
    }

    public static bool IsHighQuality(BagItem i)
    {
        var s = Slot(i.Bag, i.Slot);
        return s != null && s->Flags.HasFlag(InventoryItem.ItemFlags.HighQuality);
    }

    public static List<byte> Gearsets()
    {
        var res = new List<byte>();
        var m = RaptureGearsetModule.Instance();
        for (byte i = 0; m != null && i < 100; i++) if (m->IsValidGearset(i)) res.Add(i);
        return res;
    }

    /// <summary>Base IDs of everything in a saved gear set. Null if they can't be read, so callers can refuse to go on.</summary>
    public static HashSet<uint>? GearsetItems()
    {
        var m = RaptureGearsetModule.Instance();
        if (m == null) return null;
        var ids = new HashSet<uint>();
        for (int i = 0; i < 100; i++)
        {
            if (!m->IsValidGearset(i)) continue;
            var g = m->GetGearset(i);
            if (g == null) continue;
            foreach (var item in g->Items)
                if (item.ItemId != 0) ids.Add(item.ItemId % 1_000_000); // HQ is stored as ID + 1,000,000
        }
        return ids;
    }

    public static string Name(uint itemId) =>
        Services.Data.GetExcelSheet<Item>().GetRowOrDefault(itemId)?.Name.ExtractText() ?? $"Item {itemId}";
}
