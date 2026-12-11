using System;
using System.Collections.Generic;
using System.Linq;

namespace AetherDuty.Duty;

/// <summary>A Trust member as the planner sees them: their level and the experience they have into it.</summary>
internal sealed record PlanMember(string Name, int Level, long Exp);

/// <summary>A Trust dungeon, the experience it gives each member below the expansion's highest level, and how long a run takes.</summary>
/// <param name="Seconds">How long a run takes on any job.</param>
/// <param name="ByRole">How long it takes on each of your jobs, when known apart; Seconds for the rest.</param>
internal sealed record PlanDungeon(uint Id, string Name, int Level, long Exp, double Seconds = 1200, double[]? ByRole = null)
{
    public double Time(int role) => ByRole is { } t && role >= 0 && role < t.Length && t[role] > 0 ? t[role] : Seconds;
    /// <summary>The quickest it can take on any job, for the least time a plan could still need.</summary>
    public double Fastest => ByRole is { Length: > 0 } t ? System.Math.Min(Seconds, t.Where(s => s > 0).DefaultIfEmpty(Seconds).Min()) : Seconds;
}

/// <summary>One run: which of your jobs (0 tank, 1 damage, 2 healer), who comes along, and where.</summary>
internal sealed record PlanStep(int Role, int[] Party, PlanDungeon Dungeon);

/// <summary>
/// A plan and how sure it is. Proven: nothing quicker exists. Otherwise it's the best found in the time, and AtLeast is the
/// least any plan could take, so the plan is at most Seconds - AtLeast from the quickest.
/// </summary>
internal sealed record PlanResult(List<PlanStep> Steps, bool Proven, double Seconds, double AtLeast, int Width);

/// <summary>
/// Works out the order of runs that gets every Trust member of an expansion to its highest level in the least time, starting
/// from wherever each member really is.
/// <list type="bullet">
/// <item>Each run gives every member in the party the dungeon's experience; leftover carries into the next level.</item>
/// <item>A member has to be at the dungeon's level to come, so a party can run the highest dungeon its lowest member allows.
/// That one is always the best for the party: the most experience for the same three. Where the highest is slow, the next
/// lower one is weighed too.</item>
/// <item>Who can come depends on your role, so the parties the game allows are given for each of your jobs.</item>
/// <item>A run costs the dungeon's time plus the time between runs, so fewer runs win unless a dungeon is far slower.</item>
/// </list>
/// It searches the runs ahead a step at a time, ranking each way of getting there by its time so far plus the least time that
/// could still be needed, and drops whatever can't beat the best plan found. When nothing had to be left out along the way,
/// the plan is proven the quickest; otherwise it says how far from the quickest it could be at most.
/// A job switch counts as a few seconds, so fewer switches win between equals.
/// </summary>
internal static class TrustPlanner
{
    /// <summary>Seconds a job switch is counted as: putting on the gear set and waiting for it.</summary>
    public const double SwitchSeconds = 10;

    /// <summary>What's kept of a way of getting somewhere: the runs so far, as a chain back to the start.</summary>
    private sealed class Trail(Trail? before, PlanStep step)
    {
        public readonly Trail? Before = before;
        public readonly PlanStep Step = step;
    }

    private sealed class Node
    {
        /// <summary>Each member's experience in all, counted from the lowest member's level.</summary>
        public required long[] Total;
        public int Role = -1;
        public double Cost, Score;
        public long Left;
        public Trail? Trail;
    }

    public static List<PlanStep> Plan(IReadOnlyList<PlanMember> members, int cap, IReadOnlyList<PlanDungeon> dungeons, int[] jobLevels,
                                      IReadOnlyList<int[]>[] parties, Func<int, long> toNext, int lastRole = -1, double between = 90,
                                      int beam = 50000, long budgetMs = 8000) =>
        Solve(members, cap, dungeons, jobLevels, parties, toNext, lastRole, between, beam, budgetMs).Steps;

