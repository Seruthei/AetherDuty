using System;
using System.Threading;
using System.Threading.Tasks;

namespace AetherDuty.Game;

/// <summary>The game logged out while the runs were going, most often because it lost its connection.</summary>
internal sealed class LoggedOut(string message) : Exception(message);

/// <summary>
/// Notices when the game logs out in the middle of the runs, and logs back in on the character they started on with
/// Lifestream. Logging out on purpose, like AutoRetainer going through your other characters, isn't counted.
/// </summary>
internal static class Connection
{
    /// <summary>Logging back in this often in one go of the runs is enough: something else is wrong then.</summary>
    public const int MaxTimes = 5;

    private static string name = "", world = "";
    private static bool watching, relogging;
    private static string why = "";
    private static int times;

    /// <summary>On while the runs go. Wait checks it on every tick.</summary>
    public static void Start()
    {
        (name, world) = (Services.PlayerState.CharacterName, Services.PlayerState.HomeWorld.ValueNullable?.Name.ExtractText() ?? "");
        (watching, relogging, why, times) = (true, false, "", 0);
    }

    public static void Stop() => watching = false;

    /// <summary>Dalamud's logout event, which says why.</summary>
    public static void OnLogout(int type, int code)
    {
        if (!Watching) return;
        why = code != 0 ? $"The game lost its connection (error {code})" : "The game logged out";
        RunLog.Add($"{why}, logout type {type}", LogKind.Warning);
    }

    private static bool Watching => watching && !relogging && !OtherCharacters.Away;

    /// <summary>Ends whatever the runs were doing, once there's no character any more.</summary>
    public static void Check()
    {
        if (!Watching || Services.ClientState.IsLoggedIn) return;
        if (why.Length == 0) why = "The game logged out";
        throw new LoggedOut(why);
    }

    /// <summary>Why logging back in can't be done, or null.</summary>
    public static string? Problem(Configuration cfg) =>
        !cfg.Reconnect ? "logging back in is switched off"
        : !Ipc.LifestreamInstalled ? "logging back in needs the Lifestream plugin"
        : name.Length == 0 || world.Length == 0 ? "the character the runs started on isn't known"
        : times >= MaxTimes ? $"it already logged back in {MaxTimes} times"
        : null;

    /// <summary>Clicks away the message about the lost connection and logs in again. Throws RunStopped when it can't.</summary>
    public static async Task LogBackIn(Configuration cfg, string lost, Action<string> status, CancellationToken ct)
    {
        if (Problem(cfg) is { } problem) throw new RunStopped($"{lost}, and {problem}");
        times++;
        relogging = true;
        try
        {
            RunLog.Add($"Logging back in as {name} ({times} of {MaxTimes})", LogKind.Warning);
            status("The game logged out. Logging back in");
            await Wait.Ms(5000, ct);                                     // the game shows its message first
            long ask = 0;
            await Wait.Must(() =>
            {
                if (Services.ClientState.IsLoggedIn) return Services.PlayerState.IsLoaded && GameUi.Ready;
                if (Pause.Now < ask || Ipc.LifestreamBusy) return false;
                // The message about the lost connection has one button, OK, and goes back to the title screen.
                if (GameUi.ClickOnlyButton("Dialogue")) { ask = Pause.Now + 3000; return false; }
                if (!Ipc.CanAutoLogin) return false;
                ask = Pause.Now + 60_000;
                status("Logging back in");
                if (!Ipc.ConnectAndLogin(name, world)) RunLog.Add("Lifestream didn't start logging in", LogKind.Warning);
                return false;
            }, 900_000, $"{lost}, and logging back in didn't work within 15 minutes", ct);
            await Wait.Ms(3000, ct);                                     // bags fill in a moment after logging in
            RunLog.Add("Logged back in");
        }
        finally
        {
            relogging = false;
            why = "";
        }
    }
}
