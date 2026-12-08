using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using AetherDuty.Game;
using ECommons.Automation;
using ECommons.Automation.UIInput;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;

namespace AetherDuty.Cleanup;

/// <summary>Buys what's on your list at your Grand Company's quartermaster. How its window works was found through AutoRetainer.</summary>
internal static class Seals
{
    /// <summary>Retainers are paid with these. They don't take up bag space.</summary>
    public const uint Venture = 21072;
    private const string Window = "GrandCompanyExchange", Dialog = "ShopExchangeCurrencyDialog";

    private static readonly Dictionary<byte, uint> Quartermasters = new() { [1] = 1002387, [2] = 1002393, [3] = 1002390 };

    /// <param name="Page">The rank tab, from 0.</param>
    /// <param name="Tab">The kind of goods, as the game numbers its tabs.</param>
    public readonly record struct Offer(uint Item, string Name, int Price, int Rank, int Page, int Tab, int Stack, bool Unique);

    private static readonly Dictionary<byte, Dictionary<uint, Offer>> stocks = new();

    /// <summary>Everything a company sells.</summary>
    public static Dictionary<uint, Offer> Stock(byte company)
    {
        if (stocks.TryGetValue(company, out var known)) return known;
        var res = new Dictionary<uint, Offer>();
        var goods = Services.Data.GetSubrowExcelSheet<GCScripShopItem>();
        foreach (var c in Services.Data.GetExcelSheet<GCScripShopCategory>())
        {
            if (c.GrandCompany.RowId != company || company == 0 || !goods.HasRow(c.RowId)) continue;
            int tab = c.SubCategory switch { 1 => 2, 2 => 0, 3 => 1, _ => 3 };
            foreach (var g in goods.GetRow(c.RowId))
                if (g.Item.RowId != 0 && g.CostGCSeals > 0 && g.Item.ValueNullable is { } i)
                    res.TryAdd(i.RowId, new Offer(i.RowId, i.Name.ExtractText(), (int)g.CostGCSeals, (int)g.RequiredGrandCompanyRank.RowId, c.Tier - 1, tab, (int)i.StackSize, i.IsUnique));
        }
        return stocks[company] = res;
    }

    // ---------------- what to buy ----------------

    /// <summary>The first thing on the list you can pay for and don't have enough of, and how many to buy at once. Null when there's nothing.</summary>
    /// <param name="spend">Seals that may go.</param>
    /// <param name="room">How many more of something fit in your bags.</param>
    public static (Offer Offer, int Count)? Next(IEnumerable<SealBuy> list, Dictionary<uint, Offer> stock, int spend, int rank, Func<uint, int> held, Func<Offer, int> room, ICollection<uint> skipped)
    {
        foreach (var b in list)
        {
            if (skipped.Contains(b.ItemId) || !stock.TryGetValue(b.ItemId, out var o) || rank < o.Rank) continue;
            int n = Math.Min(Math.Min(o.Unique ? Math.Min(1, b.Amount) : b.Amount, 65_000) - held(o.Item), spend / o.Price);
            n = Math.Min(n, Math.Min(o.Item == Venture ? 60_000 : 99, o.Stack));
            if (o.Item != Venture) n = Math.Min(n, room(o));
            if (n > 0) return (o, n);
        }
        return null;
    }

    private static unsafe byte Company => PlayerState.Instance()->GrandCompany;
    public static unsafe int Held => (int)InventoryManager.Instance()->GetCompanySeals(Company);
    public static unsafe int Most => (int)InventoryManager.Instance()->GetMaxCompanySeals(Company);
    /// <summary>Your rank is high enough to buy it.</summary>
    public static bool Allowed(Offer o) => Rank >= o.Rank;
    private static unsafe int Rank => PlayerState.Instance()->GetGrandCompanyRank();
    public static unsafe int Count(uint item) => InventoryManager.Instance()->GetInventoryItemCount(item);
    /// <summary>What your own company sells.</summary>
    public static Dictionary<uint, Offer> Mine => Stock(Company);

    private static readonly HashSet<uint> failed = [];
    private static bool gaveUp;
    public static bool GaveUp => gaveUp;
    /// <summary>What comes in right now was bought, so it isn't loot.</summary>
    public static bool Buying { get; private set; }
    /// <summary>Called once it has arrived and before Buying ends, so that goals can take note without counting it.</summary>
    public static System.Action? Arrived { get; set; }

    public static void Start()
    {
        failed.Clear();
        gaveUp = false;
    }

    private static int Room(Configuration cfg, Offer o)
    {
        // Runs stop when the bags are too full, so shopping never takes the last slots.
        int slots = Math.Max(0, Inventory.FreeSlots() - Math.Max(1, cfg.MinFreeSlots));
        int started = o.Stack <= 1 ? 0 : Inventory.InBags().Where(b => b.ItemId == o.Item && !Inventory.IsHighQuality(b)).Sum(b => Math.Max(0, o.Stack - b.Quantity));
        return started + slots * o.Stack;
    }