    /// <param name="members">Everyone in the expansion's Trust.</param>
    /// <param name="cap">The expansion's highest level: members stop gaining experience there.</param>
    /// <param name="dungeons">The Trust dungeons that can be run.</param>
    /// <param name="jobLevels">The level of each of your jobs: a dungeon above it can't be run on that job.</param>
    /// <param name="parties">For each of your jobs, the parties of three the game allows, as member indexes; empty for a job not used.</param>
    /// <param name="toNext">Experience from a level to the next.</param>
    /// <param name="lastRole">The job you're on now, as an index into the jobs, so staying on it is preferred; -1 for none of them.</param>
    /// <param name="between">Seconds every run costs on top of the dungeon: queueing, travel, waiting.</param>
    /// <param name="beam">The most ways kept at each step in the widest search.</param>
    /// <param name="budgetMs">About how long the searches may take in all. Run it off the game's thread.</param>
    public static PlanResult Solve(IReadOnlyList<PlanMember> members, int cap, IReadOnlyList<PlanDungeon> dungeons, int[] jobLevels,
                                   IReadOnlyList<int[]>[] parties, Func<int, long> toNext, int lastRole = -1, double between = 90,
                                   int beam = 50000, long budgetMs = 8000)
    {
        var nothing = new PlanResult([], true, 0, 0, 0);
        int n = members.Count;
        // A job whose parties aren't known can't be planned with: as if nobody could come along with it.
        parties = parties.Select(r => r ?? []).ToArray();
        // Only members who can ever come along count towards being done.
        var reachable = new HashSet<int>(parties.SelectMany(r => r).SelectMany(p => p));
        if (n == 0 || reachable.Count == 0) return nothing;
        int low = members.Min(m => m.Level);
        if (low >= cap || reachable.All(i => members[i].Level >= cap)) return nothing;

        // Experience as one number for each member: what it takes from the lowest level to theirs, plus what they have into it.
        var cum = new long[cap - low + 1];
        for (int k = 0; k < cap - low; k++) cum[k + 1] = cum[k] + Math.Max(1, toNext(low + k));
        long top = cum[^1];
        long At(int level) => level <= low ? 0 : level >= cap ? top : cum[level - low];
        var start = new Node { Total = members.Select(m => m.Level >= cap ? top : Math.Min(top, At(m.Level) + Math.Max(0, m.Exp))).ToArray(), Role = lastRole };

        // A dungeon is open to a party once its lowest member has the experience of the dungeon's level.
        // Most experience first; one that gives no more and takes no less time than another is never worth running.
        var all = dungeons.Where(d => d.Exp > 0).OrderByDescending(d => d.Exp).ThenBy(d => d.Seconds).Select(d => (Dungeon: d, Needs: At(d.Level))).ToList();
        if (all.Count == 0) return nothing;
        int roles = parties.Length;
        var open = Enumerable.Range(0, roles).Select(r => all.Where(d => d.Dungeon.Level <= jobLevels[r]).ToArray()).ToArray();
        var either = all.Where(d => d.Dungeon.Level <= jobLevels.Max()).ToArray();
        if (either.Length == 0) return nothing;
        double cheapest = either.Min(d => d.Dungeon.Fastest) + between;

        // The fewest runs one member could still need: every run the best dungeon their own level opens.
        // No party can do better for them, since a party runs at its lowest member's level.
        const int Never = 10000;
        var needs = new Dictionary<long, int>();
        int Need(long total)
        {
            if (total >= top) return 0;
            if (needs.TryGetValue(total, out int known)) return known;
            int runs = 0;
            long x = total;
            while (x < top && runs < Never)
            {
                int i = Array.FindIndex(either, d => d.Needs <= x);
                if (i < 0) { runs = Never; break; }
                x += either[i].Dungeon.Exp;
                runs++;
            }
            return needs[total] = runs;
        }

        // For every group of members, the most of them one party can hold. Two who only heal can't share a run, so
        // their runs add up; one tank comes along a run, and only on your damage job. These limits make the estimate sharp.
        bool masks = n <= 10;
        var partyMasks = parties.SelectMany(r => r).Select(p => p.Aggregate(0, (m, i) => m | 1 << i)).Distinct().ToArray();
        var slots = new int[masks ? 1 << n : 0];
        for (int m = 1; m < slots.Length; m++) slots[m] = partyMasks.Max(p => System.Numerics.BitOperations.PopCount((uint)(p & m)));
        var sums = new int[slots.Length];
        var need = new int[n];

        // The fewest runs still needed: for every group, the runs its members need between them, shared by how many fit in a run.
        int RunsLeft(long[] total)
        {
            int most = 0, sum = 0;
            for (int i = 0; i < n; i++)
            {
                need[i] = reachable.Contains(i) ? Need(total[i]) : 0;
                most = Math.Max(most, need[i]);
                sum += need[i];
            }
            int least = Math.Max(most, (sum + 2) / 3);
            for (int m = 1; m < slots.Length; m++)
            {
                sums[m] = sums[m & (m - 1)] + need[System.Numerics.BitOperations.TrailingZeroCount(m)];
                if (slots[m] > 0) least = Math.Max(least, (sums[m] + slots[m] - 1) / slots[m]);
            }
            return least;
        }

        // Members the game treats alike, such as two who can only deal damage: which of them has which experience makes no
        // difference to what's still needed, so such ways count as one.
        int Mask(int[] p, int i, int j) => p.Aggregate(0, (m, k) => m | 1 << (k == i ? j : k == j ? i : k));
        bool Alike(int i, int j) => parties.All(r => r.Select(p => Mask(p, -1, -1)).ToHashSet().SetEquals(r.Select(p => Mask(p, i, j))));
        var group = Enumerable.Range(0, n).ToArray();
        for (int i = 0; i < n; i++)
            for (int j = i + 1; j < n; j++)
                if (group[j] == j && group[i] == i && Alike(i, j)) group[j] = i;
        var alike = Enumerable.Range(0, n).GroupBy(i => group[i]).Select(g => g.ToArray()).Where(g => g.Length > 1).ToArray();
        var sorted = new long[n];
        var some = new long[n];
        (ulong, ulong, int) Same(long[] total, int role)
        {
            Array.Copy(total, sorted, n);
            foreach (var g in alike)
            {
                for (int k = 0; k < g.Length; k++) some[k] = total[g[k]];
                Array.Sort(some, 0, g.Length);
                for (int k = 0; k < g.Length; k++) sorted[g[k]] = some[k];
            }
            return Key(sorted, role);
        }

        bool Done(long[] total)
        {
            foreach (int i in reachable) if (total[i] < top) return false;
            return true;
        }

        double atLeast = RunsLeft(start.Total) * cheapest;

        // Something to beat from the start: the simple rules.
        List<PlanStep> best = [];
        double bestCost = double.MaxValue;
        foreach (bool alternate in new[] { false, true })
        {
            var rule = ByRule(members, cap, dungeons, jobLevels, parties, toNext, alternate, lastRole);
            if (rule.Count == 0 || !Finishes(members, cap, rule, toNext, reachable)) continue;
            double cost = Seconds(rule, between) + Switches(rule, lastRole) * SwitchSeconds;
            if (cost < bestCost) (best, bestCost) = (rule, cost);
        }

        // Searches keeping more ways each time. Each starts from the best plan so far and drops whatever can't beat it.
        // A search that never had to leave a way out has looked at everything that could be quicker: the plan is then proven.
        const double Tie = 1e-6;
                // Job switches aren't in the estimate, so a plan that's only one switch away from it counts as there.
        bool Reached() => best.Count > 0 && bestCost <= atLeast + Math.Min(1, Switches(best, lastRole)) * SwitchSeconds + Tie;
        bool proven = Reached();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        long took = 0;
        int width = 0;
        foreach (int w in new[] { 500, 5000, 50000 })
        {
            if (proven || w > Math.Max(beam, 500)) break;
            // A search costs about as much more as it keeps more ways.
            if (width > 0 && clock.ElapsedMilliseconds + took * w / width > budgetMs) break;
            long at = clock.ElapsedMilliseconds;
            proven = Search(w) || Reached();
            (took, width) = (clock.ElapsedMilliseconds - at, w);
        }
        return new PlanResult(best, proven, best.Count == 0 ? 0 : bestCost, Math.Min(atLeast, best.Count == 0 ? atLeast : bestCost), width);

        // True when nothing was left out, so nothing quicker than the best plan exists.
        bool Search(int keep)
        {
            bool complete = true;
            var nodes = new List<Node> { start };
            var child = new long[n];
            for (int depth = 0; depth < 200 && nodes.Count > 0; depth++)
            {
                var next = new Dictionary<(ulong, ulong, int), Node>();
                foreach (var x in nodes)
                    for (int role = 0; role < roles; role++)
                    {
                        double turn = x.Role >= 0 && x.Role != role ? SwitchSeconds : 0;
                        foreach (var party in parties[role])
                        {
                            long lowest = long.MaxValue;
                            foreach (int i in party) lowest = Math.Min(lowest, x.Total[i]);
                            if (lowest >= top) continue;                    // nobody in it has anything to gain
                            double fastest = double.MaxValue;
                            foreach (var (d, wants) in open[role])
                            {
                                double took = d.Time(role);
                                if (wants > lowest || took >= fastest) continue;
                                fastest = took;
                                double cost = x.Cost + took + between + turn;
                                if (cost >= bestCost - Tie) continue;
                                Array.Copy(x.Total, child, n);
                                foreach (int i in party) child[i] = Math.Min(top, child[i] + d.Exp);
                                if (Done(child))
                                {
                                    bestCost = cost;
                                    best = Steps(new Trail(x.Trail, new PlanStep(role, party, d)));
                                    continue;
                                }
                                double score = cost + RunsLeft(child) * cheapest;
                                if (score >= bestCost - Tie) continue;
                                var key = Same(child, role);
                                if (next.TryGetValue(key, out var had) && had.Cost <= cost) continue;
                                long left = 0;
                                foreach (int i in reachable) left += top - child[i];
                                next[key] = new Node { Total = (long[])child.Clone(), Role = role, Cost = cost, Score = score, Left = left,
                                                       Trail = new Trail(x.Trail, new PlanStep(role, party, d)) };
                            }
                        }
                    }
                // The best plan may have got better since these were kept.
                var kept = next.Values.Where(v => v.Score < bestCost - Tie);
                if (next.Count > keep)
                {
                    var order = kept.OrderBy(v => v.Score).ThenBy(v => v.Left).ToList();
                    if (order.Count > keep) { complete = false; order.RemoveRange(keep, order.Count - keep); }
                    nodes = order;
                }
                else nodes = kept.ToList();
            }
            return complete && nodes.Count == 0;
        }
    }

