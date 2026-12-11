using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AetherDuty.Game;
using Lumina.Excel.Sheets;

namespace AetherDuty.Duty;

/// <summary>
/// Leveling your Trust members instead of your job. Before every run it reads where each member really is, works out the
/// fewest runs that get everyone in the expansion to its highest level (TrustPlanner), and does the first of them: the right
/// job, the right three and the right dungeon. Expansions go in order: Shadowbringers, then Endwalker, then Dawntrail.
/// Only used when Leveling is set to Trust members.
/// </summary>
internal static class TrustPlan
{
    public static bool Active(Configuration cfg) => cfg.Mode == PlayMode.Leveling && cfg.LevelTrust;

    /// <summary>The dungeon and party planned for the next run.</summary>
    public static DutyInfo? Duty { get; private set; }
    public static string[] Party { get; private set; } = [];

    /// <summary>Where the plan stands, in words, for the Leveling card. Empty before the first look.</summary>
    public static string Summary { get; private set; } = "";

    /// <summary>The parties the game allows, by expansion and your job; they only change with patches.</summary>
    private static readonly Dictionary<(int Expansion, uint Job, int Members), List<int[]>> parties = [];

    private static Dictionary<uint, long>? exp;

    /// <summary>What each Trust dungeon gives members below the expansion's highest level, by duty.</summary>
    private static Dictionary<uint, long> Exp => exp ??= Services.Data.GetExcelSheet<DawnContent>()
        .Where(r => r.Content.RowId != 0 && r.ExpBelowExMaxLvl > 0).GroupBy(r => r.Content.RowId).ToDictionary(g => g.Key, g => (long)g.First().ExpBelowExMaxLvl);

    public static uint Tank(Configuration cfg) => cfg.TrustTank != 0 ? cfg.TrustTank : JobPlan.Highest(JobPlan.Role.Tank);
    public static uint Damage(Configuration cfg) => cfg.TrustDamage != 0 ? cfg.TrustDamage : JobPlan.Highest(JobPlan.Role.Damage);
    /// <summary>The healer job, or 0 when none is used: a healer is a third way to bring members along, not a must.</summary>
    public static uint Healer(Configuration cfg) => cfg.TrustHealer switch
    {
        Configuration.NoHealer => 0,
        0 => JobPlan.Highest(JobPlan.Role.Healer, least: 71),
        var job => job,
    };

    /// <summary>Your jobs by the plan's role numbers: 0 tank, 1 damage, 2 healer (0 when none is used).</summary>
    private static uint[] Jobs(Configuration cfg) => [Tank(cfg), Damage(cfg), Healer(cfg)];

    /// <summary>Why it can't start, or null.</summary>
    public static string? Problem(Configuration cfg)
    {
        var chosen = new List<(uint, string)> { (Tank(cfg), "tank"), (Damage(cfg), "damage") };
        if (cfg.TrustHealer is not (0 or Configuration.NoHealer)) chosen.Add((cfg.TrustHealer, "healer"));
        foreach (var (job, role) in chosen)
        {
            if (job == 0) return $"Leveling Trust members needs a {role} job with a gear set";
            if (JobPlan.Level(job) == 0) return $"{JobPlan.Name(job)} isn't unlocked on this character";
            if (JobPlan.GearsetFor(job) == null) return $"Make a gear set for {JobPlan.Name(job)} first, so AetherDuty can switch to it";
            if (JobPlan.Level(job) < 71) return $"{JobPlan.Name(job)} has to be at least level 71 for Trust";
        }
        return null;
    }

    /// <summary>The Trust dungeons of an expansion that give experience and can be run.</summary>
    private static List<DutyInfo> Dungeons(Catalog catalog, int expansion) => catalog.Duties
        .Where(d => d.Trust && d.Expansion == expansion && Exp.ContainsKey(d.Id) && Catalog.Unlocked(d) && catalog.RouteFor(d) is { File.Missing.Count: 0 })
        .OrderBy(d => d.Level).ToList();

    /// <summary>
    /// Before a run: plans, switches to the job the plan wants and sets Duty and Party. Returns why the runs are over once every
    /// member who can be leveled is at the top.
    /// </summary>
    /// <param name="history">Past runs: a dungeon's average time counts towards the plan. Without any, every dungeon counts the
    /// same, and the plan is simply the fewest runs.</param>
    /// <param name="preview">Only work out the plan to show it: you end up on the job you started on.</param>
    public static async Task<string?> Next(Configuration cfg, Catalog catalog, IEnumerable<RunRecord> history, System.Action<string> status, CancellationToken ct,
                                           bool preview = false)
    {
        uint was = Services.PlayerState.ClassJob.RowId;
        try { return await Plan(cfg, catalog, history, status, ct, preview); }
        finally { if (preview && Services.PlayerState.ClassJob.RowId != was && JobPlan.GearsetFor(was) != null) await JobPlan.SwitchTo(was, status, ct); }
    }

