using System;
using System.Collections.Generic;
using System.Linq;

namespace AetherDuty.Loot;

/// <summary>How many runs and how much time a goal still takes. Rough on purpose: drop chances are community data.</summary>
public static class Estimate
{
    /// <summary>How many of an item one run gives on average, from the chances in the loot table. Over 100% means more than one. 0 when none is known.</summary>
    public static double PerRun(IEnumerable<LootSource> sources, uint item) =>
        sources.SelectMany(s => s.Items).Where(i => i.Id == item && i.Chance is > 0).Sum(i => (double)i.Chance!.Value / 100);

    /// <summary>Runs still needed, or null when there's nothing to go by.</summary>
    public static int? Runs(int need, double perRun) => need <= 0 ? 0 : perRun <= 0 ? null : (int)Math.Min(99_999, Math.Ceiling(need / perRun));

    /// <summary>How long a run of this duty takes: this session's runs first, then the last ones in the history.</summary>
    public static double? RunSeconds(IReadOnlyCollection<TimeSpan> session, IEnumerable<RunRecord> history, uint duty)
    {
        if (session.Count > 0) return session.Average(t => t.TotalSeconds);
        var past = history.Where(r => r.Duty == duty && r.Completed && r.Seconds > 30).TakeLast(20).ToList();
        return past.Count > 0 ? past.Average(r => r.Seconds) : null;
    }

    /// <summary>
    /// How long your runs of a dungeon take, for leveling, or null when you haven't run it. For Castrum Meridianum and
    /// The Praetorium only runs with cutscenes skipped the same way as now count, since their cutscenes are so long.
    /// </summary>
    public static double? LevelSeconds(IEnumerable<RunRecord> history, Duty.DutyInfo d, bool skipping) =>
        RunSeconds([], Duty.PathRules.LongCutscenes(d.Territory) ? history.Where(r => r.Skipped == skipping) : history, d.Id);

    public static string Time(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes}m" : t.TotalMinutes >= 1 ? $"{t.Minutes}m" : $"{t.Seconds}s";
    }

    /// <summary>"About 14 more runs, roughly 2h 10m", or null when it can't be said.</summary>
    public static string? Line(int need, double perRun, double? runSeconds)
    {
        if (need <= 0 || Runs(need, perRun) is not { } runs) return null;
        return $"About {runs:N0} more run{(runs == 1 ? "" : "s")}" + (runSeconds is { } s ? $", roughly {Time(runs * s)}" : "");
    }
}