    private static (Offer Offer, int Count)? Next(Configuration cfg) =>
        gaveUp ? null : Next(cfg.SealList, Mine, Held - cfg.SealsKept, Rank, Count, o => Room(cfg, o), failed);

    /// <summary>There's something on the list that can be bought now.</summary>
    public static bool CanBuy(Configuration cfg) => Next(cfg) != null;

    /// <summary>It's time to go: you have enough seals, and something to buy.</summary>
    public static bool Due(Configuration cfg) => cfg.SpendSeals && Most > 0 && Held >= (long)Most * cfg.SealsFull / 100 && CanBuy(cfg);

    public static string? Problem(Configuration cfg) =>
        !cfg.SpendSeals ? null
        : TurnIn.NoCompany ? "You aren't in a Grand Company, so there are no seals to spend"
        : cfg.SealList.Count == 0 ? "Add something to buy with seals under Between runs > Grand Company, or turn that off"
        : Ipc.LifestreamInstalled ? null : "Spending seals needs the Lifestream plugin to get to your Grand Company";

    // ---------------- buying ----------------

    /// <summary>Goes there and buys everything it can. Returns how many purchases it made.</summary>
    public static async Task<int> Run(Configuration cfg, Protection protection, Action<string> status, CancellationToken ct)
    {
        if (!CanBuy(cfg)) return 0;
        await Wait.Must(() => GameUi.Ready && !GameUi.InCombat, 60_000, "Your character is busy", ct);
        int done = 0, spent = Held;
        try
        {
            await Open(status, ct);
            while (Next(cfg) is { } next)
            {
                status($"Buying {next.Count} × {next.Offer.Name}");
                var before = Inventory.Counts();
                Buying = true;
                bool bought;
                try
                {
                    bought = await Buy(next.Offer, next.Count, ct);
                    await Wait.Ms(600, ct);                              // it arrives a moment after it's paid for
                }
                finally
                {
                    if (Services.Framework.IsInFrameworkUpdateThread)
                    {
                        protection.Bought(before);
                        Arrived?.Invoke();
                    }
                    Buying = false;
                }
                if (bought) { done++; RunLog.Add($"Bought {next.Count} × {next.Offer.Name} with seals"); }
                else if (failed.Add(next.Offer.Item)) RunLog.Add($"Couldn't buy {next.Offer.Name} with seals. It's skipped until the next Start", LogKind.Warning);
            }
        }
        catch (RunStopped ex)
        {
            // Not worth ending the runs for.
            gaveUp = true;
            RunLog.Add(ex.Message + ". Spending seals is skipped until the next Start", LogKind.Warning);
        }
        finally { Shut(); }
        await Wait.For(() => { Shut(); return GameUi.Ready; }, 10_000, ct);
        if (done > 0) RunLog.Add($"Spent {spent - Held:N0} seals", LogKind.Detail);
        return done;
    }

    private static void Shut()
    {
        if (!Services.Framework.IsInFrameworkUpdateThread) return;
        if (GameUi.IsReady(Dialog)) { GameUi.YesNo(false); GameUi.Close(Dialog); }
        if (GameUi.IsReady(Window)) { GameUi.YesNo(false); GameUi.Close(Window); }
    }

    private static async Task Open(Action<string> status, CancellationToken ct)
    {
        uint npc = Quartermasters[Company];
        status("Going to your Grand Company");
        if (GameUi.Find(npc) == null) await Travel.ToGrandCompany(ct);
        await Wait.Must(() => GameUi.Find(npc) != null, 15_000, "Couldn't find the quartermaster", ct);
        // The officer is right next to them, and it's known that you can stand there.
        await Travel.WalkTo(TurnIn.Stand(Company), 2, "Couldn't reach the quartermaster", ct);
        if (GameUi.Find(npc) is { } q && Vector3.Distance(q.Position, GameUi.Position) > 5) await Travel.WalkTo(q.Position, 4, "Couldn't reach the quartermaster", ct);

        status("Opening the seal shop");
        long next = 0;
        await Wait.Must(() =>
        {
            if (GameUi.IsReady(Window)) return true;
            if (Pause.Now < next) return false;
            next = Pause.Now + 1000;
            if (!GameUi.ClickTalk() && GameUi.Ready && GameUi.Find(npc) is { } o) GameUi.Interact(o);
            return false;
        }, 20_000, "The seal shop didn't open", ct);
        await Wait.Ms(500, ct);
    }

    private readonly record struct Row(int Index, uint Item, int Price, uint Icon, int Rank, bool Stacks, bool Asks);

    private static unsafe int Page()
    {
        var a = GameUi.Get(Window);
        return a == null || a->AtkValuesCount < 3 ? -1 : (int)a->AtkValues[2].UInt;
    }