    private static async Task<string?> Plan(Configuration cfg, Catalog catalog, IEnumerable<RunRecord> history, System.Action<string> status, CancellationToken ct,
                                            bool preview)
    {
        (Duty, Party) = (null, []);
        uint[] jobs = Jobs(cfg);
        foreach (int ex in catalog.Duties.Where(d => d.Trust).Select(d => d.Expansion).Distinct().Order())
        {
            var dungeons = Dungeons(catalog, ex);
            if (dungeons.Count == 0) continue;
            int cap = 50 + ex * 10;
            status("Looking at your Trust members");
            var (members, _) = await Trust.Look(dungeons[0], false, ct);
            if (members.Count == 0 || members.All(m => m.Level >= cap)) continue;

            // Who can come along with each job: learned once, by switching to it and asking the game.
            var allowed = new List<int[]>[jobs.Length];
            // The job you're on first, so a switch is only made when it's needed. A role without a job brings nobody.
            var order = Enumerable.Range(0, jobs.Length).OrderByDescending(r => jobs[r] == Services.PlayerState.ClassJob.RowId);
            foreach (int r in order)
            {
                if (jobs[r] == 0) { allowed[r] = []; continue; }
                if (!parties.TryGetValue((ex, jobs[r], members.Count), out var known))
                {
                    await JobPlan.SwitchTo(jobs[r], status, ct);
                    status("Finding out who can come along");
                    known = (await Trust.Look(dungeons[0], true, ct)).Parties;
                    parties[(ex, jobs[r], members.Count)] = known;
                    RunLog.Add($"Trust: as {JobPlan.Name(jobs[r])}, {known.Count} parties can be made", LogKind.Detail);
                }
                allowed[r] = known;
            }

            int current = System.Array.IndexOf(jobs, Services.PlayerState.ClassJob.RowId);
            var who = members.Select(m => new PlanMember(m.Name, m.Level, m.Exp)).ToList();
            // A dungeon you haven't run counts as long as the ones you have, so it's neither favoured nor avoided for that.
            var times = dungeons.ToDictionary(d => d.Id, d => Loot.Estimate.RunSeconds([], history, d.Id));
            double unknown = times.Values.Any(s => s != null) ? times.Values.Where(s => s != null).Average(s => s!.Value) : Assumed;
            // Your jobs can clear at different speeds: each job's own runs, then those of the same kind of job, then any job.
            var past = history.Where(r => r.Completed && r.Seconds > 30).ToList();
            string[] abbr = jobs.Select(JobPlan.Abbreviation).ToArray();
            var byJob = dungeons.ToDictionary(d => d.Id, d =>
            {
                var runs = past.Where(r => r.Duty == d.Id).Select(r => (r.Job, r.Seconds)).ToList();
                return abbr.Select(a => a.Length == 0 ? (null, TimeFrom.None, "") : JobTimes.For(a, runs)).ToArray();
            });
            var where = dungeons.Select(d => (Dungeon: new PlanDungeon(d.Id, d.Name, d.Level, Exp[d.Id], times[d.Id] ?? unknown,
                byJob[d.Id].Select(t => t.Seconds ?? 0).ToArray()), Measured: times[d.Id] != null)).ToList();
            JobTimesNote = dungeons.DistinctBy(d => d.Name).ToDictionary(d => d.Name, d => string.Join("\n", byJob[d.Id].Select((t, r) => abbr[r].Length == 0 ? "" : $"{JobPlan.Name(jobs[r])}: " + t.From switch
            {
                TimeFrom.Job => $"{Loot.Estimate.Time(t.Seconds!.Value)}, from your runs on it",
                TimeFrom.Alike => $"{Loot.Estimate.Time(t.Seconds!.Value)}, from your runs on {t.Jobs} until it has its own",
                TimeFrom.AnyJob => $"{Loot.Estimate.Time(t.Seconds!.Value)}, from your runs on any job until it or one like it has some",
                _ => $"{Loot.Estimate.Time(times[d.Id] ?? unknown)}, not run yet",
            }).Where(s => s.Length > 0)));
            int[] levels = jobs.Select(j => j == 0 ? 0 : JobPlan.Level(j)).ToArray();
            long[] jobExp = jobs.Select(j => j == 0 ? 0 : JobPlan.ExpInto(j)).ToArray();
            // What your job gets from a run, without bonuses: the game's figure, so the projection is on the safe side.
            var runExp = dungeons.ToDictionary(d => d.Id, d => (long)d.Exp);
            double between = Between + cfg.WaitBetween;
            var toNext = ToNext(members);
            string name = ex < Names.Length ? Names[ex] : "this expansion";
            status("Working out the quickest order of runs");
            // Searching takes a few seconds, so it's done off the game's thread to keep the game running smoothly meanwhile.
            var (plan, report) = await Task.Run(() =>
            {
                var found = TrustPlanner.Solve(who, cap, where.Select(w => w.Dungeon).ToList(), levels, allowed, toNext, current, between);
                var ahead = TrustPlanner.Project(found.Steps, who, cap, where.Select(w => w.Dungeon).ToList(), levels, jobExp, allowed, toNext,
                    id => runExp.GetValueOrDefault(id), Experience.ToNext, between);
                return (found.Steps, Explain(name, cap, members, who, where, levels, allowed, toNext, current, between, jobs, found, ahead));
            }, ct);
            Report = report;
            if (plan.Count == 0)
            {
                RunLog.Add($"Trust: no runs can level the rest of the {name} members further with your jobs", LogKind.Warning);
                continue;
            }
            var step = plan[0];
            Duty = catalog.Find(step.Dungeon.Id);
            Party = step.Party.Select(i => members[i].Name).ToArray();
            Summary = $"{name}: {plan.Count} run{(plan.Count == 1 ? "" : "s")} left. Next: {step.Dungeon.Name} as {JobPlan.Name(jobs[step.Role])} with {string.Join(", ", Party)}";
            RunLog.Add("Trust plan: " + Summary);
            RunLog.Add("Trust levels: " + string.Join(", ", members.Select(m => $"{m.Name} {m.Level}")), LogKind.Detail);
            if (!preview) await JobPlan.SwitchTo(jobs[step.Role], status, ct);
            return null;
        }
        Summary = "Every Trust member you can level is at their highest level";
        Report = null;
        return Summary;
    }