    private static (ulong, ulong, int) Key(long[] total, int role)
    {
        ulong a = 14695981039346656037, b = 0x9E3779B97F4A7C15;
        foreach (long t in total)
        {
            a = (a ^ (ulong)t) * 1099511628211;
            b = System.Numerics.BitOperations.RotateLeft(b ^ ((ulong)t * 0xC2B2AE3D27D4EB4F), 31) * 0x165667B19E3779F9;
        }
        return (a, b, role);
    }

    private static List<PlanStep> Steps(Trail? end)
    {
        var steps = new List<PlanStep>();
        for (var x = end; x != null; x = x.Before) steps.Add(x.Step);
        steps.Reverse();
        return steps;
    }

    private static bool Finishes(IReadOnlyList<PlanMember> members, int cap, List<PlanStep> steps, Func<int, long> toNext, HashSet<int> reachable)
    {
        var last = Levels(members, cap, steps, toNext).LastOrDefault();
        return last != null && reachable.All(i => last[i] >= cap);
    }

    /// <summary>Members' levels after each step, in order: one array per step.</summary>
    public static List<int[]> Levels(IReadOnlyList<PlanMember> members, int cap, IEnumerable<PlanStep> steps, Func<int, long> toNext)
    {
        var level = members.Select(m => m.Level).ToArray();
        var exp = members.Select(m => m.Exp).ToArray();
        var after = new List<int[]>();
        foreach (var s in steps)
        {
            foreach (int i in s.Party)
            {
                if (level[i] >= cap) continue;
                exp[i] += s.Dungeon.Exp;
                while (level[i] < cap && exp[i] >= toNext(level[i])) { exp[i] -= toNext(level[i]); level[i]++; }
            }
            after.Add((int[])level.Clone());
        }
        return after;
    }

