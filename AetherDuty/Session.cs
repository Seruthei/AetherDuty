using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AetherDuty.Cleanup;
using AetherDuty.Duty;
using AetherDuty.Game;
using AetherDuty.Loot;
using ECommons.Automation;

namespace AetherDuty;

/// <summary>The loop: get ready, enter, run, leave, clean up, check whether to stop, again.</summary>
public sealed class Session : IDisposable
{
    private readonly Configuration cfg;
    private readonly Catalog catalog;
    private readonly Protection protection;
    private CancellationTokenSource? cts;
    private bool dutyComplete;
    private string status = "Ready";

    // Where the playlist is.
    private int entry, entryRuns;

    public GoalTracker Goals { get; }
    public History History { get; }
    public bool Running => cts != null;
    public bool Paused => Running && Pause.On;
    /// <summary>Finish the current run, then stop.</summary>
    public bool StopAfterRun { get; set; }
    public DutyInfo? Current { get; private set; }
    /// <summary>The playlist entry being run, or -1.</summary>
    public int CurrentEntry => Running && cfg.Mode == PlayMode.Playlist ? entry : -1;
    public bool Failed { get; private set; }
    public int RunsDone { get; private set; }
    public float RouteProgress { get; private set; }
    public List<TimeSpan> RunTimes { get; } = [];
    public Stopwatch Elapsed { get; } = new();
    public int Desynthesized { get; private set; }
    public int TurnedIn { get; private set; }
    /// <summary>Why AetherDuty paused by itself, or empty when you did it.</summary>
    public string PauseReason { get; private set; } = "";

    public string Status
    {
        get => status;
        private set
        {
            // Route steps have their own, more detailed lines in the log.
            if (value != status && !value.StartsWith("Step ")) RunLog.Add(value);
            status = value;
        }
    }

    public Session(Configuration cfg, Catalog catalog, LootTables loot, History history)
    {
        this.cfg = cfg;
        this.catalog = catalog;
        History = history;
        protection = new Protection(cfg, loot);
        Goals = new GoalTracker(cfg);
        Services.DutyState.DutyCompleted += OnCompleted;
    }

    public void Dispose()
    {
        Services.DutyState.DutyCompleted -= OnCompleted;
        if (Running) LetGo();
        Stop();
        Ipc.ReleaseWrath();
    }

    private void OnCompleted(Dalamud.Game.DutyState.IDutyStateEventArgs _) => dutyComplete = true;

    // ---------------- can it start ----------------

    /// <summary>Everything that would keep the runs from starting.</summary>
    public List<string> Problems()
    {
        var p = new List<string>();
        if (!Ipc.NavInstalled) p.Add("vnavmesh isn't installed or enabled (it does the walking)");
        if (!Ipc.BossModInstalled) p.Add("BossMod isn't installed or enabled (it dodges mechanics)");
        if (cfg.UseWrath && !Ipc.WrathInstalled) p.Add("Wrath Combo isn't installed or enabled; switch to BossMod in Settings");
        if (!Services.PlayerState.IsLoaded) { p.Add("Log in to a character"); return p; }
        switch (cfg.Mode)
        {
            case PlayMode.OneDuty:
                if (catalog.Selected is { } d) p.AddRange(Problems(d, cfg.Entry)); else p.Add("Pick a duty");
                break;
            case PlayMode.Playlist:
                if (cfg.Playlist.Count == 0) p.Add("Add duties to the playlist");
                foreach (var e in cfg.Playlist)
                    if (catalog.Find(e.Duty) is { } x) p.AddRange(Problems(x, e.Entry)); else p.Add("A duty in the playlist no longer has a route; remove it");
                break;
            case PlayMode.Leveling:
                if (Services.PlayerState.Level >= MaxLevel()) p.Add("This job is at its highest level; switch to one that still needs experience");
                else if (!GameUi.InDuty && catalog.ForLeveling() == null) p.Add("There's no Duty Support dungeon your current job can run for leveling");
                break;
        }
        if (Reached() is { } done) p.Add(done + ". Change that under Goals & stopping to go on");
        if (cfg.TurnIn && TurnIn.Problem() is { } t) p.Add(t);
        if (Upkeep.Problem(cfg) is { } u) p.Add(u);
        return p.Distinct().ToList();
    }