    /// <summary>For each dungeon of the last plan, the time it counts as on each of your jobs and where that came from.</summary>
    public static Dictionary<string, string> JobTimesNote { get; private set; } = [];

    /// <summary>Seconds a run is counted as when you haven't run that dungeon yet.</summary>
    public const double Assumed = 1200;
    /// <summary>Seconds between runs on top of your own wait: queueing, loading, travel.</summary>
    public const double Between = 90;

    // ---------------- what's shown in the Trust plan card ----------------

    internal sealed record MemberRow(string Name, int Level, double Into, int Runs, int Reaches);
    internal sealed record DungeonRow(string Name, int Level, long Exp, double Seconds, bool Measured, int Runs);
    /// <param name="Why">Short, when a dungeon with more EXP was open to this party: why it wasn't run. Empty otherwise.</param>
    /// <param name="WhyFull">The same, in full, for hovering.</param>
    internal sealed record StepRow(int Run, string Dungeon, string Job, string Party, string Levels, string Why, string WhyFull);
    internal sealed record Way(string Name, string How, int Runs, double Seconds, int Switches, bool Chosen);
    /// <param name="Proven">Nothing quicker exists. Otherwise no plan can be more than Short seconds quicker.</param>
    /// <param name="Ahead">The runs as they're expected to go, re-planned whenever one of your jobs levels into a new dungeon.</param>
    /// <param name="Changes">What changes the plan along the way, in order. Empty when nothing is expected to.</param>
    internal sealed record PlanReport(string Expansion, int Cap, List<MemberRow> Members, List<DungeonRow> Dungeons, List<StepRow> Steps,
                                      List<Way> Ways, double Between, System.DateTime When, bool Proven, double Short,
                                      List<StepRow> Ahead, List<string> Changes, int AheadRuns, double AheadSeconds);

    /// <summary>The last plan worked out, with everything that went into it, or null.</summary>
    public static PlanReport? Report { get; private set; }