    /// <summary>
    /// Why a run isn't in a dungeon that gives more EXP, when one was open to its party: short, and in full. Empty when the
    /// run is already in the best dungeon its party and job allow.
    /// Running the bigger one instead never takes fewer runs in all: the plan already gets everyone to the cap, and more EXP
    /// only keeps every later dungeon open. So the extra EXP would end up past the cap, and the shorter run saves time.
    /// </summary>
    /// <param name="before">Every member's level before this run.</param>
    /// <param name="jobLevel">The level of the job this run is on.</param>
    public static (string Short, string Full) Why(PlanStep step, int[] before, int jobLevel, IReadOnlyList<PlanDungeon> dungeons, int cap, int runs)
    {
        int lowest = step.Party.Min(i => before[i]);
        var bigger = dungeons.Where(d => d.Exp > step.Dungeon.Exp && d.Level <= lowest && d.Level <= jobLevel)
            .OrderByDescending(d => d.Exp).FirstOrDefault();
        if (bigger == null) return ("", "");
        double longer = bigger.Time(step.Role) - step.Dungeon.Time(step.Role);
        string name = bigger.Name.StartsWith("The ") ? bigger.Name[4..] : bigger.Name;
        string time = longer >= 60 ? $"{Math.Round(longer / 60)}m" : $"{Math.Round(longer)}s";
        string brief = longer > 0 ? $"{name} was open too, but saves no run; this is {time} shorter" : $"{name} was open too, but saves no run";
        string full = $"{bigger.Name} was open to this party too, and gives more EXP: {Millions(bigger.Exp)} a member against {Millions(step.Dungeon.Exp)}. " +
                      $"But members stop at level {cap}, and anything past it is thrown away. AetherDuty found no order where running {bigger.Name} here " +
                      $"gets everyone to {cap} in fewer than {runs} runs, so its extra EXP would end up thrown away. " +
                      (longer > 0 ? $"{step.Dungeon.Name} takes about {time} less in your runs, so it's the quicker pick." : "Either one would do.");
        return (brief, full);
    }

