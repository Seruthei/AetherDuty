using System.Collections.Generic;
using System.Linq;

namespace AetherDuty.Duty;

/// <summary>Kinds of job that clear at about the same speed: physical ranged and casters apart from melee.</summary>
public enum JobKind { Tank, Healer, Melee, Ranged, Caster, Other }

/// <summary>Where a job's time for a dungeon came from.</summary>
public enum TimeFrom { Job, Alike, AnyJob, None }

/// <summary>How long a dungeon takes you on a particular job, when your jobs clear at different speeds.</summary>
public static class JobTimes
{
    private static readonly Dictionary<string, JobKind> Kinds = new(System.StringComparer.OrdinalIgnoreCase)
    {
        ["GLA"] = JobKind.Tank, ["PLD"] = JobKind.Tank, ["MRD"] = JobKind.Tank, ["WAR"] = JobKind.Tank, ["DRK"] = JobKind.Tank, ["GNB"] = JobKind.Tank,
        ["CNJ"] = JobKind.Healer, ["WHM"] = JobKind.Healer, ["SCH"] = JobKind.Healer, ["AST"] = JobKind.Healer, ["SGE"] = JobKind.Healer,
        ["PGL"] = JobKind.Melee, ["MNK"] = JobKind.Melee, ["LNC"] = JobKind.Melee, ["DRG"] = JobKind.Melee, ["ROG"] = JobKind.Melee,
        ["NIN"] = JobKind.Melee, ["SAM"] = JobKind.Melee, ["RPR"] = JobKind.Melee, ["VPR"] = JobKind.Melee,
        ["ARC"] = JobKind.Ranged, ["BRD"] = JobKind.Ranged, ["MCH"] = JobKind.Ranged, ["DNC"] = JobKind.Ranged,
        ["THM"] = JobKind.Caster, ["BLM"] = JobKind.Caster, ["ACN"] = JobKind.Caster, ["SMN"] = JobKind.Caster, ["RDM"] = JobKind.Caster,
        ["BLU"] = JobKind.Caster, ["PCT"] = JobKind.Caster,
    };

    public static JobKind Kind(string job) => Kinds.TryGetValue(job, out var k) ? k : JobKind.Other;

    /// <summary>
    /// How long a dungeon takes on a job: your last runs of it on that job; until there are some, on jobs of the same kind
    /// (Dark Knight for a Paladin); then on any job. Null with no runs of it at all.
    /// </summary>
    /// <param name="runs">Your finished runs of the dungeon, oldest first: the job's abbreviation and how long it took.</param>
    /// <param name="from">The jobs the time came from, for saying so.</param>
    public static (double? Seconds, TimeFrom From, string Jobs) For(string job, IReadOnlyList<(string Job, double Seconds)> runs)
    {
        var own = runs.Where(r => string.Equals(r.Job, job, System.StringComparison.OrdinalIgnoreCase)).TakeLast(20).ToList();
        if (own.Count > 0) return (own.Average(r => r.Seconds), TimeFrom.Job, job);
        var kind = Kind(job);
        var alike = kind == JobKind.Other ? [] : runs.Where(r => Kind(r.Job) == kind).TakeLast(20).ToList();
        if (alike.Count > 0) return (alike.Average(r => r.Seconds), TimeFrom.Alike, string.Join(", ", alike.Select(r => r.Job.ToUpperInvariant()).Distinct()));
        var any = runs.TakeLast(20).ToList();
        return any.Count > 0 ? (any.Average(r => r.Seconds), TimeFrom.AnyJob, "") : (null, TimeFrom.None, "");
    }
}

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