    private static PlanReport Explain(string expansion, int cap, List<Trust.Member> members, List<PlanMember> who,
                                      List<(PlanDungeon Dungeon, bool Measured)> where, int[] levels, List<int[]>[] allowed,
                                      System.Func<int, long> toNext, int current, double between, uint[] jobs, PlanResult result,
                                      List<TrustPlanner.Projected> ahead)
    {
        var plan = result.Steps;
        var dungeons = where.Select(w => w.Dungeon).ToList();
        var after = TrustPlanner.Levels(who, cap, plan, toNext);
        var last = after.LastOrDefault() ?? who.Select(m => m.Level).ToArray();
        var rows = members.Select((m, i) => new MemberRow(m.Name, m.Level, m.Level >= cap || m.MaxExp <= 0 ? 0 : (double)m.Exp / m.MaxExp,
                                                          plan.Count(s => s.Party.Contains(i)), last[i])).ToList();
        var dungeonRows = where.Select(w => new DungeonRow(w.Dungeon.Name, w.Dungeon.Level, w.Dungeon.Exp, w.Dungeon.Seconds, w.Measured,
                                                           plan.Count(s => s.Dungeon.Id == w.Dungeon.Id))).ToList();
        string Name(int i) => members[i].Name;
        var start = who.Select(m => m.Level).ToArray();
        var steps = plan.Select((s, n) =>
        {
            var (why, full) = TrustPlanner.Why(s, n == 0 ? start : after[n - 1], levels[s.Role], dungeons, cap, plan.Count);
            return new StepRow(n + 1, s.Dungeon.Name, JobPlan.Name(jobs[s.Role]), string.Join(", ", s.Party.Select(Name)),
                               string.Join(", ", s.Party.Select(i => $"{after[n][i]}")), why, full);
        }).ToList();

        // A simple rule can run out of parties before everyone is there; that's said, so its fewer runs don't look better.
        bool Finishes(List<PlanStep> p) => (TrustPlanner.Levels(who, cap, p, toNext).LastOrDefault() ?? who.Select(m => m.Level).ToArray())
            .Select((level, i) => level >= cap || !allowed.Any(r => r.Any(party => party.Contains(i)))).All(ok => ok);
        Way Of(string name, string how, List<PlanStep> p, bool chosen) =>
            new(Finishes(p) ? name : name + " (gets stuck before everyone is leveled)", how, p.Count, TrustPlanner.Seconds(p, between) + TrustPlanner.Switches(p, current) * TrustPlanner.SwitchSeconds, TrustPlanner.Switches(p, current), chosen);
        // With every dungeon equally long, the quickest plan is the one with the fewest runs already.
        var fewest = dungeons.SelectMany(d => Enumerable.Range(0, jobs.Length).Select(d.Time)).Distinct().Count() <= 1 ? plan
            : TrustPlanner.Plan(who, cap, dungeons.Select(d => d with { Seconds = Assumed, ByRole = null }).ToList(), levels, allowed, toNext, current, between, budgetMs: 4000)
                .Select(s => s with { Dungeon = dungeons.First(d => d.Id == s.Dungeon.Id) }).ToList();
        var ways = new List<Way>
        {
            Of("This plan", "The order with the least time in total, searched over every job, party and dungeon", plan, true),
            Of("Fewest runs", "The same search, counting every dungeon as equally long", fewest, false),
            Of("Lowest members first", "Each run takes whoever is lowest, on whichever job brings them", TrustPlanner.ByRule(who, cap, dungeons, levels, allowed, toNext, false, current), false),
            Of("Switch job every run", "Like most written guides: a different job every run, in turn, each with whoever is lowest", TrustPlanner.ByRule(who, cap, dungeons, levels, allowed, toNext, true, current), false),
        };
        // The runs as they're expected to go, with what changes the plan.
        var aheadSteps = ahead.Select(a => a.Step).ToList();
        var aheadAfter = TrustPlanner.Levels(who, cap, aheadSteps, toNext);
        var aheadRows = ahead.Select((a, n) => new StepRow(n + 1, a.Step.Dungeon.Name, $"{JobPlan.Name(jobs[a.Step.Role])} ({a.JobLevel})",
            string.Join(", ", a.Step.Party.Select(Name)), string.Join(", ", a.Step.Party.Select(i => $"{aheadAfter[n][i]}")),
            a.Replanned ? "Worked out again after this run" : "",
            a.Replanned ? $"{JobPlan.Name(jobs[a.Step.Role])} reaches level {a.JobLevel} here, which opens " +
                          string.Join(", ", dungeons.Where(d => d.Level > a.WasLevel && d.Level <= a.JobLevel).Select(d => d.Name)) +
                          " for it. AetherDuty works the plan out again before every run, so from the next run it's expected to use that." : "")).ToList();
        var changes = aheadRows.Where(s => s.Why.Length > 0).Select(s => $"After run {s.Run}: {s.WhyFull}").ToList();
        return new PlanReport(expansion, cap, rows, dungeonRows, steps, ways, between, System.DateTime.Now, result.Proven, System.Math.Max(0, result.Seconds - result.AtLeast),
                              aheadRows, changes, aheadSteps.Count, TrustPlanner.Seconds(aheadSteps, between) + TrustPlanner.Switches(aheadSteps, current) * TrustPlanner.SwitchSeconds);
    }

    /// <summary>
    /// Experience from a level to the next. Members use the same table as you; where the game shows a member's own figure for
    /// their level, that one is used.
    /// </summary>
    private static System.Func<int, long> ToNext(List<Trust.Member> members)
    {
        var shown = members.Where(m => m.MaxExp > 0).GroupBy(m => m.Level).ToDictionary(g => g.Key, g => g.First().MaxExp);
        return level => shown.TryGetValue(level, out var e) ? e : Experience.ToNext(level);
    }

    private static readonly string[] Names = ["A Realm Reborn", "Heavensward", "Stormblood", "Shadowbringers", "Endwalker", "Dawntrail"];
}
