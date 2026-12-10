using System;
using System.Threading;
using System.Threading.Tasks;
using ECommons.Automation;

namespace AetherDuty.Game;

/// <summary>
/// Lets a selling plugin sell and reprice through your retainers, every so many runs. Both go to a summoning bell by themselves
/// and follow their own settings; AetherDuty only starts a run and waits until the plugin is no longer busy.
/// <list type="bullet">
/// <item>AutoSeller (by XeldarAlz): started with /asell start, since it only shares whether it's busy.</item>
/// <item>AetherMarket: started through its AetherMarket.Run function, which says when it couldn't start and why.</item>
/// </list>
/// </summary>
internal static class Selling
{
    private static bool gaveUp, started;
    private static int lastAt;

    public static bool GaveUp => gaveUp;
    public static void Start() => (gaveUp, started, lastAt) = (false, false, 0);

    public static string Name(Configuration cfg) => cfg.SellWith == Seller.AetherMarket ? "AetherMarket" : "AutoSeller";
    public static bool Installed(Configuration cfg) => cfg.SellWith == Seller.AetherMarket ? Ipc.AetherMarketInstalled : Ipc.AutoSellerInstalled;
    private static bool Busy(Configuration cfg) => cfg.SellWith == Seller.AetherMarket ? Ipc.AetherMarketBusy : Ipc.AutoSellerBusy;

    public static string? Problem(Configuration cfg) => cfg.Sell && !Installed(cfg) ? $"Selling between runs needs the {Name(cfg)} plugin" : null;

    /// <param name="now">Whatever the number of runs since the last time.</param>
    public static async Task Run(Configuration cfg, int runs, Action<string> status, CancellationToken ct, bool now = false)
    {
        if (!cfg.Sell || gaveUp || !now && !Shopping.Due(runs, lastAt, cfg.SellEvery)) return;
        await Wait.Must(() => GameUi.Ready && !GameUi.InCombat, 60_000, "Your character is busy", ct);
        string name = Name(cfg);
        try
        {
            // Its own autopilot can already be on its way: that run counts.
            if (Busy(cfg))
            {
                status($"Waiting for {name} to finish");
                if (!await Wait.For(() => !Busy(cfg), 1_800_000, ct)) throw new RunStopped($"{name} was still busy after 30 minutes");
            }
            else
            {
                status($"Waiting for {name}");
                if (!Begin(cfg)) throw new RunStopped($"{name} didn't start a run" + (cfg.SellWith == Seller.AetherMarket && Ipc.AetherMarketStatus is { Length: > 0 } why ? $": {why}" : ""));
                started = true;
                // With nothing to sell or reprice it may be done before it was ever seen working.
                if (!await Wait.For(() => Busy(cfg), 15_000, ct)) RunLog.Add($"{name} didn't start a run. It may have had nothing to do; its own window says why");
                else if (!await Wait.For(() => !Busy(cfg), 1_800_000, ct)) throw new RunStopped($"{name} didn't finish in 30 minutes");
                else RunLog.Add(cfg.SellWith == Seller.AetherMarket && Ipc.AetherMarketStatus is { Length: > 0 } end ? $"AetherMarket is done: {end}" : $"{name} is done");
                started = false;
            }
        }
        catch (RunStopped ex)
        {
            // Selling isn't worth ending the runs for.
            gaveUp = true;
            RunLog.Add(ex.Message + ". Selling is skipped until the next Start", LogKind.Warning);
        }
        finally
        {
            lastAt = runs;
            LetGo(cfg);
        }
        await Wait.Must(() => GameUi.Ready, 60_000, "Your character is still busy after selling", ct);
        // The bell's windows can still be closing.
        await Wait.Ms(1000, ct);
    }

    private static bool Begin(Configuration cfg)
    {
        if (cfg.SellWith == Seller.AetherMarket) return Ipc.AetherMarketRun();
        Send("/asell start");
        return true;
    }

    /// <summary>Stops the run AetherDuty started, if it's still going.</summary>
    public static void LetGo(Configuration cfg)
    {
        if (!started) return;
        started = false;
        if (!Busy(cfg)) return;
        if (cfg.SellWith == Seller.AetherMarket) Ipc.AetherMarketStop();
        else Send("/asell stop");
    }

    private static void Send(string command)
    {
        RunLog.Add("Command: " + command, LogKind.Detail);
        if (!Services.Commands.ProcessCommand(command)) Chat.ExecuteCommand(command);
    }
}
