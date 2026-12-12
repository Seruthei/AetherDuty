using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using AetherDuty.Game;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using ECommons.Automation;

namespace AetherDuty.Duty;

/// <summary>Walks one route through a duty until the game says the duty is complete.</summary>
/// <param name="hold">Pauses the run with a reason, so you can sort it out and resume.</param>
internal sealed class PathRunner(Configuration cfg, RouteOption route, EntryMode mode, Func<bool> completed, Action<string> status, Action<string> hold)
{
    private const int NudgeMs = 8000, StillMs = 1800, LandedMs = 400;
    private readonly HashSet<ulong> opened = [];
    private readonly PathFile path = route.File;
    private bool stopForCombat = true;
    private readonly HashSet<int> beaten = [];
    private readonly CrucibleBoard? board = Crucible.IsBoard(route.File.Territory) ? new(cfg, completed, hold) : null;
    private int furthest, logged = -1;
    private bool rebuilt;
    private long repeatingSince = -1;

    /// <summary>Trying out a route: being stuck is for whoever is building it to look at.</summary>
    public bool Trial { get; init; }
    /// <summary>Whether the duty may be left and started over when this run can't go on.</summary>
    public Func<bool> MayRestart { get; init; } = () => false;
    /// <summary>Told where it was stuck, when it sorts that out by itself.</summary>
    public Action<string>? WasStuck { get; init; }

    public int Deaths { get; private set; }
    /// <summary>The step each death happened on.</summary>
    public List<int> DiedAt { get; } = [];
    private bool dying;
    public int Index { get; private set; }
    public List<PathStep> Steps => path.Steps;
    public RouteOption Route => route;
    public EntryMode Mode => mode;

    /// <param name="inside">You were already in the duty: start from where you are, not from the first step.</param>
    /// <param name="from">The step to start from instead, or -1.</param>
    /// <param name="last">Stop after this step.</param>
    public async Task Run(bool inside, CancellationToken ct, int from = -1, int last = int.MaxValue)
    {
        Pause.StartsStepOver = true;
        PathRules.VariantPath = PathRules.VariantPaths.Any(v => v.Path == cfg.VariantPath) ? cfg.VariantPath : 1;
        Services.Framework.Update += Steer;
        if (board != null) { onwardSince = Pause.Now; Services.Framework.Update += Attend; }
        try
        {
            if (from >= 0) CarryOnAt(from);
            else if (inside) CarryOnAt(Locate(path.Steps, GameUi.Position, -1, Skip));
            await Walkthrough(last, ct);
        }
        finally
        {
            Services.Framework.Update -= Steer;
            Services.Framework.Update -= Attend;
            BossModules.Restore(cfg);
            Pause.StartsStepOver = false;
        }
    }

    /// <summary>Sets the step, and switches combat and attacking the way the route would have them there.</summary>
    private void CarryOnAt(int at)
    {
        Index = at;
        logged = -1;
        repeatingSince = -1;
        stopForCombat = attacking = bossMod = true;
        BossModules.Restore(cfg);
        foreach (var s in path.Steps.Take(at).Where(s => !Skip(s)))
            switch (s.Name)
            {
                case "Boss": stopForCombat = attacking = bossMod = true; break;
                case "StopForCombat": stopForCombat = StopsForCombat(s); break;
                case "Rotation": attacking = On(s); break;
                case "BossMod": bossMod = On(s); break;
                case "DisableBMModule": BossModules.Switch(cfg, s.Arg(0), Off(s)); break;
                case "DutySpecificCode" when path.Territory == PathRules.MerchantsTale && s.Arg(0) == "2": stopForCombat = attacking = bossMod = true; break;
            }
        Ipc.Attacks(cfg, attacking);
        RunLog.Add($"Carrying on from step {Index + 1} at {GameUi.Position}", LogKind.Detail);
    }

    private void AfterPause()
    {
        engaging = holding = false;
        safeSpots.Reset();
        // Still about where you paused: the same step again. Otherwise the part of the route you took yourself is skipped.
        CarryOnAt(Vector3.Distance(GameUi.Position, Pause.Position) < 10 || GameUi.Dead ? Index : Locate(path.Steps, GameUi.Position, Index, Skip));
    }

    private async Task Walkthrough(int last, CancellationToken ct)
    {
        Ipc.Attacks(cfg, true);
        while (!Finished && Index <= last)
        {
            ct.ThrowIfCancellationRequested();
            try { await Step(ct); }
            catch (Resumed) { AfterPause(); }
        }
        Ipc.StopMoving();
        if (board?.Won == false) throw new RunStopped("You were beaten on this board");
        if (board?.Won == true) await Wait.For(() => !GameUi.IsReady("XBMResult"), 10_000, ct);
    }

    private long onwardSince;
    private int onwardFrom;

    /// <summary>On a Crucible board: answers its windows next to the route, and asks for help when nothing moves on.</summary>
    private void Attend(Dalamud.Plugin.Services.IFramework _)
    {
        if (Pause.On) return;
        board!.Tick();
        if (GameUi.InCombat || furthest > onwardFrom) (onwardSince, onwardFrom) = (Pause.Now, furthest);
        else if (Pause.Now - onwardSince > 300_000 && !Finished)
        {
            onwardSince = Pause.Now;
            hold("nothing has moved on for 5 minutes");
        }
    }

    // Hall of the Novice exercises can end without the game announcing it.
    private bool over;

    /// <summary>A Crucible board is only over once its results are done, which is after the game calls it complete.</summary>
    private bool Finished => over || (board != null ? board.Won != null : completed());

    private async Task Step(CancellationToken ct)
    {
        if (mode == EntryMode.Novice && Index >= path.Steps.Count)
        {
            status("Exercise finished");
            await Wait.For(() => Finished || !GameUi.InDuty && !GameUi.Loading, 15_000, ct);
            over = true;
            return;
        }
        Connection.Check();                                              // logged out isn't the same as having left
        if (!GameUi.InDuty && !GameUi.Loading) throw new RunStopped("Left the duty before it was finished");
        if (GameUi.Dead) { await Recover(ct); return; }
        dying = false;
        if (Index < 0) Index = 0;
        if (Index >= path.Steps.Count)
        {
            status("Route finished, waiting for the duty to complete");
            // Complete, but the results never came up.
            if (board != null && completed() && !await Wait.For(() => Finished || GameUi.Dead, 30_000, ct)) { over = true; return; }
            if (!await Wait.For(() => Finished || GameUi.Dead, 120_000, ct)) { await Stuck("the route ended but the duty isn't complete", ct); }
            return;
        }

        var step = path.Steps[Index];
        if (Skip(step) || !PathRules.Holds(step)) { Index++; return; }
        status($"Step {Index + 1}/{path.Steps.Count}: {step.Name}{(step.Note.Length > 0 ? $" ({step.Note})" : "")}");

        if (logged != Index) RunLog.Add($"Step {Index + 1}/{path.Steps.Count} {step.Name} {(step.Name.Equals("ChatCommand", StringComparison.OrdinalIgnoreCase) ? Privacy.Command(step.Arg(0)) : string.Join(" ", step.Args))} from {GameUi.Position}", LogKind.Detail);
        logged = Index;
        furthest = Math.Max(furthest, Index);

        int at = Index;
        if (step.Name == "Boss" && !beaten.Contains(Index)) await Gather(ct);
        if (step.HasPosition && !await MoveTo(step, ct)) return;     // died or finished on the way
        if (!beaten.Contains(Index) && !await Do(step, ct)) return;
        // A step that repeats until you're somewhere, like a terminal that takes you up: the game can still show where you were
        // for a moment, so look once you've arrived, or it would seem undone and send you walking back.
        if (step.While.Count + step.Until.Count > 0 && !Finished)
        {
            await Wait.Ms(500, ct);
            await Wait.For(() => GameUi.Ready && !GameUi.Loading || GameUi.Dead || Finished, 15_000, ct);
        }
        if (PathRules.Again(step) && !Finished)
        {
            if (repeatingSince < 0) repeatingSince = Pause.Now;
            if (Pause.Now - repeatingSince > 300_000) { await Stuck($"step {Index + 1} ({step.Name}) keeps repeating", ct); return; }
            beaten.Remove(Index);
            await Wait.Ms(250, ct);
            return;
        }
        repeatingSince = -1;
        if (Index == at) Index++;                                     // jumps set Index themselves
        await Wait.Ticks(1, ct);
    }

