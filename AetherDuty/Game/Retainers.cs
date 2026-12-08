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

/// <summary>Goes to a summoning bell and lets AutoRetainer send your retainers out again.</summary>
internal static class Retainers
{
    // Every object called "summoning bell". Inn rooms have one, and so do the cities and many houses.
    private static readonly HashSet<uint> Bells = [2000072, 2000401, 2000403, 2000439, 2000441, 2000661, 2001271, 2001358, 2006565, 2010284, 2014985, 2015131];

    private static bool on, gaveUp;

    public static bool GaveUp => gaveUp;
    public static void Start() => gaveUp = false;

    public static string? Problem(Configuration cfg) =>
        !cfg.Retainers ? null
        : !Ipc.AutoRetainerInstalled ? "Sending retainers out needs the AutoRetainer plugin"
        : cfg.BellAt == WaitPlace.Nowhere ? cfg.Bell == null ? "Pick a summoning bell under Between runs > Retainers, or use an inn's" : null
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
        if (!cfg.Retainers || gaveUp || !Ipc.RetainersReady) return;
        if (Inventory.FreeSlots() < 2) { RunLog.Add("Your retainers are back, but your bags are too full to collect from them", LogKind.Warning); return; }
        await Wait.Must(() => GameUi.Ready && !GameUi.InCombat, 60_000, "Your character is busy", ct);
        try
        {
            status("Going to a summoning bell");
            if (Bell() == null) await GoToBell(cfg, ct);
            if (!await Wait.For(() => Bell() != null, 10_000, ct)) throw new RunStopped("Couldn't find a summoning bell");
            await Travel.WalkTo(Bell()!.Position, 3.5f, "Couldn't reach the summoning bell", ct);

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
        await Wait.Must(() =>
        {
            if (!AtBell) return GameUi.Ready;
            GameUi.ClickTalk();
            GameUi.Close("SelectString");
            GameUi.Close("RetainerList");
            return false;
        }, 20_000, "Couldn't leave the summoning bell", ct);
    }

    /// <summary>Switches AutoRetainer off again, if it was switched on here.</summary>
    public static void LetGo()
    {
        if (!on || !Services.Framework.IsInFrameworkUpdateThread) return;
        on = false;
        if (Ipc.AutoRetainerBusy) Ipc.AutoRetainerAbort();
        Chat.ExecuteCommand("/autoretainer d");
    }
}
