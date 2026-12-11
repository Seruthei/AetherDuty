using System.Collections.Generic;
using System.Linq;

namespace AetherDuty.Duty;

/// <param name="Seconds">How long a run takes you, or null when you haven't run it.</param>
/// <param name="First">Known to be the quickest, so until you've run it, it's picked over the others.</param>
public sealed record LevelOption(uint Id, long Exp, int Level, int ItemLevel, double? Seconds, bool First = false);

/// <summary>Which dungeon levels you quickest: the most EXP an hour, with your own run times. Kept apart from the game so it can be tested.</summary>
public static class LevelPick
{
    /// <summary>The time a run counts as before you've run anything, the same as the Trust plan's.</summary>
    public const double Assumed = 1200;

    /// <summary>
    /// The time each run counts as. A dungeon you haven't run counts as long as the ones you have, on average, so it's
    /// neither favoured nor avoided for being new. With no runs at all, every dungeon takes as long, so the pick is the
    /// one with the most EXP a run.
    /// </summary>
    public static double[] Times(IReadOnlyList<double?> own)
    {
        var known = own.Where(s => s is > 0).Select(s => s!.Value).ToList();
        double unknown = known.Count > 0 ? known.Average() : Assumed;
        return own.Select(s => s is > 0 ? s.Value : unknown).ToArray();
    }

    /// <summary>The one with the most EXP an hour. With the same, the most EXP a run, then the highest, then the lowest gear requirement.</summary>
    public static LevelOption? Best(IReadOnlyList<LevelOption> options)
    {
        if (options.Count == 0) return null;
        if (options.FirstOrDefault(o => o.First && o.Seconds is not > 0) is { } first) return first;
        var times = Times(options.Select(o => o.Seconds).ToList());
        return options.Select((o, i) => (o, Hour: o.Exp * 3600 / times[i]))
            .OrderByDescending(x => x.Hour).ThenByDescending(x => x.o.Exp).ThenByDescending(x => x.o.Level).ThenBy(x => x.o.ItemLevel)
            .First().o;
    }
}
