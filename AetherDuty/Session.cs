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
    private readonly Roller roller;
    private readonly LootTables loot;
    private bool noPlace, disposed;
    /// <summary>Runs that ended early, in a row.</summary>
    private int failures;
    private CancellationTokenSource? cts;
    private bool dutyComplete;
    private string status = "Ready";

    // Where the playlist is.
    private int entry, entryRuns;

    /// <summary>Dungeons no Trust party could be made for, until a run has given the members experience.</summary>
    private readonly HashSet<uint> partyless = [];
    /// <summary>The last dungeon was turned down (no Trust party, or Duty Support refused), and a lower one is tried next.</summary>
    private bool steppedDown;
    /// <summary>Dungeons Duty Support wouldn't start, with your item level then. Passed over until your gear is better.</summary>
    private readonly Dictionary<uint, int> refused = [];

    public GoalTracker Goals { get; }
    public History History { get; }
    public bool Running => cts != null;
    public bool Paused => Running && Pause.On;
    /// <summary>Finish the current run, then stop.</summary>
    public bool StopAfterRun { get; set; }
    public DutyInfo? Current { get; private set; }
    /// <summary>The playlist entry being run, or -1.</summary>
    public int CurrentEntry => Running && !Testing && cfg.Mode == PlayMode.Playlist ? entry : -1;
    public bool Failed { get; private set; }
    public int RunsDone { get; private set; }
    public float RouteProgress { get; private set; }
    /// <summary>The route being walked, for drawing it in the world.</summary>
    internal PathRunner? Runner { get; private set; }
    /// <summary>Trying out a route from the route builder, not a real run.</summary>
    public bool Testing { get; private set; }
    /// <summary>The chore being done outside the runs, or empty. Testing is on too then, since it isn't a run either.</summary>
    public string Doing { get; private set; } = "";
    public bool TryingRoute => Testing && Doing.Length == 0;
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
        this.loot = loot;
        History = history;
        protection = new Protection(cfg, loot);
        Goals = new GoalTracker(cfg);
        roller = new Roller(cfg);
        Services.DutyState.DutyCompleted += OnCompleted;
        Services.ClientState.Logout += Connection.OnLogout;
        Services.Chat.ChatMessage += OnChat;
        Services.Chat.LogMessage += OnLog;
        Seals.Arrived = () => Goals.Tick(force: true, counting: false);
    }

    public void Dispose()
    {
        disposed = true;
        Services.DutyState.DutyCompleted -= OnCompleted;
        Services.ClientState.Logout -= Connection.OnLogout;
        Services.Chat.ChatMessage -= OnChat;
        Services.Chat.LogMessage -= OnLog;
        Seals.Arrived = null;
        if (dark) { dark = false; ECommons.GameFunctions.RenderDisableManager.RemoveRequest(); }
        if (Running) LetGo();
        Stop();
        GiveBack();
        Ipc.ReleaseAttacks();
    }

    private void OnCompleted(Dalamud.Game.DutyState.IDutyStateEventArgs _) => dutyComplete = true;

    // ---------------- EXP ----------------

    private ExpMeter? meter;

    private void OnLog(Dalamud.Game.Chat.ILogMessage message)
    {
        if (meter == null || !ExpMeter.IsGain(message.LogMessageId)) return;
        try { if (message.TryGetIntParameter(1, out int amount) && message.TryGetIntParameter(2, out int percent)) meter.Add(amount, percent, ExpBonuses.Active()); }
        catch (Exception ex) { RunLog.Add(ex, "Reading the EXP bonuses failed"); }
    }

    /// <summary>Once you're outside, with everything the run gave in it.</summary>
    private void CountAgain(DutyInfo d, ExpState before, RunRecord? record)
    {
        if (record == null) return;
        long all = Experience.Gained(before, Experience.Now(), Experience.ToNext);
        // Nothing when you changed jobs in the meantime: then what was counted at the end stays.
        if (all >= record.Exp && all > 0)
        {
            var bonuses = meter?.After(record.Exp, record.Bonuses, all);
            if (all > record.Exp) RunLog.Add($"EXP: {all - record.Exp:N0} more came in after the end", LogKind.Detail);
            LogExp(d, all, bonuses);
            History.Replace(record, record with { Exp = all, Bonuses = bonuses, WithFinish = true });
        }
        meter = null;
    }

    private void LogExp(DutyInfo d, long earned, Dictionary<ExpKind, long>? bonuses)
    {
        if (earned > 0) RunLog.Add($"EXP: {earned:N0}, {bonuses?.Values.Sum() ?? 0:N0} of it from bonuses in {meter?.Count ?? 0} messages ({string.Join(", ", bonuses?.Select(b => $"{b.Key} {b.Value:N0}") ?? [])}). The game's data says {d.Exp:N0}. Marks: {ExpBonuses.Marks()}", LogKind.Detail);
    }

    // ---------------- people ----------------

    private bool Unattended => Running && !Paused && !Testing && !OnBreak;
    private long nextLook;
    private bool gmSeen;

    /// <summary>Who wrote is never looked at or kept: only that someone did.</summary>
    private void OnChat(Dalamud.Game.Chat.IHandleableChatMessage message)
    {
        if (!Unattended) return;
        var kind = message.LogKind;
        if (cfg.PauseOnGm && kind.ToString().StartsWith("Gm", StringComparison.Ordinal)) Hold("a GM is talking to you", trouble: false);
        else if (cfg.PauseOnTell && kind == Dalamud.Game.Text.XivChatType.TellIncoming) Hold("someone sent you a tell", trouble: false);
    }

    /// <summary>A GM standing next to you. Once for each visit, so Resume isn't undone right away.</summary>
    private void LookAround()
    {
        if (!cfg.PauseOnGm || Environment.TickCount64 < nextLook) return;
        nextLook = Environment.TickCount64 + 2000;
        var me = Services.ObjectTable.LocalPlayer;
        bool here = me != null && Services.ObjectTable.Any(o => o is Dalamud.Game.ClientState.Objects.SubKinds.IPlayerCharacter p && p.GameObjectId != me.GameObjectId && IsGm(p.OnlineStatus.RowId));
        if (here && !gmSeen && Unattended) Hold("a GM is nearby", trouble: false);
        gmSeen = here;
    }

    /// <summary>The game's own marks for its staff.</summary>
    internal static bool IsGm(uint onlineStatus) => onlineStatus is 1 or 2 or 3;

    public Trouble Trouble { get; } = Trouble.Load();

    // ---------------- can it start ----------------

    /// <summary>Everything that would keep the runs from starting.</summary>
    public List<string> Problems() => Checks().Select(c => c.Text).ToList();

    /// <summary>The same, each with what can be done about it where there's something.</summary>
    public List<Problem> Checks()
    {
        var between = new Fix("Open Between runs", Page: "Cleanup");
        var p = Tools().ToList();
        if (!Services.PlayerState.IsLoaded) { p.Add("Log in to a character"); return p; }
        switch (cfg.Mode)
        {
            case PlayMode.OneDuty:
                if (catalog.Selected is { } d) p.AddRange(Problems(d, cfg.Entry, (c, way) => c.Entry = way)); else p.Add(new Problem("Pick a duty", new Fix("Browse duties", Page: "Duties")));
                break;
            case PlayMode.Playlist:
                if (cfg.Playlist.Count == 0) p.Add(new Problem("Add duties to the playlist", new Fix("Browse duties", Page: "Duties")));
                foreach (var e in cfg.Playlist)
                    if (catalog.Find(e.Duty) is { } x) p.AddRange(Problems(x, e.Entry, (_, way) => e.Entry = way));
                    else p.Add(new Problem("A duty in the playlist no longer has a route", new Fix("Remove it", c => c.Playlist.RemoveAll(gone => catalog.Find(gone.Duty) == null))));
                break;
            case PlayMode.Leveling:
                if (TrustPlan.Active(cfg)) { if (TrustPlan.Problem(cfg) is { } trust) p.Add(trust); }
                else if (LevelingJobs && JobPlan.Problem(cfg) is { } jobs) p.Add(jobs);
                // Another job is put on at Start, so what this one can run doesn't matter.
                else if (LevelingJobs && JobPlan.Next(cfg)?.Job != Services.PlayerState.ClassJob.RowId) { }
                else if (Services.PlayerState.Level >= MaxLevel()) p.Add("This job is at its highest level; switch to one that still needs experience");
                else if (!GameUi.InDuty && catalog.ForLeveling(History.Runs) == null) p.Add("There's no Duty Support dungeon your current job can run for leveling");
                break;
        }
        if (Reached() is { } done) p.Add(new Problem(done, new Fix("Change that", Page: "Goals")));
        if (cfg.TurnIn && TurnIn.Problem() is { } t) p.Add(new Problem(t, new Fix("Turn off turn-ins", c => c.TurnIn = false)));
        if (Seals.Problem(cfg) is { } seals) p.Add(new Problem(seals, between));
        if (Upkeep.Problem(cfg) is { } u) p.Add(new Problem(u, between));
        foreach (var problem in new[] { Retainers.Problem(cfg), Shopping.Problem(cfg), Selling.Problem(cfg), OtherCharacters.Problem(cfg), Storage.Problem(cfg), Cards.Problem(cfg) }) if (problem != null) p.Add(new Problem(problem, between));
        if (cfg.AtEnd is AtEnd.MultiMode or AtEnd.NightMode && !Ipc.AutoRetainerInstalled) p.Add(new Problem("Handing over to AutoRetainer at the end needs that plugin", new Fix("Do nothing at the end", c => c.AtEnd = AtEnd.Nothing)));
        if (cfg.StopWhenStored && !Ipc.GlamourLogInstalled) p.Add(new Problem("Stopping when everything is stored needs the GlamourLog plugin", new Fix("Turn it off", c => c.StopWhenStored = false)));
        if (cfg.WaitAt != WaitPlace.Nowhere && !Ipc.LifestreamInstalled) p.Add(new Problem("Waiting at an inn, house or barracks needs the Lifestream plugin", new Fix("Wait where I am", c => c.WaitAt = WaitPlace.Nowhere)));
        else if (cfg.WaitAt == WaitPlace.Barracks && !Squadron.HasBarracks) p.Add(new Problem("Waiting at the barracks needs a Grand Company", new Fix("Wait where I am", c => c.WaitAt = WaitPlace.Nowhere)));
        if (cfg.KeepUpgrades && (cfg.Desynth || cfg.TurnIn || cfg.Discard) && !Ipc.GearsetterInstalled) p.Add(new Problem("Keeping upgrades needs the Gearsetter plugin", new Fix("Turn it off", c => c.KeepUpgrades = false)));
        return p.DistinctBy(x => x.Text).ToList();
    }

    /// <summary>Nothing that keeps the runs from starting, but worth knowing before you walk away.</summary>
    public List<Problem> Advice()
    {
        var a = new List<Problem>();
        if (!Services.PlayerState.IsLoaded) return a;
        var between = new Fix("Open Between runs", Page: "Cleanup");
        if (Inventory.FreeSlots() is var free && free < 20 && !cfg.Desynth && !cfg.TurnIn && !cfg.Discard)
            a.Add(new Problem($"{free} bag slots are free, and nothing clears your bags between runs. The runs stop below {cfg.MinFreeSlots}", between));
        if (cfg.Repair == RepairMode.Off && Upkeep.LowestCondition() is var worn && worn < 40)
            a.Add(new Problem($"Your most worn gear is at {worn}%, and repairs are off", between));
        foreach (var s in Upkeep.Low(cfg))
            a.Add(new Problem(Upkeep.LowText(s) + (s.Count == 0 ? ", so the runs go on without it" : ""), between));
        if (cfg.Mode == PlayMode.OneDuty && cfg.Entry == EntryMode.DutyFinder && cfg.Roll == RollMode.Off)
            a.Add(new Problem("Loot rolls are left to you, so loot can time out while you're away", new Fix("Roll greed", c => c.Roll = RollMode.Greed)));
        return a;
    }

    private IEnumerable<Problem> Tools()
    {
        if (!Ipc.NavInstalled) yield return new Problem("vnavmesh isn't installed or enabled (it does the walking)", new Fix("Find it", Plugin: "vnavmesh"));
        if (!Ipc.BossModInstalled) yield return new Problem("BossMod isn't installed or enabled (it dodges mechanics)", new Fix("Find it", Plugin: "BossMod"));
        var bossMod = new Fix("Use BossMod", c => c.UseWrath = c.UseRotationSolver = false);
        if (cfg.UseRotationSolver && !Ipc.RotationSolverInstalled) yield return new Problem("Rotation Solver isn't installed or enabled", bossMod);
        if (cfg.UseWrath && !Ipc.WrathInstalled) yield return new Problem("Wrath Combo isn't installed or enabled", bossMod);
    }

    /// <param name="setWay">Changes the way in for this duty, where it's picked.</param>
    private IEnumerable<Problem> Problems(DutyInfo d, EntryMode mode, Action<Configuration, EntryMode>? setWay = null)
    {
        Fix? Way(EntryMode to) => setWay == null || to == mode || !d.Ways.Contains(to) ? null : new Fix($"Use {Catalog.Label(to)}", c => setWay(c, to));
        if (!Catalog.Unlocked(d)) yield return $"{d.Name} isn't unlocked on this character";
        if (!d.Ways.Contains(mode))
        {
            yield return d.Ways.Count == 0 ? $"AetherDuty can't enter {d.Name} yet" : new Problem($"{d.Name} can't be entered with {Catalog.Label(mode)}", Way(catalog.WayFor(d)));
            yield break;
        }
        if (Services.PlayerState.Level < d.Level) yield return $"{d.Name} needs level {d.Level}; your current job is level {Services.PlayerState.Level}";
        int needs = mode switch { EntryMode.Unsynced => 0, EntryMode.Squadron => d.SquadronItemLevel, _ => d.ItemLevel };
        if (Inventory.EquippedItemLevel() is var il && il < needs) yield return new Problem($"{d.Name} needs item level {needs}; yours is {il}", Way(EntryMode.Unsynced));
        if (mode == EntryMode.Crucible)
        {
            if (Services.PlayerState.ClassJob.RowId != Crucible.Beastmaster) yield return "The Crucible is for Beastmasters; switch to that job";
            if (!GameUi.InDuty && Party.Size > 1) yield return "The Crucible is for one player; leave your party first";
        }
        else if (mode != EntryMode.Unsynced && Services.PlayerState.ClassJob.ValueNullable?.IsLimitedJob == true) yield return "Limited jobs can only enter unsynced";
        if (mode is EntryMode.DutySupport or EntryMode.Trust && !GameUi.InDuty && Party.Size > 1) yield return $"{Catalog.Label(mode)} is for one player; leave your party first";
        if (d.Exercise != 0 && !Catalog.ExerciseFits(d)) yield return $"{d.Name} is for another role";
        if (mode == EntryMode.Novice && !GameUi.InDuty && Party.Size > 1) yield return "Hall of the Novice is for one player; leave your party first";
        if (mode == EntryMode.Variant && !GameUi.InDuty && !Party.Leading) yield return "Only the party leader can register for a variant dungeon";
        if (mode == EntryMode.Squadron && !GameUi.InDuty && Squadron.Problem(d) is { } s) yield return s;
        if (catalog.RouteFor(d) is not { } route) yield return $"There's no route for {d.Name}";
        else if (route.File.Missing.Count > 0)
            yield return Catalog.Options(d, Catalog.OnTank).Find(o => o.File.Missing.Count == 0) is { } works
                ? new Problem($"\"{route.Label}\" isn't supported in {d.Name} yet", new Fix($"Use \"{works.Label}\"", _ => catalog.Choose(d, works)))
                : $"The route for {d.Name} needs steps AetherDuty can't do yet: " + string.Join(", ", route.File.Missing);
    }

    /// <summary>Leveling with Then other jobs on.</summary>
    private bool LevelingJobs => cfg.SwitchJobs && cfg.Mode == PlayMode.Leveling && !cfg.LevelTrust;

    internal static unsafe int MaxLevel() => FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState.Instance()->GetCurrentClassJobMaxLevel();

    // ---------------- when to stop ----------------

    /// <summary>A level, item level or rested EXP limit that's been reached, or null.</summary>
    private string? Reached()
    {
        // A job list has its own levels, so the single one doesn't count then.
        if (cfg.StopAtLevel && !LevelingJobs && !TrustPlan.Active(cfg) && Services.PlayerState.Level >= cfg.StopLevel) return $"Your job is level {Services.PlayerState.Level}, and runs stop at {cfg.StopLevel}";
        if (cfg.StopAtItemLevel && Inventory.EquippedItemLevel() is var il && il >= cfg.StopItemLevel) return $"Your gear averages item level {il}, and runs stop at {cfg.StopItemLevel}";
        if (cfg.StopWithoutRested && Services.PlayerState.BaseRestedExperience == 0) return "You have no rested EXP left, and runs stop without it";
        if (cfg.StopSpells.Count > 0 && cfg.StopSpells.All(BlueMage.Learned)) return "You've learned every Blue Mage spell on your list";
        if (cfg.StopWhenStored && cfg.Mode == PlayMode.OneDuty && catalog.Selected is { } s && Ipc.GlamourComplete(s.Id)) return $"GlamourLog has everything from {s.Name}";
        if (cfg.StopWhenLearned && cfg.Mode == PlayMode.OneDuty && catalog.Selected is { } d && Unlocks(d.Id) is { Count: > 0 } all)
        {
            var held = Inventory.Counts();
            if (all.All(i => Roller.Known(i) == true || held.ContainsKey(i))) return $"You have every card, minion and other unlock from {d.Name}";
        }
        return null;
    }

    /// <summary>What a duty drops that can be learned.</summary>
    private List<uint> Unlocks(uint duty) => loot.ItemIds(duty).Where(i => Roller.Known(i) != null).ToList();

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
                if (TrustPlan.Active(cfg)) return (TrustPlan.Duty, EntryMode.Trust, "There's no Trust dungeon left that levels your members");
                if (Services.PlayerState.Level >= MaxLevel()) return (null, default, $"This job reached level {Services.PlayerState.Level}");
                catalog.CheckCharacter();
                int gear = Inventory.EquippedItemLevel();
                var level = catalog.ForLeveling(History.Runs, [.. partyless, .. refused.Where(r => gear <= r.Value).Select(r => r.Key)]);
                return (level, level == null ? default : catalog.LevelingWay(level), "There's no dungeon left your job can run for leveling");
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
                if (TrustPlan.Active(cfg)) return catalog.Duties.Find(d => d.Trust && Here(d)) is { } t ? (t, EntryMode.Trust) : null;
                return catalog.Duties.Find(d => d.DutySupport && Here(d)) is { } x ? (x, catalog.LevelingWay(x)) : null;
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
        if (Checks() is { Count: > 0 } p) { endFix = p[0].Fix; Finish(p[0].Text, failed: true); return; }
        RunsDone = Desynthesized = TurnedIn = entry = entryRuns = failedRuns = deaths = 0;
        ran.Clear();
        startedAt = runBegan = DateTime.Now;
        incident = null;
        (gilAtStart, sealsAtStart, expAtStart) = (Inventory.Gil, Seals.Held, Experience.Now());
        var inside = GameUi.InDuty ? Inside() : null;
        if (GameUi.InDuty && inside == null) { Finish("You're in a different duty. Leave it, or pick it here to carry on from where you are", failed: true); return; }
        BossModules.Restore(cfg);
        if (!Presets.Install(cfg)) { Finish("BossMod didn't accept AetherDuty's presets", failed: true); return; }
        cts = new CancellationTokenSource();
        var ct = cts.Token;
        StopAfterRun = Failed = false;
        RunTimes.Clear();
        partyless.Clear();
        refused.Clear();
        Elapsed.Restart();
        Goals.Start();
        protection.Start();
        roller.Start();
        Retainers.Start();
        Shopping.Start();
        Selling.Start();
        OtherCharacters.Start(cfg);
        Connection.Start();
        Storage.Start();
        Cards.Start();
        TurnIn.Start();
        Seals.Start();
        noPlace = false;
        failures = 0;
        _ = Services.Framework.Run(() => Loop(inside, ct));
    }

    /// <summary>Hands you the controls until Resume. Nothing is lost: the run, its counts and its time limits all wait.</summary>
    /// <param name="trouble">Something went wrong, so the log of this run is kept.</param>
    public void Hold(string reason = "", bool trouble = true)
    {
        if (!Running || Pause.On) return;
        Pause.Set(true);
        PauseReason = reason;
        Elapsed.Stop();
        LetGo();
        RunLog.Add(reason.Length > 0 ? "Paused: " + reason : "Paused", reason.Length > 0 ? LogKind.Warning : LogKind.Info);
        if (reason.Length == 0) return;
        Report.Capture(Current, Runner);
        if (trouble) Keep($"Paused: {reason}");
        Services.Chat.PrintError($"[AetherDuty] Paused: {reason}. Fix it by hand, then press Resume. To report it, type /aed report");
        if (cfg.SoundAtEnd) Sounds.Play(cfg.SoundFile);
        if (cfg.NotifyPaused) Notify.Send(cfg, $"Paused{(Current != null ? " in " + Current.Name : "")}: {reason}. It waits for you.");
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

    /// <summary>Every frame. Loot turns up in the middle of steps, so rolling doesn't wait for them.</summary>
    public void Tick()
    {
        if (Running && !Paused && !Testing) roller.Tick();
        if (Running) LookAround();
        // Not while you have the controls, or you couldn't see what you're doing.
        bool off = cfg.NoGraphics && Running && !Paused && !Testing && !yourTurn;
        if (off == dark) return;
        dark = off;
        if (off) ECommons.GameFunctions.RenderDisableManager.PlaceRequest(); else ECommons.GameFunctions.RenderDisableManager.RemoveRequest();
    }

    /// <summary>What comes in right now is bought or from a retainer, so it isn't loot.</summary>
    public bool Receiving => receiving || Seals.Buying;
    private bool receiving;

    private bool dark;
    /// <summary>The run waits inside until you leave the duty.</summary>
    private bool yourTurn;

    /// <summary>Stops everything that could be moving your character or attacking.</summary>
    private void LetGo()
    {
        // On a break nothing of ours is going, and whatever moves belongs to the other plugin.
        if (OnBreak) return;
        Ipc.StopMoving();
        if (Ipc.LifestreamBusy) Ipc.LifestreamAbort();
        if (Presets.IsOurs(Ipc.ActivePreset())) Ipc.ClearPreset();
        Ipc.ReleaseAttacks();
        BossModules.Restore(cfg);
        Retainers.LetGo();
        Shopping.LetGo();
        Selling.LetGo(cfg);
        OtherCharacters.LetGo();
        if (Services.Framework.IsInFrameworkUpdateThread && GameUi.InDuty) Chat.ExecuteCommand("/automove off");
    }

    // ---------------- trying out a route ----------------

    /// <summary>Walks part of a route in the duty you're in. It doesn't leave, clean up or count as a run. Returns why it can't, or null.</summary>
    public string? Test(DutyInfo d, RouteOption route, int from, int last)
    {
        if (Running) return "Stop the current run first";
        if (Tools().FirstOrDefault() is { } t) return t.Text;
        if (!GameUi.InDuty || Services.ClientState.TerritoryType != d.Territory) return $"Go into {d.Name} first";
        if (route.File.Missing.Count > 0) return "This route has steps AetherDuty can't do yet: " + string.Join(", ", route.File.Missing);
        if (!Presets.Install(cfg)) return "BossMod didn't accept AetherDuty's presets";
        cts = new CancellationTokenSource();
        var ct = cts.Token;
        StopAfterRun = Failed = dutyComplete = false;
        Testing = true;
        Current = d;
        RouteProgress = 0;
        Elapsed.Restart();
        _ = Services.Framework.Run(() => Trial(d, route, from, last, ct));
        return null;
    }

    private async Task Trial(DutyInfo d, RouteOption route, int from, int last, CancellationToken ct)
    {
        var preset = Ipc.ActivePreset();
        string end = "Stopped trying the route";
        bool failed = false;
        try
        {
            await Walker(route, catalog.WayFor(d)).Run(true, ct, from, last);
            end = dutyComplete ? "Tried the route, and the duty is complete" : last == from ? $"Tried step {from + 1}" : "Tried the route";
        }
        catch (OperationCanceledException) { }
        catch (RunStopped ex) { end = ex.Message; failed = true; }
        catch (Exception ex)
        {
            RunLog.Add(ex, "Trying a route failed");
            end = "Something went wrong: " + ex.Message;
            failed = true;
        }
        finally { Close(preset, end, failed); }
    }

    // ---------------- chores outside the runs ----------------

    /// <summary>Does one of the things from between runs now. Returns why it can't, or null.</summary>
    public string? Do(Chore chore)
    {
        if (Running) return Doing.Length > 0 ? "AetherDuty is still busy with something else" : "Stop the runs first";
        if (!Services.PlayerState.IsLoaded) return "Log in to a character";
        if (GameUi.InDuty) return "Leave the duty first";
        var settings = Chores.Settings(cfg, chore.Key);
        if (Chores.Problem(settings, chore.Key) is { } why) return why;
        cts = new CancellationTokenSource();
        var ct = cts.Token;
        StopAfterRun = Failed = false;
        Testing = true;
        Doing = chore.Name;
        RouteProgress = 0;
        Elapsed.Restart();
        _ = Services.Framework.Run(() => Work(chore, settings, ct));
        return null;
    }

    /// <summary>
    /// Works out the Trust plan to show it, without running anything. The first time for an expansion it switches to each job
    /// to ask the game who can come along, then back. Returns why it can't, or null.
    /// </summary>
    public string? PlanTrust()
    {
        if (Running) return "Stop the runs first";
        if (!Services.PlayerState.IsLoaded) return "Log in to a character";
        if (GameUi.InDuty) return "Leave the duty first";
        if (Party.Size > 1) return "Trust is for one player; leave your party first";
        if (TrustPlan.Problem(cfg) is { } why) return why;
        cts = new CancellationTokenSource();
        var ct = cts.Token;
        StopAfterRun = Failed = false;
        Testing = true;
        Doing = "Working out the Trust plan";
        Elapsed.Restart();
        var preset = Ipc.ActivePreset();
        _ = Services.Framework.Run(async () =>
        {
            string end = "Worked out the Trust plan";
            bool failed = false;
            try { end = await TrustPlan.Next(cfg, catalog, History.Runs, s => Status = s, ct, preview: true) ?? end; }
            catch (OperationCanceledException) { end = "Stopped"; }
            catch (RunStopped ex) { end = ex.Message; failed = true; }
            catch (Exception ex)
            {
                RunLog.Add(ex, "Working out the Trust plan failed");
                end = "Something went wrong: " + ex.Message;
                failed = true;
            }
            finally { Close(preset, end, failed); }
        });
        return null;
    }

    private async Task Work(Chore chore, Configuration settings, CancellationToken ct)
    {
        var preset = Ipc.ActivePreset();
        string end = "Stopped: " + chore.Name;
        bool failed = false;
        try { end = await Chores.Run(settings, chore.Key, protection, s => Status = s, ct); }
        catch (OperationCanceledException) { }
        catch (RunStopped ex) { end = ex.Message; failed = true; }
        catch (Exception ex)
        {
            RunLog.Add(ex, $"{chore.Name} failed");
            end = "Something went wrong: " + ex.Message;
            failed = true;
        }
        finally
        {
            Close(preset, end, failed);
            protection.Rest();
        }
    }

    /// <summary>Switches to a profile. Returns why it can't, or null.</summary>
    public string? Load(string name)
    {
        if (Running) return "Stop the runs first";
        if (Profiles.Find(cfg, name) is not { } p) return "There's no profile with that name";
        if (!Profiles.Unpack(p.Json, cfg)) return "That profile can't be read";
        cfg.Save();
        RunLog.Add("Switched to another profile");
        return null;
    }

    // ---------------- runs for another plugin ----------------

    private (PlayMode Mode, uint Duty, EntryMode Entry, int Runs)? mine;

    /// <summary>Runs a duty without changing what you had picked. Empty when it started, otherwise why not.</summary>
    /// <param name="runs">0 = until a goal is met or it's stopped.</param>
    public string StartFor(uint territory, int runs)
    {
        if (Running) return "AetherDuty is already running";
        if (!Services.PlayerState.IsLoaded) return "Log in to a character";
        catalog.CheckCharacter();
        // Several duties can share a place, so one you can enter comes first.
        if (catalog.Duties.Where(x => x.Territory == territory).OrderByDescending(x => x.Id == cfg.SelectedDuty).ThenByDescending(x => catalog.FitOf(x).Ok).FirstOrDefault() is not { } d) return "There's no route for that duty";
        var way = catalog.CanEnter(d, cfg.Entry) ? cfg.Entry : catalog.WayFor(d);
        // Other people are only involved when you said so yourself.
        if (way == EntryMode.DutyFinder && (cfg.Entry != way || cfg.SelectedDuty != d.Id)) return $"{d.Name} can only be entered through the Duty Finder right now; pick that in AetherDuty first";
        mine = (cfg.Mode, cfg.SelectedDuty, cfg.Entry, cfg.Runs);
        (cfg.Mode, cfg.SelectedDuty, cfg.Entry, cfg.Runs) = (PlayMode.OneDuty, d.Id, way, Math.Clamp(runs, 0, 999));
        Start();
        if (Running) return "";
        GiveBack();
        return Status;
    }

    private void GiveBack()
    {
        if (mine is not { } m) return;
        (cfg.Mode, cfg.SelectedDuty, cfg.Entry, cfg.Runs) = m;
        mine = null;
        cfg.Save();
    }

    private PathRunner Walker(RouteOption route, EntryMode mode)
    {
        PathRunner? runner = null;
        return Runner = runner = new PathRunner(cfg, route, mode, () => dutyComplete, s =>
        {
            Status = s;
            RouteProgress = (float)(runner?.Index ?? 0) / Math.Max(1, route.File.Steps.Count);
        }, reason =>
        {
            NoteStuck();
            Hold(reason);
        })
        {
            Trial = Testing,
            MayRestart = () => cfg.WhenStuck == StuckMode.Restart && failures < cfg.RetryRuns && !WithOthers(mode),
            WasStuck = reason =>
            {
                NoteStuck();
                Report.Capture(Current, runner);
                Keep(char.ToUpperInvariant(reason[0]) + reason[1..] + ". Going back to the entrance");
            },
        };

        void NoteStuck()
        {
            if (!Testing && runner != null && Current != null) Trouble.Add(TroubleKind.Stuck, Current.Name, route.File.FileName, runner.Index, StepName(runner, runner.Index));
        }
    }

    /// <summary>Leaving would let other players down.</summary>
    private static bool WithOthers(EntryMode mode) => mode == EntryMode.DutyFinder || (mode is EntryMode.Unsynced or EntryMode.Variant && Party.Size > 1);

    private static string StepName(PathRunner runner, int index) => index >= 0 && index < runner.Steps.Count ? runner.Steps[index].Name : "";

    /// <summary>Gives everything back at the end of the runs or a try.</summary>
    private void Close(string? preset, string end, bool failed)
    {
        // The plugin was unloaded in the middle of it: everything was let go there, and nothing here is left to talk to.
        if (disposed) { cts?.Dispose(); cts = null; return; }
        bool runs = !Testing;
        Pause.Set(false);
        PauseReason = "";
        if (failed)
        {
            Report.Capture(Current, Runner);                             // before everything is let go
            Keep(end);
        }
        if (runs) EndOf(failed ? "The runs stopped" : "You stopped it");
        LetGo();
        OnBreak = false;
        breakUntil = 0;
        if (!string.IsNullOrEmpty(preset) && !Presets.IsOurs(preset)) Ipc.SetPreset(preset);
        Elapsed.Stop();
        cts?.Dispose();
        cts = null;
        Current = null;
        Runner = null;
        Testing = false;
        Doing = "";
        GiveBack();
        Finish(end, failed);
        if (runs) RunLogs.End(failed ? end : null);
        if (runs) Summarize(end, failed);
    }

    // ---------------- runs with trouble ----------------

    public Incidents Incidents { get; } = Incidents.Load();
    /// <summary>When the runs were started, for what belongs to them.</summary>
    public DateTime StartedAt => startedAt;
    private Incident? incident;
    private DateTime runBegan;

    /// <summary>Saves this run's log with what just went wrong, for sharing it later.</summary>
    private void Keep(string what)
    {
        if (Testing) return;
        RunLogs.Trouble(what);
        incident ??= Incidents.New(Current?.Name ?? "Between runs");
        incident.Events.Add(Privacy.Clean($"{DateTime.Now:HH:mm} {what}"));
        Write(incident, always: true);
    }

    /// <summary>The run is over. If it had trouble, its log gets the rest, as long as that doesn't push out the beginning.</summary>
    private void EndOf(string outcome)
    {
        if (incident == null) return;
        incident.Outcome = outcome;
        Write(incident, always: false);
        incident = null;
    }

    /// <summary>From here on, the log belongs to the next run.</summary>
    private void KeepLog()
    {
        string about;
        try { about = Report.Summary(cfg, this, catalog); }
        catch (Exception ex) { about = Privacy.Clean("The summary couldn't be made: " + ex.Message); }
        RunLogs.Begin(Current?.Name ?? "Unknown duty", about);
    }

    private void Write(Incident i, bool always)
    {
        string? text = null;
        try
        {
            var (log, whole) = Report.ForRun(i, Report.Summary(cfg, this, catalog), runBegan);
            if (always || whole) text = log;
        }
        catch (Exception ex) { RunLog.Add(ex, "Putting together the log of this run failed"); }
        Incidents.Save(i, text);
    }

    // ---------------- what it came to ----------------

    private DateTime startedAt;
    private long gilAtStart;
    private int sealsAtStart, failedRuns, deaths;
    private ExpState expAtStart;
    private readonly List<string> ran = [];
    private Fix? endFix;

    /// <summary>The last time the runs ended, also from before the game was closed.</summary>
    public SessionSummary? Last { get; private set; } = SessionSummary.Load();
    /// <summary>What can be done about how the runs ended, when they failed.</summary>
    public Fix? EndFix { get; private set; }

    public void HideLast()
    {
        if (Last == null) return;
        Last.Hidden = true;
        Last.Save();
    }

    private void Summarize(string end, bool failed)
    {
        try
        {
            bool home = OtherCharacters.Home && Services.PlayerState.IsLoaded;
            var exp = home ? Experience.Now() : default;
            Last = new SessionSummary
            {
                Started = startedAt, Ended = DateTime.Now, Seconds = Elapsed.Elapsed.TotalSeconds,
                Runs = RunsDone, FailedRuns = failedRuns, Deaths = deaths,
                AverageRun = RunTimes.Count > 0 ? RunTimes.Average(t => t.TotalSeconds) : 0,
                Gil = home ? Inventory.Gil - gilAtStart : null, Seals = home ? Seals.Held - sealsAtStart : null,
                Exp = History.Runs.Where(r => r.Time >= startedAt).Sum(r => r.Exp),
                ExpBonuses = History.Runs.Where(r => r.Time >= startedAt && r.Bonuses != null).SelectMany(r => r.Bonuses!).GroupBy(b => b.Key).ToDictionary(g => g.Key, g => g.Sum(b => b.Value)),
                Levels = exp.Job != 0 && exp.Job == expAtStart.Job && exp.Level > expAtStart.Level ? $"{Services.PlayerState.ClassJob.ValueNullable?.Abbreviation.ExtractText()} {expAtStart.Level} to {exp.Level}" : "",
                Desynthesized = Desynthesized, TurnedIn = TurnedIn,
                // Gil and seals have their own lines.
                Loot = Goals.Gained.Where(g => g.Key is not (1 or 20 or 21 or 22)).ToDictionary(g => g.Key, g => g.Value),
                Duties = ran.ToList(), End = end, Failed = failed,
            };
            Last.Save();
            int items = Last.Loot.Values.Sum();
            var gained = Last.Exp > 0 ? $", +{Experience.Short(Last.Exp)} EXP" + (Last.ExpBonuses.Values.Sum() is > 0 and var extra ? $" ({extra * 100.0 / Last.Exp:0}% from bonuses)" : "") : "";
            if (RunsDone + failedRuns > 0)
                Services.Chat.Print($"[AetherDuty] {Count(RunsDone)} in {Estimate.Time(Last.Seconds)}{gained}, {items:N0} item{(items == 1 ? "" : "s")} picked up{(Incidents.Since(startedAt).Count is > 0 and var bad ? $". {Count(bad)} had trouble, and the log is saved" : "")}. Type /aed to see the summary");
            // Not when you pressed Stop: you're there.
            if (cfg.NotifyEnded && end != "Stopped")
                Notify.Send(cfg, $"{(failed ? "The runs ended early" : "The runs are done")}: {end}.\n{Count(RunsDone)} in {Estimate.Time(Last.Seconds)}{(failedRuns > 0 ? $", {failedRuns} failed" : "")}{gained}, {items:N0} item{(items == 1 ? "" : "s")} picked up.");
        }
        catch (Exception ex) { RunLog.Add(ex, "The summary couldn't be made"); }
    }

    // ---------------- breaks for other plugins ----------------

    private const int BreakLasts = 60_000;
    private long breakUntil;
    private string breakFor = "";

    private bool BreakWanted => Environment.TickCount64 < breakUntil;
    /// <summary>Standing by between runs while another plugin uses the character.</summary>
    public bool OnBreak { get; private set; }

    /// <summary>
    /// Asks for a break before the next run. The other plugin keeps asking for as long as it needs the character, so
    /// when it's gone the runs carry on by themselves. True once the character is free.
    /// </summary>
    public bool AskForBreak(string who)
    {
        if (!Running || Testing) return false;
        breakFor = string.IsNullOrWhiteSpace(who) ? "another plugin" : who;
        breakUntil = Environment.TickCount64 + BreakLasts;
        return OnBreak;
    }

    public void EndBreak() => breakUntil = 0;

    private async Task Break(CancellationToken ct)
    {
        await Wait.Must(() => GameUi.Ready && !GameUi.InCombat, 60_000, "Your character is busy", ct);
        if (!BreakWanted) return;
        var before = Inventory.Counts();
        LetGo();
        Status = $"Taking a break for {breakFor}";
        Elapsed.Stop();
        OnBreak = true;
        while (BreakWanted) await Wait.Ms(250, ct);
        Status = "The break is over";
        await Wait.Must(() => GameUi.Ready && !GameUi.InCombat, 120_000, "Your character is still busy after the break", ct);
        // The last thing that came in can arrive a moment later.
        await Wait.Ms(1500, ct);
        await Wait.Must(() => GameUi.Ready, 60_000, "Your character is still busy after the break", ct);
        // What came in during the break isn't loot: it doesn't count toward goals, and it's never thrown away.
        protection.Bought(before);
        Goals.Tick(force: true, counting: false);
        OnBreak = false;
        Elapsed.Start();
    }

    // ---------------- running ----------------

    private async Task Loop((DutyInfo Duty, EntryMode Mode)? inside, CancellationToken ct)
    {
        // Put back whatever BossMod preset was on before.
        var preset = Ipc.ActivePreset();
        string end = "Stopped";
        bool failed = false, finished = false, asked = mine != null, back = false;
        try
        {
            try
            {
                if (inside is { } here) await CarryOn(here, ct);
                else await Commands(cfg.CommandsAtStart, ct);
            }
            catch (LoggedOut ex) { await AfterLogout(ex.Message, ct); back = true; }

            while (true)
            {
                try
                {
                    // Logged back in: the game may have put you back in the duty.
                    if (back)
                    {
                        back = false;
                        if (GameUi.InDuty)
                        {
                            if (Inside() is { } again) await CarryOn(again, ct);
                            else { Status = "Leaving"; await Entrance.Leave(ct, evenDown: true); }
                            continue;
                        }
                    }
                    // Everything below is about the character the runs started on.
                    if (!OtherCharacters.Home) throw new RunStopped("You're not on the character the runs started on");
                    Travel.Tickets = cfg.UseTickets;
                    Travel.OtherInn = cfg.OtherInnWhenStuck;
                    Travel.FreeInn = cfg.FreeInnWhenStuck;
                    Goals.Tick(force: true);
                    // Only with Then other jobs on: the next job on the list once this one is at its level.
                    if (await JobPlan.SwitchIfDue(cfg, s => Status = s, ct) is { } allLeveled) { end = allLeveled; break; }
                    // Only when leveling Trust members: plans the quickest way from where they are now, and puts on the job it needs.
                    if (TrustPlan.Active(cfg) && await TrustPlan.Next(cfg, catalog, History.Runs, s => Status = s, ct) is { } allTrusted) { end = allTrusted; break; }
                    if ((Goals.Reached() ?? Reached()) is { } met) { end = met; break; }
                    if (StopAfterRun) { end = $"Stopped after {Count(RunsDone)}"; break; }
                    if (BreakWanted) { await Break(ct); continue; }
                    if (Inventory.FreeSlots() < cfg.MinFreeSlots) throw new RunStopped($"Only {Inventory.FreeSlots()} bag slots are free");
                    var next = Next();
                    if (next.Duty is not { } d) { end = next.Over; break; }
                    // A playlist can change while it runs, and leveling picks for itself, so each duty is checked again.
                    if (Problems(d, next.Mode).FirstOrDefault() is { } problem) { endFix = problem.Fix; throw new RunStopped(problem.Text); }

                    Current = d;
                    KeepLog();
                    await Prepare(ct);
                    // Command missions start in the barracks and the Crucible at Lauda, so going anywhere else first would be a detour.
                    bool place = next.Mode is not (EntryMode.Squadron or EntryMode.Crucible);
                    if (place) await ToWaitingPlace(ct);
                    // Once between runs: not again before each lower dungeon tried because the last one was turned down.
                    if (RunsDone > 0 && cfg.WaitBetween > 0 && !steppedDown) { Status = $"Waiting {cfg.WaitBetween} seconds"; await Wait.Ms(cfg.WaitBetween * 1000, ct); }
                    steppedDown = false;
                    await Upkeep.Supplies(cfg, s => Status = s, ct);
                    protection.Add(d.Id);
                    try { if (!await Once(d, catalog.RouteFor(d)!, next.Mode, false, ct)) continue; }
                    catch (NoTrustParty ex)
                    {
                        // The Trust plan only picks parties the game allows, so trying a lower dungeon wouldn't help there.
                        if (cfg.Mode != PlayMode.Leveling || TrustPlan.Active(cfg)) throw new RunStopped(ex.Message);
                        RunLog.Add(ex.Message + ". Trying a lower dungeon", LogKind.Warning);
                        partyless.Add(d.Id);
                        steppedDown = true;
                        continue;
                    }
                    catch (SupportRefused ex)
                    {
                        if (cfg.Mode != PlayMode.Leveling) throw new RunStopped(ex.Message);
                        // Until your gear gets better: most likely the game counts your item level lower than AetherDuty does.
                        refused[d.Id] = Inventory.EquippedItemLevel();
                        RunLog.Add($"{ex.Message}. Your item level is {refused[d.Id]} by AetherDuty's count and {d.Name} needs {d.ItemLevel}. Trying a lower dungeon until your gear gets better", LogKind.Warning);
                        steppedDown = true;
                        continue;
                    }
                    partyless.Clear();
                    await Done(ct);
                }
                catch (LoggedOut ex) { await AfterLogout(ex.Message, ct); back = true; }
            }
            await ToWaitingPlace(ct);
            if (!StopAfterRun) await Commands(cfg.CommandsAtEnd, ct);
            finished = true;
        }
        catch (OperationCanceledException) { }
        catch (RunStopped ex) { end = ex.Message; failed = true; }
        catch (LoggedOut ex) { end = ex.Message; failed = true; }
        catch (Exception ex)
        {
            RunLog.Add(ex, "Run failed");
            end = "Something went wrong: " + ex.Message;
            failed = true;
        }
        finally
        {
            meter = null;                                                // stopped on the way out
            Connection.Stop();                                           // logging out at the end is on purpose
            Close(preset, end, failed);
            protection.Rest();
            if (cfg.SoundAtEnd && (finished || failed)) Sounds.Play(cfg.SoundFile);
        }
        // Not when you pressed Stop or Finish run, not when something went wrong, and not when another plugin asked: it may have more to do.
        if (finished && !StopAfterRun && !asked) await Leave(cfg.AtEnd);
    }

    /// <summary>Carries on in the duty you're standing in, from where you are.</summary>
    private async Task CarryOn((DutyInfo Duty, EntryMode Mode) here, CancellationToken ct)
    {
        Current = here.Duty;
        KeepLog();
        protection.Add(here.Duty.Id);
        if (await Once(here.Duty, catalog.RouteFor(here.Duty) ?? throw new RunStopped("There's no route for this duty"), here.Mode, true, ct)) await Done(ct);
    }

    /// <summary>The game logged out in the middle of the runs. Logs back in, or ends the runs with why it couldn't.</summary>
    private async Task AfterLogout(string lost, CancellationToken ct)
    {
        Keep(lost);
        var problem = Connection.Problem(cfg);
        if (cfg.NotifyRetry) Notify.Send(cfg, problem == null ? $"{lost}. Logging back in." : $"{lost}, and {problem}. The runs stopped.");
        await Connection.LogBackIn(cfg, lost, s => Status = s, ct);
    }

    private async Task ToWaitingPlace(CancellationToken ct)
    {
        if (cfg.WaitAt == WaitPlace.Nowhere || noPlace || GameUi.InDuty || Travel.At(cfg.WaitAt)) return;
        await Wait.Must(() => GameUi.Ready && !GameUi.InCombat, 60_000, "Your character is busy", ct);
        Status = "Going to where you wait";
        try { await Travel.To(cfg.WaitAt, ct); }
        catch (RunStopped ex)
        {
            noPlace = true;
            RunLog.Add(ex.Message + ". Staying put until the next Start", LogKind.Warning);
        }
    }

    private async Task Done(CancellationToken ct)
    {
        RunsDone++;
        entryRuns++;
        await Tidy(ct);
    }

    private async Task Leave(AtEnd how)
    {
        if (how == AtEnd.Nothing) return;
        await Wait.For(() => GameUi.Ready, 10_000, CancellationToken.None);
        // Started again in the meantime, or a window is open that isn't ours to answer.
        if (Running || GameUi.IsReady("SelectYesno")) return;
        switch (how)
        {
            case AtEnd.MultiMode:
                RunLog.Add(Ipc.SetMultiMode(true) ? "AutoRetainer's multi mode is on" : "AutoRetainer didn't start its multi mode");
                return;
            case AtEnd.NightMode:
                RunLog.Add("Switching on AutoRetainer's night mode");
                Chat.ExecuteCommand("/ays night e");
                return;
            case AtEnd.ShutDown:
                if (Dalamud.Utility.Util.IsWine()) break;
                if (!await Countdown()) return;
                // Once the game is gone nothing here runs any more, so Windows gets the request with a delay.
                PowerOff();
                break;
        }
        Chat.ExecuteCommand(how == AtEnd.LogOut ? "/logout" : "/shutdown");
        await Wait.For(() => GameUi.YesNo(true), 5000, CancellationToken.None);
    }

    /// <summary>A minute to change your mind. Stop calls it off, and it shows up as something that's running.</summary>
    private async Task<bool> Countdown()
    {
        cts = new CancellationTokenSource();
        var ct = cts.Token;
        Testing = true;
        Doing = "Shutting down the PC";
        RunLog.Add("The PC shuts down in a minute");
        Services.Chat.Print("[AetherDuty] Your PC shuts down in a minute. Press Stop or type /aed stop to keep it on");
        try
        {
            for (int left = 60; left > 0; left--)
            {
                status = $"The PC shuts down in {left} seconds";
                await Wait.Ms(1000, ct);
            }
            return true;
        }
        catch (OperationCanceledException)
        {
            Finish("The PC stays on", failed: false);
            return false;
        }
        finally
        {
            Pause.Set(false);
            cts.Dispose();
            cts = null;
            Testing = false;
            Doing = "";
        }
    }

    /// <summary>Not forced: a program with unsaved work can still hold it up.</summary>
    private static void PowerOff()
    {
        try
        {
            Process.Start(new ProcessStartInfo(System.IO.Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"), "-NoProfile -Command \"Start-Sleep 30; shutdown.exe /s /t 0\"") { CreateNoWindow = true, UseShellExecute = false })?.Dispose();
        }
        catch (Exception ex) { RunLog.Add(ex, "Shutting down the PC failed"); }
    }

    private static async Task Commands(string commands, CancellationToken ct)
    {
        foreach (var c in commands.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            // Anything that isn't a command would be said out loud in chat.
            if (!c.StartsWith('/')) { RunLog.Add($"Skipped \"{c.Split(' ')[0]}\": commands start with a slash", LogKind.Warning); continue; }
            RunLog.Add("Command: " + Privacy.Command(c));
            if (!Services.Commands.ProcessCommand(c)) Chat.ExecuteCommand(c);
            await Wait.Ms(500, ct);
        }
    }

    /// <returns>False when the run ended early and is worth another try. You're outside again then.</returns>
    private async Task<bool> Once(DutyInfo d, RouteOption route, EntryMode mode, bool inside, CancellationToken ct)
    {
        RouteProgress = 0;
        dutyComplete = false;
        runBegan = DateTime.Now;
        if (inside) Status = $"Carrying on in {d.Name}";
        else
        {
            Status = $"Entering {d.Name}";
            await Wait.Must(() => GameUi.Ready && !GameUi.InCombat, 60_000, "Your character is busy", ct);
            await Entrance.Enter(d, mode, cfg, s => Status = s, ct);
        }

        long began = Pause.Now;
        var expBefore = Experience.Now();
        meter = new ExpMeter();
        var runner = Walker(route, mode);
        string result = "Stopped";
        RunRecord? record = null;
        bool lost = false;                                               // the game logged out: not the route's fault
        TimeSpan Took() => TimeSpan.FromMilliseconds(Pause.Now - began);
        try
        {
            await runner.Run(inside, ct);
            result = "";
            await Wait.Ms(1000, ct);
        }
        catch (RunStopped ex) when (failures < cfg.RetryRuns)
        {
            result = ex.Message;
            failures++;
            RunLog.Add($"{ex.Message}. Trying {d.Name} again ({failures} of {cfg.RetryRuns})", LogKind.Warning);
            Report.Capture(Current, Runner);
            Keep(ex.Message);
            EndOf($"Left and started over ({failures} of {cfg.RetryRuns})");
            if (cfg.NotifyRetry) Notify.Send(cfg, $"{d.Name}: {ex.Message}. Leaving and starting it over ({failures} of {cfg.RetryRuns}). The log of this run is saved under History.");
        }
        catch (RunStopped ex) { result = ex.Message; throw; }
        catch (LoggedOut ex) { result = ex.Message; lost = true; throw; }
        finally
        {
            long earned = Experience.Gained(expBefore, Experience.Now(), Experience.ToNext);
            var bonuses = meter?.Bonuses(earned);
            // The EXP for finishing can come later than this, so a finished run is counted again once you're outside.
            if (result.Length > 0) { LogExp(d, earned, bonuses); meter = null; }
            if (runner.Deaths > 0) RunLogs.Trouble($"Died {runner.Deaths} time{(runner.Deaths == 1 ? "" : "s")}");
            RunLogs.Ended(result.Length == 0 ? "Finished" : result);
            History.Add(record = new RunRecord(DateTime.Now, d.Id, Services.PlayerState.ClassJob.ValueNullable?.Abbreviation.ExtractText() ?? "", Services.PlayerState.Level,
                Took().TotalSeconds, runner.Deaths, result)
                { Exp = earned, Whole = !inside && result.Length == 0, Bonuses = bonuses, Skipped = Game.Ipc.SkipsCutscenes });
            deaths += runner.Deaths;
            if (result.Length > 0 && result != "Stopped" && !lost) failedRuns++;      // "Stopped" is you pressing Stop
            if (!ran.Contains(d.Name)) ran.Add(d.Name);
            Trouble.Ran(route.File.FileName);
            foreach (int at in runner.DiedAt) Trouble.Add(TroubleKind.Death, d.Name, route.File.FileName, at, StepName(runner, at));
            if (result.Length > 0 && result != "Stopped" && !lost) Trouble.Add(TroubleKind.Failed, d.Name, route.File.FileName, runner.Index, StepName(runner, runner.Index));
        }
        if (result.Length > 0)
        {
            Status = "Leaving to try again";
            await Entrance.Leave(ct, evenDown: true);
            await Wait.Ms(1500, ct);
            // What it picked up on the way still counts.
            Goals.Tick(force: true);
            return false;
        }
        failures = 0;
        EndOf("Finished anyway");
        if (!inside) RunTimes.Add(Took());                               // only whole runs say how long one takes

        await roller.Finish(s => Status = s, ct);
        Status = "Leaving";
        RouteProgress = 1;
        Goals.Tick(force: true);
        if (cfg.Leave == LeaveMode.AfterWait && cfg.LeaveSeconds > 0)
        {
            Status = $"Leaving in {cfg.LeaveSeconds} seconds";
            await Wait.For(() => !GameUi.InDuty, cfg.LeaveSeconds * 1000, ct);
        }
        else if (cfg.Leave == LeaveMode.Myself)
        {
            Status = "The duty is done. Leave when you're ready";
            if (cfg.SoundAtEnd) Sounds.Play(cfg.SoundFile);
            yourTurn = true;
            try { while (GameUi.InDuty) await Wait.Ms(500, ct); }
            finally { yourTurn = false; }
        }
        await Entrance.Leave(ct);
        await Wait.Ms(1500, ct);
        await Wait.For(() => GameUi.Ready, 30_000, ct);
        CountAgain(d, expBefore, record);
        Goals.Tick(force: true);
        return true;
    }

    /// <summary>What's done before a run, in your order.</summary>
    private async Task Prepare(CancellationToken ct)
    {
        Action<string> say = s => Status = s;
        foreach (var step in Order.Before(cfg))
        {
            Goals.Tick(force: true);
            receiving = step is BeforeRun.Shop or BeforeRun.Retainers or BeforeRun.Sell;
            try
            {
                switch (step)
                {
                    case BeforeRun.Commands: if (RunsDone > 0) await Commands(cfg.CommandsBetween, ct); break;
                    case BeforeRun.Shop: await Shopping.Run(cfg, RunsDone, protection, say, ct); break;
                    case BeforeRun.Sell: await Selling.Run(cfg, RunsDone, say, ct); break;
                    case BeforeRun.Retainers: await Retainers.Run(cfg, say, ct); break;
                    case BeforeRun.Characters: await OtherCharacters.Run(cfg, say, ct); break;
                    case BeforeRun.Gear: if (cfg.EquipBest) await Upkeep.Equip(cfg, say, ct); break;
                    case BeforeRun.Repair: await Upkeep.RepairIfWorn(cfg, say, ct); break;
                    case BeforeRun.Materia: await Upkeep.ExtractIfReady(cfg, say, ct); break;
                }
                // Materia comes from the runs. What's bought or handed over by a retainer doesn't.
                Goals.Tick(force: true, counting: step is BeforeRun.Gear or BeforeRun.Repair or BeforeRun.Materia);
            }
            finally { receiving = false; }
        }
    }

    /// <summary>What's done after a run, in your order.</summary>
    private async Task Tidy(CancellationToken ct)
    {
        Action<string> say = s => Status = s;
        Travel.Tickets = cfg.UseTickets;
        Travel.OtherInn = cfg.OtherInnWhenStuck;
        Travel.FreeInn = cfg.FreeInnWhenStuck;
        bool dressed = false;
        // An upgrade is safe once it's worn, so that comes before gear goes anywhere.
        async Task Dress()
        {
            if (cfg.EquipBest && !dressed) await Upkeep.Equip(cfg, say, ct);
            dressed = true;
        }
        foreach (var step in Order.After(cfg))
        {
            switch (step)
            {
                case AfterRun.Learn: await Belongings.Learn(cfg, protection, say, ct); break;
                case AfterRun.Open:
                    if (await Belongings.Open(cfg, protection, say, ct) > 0) dressed = false;
                    break;
                case AfterRun.Store when cfg.StoreArmoire || cfg.StoreDresser:
                    await Dress();
                    await Storage.Run(cfg, protection, say, ct);
                    break;
                case AfterRun.Desynth when cfg.Desynth:
                    await Dress();
                    Desynthesized += await Cleanup.Desynth.Run(cfg, protection, say, ct);
                    break;
                case AfterRun.Discard when cfg.Discard:
                    await Dress();
                    if (await Belongings.Discard(cfg, protection, say, ct) is > 0 and var gone) RunLog.Add($"Discarded {gone} stack{(gone == 1 ? "" : "s")}");
                    break;
                case AfterRun.Cards: await Cards.Run(cfg, protection, say, ct); break;
                case AfterRun.TurnIn when cfg.TurnIn && (cfg.TurnInEveryRun || Inventory.FreeSlots() < cfg.TurnInBelowSlots):
                    await Dress();
                    // What it didn't take is remembered, so it doesn't go back and forth for that.
                    if (TurnIn.Worthwhile(cfg, protection)) TurnedIn += await TurnIn.Run(cfg, protection, say, ct);
                    break;
                case AfterRun.Seals when Seals.Due(cfg): await Seals.Run(cfg, protection, say, ct); break;
            }
        }
    }

    private void Finish(string message, bool failed)
    {
        status = message;
        Failed = failed;
        EndFix = failed ? endFix ?? Problem.ForEnd(message) : null;
        endFix = null;
        RunLog.Add("Ended: " + message, failed ? LogKind.Error : LogKind.Info);
        if (failed) Services.Chat.PrintError($"[AetherDuty] {message}. If that looks wrong, type /aed report");
        else Services.Chat.Print("[AetherDuty] " + message);
    }
}
