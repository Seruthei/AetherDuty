using System;
using System.Collections.Generic;
using System.Linq;
using Lumina.Excel.Sheets;
using LuminaSupplemental.Excel.Model;
using LuminaSupplemental.Excel.Services;

namespace AetherDuty.Loot;

public sealed record LootItem(uint Id, string Name, uint Icon, int ItemLevel, byte Rarity, bool CanDesynth, decimal? Chance);
public sealed record LootSource(string Name, int Order, List<LootItem> Items);

/// <summary>
/// What each duty drops, by boss and chest. The game itself doesn't ship this, so it comes from the
/// community data in LuminaSupplemental: very new duties can be missing, and few drop chances are known.
/// </summary>
public sealed class LootTables
{
    private readonly Dictionary<uint, List<LootSource>> cache = new();
    private readonly List<DungeonBoss> bosses;
    private readonly List<DungeonBossDrop> bossDrops;
    private readonly List<DungeonBossChest> bossChests;
    private readonly List<DungeonChest> chests;
    private readonly ILookup<uint, DungeonChestItem> chestItems;
    private readonly List<DungeonDrop> drops;

    public LootTables()
    {
        bosses = Load<DungeonBoss>(CsvLoader.DungeonBossResourceName);
        bossDrops = Load<DungeonBossDrop>(CsvLoader.DungeonBossDropResourceName);
        bossChests = Load<DungeonBossChest>(CsvLoader.DungeonBossChestResourceName);
        chests = Load<DungeonChest>(CsvLoader.DungeonChestResourceName);
        chestItems = Load<DungeonChestItem>(CsvLoader.DungeonChestItemResourceName).ToLookup(i => i.ChestId);
        drops = Load<DungeonDrop>(CsvLoader.DungeonDropItemResourceName);
    }

    private static List<T> Load<T>(string resource) where T : LuminaSupplemental.Excel.Model.ICsv, new()
    {
        try
        {
            var rows = CsvLoader.LoadResource<T>(resource, true, out var failed, out _, Services.Data.GameData, Services.Data.GameData.Options.DefaultExcelLanguage);
            if (failed.Count > 0) Services.Log.Warning($"{failed.Count} loot rows in {resource} couldn't be read");
            return rows;
        }
        catch (Exception ex)
        {
            Services.Log.Error(ex, $"Loot data {resource} couldn't be loaded");
            return [];
        }
    }

    public List<LootSource> For(uint duty)
    {
        if (cache.TryGetValue(duty, out var known)) return known;
        var res = new List<LootSource>();

        // A boss's own coffer is in the chest list too (with drop chances), linked by the boss's row. Those go under the boss.
        var here = bosses.Where(b => b.ContentFinderConditionId == duty).ToList();
        var mine = chests.Where(c => c.ContentFinderConditionId == duty).ToList();
        var drop = new List<(uint Fight, uint Item, decimal? Chance)>();
        foreach (var c in mine)
            if (here.Find(b => b.RowId == c.DungeonBossId) is { } boss)
                drop.AddRange(chestItems[c.RowId].Select(i => (boss.FightNo, i.ItemId, (decimal?)i.Probability)));
        drop.AddRange(bossDrops.Where(d => d.ContentFinderConditionId == duty).Select(d => (d.FightNo, d.ItemId, (decimal?)null)));
        drop.AddRange(bossChests.Where(d => d.ContentFinderConditionId == duty).Select(d => (d.FightNo, d.ItemId, (decimal?)null)));

        foreach (var f in drop.GroupBy(d => d.Fight).OrderBy(g => g.Key))
        {
            var names = here.Where(b => b.FightNo == f.Key)
                .Select(b => Title(b.BNpcName.ValueNullable?.Singular.ExtractText() ?? "")).Where(n => n.Length > 0).Distinct().ToList();
            Add(res, names.Count > 0 ? string.Join(" & ", names) : $"Boss {f.Key + 1}", (int)f.Key, f.Select(x => (x.Item, x.Chance)));   // fights count from 0
        }

        foreach (var c in mine.Where(c => !here.Exists(b => b.RowId == c.DungeonBossId)).OrderBy(c => c.ChestNo))
            Add(res, $"Treasure coffer {c.ChestNo}", 1000 + (int)c.ChestNo, chestItems[c.RowId].Select(i => (i.ItemId, (decimal?)i.Probability)));

        Add(res, "Other drops", 5000, drops.Where(d => d.ContentFinderConditionId == duty).Select(d => (d.ItemId, (decimal?)null)));
        return cache[duty] = res;
    }

    public HashSet<uint> ItemIds(uint duty) => For(duty).SelectMany(s => s.Items).Select(i => i.Id).ToHashSet();

    private static void Add(List<LootSource> into, string name, int order, IEnumerable<(uint Id, decimal? Chance)> ids)
    {
        var sheet = Services.Data.GetExcelSheet<Item>();
        var items = new List<LootItem>();
        foreach (var (id, chance) in ids.DistinctBy(i => i.Id))
        {
            if (id == 0 || sheet.GetRowOrDefault(id) is not { } r) continue;
            var n = r.Name.ExtractText();
            if (n.Length > 0) items.Add(new LootItem(id, n, r.Icon, (int)r.LevelItem.RowId, r.Rarity, r.Desynth > 0, chance));
        }
        if (items.Count > 0) into.Add(new LootSource(name, order, items.OrderByDescending(i => i.Rarity).ThenBy(i => i.Name).ToList()));
    }

    private static string Title(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}
