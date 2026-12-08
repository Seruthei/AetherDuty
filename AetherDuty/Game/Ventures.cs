using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ECommons.Automation.UIInput;
using ECommons.UIHelpers.AddonMasterImplementations;
using ECommons.UIHelpers.AtkReaderImplementations;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using Action = System.Action;

namespace AetherDuty.Game;

/// <summary>
/// AetherDuty's own work at a summoning bell: collects ventures, sends retainers out again, and can take their gil and give them
/// duplicates. The menu texts and windows were found through AutoRetainer. Retainers' names stay out of the log.
/// </summary>
internal static class Ventures
{
    /// <param name="Done">When the venture is over, in Unix time.</param>
    public readonly record struct Retainer(ulong Id, string Name, uint Venture, long Done, uint Gil, bool Available);

    private const int MostGil = 999_999_999;

    private static readonly HashSet<ulong> failed = [];
    private static bool looked;

    public static void Start()
    {
        failed.Clear();
        looked = false;
    }

    /// <summary>In the order of the game's list. Null until you've been at a bell since logging in: the game doesn't know them before that.</summary>
    public static unsafe List<Retainer>? All()
    {
        var m = RetainerManager.Instance();
        if (m == null || !m->IsReady) return null;
        var res = new List<Retainer>();
        for (uint i = 0; i < 10; i++)
        {
            var r = m->GetRetainerBySortedIndex(i);
            if (r != null && r->RetainerId != 0 && r->NameString.Length > 0) res.Add(new Retainer(r->RetainerId, r->NameString, r->VentureId, r->VentureComplete, r->Gil, r->Available));
        }
        return res;
    }

    /// <summary>Whether there's something to do for a retainer.</summary>
    public static bool Due(Retainer r, Configuration cfg, long now, int coins) =>
        r.Available && !cfg.RetainersOut.Contains(r.Id) && (r.Venture != 0 ? r.Done <= now : cfg.Ventures == VentureMode.Quick && coins >= 2);

    private static Retainer? Next(Configuration cfg) =>
        All()?.Where(r => !failed.Contains(r.Id) && Due(r, cfg, Now, Coins)).Select(r => (Retainer?)r).FirstOrDefault();

    /// <summary>The game's clock, which is what ventures go by. Your PC's can be off.</summary>
    private static long Now => FFXIVClientStructs.FFXIV.Client.System.Framework.Framework.GetServerTime() is var t and > 0 ? t : DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    private static int Coins => Cleanup.Seals.Count(Cleanup.Seals.Venture);

    /// <summary>Worth a trip. The first one after logging in finds out who's back.</summary>
    public static bool Ready(Configuration cfg) => All() == null ? !looked : Next(cfg) != null;

    // ---------------- at the bell ----------------

    /// <param name="hush">Keeps AutoRetainer out of it. Again for each retainer, since a pause lets it go.</param>
    /// <summary>With you next to a bell. Returns how many retainers were seen to.</summary>
    public static async Task<int> Work(Configuration cfg, Action ring, Action hush, Action<string> status, CancellationToken ct)
    {
        looked = true;
        hush();
        status("Calling your retainers");
        long next = 0;
        await Wait.Must(() =>
        {
            if (GameUi.IsReady("RetainerList")) return true;
            if (Pause.Now < next) return false;
            next = Pause.Now + 1500;
            if (!GameUi.ClickTalk() && GameUi.Ready) ring();
            return false;
        }, 20_000, "The retainer list didn't open", ct);
        await Wait.Must(() => All() != null, 10_000, "Couldn't read your retainers", ct);

        int done = 0;
        while (Next(cfg) is { } r)
        {
            if (Inventory.FreeSlots() < 2) { RunLog.Add("Your bags are too full to collect from more retainers", LogKind.Warning); break; }
            status($"Retainer {done + 1}");
            hush();
            // Whatever happens, it isn't tried again and again.
            failed.Add(r.Id);
            await Serve(cfg, r, ct);
            failed.Remove(r.Id);
            if (Next(cfg)?.Id == r.Id) { failed.Add(r.Id); RunLog.Add("One of your retainers couldn't be sent out", LogKind.Warning); }
            else done++;
        }
        return done;
    }

