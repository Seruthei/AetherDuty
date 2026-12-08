using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using AetherDuty.Game;
using Dalamud.Game.ClientState.Objects.Types;

namespace AetherDuty.Duty;

/// <summary>
/// Cinder Drift, second half: comets land, and about ten seconds later a meteor kills everyone who isn't behind one.
/// BossMod Reborn only marks the safe places when that attack starts casting, and it has no cast, so it never goes there.
/// BossMod doesn't know the fight at all. The numbers come from Reborn's module for it.
/// </summary>
internal sealed class Comets
{
    private const ushort CinderDrift = 897;
    private const uint Comet = 0x2D9A, Landing = 20011, Burst = 19124;
    /// <summary>The meteor hits 10.5 seconds after the landing. A little longer, since neither is seen to the moment.</summary>
    private const int Danger = 11_300;
    public static readonly Vector2 Center = new(100, 100);
    /// <summary>The arena is 20 wide from the middle. This stays off its edge.</summary>
    public const float Edge = 19.3f;

    private long landed = -60_000;
    private bool said;
    private Vector2? chosen;
    private int among;

    public void Reset() => (landed, said, chosen) = (-60_000, false, null);

    /// <summary>Where to go right now, or null when there's nothing to hide from.</summary>
    public Vector3? Now()
    {
        if (Services.ClientState.TerritoryType != CinderDrift) return null;
        var all = Services.ObjectTable.OfType<IBattleNpc>().ToList();
        if (all.Exists(o => o.IsCasting && o.CastActionId == Landing))
        {
            // Being close to one that lands hurts, so it waits until they're down.
            (landed, said, chosen) = (Pause.Now, false, null);
            return null;
        }
        if (Pause.Now - landed > Danger) return null;
        // One that's about to burst is no shelter anymore. They all do once the meteor has hit.
        var bursting = all.Where(o => o.IsCasting && o.CastActionId == Burst).Select(o => Flat(o.Position)).ToList();
        var comets = all.Where(o => o.BaseId == Comet).Select(o => (At: Flat(o.Position), Size: o.HitboxRadius)).ToList();
        var shelter = comets.Where(c => !bursting.Exists(b => Vector2.Distance(b, c.At) < 1)).ToList();
        var me = GameUi.Position;
        // It stays with one place unless the comets change.
        if (chosen == null || among != shelter.Count) (chosen, among) = (Behind(shelter, Flat(me), comets), shelter.Count);
        if (chosen is not { } spot)
        {
            if (!said && bursting.Count == 0 && Pause.Now - landed > 2000) { said = true; RunLog.Add($"Comets: no place to hide behind any of {comets.Count}", LogKind.Warning); }
            return null;
        }
        if (!said) RunLog.Add($"Comets: {comets.Count} landed, hiding from the meteor at {spot}", LogKind.Detail);
        said = true;
        var to = Toward(Flat(me), spot, comets);
        return new Vector3(to.X, me.Y, to.Y);
    }

    private static Vector2 Flat(Vector3 p) => new(p.X, p.Z);

    /// <summary>The best place with a comet between it and the middle: near you, and well inside its shadow.</summary>
    public static Vector2? Behind(List<(Vector2 At, float Size)> comets, Vector2 me, List<(Vector2 At, float Size)> all)
    {
        Vector2? best = null;
        float score = float.MaxValue;
        foreach (var (at, size) in comets)
        {
            float far = Vector2.Distance(at, Center);
            // In the middle itself there's no behind.
            if (far < 1) continue;
            var ahead = (at - Center) / far;
            var beside = new Vector2(-ahead.Y, ahead.X);
            float slope = MathF.Tan(MathF.Asin(Math.Min(size / far, 0.9f)));
            for (float x = far + 0.5f; x <= Math.Min(far + size + 6, Edge); x += 0.25f)
                for (float y = -size - 3; y <= size + 3; y += 0.25f)
                {
                    var p = Center + ahead * x + beside * y;
                    float inside = (x * slope - MathF.Abs(y)) * MathF.Cos(MathF.Atan(slope));   // how far from the edge of the shadow
                    // You stop within a yalm of it, so that much has to be safe too.
                    if (inside < 1.1f || x < far + 1.3f || Vector2.Distance(p, Center) > Edge || all.Exists(c => Vector2.Distance(p, c.At) < c.Size + 0.4f)) continue;
                    float s = Vector2.Distance(p, me) - 3 * Math.Min(inside, 2.5f);
                    if (s < score) (best, score) = (p, s);
                }
        }
        return best;
    }

    // ---------------- around the comets ----------------

    private const float Cell = 0.5f;
    private const int Side = 81;

    /// <summary>The map doesn't know about the comets, so this finds the way around them: how far you can go in a straight line.</summary>
    public static Vector2 Toward(Vector2 me, Vector2 to, List<(Vector2 At, float Size)> comets)
    {
        // Already touching one is no reason not to move.
        bool Blocked(Vector2 p, float room) => comets.Exists(c => Vector2.Distance(p, c.At) is var d && d < c.Size + room && d < Vector2.Distance(me, c.At) - 0.01f);
        bool Clear(Vector2 a, Vector2 b)
        {
            int n = (int)(Vector2.Distance(a, b) / 0.2f) + 1;
            for (int i = 0; i <= n; i++) if (Blocked(Vector2.Lerp(a, b, (float)i / n), 0.1f)) return false;
            return true;
        }
        if (Clear(me, to)) return to;

        static Vector2 Place(int i) => Center + new Vector2(i % Side - Side / 2, i / Side - Side / 2) * Cell;
        static int Index(Vector2 p) => (int)Math.Clamp(MathF.Round((p.X - Center.X) / Cell) + Side / 2, 0, Side - 1) + Side * (int)Math.Clamp(MathF.Round((p.Y - Center.Y) / Cell) + Side / 2, 0, Side - 1);
        // How far every place is from the goal, around the comets.
        int goal = Index(to);
        var cost = new Dictionary<int, float> { [goal] = 0 };
        var open = new PriorityQueue<int, float>();
        open.Enqueue(goal, 0);
        while (open.TryDequeue(out int at, out float c))
        {
            if (c > cost[at]) continue;
            for (int dx = -1; dx <= 1; dx++)
                for (int dz = -1; dz <= 1; dz++)
                {
                    int x = at % Side + dx, z = at / Side + dz, n = x + z * Side;
                    if (x is < 0 or >= Side || z is < 0 or >= Side || n == at) continue;
                    var p = Place(n);
                    if (Vector2.Distance(p, Center) > Edge + 0.5f || Blocked(p, 0.3f)) continue;
                    float total = c + (dx != 0 && dz != 0 ? 1.414f : 1) * Cell;
                    if (cost.TryGetValue(n, out float known) && known <= total) continue;
                    cost[n] = total;
                    open.Enqueue(n, total);
                }
        }
        // The best of what can be reached in a straight line. Within a yalm counts as being there, so it's always further than that.
        var best = to;
        float least = float.MaxValue;
        foreach (float far in new[] { 1.6f, 3, 5, 8, 12 })
            for (int i = 0; i < 48; i++)
            {
                var p = me + new Vector2(MathF.Cos(i * MathF.Tau / 48), MathF.Sin(i * MathF.Tau / 48)) * far;
                if (Vector2.Distance(p, Center) > Edge || !cost.TryGetValue(Index(p), out float rest) || far + rest >= least || !Clear(me, p)) continue;
                (best, least) = (p, far + rest);
            }
        return best;
    }
}