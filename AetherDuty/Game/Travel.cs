using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;

namespace AetherDuty.Game;

/// <summary>Getting around outside duties.</summary>
internal static class Travel
{
    /// <summary>Use Grand Company aetheryte tickets while you have them.</summary>
    public static bool Tickets { get; set; }

    /// <summary>When Lifestream's walk to an inn stops moving, stop it and go to another city's inn. Off unless you turn it on.</summary>
    public static bool OtherInn { get; set; }

    /// <summary>
    /// The inns to switch to, by their place in Lifestream's list (sorted by territory) and the city the walk to them is in.
    /// Only the three first cities: every character can get to them, and Lifestream's list starts with them.
    /// </summary>
    private static readonly (int Index, uint Territory, string City)[] Inns = [(0, 129, "Limsa Lominsa"), (1, 130, "Ul'dah"), (2, 132, "Gridania")];

    /// <summary>When Lifestream's walk to an inn stops moving, jump, and if that doesn't help walk the rest with vnavmesh. Off unless you turn it on.</summary>
    public static bool FreeInn { get; set; }

    /// <summary>Lifestream's innkeepers, the people it talks to for a room.</summary>
    private static readonly uint[] Innkeepers = [1000102, 1000974, 1001976, 1011193, 1018981, 1048375, 1037293, 1027231];

    /// <summary>
    /// Waits for Lifestream's trip to the inn. Lifestream walks the last part along a few fixed points in straight lines and keeps
    /// pushing when a line catches on something, like the stairs up to Gridania's inn. Stuck is: Lifestream still busy, the game
    /// ready (no menu, loading or casting), in one of the three cities, and less than a yalm of ground covered.
    /// <list type="bullet">
    /// <item>With FreeInn: after 5 seconds a jump, up to 3 with 3 seconds between, then the rest is walked with vnavmesh and the
    /// innkeeper is asked for a room. True only when that failed too.</item>
    /// <item>Otherwise, after 30 seconds: true, for OtherInn to switch.</item>
    /// </list>
    /// </summary>
    private static async Task<bool> InnTripStuck(CancellationToken ct)
    {
        long began = Pause.Now, still = began;
        Vector3? last = null;
        int jumps = 0;
        while (Ipc.LifestreamBusy || !GameUi.Ready)
        {
            if (Pause.Now - began > 240_000) throw new RunStopped("Lifestream didn't get to where you wait");
            var me = Services.ObjectTable.LocalPlayer;
            bool walking = me != null && Ipc.LifestreamBusy && GameUi.Ready && !GameUi.Loading && !me.IsCasting &&
                           System.Array.Exists(Inns, i => i.Territory == Services.ClientState.TerritoryType);
            // Across the ground only: a jump goes up and down without getting anywhere.
            if (!walking || last == null || Flat(me!.Position, last.Value) > 1)
            {
                if (walking && jumps > 0) RunLog.Add("That got it moving again");
                (last, still, jumps) = (me?.Position, Pause.Now, 0);
            }
            else if (!FreeInn)
            {
                if (Pause.Now - still > 30_000) return true;
            }
            else if (Pause.Now - still > 5_000)
            {
                if (jumps < 3)
                {
                    if (jumps == 0) RunLog.Add($"Stuck on the way to the inn in {PlaceName(Services.ClientState.TerritoryType)}. Jumping to get free");
                    GameUi.UseGeneralAction(2);
                    jumps++;
                    still = Pause.Now - 2_000; // the next look is 3 seconds after this jump
                }
                else
                {
                    RunLog.Add("Jumping didn't help. Walking the rest with vnavmesh", LogKind.Warning);
                    Ipc.LifestreamAbort();
                    await Wait.For(() => !Ipc.LifestreamBusy, 5000, ct);
                    if (await WalkIntoInn(ct)) return false;
                    return true;
                }
            }
            await Wait.Ms(500, ct);
        }
        return false;
    }

    private static float Flat(Vector3 a, Vector3 b) => Vector2.Distance(new Vector2(a.X, a.Z), new Vector2(b.X, b.Z));

