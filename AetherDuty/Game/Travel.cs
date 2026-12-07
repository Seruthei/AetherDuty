using System.Numerics;
using System.Threading;
using System.Threading.Tasks;

namespace AetherDuty.Game;

/// <summary>Getting around outside duties.</summary>
internal static class Travel
{
    public static async Task ToGrandCompany(CancellationToken ct)
    {
        // More than once, because pausing on the way calls Lifestream off.
        for (int i = 0; i < 3; i++)
        {
            if (!Ipc.Lifestream("gc")) throw new RunStopped("Lifestream wouldn't go to your Grand Company");
            await Wait.For(() => Ipc.LifestreamBusy, 5000, ct);
            await Wait.Must(() => !Ipc.LifestreamBusy && GameUi.Ready, 180_000, "Didn't get to your Grand Company", ct);
            if (Services.ClientState.TerritoryType == City()) return;
        }
        throw new RunStopped("Didn't get to your Grand Company");
    }

    private static unsafe uint City() => FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState.Instance()->GrandCompany switch { 1 => 128, 2 => 132, 3 => 130, _ => 0 };

    public static async Task WalkTo(Vector3 to, float near, string orElse, CancellationToken ct)
    {
        await Wait.Must(() => Ipc.NavReady, 300_000, "vnavmesh didn't finish the map", ct);
        await Wait.Must(() =>
        {
            if (Vector3.Distance(GameUi.Position, to) < near) return true;
            if (GameUi.Ready && !Ipc.Moving) Ipc.PathTo(to);
            return false;
        }, 120_000, orElse, ct);
        Ipc.StopMoving();
    }
}
