using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using AetherDuty.Game;
using AetherDuty.Loot;
using ECommons.Automation;
using ECommons.UIHelpers.AddonMasterImplementations;
using ECommons.UIHelpers.AtkReaderImplementations;
using Lumina.Excel.Sheets;

namespace AetherDuty.Cleanup;

/// <summary>Sells spare Triple Triad cards at the Gold Saucer. Only ones you've learned, and never ones you keep.</summary>
internal static class Cards
{
    private const uint GoldSaucer = 144, Aetheryte = 62, Trader = 1016294, Unlock = 65970, CardCategory = 86;
    private static readonly Vector3 At = new(-56.1f, 1.6f, 16.6f);
    private static bool gaveUp;

    public static bool GaveUp => gaveUp;
    public static void Start() => gaveUp = false;

    public static string? Problem(Configuration cfg) => !cfg.SellCards ? null
        : !FFXIVClientStructs.FFXIV.Client.Game.QuestManager.IsQuestComplete(Unlock) ? "Selling cards needs the Gold Saucer, which this character hasn't unlocked"
        : Travel.CanTeleport(Aetheryte) ? null : "Selling cards needs the Gold Saucer's aetheryte";

    /// <summary>How many of a card may go.</summary>
    private static int Spare(Configuration cfg, Protection p, uint id, int held) =>
        cfg.IsKept(id) || Services.Data.GetExcelSheet<Item>().GetRowOrDefault(id)?.ItemUICategory.RowId != CardCategory || Roller.Known(id) != true ? 0
        : cfg.OnlyThisDutysLoot ? Math.Clamp(p.Added(id), 0, held) : held;

    private static Dictionary<uint, int> All(Configuration cfg, Protection p) => Inventory.InBags().GroupBy(b => b.ItemId)
        .Select(g => (g.Key, N: Spare(cfg, p, g.Key, g.Sum(b => b.Quantity)))).Where(c => c.N > 0).ToDictionary(c => c.Key, c => c.N);

    public static async Task Run(Configuration cfg, Protection protection, Action<string> status, CancellationToken ct)
    {
        if (!cfg.SellCards || gaveUp || All(cfg, protection).Values.Sum() < cfg.SellCardsFrom) return;
        try { await Sell(cfg, protection, status, ct); }
        catch (RunStopped ex)
        {
            gaveUp = true;
            RunLog.Add(ex.Message + ". Selling cards is skipped until the next Start", LogKind.Warning);
        }
        await Wait.For(() =>
        {
            foreach (var w in new[] { "ShopCardDialog", "TripleTriadCoinExchange", "SelectIconString" }) GameUi.Close(w);
            GameUi.ClickTalk();
            return GameUi.Ready;
        }, 10_000, ct);
    }

    private static async Task Sell(Configuration cfg, Protection protection, Action<string> status, CancellationToken ct)
    {
        await Wait.Must(() => GameUi.Ready && !GameUi.InCombat, 60_000, "Your character is busy", ct);
        status("Going to the Gold Saucer to sell cards");
        await Travel.Teleport(Aetheryte, GoldSaucer, "Couldn't get to the Gold Saucer", ct);
        await Travel.WalkTo(At, 4, "Couldn't reach the card trader", ct);
        long next = 0;
        await Wait.Must(() =>
        {
            if (GameUi.IsReady("TripleTriadCoinExchange")) return true;
            if (Pause.Now < next) return false;
            next = Pause.Now + 1000;
            if (GameUi.ClickTalk() || PickExchange()) return false;
            if (GameUi.Ready && GameUi.Find(Trader) is { } o) GameUi.Interact(o);
            return false;
        }, 20_000, "The card trader's window didn't open", ct);
        await Wait.Ms(700, ct);

        var refused = new HashSet<uint>();
        while (true)
        {
            var spare = All(cfg, protection).Where(c => !refused.Contains(c.Key)).ToDictionary();
            var names = Rows();
            uint item = spare.Keys.FirstOrDefault(i => names.FindIndex(n => Same(n, i)) >= 0);
            if (item == 0) break;
            var name = Inventory.Name(item);
            status($"Selling {spare[item]} × {name}");
            int before = Inventory.Counts().GetValueOrDefault(item);
            Fire("TripleTriadCoinExchange", 0, names.FindIndex(n => Same(n, item)));
            bool asked = await Wait.For(() => GameUi.IsReady("ShopCardDialog"), 3000, ct);
            await Wait.Ms(300, ct);
            // Checked again: it's about this card, and you haven't just kept it.
            int now = All(cfg, protection).GetValueOrDefault(item);
            if (asked && GameUi.ShowsText("ShopCardDialog", name) && now > 0)
            {
                Fire("ShopCardDialog", 0, Math.Min(now, spare[item]));
                if (await Wait.For(() => Inventory.Counts().GetValueOrDefault(item) < before, 4000, ct)) { await Wait.Ms(600, ct); continue; }
            }
            GameUi.Close("ShopCardDialog");
            RunLog.Add($"Couldn't sell {name}", LogKind.Warning);
            refused.Add(item);
            await Wait.Ms(600, ct);
        }
        if (refused.Count > 0) gaveUp = true;                            // or it would travel here after every run
    }

    private static bool Same(string row, uint item) => row.Equals(Inventory.Name(item), StringComparison.OrdinalIgnoreCase);

    private static unsafe bool PickExchange()
    {
        if (!GameUi.IsReady("SelectIconString")) return false;
        var m = new AddonMaster.SelectIconString(GameUi.Get("SelectIconString"));
        if (m.EntryCount < 2) return false;
        m.Entries[1].Select();
        return true;
    }

    private static unsafe List<string> Rows() =>
        GameUi.IsReady("TripleTriadCoinExchange") ? new ReaderTripleTriadCoinExchange(GameUi.Get("TripleTriadCoinExchange")).Entries.Select(e => e.Name).ToList() : [];

    private static unsafe void Fire(string window, params object[] values)
    {
        var a = GameUi.Get(window);
        if (a != null) Callback.Fire(a, true, values);
    }
}