    /// <summary>
    /// The rest of the way to the innkeeper with vnavmesh, then asks for a room the way Lifestream does: talk, the first choice,
    /// through the talk. True once you're in the inn room.
    /// </summary>
    private static async Task<bool> WalkIntoInn(CancellationToken ct)
    {
        var keeper = Services.ObjectTable.Where(o => System.Array.IndexOf(Innkeepers, o.BaseId) >= 0)
                                         .OrderBy(o => Vector3.Distance(o.Position, GameUi.Position)).FirstOrDefault();
        if (keeper == null) { RunLog.Add("Couldn't see the innkeeper from here", LogKind.Warning); return false; }
        if (!await Wait.For(() => Ipc.NavReady, 30_000, ct)) { RunLog.Add("vnavmesh's map isn't ready", LogKind.Warning); return false; }
        bool there = await Wait.For(() =>
        {
            if (Vector3.Distance(GameUi.Position, keeper.Position) < 3.5f) return true;
            if (GameUi.Ready && !Ipc.Moving) Ipc.PathTo(keeper.Position);
            return false;
        }, 60_000, ct);
        Ipc.StopMoving();
        if (!there) { RunLog.Add("vnavmesh didn't get to the innkeeper in a minute", LogKind.Warning); return false; }
        long asked = 0;
        bool inside = await Wait.For(() =>
        {
            if (Use == 2) return true;
            if (GameUi.SelectString(0) || GameUi.ClickTalk()) return false;
            if (GameUi.Ready && Pause.Now - asked > 3000) { GameUi.Interact(keeper); asked = Pause.Now; }
            return false;
        }, 30_000, ct);
        if (inside) RunLog.Add("Walked the rest and got a room");
        else RunLog.Add("The innkeeper didn't give a room", LogKind.Warning);
        return inside;
    }

