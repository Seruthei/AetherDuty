using System;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;

namespace AetherDuty.Game;

/// <summary>A step that can't go on. The message is shown to the user as the reason the run stopped.</summary>
internal sealed class RunStopped(string message) : Exception(message);

/// <summary>Thrown inside a duty when you resume, so the route looks at where you are instead of finishing an old step.</summary>
internal sealed class Resumed : Exception;

/// <summary>
/// Pausing a run. Everything a run does goes through Wait, which holds still while this is on, and time limits use
/// Now, which stands still too.
/// </summary>
internal static class Pause
{
    private static long since, total;

    public static bool On { get; private set; }
    /// <summary>Where you were standing when it was paused.</summary>
    public static Vector3 Position { get; private set; }
    /// <summary>On while walking a route: resuming starts the step over.</summary>
    public static bool StartsStepOver { get; set; }
    /// <summary>Milliseconds that don't count time spent paused.</summary>
    public static long Now => (On ? since : Environment.TickCount64) - total;

    public static void Set(bool on)
    {
        if (on == On) return;
        if (on)
        {
            since = Environment.TickCount64;
            Position = GameUi.Position;
        }
        else total += Environment.TickCount64 - since;
        On = on;
    }
}

/// <summary>Waiting without leaving the framework thread (the run starts inside Framework.Run).</summary>
internal static class Wait
{
    public static async Task Ticks(int n, CancellationToken ct)
    {
        await Services.Framework.DelayTicks(n, ct);
        Connection.Check();
        if (!Pause.On) return;
        while (Pause.On) await Services.Framework.DelayTicks(1, ct);
        ct.ThrowIfCancellationRequested();
        if (Pause.StartsStepOver) throw new Resumed();
    }

    public static async Task Ms(int ms, CancellationToken ct)
    {
        var end = Pause.Now + ms;
        while (Pause.Now < end) await Ticks(1, ct);
    }

    /// <summary>True once the condition holds; false if it didn't within the time.</summary>
    public static async Task<bool> For(Func<bool> done, int timeoutMs, CancellationToken ct)
    {
        var end = Pause.Now + timeoutMs;
        while (!done())
        {
            if (Pause.Now > end) return false;
            await Ticks(3, ct);
        }
        return true;
    }

    public static async Task Must(Func<bool> done, int timeoutMs, string orElse, CancellationToken ct)
    {
        if (!await For(done, timeoutMs, ct)) throw new RunStopped(orElse);
    }
}
