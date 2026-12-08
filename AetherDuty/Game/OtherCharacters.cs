using System;
using System.Threading;
using System.Threading.Tasks;
using ECommons.Automation;

namespace AetherDuty.Game;

/// <summary>
/// Lets AutoRetainer go through your other characters now and then, and comes back. Everything a run knows is about the
/// character it started on, so the runs end if that one isn't the one logged in afterwards.
/// </summary>
internal static class OtherCharacters
{
    private static ulong me;
    private static string name = "", world = "";
    private static long next;
    private static bool on;

    /// <summary>On another character or between two, so what's in the bags isn't yours to count.</summary>
    public static bool Away { get; private set; }

    public static void Start(Configuration cfg)
    {
        (me, name, world) = (Services.PlayerState.ContentId, Services.PlayerState.CharacterName, Services.PlayerState.HomeWorld.ValueNullable?.Name.ExtractText() ?? "");
        next = Pause.Now + cfg.MultiModeMinutes * 60_000L;
        Away = false;
    }

    public static bool Home => Services.ClientState.IsLoggedIn && Services.PlayerState.IsLoaded && Services.PlayerState.ContentId == me;

    public static string? Problem(Configuration cfg) => !cfg.MultiMode ? null
        : !Ipc.AutoRetainerInstalled ? "Looking after other characters needs the AutoRetainer plugin"
        : !Ipc.LifestreamInstalled ? "Looking after other characters needs the Lifestream plugin to come back"
        : Party.Size > 1 ? "Looking after other characters logs you out, so leave your party first" : null;

    public static async Task Run(Configuration cfg, Action<string> status, CancellationToken ct)
    {
        if (!cfg.MultiMode || Pause.Now < next || Party.Size > 1) return;
        if (Inventory.FreeSlots() < 2) { RunLog.Add("Your bags are too full for AutoRetainer, so your other characters wait", LogKind.Warning); return; }
        await Wait.Must(() => GameUi.Ready && !GameUi.InCombat, 60_000, "Your character is busy", ct);
        Away = true;
        try
        {
            status("AutoRetainer is looking after your other characters");
            on = true;
            if (!Ipc.StartMultiMode((int)cfg.MultiModeWork)) RunLog.Add("AutoRetainer didn't start its multi mode", LogKind.Warning);
            else if (await Wait.For(() => Ipc.MultiModeOn, 10_000, ct) && !await Wait.For(() => !Ipc.MultiModeOn && !Ipc.AutoRetainerBusy, 7_200_000, ct))
                RunLog.Add("AutoRetainer took longer than two hours, so it was stopped", LogKind.Warning);
        }
        finally { LetGo(); }

        await Wait.For(() => !Ipc.LifestreamBusy && !Ipc.AutoRetainerBusy, 60_000, ct);
        long ask = 0;
        await Wait.Must(() =>
        {
            if (Home) return GameUi.Ready;
            if (Pause.Now < ask || Ipc.LifestreamBusy || GameUi.Loading || Services.ClientState.IsLoggedIn && !GameUi.Ready) return false;
            ask = Pause.Now + 30_000;
            status("Going back to the character you started on");
            Ipc.ChangeCharacter(name, world);
            return false;
        }, 900_000, "Couldn't get back to the character you started on", ct);
        await Wait.Ms(3000, ct);                                         // bags fill in a moment after logging in
        next = Pause.Now + cfg.MultiModeMinutes * 60_000L;
        Away = false;
    }

    /// <summary>Switches multi mode off again, if it was switched on here.</summary>
    public static void LetGo()
    {
        if (!on || !Services.Framework.IsInFrameworkUpdateThread) return;
        on = false;
        if (!Ipc.MultiModeOn && !Ipc.AutoRetainerBusy) return;
        Ipc.StopMultiMode();
        Ipc.AutoRetainerAbort();
    }
}