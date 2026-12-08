using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using ECommons.Automation;

namespace AetherDuty.Game;

/// <summary>Goes to a summoning bell and sends your retainers out again, or lets AutoRetainer do that.</summary>
internal static class Retainers
{
    // Every object called "summoning bell". Inn rooms have one, and so do the cities and many houses.
    private static readonly HashSet<uint> Bells = [2000072, 2000401, 2000403, 2000439, 2000441, 2000661, 2001271, 2001358, 2006565, 2010284, 2014985, 2015131];

    /// <summary>One in each city, from the game's maps: the easiest to get to from where you arrive.</summary>
    public static readonly Spot[] Cities =
    [
        At(129, 2000401, -123.87f, 18.02f, 21.49f), At(133, 2000401, 160.24f, 15.70f, -136.35f), At(131, 2000401, 148.94f, 4.00f, -44.18f), At(156, 2000441, 11.00f, 29.00f, -734.55f),
        At(419, 2000401, -151.14f, -12.63f, -11.76f), At(478, 2000441, 34.78f, 208.16f, -50.85f), At(635, 2000441, -57.63f, 0.01f, 49.30f), At(628, 2000441, 19.40f, 4.05f, 53.04f),
        At(759, 2006565, 60.57f, 0.00f, -3.98f), At(819, 2010284, -69.82f, -7.70f, 123.49f), At(820, 2010284, 7.20f, 83.19f, 31.48f), At(962, 2000441, 42.10f, 2.52f, -39.38f),
        At(963, 2000441, 26.77f, 0.00f, -53.67f), At(1185, 2000441, 18.58f, -14.00f, 120.44f), At(1186, 2000441, -151.59f, 0.60f, -15.29f),
    ];

    private static Spot At(uint territory, uint id, float x, float y, float z) => new() { Territory = territory, Id = id, X = x, Y = y, Z = z };

    /// <summary>Which of the cities a bell is, or -1 when you picked it yourself.</summary>
    public static int City(Spot? s) => s == null ? -1 : Array.FindIndex(Cities, c => c.Territory == s.Territory && Vector3.Distance(c.Position, s.Position) < 0.1f);

    private static bool on, gaveUp, hushed;

    public static bool GaveUp => gaveUp;
    public static void Start()
    {
        gaveUp = false;
        Ventures.Start();
    }

    private static bool Own(Configuration cfg) => cfg.RetainersBy == RetainerWork.AetherDuty;
    /// <summary>Someone is back, or might be.</summary>
    public static bool Ready(Configuration cfg) => Own(cfg) ? Ventures.Ready(cfg) : Ipc.RetainersReady;

    public static string? Problem(Configuration cfg) =>
        !cfg.Retainers ? null
        : !Own(cfg) && !Ipc.AutoRetainerInstalled ? "Sending retainers out needs the AutoRetainer plugin, unless you let AetherDuty do it under Between runs > Retainers"
        : cfg.BellAt == WaitPlace.Nowhere ? cfg.Bell == null ? "Pick a summoning bell under Between runs > Retainers, or use an inn's"
            : Services.ClientState.TerritoryType == cfg.Bell.Territory || Travel.CanReach(cfg.Bell.Territory) ? null : $"There's no way to get to your summoning bell in {Travel.PlaceName(cfg.Bell.Territory)}. Pick another under Between runs > Retainers"
        : Ipc.LifestreamInstalled ? null : "Sending retainers out needs the Lifestream plugin to get to a summoning bell";

    public static bool IsBell(uint id) => Bells.Contains(id);

    /// <summary>A bell you chose that can't be reached isn't the end of it: inns always have one.</summary>
    private static async Task GoToBell(Configuration cfg, CancellationToken ct)
    {
        if (cfg.BellAt != WaitPlace.Inn)
        {
            try
            {
                if (cfg.BellAt != WaitPlace.Nowhere) await Travel.To(cfg.BellAt, ct);
                else if (cfg.Bell is { } b) await Travel.ToSpot(b, 5, "your summoning bell", ct);
                if (await Wait.For(() => Bell() != null, 5000, ct)) return;
                RunLog.Add("There's no summoning bell where you chose, so it's an inn this time", LogKind.Warning);
            }
            catch (RunStopped ex) { RunLog.Add(ex.Message + ". Going to an inn instead", LogKind.Warning); }
        }
        await Travel.To(WaitPlace.Inn, ct);
    }

