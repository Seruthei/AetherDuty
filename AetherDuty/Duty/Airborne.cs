using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace AetherDuty.Duty;

/// <summary>
/// Tells from where you were the last moments whether you're being carried through the air, as by a wind current, or falling.
/// A path worked out up there starts from the wrong place, and can lead back over the edge once you've landed.
/// </summary>
public sealed class Airborne
{
    // Walking up the steepest stairs with every speed bonus stays under this, and so does a jump.
    private const float Climb = 2.2f;
    private const int Window = 300, Longest = 20_000;

    private readonly List<(long At, Vector3 Where)> seen = [];
    private bool flying;
    private long since;

    /// <summary>There's enough to go by.</summary>
    public bool Sure { get; private set; }

    /// <summary>Up or down faster than you can walk, and from then on until you stand still: at the top of the arc you hardly rise or fall.</summary>
    public bool Look(long now, Vector3 me)
    {
        // Not looked at for a while: what was before says nothing about now.
        if (seen.Count > 0 && (now - seen[^1].At > 1000 || now < seen[^1].At)) { seen.Clear(); flying = false; }
        seen.Add((now, me));
        // The newest one that's old enough stays, so what's kept always covers the whole window once there was time for it.
        while (seen.Count > 2 && now - seen[1].At >= Window) seen.RemoveAt(0);
        long span = now - seen[0].At;
        Sure = span >= Window;
        if (Math.Abs(me.Y - seen[0].Where.Y) > Climb * Math.Max(1f, span / (float)Window))
        {
            if (!flying) since = now;
            flying = true;
        }
        else if (flying && Sure && seen.All(s => Vector3.Distance(s.Where, me) < 0.5f)) flying = false;
        // Something else is moving you around then, and waiting longer doesn't help.
        if (flying && now - since > Longest) { flying = false; seen.Clear(); Sure = false; }
        return flying;
    }
}