    private IEnumerable<string> Problems(DutyInfo d, EntryMode mode)
    {
        if (!Catalog.Unlocked(d)) yield return $"{d.Name} isn't unlocked on this character";
        if (Services.PlayerState.Level < d.Level) yield return $"{d.Name} needs level {d.Level}; your current job is level {Services.PlayerState.Level}";
        if (mode == EntryMode.DutySupport && !d.DutySupport) yield return $"{d.Name} has no Duty Support";
        if (mode == EntryMode.Unsynced && !d.AllowsUnsynced) yield return $"{d.Name} can't be entered unsynced";
        if (catalog.RouteFor(d) is not { } route) yield return $"There's no route for {d.Name}";
        else if (route.File.Missing.Count > 0)
            yield return Catalog.Options(d, Catalog.OnTank).Find(o => o.File.Missing.Count == 0) is { } works
                ? $"\"{route.Label}\" isn't supported in {d.Name} yet. Pick \"{works.Label}\" under Route to run it"
                : $"The route for {d.Name} needs steps AetherDuty can't do yet: " + string.Join(", ", route.File.Missing);
    }

    private static unsafe int MaxLevel() => FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState.Instance()->GetCurrentClassJobMaxLevel();

    // ---------------- when to stop ----------------

    /// <summary>A level, item level or rested EXP limit that's been reached, or null.</summary>
    private string? Reached()
    {
        if (cfg.StopAtLevel && Services.PlayerState.Level >= cfg.StopLevel) return $"Your job is level {Services.PlayerState.Level}, and runs stop at {cfg.StopLevel}";
        if (cfg.StopAtItemLevel && Inventory.EquippedItemLevel() is var il && il >= cfg.StopItemLevel) return $"Your gear averages item level {il}, and runs stop at {cfg.StopItemLevel}";
        if (cfg.StopWithoutRested && Services.PlayerState.BaseRestedExperience == 0) return "You have no rested EXP left, and runs stop without it";
        return null;
    }

    private static string Count(int n) => $"{n} run{(n == 1 ? "" : "s")}";

    /// <summary>What to run next, or why it's over.</summary>
    private (DutyInfo? Duty, EntryMode Mode, string Over) Next()
    {
        switch (cfg.Mode)
        {
            case PlayMode.Playlist:
                if (cfg.Playlist.Count == 0) return (null, default, "The playlist is empty");
                if (entry >= cfg.Playlist.Count || entryRuns >= cfg.Playlist[entry].Runs)
                {
                    entry++;
                    entryRuns = 0;
                }
                if (entry >= cfg.Playlist.Count)
                {
                    if (!cfg.RepeatPlaylist) return (null, default, $"Finished the playlist, {Count(RunsDone)}");
                    entry = 0;
                }
                var e = cfg.Playlist[entry];
                return (catalog.Find(e.Duty), e.Entry, "A duty in the playlist has no route");
            case PlayMode.Leveling:
                if (Services.PlayerState.Level >= MaxLevel()) return (null, default, $"This job reached level {Services.PlayerState.Level}");
                catalog.CheckCharacter();
                return (catalog.ForLeveling(), EntryMode.DutySupport, "There's no dungeon left your job can run for leveling");
            default:
                return cfg.Runs > 0 && RunsDone >= cfg.Runs ? (null, default, $"Finished {Count(RunsDone)}") : (catalog.Selected, cfg.Entry, "No duty is picked");
        }
    }

    /// <summary>The duty you're already in, if that's one the current mode would run. In a playlist, its entry becomes the current one.</summary>
    private (DutyInfo Duty, EntryMode Mode)? Inside()
    {
        bool Here(DutyInfo? d) => d != null && d.Territory == Services.ClientState.TerritoryType;
        switch (cfg.Mode)
        {
            case PlayMode.Playlist:
                int i = cfg.Playlist.FindIndex(e => Here(catalog.Find(e.Duty)));
                if (i < 0) return null;
                entry = i;
                return (catalog.Find(cfg.Playlist[i].Duty)!, cfg.Playlist[i].Entry);
            case PlayMode.Leveling:
                return catalog.Duties.Find(d => d.DutySupport && Here(d)) is { } x ? (x, EntryMode.DutySupport) : null;
            default:
                return Here(catalog.Selected) ? (catalog.Selected!, cfg.Entry) : null;
        }
    }

    // ---------------- start, pause, stop ----------------