    private static unsafe Row? Find(uint item)
    {
        var a = GameUi.Get(Window);
        if (a == null || a->AtkValuesCount < 517) return null;
        var v = a->AtkValues;
        for (int i = 0; i < Math.Min(50u, v[1].UInt); i++)
            if (v[317 + i].UInt == item) return new Row(i, item, (int)v[67 + i].UInt, v[167 + i].UInt, (int)v[417 + i].UInt, v[267 + i].Byte != 0, v[467 + i].Byte != 0);
        return null;
    }

    private static unsafe void ClickTab(uint node)
    {
        var a = GameUi.Get(Window);
        var n = a == null ? null : a->GetNodeById(node);
        var radio = n == null ? null : n->GetAsAtkComponentRadioButton();
        if (radio != null) radio->ClickRadioButton(a);
    }

    private static async Task<bool> Buy(Offer o, int count, CancellationToken ct)
    {
        await Wait.Must(() => GameUi.IsReady(Window), 5000, "The seal shop closed", ct);
        if (Page() != o.Page)
        {
            ClickTab(37 + (uint)o.Page);
            if (!await Wait.For(() => Page() == o.Page, 4000, ct)) return false;
            await Wait.Ms(500, ct);
        }
        if (Find(o.Item) == null)
        {
            ClickTab(44 + (uint)o.Tab);
            if (!await Wait.For(() => Find(o.Item) != null, 4000, ct)) return false;
            await Wait.Ms(500, ct);
        }
        // The window has the last word on what it costs.
        if (Find(o.Item) is not { } row || row.Price != o.Price) return false;

        int seals = Held, total = count * o.Price;
        if (total > seals) return false;
        Ask(row, count);
        long next = Pause.Now + 400;
        bool wrong = false, set = false;
        bool paid = await Wait.For(() =>
        {
            if (Held <= seals - total) return true;
            if (wrong || Pause.Now < next) return wrong;
            next = Pause.Now + 400;
            if (GameUi.IsReady("SelectYesno"))
            {
                var question = GameUi.Question();
                if (About(question, total) || CantWear(question)) GameUi.YesNo(true);
                else
                {
                    RunLog.Add("The seal shop asked something else, so the answer was no: " + question, LogKind.Warning);
                    GameUi.YesNo(false);
                    wrong = true;
                }
            }
            else if (GameUi.IsReady(Dialog))
            {
                // Once to fill in the number, and once more to see that it's there before going on.
                if (!set || Amount() != count) { SetAmount(count); set = true; }
                else GameUi.Click(Dialog, 17);
            }
            return false;
        }, 10_000, ct);
        if (paid && !wrong) return true;
        GameUi.YesNo(false);
        GameUi.Close(Dialog);
        await Wait.Ms(500, ct);
        return Held <= seals - total;
    }

    private static void Ask(Row r, int count)
    {
        object none = Callback.ZeroAtkValue;
        bool allowed = Rank >= r.Rank;
        if (r.Item == Venture) GameUi.Fire(Window, 0, r.Index, 1, none, allowed, r.Asks, r.Item, r.Icon, (uint)r.Price);
        else GameUi.Fire(Window, 0, r.Index, r.Stacks ? count : 1, none, allowed, r.Asks, none, none, none);
    }

    /// <summary>The question names the price, whatever the language.</summary>
    public static bool About(string question, int total)
    {
        // Thousands can be split by a comma, a point or a space, so those go first.
        var text = System.Text.RegularExpressions.Regex.Replace(question, @"(?<=\d)[\s.,’'\u00A0\u202F](?=\d{3}(?!\d))", "");
        return System.Text.RegularExpressions.Regex.IsMatch(text, $@"(?<!\d){total}(?!\d)");
    }

    private static bool CantWear(string question)
    {
        static string Plain(string s) => string.Concat(s.Where(c => !char.IsWhiteSpace(c)));
        var sheet = Services.Data.GetExcelSheet<Addon>();
        return question.Length > 0 && new uint[] { 2436, 11502 }.Any(r => Plain(sheet.GetRow(r).Text.ExtractText()) == Plain(question));
    }

    private static unsafe AtkComponentNumericInput* Input()
    {
        var a = GameUi.Get(Dialog);
        if (a == null || a->UldManager.NodeListCount <= 8) return null;
        var n = a->UldManager.NodeList[8];
        var c = n == null || (ushort)n->Type < 1000 ? null : n->GetComponent();
        return c != null && c->GetComponentType() == ComponentType.NumericInput ? (AtkComponentNumericInput*)c : null;
    }

    private static unsafe int Amount() => Input() is var i && i != null ? i->Value : -1;
    private static unsafe void SetAmount(int n) { var i = Input(); if (i != null) i->SetValue(n); }
}