    private static string Millions(long exp) => $"{exp / 1_000_000.0:0.##}M";

    /// <summary>One run of a projection, and what it's expected to do for your job.</summary>
    /// <param name="JobLevel">The level of the run's job after it.</param>
    /// <param name="Replanned">The plan was worked out again after this run, because the job reached a level that opens a dungeon.</param>
    internal sealed record Projected(PlanStep Step, int WasLevel, int JobLevel, bool Replanned);

    /// <summary>
    /// The runs as AetherDuty is expected to do them. A plan keeps your jobs' levels as they are, but your job earns EXP every
    /// run too. Before every run the plan is worked out again; it only comes out differently when a job has reached a level
    /// that opens a dungeon it couldn't enter, so that's when it's worked out again here.
    /// </summary>
    /// <param name="plan">The plan worked out now.</param>
    /// <param name="jobExp">The EXP each of your jobs has into its level.</param>
    /// <param name="runExp">The EXP your job gets from a run of a dungeon.</param>
    /// <param name="jobToNext">EXP from a level to the next, for your jobs.</param>
    public static List<Projected> Project(List<PlanStep> plan, IReadOnlyList<PlanMember> members, int cap, IReadOnlyList<PlanDungeon> dungeons,
                                          int[] jobLevels, long[] jobExp, IReadOnlyList<int[]>[] parties, Func<int, long> toNext,
                                          Func<uint, long> runExp, Func<int, long> jobToNext, double between, long budgetMs = 1500)
    {
        var who = members.ToList();
        var levels = (int[])jobLevels.Clone();
        var exp = (long[])jobExp.Clone();
        var rest = plan;
        var done = new List<Projected>();
        while (rest.Count > 0 && done.Count < 300)
        {
            var step = rest[0];
            // The members, as the run leaves them.
            var after = Levels(who, cap, [step], toNext)[0];
            var into = who.Select(m => m.Exp).ToArray();
            foreach (int i in step.Party)
            {
                if (who[i].Level >= cap) continue;
                into[i] += step.Dungeon.Exp;
                for (int l = who[i].Level; l < after[i]; l++) into[i] -= toNext(l);
            }
            who = who.Select((m, i) => m with { Level = after[i], Exp = after[i] >= cap ? 0 : into[i] }).ToList();
            // Your job, as the run leaves it.
            int r = step.Role, was = levels[r];
            exp[r] += runExp(step.Dungeon.Id);
            while (levels[r] < cap && jobToNext(levels[r]) > 0 && exp[r] >= jobToNext(levels[r])) { exp[r] -= jobToNext(levels[r]); levels[r]++; }
            bool opens = dungeons.Any(d => d.Level > was && d.Level <= levels[r]);
            done.Add(new Projected(step, was, levels[r], opens));
            rest = opens ? Solve(who, cap, dungeons, levels, parties, toNext, r, between, 5000, budgetMs).Steps : rest.Skip(1).ToList();
        }
        return done;
    }