    /// <summary>Starts, or carries on when paused. Inside the right duty it carries on from where you're standing.</summary>
    public void Start()
    {
        if (Paused) { Resume(); return; }
        if (Running) return;
        catalog.CheckCharacter();
        if (Problems() is { Count: > 0 } p) { Finish(p[0], failed: true); return; }
        RunsDone = Desynthesized = TurnedIn = entry = entryRuns = 0;
        var inside = GameUi.InDuty ? Inside() : null;
        if (GameUi.InDuty && inside == null) { Finish("You're in a different duty. Leave it, or pick it here to carry on from where you are", failed: true); return; }
        if (!Presets.Install(cfg)) { Finish("BossMod didn't accept AetherDuty's presets", failed: true); return; }
        cts = new CancellationTokenSource();
        var ct = cts.Token;
        StopAfterRun = Failed = false;
        RunTimes.Clear();
        Elapsed.Restart();
        Goals.Start();
        protection.Start();
        _ = Services.Framework.Run(() => Loop(inside, ct));
    }

    /// <summary>Hands you the controls until Resume. Nothing is lost: the run, its counts and its time limits all wait.</summary>
    public void Hold(string reason = "")
    {
        if (!Running || Pause.On) return;
        Pause.Set(true);
        PauseReason = reason;
        Elapsed.Stop();
        LetGo();
        RunLog.Add(reason.Length > 0 ? "Paused: " + reason : "Paused", reason.Length > 0 ? LogKind.Warning : LogKind.Info);
        if (reason.Length == 0) return;
        Services.Chat.PrintError($"[AetherDuty] Paused: {reason}. Fix it by hand, then press Resume.");
        if (cfg.SoundAtEnd) Chime();
    }

    public void Resume()
    {
        if (!Paused) return;
        RunLog.Add("Resumed");
        PauseReason = "";
        Elapsed.Start();
        Pause.Set(false);
    }

    public void Stop() => cts?.Cancel();

    /// <summary>Stops everything that could be moving your character or attacking.</summary>
    private static void LetGo()
    {
        Ipc.StopMoving();
        if (Ipc.LifestreamBusy) Ipc.LifestreamAbort();
        if (Presets.IsOurs(Ipc.ActivePreset())) Ipc.ClearPreset();
        Ipc.ReleaseWrath();
        if (Services.Framework.IsInFrameworkUpdateThread && GameUi.InDuty) Chat.ExecuteCommand("/automove off");
    }

    // ---------------- running ----------------

    private async Task Loop((DutyInfo Duty, EntryMode Mode)? inside, CancellationToken ct)
    {
        // Put back whatever BossMod preset was on before.
        var preset = Ipc.ActivePreset();
        string end = "Stopped";
        bool failed = false, finished = false;
        try
        {
            if (inside is { } here)
            {
                Current = here.Duty;
                protection.Add(here.Duty.Id);
                await Once(here.Duty, catalog.RouteFor(here.Duty) ?? throw new RunStopped("There's no route for this duty"), here.Mode, true, ct);
                await Done(ct);
            }
            else await Commands(cfg.CommandsAtStart, ct);

            while (true)
            {
                Goals.Tick(force: true);
                if ((Goals.Reached() ?? Reached()) is { } met) { end = met; break; }
                if (StopAfterRun) { end = $"Stopped after {Count(RunsDone)}"; break; }
                if (Inventory.FreeSlots() < cfg.MinFreeSlots) throw new RunStopped($"Only {Inventory.FreeSlots()} bag slots are free");
                var next = Next();
                if (next.Duty is not { } d) { end = next.Over; break; }
                // A playlist can change while it runs, and leveling picks for itself, so each duty is checked again.
                if (Problems(d, next.Mode).FirstOrDefault() is { } problem) throw new RunStopped(problem);

                Current = d;
                if (RunsDone > 0)
                {
                    await Commands(cfg.CommandsBetween, ct);
                    if (cfg.WaitBetween > 0) { Status = $"Waiting {cfg.WaitBetween} seconds"; await Wait.Ms(cfg.WaitBetween * 1000, ct); }
                }
                await Upkeep.Run(cfg, s => Status = s, ct);
                protection.Add(d.Id);
                await Once(d, catalog.RouteFor(d)!, next.Mode, false, ct);
                await Done(ct);
            }
            if (!StopAfterRun) await Commands(cfg.CommandsAtEnd, ct);
            finished = true;
        }
        catch (OperationCanceledException) { }
        catch (RunStopped ex) { end = ex.Message; failed = true; }
        catch (Exception ex)
        {
            Services.Log.Error(ex, "Run failed");
            end = "Something went wrong: " + ex.Message;
            failed = true;
        }
        finally
        {
            Pause.Set(false);
            PauseReason = "";
            LetGo();
            if (!string.IsNullOrEmpty(preset) && !Presets.IsOurs(preset)) Ipc.SetPreset(preset);
            Elapsed.Stop();
            cts?.Dispose();
            cts = null;
            Current = null;
            Finish(end, failed);
            if (cfg.SoundAtEnd && (finished || failed)) Chime();
        }
        // Not when you pressed Stop or Finish run, and not when something went wrong.
        if (finished && !StopAfterRun) await Leave(cfg.AtEnd);
    }