    private static async Task Serve(Configuration cfg, Retainer r, CancellationToken ct)
    {
        await Wait.Must(() => GameUi.IsReady("RetainerList"), 10_000, "The retainer list closed", ct);
        await Wait.Ms(500, ct);
        if (!Call(r.Name)) throw new RunStopped("Couldn't find one of your retainers in the list");
        await Menu("Your retainer didn't come", ct);
        if (Selected() != r.Id) throw new RunStopped("Another retainer came than the one that was called");

        bool sent = false;
        if (r.Venture != 0)
        {
            await Choose(Text(2385), "RetainerTaskResult", "The venture report didn't open", ct);
            await Wait.Ms(400, ct);
            // Without the ventures to pay for it the button stays off, and then it's only collected.
            bool again = cfg.Ventures == VentureMode.Same && Coins >= Cost(r.Venture) && await Wait.For(CanReassign, 2500, ct);
            if (again)
            {
                Reassign();
                sent = await Assign(ct);
            }
            else
            {
                if (cfg.Ventures == VentureMode.Same) RunLog.Add("There aren't enough ventures to send a retainer out again", LogKind.Warning);
                await Wait.Must(CanConfirm, 5000, "Couldn't collect from your retainer", ct);
                Confirm();
            }
            await Menu("The retainer's menu didn't come back", ct);
        }
        if (!sent && cfg.Ventures == VentureMode.Quick && Coins >= 2)
        {
            await Wait.Must(() => GameUi.SelectString(Text(2386)), 5000, "Couldn't assign a venture", ct);
            await Wait.Ms(500, ct);
            // It's only there once the retainer is experienced enough.
            if (await Wait.For(() => GameUi.SelectString(QuickText()), 4000, ct)) await Assign(ct);
            else RunLog.Add("One of your retainers can't do quick ventures yet", LogKind.Warning);
            await Menu("The retainer's menu didn't come back", ct);
        }
        if (cfg.TakeGil) await Gil(ct);
        if (cfg.EntrustDuplicates) await Duplicates(ct);

        long next = 0;
        await Wait.Must(() =>
        {
            if (GameUi.IsReady("RetainerList")) return true;
            if (Pause.Now < next) return false;
            next = Pause.Now + 700;
            if (!GameUi.ClickTalk()) GameUi.SelectString(Text(2383));
            return false;
        }, 15_000, "Couldn't send your retainer away", ct);
    }

    /// <summary>Waits for the retainer's own menu, which is the one that can be quit.</summary>
    private static async Task Menu(string orElse, CancellationToken ct)
    {
        long next = 0, back = Pause.Now + 5000;
        await Wait.Must(() =>
        {
            if (HasEntry(Text(2383)) && HasEntry(First(2379))) return true;
            if (Pause.Now < next) return false;
            next = Pause.Now + 400;
            // Some other menu, such as the kinds of ventures: go back.
            if (!GameUi.ClickTalk() && Pause.Now > back && GameUi.IsReady("SelectString")) { GameUi.Close("SelectString"); back = Pause.Now + 3000; }
            return false;
        }, 20_000, orElse, ct);
        await Wait.Ms(400, ct);
    }

    private static async Task Choose(string text, string window, string orElse, CancellationToken ct)
    {
        long next = 0;
        await Wait.Must(() =>
        {
            if (GameUi.IsReady(window)) return true;
            if (Pause.Now < next) return false;
            next = Pause.Now + 2000;
            if (!GameUi.ClickTalk()) GameUi.SelectString(text);
            return false;
        }, 10_000, orElse, ct);
    }

    private static async Task<bool> Assign(CancellationToken ct)
    {
        // The window fills in a moment after it opens.
        if (await Wait.For(() => GameUi.IsReady("RetainerTaskAsk"), 8000, ct))
        {
            await Wait.Ms(800, ct);
            if (await Wait.For(CanAssign, 4000, ct))
            {
                SendOut();
                if (await Wait.For(() => !GameUi.IsReady("RetainerTaskAsk"), 5000, ct)) return true;
            }
            if (GameUi.IsReady("RetainerTaskAsk")) Return();
        }
        if (GameUi.IsReady("RetainerTaskResult")) Confirm();
        RunLog.Add("A venture couldn't be assigned", LogKind.Warning);
        return false;
    }

    private static async Task Gil(CancellationToken ct)
    {
        long gil = Math.Min(TheirGil(), MostGil - (long)MyGil());
        if (gil <= 0) return;
        try
        {
            await Choose(First(2379), "Bank", "Couldn't get at your retainer's gil", ct);
            await Wait.Ms(500, ct);
            GameUi.Fire("Bank", 3, (uint)gil);
            await Wait.Ms(500, ct);
            uint before = MyGil();
            Proceed();
            if (await Wait.For(() => MyGil() > before, 5000, ct)) RunLog.Add($"Took {gil:N0} gil from a retainer", LogKind.Detail);
            else RunLog.Add("A retainer's gil stayed where it was", LogKind.Warning);
        }
        finally { if (Services.Framework.IsInFrameworkUpdateThread) GameUi.Close("Bank"); }
        await Menu("The retainer's menu didn't come back", ct);
    }

    private static string Bags => GameUi.IsReady("InventoryRetainerLarge") ? "InventoryRetainerLarge" : "InventoryRetainer";