    private bool Skip(PathStep s)
    {
        if (PathRules.IsMarker(s) || PathRules.OnOtherPath(s)) return true;
        bool unsynced = mode == EntryMode.Unsynced;
        if (s.Tags.Contains("Unsynced") && !unsynced) return true;
        if (s.Tags.Contains("Synced") && unsynced) return true;
        if (s.Tags.Contains("W2W") && !route.WallToWall) return true;
        return (s.Tags.Contains("Treasure") || s.Name == "TreasureCoffer") && !WaysideCoffers;
    }

    // ---------------- BossMod ----------------

    private readonly SafeSpots safeSpots = new();
    private bool attacking = true, bossMod = true, engaging, holding, hiding;
    private long nextSteer;
    private Vector3 headed;

    /// <summary>
    /// Keeps the right BossMod preset on. BossMod steers only in fights; while the route is walking it may attack but not
    /// move, so the two never pull in different directions. Also puts the preset back after a death, when BossMod drops it.
    /// </summary>
    private void Steer(Dalamud.Plugin.Services.IFramework _)
    {
        if (Pause.On || Environment.TickCount64 < nextSteer || GameUi.Dead || GameUi.Loading) return;
        nextSteer = Environment.TickCount64 + 200;
        GameUi.StayAwake();
        bool attack = attacking && !cfg.OthersAttack;
        string? want;
        if (InArmor)
        {
            // Your job's actions don't work in there, and BossMod doesn't know the armor's.
            want = null;
            FireCannon();
        }
        else if (GameUi.InCombat && safeSpots.Now() is { } spot)
        {
            // Get there first, without starting casts on the way; then keep attacking from there.
            holding = true;
            bool there = Vector2.Distance(new(GameUi.Position.X, GameUi.Position.Z), new(spot.X, spot.Z)) <= 1;
            if (there) Ipc.StopMoving();
            else
            {
                GameUi.CancelCast();
                if (Ipc.Moving && Vector3.Distance(spot, headed) > 2) Ipc.StopMoving();
                if (!Ipc.Moving) Ipc.PathTo(headed = spot);
            }
            hiding = safeSpots.Still;
            bool safe = !hiding || StayPut.Hold();
            want = there && attack && safe ? Presets.Attack : null;
        }
        else
        {
            if (holding)
            {
                holding = false;
                Ipc.StopMoving();
                // What you hid behind is about to burst.
                if (hiding) GameUi.CancelCast();
                hiding = false;
            }
            bool move = ((Fighting && stopForCombat) || engaging) && !Ipc.Moving;
            want = !bossMod || returning ? null : move ? (attack ? Presets.Full : Presets.Movement) : attack ? Presets.Attack : null;
        }
        var now = Ipc.ActivePreset();
        if (want == null) { if (Presets.IsOurs(now)) Ipc.ClearPreset(); }
        else if (now != want) Ipc.SetPreset(want);
    }

    private void Combat()
    {
        stopForCombat = attacking = bossMod = true;
        Ipc.Attacks(cfg, true);
    }

    // ---------------- moving ----------------

    /// <summary>False if the step should be looked at again (death, completion).</summary>
    private async Task<bool> MoveTo(PathStep s, CancellationToken ct)
    {
        bool line = s.Name == "MoveTo" && s.Arg(0).Equals("false", StringComparison.OrdinalIgnoreCase);
        float near = s.Name == "Interactable" ? 2f : s.Name is "Boss" or "KillInRange" ? 1.5f : 0.6f;
        return await Walk(s.Position, near, line, stopAtBoss: s.Name == "Boss", ct, s);
    }

