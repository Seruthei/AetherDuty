using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using AetherDuty.Game;
using ECommons.Automation;
using ECommons.Automation.UIInput;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using Lumina.Excel;

namespace AetherDuty.Cleanup;

/// <summary>Expert Delivery at your Grand Company, one piece at a time.</summary>
internal static class TurnIn
{
    // Personnel officers: object ID and somewhere to stand in front of them.
    private static readonly Dictionary<byte, (uint Npc, Vector3 Stand)> Officers = new()
    {
        [1] = (1002388, new(92.75f, 40.28f, 75.47f)),
        [2] = (1002394, new(-67.46f, -0.50f, -8.16f)),
        [3] = (1002391, new(-141.44f, 4.11f, -106.13f)),
    };

    // The delivery list keeps its rows in an array on the window (layout found in AutoRetainer, BSD-3, (c) 2023 Puni.sh).
    // Nothing is handed over on the strength of these alone: the reward window has to name the same item.
    private const int RowsPointer = 648, RowSize = 152, RowSeals = 120, RowItem = 132;

    public static unsafe bool NoCompany => !Officers.ContainsKey(PlayerState.Instance()->GrandCompany);

    /// <summary>Why turn-ins can't work on this character, or null.</summary>
    public static unsafe string? Problem()
    {
        var gc = PlayerState.Instance()->GrandCompany;
        if (!Officers.ContainsKey(gc)) return "You aren't in a Grand Company";
        if (PlayerState.Instance()->GetGrandCompanyRank() < 6) return "Expert Delivery needs the rank of Sergeant Second Class";
        return Ipc.LifestreamInstalled ? null : "Turn-ins need the Lifestream plugin to get to your Grand Company";
    }

    private static unsafe int SealRoom()
    {
        var gc = PlayerState.Instance()->GrandCompany;
        var inv = InventoryManager.Instance();
        return (int)inv->GetMaxCompanySeals(gc) - (int)inv->GetCompanySeals(gc);
    }

    public static Vector3 Stand(byte company) => Officers[company].Stand;

    /// <summary>What the officer didn't take, so that nobody goes there again just for that.</summary>
    private static readonly HashSet<uint> notTaken = [];
    private static bool saidFull;

    public static void Start()
    {
        notTaken.Clear();
        saidFull = false;
    }

    /// <summary>Seals for a piece, with the most a bonus can add.</summary>
    private static int Worth(uint id) =>
        Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(id) is { } i && Services.Data.GetExcelSheet<Lumina.Excel.Sheets.GCSupplyDutyReward>().GetRowOrDefault(i.LevelItem.RowId) is { } r
            ? (int)Math.Ceiling(r.SealsExpertDelivery * 1.2) : 0;

    /// <summary>There's something to turn in, and room for its seals, or a way to make room.</summary>
    public static bool Worthwhile(Configuration cfg, Protection p)
    {
        var gear = p.ToTurnIn().Select(b => b.ItemId).Where(id => !notTaken.Contains(id)).ToList();
        if (gear.Count == 0) return false;
        int room = SealRoom();
        if (gear.Exists(id => Worth(id) <= room) || cfg.SpendSeals && Seals.CanBuy(cfg)) return true;
        if (!saidFull) RunLog.Add("There's gear to turn in, but no room for more seals", LogKind.Warning);
        saidFull = true;
        return false;
    }

    /// <summary>Turns in everything that may go. When seals are full it spends some, if you want that, and carries on.</summary>
    public static async Task<int> Run(Configuration cfg, Protection protection, Action<string> status, CancellationToken ct)
    {
        if (Problem() is { } why) { status(why); return 0; }
        int total = 0;
        while (true)
        {
            var (done, full) = await Deliver(protection, status, ct);
            total += done;
            if (!full || !cfg.SpendSeals || !Seals.CanBuy(cfg)) return total;
            if (await Seals.Run(cfg, protection, status, ct) == 0) return total;
        }
    }