    private static async Task Duplicates(CancellationToken ct)
    {
        long next = 0;
        await Wait.Must(() =>
        {
            if (GameUi.IsReady(Bags)) return true;
            if (Pause.Now < next) return false;
            next = Pause.Now + 2000;
            if (!GameUi.ClickTalk()) GameUi.SelectString(First(2378));
            return false;
        }, 10_000, "Your retainer's bags didn't open", ct);
        await Wait.Ms(700, ct);
        GameUi.Fire(Bags, 0);
        // It doesn't open when there's nothing to give.
        if (await Wait.For(() => GameUi.IsReady("RetainerItemTransferList"), 2500, ct))
        {
            await Wait.Ms(400, ct);
            if (ClickPart("RetainerItemTransferList", 3)) await Wait.For(() => ClickPart("RetainerItemTransferProgress", 2, Text(13530)), 30_000, ct);
            else GameUi.Close("RetainerItemTransferList");
            await Wait.Ms(500, ct);
        }
        CloseBags();
        await Menu("The retainer's menu didn't come back", ct);
    }

    // ---------------- windows ----------------

    private static unsafe ulong Selected() => RetainerManager.Instance()->LastSelectedRetainerId;
    private static unsafe uint MyGil() => InventoryManager.Instance()->GetGil();
    private static unsafe uint TheirGil() => RetainerManager.Instance()->GetActiveRetainer() is var r && r != null ? r->Gil : 0;
    private static unsafe void CloseBags() => AgentModule.Instance()->GetAgentByInternalId(AgentId.Retainer)->Hide();
    private static unsafe void Proceed() { if (GameUi.IsReady("Bank")) new AddonMaster.Bank(GameUi.Get("Bank")).Proceed(); }
    private static unsafe void Return() => new AddonMaster.RetainerTaskAsk(GameUi.Get("RetainerTaskAsk")).Return();

    private static unsafe bool Call(string name)
    {
        if (!GameUi.IsReady("RetainerList")) return false;
        var a = GameUi.Get("RetainerList");
        int i = new ReaderRetainerList(a).Retainers.FindIndex(r => r.Name == name);
        var rows = new AddonMaster.RetainerList(a).Retainers;
        return i >= 0 && i < rows.Length && rows[i].Select();
    }

    private static unsafe bool HasEntry(string text) =>
        text.Length > 0 && GameUi.IsReady("SelectString") && new AddonMaster.SelectString(GameUi.Get("SelectString")).Entries.Any(e => e.Text.Contains(text, StringComparison.OrdinalIgnoreCase));

    private static unsafe bool CanReassign() => GameUi.IsReady("RetainerTaskResult") && ((AddonRetainerTaskResult*)GameUi.Get("RetainerTaskResult"))->ReassignButton->IsEnabled;
    private static unsafe bool CanConfirm() => GameUi.IsReady("RetainerTaskResult") && ((AddonRetainerTaskResult*)GameUi.Get("RetainerTaskResult"))->ConfirmButton->IsEnabled;
    private static unsafe bool CanAssign() => GameUi.IsReady("RetainerTaskAsk") && ((AddonRetainerTaskAsk*)GameUi.Get("RetainerTaskAsk"))->AssignButton->IsEnabled;
    private static unsafe void Reassign() => new AddonMaster.RetainerTaskResult(GameUi.Get("RetainerTaskResult")).Reassign();
    private static unsafe void Confirm() => new AddonMaster.RetainerTaskResult(GameUi.Get("RetainerTaskResult")).Confirm();
    private static unsafe void SendOut() => new AddonMaster.RetainerTaskAsk(GameUi.Get("RetainerTaskAsk")).Assign();

    /// <summary>Clicks a button by its place in the window, if it's there, on, and says what it should.</summary>
    private static unsafe bool ClickPart(string window, int index, string says = "")
    {
        if (!GameUi.IsReady(window)) return false;
        var a = GameUi.Get(window);
        if (a->UldManager.NodeListCount <= index) return false;
        var n = a->UldManager.NodeList[index];
        if (n == null || !n->IsVisible() || (ushort)n->Type < 1000) return false;
        var c = n->GetComponent();
        if (c == null || c->GetComponentType() != ComponentType.Button) return false;
        var b = (AtkComponentButton*)c;
        if (!b->IsEnabled || says.Length > 0 && (b->ButtonTextNode == null || b->ButtonTextNode->NodeText.ToString() != says)) return false;
        b->ClickAddonButton(a);
        return true;
    }

    // ---------------- texts, in the game's own language ----------------

    private static int Cost(uint venture) => Services.Data.GetExcelSheet<RetainerTask>().GetRowOrDefault(venture)?.VentureCost ?? 2;
    private static string Text(uint row) => Services.Data.GetExcelSheet<Addon>().GetRow(row).Text.ExtractText();

    /// <summary>The part before the first number the game fills in.</summary>
    private static string First(uint row)
    {
        foreach (var p in Services.Data.GetExcelSheet<Addon>().GetRow(row).Text)
            if (p.Type == Lumina.Text.ReadOnly.ReadOnlySePayloadType.Text) return System.Text.Encoding.UTF8.GetString(p.Body.Span);
        return "";
    }

    private static string QuickText() => Services.Data.Excel.GetSheet<RawRow>(name: "custom/000/CmnDefRetainerCall_00010").GetRowOrDefault(402)?.ReadStringColumn(1).ExtractText() ?? "";
}