    /// <param name="step">The step being walked to, so being moved can count as having done it.</param>
    private async Task<bool> Walk(Vector3 to, float near, bool line, bool stopAtBoss, CancellationToken ct, PathStep? step = null)
    {
        // A step that repeats until you're somewhere else, like a terminal that takes you up: whoever uses it, a Duty Support
        // member too, takes the whole party, maybe before you got there. Then there's nothing left to walk to.
        bool pending = step != null && step.While.Count + step.Until.Count > 0 && PathRules.Again(step);
        float best = float.MaxValue, before = float.MaxValue;
        var since = Pause.Now;
        int nudges = 0, moved = 0;
        var (aloft, aloftSince, aloftFrom) = (false, 0L, Vector3.Zero);
        var whereabouts = new Whereabouts();
        var (stoodAt, stoodSince, pokes) = (GameUi.Position, Pause.Now, 0);
        while (true)
        {
            if (Finished || GameUi.Dead) { Ipc.StopMoving(); return false; }
            float d = Vector3.Distance(GameUi.Position, to);
            if (d <= near) { Ipc.StopMoving(); return true; }
            if (pending && d > 20 && GameUi.Ready && !PathRules.Again(step!))
            {
                RunLog.Add($"Step {Index + 1} is done already, at {GameUi.Position}: it repeats until you're somewhere, and you are");
                await DropPath(ct);
                Index++;
                repeatingSince = -1;
                return false;
            }
            // Stepping onto a square of a board can start its fight, somewhere else, before you're in the middle of it.
            if (board != null && before < 8 && d > 40) { Ipc.StopMoving(); return true; }
            before = d;
            if (whereabouts.Jumped() is { } was && board == null)
            {
                // Stairs and doors that lead to another map can take you through before you're where the step is. The path from
                // the other side would lead straight back, and so would the step itself.
                var me = GameUi.Position;
                int on = AfterJump(path.Steps, Index, was, me, Skip, PathRules.Again);
                RunLog.Add($"Moved from {was} to {me} on step {Index + 1}{(on == Index ? ", finding a new path" : "")}", LogKind.Detail);
                await DropPath(ct);
                if (on != Index) { CarryOnAt(on); return false; }
                // Loading starts the wait for getting closer over, so going back and forth has its own limit.
                if (++moved >= MovedLimit) { await Stuck($"moved {moved} times on step {Index + 1} without reaching it", ct); return false; }
                continue;
            }

            // Carried by a wind current, or falling: the path from up here would lead back to where you were, over the edge.
            // A straight walk off a ledge keeps going while it falls, so that only counts when the game says you're carried.
            bool flying = air.Look(Pause.Now, GameUi.Position), launched = GameUi.Launched;
            if (board == null && !(GameUi.InCombat && stopForCombat) && (launched || flying && !line) && (!aloft || Pause.Now - aloftSince < AloftLimit))
            {
                if (!aloft)
                {
                    (aloft, aloftSince, aloftFrom) = (true, Pause.Now, stoodAt);
                    RunLog.Add($"In the air on step {Index + 1} at {GameUi.Position}{(launched ? ", carried by the game" : "")}, waiting to land", LogKind.Detail);
                    await DropPath(ct);
                }
                await Wait.Ticks(2, ct);
                (since, best, nudges) = (Pause.Now, float.MaxValue, 0);
                (stoodAt, stoodSince, pokes) = (GameUi.Position, Pause.Now, 0);
                continue;
            }
            if (aloft && !launched)
            {
                aloft = false;
                // Taken along before you were quite where the step is: on the other side there's nothing left to walk back to.
                int on = AfterFlight(path.Steps, Index, aloftFrom, GameUi.Position, Skip, PathRules.Again);
                RunLog.Add($"Landed at {GameUi.Position}{(on != Index ? $", going on with step {on + 1}" : "")}", LogKind.Detail);
                if (on != Index) { await DropPath(ct); CarryOnAt(on); return false; }
            }

            if (Fighting && stopForCombat)
            {
                // The fight has its own movement; carry on from wherever it ends.
                if (!reaching) Ipc.StopMoving();
                if (stopAtBoss && d < 40 && GameUi.InCombat) { StopReaching(); return true; }
                await CheckFight(ct);
                await Wait.For(() => !Fighting || GameUi.Dead || Finished, 1000, ct);
                if (!Fighting) StopReaching();
                since = Pause.Now;
                best = float.MaxValue;
                continue;
            }
            if (WaysideCoffers && !GameUi.InCombat && NearbyCoffer(cfg.CofferRange) is { } c) { await Open(c, ct); since = Pause.Now; continue; }

            // On a path but standing still: a wind current can set you down where a path worked out in the air doesn't lead on.
            // Worth a new one long before the wait below is over, and a hop when that didn't do it. Three times in one spot.
            if (!GameUi.Ready) stoodSince = Pause.Now;
            else if (Vector3.Distance(GameUi.Position, stoodAt) > 2) (stoodAt, stoodSince, pokes) = (GameUi.Position, Pause.Now, 0);
            else if (board == null && pokes < 3 && Pause.Now - stoodSince > StillMs * (pokes + 1) && Ipc.OnPath)
            {
                if (pokes++ == 0) RunLog.Add($"Standing still on step {Index + 1} at {GameUi.Position}, {d:0} yalms left, finding a new path", LogKind.Detail);
                Ipc.StopMoving();
                if (line) Ipc.LineTo(to); else if (Ipc.NavReady) Ipc.PathTo(to);
                await Wait.Ms(300, ct);
                if (pokes > 1 && !GameUi.InCombat) GameUi.UseGeneralAction(2);
            }

            // Walked off a ledge on purpose: the step is up there, and you've landed right under it.
            if (line && board == null && GameUi.Ready && Pause.Now - stoodSince > LandedMs && Dropped(path.Steps, Index, GameUi.Position, 3, 3, Skip))
            {
                RunLog.Add($"Dropped down from step {Index + 1} to {GameUi.Position}", LogKind.Detail);
                await DropPath(ct);
                return true;
            }

            if (d < best - 0.5f) (best, since, nudges) = (d, Pause.Now, 0);
            if (!GameUi.Ready) since = Pause.Now;
            else if (Pause.Now - since > NudgeMs * (nudges + 1))
            {
                // Already through a way out without it being noticed: it can't be walked back to, and the other side is right here.
                if (nudges == 0 && board == null && PastDoorway(path.Steps, Index, GameUi.Position, Skip) is var gone and >= 0)
                {
                    RunLog.Add($"Already through the way out on step {Index + 1}, at {GameUi.Position}");
                    await DropPath(ct);
                    CarryOnAt(gone);
                    return false;
                }
                // Carried up or knocked down past the step, by a wind current or a fight: you can't walk back to it, and a later step
                // is right here.
                if (nudges == 0 && board == null && PastStep(path.Steps, Index, GameUi.Position, Skip, PathRules.Again) is var past and >= 0)
                {
                    RunLog.Add($"Already past step {Index + 1}, at {GameUi.Position}: it's {Math.Abs(GameUi.Position.Y - to.Y):0} yalms above or below you");
                    await DropPath(ct);
                    CarryOnAt(past);
                    return false;
                }
                // Landed a bit to the side of where it walks off.
                if (nudges == 0 && board == null && step?.Name == "MoveTo" && Dropped(path.Steps, Index, GameUi.Position, 15, 10, Skip))
                {
                    RunLog.Add($"Below step {Index + 1} at {GameUi.Position}, on the level where the route goes on");
                    await DropPath(ct);
                    return true;
                }
                // Not getting closer: hop and find a new way, then have the map worked out again, then ask for help.
                nudges++;
                RunLog.Add($"Not getting closer on step {Index + 1}, {d:0} yalms left (try {nudges})", LogKind.Warning);
                if (nudges == 3 && !rebuilt)
                {
                    rebuilt = true;
                    Ipc.StopMoving();
                    status("Stuck, so vnavmesh is working out the map again");
                    Ipc.RebuildMap();
                    await Wait.For(() => !Ipc.NavReady, 3000, ct);
                    await Wait.For(() => Ipc.NavReady || GameUi.Dead || Finished, 600_000, ct);
                    (since, nudges) = (Pause.Now, 0);
                }
                else if (nudges >= 5)
                {
                    await Stuck($"stuck on step {Index + 1}, {d:0} yalms from where it should be", ct);
                    return false;
                }
                else
                {
                    Ipc.StopMoving();
                    if (line) Ipc.LineTo(to); else if (Ipc.NavReady) Ipc.PathTo(to);
                    await Wait.Ms(300, ct);
                    GameUi.UseGeneralAction(2);
                }
            }

            if (GameUi.Ready && !Ipc.Moving)
            {
                if (line) Ipc.LineTo(to);
                else if (Ipc.NavReady) Ipc.PathTo(to);
                await Wait.Ticks(15, ct);
            }
            await Wait.Ticks(2, ct);
        }
    }

    private const int AloftLimit = 30_000;
    private readonly Airborne air = new();

    /// <summary>Until you're back on the ground, if you aren't.</summary>
    private Task Land(CancellationToken ct) =>
        Wait.For(() => !air.Look(Pause.Now, GameUi.Position) && air.Sure && !GameUi.Launched || GameUi.InCombat || GameUi.Dead || Finished, AloftLimit, ct);

    private const int MovedLimit = 4;

    /// <summary>Notices when the game puts you somewhere else, which can be over too quickly to see it load.</summary>
    private sealed class Whereabouts
    {
        private Vector3? last;
        private long at;
        private bool loaded;

        /// <summary>Where you were, if you can't have walked from there since the last look.</summary>
        public Vector3? Jumped()
        {
            if (GameUi.Loading || Services.ObjectTable.LocalPlayer == null) { loaded = true; at = Pause.Now; return null; }
            // Some ways out move you inside the same map without a loading screen, only a few busy seconds. That time isn't
            // walking time, or the longer it took, the farther it would seem you could have walked.
            if (!GameUi.Ready && !GameUi.Dead) { at = Pause.Now; return null; }
            var (was, me, ms, through) = (last, GameUi.Position, Pause.Now - at, loaded);
            (last, at, loaded) = (me, Pause.Now, false);
            return was is { } w && TooFar(Vector3.Distance(w, me), ms, through) ? w : null;
        }
    }

    /// <summary>Further than walking, riding, a dash or a knockback gets you in that time. After loading, any real distance counts.</summary>
    public static bool TooFar(float yalms, long ms, bool loaded) => yalms > (loaded ? 8 : Math.Max(30, 10 + ms * 0.02f));

    /// <summary>Stops, including a path that's still being worked out from where you were.</summary>
    private static async Task DropPath(CancellationToken ct)
    {
        Ipc.StopMoving();
        await Wait.For(() =>
        {
            if (!Ipc.Moving) return true;
            Ipc.StopMoving();
            return false;
        }, 3000, ct);
    }

    /// <summary>
    /// For a walk into a way out (a walk, then waiting for the area to load) that isn't getting closer: the wait to go on with when
    /// you're already on the other side, more than 20 yalms from the step, within 50 of the first step after the wait and less than
    /// half as far from it as from the step, and not nearer any earlier step. Otherwise -1.
    /// </summary>
    public static int PastDoorway(List<PathStep> steps, int at, Vector3 me, Func<PathStep, bool> skip)
    {
        if (at < 0 || at >= steps.Count || steps[at].Name is not ("MoveTo" or "Jump" or "AutoMoveFor") || !steps[at].HasPosition) return -1;
        float Far(int i) => Vector3.Distance(steps[i].Position, me);
        if (Far(at) <= 20) return -1;
        int wait = -1;
        for (int i = at + 1; i < steps.Count; i++)
        {
            if (skip(steps[i])) continue;
            if (steps[i].Name == "WaitFor" && steps[i].Arg(0).ToLowerInvariant() is "isready" or "ready") wait = i;
            break;
        }
        if (wait < 0) return -1;
        int next = Enumerable.Range(wait + 1, steps.Count - wait - 1).FirstOrDefault(k => steps[k].HasPosition && !skip(steps[k]), -1);
        // Standing where the other side starts, not just somewhere along a long walk that happens to pass nearer it.
        if (next < 0 || Far(next) > 50 || Far(next) > Far(at) / 2) return -1;
        return Enumerable.Range(0, at).Any(k => steps[k].HasPosition && !skip(steps[k]) && Far(k) < Far(next)) ? -1 : wait;
    }