    /// <returns>How many pieces went, and whether some are left because there's no room for their seals.</returns>
    private static async Task<(int Done, bool Full)> Deliver(Protection protection, Action<string> status, CancellationToken ct)
    {
        var (npc, stand) = Officers[Company()];

        status("Going to your Grand Company");
        if (GameUi.Find(npc) == null) await Travel.ToGrandCompany(ct);
        await Wait.Must(() => GameUi.Find(npc) != null, 15_000, "Couldn't find the personnel officer", ct);
        await Travel.WalkTo(stand, 2, "Couldn't reach the personnel officer", ct);

        status("Opening Expert Delivery");
        var menu = MenuText();
        long nextTry = 0;
        await Wait.Must(() =>
        {
            if (GameUi.IsReady("GrandCompanySupplyList")) return true;
            if (Pause.Now < nextTry) return false;
            nextTry = Pause.Now + 800;
            if (GameUi.ClickTalk() || GameUi.SelectString(menu)) return false;
            if (GameUi.Ready && GameUi.Find(npc) is { } o) GameUi.Interact(o);
            return false;
        }, 20_000, "The delivery list didn't open", ct);

        int done = 0;
        bool full = false;
        var refused = new HashSet<uint>();
        try
        {
            while (true)
            {
                await Wait.Must(() => GameUi.IsReady("GrandCompanySupplyList") && !GameUi.IsReady("GrandCompanySupplyReward"), 15_000, "The delivery list closed", ct);
                await Wait.Ms(500, ct);
                if (!OnExpertTab()) { ClickExpertTab(); await Wait.Must(OnExpertTab, 5000, "Couldn't open the Expert Delivery tab", ct); await Wait.Ms(700, ct); }

                bool loaded = await Wait.For(Loaded, 5000, ct);
                var allowed = protection.ToTurnIn().Select(i => i.ItemId).ToHashSet();
                int room = SealRoom();
                (int Index, uint Item, int Seals) none = (-1, 0, 0);
                var row = Rows().FirstOrDefault(r => allowed.Contains(r.Item) && !refused.Contains(r.Item) && r.Seals <= room, none);
                if (row.Index < 0)
                {
                    var listed = Rows().Select(r => r.Item).ToHashSet();
                    full = Rows().Exists(r => allowed.Contains(r.Item) && !refused.Contains(r.Item) && r.Seals > room);
                    var left = allowed.Where(id => refused.Contains(id) || loaded && !listed.Contains(id)).Where(notTaken.Add).ToList();
                    if (left.Count > 0) RunLog.Add("The Grand Company didn't take " + string.Join(", ", left.Select(Inventory.Name)), LogKind.Warning);
                    break;
                }

                var name = Inventory.Name(row.Item);
                status($"Turning in {name}");
                int before = Inventory.Counts().GetValueOrDefault(row.Item);
                Pick(row.Index);
                await Wait.For(() => GameUi.IsReady("GrandCompanySupplyReward") || (GameUi.IsReady("SelectYesno") && GameUi.ShowsText("SelectYesno", name) && GameUi.YesNo(true) && false), 5000, ct);
                await Wait.Ms(200, ct);
                if (!GameUi.ShowsText("GrandCompanySupplyReward", name) || protection.WhyNotTurnedIn(row.Item) != null)
                {
                    // Not the item we asked for (or it was just marked as kept): back out.
                    GameUi.YesNo(false);
                    GameUi.Close("GrandCompanySupplyReward");
                    refused.Add(row.Item);
                    await Wait.Ms(500, ct);
                    continue;
                }
                HandOver();
                if (await Wait.For(() => Inventory.Counts().GetValueOrDefault(row.Item) < before, 6000, ct)) done++;
                else refused.Add(row.Item);
            }
        }
        finally
        {
            GameUi.Close("GrandCompanySupplyReward");
            GameUi.Close("GrandCompanySupplyList");
        }
        await Wait.For(() => { if (GameUi.IsReady("SelectString")) GameUi.Close("SelectString"); return GameUi.Ready; }, 10_000, ct);
        return (done, full);
    }

    private static unsafe byte Company() => PlayerState.Instance()->GrandCompany;

    /// <summary>The officer's menu entry in the game's own language.</summary>
    private static unsafe string MenuText()
    {
        var row = Services.Data.Excel.GetSheet<RawRow>(name: "custom/000/ComDefGrandCompanyOfficer_00073").GetRowOrDefault(69);
        var text = row?.ReadStringColumn(1).ExtractText() ?? "";
        return text.Length > 0 ? text : throw new RunStopped("Couldn't read the officer's menu text");
    }

    private static unsafe AddonGrandCompanySupplyList* List() => (AddonGrandCompanySupplyList*)GameUi.Get("GrandCompanySupplyList");
    private static unsafe bool Loaded() => List() != null && List()->AtkUnitBase.AtkValuesCount > 6 && List()->AtkUnitBase.AtkValues[0].UInt == 2;
    private static unsafe bool OnExpertTab() => List() != null && List()->SelectedTab == 2;
    private static unsafe void ClickExpertTab() => List()->ExpertDeliveryRadioButton->ClickRadioButton(&List()->AtkUnitBase);
    private static unsafe void Pick(int index) => Callback.Fire(&List()->AtkUnitBase, true, 1, index, Callback.ZeroAtkValue);
    private static unsafe void HandOver() => new AddonMaster.GrandCompanySupplyReward(GameUi.Get("GrandCompanySupplyReward")).Deliver();

    private static unsafe List<(int Index, uint Item, int Seals)> Rows()
    {
        var res = new List<(int, uint, int)>();
        var a = List();
        if (a == null || a->AtkUnitBase.AtkValuesCount <= 6) return res;
        uint count = a->AtkUnitBase.AtkValues[6].UInt;
        var rows = *(byte**)((byte*)a + RowsPointer);
        if (rows == null || count > 400) return res;
        for (int i = 0; i < count; i++)
        {
            var r = rows + i * RowSize;
            res.Add((i, *(uint*)(r + RowItem) % 1_000_000, *(int*)(r + RowSeals)));
        }
        return res;
    }
}