    private async Task Done(CancellationToken ct)
    {
        RunsDone++;
        entryRuns++;
        await Tidy(ct);
    }

    private static unsafe void Chime() => FFXIVClientStructs.FFXIV.Client.UI.UIGlobals.PlayChatSoundEffect(1);

    private async Task Leave(AtEnd how)
    {
        if (how == AtEnd.Nothing) return;
        await Wait.For(() => GameUi.Ready, 10_000, CancellationToken.None);
        // Started again in the meantime, or a window is open that isn't ours to answer.
        if (Running || GameUi.IsReady("SelectYesno")) return;
        Chat.ExecuteCommand(how == AtEnd.LogOut ? "/logout" : "/shutdown");
        await Wait.For(() => GameUi.YesNo(true), 5000, CancellationToken.None);
    }

    private static async Task Commands(string commands, CancellationToken ct)
    {
        foreach (var c in commands.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            // Anything that isn't a command would be said out loud in chat.
            if (!c.StartsWith('/')) { RunLog.Add($"Skipped \"{c}\": commands start with a slash", LogKind.Warning); continue; }
            RunLog.Add("Command: " + c);
            if (!Services.Commands.ProcessCommand(c)) Chat.ExecuteCommand(c);
            await Wait.Ms(500, ct);
        }
    }

    private async Task Once(DutyInfo d, RouteOption route, EntryMode mode, bool inside, CancellationToken ct)
    {
        RouteProgress = 0;
        dutyComplete = false;
        if (inside) Status = $"Carrying on in {d.Name}";
        else
        {
            Status = $"Entering {d.Name}";
            await Wait.Must(() => GameUi.Ready && !GameUi.InCombat, 60_000, "Your character is busy", ct);
            await Entrance.Enter(d, mode, ct);
        }

        long began = Pause.Now;
        PathRunner? runner = null;
        runner = new PathRunner(cfg, route, mode, () => dutyComplete, s =>
        {
            Status = s;
            RouteProgress = (float)(runner?.Index ?? 0) / route.File.Steps.Count;
        }, Hold);
        string result = "Stopped";
        TimeSpan Took() => TimeSpan.FromMilliseconds(Pause.Now - began);
        try
        {
            await runner.Run(inside, ct);
            result = "";
        }
        catch (RunStopped ex) { result = ex.Message; throw; }
        finally
        {
            History.Add(new RunRecord(DateTime.Now, d.Id, Services.PlayerState.ClassJob.ValueNullable?.Abbreviation.ExtractText() ?? "", Services.PlayerState.Level,
                Took().TotalSeconds, runner.Deaths, result));
        }
        if (!inside) RunTimes.Add(Took());                               // only whole runs say how long one takes

        Status = "Leaving";
        RouteProgress = 1;
        Goals.Tick(force: true);
        await Entrance.Leave(ct);
        await Wait.Ms(1500, ct);
        Goals.Tick(force: true);
    }

    private async Task Tidy(CancellationToken ct)
    {
        if (cfg.EquipBest && (cfg.Desynth || cfg.TurnIn)) await Upkeep.Equip(cfg, s => Status = s, ct);
        if (cfg.Desynth) Desynthesized += await Cleanup.Desynth.Run(cfg, protection, s => Status = s, ct);
        if (cfg.TurnIn && Inventory.FreeSlots() < cfg.TurnInBelowSlots && TurnIn.Worthwhile(protection))
        {
            int n = await TurnIn.Run(protection, s => Status = s, ct);
            TurnedIn += n;
            if (n == 0) throw new RunStopped("Nothing could be turned in, so runs stopped instead of going back and forth");
        }
    }

    private void Finish(string message, bool failed)
    {
        status = message;
        Failed = failed;
        RunLog.Add("Ended: " + message, failed ? LogKind.Error : LogKind.Info);
        if (failed) Services.Chat.PrintError("[AetherDuty] " + message);
        else Services.Chat.Print("[AetherDuty] " + message);
    }
}