    /// <summary>
    /// The step to go on with after the game moved you. Normally the same one. When you had almost reached it and are now closest to
    /// one that comes after it, that one, as long as there's nothing to do in between but walking.
    /// </summary>
    public static int AfterJump(List<PathStep> steps, int at, Vector3 was, Vector3 me, Func<PathStep, bool> skip, Func<PathStep, bool> again)
    {
        float Far(int i) => Vector3.Distance(steps[i].Position, me);
        if (at < 0 || at >= steps.Count || Vector3.Distance(steps[at].Position, was) > 20) return at;
        // Walking into a way out and then waiting for the other side to load: being moved is what the route wanted, even when the
        // steps after it are far off, as on another floor.
        // Only a map change moves you more than 8 yalms at once (a run or knockback has to go past 30 to count). Not when it took you
        // back to an earlier step: that's when one is nearer than the first step after the wait.
        if (steps[at].Name is "MoveTo" or "Jump" or "AutoMoveFor" && !again(steps[at]) && Far(at) > 8)
            for (int i = at + 1; i < steps.Count; i++)
            {
                if (skip(steps[i])) continue;
                if (steps[i].Name == "WaitFor" && steps[i].Arg(0).ToLowerInvariant() is "isready" or "ready")
                {
                    int next = Enumerable.Range(i + 1, steps.Count - i - 1).FirstOrDefault(k => steps[k].HasPosition && !skip(steps[k]), -1);
                    float ahead = next >= 0 ? Far(next) : float.MaxValue;
                    bool back = Enumerable.Range(0, at).Any(k => steps[k].HasPosition && !skip(steps[k]) && Far(k) < 20 && Far(k) < ahead);
                    if (!back) return i;
                }
                break;
            }
        return Ahead(steps, at, me, skip, again);
    }

    /// <summary>
    /// The step to go on with after being carried through the air or falling: as with being moved, unless you came down about where
    /// you started, as after a hop.
    /// </summary>
    public static int AfterFlight(List<PathStep> steps, int at, Vector3 from, Vector3 me, Func<PathStep, bool> skip, Func<PathStep, bool> again) =>
        Vector3.Distance(from, me) > 12 ? AfterJump(steps, at, from, me, skip, again) : at;

    /// <summary>
    /// For a walk that isn't getting closer: the later step to go on with when you're on another level from the step, more than 10
    /// yalms up or down, and closest to a step after it with only walking in between. Otherwise -1.
    /// </summary>
    public static int PastStep(List<PathStep> steps, int at, Vector3 me, Func<PathStep, bool> skip, Func<PathStep, bool> again)
    {
        if (at < 0 || at >= steps.Count || steps[at].Name is not ("MoveTo" or "Jump" or "AutoMoveFor") || !steps[at].HasPosition) return -1;
        if (Math.Abs(steps[at].Position.Y - me.Y) <= 10) return -1;
        int on = Ahead(steps, at, me, skip, again);
        return on > at ? on : -1;
    }

    /// <summary>
    /// For a step at the edge of a drop: whether you're down where it leads, right under it and nearer the height of the first step
    /// after it than its own.
    /// </summary>
    /// <param name="aside">How far to the side of it you can be.</param>
    /// <param name="below">How far below it you have to be at least.</param>
    public static bool Dropped(List<PathStep> steps, int at, Vector3 me, float aside, float below, Func<PathStep, bool> skip)
    {
        if (at < 0 || at >= steps.Count || !steps[at].HasPosition) return false;
        var s = steps[at].Position;
        if (s.Y - me.Y < below || Vector2.Distance(new(s.X, s.Z), new(me.X, me.Z)) > aside) return false;
        int next = Enumerable.Range(at + 1, steps.Count - at - 1).FirstOrDefault(k => steps[k].HasPosition && !skip(steps[k]), -1);
        return next >= 0 && Math.Abs(steps[next].Position.Y - me.Y) < s.Y - me.Y;
    }

    /// <summary>The step after this one that you're closest to, with only walking in between; or this one, or a choice the route makes.</summary>
    private static int Ahead(List<PathStep> steps, int at, Vector3 me, Func<PathStep, bool> skip, Func<PathStep, bool> again)
    {
        float Far(int i) => Vector3.Distance(steps[i].Position, me);
        int to = at, choice = -1;
        for (int i = at, seen = 0; i < steps.Count && seen < 6; i++)
        {
            var s = steps[i];
            if (skip(s)) continue;
            if (s.HasPosition) { seen++; if (Far(i) < Far(to)) to = i; }
            bool passing = (i == at ? !again(s) : s.While.Count + s.Until.Count == 0)
                && (s.Name is "MoveTo" or "Wait" or "AutoMoveFor" or "Jump" || !s.HasPosition && (s.Name is "StopForCombat" or "Rotation" or "BossMod" || s.Name == "WaitFor" && s.Arg(0).ToLowerInvariant() is "isready" or "ready"));
            if (passing) continue;
            if (i > at && !s.HasPosition && s.Name is "ModifyIndex" or "ConditionAction") choice = i;
            break;
        }
        // Back where you came from: the step still has to be reached.
        for (int i = at - 1, seen = 0; i >= 0 && seen < 6; i--)
            if (steps[i].HasPosition && !skip(steps[i])) { seen++; if (Far(i) <= Far(to)) return at; }
        if (Far(to) < Far(at) - 10) return to;
        // The route decides here where it goes on, so let it.
        return choice >= 0 && Far(at) > 80 ? choice : at;
    }

    // ---------------- steps ----------------

    private async Task<bool> Do(PathStep s, CancellationToken ct)
    {
        switch (s.Name.ToLowerInvariant())
        {
            case "wait":
                if (stopForCombat) await OutOfCombat(ct);
                var ms = int.TryParse(s.Arg(0), out var m) ? Math.Clamp(m, 0, 120_000) : 500;
                if (board != null) await Wait.For(() => Finished, ms, ct); else await Wait.Ms(ms, ct);
                if (stopForCombat) await OutOfCombat(ct);
                break;
            case "waitfor": await WaitFor(s.Arg(0).Split(';'), ct); break;
            case "stopforcombat": stopForCombat = StopsForCombat(s); break;
            case "rotation": attacking = On(s); Ipc.Attacks(cfg, attacking); break;
            case "bossmod": bossMod = On(s); break;
            case "modifyindex":
                Index = PathRules.Jump(Index, s.Arg(0));
                await Wait.Ms(100, ct);                                  // a loop of skipped steps must never hold up the game
                return false;
            case "conditionaction":
                var (when, jump) = PathRules.ParseConditionAction(s)!.Value;
                if (when()) { Index = PathRules.Jump(Index, jump); await Wait.Ms(200, ct); return false; }
                break;
            case "boss": return await Boss(s, ct);
            case "treasurecoffer": if (NearbyCoffer(8) is { } c) await Open(c, ct); break;
            case "interactable": return await Interact(await Nearest(s, ct), ct);
            case "killinrange": await KillInRange(s.Position, int.TryParse(s.Arg(0), out var r) ? r : 15, ct); break;
            case "target": if (GameUi.Find(PathRules.LeadingId(s.Arg(0))) is { IsTargetable: true } t) Services.Targets.Target = t; break;
            case "forceattack":
                GameUi.UseGeneralAction(16);                              // target the nearest enemy
                await Wait.For(() => Services.Targets.Target != null, 500, ct);
                GameUi.UseGeneralAction(1);                               // auto-attack
                await Wait.For(() => GameUi.InCombat, 10_000, ct);
                break;
            case "chatcommand":
                // Some files change other plugins' settings; those aren't ours to touch.
                var cmd = s.Arg(0);
                if (cmd.StartsWith('/') && !cmd.StartsWith("/autoduty") && !cmd.StartsWith("/rotation") && !cmd.StartsWith("/bmr")) Chat.ExecuteCommand(cmd);
                break;
            case "selectjournalresult":
                await Wait.For(() => GameUi.IsReady("JournalResult"), 15_000, ct);
                await Wait.Ms(500, ct);
                GameUi.CompleteJournal();
                break;
            case "bluload": break;                                        // your spell loadout isn't ours to change
            case "action": await UseAction(s, ct); break;
            case "variantvote": await Vote(int.TryParse(s.Arg(0), out var vote) ? vote : 0, ct); break;
            case "disablebmmodule": BossModules.Switch(cfg, s.Arg(0), Off(s)); break;
            case "dutyspecificcode" when path.Territory == PathRules.Praetorium: return s.Arg(0) != "1" || await Board(ct);
            case "dutyspecificcode" when path.Territory == PathRules.MerchantsTale:
                return s.Arg(0) == "1" ? await StandBy(int.Parse(s.Arg(1)), ct) : await Accompany(uint.Parse(s.Arg(1)), ct);
            case "dutyspecificcode": return Services.ClientState.TerritoryType == PathRules.Xelphatol ? await Tailwind(s.Arg(0) == "1" ? 2007400u : 2007401u, ct) : await Coral(s.Arg(0), ct);
            case "selectstring": await Wait.For(() => GameUi.SelectString(int.TryParse(s.Arg(0), out var i) ? i : 0), 5000, ct); break;
            case "selectyesno": await Wait.For(() => GameUi.YesNo(!s.Arg(0).Equals("no", StringComparison.OrdinalIgnoreCase)), 5000, ct); break;
            case "jump": await Forward(int.TryParse(s.Arg(0), out var run) ? run : 0, jump: true, ct); break;
            case "automovefor": await Forward(int.TryParse(s.Arg(0), out var go) ? go : 0, jump: false, ct); break;
        }
        return true;
    }

