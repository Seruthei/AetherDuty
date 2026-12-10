using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using AetherDuty.Cleanup;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game.UI;

namespace AetherDuty.Game;

/// <summary>Puts gear away in an inn room: in the armoire, or in the glamour dresser with the GlamourLog plugin.</summary>
internal static class Storage
{
    private const uint DresserQuest = 68553;
    private static readonly HashSet<uint> Armoires = [2001405, 2001406, 2001407, 2005630, 2007709], Dressers = [2009439];

    private static Dictionary<uint, uint>? cabinet;
    private static readonly HashSet<uint> refused = [];
    private static bool gaveUp, dresserDone;

    public static bool GaveUp => gaveUp || refused.Count > 0;
    public static void Start()
    {
        gaveUp = dresserDone = false;
        refused.Clear();
    }

    public static string? Problem(Configuration cfg)
    {
        if (!cfg.StoreArmoire && !cfg.StoreDresser) return null;
        if (!Ipc.LifestreamInstalled) return "Storing gear needs the Lifestream plugin to get to an inn";
        if (!cfg.StoreDresser) return null;
        if (!Ipc.GlamourLogInstalled) return "Storing gear in the glamour dresser needs the GlamourLog plugin";
        return FFXIVClientStructs.FFXIV.Client.Game.QuestManager.IsQuestComplete(DresserQuest) ? null : "The glamour dresser isn't unlocked on this character";
    }

    /// <summary>Which armoire entry an item has, or 0. Row 0 of the sheet is a real item, so rows are kept one higher.</summary>
    private static uint Entry(uint item)
    {
        cabinet ??= Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Cabinet>().Where(c => c.Item.RowId != 0).DistinctBy(c => c.Item.RowId).ToDictionary(c => c.Item.RowId, c => c.RowId + 1);
        return cabinet.GetValueOrDefault(item);
    }

    private static unsafe bool Loaded => UIState.Instance()->Cabinet.IsCabinetLoaded();
    /// <summary>Only known once the armoire has been opened since logging in.</summary>
    private static unsafe bool Stored(uint entry) => Loaded && UIState.Instance()->Cabinet.IsItemInCabinet(entry - 1);
    private static unsafe void Store(uint entry) => UIState.Instance()->Cabinet.StoreCabinetItem(entry - 1);

    private static bool Fits(Configuration cfg, Protection p, uint item, HashSet<uint> sets) =>
        !refused.Contains(item) && !sets.Contains(item) && !cfg.Goals.Exists(g => g.ItemId == item) && Entry(item) is not 0 and var e && !Stored(e) &&
        !Inventory.HasPersonalCopy(item) && (!cfg.OnlyThisDutysLoot || p.Added(item) > 0);

    private static List<uint> ForArmoire(Configuration cfg, Protection p) =>
        Inventory.GearsetItems() is { } sets ? Inventory.InBags().Select(b => b.ItemId).Distinct().Where(i => Fits(cfg, p, i, sets)).ToList() : [];

    public static async Task Run(Configuration cfg, Protection protection, Action<string> status, CancellationToken ct)
    {
        if (gaveUp) return;
        try
        {
            if (cfg.StoreArmoire && ForArmoire(cfg, protection) is { Count: > 0 } going)
            {
                // Gear you've worn is repaired first, so it isn't left out for being worn.
                await Upkeep.RepairBeforeStoring(cfg, going.Contains, status, ct);
                await UseArmoire(cfg, protection, status, ct);
            }
            if (cfg.StoreDresser) await Upkeep.RepairBeforeStoring(cfg, Ipc.GlamourStorable, status, ct);
            // What GlamourLog leaves behind would be offered again every run, so it's only asked when there's something new.
            if (cfg.StoreDresser && (!dresserDone || Inventory.InBags().Any(b => protection.Added(b.ItemId) > 0 && Ipc.GlamourStorable(b.ItemId))))
                await UseDresser(status, ct);
        }
        catch (RunStopped ex)
        {
            gaveUp = true;
            RunLog.Add(ex.Message + ". Storing is skipped until the next Start", LogKind.Warning);
        }
        finally
        {
            if (Services.Framework.IsInFrameworkUpdateThread) CloseAll();
        }
        await Wait.For(() => { CloseAll(); return GameUi.Ready; }, 10_000, ct);
    }