    private static bool AtBell => Services.Condition[ConditionFlag.OccupiedSummoningBell];

    private static IGameObject? Bell() => Services.ObjectTable
        .Where(o => Bells.Contains(o.BaseId) && o.IsTargetable && Vector3.Distance(o.Position, GameUi.Position) < 30)
        .MinBy(o => Vector3.Distance(o.Position, GameUi.Position));

    public static async Task Run(Configuration cfg, Action<string> status, CancellationToken ct)
    {
        if (!cfg.Retainers || gaveUp || !Ready(cfg)) return;
        if (Inventory.FreeSlots() < 2) { RunLog.Add("Your retainers are back, but your bags are too full to collect from them", LogKind.Warning); return; }
        await Wait.Must(() => GameUi.Ready && !GameUi.InCombat, 60_000, "Your character is busy", ct);
        try
        {
            status("Going to a summoning bell");
            if (Bell() == null) await GoToBell(cfg, ct);
            if (!await Wait.For(() => Bell() != null, 10_000, ct)) throw new RunStopped("Couldn't find a summoning bell");
            await Travel.WalkTo(Bell()!.Position, 3.5f, "Couldn't reach the summoning bell", ct);

            if (Own(cfg))
            {
                // Or both would be clicking through the same windows.
                int n = await Ventures.Work(cfg, () => { if (!AtBell && Bell() is { } b) GameUi.Interact(b); }, () => hushed |= Ipc.HushAutoRetainer(true), status, ct);
                RunLog.Add(n > 0 ? $"Looked after {n} retainer{(n == 1 ? "" : "s")}" : "None of your retainers needed anything");
                await Leave(ct);
                return;
            }
            status("Waiting for AutoRetainer");
            long next = 0, quiet = Pause.Now;
            bool done = await Wait.For(() =>
            {
                // Finished once nothing is ready and AutoRetainer has been still for a moment.
                if (Ipc.RetainersReady || Ipc.AutoRetainerBusy) quiet = Pause.Now;
                if (Pause.Now - quiet > 3000) return true;
                if (Pause.Now < next) return false;
                next = Pause.Now + 2000;
                if (AtBell) { if (!on) { on = true; Chat.ExecuteCommand("/autoretainer e"); } }
                else if (GameUi.Ready && !Ipc.AutoRetainerBusy && Ipc.RetainersReady && Bell() is { } b) GameUi.Interact(b);
                return false;
            }, 600_000, ct);
            if (!done) throw new RunStopped("AutoRetainer didn't finish in ten minutes");
            RunLog.Add("Retainers are done");
        }
        catch (RunStopped ex)
        {
            // Retainers aren't worth ending the runs for.
            gaveUp = true;
            RunLog.Add(ex.Message + ". Retainers are skipped until the next Start", LogKind.Warning);
        }
        finally { LetGo(); }
        await Leave(ct);
    }

    private static Task Leave(CancellationToken ct)
    {
        long next = 0;
        return Wait.Must(() =>
        {
            if (!AtBell) return GameUi.Ready;
            if (Pause.Now < next) return false;
            next = Pause.Now + 300;
            GameUi.ClickTalk();
            foreach (var w in Open) GameUi.Close(w);
            return false;
        }, 20_000, "Couldn't leave the summoning bell", ct);
    }

    private static readonly string[] Open = ["RetainerTaskAsk", "RetainerTaskResult", "RetainerItemTransferList", "Bank", "InventoryRetainer", "InventoryRetainerLarge", "SelectString", "RetainerList"];

    /// <summary>Switches AutoRetainer off again, if it was switched on here.</summary>
    public static void LetGo()
    {
        if (hushed) { Ipc.HushAutoRetainer(false); hushed = false; }
        if (!on || !Services.Framework.IsInFrameworkUpdateThread) return;
        on = false;
        if (Ipc.AutoRetainerBusy) Ipc.AutoRetainerAbort();
        Chat.ExecuteCommand("/autoretainer d");
    }
}