    /// <summary>Seconds a list of runs takes, with the time between runs.</summary>
    public static double Seconds(IEnumerable<PlanStep> steps, double between = 90) => steps.Sum(s => s.Dungeon.Time(s.Role) + between);

    /// <summary>How often the job changes along a list of runs.</summary>
    public static int Switches(IReadOnlyList<PlanStep> steps, int lastRole = -1)
    {
        int n = 0, role = lastRole;
        foreach (var s in steps)
        {
            if (role >= 0 && s.Role != role) n++;
            role = s.Role;
        }
        return n;
    }

    /// <summary>
    /// Run by rule instead of by plan, for comparing: each run takes whoever is lowest. <paramref name="alternate"/> also switches
    /// job every run, the way most written guides lay it out. Either way the highest dungeon the party allows is run.
    /// </summary>
    public static List<PlanStep> ByRule(IReadOnlyList<PlanMember> members, int cap, IReadOnlyList<PlanDungeon> dungeons, int[] jobLevels,
                                        IReadOnlyList<int[]>[] parties, Func<int, long> toNext, bool alternate, int lastRole = -1)
    {
        var useful = dungeons.Where(d => d.Exp > 0).OrderByDescending(d => d.Level).ThenByDescending(d => d.Exp).ToList();
        var reachable = new HashSet<int>(parties.SelectMany(r => r).SelectMany(p => p));
        var level = members.Select(m => m.Level).ToArray();
        var exp = members.Select(m => m.Exp).ToArray();
        var steps = new List<PlanStep>();
        int role = lastRole < 0 ? 0 : lastRole;
        int count = parties.Length;
        bool Useful(int r) => parties[r].Any(p => p.Any(i => level[i] < cap));
        // The next job in turn that still brings someone who isn't done.
        int After(int r)
        {
            for (int k = 1; k <= count; k++)
                if (Useful((r + k) % count)) return (r + k) % count;
            return -1;
        }
        // How far a member still has to go: the lowest, and least far into their level, first.
        double Behind(int i) => level[i] >= cap ? double.MaxValue : level[i] + (double)exp[i] / Math.Max(1, toNext(level[i]));
        while (steps.Count < 300 && !reachable.All(i => level[i] >= cap))
        {
            int[] roles = alternate ? [steps.Count == 0 && Useful(role) ? role : After(role)] : Enumerable.Range(0, count).ToArray();
            if (roles[0] < 0) break;
            var pick = roles.SelectMany(r => parties[r].Where(p => p.Any(i => level[i] < cap)).Select(p => (Role: r, Party: p)))
                .Select(x => (x.Role, x.Party, Dungeon: useful.FirstOrDefault(d => d.Level <= x.Party.Min(i => level[i]) && d.Level <= jobLevels[x.Role])))
                .Where(x => x.Dungeon != null)
                .OrderBy(x => x.Party.Where(i => level[i] < cap).Select(Behind).DefaultIfEmpty(double.MaxValue).Min())
                .ThenBy(x => x.Party.Sum(i => Math.Min(Behind(i), cap)))
                .FirstOrDefault();
            if (pick.Party == null)
            {
                // With alternating, a job that can't run anything now hands over to the others, picking as without alternating.
                if (alternate) { alternate = false; continue; }
                break;
            }
            role = pick.Role;
            steps.Add(new PlanStep(pick.Role, pick.Party, pick.Dungeon!));
            foreach (int i in pick.Party)
            {
                if (level[i] >= cap) continue;
                exp[i] += pick.Dungeon!.Exp;
                while (level[i] < cap && exp[i] >= toNext(level[i])) { exp[i] -= toNext(level[i]); level[i]++; }
            }
        }
        return steps;
    }
}