    private static void CloseAll()
    {
        foreach (var w in new[] { "Cabinet", "MiragePrismPrismBoxCrystallize", "MiragePrismPrismBox" }) GameUi.Close(w);
        if (Opened) GameUi.Close("SelectString");
        if (GameUi.Ready) Opened = false;
    }

    private static bool Opened;

    private static IGameObject? Near(HashSet<uint> ids) => Services.ObjectTable.Where(o => ids.Contains(o.BaseId) && o.IsTargetable).MinBy(o => Vector3.Distance(o.Position, GameUi.Position));

    private static async Task GoTo(HashSet<uint> ids, string what, CancellationToken ct)
    {
        await Wait.Must(() => GameUi.Ready && !GameUi.InCombat, 60_000, "Your character is busy", ct);
        if (Near(ids) == null) await Travel.To(WaitPlace.Inn, ct);
        await Wait.Must(() => Near(ids) != null, 10_000, $"Couldn't find {what}", ct);
        await Travel.WalkTo(Near(ids)!.Position, 3, $"Couldn't reach {what}", ct);
        Opened = true;
    }

    private static async Task UseArmoire(Configuration cfg, Protection protection, Action<string> status, CancellationToken ct)
    {
        status("Going to the armoire");
        await GoTo(Armoires, "an armoire", ct);
        long next = 0;
        await Wait.Must(() =>
        {
            if (GameUi.IsReady("Cabinet") && Loaded) return true;
            if (Pause.Now < next) return false;
            next = Pause.Now + 1000;
            if (GameUi.ClickTalk() || GameUi.SelectString(0)) return false;
            if (GameUi.Ready && Near(Armoires) is { } o) GameUi.Interact(o);
            return false;
        }, 20_000, "The armoire didn't open", ct);
        await Wait.Ms(700, ct);
        // Now that it's open, what's already in there drops out.
        while (ForArmoire(cfg, protection).FirstOrDefault() is not 0 and var item)
        {
            status($"Storing {Inventory.Name(item)}");
            int before = Inventory.Counts().GetValueOrDefault(item);
            Store(Entry(item));
            if (!await Wait.For(() => Inventory.Counts().GetValueOrDefault(item) < before, 4000, ct))
            {
                refused.Add(item);
                RunLog.Add($"The armoire didn't take {Inventory.Name(item)}", LogKind.Warning);
            }
            await Wait.Ms(500, ct);
        }
        CloseAll();
        await Wait.For(() => { CloseAll(); return GameUi.Ready; }, 10_000, ct);
    }

    private static async Task UseDresser(Action<string> status, CancellationToken ct)
    {
        dresserDone = true;
        status("Going to the glamour dresser");
        await GoTo(Dressers, "a glamour dresser", ct);
        long next = 0;
        await Wait.Must(() =>
        {
            if (GameUi.IsReady("MiragePrismPrismBoxCrystallize") || GameUi.IsReady("MiragePrismPrismBox")) return true;
            if (Pause.Now < next) return false;
            next = Pause.Now + 1000;
            if (GameUi.Ready && Near(Dressers) is { } o) GameUi.Interact(o);
            return false;
        }, 20_000, "The glamour dresser didn't open", ct);
        await Wait.Ms(1000, ct);
        status("Waiting for GlamourLog");
        if (!Ipc.GlamourStoreAll()) { RunLog.Add("GlamourLog had nothing to store"); return; }
        await Wait.For(() => Ipc.GlamourBusy, 3000, ct);
        await Wait.Must(() => !Ipc.GlamourBusy, 300_000, "GlamourLog didn't finish in five minutes", ct);
    }
}