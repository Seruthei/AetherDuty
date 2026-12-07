using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using AetherDuty.Game;
using Dalamud.Game.ClientState.Objects.Types;

namespace AetherDuty.Duty;

/// <summary>
/// Fights where enemies each cast a deadly circle and the only safe place is where one of them was killed.
/// BossMod knows the circles, but keeps attacking until the last moment; this says where to go as soon as one dies.
/// </summary>
internal sealed class SafeSpots
{
    private sealed record Circles(uint Enemy, uint Cast, float Radius, Vector2 Center, float ArenaRadius);

    private static readonly Circles[] Fights =
    [
        new(0x193F, 7372, 9, new(352, 392), 19),   // Baelsar's Wall, The Griffin: Blades of the Griffin casting Corrosion
    ];

    private readonly Dictionary<ulong, Vector3> seen = new();
    private int deadBefore;
    private Vector3? spot;

    public void Reset()
    {
        seen.Clear();
        deadBefore = 0;
        spot = null;
    }

    /// <summary>Where to stand right now, or null when there's nothing special to do.</summary>
    public Vector3? Now()
    {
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
