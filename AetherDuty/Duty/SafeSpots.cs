using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using AetherDuty.Game;
using Dalamud.Game.ClientState.Objects.Types;

namespace AetherDuty.Duty;

/// <summary>
/// Places BossMod doesn't go to by itself. Most are fights where enemies each cast a deadly circle and the only safe place is where one of them was killed.
/// BossMod knows the circles, but keeps attacking until the last moment; this says where to go as soon as one dies.
/// </summary>
internal sealed class SafeSpots
{
    private sealed record Circles(uint Enemy, uint Cast, float Radius, Vector2 Center, float ArenaRadius);

    private static readonly Circles[] Fights =
    [
        new(0x193F, 7372, 9, new(352, 392), 19),   // Baelsar's Wall, The Griffin: Blades of the Griffin casting Corrosion
    ];

    private readonly Comets comets = new();
    private readonly Dictionary<ulong, Vector3> seen = new();
    private int deadBefore;
    private Vector3? spot;
    private ulong sapling;
    private bool reborn;
    private long askedAt = -60_000;

    public void Reset()
    {
        seen.Clear();
        deadBefore = 0;
        spot = null;
        sapling = 0;
        comets.Reset();
    }

    /// <summary>Leaving the place kills you, so nothing that moves you may be used.</summary>
    public bool Still { get; private set; }

    // ---------------- Dohn Mheg, Griaule: saplings feed the boss unless someone stands in between ----------------

    private const uint Griaule = 0x98E, Sapling = 0xEFB;
    private const ushort Feeding = 84;
    private static readonly Vector2 GriauleCenter = new(7.17f, -339.12f);

    /// <param name="Id">The sapling.</param>
    /// <param name="Target">Who it's feeding: the boss while nobody has taken it.</param>
    public readonly record struct Growth(ulong Id, Vector3 Position, ulong Target);

    /// <summary>
    /// BossMod Reborn always goes for the first sapling, even when a party member already has it. With Reborn, this goes by
    /// BossMod's rules instead: the nearest one that's still free, and staying on its line once it's yours.
    /// </summary>
    private Vector3? Feed()
    {
        var boss = Services.ObjectTable.OfType<IBattleNpc>().FirstOrDefault(o => o.BaseId == Griaule && o.CurrentHp > 0);
        if (boss == null || Services.ObjectTable.LocalPlayer is not { } me) return null;
        if (Environment.TickCount64 - askedAt > 10_000) (askedAt, reborn) = (Environment.TickCount64, Ipc.UsesReborn);
        if (!reborn) return null;
        var all = Services.ObjectTable.OfType<IBattleNpc>().Where(o => o.BaseId == Sapling).Select(o => new Growth(o.GameObjectId, o.Position, FeedingTarget(o))).Where(g => g.Target != 0).ToList();
        if (Intercept(all, boss.GameObjectId, me.GameObjectId, boss.Position, boss.HitboxRadius, me.Position, GriauleCenter) is not { } to) { sapling = 0; return null; }
        if (to.Id != sapling) RunLog.Add($"Saplings: going to {to.Spot}, {all.Count(g => g.Target == boss.GameObjectId)} of {all.Count} still free", LogKind.Detail);
        sapling = to.Id;
        return to.Spot;
    }

    private static unsafe ulong FeedingTarget(IGameObject o)
    {
        foreach (ref var t in ((FFXIVClientStructs.FFXIV.Client.Game.Character.Character*)o.Address)->Vfx.Tethers)
            if (t.Id == Feeding) return t.TargetId;
        return 0;
    }

    /// <summary>Which sapling to take and where to stand for it, or null when there's none left to take.</summary>
    public static (ulong Id, Vector3 Spot)? Intercept(List<Growth> all, ulong boss, ulong me, Vector3 bossAt, float bossSize, Vector3 from, Vector2 center)
    {
        int mine = all.FindIndex(g => g.Target == me);
        (ulong, Vector3)? best = null;
        float nearest = float.MaxValue;
        foreach (var g in mine >= 0 ? [all[mine]] : all.Where(g => g.Target == boss).ToList())
            foreach (var p in Line(g.Position, bossAt, bossSize, center))
            {
                float d = Flat(p, from);
                if (d >= nearest) continue;
                nearest = d;
                best = (g.Id, p);
            }
        return best;
    }

    /// <summary>The places on the line between a sapling and the boss that count: inside the boss, it's fed anyway.</summary>
    private static List<Vector3> Line(Vector3 sapling, Vector3 boss, float bossSize, Vector2 center)
    {
        var line = sapling - boss;
        float length = Flat(sapling, boss);
        var res = new List<Vector3>();
        for (float at = bossSize + 0.75f; at < length - 0.5f; at += 0.25f)
        {
            var p = boss + line * (at / length);
            if (Vector2.Distance(new(p.X, p.Z), center) < 17.5f) res.Add(p);
        }
        if (res.Count == 0 && length > 0.1f) res.Add(boss + line * Math.Clamp((bossSize + 0.75f) / length, 0, 1));
        return res;
    }

    private static float Flat(Vector3 a, Vector3 b) => Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));

    /// <summary>Where to stand right now, or null when there's nothing special to do.</summary>
    public Vector3? Now()
    {
        var hide = comets.Now();
        Still = hide != null;
        if (hide != null) return hide;
        if (Feed() is { } between) return between;
        foreach (var f in Fights)
        {
            var alive = Services.ObjectTable.OfType<IBattleNpc>().Where(o => o.BaseId == f.Enemy && o.CurrentHp > 0).ToList();
            var casting = alive.Where(o => o.IsCasting && o.CastActionId == f.Cast).ToList();
            if (casting.Count == 0) continue;

            foreach (var o in casting) seen[o.GameObjectId] = o.Position;
            var dead = seen.Where(s => alive.TrueForAll(o => o.GameObjectId != s.Key)).Select(s => s.Value).ToList();
            if (dead.Count != deadBefore)
            {
                deadBefore = dead.Count;
                var others = casting.Select(o => o.Position).ToList();
                spot = Best(dead, others, f.Radius, f.Center, f.ArenaRadius);
                RunLog.Add($"Deadly circles: one was killed at {string.Join(", ", dead)}; still casting at {string.Join(", ", others)}; standing at {spot?.ToString() ?? "nowhere safe yet"}");
            }
            return spot;
        }
        if (seen.Count > 0) Reset();
        return null;
    }

    /// <summary>The place inside a killed enemy's circle that's furthest from all the others.</summary>
    public static Vector3? Best(List<Vector3> dead, List<Vector3> others, float radius, Vector2 center, float arena)
    {
        Vector3? best = null;
        float clear = 0;
        foreach (var d in dead)
            for (float x = -radius; x <= radius; x += 0.5f)
                for (float z = -radius; z <= radius; z += 0.5f)
                {
                    var p = new Vector2(d.X + x, d.Z + z);
                    if (x * x + z * z > radius * radius || Vector2.Distance(p, center) > arena - 1) continue;
                    float nearest = others.Count == 0 ? float.MaxValue : others.Min(o => Vector2.Distance(p, new(o.X, o.Z)));
                    if (nearest <= clear) continue;
                    clear = nearest;
                    best = new Vector3(p.X, d.Y, p.Y);
                }
        return best;
    }
}
