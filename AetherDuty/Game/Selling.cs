using System;
using System.Threading;
using System.Threading.Tasks;
using ECommons.Automation;

namespace AetherDuty.Game;

/// <summary>
/// Lets the AutoSeller plugin (by XeldarAlz) sell and reprice through your retainers, every so many runs. It goes to a summoning
/// bell by itself and follows its own settings; AetherDuty only starts it with /asell start and waits until it's no longer busy.
/// </summary>
internal static class Selling
{
    private static bool gaveUp, started;
    private static int lastAt;

    public static bool GaveUp => gaveUp;
    public static void Start() => (gaveUp, started, lastAt) = (false, false, 0);

    public static string? Problem(Configuration cfg) => cfg.Sell && !Ipc.AutoSellerInstalled ? "Selling between runs needs the AutoSeller plugin" : null;

    /// <param name="now">Whatever the number of runs since the last time.</param>
    public static async Task Run(Configuration cfg, int runs, Action<string> status, CancellationToken ct, bool now = false)
    {
        if (!cfg.Sell || gaveUp || !now && !Shopping.Due(runs, lastAt, cfg.SellEvery)) return;
        await Wait.Must(() => GameUi.Ready && !GameUi.InCombat, 60_000, "Your character is busy", ct);
        try
        {
            // Its own autopilot can already be on its way: that run counts.
            if (Ipc.AutoSellerBusy)
            {
                status("Waiting for AutoSeller to finish");
                if (!await Wait.For(() => !Ipc.AutoSellerBusy, 1_800_000, ct)) throw new RunStopped("AutoSeller was still busy after 30 minutes");
            }
            else
            {
                status("Waiting for AutoSeller");
                Send("/asell start");
                started = true;
                // With nothing to sell or reprice it may be done before it was ever seen working.
                if (!await Wait.For(() => Ipc.AutoSellerBusy, 15_000, ct)) RunLog.Add("AutoSeller didn't start a run. It may have had nothing to do; its own window says why");
                else if (!await Wait.For(() => !Ipc.AutoSellerBusy, 1_800_000, ct)) throw new RunStopped("AutoSeller didn't finish in 30 minutes");
                else RunLog.Add("AutoSeller is done");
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
            LetGo();
        }
        await Wait.Must(() => GameUi.Ready, 60_000, "Your character is still busy after selling", ct);
        // The bell's windows can still be closing.
        await Wait.Ms(1000, ct);
    }

    /// <summary>Stops the run AetherDuty started, if it's still going.</summary>
    public static void LetGo()
    {
        if (!started) return;
        started = false;
        if (Ipc.AutoSellerBusy) Send("/asell stop");
    }

    private static void Send(string command)
    {
        RunLog.Add("Command: " + command, LogKind.Detail);
        if (!Services.Commands.ProcessCommand(command)) Chat.ExecuteCommand(command);
    }
}