    private bool WaysideCoffers => cfg.LootCoffers && !cfg.BossCoffersOnly;
    private static bool StopsForCombat(PathStep s) => !s.Arg(0).Equals("false", StringComparison.OrdinalIgnoreCase);

    // ---------------- Sastasha ----------------

    // Which of the three memos is lying there says which coral opens the way. Numbered in the same order: blue, red, green.
    private static readonly (uint Memo, uint Coral)[] Corals = [(2000212, 2000213), (2001548, 2000214), (2001549, 2000215)];
    private uint coral;
    private bool askedForCoral;

    private async Task<bool> Coral(string part, CancellationToken ct)
    {
        uint Read() => Corals.FirstOrDefault(c => GameUi.Find(c.Memo) != null).Coral;
        if (coral == 0) coral = Read();
        if (part != "2") return true;
        if (coral == 0 && askedForCoral) return true;
        if (coral == 0) { askedForCoral = true; await GiveUp("couldn't tell which coral is the right one; touch it yourself", ct); }
        return await Interact(coral, ct);
    }

    // ---------------- Xelphatol ----------------

    /// <summary>Rides a tailwind relic to the next platform. The relic stays usable, so saying yes is what ends this.</summary>
    private async Task<bool> Tailwind(uint relic, CancellationToken ct)
    {
        await OutOfCombat(ct);
        long next = 0;
        bool ridden = false;
        await Wait.For(() =>
        {
            if (GameUi.Dead || Finished) return true;
            if (Pause.Now < next || Services.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.Casting]) return false;
            next = Pause.Now + 500;
            if (GameUi.YesNo(true)) return ridden = true;
            if (!GameUi.Ready || GameUi.Find(relic) is not { IsTargetable: true } o) return false;
            if (Vector3.Distance(o.Position, GameUi.Position) > 3.5f) { if (!Ipc.Moving) Ipc.PathTo(o.Position); return false; }
            Ipc.StopMoving();
            GameUi.Interact(o);
            return false;
        }, 60_000, ct);
        if (GameUi.Dead) return false;
        if (!ridden && !Finished) { await GiveUp("couldn't use the tailwind relic; ride it yourself", ct); }
        await Wait.Ms(2000, ct);
        return true;
    }

    // ---------------- The Praetorium ----------------

    private const uint MagitekArmor = 2012819, MagitekCannon = 1128;
    private bool InArmor => path.Territory == PathRules.Praetorium && Services.Condition[ConditionFlag.Mounted];

    private async Task<bool> Board(CancellationToken ct)
    {
        await OutOfCombat(ct);
        long next = 0;
        bool inside = await Wait.For(() =>
        {
            if (InArmor || GameUi.Dead || Finished) return true;
            if (Pause.Now < next || !GameUi.Ready || GameUi.Find(MagitekArmor) is not { IsTargetable: true } o) return false;
            next = Pause.Now + 1000;
            if (Vector3.Distance(o.Position, GameUi.Position) > 4) { if (!Ipc.Moving) Ipc.PathTo(o.Position); return false; }
            Ipc.StopMoving();
            GameUi.Interact(o);
            return false;
        }, 60_000, ct);
        if (GameUi.Dead) return false;
        if (!inside) { await GiveUp("couldn't get into the magitek armor; get in yourself", ct); }
        return true;
    }

    private static unsafe void FireCannon()
    {
        if (GameUi.Occupied || Enemies(GameUi.Position, 25).FirstOrDefault() is not { } e) return;
        Services.Targets.Target = e;
        var am = FFXIVClientStructs.FFXIV.Client.Game.ActionManager.Instance();
        var to = e.Position;
        am->AutoFaceTargetPosition(&to, e.GameObjectId);
        am->UseActionLocation(FFXIVClientStructs.FFXIV.Client.Game.ActionType.Action, MagitekCannon, Services.ObjectTable.LocalPlayer!.GameObjectId, &to);
    }

    /// <summary>Uses one action as soon as it's allowed. One that isn't learned or set is passed over.</summary>
    private async Task UseAction(PathStep s, CancellationToken ct)
    {
        var (type, id) = PathRules.ParseAction(s)!.Value;
        const uint NotAvailable = 573;
        if (Status(type, id) == NotAvailable) { RunLog.Add($"Step {Index + 1}: that action isn't available, carrying on"); return; }
        await Wait.For(() => GameUi.Dead || Finished || Status(type, id) == 0 && Use(type, id), 10_000, ct);
        await Wait.Ms(300, ct);

        static unsafe uint Status(FFXIVClientStructs.FFXIV.Client.Game.ActionType t, uint id) => FFXIVClientStructs.FFXIV.Client.Game.ActionManager.Instance()->GetActionStatus(t, id);
        static unsafe bool Use(FFXIVClientStructs.FFXIV.Client.Game.ActionType t, uint id) =>
            FFXIVClientStructs.FFXIV.Client.Game.ActionManager.Instance()->UseAction(t, id, Services.Targets.Target?.GameObjectId ?? 0xE0000000);
    }

    // ---------------- The Merchant's Tale ----------------

    /// <summary>Votes for a way. With others in the party, the game goes by everyone's votes.</summary>
    private async Task Vote(int entry, CancellationToken ct)
    {
        // Already voted, such as after a pause.
        if (!await Wait.For(() => GameUi.IsReady("VVDVoteRoute"), 5000, ct)) return;
        if (!await Wait.For(() => Choose(entry) || GameUi.Dead || Finished, 15_000, ct)) { await GiveUp("couldn't vote for the way; vote yourself", ct); }
        await Wait.For(() => !GameUi.IsReady("VVDVoteRoute"), 60_000, ct);

        static unsafe bool Choose(int entry)
        {
            if (!GameUi.IsReady("VVDVoteRoute")) return false;
            var m = new ECommons.UIHelpers.AddonMasterImplementations.AddonMaster.VVDVoteRoute(GameUi.Get("VVDVoteRoute"));
            if (entry >= m.EntryCount) return false;
            m.Entries[entry].Select();
            return true;
        }
    }

    private const uint Bystander = 19149;
    private static bool Hurt => Services.ObjectTable.LocalPlayer is { MaxHp: > 0 } me && me.CurrentHp < me.MaxHp * 0.75f;

    private void AttackIf(bool on)
    {
        if (attacking == on) return;
        attacking = on;
        Ipc.Attacks(cfg, on);
    }

    /// <summary>Way 3: waits where you are until one of the nearest few has lost HP. Attacking is only allowed while you're hurt yourself.</summary>
    private async Task<bool> StandBy(int nearest, CancellationToken ct)
    {
        bool Untouched() => Services.ObjectTable.Where(o => o.BaseId == Bystander).OrderBy(o => Vector3.Distance(o.Position, GameUi.Position)).Take(nearest)
            .All(o => o is not ICharacter c || c.CurrentHp >= c.MaxHp);
        bool wait = bossMod;
        try
        {
            bool moved = await Wait.For(() =>
            {
                if (GameUi.Dead || Finished || !Untouched()) return true;
                AttackIf(Hurt);
                bossMod = attacking;
                return false;
            }, 300_000, ct);
            if (!moved) { await GiveUp("this fight isn't going on; do it yourself", ct); }
        }
        finally { bossMod = wait; }
        return !GameUi.Dead;
    }

    /// <summary>Ways 5 and 9: stays with someone and dodges until they're gone. Attacking is only allowed while you're hurt.</summary>
    private async Task<bool> Accompany(uint who, CancellationToken ct)
    {
        if (!await Wait.For(() => GameUi.Find(who) != null || GameUi.Dead || Finished, 10_000, ct)) RunLog.Add($"Step {Index + 1}: nobody to stay with, carrying on");
        stopForCombat = false;
        engaging = true;                                                 // BossMod may steer, also outside of combat
        AttackIf(false);
        try
        {
            bool gone = await Wait.For(() =>
            {
                if (GameUi.Dead || Finished || GameUi.Find(who) is not { } o) return true;
                AttackIf(Hurt);
                if (GameUi.InCombat) { if (Ipc.Moving) Ipc.StopMoving(); }
                else if (GameUi.Ready && !Ipc.Moving && Vector3.Distance(o.Position, GameUi.Position) > 3) Ipc.PathTo(o.Position);
                return false;
            }, 300_000, ct);
            if (!gone) { await GiveUp("this fight is taking longer than 5 minutes; do it yourself", ct); }
        }
        finally { engaging = false; }
        Ipc.StopMoving();
        if (GameUi.Dead) return false;
        Combat();
        return true;
    }

    private static bool Off(PathStep s) => s.Arg(1).Equals("true", StringComparison.OrdinalIgnoreCase);

    private static bool On(PathStep s) => s.Arg(0).Equals("on", StringComparison.OrdinalIgnoreCase);

    private async Task OutOfCombat(CancellationToken ct)
    {
        var end = Pause.Now + 600_000;
        while (Fighting && !GameUi.Dead && !Finished && Pause.Now < end)
        {
            await CheckFight(ct);
            await Wait.Ticks(3, ct);
        }
        StopReaching();
    }

    private const float PartyNear = 50, Reachable = 25;
    private const int FarMs = 3000;
    private long partyChecked, farSince = -1, nextReach;
    private bool partyFights, reaching;

    /// <summary>You're in a fight, or someone you came with is, close enough to matter.</summary>
    private bool Fighting
    {
        get
        {
            if (GameUi.InCombat) return true;
            if (board != null) return false;
            if (Pause.Now - partyChecked < 500) return partyFights;
            partyChecked = Pause.Now;
            return partyFights = Party.Fighting(PartyNear);
        }
    }

    private static bool IsBoss(IBattleNpc n) =>
        Services.Data.GetExcelSheet<Lumina.Excel.Sheets.BNpcBase>().GetRowOrDefault(n.BaseId)?.Rank is 1 or 2 or 6 || Ipc.KnowsBoss(n.BaseId);

    /// <summary>Whether to go to the enemies: there are some, none is a boss, and every one is far off or can't be targeted.</summary>
    public static bool OutOfReach(IReadOnlyList<(float Yalms, bool Targetable, bool Boss)> foes) =>
        foes.Count > 0 && foes.All(f => !f.Boss && (f.Yalms > Reachable || !f.Targetable));

    /// <summary>
    /// In a fight with nothing in reach: the enemies ran off, or are somewhere they can't be targeted from here. BossMod waits
    /// for a target, so walk to them. Not at a boss, which leaves and comes back as part of its fight.
    /// </summary>
    private void Reach()
    {
        if (Pause.Now < nextReach) return;
        nextReach = Pause.Now + 500;
        var me = GameUi.Position;
        var foes = Services.ObjectTable.OfType<IBattleNpc>()
            .Where(n => !n.IsDead && n.BattleNpcKind == BattleNpcSubKind.Combatant && n.StatusFlags.HasFlag(StatusFlags.InCombat) && n.StatusFlags.HasFlag(StatusFlags.Hostile))
            .OrderBy(n => Vector3.Distance(n.Position, me)).ToList();
        bool far = !holding && Index < path.Steps.Count && path.Steps[Index].Name != "Boss"
            && OutOfReach(foes.ConvertAll(n => (Vector3.Distance(n.Position, me), n.IsTargetable, IsBoss(n))));
        if (!far) { farSince = -1; StopReaching(); return; }
        if (farSince < 0) farSince = Pause.Now;
        if (Pause.Now - farSince < FarMs || Ipc.Moving || !Ipc.NavReady) return;
        foreach (var n in foes)
        {
            if (Ipc.FloorNear(n.Position) is not { } to) continue;
            if (!reaching) RunLog.Add($"Nothing to fight in reach on step {Index + 1}, going to {n.Name.TextValue} {Vector3.Distance(n.Position, me):0} yalms away", LogKind.Detail);
            reaching = true;
            Ipc.PathTo(to);
            return;
        }
    }

    private void StopReaching()
    {
        if (!reaching) return;
        reaching = false;
        Ipc.StopMoving();
    }

    private readonly FightWatch fight = new();

    private async Task CheckFight(CancellationToken ct)
    {
        if (board != null || Services.Condition[ConditionFlag.OccupiedInCutSceneEvent] || Services.Condition[ConditionFlag.WatchingCutscene]) { fight.Reset(); return; }
        if (stopForCombat) Reach();
        if (!fight.Stuck(Pause.Now, Enemies(GameUi.Position, 60).Sum(e => (long)((IBattleNpc)e).CurrentHp))) return;
        fight.Reset();
        await GiveUp("this fight isn't getting anywhere: no enemy has lost HP for 3 minutes", ct);
    }

    private async Task WaitFor(string[] a, CancellationToken ct)
    {
        switch (a[0].ToLowerInvariant())
        {
            case "combat": await Wait.For(() => GameUi.InCombat, 30_000, ct); break;
            case "addon" when a.Length >= 2: await Wait.For(() => GameUi.IsReady(a[1]) || GameUi.Dead || Finished, 60_000, ct); break;
            case var t when int.TryParse(t, out var ms): await Wait.Ms(Math.Clamp(ms, 0, 120_000), ct); break;
            case var t when a.Length == 2 && PathFile.ParsePoint(t) is { } to:
                float near = float.Parse(a[1], System.Globalization.CultureInfo.InvariantCulture);
                await Wait.For(() => Vector3.Distance(GameUi.Position, to) <= near || GameUi.Dead || Finished, 60_000, ct);
                break;
            case "ooc": await Wait.For(() => GameUi.InCombat, 500, ct); await OutOfCombat(ct); break;
            case "isready" or "ready":
                await Wait.For(() => !GameUi.Ready || GameUi.Launched, 500, ct);
                await Wait.For(() => { GameUi.ClickTalk(); return GameUi.Ready || GameUi.Dead || Finished; }, 300_000, ct);
                // Routes wait like this at wind currents and drops too, and you can be up in the air without the game calling you busy.
                if (board == null) await Land(ct);
                break;
            case "isoccupied" or "isocupied": await Wait.For(() => GameUi.Occupied, 30_000, ct); break;
            case "conditionflag" when a.Length >= 3 && Enum.TryParse<ConditionFlag>(a[1], out var f):
                bool want = a[2].Equals("true", StringComparison.OrdinalIgnoreCase);
                await Wait.For(() => Services.Condition[f] == want || GameUi.Dead, 60_000, ct);
                break;
        }
    }

    private async Task<bool> Boss(PathStep s, CancellationToken ct)
    {
        Combat();
        engaging = true;
        // Nothing to fight after a while: the boss is already dead (a retry after a death) or never pulled.
        if (!await Wait.For(() => GameUi.InCombat || Finished || GameUi.Dead || Engage(s.Position, 35), 10_000, ct) && !GameUi.InCombat)
            RunLog.Add($"No boss found at step {Index + 1}, carrying on");
        await Wait.For(() => GameUi.InCombat || Finished || GameUi.Dead, 15_000, ct);
        engaging = false;                                                // from here being in combat is enough
        while (true)
        {
            await OutOfCombat(ct);
            if (GameUi.Dead) return false;
            await Wait.Ms(1500, ct);                                     // some bosses drop combat between phases
            if (!GameUi.InCombat) break;
        }
        beaten.Add(Index);
        if (cfg.LootCoffers && board == null)
            for (int i = 0; i < 4 && await Wait.For(() => NearbyCoffer(40) != null, 2500, ct); i++)
                await Open(NearbyCoffer(40)!, ct);
        return true;
    }

    /// <summary>Waits a while for the players you came with. Anyone who doesn't come doesn't hold up the run for good.</summary>
    private async Task Gather(CancellationToken ct)
    {
        if (!cfg.WaitForParty || Party.Size < 2 || GameUi.InCombat || Party.Together(30)) return;
        status("Waiting for your party before the boss");
        if (!await Wait.For(() => Party.Together(30) || GameUi.InCombat || GameUi.Dead || Finished, 60_000, ct)) RunLog.Add("Not everyone came, carrying on");
    }

    private static bool Engage(Vector3 at, float range)
    {
        var e = Enemies(at, range).FirstOrDefault();
        if (e != null && Services.Targets.Target == null) Services.Targets.Target = e;
        return false;                                                    // keeps waiting for the fight to start
    }

    private static IEnumerable<IGameObject> Enemies(Vector3 at, float range) => Services.ObjectTable
        .Where(o => o is IBattleNpc { IsTargetable: true, IsDead: false } n && n.BattleNpcKind == BattleNpcSubKind.Combatant && Vector3.Distance(o.Position, at) <= range)
        .OrderBy(o => Vector3.Distance(o.Position, GameUi.Position));

    private async Task KillInRange(Vector3 at, float range, CancellationToken ct)
    {
        var end = Pause.Now + 300_000;
        while (Pause.Now < end && !GameUi.Dead && !Finished)
        {
            var e = Enemies(at, range).FirstOrDefault();
            if (e == null) { if (!GameUi.InCombat) break; await Wait.Ms(250, ct); continue; }
            if (Services.Targets.Target == null) Services.Targets.Target = e;
            if (Vector3.Distance(e.Position, GameUi.Position) > 20 && !GameUi.InCombat) { if (!Ipc.Moving) Ipc.PathTo(e.Position); }
            else Ipc.StopMoving();
            await Wait.Ms(250, ct);
        }
        Ipc.StopMoving();
    }

    /// <summary>A step can name several objects, such as a lift's two levers. Whichever is usable and closest is meant.</summary>
    private static async Task<uint> Nearest(PathStep s, CancellationToken ct)
    {
        var ids = s.Args.Select(PathRules.LeadingId).Where(i => i != 0).ToList();
        if (ids.Count < 2) return PathRules.LeadingId(s.Arg(0));
        uint Usable() => ids.Select(GameUi.Find).Where(o => o is { IsTargetable: true }).MinBy(o => Vector3.Distance(o!.Position, GameUi.Position))?.BaseId ?? 0;
        await Wait.For(() => Usable() != 0, 5000, ct);
        return Usable() is var u and not 0 ? u : ids[0];
    }

    private async Task<bool> Interact(uint id, CancellationToken ct)
    {
        if (stopForCombat) await OutOfCombat(ct);
        if (!await Wait.For(() => GameUi.Find(id) is { IsTargetable: true }, 5000, ct)) return true;   // already used
        Vector3? usedAt = null;
        for (int tries = 0; tries < 12; tries++)
        {
            if (GameUi.Dead) return false;
            // It took you somewhere else, like a terminal that takes you up. Walking back to it would undo that.
            if (usedAt is { } u && GameUi.Ready && Vector3.Distance(GameUi.Position, u) > 15) return true;
            // Picked up, mounted or carried off: it worked, and using it again could undo that.
            if (usedAt != null && GameUi.TakenAlong) return true;
            if (GameUi.YesNo(true) || GameUi.ClickTalk()) { await Wait.Ms(500, ct); continue; }
            var o = GameUi.Find(id);
            if (o is not { IsTargetable: true } || GameUi.Loading) return true;
            if (Vector3.Distance(o.Position, GameUi.Position) > 4.5f) { if (!Ipc.Moving) Ipc.PathTo(o.Position); await Wait.Ms(700, ct); continue; }
            Ipc.StopMoving();
            if (GameUi.Ready) { usedAt ??= GameUi.Position; GameUi.Interact(o); }
            await Wait.Ms(600, ct);
            await Wait.For(() => !GameUi.Occupied || GameUi.IsReady("SelectYesno") || GameUi.IsReady("Talk"), 15_000, ct);
            if (GameUi.IsReady("SelectString")) return true;             // the next step picks the entry
        }
        if (GameUi.Find(id) is { IsTargetable: true } still) RunLog.Add($"Step {Index + 1}: {still.Name.TextValue} ({id}) still looks unused after 12 tries, carrying on", LogKind.Warning);
        return true;
    }

    private async Task Forward(int ms, bool jump, CancellationToken ct)
    {
        Chat.ExecuteCommand("/automove on");
        try
        {
            var whereabouts = new Whereabouts();
            await Wait.For(() => GameUi.Loading || GameUi.Dead || GameUi.Launched || whereabouts.Jumped() != null, Math.Clamp(ms, 0, 60_000), ct);
            if (jump) { GameUi.UseGeneralAction(2); await Wait.Ms(150, ct); }
        }
        finally { Chat.ExecuteCommand("/automove off"); }
        // Running on after landing could take you over the edge on the other side.
        if (GameUi.Launched) await Land(ct);
    }

    // ---------------- coffers ----------------

    private IGameObject? NearbyCoffer(float range) => Services.ObjectTable
        .Where(o => o.ObjectKind == ObjectKind.Treasure && o.IsTargetable && !opened.Contains(o.GameObjectId) && Vector3.Distance(o.Position, GameUi.Position) <= range)
        .MinBy(o => Vector3.Distance(o.Position, GameUi.Position));

    private async Task Open(IGameObject coffer, CancellationToken ct)
    {
        opened.Add(coffer.GameObjectId);                                  // once is enough, even if it fails
        var at = coffer.Position;
        Ipc.PathTo(at);
        await Wait.For(() => Vector3.Distance(GameUi.Position, at) <= 2.2f || GameUi.InCombat || GameUi.Dead, 12_000, ct);
        Ipc.StopMoving();
        if (GameUi.InCombat || GameUi.Dead || !coffer.IsValid()) return;
        GameUi.Interact(coffer);
        await Wait.Ms(900, ct);
    }

    // ---------------- stuck ----------------

    private const uint Return = 8;
    private int returns;
    private bool returning;

    /// <summary>The way on can't be found: from the entrance first, then by starting the duty over or asking you. The step has to be looked at again afterwards.</summary>
    private async Task Stuck(string reason, CancellationToken ct)
    {
        Ipc.StopMoving();
        if (!Trial && board == null && mode != EntryMode.Novice && returns < cfg.StuckReturns)
        {
            returns++;
            RunLog.Add($"{reason}. Going back to the entrance ({returns} of {cfg.StuckReturns})", LogKind.Warning);
            WasStuck?.Invoke(reason);
            if (await ToEntrance(ct))
            {
                if (Finished || GameUi.Dead) return;
                // The shortcut may lead right back to where it was stuck, so the second time it walks.
                if (returns == 1 && beaten.Count > 0) await TakeShortcut(ct);
                repeatingSince = -1;
                CarryOnAt(ResumeAt(path.Steps, GameUi.Position, furthest, Skip));
                return;
            }
        }
        await GiveUp(reason, ct);
    }

    /// <summary>This run can't go on by itself: starts the duty over when that's allowed, otherwise you get the controls.</summary>
    private async Task GiveUp(string reason, CancellationToken ct)
    {
        Ipc.StopMoving();
        // After the semicolon is what you could do about it, which nobody is asked to now.
        if (!Trial && board == null && MayRestart()) throw new RunStopped(char.ToUpperInvariant(reason[0]) + reason[1..].Split(';')[0]);
        hold(reason);
        await Wait.Ticks(1, ct);                                         // holds here, so nothing more is sent while you have the controls
    }

    /// <summary>The game's own Return, which inside a duty goes to its starting point. It can't be used in a fight, and then not again for a while.</summary>
    private async Task<bool> ToEntrance(CancellationToken ct)
    {
        await OutOfCombat(ct);
        if (GameUi.Dead || Finished) return true;
        // A question that's already open isn't the one about going back.
        if (!await Wait.For(() => GameUi.Ready && !GameUi.IsReady("SelectYesno"), 10_000, ct)) return false;
        if (!GameUi.CanUseGeneralAction(Return)) { RunLog.Add("Return can't be used right now", LogKind.Warning); return false; }
        status("Stuck, going back to the entrance");
        var from = GameUi.Position;
        var home = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Addon>().GetRowOrDefault(117)?.Text.ExtractText() ?? "";
        long end = Pause.Now + 45_000, next = 0;
        returning = true;                                                // attacking would interrupt the cast
        try
        {
            while (Pause.Now < end)
            {
                if (GameUi.Dead || Finished) return true;
                if (GameUi.Loading || Vector3.Distance(GameUi.Position, from) > 15)
                {
                    await Wait.Must(() => GameUi.Ready || Finished, 60_000, "Couldn't move after going back to the entrance", ct);
                    await Wait.Ms(1500, ct);
                    return true;
                }
                if (GameUi.InCombat) { returning = false; await OutOfCombat(ct); from = GameUi.Position; returning = true; continue; }
                if (GameUi.IsReady("SelectYesno"))
                {
                    if (home.Length > 0 && GameUi.Question().Contains(home, StringComparison.OrdinalIgnoreCase)) { GameUi.YesNo(false); return false; }
                    GameUi.YesNo(true);
                    next = Pause.Now + 8000;
                }
                else if (Pause.Now > next && GameUi.Ready && GameUi.CanUseGeneralAction(Return))
                {
                    GameUi.UseGeneralAction(Return);
                    next = Pause.Now + 8000;
                }
                await Wait.Ms(250, ct);
            }
        }
        finally { returning = false; }
        RunLog.Add("Going back to the entrance didn't work", LogKind.Warning);
        return false;
    }

    // ---------------- deaths ----------------

    private async Task Recover(CancellationToken ct)
    {
        Ipc.StopMoving();
        // Once for each death: resuming after a pause comes through here again.
        if (!dying)
        {
            dying = true;
            DiedAt.Add(Index);
            if (++Deaths > Math.Max(1, cfg.MaxDeaths)) throw new RunStopped($"Died {Deaths} times in one run");
        }
        status($"You died ({Deaths}/{Math.Max(1, cfg.MaxDeaths)}), waiting to get back up");
        if (board != null)
        {
            // Nobody raises you here: the results come up, or the game puts you out.
            await Wait.For(() => !GameUi.Dead || Finished || !GameUi.InDuty, 120_000, ct);
            if (!Finished && (GameUi.Dead || !GameUi.InDuty)) throw new RunStopped("You were beaten on this board");
            engaging = holding = false;
            return;
        }
        // Duty Support restarts the fight by itself; alone, the game asks whether to go back to the start.
        // With other players, someone may raise you, and going back would lock you out of the fight.
        bool others = mode is EntryMode.DutyFinder || Party.Size > 1 && mode is EntryMode.Unsynced or EntryMode.Variant;
        if (!await Wait.For(() => !GameUi.Dead || Finished || GameUi.OfferedRaise, others ? 60_000 : 8000, ct) || GameUi.OfferedRaise)
        {
            await Wait.Ms(1500, ct);                                     // a raise replaces the question about going back
            await Wait.Must(() => !GameUi.Dead || Finished || (GameUi.YesNo(true) && false), 180_000, "Died and wasn't revived", ct);
        }
        await Wait.Must(() => GameUi.Ready || Finished, 60_000, "Couldn't move after being revived", ct);
        engaging = holding = false;
        safeSpots.Reset();
        if (Finished) return;
        if (beaten.Count > 0) await TakeShortcut(ct);
        CarryOnAt(ResumeAt(path.Steps, GameUi.Position, furthest, Skip));
    }

    private static HashSet<uint>? shortcuts;

    /// <summary>The object near the entrance that takes you back to where the last boss was beaten.</summary>
    public static HashSet<uint> Shortcuts() => shortcuts ??= Services.Data.GetExcelSheet<Lumina.Excel.Sheets.EObjName>(Dalamud.Game.ClientLanguage.English)
        .Where(o => o.Singular.ExtractText().Equals("shortcut", StringComparison.OrdinalIgnoreCase)).Select(o => o.RowId).ToHashSet();

    private async Task TakeShortcut(CancellationToken ct)
    {
        static IGameObject? Find() => Services.ObjectTable
            .Where(o => o.IsTargetable && Shortcuts().Contains(o.BaseId) && Vector3.Distance(o.Position, GameUi.Position) < 60)
            .MinBy(o => Vector3.Distance(o.Position, GameUi.Position));
        if (!await Wait.For(() => Find() != null, 5000, ct)) { RunLog.Add("No shortcut here"); return; }
        status("Taking the shortcut back");
        var from = GameUi.Position;
        var end = Pause.Now + 60_000;
        while (Pause.Now < end && !GameUi.Dead && !Finished)
        {
            if (GameUi.Loading || Vector3.Distance(GameUi.Position, from) > 80)
            {
                await Wait.Must(() => GameUi.Ready || Finished, 60_000, "Couldn't move after taking the shortcut", ct);
                await Wait.Ms(1000, ct);
                return;
            }
            if (GameUi.YesNo(true)) { await Wait.For(() => GameUi.Loading, 5000, ct); continue; }
            if (GameUi.InCombat || Find() is not { } o) { await Wait.Ms(250, ct); continue; }
            if (Vector3.Distance(o.Position, GameUi.Position) > 3.5f) { if (!Ipc.Moving) Ipc.PathTo(o.Position); await Wait.Ms(250, ct); continue; }
            Ipc.StopMoving();
            if (GameUi.Ready) GameUi.Interact(o);
            await Wait.For(() => GameUi.Loading || GameUi.IsReady("SelectYesno"), 2000, ct);
        }
        Ipc.StopMoving();
        RunLog.Add("The shortcut didn't work, walking instead");
    }

    /// <summary>
    /// The step that belongs to where you're standing, looking along the whole route. Where it passes the same place more than
    /// once, the one closest to the step you were on. Things to pick up or use on the way there are tried again, not skipped.
    /// </summary>
    public static int Locate(List<PathStep> steps, Vector3 me, int from, Func<PathStep, bool> skip)
    {
        var known = Enumerable.Range(0, steps.Count).Where(i => steps[i].HasPosition && !skip(steps[i])).ToList();
        if (known.Count == 0) return Math.Max(0, from);
        float Far(int i) => Vector3.Distance(steps[i].Position, me);
        float near = known.Min(Far);
        int at = known.Where(i => Far(i) <= near + 5).MinBy(i => Math.Abs(i - from));
        while (at - 1 > from && at > 0 && steps[at - 1] is { HasPosition: false, Name: not ("ModifyIndex" or "ConditionAction" or "Wait") }) at--;
        return at;
    }

    /// <summary>
    /// The step to carry on from after being sent back: the furthest one already reached that's about as close as the closest one.
    /// Steps that run straight ahead depend on which way you come from, so those start from the place before them.
    /// </summary>
    public static int ResumeAt(List<PathStep> steps, Vector3 me, int furthest, Func<PathStep, bool> skip)
    {
        var known = Enumerable.Range(0, Math.Min(furthest + 1, steps.Count)).Where(i => steps[i].HasPosition && !skip(steps[i])).ToList();
        if (known.Count == 0) return 0;
        float Far(int i) => Vector3.Distance(steps[i].Position, me);
        float near = known.Min(Far);
        int at = known.Last(i => Far(i) <= near + 25 && (Far(i) == near || Math.Abs(steps[i].Position.Y - me.Y) < 5));
        if (steps[at].Name is "AutoMoveFor" or "Jump")
        {
            int before = known.FindLastIndex(i => i < at);
            if (before >= 0 && Vector3.Distance(steps[known[before]].Position, steps[at].Position) < 60) at = known[before];
        }
        return at;
    }
}