    /// <summary>Uses a ticket if there's one. Any trouble leaves the trip to Lifestream.</summary>
    private static async Task<bool> ByTicket(CancellationToken ct)
    {
        uint ticket = City() switch { 128 => 21069, 132 => 21070, 130 => 21071, _ => 0u };
        if (!Tickets || ticket == 0 || !Inventory.InBags().Exists(b => b.ItemId == ticket)) return false;
        await Wait.For(() => GameUi.Ready, 10_000, ct);
        Cleanup.Upkeep.UseItem(ticket);
        // The game may ask whether to use it up.
        if (!await Wait.For(() => GameUi.Loading || Services.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.Casting] || GameUi.YesNo(true), 4000, ct)) return false;
        await Wait.For(() => GameUi.Loading, 12_000, ct);
        await Wait.For(() => GameUi.Ready, 60_000, ct);
        return Services.ClientState.TerritoryType == City();
    }

    public static unsafe bool CanTeleport(uint aetheryte)
    {
        var t = FFXIVClientStructs.FFXIV.Client.Game.UI.Telepo.Instance();
        if (t == null) return false;
        if (t->TeleportList.Count == 0 && Services.ObjectTable.LocalPlayer != null) t->UpdateAetheryteList();
        foreach (ref var a in t->TeleportList.AsSpan()) if (a.AetheryteId == aetheryte) return true;
        return false;
    }

    public static async Task Teleport(uint aetheryte, uint territory, string orElse, CancellationToken ct)
    {
        for (int i = 0; i < 3 && Services.ClientState.TerritoryType != territory; i++)
        {
            await Wait.Must(() => GameUi.Ready, 30_000, "Your character is busy", ct);
            Go(aetheryte);
            await Wait.For(() => GameUi.Loading, 15_000, ct);
            await Wait.For(() => GameUi.Ready, 60_000, ct);
        }
        if (Services.ClientState.TerritoryType != territory) throw new RunStopped(orElse);
        static unsafe void Go(uint id) => FFXIVClientStructs.FFXIV.Client.Game.UI.Telepo.Instance()->Teleport(id, 0);
    }

    public static async Task ToGrandCompany(CancellationToken ct)
    {
        if (await ByTicket(ct)) return;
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

    // ---------------- somewhere to wait ----------------

    private static uint arrived;

    private static uint Use => Services.Data.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().GetRowOrDefault(Services.ClientState.TerritoryType)?.TerritoryIntendedUse.RowId ?? 0;

    /// <summary>Any inn room or house counts: you're out of the way there.</summary>
    public static bool At(WaitPlace p) => p switch
    {
        WaitPlace.Nowhere => true,
        WaitPlace.Inn => Use == 2,
        WaitPlace.Barracks => Use == 30,
        _ => Use == 14 || Services.ClientState.TerritoryType == arrived,
    };

    /// <summary>After a duty the game puts you back where you were, so this usually only has to travel once.</summary>
    /// <param name="exactly">Go even when you're in some other house.</param>
    public static async Task To(WaitPlace p, CancellationToken ct, bool exactly = false)
    {
        if (At(p) && !(exactly && p is not (WaitPlace.Inn or WaitPlace.Barracks))) return;
        if (p == WaitPlace.Barracks) { await Duty.Squadron.ToBarracks(ct); return; }
        int? inn = null;
        var stuckIn = new System.Collections.Generic.HashSet<uint>();
        for (int i = 0; i < 3; i++)
        {
            uint from = Services.ClientState.TerritoryType;
            bool sent = p switch
            {
                WaitPlace.Inn => Ipc.LifestreamInn(inn),
                WaitPlace.House => Ipc.Lifestream("home"),
                WaitPlace.SharedHouse => Ipc.Lifestream("shared"),
                WaitPlace.FreeCompany => Ipc.Lifestream("fc"),
                _ => Ipc.Lifestream("apartment"),
            };
            if (!sent) break;
            await Wait.For(() => Ipc.LifestreamBusy, 5000, ct);
            if (p == WaitPlace.Inn && (OtherInn || FreeInn))
            {
                if (await InnTripStuck(ct))
                {
                    uint here = Services.ClientState.TerritoryType;
                    if (!OtherInn) throw new RunStopped($"Couldn't get into the inn in {PlaceName(here)}, even by walking the rest");
                    stuckIn.Add(here);
                    Ipc.LifestreamAbort();
                    await Wait.For(() => !Ipc.LifestreamBusy, 5000, ct);
                    var next = System.Array.Find(Inns, x => !stuckIn.Contains(x.Territory) && AetheryteIn(x.Territory) != 0);
                    if (next.City == null) throw new RunStopped($"Lifestream got stuck on the way to the inn in {PlaceName(here)}, and there's no other city's inn to try");
                    RunLog.Add($"Lifestream got stuck on the way to the inn in {PlaceName(here)}. Trying the inn in {next.City} instead", LogKind.Warning);
                    inn = next.Index;
                    i--; // A switch doesn't use up one of the tries; stuckIn keeps it from going round in circles.
                    continue;
                }
            }
            else await Wait.Must(() => !Ipc.LifestreamBusy && GameUi.Ready, 240_000, "Lifestream didn't get to where you wait", ct);
            // Lifestream can be set to stop at the front door, which is fine too.
            if (p != WaitPlace.Inn && Use == 13 && Services.ClientState.TerritoryType != from) arrived = Services.ClientState.TerritoryType;
            if (At(p)) return;
        }
        throw new RunStopped("Lifestream didn't get to where you wait");
    }

    /// <summary>The aetheryte to take to a place, or 0 when there's none you can use.</summary>
    public static uint AetheryteIn(uint territory)
    {
        foreach (var a in Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Aetheryte>())
            if (a.IsAetheryte && a.Territory.RowId == territory && CanTeleport(a.RowId)) return a.RowId;
        return 0;
    }

    /// <summary>Parts of a city without an aetheryte of their own: the city's, and the shard by the markets.</summary>
    private static readonly System.Collections.Generic.Dictionary<uint, (uint Aetheryte, uint City, uint Shard)> Districts = new()
    {
        [131] = (9, 130, 125), [133] = (2, 132, 26), [419] = (70, 418, 84),
    };

    /// <summary>Whether there's a way to come back to a place.</summary>
    public static bool CanReach(uint territory) => AetheryteIn(territory) != 0 || Districts.TryGetValue(territory, out var d) && Ipc.LifestreamInstalled && CanTeleport(d.Aetheryte);

    private static async Task ByAethernet((uint Aetheryte, uint City, uint Shard) way, uint territory, string what, CancellationToken ct)
    {
        if (!CanTeleport(way.Aetheryte)) throw new RunStopped($"There's no aetheryte to get to {what}");
        await Teleport(way.Aetheryte, way.City, $"Didn't get to {what}", ct);
        for (int i = 0; i < 3; i++)
        {
            await Wait.Must(() => GameUi.Ready && Crystal() != null, 30_000, $"Couldn't find the aetheryte on the way to {what}", ct);
            await WalkTo(Crystal()!.Position, 8, "Couldn't reach the aetheryte", ct);
            await Wait.Ms(500, ct);
            if (!Ipc.Aethernet(way.Shard)) { await Wait.Ms(1500, ct); continue; }
            await Wait.For(() => Ipc.LifestreamBusy, 5000, ct);
            await Wait.Must(() => !Ipc.LifestreamBusy && GameUi.Ready, 60_000, $"Didn't get to {what}", ct);
            if (Services.ClientState.TerritoryType == territory) return;
        }
        throw new RunStopped($"Lifestream didn't get to {what}");
    }

    /// <summary>The big one. Shards are the same kind of object, so it's told apart by its number.</summary>
    private static Dalamud.Game.ClientState.Objects.Types.IGameObject? Crystal()
    {
        foreach (var o in Services.ObjectTable)
            if (o.ObjectKind == Dalamud.Game.ClientState.Objects.Enums.ObjectKind.Aetheryte && Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Aetheryte>().GetRowOrDefault(o.BaseId) is { IsAetheryte: true }) return o;
        return null;
    }

    public static async Task ToSpot(Spot s, float near, string what, CancellationToken ct)
    {
        if (Services.ClientState.TerritoryType != s.Territory && Districts.TryGetValue(s.Territory, out var way)) await ByAethernet(way, s.Territory, what, ct);
        if (Services.ClientState.TerritoryType != s.Territory)
        {
            if (AetheryteIn(s.Territory) is not (> 0 and var a)) throw new RunStopped($"There's no aetheryte to get to {what}");
            await Teleport(a, s.Territory, $"Didn't get to {what}", ct);
        }
        await WalkTo(s.Position, near, $"Couldn't reach {what}", ct);
    }

    public static string PlaceName(uint territory) => Services.Data.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().GetRowOrDefault(territory)?.PlaceName.ValueNullable?.Name.ExtractText() ?? "";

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
