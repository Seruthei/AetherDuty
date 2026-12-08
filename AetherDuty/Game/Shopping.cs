using System;
using System.Threading;
using System.Threading.Tasks;
using AetherDuty.Cleanup;

namespace AetherDuty.Game;

/// <summary>Lets the Knightshopper plugin buy what's on your list there, every so many runs.</summary>
internal static class Shopping
{
    /// <summary>Knightshopper's currencies, with its numbers for them.</summary>
    public static readonly (int Id, string Name)[] Currencies =
    [
        (7, "Tomestones"), (3, "Hunt currency"), (0, "Bicolor gemstones"), (6, "Scrips"), (5, "PvP currency"), (8, "Ishgardian Restoration"),
        (9, "Cosmocredits"), (10, "Occult Crescent"), (4, "MGP"), (2, "Gil"),
    ];

    private const int Running = 1, Cancelling = 2, Succeeded = 3;

    private static bool gaveUp;
    private static int lastAt;
    private static Guid order;

    public static bool GaveUp => gaveUp;
    public static void Start() => (gaveUp, lastAt, order) = (false, 0, Guid.Empty);

    public static string? Problem(Configuration cfg) => cfg.Shop && !Ipc.KnightshopperInstalled ? "Shopping between runs needs the Knightshopper plugin" : null;

    public static bool Due(int runs, int last, int every) => runs > 0 && runs - last >= Math.Max(1, every);

    /// <summary>Why it wouldn't start, in words. Null when it did.</summary>
    public static string? Refusal(int result) => result switch
    {
        0 => null,
        1 => "it's busy",
        2 => "it doesn't know this currency",
        3 => "your list for this currency is empty",
        4 => "it isn't ready",
        5 => "it thinks you're not logged in",
        6 => "it isn't allowed to buy here",
        7 => "something on your list isn't available",
        8 => "a quantity on your list isn't valid",
        _ => $"reason {result}",
    };

    public static async Task Run(Configuration cfg, int runs, Protection protection, Action<string> status, CancellationToken ct)
    {
        if (!cfg.Shop || gaveUp || !Due(runs, lastAt, cfg.ShopEvery)) return;
        await Wait.Must(() => GameUi.Ready && !GameUi.InCombat, 60_000, "Your character is busy", ct);
        var before = Inventory.Counts();
        try
        {
            status("Waiting for Knightshopper");
            string? over = null;
            bool asked = false, paused = false;
            bool done = await Wait.For(() =>
            {
                if (order == Guid.Empty)
                {
                    // A pause cancels the order. Placing it again could buy everything twice, so the rest waits for the next time.
                    if (asked) return paused = true;
                    if (!GameUi.Ready) return false;
                    var (result, id, _) = Ipc.ShopStart(cfg.ShopCurrency);
                    if (Refusal(result) is { } why) { over = "Knightshopper didn't start: " + why; return true; }
                    (order, asked) = (id, true);
                    return false;
                }
                var state = Ipc.ShopState(order);
                if (state is Running or Cancelling) return false;
                if (state != Succeeded) over = "Knightshopper didn't finish your list";
                return true;
            }, 900_000, ct);
            if (!done) over = "Knightshopper didn't finish in 15 minutes";
            lastAt = runs;
            if (over != null) throw new RunStopped(over);
            order = Guid.Empty;
            RunLog.Add(paused ? "Shopping ended with the pause" : "Knightshopper is done");
        }
        catch (RunStopped ex)
        {
            // Shopping isn't worth ending the runs for.
            gaveUp = true;
            RunLog.Add(ex.Message + ". Shopping is skipped until the next Start", LogKind.Warning);
        }
        finally { LetGo(); }
        // The last thing bought can arrive a moment later.
        await Wait.Ms(1500, ct);
        await Wait.Must(() => GameUi.Ready, 30_000, "Your character is still busy after shopping", ct);
        protection.Bought(before);
    }

    /// <summary>Cancels the order, if one is going.</summary>
    public static void LetGo()
    {
        if (order == Guid.Empty) return;
        Ipc.ShopCancel(order);
        order = Guid.Empty;
    }
}
