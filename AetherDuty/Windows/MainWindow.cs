using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using AetherDuty.Duty;
using AetherDuty.Game;
using AetherDuty.Loot;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Utility.Raii;

namespace AetherDuty.Windows;

public sealed class MainWindow : AppWindow
{
    private enum Page { Run, Duties, Routes, Loot, Goals, Cleanup, History, Log, Settings, Report }

    private static readonly string[] Expansions = ["A Realm Reborn", "Heavensward", "Stormblood", "Shadowbringers", "Endwalker", "Dawntrail"];

    private readonly Configuration cfg;
    private readonly Catalog catalog;
    private readonly LootTables loot;
    private readonly Session session;
    private readonly RoutesPage routes;
    private readonly RouteUpdates updates;
    private readonly RouteRecorder recorder;
    private readonly ReportPage report;
    private Page page = Page.Run, shownPage = Page.Run;
    private string historySearch = "";
    private bool historyTrouble;
    private string dutySearch = "", lootSearch = "";
    private readonly SettingsForm form = new();
    private readonly Lists lists;
    private bool onlyMine = true;
    private List<Problem> problems = [], advice = [];
    private readonly Insights insights;
    private long nextCheck;
    private bool lazyLoot;
    /// <summary>Something to say that came back from another thread.</summary>
    private volatile string? notice;

    public MainWindow(Configuration cfg, Catalog catalog, LootTables loot, Session session, RoutesPage routes, RouteUpdates updates, RouteRecorder recorder, ReportPage report)
        : base("AetherDuty", "AetherDutyMain", new Vector2(980, 680), new Vector2(760, 440)) =>
        (this.cfg, this.catalog, this.loot, this.session, this.routes, this.updates, this.recorder, this.report, lists, insights) = (cfg, catalog, loot, session, routes, updates, recorder, report, new Lists(cfg), new Insights(cfg, catalog, loot, session));

    public void OpenReport()
    {
        SetMinimized(false);
        IsOpen = true;
        page = Page.Report;
    }

    // ================================================================== frame

    protected override object PageKey => page;
    protected override float? Progress => session.Running ? session.RouteProgress : null;

    // Only a run that went wrong: recording a route has a red status line too, and that isn't a failure.
    protected override bool Failed => session.Failed && !session.Running && !recorder.On;

    protected override void Tick()
    {
        if (notice is { } say) { notice = null; Toasts.Show(say); }
        if (Environment.TickCount64 <= nextCheck) return;
        nextCheck = Environment.TickCount64 + 1000;
        catalog.CheckCharacter();
        problems = session.Checks();
        advice = session.Running ? [] : session.Advice();
        insights.Tick();
        lazyLoot = Services.PluginInterface.InstalledPlugins.Any(p => p.InternalName == "LazyLoot" && p.IsLoaded);
    }

    protected override (string Text, Vector4 Color) Status
    {
        get
        {
            if (session.Running) return Overlay.Line(session);
            if (recorder.On) return ($"{recorder.Status}, {recorder.Added} steps", Theme.Red);
            if (session.Failed) return (session.Status, Theme.Red);
            // Before the first run, say what's still needed rather than "Ready".
            return problems.Count > 0 ? ("To start: " + problems[0].Text, Theme.Amber) : (session.Status, Theme.TextMuted);
        }
    }

    /// <summary>What the "find anything" box can do here besides opening pages and settings.</summary>
    protected override void Commands(CommandList list)
    {
        if (recorder.On) return;
        if (session.Running) list.Add("Stop", FontAwesomeIcon.Stop, session.Stop, keywords: "end cancel run");
        else list.Add("Start", FontAwesomeIcon.Play, session.Start, keywords: "run begin go duty", enabled: problems.Count == 0);
    }

    protected override void DrawActions()
    {
        // Only there when food or a potion is running out. First, so it never moves the buttons after it.
        if (!recorder.On && Cleanup.Upkeep.Low(cfg) is { Count: > 0 } low)
        {
            // In a narrow window the status line needs the room more.
            bool narrow = ImGui.GetWindowWidth() < Theme.Px(900);
            if (Widgets.HeaderNotice("##supplies", FontAwesomeIcon.Flask, narrow ? "" : Widgets.Fit(Cleanup.Upkeep.LowText(low), Theme.Px(220)), Theme.Amber,
                                     string.Join("\n", low.Select(Cleanup.Upkeep.LowText)) + "\nClick to change what's used, under Between runs."))
            {
                SetMinimized(false);
                page = Page.Cleanup;
            }
            ImGui.SameLine();
        }
        // Always in the same place, and colored when something just went wrong.
        if (Widgets.IconButton("##report", FontAwesomeIcon.Bug, "Report a problem", session.Failed || session.PauseReason.Length > 0 ? Theme.Amber : null, ImGui.GetFrameHeight())) OpenReport();
        ImGui.SameLine();
        if (recorder.On) { RoutesPage.RecordButtons(recorder); return; }
        if (!session.Running)
        {
            if (Widgets.Button("Start", ButtonKind.Primary, Theme.Px(110), enabled: problems.Count == 0, icon: FontAwesomeIcon.Play)) session.Start();
            Widgets.Tip(string.Join("\n", problems.Select(p => p.Text)));
            return;
        }
        Overlay.Buttons(session);
    }

    protected override void DrawLogo(ImDrawListPtr dl, Vector2 c, float r) => Crest.Draw(dl, c, r);

    protected override void DrawNav()
    {
        NavSection("Duty");
        Entry(Page.Run, "Run", FontAwesomeIcon.Play);
        Entry(Page.Duties, "Duties", FontAwesomeIcon.Dungeon, catalog.CanRun);
        Entry(Page.Routes, "Route builder", FontAwesomeIcon.Route, catalog.Own.Count > 0 ? catalog.Own.Count : -1);
        NavSection("Loot");
        Entry(Page.Loot, "Loot table", FontAwesomeIcon.Gem);
        Entry(Page.Goals, "Goals & stopping", FontAwesomeIcon.Bullseye, cfg.Goals.Count + cfg.KeptItems.Count(i => !cfg.Goals.Exists(g => g.ItemId == i)), Theme.Teal);
        NavSection("Setup");
        Entry(Page.Cleanup, "Between runs", FontAwesomeIcon.Recycle);
        Entry(Page.Settings, "Settings", FontAwesomeIcon.Cog);
        NavSection("Activity");
        Entry(Page.History, "History", FontAwesomeIcon.ChartBar);
        Entry(Page.Log, "Log", FontAwesomeIcon.List);
        Entry(Page.Report, "Report a problem", FontAwesomeIcon.Bug);
        NavSection("Support AetherDuty");
        NavLink("Buy Me a Coffee", "https://buymeacoffee.com/seruthei", FontAwesomeIcon.Coffee);
        NavLink("Patreon", "https://www.patreon.com/seruthei", FontAwesomeIcon.Heart);
    }

    private void Entry(Page p, string label, FontAwesomeIcon icon, int count = -1, Vector4? badge = null)
    {
        if (Nav(label, icon, page == p, count, badge)) page = p;
    }

    protected override void DrawPage(float width)
    {
        // Each page starts with an empty search box, not what was typed on another page.
        if (page != shownPage)
        {
            (shownPage, historySearch, historyTrouble) = (page, "", false);
            form.ClearSearch();
        }
        switch (page)
        {
            case Page.Run: DrawRun(width); break;
            case Page.Duties: DrawDuties(width); break;
            case Page.Routes: routes.Draw(width); break;
            case Page.Loot: DrawLoot(width); break;
            case Page.Goals: DrawGoals(width); break;
            case Page.Cleanup: DrawCleanup(width); break;
            case Page.Settings: DrawSettings(width); break;
            case Page.History: DrawHistory(width); break;
            case Page.Log: DrawLog(width); break;
            case Page.Report: report.Draw(width); break;
        }
    }

    // ================================================================== run

    private void DrawRun(float width)
    {
        if (!cfg.SeenSetups && !session.Running) QuickSetups(width, canHide: true);
        using (ImRaii.Disabled(session.Running))
        {
            int mode = (int)cfg.Mode;
            if (Widgets.Segmented("##mode", ref mode, ["One duty", "Playlist", "Leveling"], Math.Min(width, Theme.Px(420)))) Set(() => cfg.Mode = (PlayMode)mode);
        }
        Widgets.Space(2);
        if (cfg.Mode == PlayMode.Playlist) { DrawPlaylist(width); return; }
        if (cfg.Mode == PlayMode.Leveling) { DrawLeveling(width); return; }
        if (catalog.Selected is not { } d)
        {
            if (!catalog.FolderFound)
            {
                if (Widgets.Empty(width, FontAwesomeIcon.FolderOpen, "No routes found", "AetherDuty needs route files to know the way through a duty. Enter the folder they're in under Settings, then press Reload.", "Open settings")) page = Page.Settings;
            }
            else if (Widgets.Empty(width, FontAwesomeIcon.Dungeon, "Pick a duty", "Choose what to run and it will show up here, ready to start.", "Browse duties")) page = Page.Duties;
            return;
        }

        if (Banner(d, width, "Change", !session.Running)) page = Page.Duties;
        Numbers(width, cfg.Runs > 0 ? $"{session.RunsDone} / {cfg.Runs}" : $"{session.RunsDone}");

        using (ImRaii.Disabled(session.Running))
        {
            Widgets.BeginCard(width);
            Widgets.CardTitle("How to run it");
            // Only the ways this duty has.
            int entry = d.Ways.IndexOf(cfg.Entry);
            if (d.Ways.Count > 0 && Widgets.Segmented("##entry", ref entry, d.Ways.Select(Catalog.Label).ToList(), Math.Min(Widgets.CardInnerWidth, Theme.Px(130) * d.Ways.Count))) Set(() => cfg.Entry = d.Ways[entry]);
            WayOptions(d, cfg.Entry);

            bool endless = cfg.Runs == 0;
            if (Widgets.ToggleRow("Keep going until a goal is met or I stop it", ref endless)) Set(() => cfg.Runs = endless ? 0 : 1);
            if (!endless)
            {
                int runs = cfg.Runs;
                if (Widgets.Number("##runs", ref runs, 1, 999)) Set(() => cfg.Runs = runs);
                ImGui.SameLine();
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted(runs == 1 ? "run" : "runs");
            }
            else if (!cfg.Goals.Exists(g => g.Enabled) && !cfg.StopAtLevel && !cfg.StopAtItemLevel && !cfg.StopWithoutRested && !cfg.StopWhenLearned && !cfg.StopWhenStored && cfg.StopSpells.Count == 0)
                Widgets.Colored("No goal is set, so this only ends when you stop it or your bags are full.", Theme.Amber);

            // Only what this duty has for your job.
            var options = Catalog.Options(d, Catalog.OnTank);
            if (catalog.RouteFor(d) is { } current)
            {
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted("Route");
                ImGui.SameLine();
                int route = options.IndexOf(current);
                if (options.Count == 1) Widgets.Colored(current.Label, Theme.TextMuted);
                else if (Widgets.Select("##route", ref route, options.Select(o => o.Label + (o.File.Missing.Count > 0 ? "  (not supported yet)" : "")).ToList(), Math.Min(Theme.Px(420), Widgets.CardInnerWidth - Theme.Px(190))))
                    Set(() => catalog.Choose(d, options[route]));
                if (options.Count > 1) Widgets.Tip("Remembered for this duty, separately for tanks and other jobs.");
                ImGui.SameLine();
                if (Widgets.Button(current.File.Own ? "Edit" : "Edit a copy", ButtonKind.Ghost, small: true, icon: FontAwesomeIcon.Pen, enabled: !recorder.On)) { routes.Edit(d, current); page = Page.Routes; }
                Widgets.Tip("Opens it in the route builder.");
            }
            Coffers();
            Widgets.EndCard();
        }
        GoalCard(width);
    }

    /// <summary>What the chosen way in needs you to know or decide.</summary>
    private void WayOptions(DutyInfo d, EntryMode way)
    {
        switch (way)
        {
            case EntryMode.Trust: TrustOptions(); break;
            case EntryMode.Squadron:
                Widgets.Muted($"Costs {d.SquadronSeals:N0} company seals each run.");
                bool lowest = cfg.SquadronLowest;
                if (Widgets.ToggleRow("Take the members with the lowest level", ref lowest)) Set(() => cfg.SquadronLowest = lowest);
                Widgets.Tip("Off: whoever you last selected in the game comes along.");
                break;
            case EntryMode.Unsynced:
                Widgets.Muted(Party.Size > 1 ? $"Goes in with your party of {Party.Size}, without level sync." : "Goes in alone, without level sync.");
                break;
            case EntryMode.Variant:
                Widgets.Muted(Party.Size > 1 ? $"Goes in with your party of {Party.Size}." : "Goes in alone. The route decides which ending you get.");
                if (d.Territory == PathRules.MerchantsTale) VariantOptions();
                break;
            case EntryMode.Crucible:
                CrucibleOptions(d);
                break;
            case EntryMode.Novice:
                Widgets.Muted("A short exercise for one player. Use a playlist to do all of them in a row.");
                break;
            case EntryMode.DutyFinder:
                if (Party.Size < d.Players) Widgets.Colored("Other players will fill your party. They rely on you to do mechanics and may notice automated play.", Theme.Amber, wrap: true);
                if (!Party.Leading) Widgets.Muted("Your party leader registers; AetherDuty accepts when the duty is ready.");
                int minutes = cfg.QueueMinutes;
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted("Give up after waiting");
                ImGui.SameLine();
                if (Widgets.Number("##queue", ref minutes, 5, 240, 5)) Set(() => cfg.QueueMinutes = minutes);
                ImGui.SameLine();
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted("minutes");
                break;
        }
    }

    private void CrucibleOptions(DutyInfo d)
    {
        float wide = Math.Min(Theme.Px(460), Widgets.CardInnerWidth - Theme.Px(80));
        int degree = cfg.CrucibleDegree + 1;
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("Degree");
        ImGui.SameLine(Theme.Px(80));
        if (Widgets.Segmented("##degree", ref degree, ["As set", "Standard", "First", "Second", "Third"], wide)) Set(() => cfg.CrucibleDegree = degree - 1);
        int team = (int)cfg.CrucibleTeam;
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("Team");
        ImGui.SameLine(Theme.Px(80));
        if (Widgets.Segmented("##familiars", ref team, ["As set", "Fill up", "My picks", "Level up"], wide)) Set(() => cfg.CrucibleTeam = (CrucibleTeam)team);
        if (cfg.CrucibleTeam == CrucibleTeam.Fill) Widgets.Faint("Keeps your team and adds others you've caught until it's full.");
        if (cfg.CrucibleTeam == CrucibleTeam.Lowest)
        {
            Widgets.Colored("This changes the team saved in the game before every run, so that your lowest ranks come along. Reading all ranks takes a while the first time.", Theme.Amber, wrap: true);
            int strong = cfg.CrucibleStrong, empty = cfg.CrucibleEmpty;
            if (Widgets.Number("##strong", ref strong, 0, 6)) Set(() => cfg.CrucibleStrong = strong);
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted("of the strongest come too");
            Widgets.Tip("They win the fights. With 0, only the lowest ranks go.");
            if (Widgets.Number("##empty", ref empty, 0, 12)) Set(() => cfg.CrucibleEmpty = empty);
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted("places stay empty");
            Widgets.Tip("For a smaller team. At least three always go.");
        }
        if (cfg.CrucibleTeam == CrucibleTeam.Picks)
        {
            Widgets.Colored("This changes the team saved in the game: everyone you haven't picked is taken out.", Theme.Amber, wrap: true);
            float right = ImGui.GetCursorScreenPos().X + Widgets.CardInnerWidth, gap = Theme.Px(6), end = 0;
            foreach (var (number, name) in Crucible.Everyone)
            {
                float w = ImGui.CalcTextSize(name).X + Theme.Px(26);
                if (end > 0 && end + gap + w <= right) ImGui.SameLine(0, gap);
                bool on = cfg.CrucibleFamiliars.Contains(number);
                if (Widgets.Button($"{name}##familiar{number}", on ? ButtonKind.Good : ButtonKind.Secondary, w)) Set(() => { if (!cfg.CrucibleFamiliars.Remove(number)) cfg.CrucibleFamiliars.Add(number); });
                end = ImGui.GetItemRectMax().X;
            }
            Widgets.Faint($"{cfg.CrucibleFamiliars.Count} picked; this board takes {Crucible.TeamSize(d.Id)}. Ones you haven't caught are skipped.");
        }
        bool shop = cfg.CrucibleShop, use = cfg.CrucibleItems;
        if (Widgets.ToggleRow("Buy things in the board's shops", ref shop)) Set(() => cfg.CrucibleShop = shop);
        Widgets.Tip("With the tokens from the board, never gil. What's on your list first, then a potion, the best gear, more potions and feed.");
        if (Widgets.ToggleRow("Use items", ref use)) Set(() => cfg.CrucibleItems = use);
        Widgets.Tip("Potions when you're low, a Blessed Horn when a familiar is down, and the rest in fights that are long or have many enemies.");
        Widgets.Muted((CrucibleTiers.Of(cfg).ForFights ? "Your best familiars fight, as listed below." : "Your picks for a fight are kept, and filled up with your strongest familiars.") + " A suspended board is never erased.");
        if (Widgets.Fold("Gear and items I want", false, Summary((cfg.CrucibleWanted.Count, "wanted"), (cfg.CrucibleUnwanted.Count, "never"))) && lists.Items()) Set(() => { });
        if (Widgets.Fold("My best familiars", false, Summary((cfg.CrucibleOrder.Count, "listed"), (cfg.CrucibleBench.Count, "last resort"), (cfg.CrucibleHome.Count, "staying home"))) && lists.Familiars()) Set(() => { });
    }

    private static string Summary(params (int Count, string What)[] parts) => string.Join(", ", parts.Where(p => p.Count > 0).Select(p => $"{p.Count} {p.What}")) is { Length: > 0 } s ? s : "AetherDuty chooses";

    private void VariantOptions()
    {
        var all = PathRules.VariantPaths;
        int at = Math.Max(0, Array.FindIndex(all, v => v.Path == cfg.VariantPath));
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("Way through The Merchant's Tale");
        ImGui.SameLine();
        if (Widgets.Select("##way", ref at, all.Select(v => $"{v.Path}, ends at {v.Boss}").ToList(), Theme.Px(260))) Set(() => cfg.VariantPath = all[at].Path);
        if (cfg.VariantPath == 13) Widgets.Muted("This way bows and says \"I am returned!\" out loud, which the dungeon asks for.");
    }

    /// <summary>Every exercise your job can do, in order.</summary>
    private void AddExercises()
    {
        var all = catalog.Duties.Where(d => d.Exercise != 0 && catalog.FitOf(d).Ok).OrderBy(d => d.Exercise).ToList();
        Set(() => cfg.Playlist.AddRange(all.Select(d => new PlaylistEntry { Duty = d.Id, Entry = EntryMode.Novice })));
        Toasts.Show(all.Count == 0 ? "Your job can't do any exercises right now" : $"Added {all.Count} exercises");
    }

    private void TrustOptions()
    {
        int who = cfg.TrustLowest ? 0 : 1;
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("Trust party");
        ImGui.SameLine();
        if (Widgets.Segmented("##trust", ref who, ["Lowest level first", "My picks first"], Theme.Px(300))) Set(() => cfg.TrustLowest = who == 0);
        if (cfg.TrustLowest) return;
        float right = ImGui.GetCursorScreenPos().X + Widgets.CardInnerWidth, gap = Theme.Px(6), end = 0;
        foreach (var (id, name) in Trust.Everyone)
        {
            float w = ImGui.CalcTextSize(name).X + Theme.Px(26);
            if (end > 0 && end + gap + w <= right) ImGui.SameLine(0, gap);
            bool on = cfg.TrustMembers.Contains(id);
            if (Widgets.Button($"{name}##trust{id}", on ? ButtonKind.Good : ButtonKind.Secondary, w)) Set(() => { if (!cfg.TrustMembers.Remove(id)) cfg.TrustMembers.Add(id); });
            end = ImGui.GetItemRectMax().X;
        }
        Widgets.Faint("Others fill in when someone you picked can't come or doesn't fit your role.");
    }

    private void Coffers()
    {
        int coffers = !cfg.LootCoffers ? 2 : cfg.BossCoffersOnly ? 1 : 0;
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("Treasure coffers");
        ImGui.SameLine();
        if (Widgets.Segmented("##coffers", ref coffers, ["All", "Only from bosses", "None"], Math.Min(Theme.Px(400), Widgets.CardInnerWidth - Theme.Px(130))))
            Set(() => (cfg.LootCoffers, cfg.BossCoffersOnly) = (coffers != 2, coffers == 1));
        int roll = (int)cfg.Roll;
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("Roll on loot");
        ImGui.SameLine();
        if (Widgets.Segmented("##roll", ref roll, ["I'll roll", "Need", "Greed", "Pass"], Math.Min(Theme.Px(400), Widgets.CardInnerWidth - Theme.Px(130)))) Set(() => cfg.Roll = (RollMode)roll);
        Widgets.Tip("Need becomes greed when your job can't need it. Items you keep or have a goal for always get the best roll, and so do cards, minions and so on you don't have yet.\nLoot limited to once a week is left to you unless you keep it.");
    }

    /// <summary>The duty's picture with its name on it. True when its button is clicked.</summary>
    private static bool Banner(DutyInfo d, float width, string? button = null, bool enabled = true)
    {
        bool clicked = false;
        var dl = ImGui.GetWindowDrawList();
        var p = ImGui.GetCursorScreenPos();
        var size = new Vector2(width, Theme.Px(120));
        dl.AddRectFilled(p, p + size, Theme.U32(Theme.Card), Theme.Rounding);
        if (d.Image != 0 && Services.Textures.GetFromGameIcon(new GameIconLookup(d.Image)).GetWrapOrDefault() is { } img)
        {
            // Crop to the banner's shape rather than squashing the picture.
            float shown = Math.Min(1, img.Width / size.X * size.Y / img.Height);
            dl.AddImageRounded(img.Handle, p, p + size, new Vector2(0, (1 - shown) / 2), new Vector2(1, (1 + shown) / 2), Theme.U32(new Vector4(1, 1, 1, 0.45f)), Theme.Rounding);
        }
        dl.AddRect(p, p + size, Theme.U32(Theme.Border), Theme.Rounding);
        ImGui.SetCursorScreenPos(p + Theme.Px(18, 50));
        Widgets.Heading(d.Name, 1.6f, Theme.Text);
        ImGui.SetCursorScreenPos(p + Theme.Px(18, 88));
        Widgets.Pill($"Level {d.Level}", Theme.Text);
        if (d.ItemLevel > 0 && Services.PlayerState.IsLoaded)
        {
            int mine = Inventory.EquippedItemLevel();
            ImGui.SameLine();
            Widgets.Pill($"Item level {mine} of {d.ItemLevel}", mine >= d.ItemLevel ? Theme.Good : Theme.Amber);
            if (ImGui.IsItemHovered())
                Widgets.Tooltip($"Yours is {mine}, counted from the gear you're wearing; {d.Name} needs {d.ItemLevel}. If yours isn't what your character screen says, please report it.\n\n" + string.Join("\n", Inventory.EquippedLevels()));
        }
        if (d.DutySupport) { ImGui.SameLine(); Widgets.Pill("Duty Support", Theme.Teal); }
        if (d.Trust) { ImGui.SameLine(); Widgets.Pill("Trust", Theme.Blue); }
        if (d.Players > 4) { ImGui.SameLine(); Widgets.Pill($"{d.Players} players", Theme.Amber); }
        if (d.Exp > 0 && d.Kind == DutyKind.Dungeon) { ImGui.SameLine(); Widgets.Pill($"{Experience.Short(d.Exp)} EXP", Theme.Accent); }
        if (button != null)
        {
            ImGui.SetCursorScreenPos(p + new Vector2(width - Theme.Px(110), Theme.Px(14)));
            clicked = Widgets.Button(button, ButtonKind.Secondary, Theme.Px(92), enabled: enabled);
        }
        ImGui.SetCursorScreenPos(p);
        ImGui.Dummy(size + new Vector2(0, Theme.Px(4)));
        return clicked;
    }

    private void Numbers(float width, string runs)
    {
        if (session.Paused && session.PauseReason.Length > 0)
        {
            if (Widgets.Callout(width, Theme.Amber, "Paused: " + session.PauseReason, "Fix it by hand in the game, then carry on from where you are.", "Resume")) session.Resume();
        }
        // Back at the PC while it's still going.
        if (session.Running && !session.Testing) Insights.Troubled(width, "Runs that had trouble since Start", session.Incidents.Since(session.StartedAt), 3);
        if (!session.Running)
        {
            if (session.Last is { Hidden: false } last && DateTime.Now - last.Ended < TimeSpan.FromDays(1)) insights.Summary(width, canHide: true);
            if (problems.Count > 0) Apply(Insights.List(width, Theme.Amber, "Before you can start", problems));
            // The runs ended badly, and nothing above says why.
            else if (session.Failed && session.EndFix is { } fix)
            {
                if (Widgets.Callout(width, Theme.Red, "The runs ended early", session.Status, fix.Label)) Apply(fix);
            }
            else if (GameUi.InDuty) Widgets.Callout(width, Theme.Blue, "You're in a duty", "If it's the one picked here, Start carries on from where you're standing.");
            if (problems.Count == 0 && advice.Count > 0) Apply(Insights.List(width, Theme.Blue, "Worth a look before you walk away", advice, FontAwesomeIcon.InfoCircle));
        }
        float gap = Theme.Gap, tile = (width - gap * 3) / 4;
        Widgets.StatTile("Runs done", runs, Theme.Text, tile);
        ImGui.SameLine(0, gap);
        Widgets.StatTile("Average run", session.RunTimes.Count == 0 ? "-" : TimeSpan.FromSeconds(session.RunTimes.Average(t => t.TotalSeconds)).ToString(@"m\:ss"), Theme.Blue, tile);
        if (ImGui.IsItemHovered() && insights.TimeLeft is { } left) Widgets.Tooltip(left);
        ImGui.SameLine(0, gap);
        Widgets.StatTile("Desynthesized", $"{session.Desynthesized}", Theme.Accent, tile);
        ImGui.SameLine(0, gap);
        Widgets.StatTile("Turned in", $"{session.TurnedIn}", Theme.Good, tile);
        if (insights.TimeLeft is { } time) Widgets.Faint(time + ".");
        Widgets.Space(2);
    }

    /// <summary>Does what a problem's button offers.</summary>
    private void Apply(Fix? fix)
    {
        if (fix == null) return;
        if (fix.Change != null) Set(() => fix.Change(cfg));
        if (fix.Page != null && Enum.TryParse<Page>(fix.Page, out var to)) page = to;
        if (fix.Plugin != null) Services.PluginInterface.OpenPluginInstallerTo(Dalamud.Interface.PluginInstallerOpenKind.AllPlugins, fix.Plugin);
    }

    /// <summary>Sets everything up to run a duty until you have one of an item. Starting is left to you.</summary>
    private void Farm(DutyInfo d, LootItem item)
    {
        Set(() =>
        {
            (cfg.Mode, cfg.SelectedDuty, cfg.Entry, cfg.Runs) = (PlayMode.OneDuty, d.Id, catalog.WayFor(d), 0);
            if (cfg.Goals.Find(g => g.ItemId == item.Id) is { } goal) goal.Enabled = true;
            else cfg.Goals.Add(new LootGoal { ItemId = item.Id });
        });
        page = Page.Run;
        Toasts.Show($"{d.Name}, until you have {item.Name}. Press Start when you're ready");
    }

    private void DrawPlaylist(float width)
    {
        if (cfg.Playlist.Count == 0)
        {
            if (Widgets.Empty(width, FontAwesomeIcon.ListOl, "The playlist is empty", "Click duties in the list to add them. They run from top to bottom, each as often as you like.", "Browse duties")) page = Page.Duties;
            TailsCard(width);
            return;
        }
        Numbers(width, $"{session.RunsDone}");
        Widgets.BeginCard(width);
        Widgets.CardTitle("Playlist", icon: FontAwesomeIcon.ListOl);
        using (ImRaii.Disabled(session.Running))
        {
            System.Action? change = null;
            for (int i = 0; i < cfg.Playlist.Count; i++)
            {
                using var _ = ImRaii.PushId(i);
                int at = i;
                var e = cfg.Playlist[i];
                var d = catalog.Find(e.Duty);
                float h = ImGui.GetFrameHeight(), right = Widgets.CardInnerRight;
                var p = ImGui.GetCursorScreenPos();
                ImGui.SetCursorScreenPos(p + new Vector2(0, (h - ImGui.GetTextLineHeight()) / 2));
                Widgets.Colored(Widgets.Fit(d == null ? "No route any more" : $"{d.Level}  {d.Name}", right - p.X - Theme.Px(410)), session.CurrentEntry == i ? Theme.Blue : d == null ? Theme.Red : Theme.Text);
                ImGui.SetCursorScreenPos(new Vector2(right - Theme.Px(400), p.Y));
                int entry = d?.Ways.IndexOf(e.Entry) ?? -1;
                if (d is { Ways.Count: > 0 } && Widgets.Select("##entry", ref entry, d.Ways.Select(Catalog.Label).ToList(), Theme.Px(170))) change = () => e.Entry = d.Ways[entry];
                ImGui.SetCursorScreenPos(new Vector2(right - Theme.Px(222), p.Y));
                int runs = e.Runs;
                if (Widgets.Number("##runs", ref runs, 1, 999, width: Theme.Px(112))) change = () => e.Runs = runs;
                Widgets.Tip("How many runs");
                float step = Theme.Px(32), x = right - step * 3;
                ImGui.SetCursorScreenPos(new Vector2(x, p.Y));
                if (Widgets.IconButton("##up", FontAwesomeIcon.ArrowUp, "Move up") && at > 0) change = () => (cfg.Playlist[at - 1], cfg.Playlist[at]) = (cfg.Playlist[at], cfg.Playlist[at - 1]);
                ImGui.SetCursorScreenPos(new Vector2(x + step, p.Y));
                if (Widgets.IconButton("##down", FontAwesomeIcon.ArrowDown, "Move down") && at < cfg.Playlist.Count - 1) change = () => (cfg.Playlist[at + 1], cfg.Playlist[at]) = (cfg.Playlist[at], cfg.Playlist[at + 1]);
                ImGui.SetCursorScreenPos(new Vector2(x + step * 2, p.Y));
                if (Widgets.IconButton("##remove", FontAwesomeIcon.Times, "Remove")) change = () => cfg.Playlist.RemoveAt(at);
                ImGui.SetCursorScreenPos(p);
                ImGui.Dummy(new Vector2(1, h));
            }
            if (change != null) Set(change);
            if (Widgets.Button("Add duties", icon: FontAwesomeIcon.Plus)) page = Page.Duties;
            ImGui.SameLine();
            if (Widgets.Button("Add Hall of the Novice", ButtonKind.Ghost, icon: FontAwesomeIcon.GraduationCap)) AddExercises();
            Widgets.Tip("Adds every exercise for your current job.");
            if (cfg.Playlist.Exists(e => e.Entry == EntryMode.Variant && catalog.Find(e.Duty)?.Territory == PathRules.MerchantsTale)) VariantOptions();
            bool repeat = cfg.RepeatPlaylist;
            if (Widgets.ToggleRow("Start over at the end, until a goal is met or I stop it", ref repeat)) Set(() => cfg.RepeatPlaylist = repeat);
            if (cfg.Playlist.Exists(e => e.Entry == EntryMode.Trust)) TrustOptions();
            if (cfg.Playlist.Exists(e => e.Entry == EntryMode.DutyFinder)) Widgets.Colored("Duty Finder entries can put you with other players.", Theme.Amber, wrap: true);
            Coffers();
        }
        Widgets.EndCard();
        TailsCard(width);
        GoalCard(width);
    }

    private List<TailsTask> tails = [];
    private long nextTails;

    /// <summary>Khloe's journal: what's still open, and a button that puts it on the playlist.</summary>
    private void TailsCard(float width)
    {
        if (!Services.PlayerState.IsLoaded) return;
        if (Environment.TickCount64 > nextTails) (tails, nextTails) = (WondrousTails.Tasks(catalog, cfg.TailsUnsynced), Environment.TickCount64 + 2000);
        Widgets.BeginCard(width);
        if (tails.Count == 0)
        {
            Widgets.CardTitle("Wondrous Tails", icon: FontAwesomeIcon.BookOpen);
            Widgets.Muted("You have no journal for this week. Get one from Khloe in Idyllshire, and its duties show up here.");
            Widgets.EndCard();
            return;
        }
        int stickers = WondrousTails.Stickers, waiting = tails.Count(t => t.Done);
        var run = WondrousTails.ToRun(tails, stickers);
        int open = tails.Count(t => t.Open);
        if (Widgets.Fold("Wondrous Tails", false, stickers >= 9 ? "All 9 stickers placed" : $"{stickers} of 9 stickers, {open} duties open, {tails.Count(t => t.Open && t.Duty != null)} of them can be run", FontAwesomeIcon.BookOpen))
        {
            using (ImRaii.Disabled(session.Running))
            {
                bool unsynced = cfg.TailsUnsynced;
                if (Widgets.ToggleRow("Run unsynced if possible", ref unsynced)) { Set(() => cfg.TailsUnsynced = unsynced); nextTails = 0; }
                Widgets.Tip("Much faster, and it still counts for the journal. Otherwise Duty Support or Trust is used. Nothing is ever added that needs other players.");
            }
            if (waiting > 0) Widgets.Colored($"{waiting} sticker{(waiting == 1 ? " is" : "s are")} waiting: open the journal in the game and place {(waiting == 1 ? "it" : "them")}.", Theme.Amber, wrap: true);
            foreach (var t in tails)
            {
                var right = !t.Open ? (t.Done ? "Sticker waiting" : "Done") : t.Duty != null ? (t.Label == t.Duty.Name ? "" : t.Duty.Name + ", ") + Catalog.Label(t.Way) : t.Why;
                Row(t.Label, Widgets.Fit(right, Widgets.CardInnerWidth * 0.55f), !t.Open ? Theme.TextFaint : t.Duty != null ? Theme.Good : Theme.Amber, t.Open && t.Duty == null ? t.Why : "");
            }
            Widgets.Space(1);
            if (Widgets.Button(run.Count == 0 ? "Nothing to add" : $"Add {run.Count} to the playlist", ButtonKind.Primary, enabled: run.Count > 0 && !session.Running, icon: FontAwesomeIcon.Plus))
            {
                Set(() =>
                {
                    foreach (var g in run.GroupBy(t => (t.Duty!.Id, t.Way)))
                    {
                        // A duty that's already listed that way isn't added twice.
                        if (cfg.Playlist.Find(e => e.Duty == g.Key.Id && e.Entry == g.Key.Way) is { } there) there.Runs = Math.Max(there.Runs, g.Count());
                        else cfg.Playlist.Add(new PlaylistEntry { Duty = g.Key.Id, Entry = g.Key.Way, Runs = g.Count() });
                    }
                });
                Toasts.Show($"Added {run.Count} duties. Place each sticker in the journal afterwards");
            }
            Widgets.Tip(stickers + waiting >= 9 ? "The journal is full." : $"The journal has room for {9 - stickers - waiting} more, so that's how many are added. The quickest come first.");
        }
        Widgets.EndCard();
    }

    // ---- quick setups

    /// <summary>Three starting points for someone who's new. They only change what their tips say.</summary>
    private void QuickSetups(float width, bool canHide)
    {
        Widgets.BeginCard(width, Theme.Blue);
        Widgets.CardTitle("What do you want to do?", "Each one sets a few things for you. Everything can be changed afterwards.", FontAwesomeIcon.Magic);
        using (ImRaii.Disabled(session.Running))
        {
            if (Widgets.Button("Level a job", icon: FontAwesomeIcon.LevelUpAlt))
            {
                Set(() => (cfg.Mode, cfg.EquipBest, cfg.LootCoffers, cfg.SeenSetups) = (PlayMode.Leveling, true, true, true));
                page = Page.Run;
                Toasts.Show("Leveling is set up: it picks the dungeon with the most EXP for your job and wears your best gear");
            }
            Widgets.Tip("Switches to Leveling: the Duty Support dungeon that gives your job the most EXP, again and again. Turns on wearing your best gear and opening coffers.");
            ImGui.SameLine();
            if (Widgets.Button("Farm one item", icon: FontAwesomeIcon.Gem))
            {
                Set(() => cfg.SeenSetups = true);
                page = Page.Loot;
                Toasts.Show("Type the item's name in the search at the top, then press Farm this");
            }
            Widgets.Tip("Opens the search over every duty's loot. Farm this then picks the duty and runs it until you have the item.");
            ImGui.SameLine();
            if (Widgets.Button("Gil and seals", icon: FontAwesomeIcon.Coins))
            {
                Set(() => (cfg.Mode, cfg.Runs, cfg.LootCoffers, cfg.BossCoffersOnly, cfg.TurnIn, cfg.OnlyThisDutysLoot, cfg.SeenSetups) = (PlayMode.OneDuty, 0, true, false, true, true, true));
                page = catalog.Selected == null ? Page.Duties : Page.Run;
                Toasts.Show(catalog.Selected == null ? "Pick a dungeon to run. Its gear goes to your Grand Company for seals" : "Set up: runs without end, every coffer, and the gear goes to your Grand Company");
            }
            Widgets.Tip("One duty without end, every coffer opened, and the gear you pick up there turned in to your Grand Company. Only what you get since Start is touched.");
        }
        if (canHide)
        {
            ImGui.SameLine();
            if (Widgets.Button("Not now", ButtonKind.Ghost)) Set(() => cfg.SeenSetups = true);
            Widgets.Tip("Puts this away. It stays in Settings.");
        }
        Widgets.EndCard();
    }

    private void DrawLeveling(float width)
    {
        var d = session.Running ? session.Current : cfg.LevelTrust ? null : catalog.ForLeveling(session.History.Runs);
        if (d != null) Banner(d, width);
        Numbers(width, $"{session.RunsDone}");
        Widgets.BeginCard(width);
        Widgets.CardTitle("Leveling", icon: FontAwesomeIcon.LevelUpAlt);
        using (ImRaii.Disabled(session.Running))
        {
            int what = cfg.LevelTrust ? 1 : 0;
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted("Level");
            ImGui.SameLine();
            if (Widgets.Segmented("##what", ref what, ["My job", "My Trust members"], Theme.Px(300))) Set(() => cfg.LevelTrust = what == 1);
        }
        if (cfg.LevelTrust) { TrustLeveling(); Widgets.EndCard(); TrustPlanCard(width); GoalCard(width); return; }
        Widgets.Muted("Runs the dungeon that levels your current job quickest, the most EXP an hour with your own run times, and moves on as you level up. It looks again before every run.");
        using (ImRaii.Disabled(session.Running))
        {
            int with = cfg.LevelWithTrust ? 1 : 0;
            if (Widgets.Segmented("##with", ref with, ["Duty Support", "Trust"], Theme.Px(300))) Set(() => cfg.LevelWithTrust = with == 1);
            if (cfg.LevelWithTrust)
            {
                Widgets.Muted("Trust levels its members along with you. It starts at level 71; below that, Duty Support is used. If no party can be made for a dungeon, a lower one is run.");
                TrustOptions();
            }
            // The job list has a level for each job, so the single one is only offered without it.
            if (!cfg.SwitchJobs)
            {
                bool stop = cfg.StopAtLevel;
                if (Widgets.ToggleRow("Stop at a level", ref stop)) Set(() => cfg.StopAtLevel = stop);
                if (stop)
                {
                    int level = cfg.StopLevel;
                    if (Widgets.Number("##level", ref level, 2, 100)) Set(() => cfg.StopLevel = level);
                }
            }
            bool jobs = cfg.SwitchJobs;
            if (Widgets.ToggleRow("Level other jobs after this one", ref jobs))
                Set(() =>
                {
                    cfg.SwitchJobs = jobs;
                    // Starts from the job you're on, to the level you had set.
                    if (jobs && cfg.Jobs.Count == 0)
                        cfg.Jobs.Add(new JobTarget { Job = Services.PlayerState.ClassJob.RowId, Level = cfg.StopAtLevel ? cfg.StopLevel : 100 });
                });
            if (cfg.SwitchJobs) JobList();
            bool equip = cfg.EquipBest;
            if (Widgets.ToggleRow("Put on my best gear before each run", ref equip)) Set(() => cfg.EquipBest = equip);
            Coffers();
        }
        Widgets.EndCard();
        if (insights.ExpCard(width) is { } other)
        {
            Set(() => (cfg.Mode, cfg.SelectedDuty, cfg.Entry) = (PlayMode.OneDuty, other.Id, catalog.LevelingWay(other)));
            Toasts.Show($"Switched to One duty: {other.Name}");
        }
        GoalCard(width);
    }

    /// <summary>Leveling Trust members: the two jobs, and where the plan stands.</summary>
    private void TrustLeveling()
    {
        Widgets.Muted("Gets every Trust member to their highest level in the fewest runs, starting from where each one is now: " +
                      "Shadowbringers first, then Endwalker, then Dawntrail. Before every run AetherDuty reads their levels, works out the quickest " +
                      "order of runs, and puts on the job, picks the three members and runs the dungeon that order starts with. " +
                      "Each of your jobs brings along different members, so it switches between them, as few times as it can.");
        using (ImRaii.Disabled(session.Running))
        {
            TrustJob("Tank job", Duty.JobPlan.Role.Tank, cfg.TrustTank, v => cfg.TrustTank = v);
            TrustJob("Damage job", Duty.JobPlan.Role.Damage, cfg.TrustDamage, v => cfg.TrustDamage = v);
            TrustJob("Healer job", Duty.JobPlan.Role.Healer, cfg.TrustHealer, v => cfg.TrustHealer = v);
            Widgets.Tip("A healer is optional: it's a third way to bring members along, which can save runs. With Highest level, it's only " +
                        "used when you have a healer at level 71 or higher with a gear set.");
            bool equip = cfg.EquipBest;
            if (Widgets.ToggleRow("Put on my best gear before each run", ref equip)) Set(() => cfg.EquipBest = equip);
            Coffers();
        }
        Widgets.Faint(Duty.TrustPlan.Summary.Length > 0 ? Duty.TrustPlan.Summary : "Each job needs a gear set and level 71 or higher.");
        if (Widgets.Button("Work out the plan", ButtonKind.Secondary, enabled: !session.Running) && session.PlanTrust() is { } why) Toasts.Show(why, Theme.Amber);
        Widgets.Tip("Shows the plan below without running anything. The first time, AetherDuty switches to each of your jobs to ask the game " +
                    "who can come along with it, then back to the job you're on.");
    }

    /// <summary>Everything that went into the Trust plan, so you can see why it's this order and what the other ways would take.</summary>
    /// <summary>0: the plan as worked out now. 1: as it's expected to re-plan as your jobs level up.</summary>
    private int runsView;

    private void TrustPlanCard(float width)
    {
        if (Duty.TrustPlan.Report is not { } r) return;
        Widgets.BeginCard(width);
        Widgets.CardTitle($"Trust plan: {r.Expansion}", $"Worked out at {r.When:t} from your members' levels then. It's worked out again before every run.", FontAwesomeIcon.Route);
        var chosen = r.Ways.First(w => w.Chosen);
        Widgets.Colored($"{chosen.Runs} runs, about {Estimate.Time(chosen.Seconds)}, {chosen.Switches} job switch{(chosen.Switches == 1 ? "" : "es")} to get everyone to level {r.Cap}", Theme.Text, wrap: true);
        if (r.Proven) Widgets.Colored("Proven the quickest: AetherDuty looked at every order of runs that could have been quicker, and none is.", Theme.Good, wrap: true);
        else Widgets.Colored($"The best order found in the time it had. No order can be more than {Estimate.Time(r.Short)} quicker, and it's worked out again before every run.", Theme.Amber, wrap: true);
        Widgets.Tip("AetherDuty knows the least time any order could take, from how many runs each member needs and who can share a run. " +
                    "A plan that meets it, or a search that left nothing out, is proven. Otherwise the gap to that least time is shown.");
        Widgets.Muted("How it's worked out: a run gives each of the three members the dungeon's experience, and a member has to be at a dungeon's level to come. " +
                      $"Members stop at level {r.Cap}, and anything past it is thrown away, so what counts is how many runs each one needs, not how much EXP a run gives. " +
                      "AetherDuty tries every job, party and dungeon for every run ahead and keeps the order with the least time in total. " +
                      $"A run counts as the dungeon's time plus {Span(r.Between)} between runs (queueing, travel and your own wait), so fewer runs win unless a dungeon is much slower.");

        Widgets.SectionLabel("Compared with other ways");
        Table("ways", ["Way", "Runs", "Time", "Job switches"], r.Ways.Select(w => new[]
        {
            w.Name, $"{w.Runs}" + (w.Chosen ? "" : Diff(w.Runs - chosen.Runs)), Estimate.Time(w.Seconds) + (w.Chosen ? "" : DiffTime(w.Seconds - chosen.Seconds)), $"{w.Switches}",
        }).ToList(), r.Ways.Select(w => w.How).ToList(), r.Ways.FindIndex(w => w.Chosen));

        Widgets.SectionLabel("Your members");
        Table("members", ["Member", "Now", "Runs in the plan", "After the plan"], r.Members.Select(m => new[]
        {
            m.Name, m.Level >= r.Cap ? $"{m.Level} (highest)" : $"{m.Level}, {m.Into:P0} into it", m.Level >= r.Cap ? "-" : $"{m.Runs}", $"{m.Reaches}",
        }).ToList());

        Widgets.SectionLabel("Your Trust dungeons");
        Table("dungeons", ["Dungeon", "Level", "EXP for each member", "A run takes", "EXP a minute", "Runs in the plan"], r.Dungeons.Select(d => new[]
        {
            d.Name, $"{d.Level}", Experience.Short(d.Exp), Estimate.Time(d.Seconds) + (d.Measured ? "" : " (assumed)"), Experience.Short((long)(d.Exp * 60 / (d.Seconds + r.Between))), $"{d.Runs}",
        }).ToList(), r.Dungeons.Select(d => (d.Measured ? "From your last 20 finished runs of it, on any job." : "You haven't run it yet, so it's counted as long as the ones you have, or 20 minutes when you've run none.")
            + (Duty.TrustPlan.JobTimesNote.TryGetValue(d.Name, out var jobs) && jobs.Length > 0 ? "\n\nOn each of your jobs, since they can clear at different speeds:\n" + jobs : "")).ToList());
        Widgets.Muted($"EXP a minute isn't what picks the dungeon. A dungeon with more EXP is only worth its longer run when it gets someone to {r.Cap} a run sooner; " +
                      $"otherwise its extra EXP is thrown away at {r.Cap}, and the shorter run wins. Where that happened, the run below says so.");

        Widgets.SectionLabel("The runs, in order");
        Widgets.Segmented("##runsview", ref runsView, ["This plan", "As it's expected to re-plan"], Theme.Px(360));
        Widgets.Tip("This plan keeps your jobs at the levels they have now. But your job earns EXP every run too, and AetherDuty works the plan out " +
                    "again before every run. \"As it's expected to re-plan\" follows that: when a job reaches a level that opens a dungeon, the runs after it change.");
        if (runsView == 0)
        {
            bool notes = r.Steps.Any(s => s.Why.Length > 0);
            string[] heads = notes ? ["Run", "Dungeon", "Job", "Party", "Their levels after", "Why this dungeon"] : ["Run", "Dungeon", "Job", "Party", "Their levels after"];
            Table("steps", heads, r.Steps.Select(s => notes ? new[] { $"{s.Run}", s.Dungeon, s.Job, s.Party, s.Levels, s.Why } : new[] { $"{s.Run}", s.Dungeon, s.Job, s.Party, s.Levels }).ToList(),
                  r.Steps.Select(s => s.WhyFull).ToList(), highlight: 0);
        }
        else
        {
            if (r.Changes.Count == 0)
                Widgets.Muted("No change expected: none of your jobs reaches a level that opens another dungeon along the way, so the runs are the same as the plan's.");
            else
            {
                Widgets.Colored($"{r.AheadRuns} runs, about {Estimate.Time(r.AheadSeconds)}" + Diff(r.AheadRuns - chosen.Runs) + DiffTime(r.AheadSeconds - chosen.Seconds) + " against this plan.", Theme.Text, wrap: true);
                foreach (var c in r.Changes) Widgets.Muted(c);
                Widgets.Faint("Your job's EXP is counted without bonuses, so with them it can level sooner than this.");
            }
            Table("ahead", ["Run", "Dungeon", "Job (level after)", "Party", "Their levels after", "Re-planned"],
                  r.Ahead.Select(s => new[] { $"{s.Run}", s.Dungeon, s.Job, s.Party, s.Levels, s.Why }).ToList(), r.Ahead.Select(s => s.WhyFull).ToList(), highlight: 0);
        }
        Widgets.EndCard();
    }

    /// <summary>A short time with its seconds, like 1m 30s, where Estimate.Time would round them away.</summary>
    private static string Span(double seconds) => seconds < 3600 && (int)seconds % 60 != 0 && seconds >= 60
        ? $"{(int)seconds / 60}m {(int)seconds % 60}s" : Estimate.Time(seconds);

    private static string Diff(int more) => more == 0 ? " (same)" : more > 0 ? $" (+{more})" : $" ({more})";
    private static string DiffTime(double more) => Math.Abs(more) < 60 ? " (same)" : more > 0 ? $" (+{Estimate.Time(more)})" : $" (-{Estimate.Time(-more)})";

    /// <summary>A plain table; <paramref name="tips"/> are shown on hovering a row, <paramref name="highlight"/> is drawn in the accent color.</summary>
    private static void Table(string id, string[] heads, List<string[]> rows, List<string>? tips = null, int highlight = -1)
    {
        if (!ImGui.BeginTable($"##{id}", heads.Length, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.BordersInnerH)) return;
        foreach (var h in heads) ImGui.TableSetupColumn(h);
        ImGui.TableNextRow();
        foreach (var h in heads) { ImGui.TableNextColumn(); Widgets.Faint(h); }
        for (int i = 0; i < rows.Count; i++)
        {
            ImGui.TableNextRow();
            for (int c = 0; c < heads.Length; c++)
            {
                ImGui.TableNextColumn();
                Widgets.Colored(rows[i][c], i == highlight ? Theme.Accent : c == 0 ? Theme.Text : Theme.TextMuted, wrap: true);
                if (tips != null && i < tips.Count && tips[i].Length > 0) Widgets.Tip(tips[i]);
            }
        }
        ImGui.EndTable();
    }

    /// <summary>A job for Trust leveling: Highest level picks the highest, then the best item level. A healer can also be left out.</summary>
    private void TrustJob(string label, Duty.JobPlan.Role role, uint now, Action<uint> set)
    {
        var choices = Duty.JobPlan.Choices().Where(c => Duty.JobPlan.Is(c, role)).Select(c => c.RowId).ToList();
        bool optional = role == Duty.JobPlan.Role.Healer;
        // The first entries are Highest level, then (for a healer) Don't use one, then the jobs.
        List<uint> values = [0, .. optional ? new[] { Configuration.NoHealer } : [], .. choices];
        List<string> names = ["Highest level with a gear set", .. optional ? new[] { "Don't use a healer" } : [],
                              .. choices.Select(c => $"{Duty.JobPlan.Name(c)} ({Duty.JobPlan.Level(c)})")];
        int sel = Math.Max(0, values.IndexOf(now));
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(label);
        ImGui.SameLine(Theme.Px(110));
        if (Widgets.Select($"##{label}", ref sel, names, Theme.Px(260))) { uint job = values[sel]; Set(() => set(job)); }
    }

    /// <summary>When something done every few runs happens, counted from Start, in words.</summary>
    private static string Every(int n, string does) => n <= 1
        ? $"{does} after every run."
        : $"{does} after run {n}, {n * 2}, {n * 3} and so on, counted from when you press Start. Not before the first run.";

    /// <summary>The jobs Leveling goes through, each to its level, top first.</summary>
    private void JobList()
    {
        Widgets.Muted("Each job is leveled to its level in turn, from the top. Between runs AetherDuty puts on the next job's gear set, so each job needs one. The runs stop after the last.");
        var choices = Duty.JobPlan.Choices();
        var names = choices.Select(c => Duty.JobPlan.Name(c.RowId)).ToList();
        var next = Duty.JobPlan.Next(cfg);
        int remove = -1, up = -1;
        for (int i = 0; i < cfg.Jobs.Count; i++)
        {
            var t = cfg.Jobs[i];
            ImGui.PushID(i);
            int sel = Math.Max(0, choices.FindIndex(c => c.RowId == t.Job));
            if (Widgets.Select("##job", ref sel, names, Theme.Px(150))) { uint job = choices[sel].RowId; Set(() => t.Job = job); }
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(Theme.TextMuted, "to level");
            ImGui.SameLine();
            int lv = t.Level;
            if (Widgets.Number("##lv", ref lv, 2, 100, width: Theme.Px(90))) Set(() => t.Level = lv);
            ImGui.SameLine();
            int now = Duty.JobPlan.Level(t.Job);
            ImGui.AlignTextToFramePadding();
            if (now == 0) ImGui.TextColored(Theme.Amber, "not unlocked");
            else if (now >= t.Level) ImGui.TextColored(Theme.Teal, $"done ({now})");
            else if (Duty.JobPlan.GearsetFor(t.Job) == null) ImGui.TextColored(Theme.Amber, $"level {now}, no gear set");
            else ImGui.TextColored(ReferenceEquals(t, next) ? Theme.Blue : Theme.TextFaint, ReferenceEquals(t, next) ? $"level {now}, next" : $"level {now}");
            ImGui.SameLine();
            if (i > 0 && Widgets.IconButton("up", FontAwesomeIcon.ArrowUp, "Earlier")) up = i;
            ImGui.SameLine();
            if (Widgets.IconButton("remove", FontAwesomeIcon.Times, "Remove")) remove = i;
            ImGui.PopID();
        }
        if (up > 0) Set(() => (cfg.Jobs[up - 1], cfg.Jobs[up]) = (cfg.Jobs[up], cfg.Jobs[up - 1]));
        if (remove >= 0) Set(() => cfg.Jobs.RemoveAt(remove));
        if (Widgets.Button("Add a job", ButtonKind.Ghost, small: true, icon: FontAwesomeIcon.Plus))
        {
            uint job = choices.FirstOrDefault(c => !cfg.Jobs.Exists(j => j.Job == c.RowId)).RowId;
            Set(() => cfg.Jobs.Add(new JobTarget { Job = job }));
        }
    }

    private void GoalCard(float width)
    {
        if (cfg.Goals.Count > 0)
        {
            Widgets.BeginCard(width, Theme.Teal);
            Widgets.CardTitle(cfg.NeedAllGoals ? "Stops when all of these are reached" : "Stops when any of these is reached");
            foreach (var g in cfg.Goals.Where(g => g.Enabled)) GoalBar(g);
            Widgets.EndCard();
        }
    }

    private void GoalBar(LootGoal g)
    {
        int have = session.Goals.Progress(g);
        Widgets.Colored(Inventory.Name(g.ItemId), Theme.Text);
        ImGui.SameLine();
        Widgets.Colored($"{have} / {g.Target}", have >= g.Target ? Theme.Good : Theme.TextMuted);
        Widgets.ProgressBar((float)have / Math.Max(1, g.Target), Widgets.CardInnerWidth, 6, have >= g.Target ? Theme.Good : Theme.Teal);
        if (insights.Eta(g.ItemId) is { } eta) Widgets.Faint(eta + ".");
    }

    private void Set(Action change)
    {
        change();
        cfg.Save();
        nextCheck = 0;
    }

    // ================================================================== duties

    private void DrawDuties(float width)
    {
        var job = Services.PlayerState.IsLoaded ? Services.PlayerState.ClassJob.ValueNullable?.Abbreviation.ExtractText() : null;
        itemLevel = job == null ? 0 : Inventory.EquippedItemLevel();
        Widgets.PageTitle("Duties", job == null ? "Log in to see what you can run."
            : $"{catalog.CanRun} you can run now as level {Services.PlayerState.Level} {job}, item level {itemLevel}. Change job to see others.");
        Widgets.Search("##dutysearch", ref dutySearch, "Search by name or level", Theme.Px(280));
        ImGui.SameLine();
        Widgets.ToggleRow("Only ones I can run now", ref onlyMine);
        DutyFilters(width);
        if (session.Running) Widgets.Colored("Stop the current run to change duty.", Theme.Amber);

        if (cfg.Mode == PlayMode.Playlist) Widgets.Colored("Click a duty to add it to the playlist.", Theme.Teal);
        var list = catalog.Duties.Where(d => Matches(d) && (kinds.Count == 0 || kinds.Contains(d.Kind))).ToList();
        if (list.Count == 0)
        {
            if (Filtered)
            {
                if (Widgets.Empty(width, FontAwesomeIcon.Filter, "No duties match these filters", onlyMine ? "Clear them, or turn off \"Only ones I can run now\"." : "Try fewer filters at once.", "Clear filters")) ClearFilters();
            }
            else if (!onlyMine) Widgets.Empty(width, FontAwesomeIcon.Search, "No duties found", "Try a shorter name, or a level.");
            else if (Widgets.Empty(width, FontAwesomeIcon.Search, "No duties found", "There may be some you can't run yet. Show them all to see what each one needs.", "Show every duty")) onlyMine = false;
        }
        foreach (var group in list.GroupBy(d => d.Expansion).OrderByDescending(g => g.Key))
        {
            Widgets.SectionLabel(group.Key < Expansions.Length ? Expansions[group.Key] : "Newer");
            foreach (var d in group.OrderByDescending(d => d.Level).ThenByDescending(d => d.ItemLevel)) DutyRow(d, width);
        }
    }

    // ---- filters. Several types can be on at once; none means all of them.
    private readonly HashSet<DutyKind> kinds = [];
    private Difficulty? difficulty;
    private EntryMode? way;
    private int expansion = -1;

    private bool Filtered => kinds.Count > 0 || difficulty != null || way != null || expansion >= 0;

    private void ClearFilters()
    {
        kinds.Clear();
        (difficulty, way, expansion) = (null, null, -1);
    }

    /// <summary>Everything but the type, so the type buttons can show how many each would give.</summary>
    private bool Matches(DutyInfo d) =>
        (!onlyMine || (way is { } w ? catalog.CanEnter(d, w) : catalog.FitOf(d).Ok)) &&
        (difficulty == null || d.Difficulty == difficulty) && (way == null || d.Ways.Contains(way.Value)) && (expansion < 0 || d.Expansion == expansion) &&
        (dutySearch.Length == 0 || d.Name.Contains(dutySearch, StringComparison.OrdinalIgnoreCase) || d.Level.ToString() == dutySearch.Trim());

    private void DutyFilters(float width)
    {
        // Only choices that some duty has.
        var counts = catalog.Duties.Where(Matches).GroupBy(d => d.Kind).ToDictionary(g => g.Key, g => g.Count());
        float right = ImGui.GetCursorScreenPos().X + width, gap = Theme.Px(6), end = 0;
        foreach (var k in catalog.Duties.Select(d => d.Kind).Distinct().Order())
        {
            var label = $"{Catalog.Label(k)} {counts.GetValueOrDefault(k)}";
            float w = ImGui.CalcTextSize(label).X + Theme.Px(26);
            if (end > 0 && end + gap + w <= right) ImGui.SameLine(0, gap);
            if (Widgets.Button($"{label}###kind{k}", kinds.Contains(k) ? ButtonKind.Good : ButtonKind.Secondary, w) && !kinds.Remove(k)) kinds.Add(k);
            end = ImGui.GetItemRectMax().X;
        }

        var levels = catalog.Duties.Select(d => d.Difficulty).Distinct().Order().ToList();
        int at = difficulty is { } now ? levels.IndexOf(now) + 1 : 0;
        if (Widgets.Select("##difficulty", ref at, ["Any difficulty", .. levels.Select(l => l.ToString())], Theme.Px(150))) difficulty = at <= 0 ? null : levels[at - 1];
        ImGui.SameLine(0, gap);
        var ways = catalog.Duties.SelectMany(d => d.Ways).Distinct().Order().ToList();
        at = way is { } chosen ? ways.IndexOf(chosen) + 1 : 0;
        if (Widgets.Select("##way", ref at, ["Any way in", .. ways.Select(Catalog.Label)], Theme.Px(170))) way = at <= 0 ? null : ways[at - 1];
        Widgets.Tip("Duties you pick from the list are then set to this way in.");
        ImGui.SameLine(0, gap);
        at = expansion + 1;
        if (Widgets.Select("##expansion", ref at, ["Any expansion", .. Expansions], Theme.Px(170))) expansion = at - 1;
        if (!Filtered) return;
        ImGui.SameLine(0, gap);
        if (Widgets.Button("Clear filters", ButtonKind.Ghost, icon: FontAwesomeIcon.Times)) ClearFilters();
    }

    /// <summary>Your item level, counted once per frame for the whole list.</summary>
    private int itemLevel;

    private EntryMode WayInto(DutyInfo d) => way is { } w && d.Ways.Contains(w) ? w : catalog.WayFor(d);

    private void DutyRow(DutyInfo d, float width)
    {
        var dl = ImGui.GetWindowDrawList();
        var p = ImGui.GetCursorScreenPos();
        var size = new Vector2(width, ImGui.GetFrameHeight() + 8);
        bool selected = d.Id == cfg.SelectedDuty;
        var fit = catalog.FitOf(d);
        if (ImGui.InvisibleButton($"##duty{d.Id}", size) && !session.Running)
        {
            if (cfg.Mode == PlayMode.Playlist)
            {
                Set(() => cfg.Playlist.Add(new PlaylistEntry { Duty = d.Id, Entry = WayInto(d) }));
                Toasts.Show($"Added {d.Name} to the playlist", button: "Open", click: () => page = Page.Run);
                return;
            }
            if (cfg.Mode == PlayMode.Leveling) cfg.Mode = PlayMode.OneDuty;
            Set(() =>
            {
                cfg.SelectedDuty = d.Id;
                cfg.Entry = WayInto(d);
            });
            page = Page.Run;
        }
        bool hover = ImGui.IsItemHovered();
        if (hover)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            if (!fit.Ok) Widgets.Tooltip(fit.Why);
        }
        dl.AddRectFilled(p, p + size, Theme.U32(selected ? Theme.AccentSoft : hover ? Theme.CardHover : Theme.Card), 6);
        float y = p.Y + (size.Y - ImGui.GetTextLineHeight()) / 2;
        dl.AddText(new Vector2(p.X + 12, y), Theme.U32(Theme.TextFaint), d.Level.ToString());
        dl.AddText(new Vector2(p.X + 50, y), Theme.U32(fit.Ok ? Theme.Text : Theme.TextFaint), d.Name);
        float free = p.X + width - Theme.Px(190);                       // the way in or what's missing is on the right
        if (d.Exp > 0 && d.Kind == DutyKind.Dungeon)
        {
            var exp = $"{Experience.Short(d.Exp)} EXP";
            float x = free - ImGui.CalcTextSize(exp).X;
            // Not over a long name in a narrow window.
            if (p.X + 62 + ImGui.CalcTextSize(d.Name).X < x) { dl.AddText(new Vector2(x, y), Theme.U32(Theme.TextFaint), exp); free = x - Theme.Px(16); }
        }
        if (d.ItemLevel > 0)
        {
            var il = $"iLv {d.ItemLevel}";
            float x = free - ImGui.CalcTextSize(il).X;
            if (p.X + 62 + ImGui.CalcTextSize(d.Name).X < x) dl.AddText(new Vector2(x, y), Theme.U32(itemLevel < d.ItemLevel ? Theme.Amber : Theme.TextFaint), il);
        }
        bool support = fit.Ok && WayInto(d) == EntryMode.DutySupport;
        var tag = fit.Ok ? Catalog.Label(WayInto(d)) : fit.Short;
        dl.AddText(new Vector2(p.X + width - 12 - ImGui.CalcTextSize(tag).X, y), Theme.U32(!fit.Ok ? Theme.Amber : support ? Theme.Teal : Theme.TextMuted), tag);
    }

    // ================================================================== loot

    private static Vector4 RarityColor(byte r) => r switch { 2 => Theme.Good, 3 => Theme.Blue, 4 => Theme.Accent, 7 => new Vector4(0.95f, 0.55f, 0.75f, 1), _ => Theme.Text };

    private static void Icon(uint icon, float size)
    {
        if (Services.Textures.GetFromGameIcon(new GameIconLookup(icon)).GetWrapOrDefault() is { } t) ImGui.Image(t.Handle, new Vector2(size));
        else ImGui.Dummy(new Vector2(size));
    }

    private int lootEntry;

    private void DrawLoot(float width)
    {
        if (insights.Finder(width, Farm)) return;
        var d = cfg.Mode == PlayMode.Leveling ? session.Current ?? (cfg.LevelTrust ? null : catalog.ForLeveling(session.History.Runs)) : catalog.Selected;
        if (cfg.Mode == PlayMode.Playlist)
        {
            var listed = cfg.Playlist.Select(e => catalog.Find(e.Duty)).OfType<DutyInfo>().DistinctBy(x => x.Id).ToList();
            lootEntry = Math.Clamp(lootEntry, 0, Math.Max(0, listed.Count - 1));
            if (listed.Count > 1) Widgets.Select("##lootduty", ref lootEntry, listed.Select(x => x.Name).ToList(), Math.Min(width, Theme.Px(360)));
            d = listed.ElementAtOrDefault(lootEntry);
        }
        if (d == null)
        {
            if (Widgets.Empty(width, FontAwesomeIcon.Gem, "Loot table", "Pick a duty first to see what it drops.", "Browse duties")) page = Page.Duties;
            return;
        }
        Widgets.PageTitle(d.Name, "Keep an item so it's never desynthesized or turned in. Set \"Stop after\" to end the runs once you have that many; those items are always kept.");
        var sources = loot.For(d.Id);
        if (sources.Count == 0) { Widgets.Colored("There's no loot data for this duty yet.", Theme.Amber); return; }
        Widgets.Search("##lootsearch", ref lootSearch, "Search this loot table", Theme.Px(280));

        foreach (var s in sources)
        {
            var items = s.Items.Where(i => lootSearch.Length == 0 || i.Name.Contains(lootSearch, StringComparison.OrdinalIgnoreCase)).ToList();
            if (items.Count == 0) continue;
            Widgets.BeginCard(width);
            Widgets.Heading(s.Name, 1.1f, Theme.Text);
            foreach (var i in items) LootRow(i, $"{s.Order}");
            Widgets.EndCard();
        }
        Widgets.Faint("Drops and chances come from community data, so new duties may be missing items. A chance is only shown where one is known.");
    }

    private void LootRow(LootItem i, string scope)
    {
        using var id = ImRaii.PushId($"{scope}_{i.Id}");
        float h = ImGui.GetFrameHeight();
        var p = ImGui.GetCursorScreenPos();
        float right = Widgets.CardInnerRight;
        Icon(i.Icon, h);
        ImGui.SetCursorScreenPos(p + new Vector2(h + 8, (h - ImGui.GetTextLineHeight()) / 2));
        Widgets.Colored(Widgets.Fit(i.Name, right - p.X - h - 400), RarityColor(i.Rarity));
        if (ImGui.IsItemHovered()) Widgets.Tooltip(i.Name + (i.CanDesynth ? "\nCan be desynthesized" + (Cleanup.Desynth.GivesExp(i.Id, cfg.DesynthExpRange) ? ", and gives you experience" : ", but gives you no experience") : "") + (Cleanup.Protection.CanTurnIn(i.Id) ? "\nRare enough for Expert Delivery if it's gear" : ""));

        float ty = p.Y + (h - ImGui.GetTextLineHeight()) / 2;
        ImGui.SetCursorScreenPos(new Vector2(right - 380, ty));
        Widgets.Colored(i.Chance is > 0 ? $"{i.Chance:0.#}%" : "", Theme.TextMuted);
        ImGui.SetCursorScreenPos(new Vector2(right - 322, ty));
        Widgets.Colored($"iLv {i.ItemLevel}", Theme.TextFaint);

        KeepAndGoal(i.Id, right, p.Y);
        ImGui.SetCursorScreenPos(p);
        ImGui.Dummy(new Vector2(1, h));
    }

    /// <summary>The "Keep" and "Stop after" controls, right-aligned on a row.</summary>
    private void KeepAndGoal(uint item, float right, float y)
    {
        var goal = cfg.Goals.Find(g => g.ItemId == item);
        bool kept = cfg.IsKept(item);
        ImGui.SetCursorScreenPos(new Vector2(right - 250, y));
        if (Widgets.Button(kept ? "Kept##keep" : "Keep##keep", kept ? ButtonKind.Good : ButtonKind.Secondary, 66) && goal == null)
            Set(() => { if (!cfg.KeptItems.Remove(item)) cfg.KeptItems.Add(item); });
        Widgets.Tip(goal != null ? "Kept because runs stop after this item. Remove that first to let it go."
                  : kept ? "Never desynthesized or turned in. Click to undo." : "Never desynthesize this or turn it in.");

        ImGui.SetCursorScreenPos(new Vector2(right - 176, y));
        if (goal == null)
        {
            if (Widgets.Button("Stop after…##goal", ButtonKind.Secondary, 176)) Set(() => cfg.Goals.Add(new LootGoal { ItemId = item }));
            Widgets.Tip("End the runs once you have this many.");
            return;
        }
        int n = goal.Target;
        if (Widgets.Number("##n", ref n, 1, 9999, width: 112)) Set(() => goal.Target = n);
        Widgets.Tip("Runs stop after this many.");
        ImGui.SetCursorScreenPos(new Vector2(right - 58, y));
        // The item stays kept when its goal goes, so removing a goal can't get it destroyed.
        if (Widgets.Button("Clear##goal", ButtonKind.Ghost, 58)) Set(() => { cfg.Goals.Remove(goal); cfg.KeptItems.Add(item); });
        Widgets.Tip("Don't stop for this item. It stays on your keep list.");
    }

    // ================================================================== goals & kept

    private void DrawGoals(float width)
    {
        Widgets.PageTitle("Goals & stopping", "When runs end, and the items that are safe from AetherDuty's desynthesis and turn-ins.");
        form.Begin(width);
        form.Section("Loot goals", FontAwesomeIcon.FlagCheckered, () =>
        {
            form.Choice("Stop when I have", cfg.NeedAllGoals ? 1 : 0, v => cfg.NeedAllGoals = v == 1, ["Any goal", "All goals"]);
            form.Choice("What counts", cfg.GoalCounting == GoalCount.ObtainedThisSession ? 0 : 1, v => cfg.GoalCounting = v == 0 ? GoalCount.ObtainedThisSession : GoalCount.HeldInTotal,
                        ["Picked up since Start", "Everything I hold"], "Goals are checked after each run, so you can end up with a few more than you asked for.");
        });
        form.Section("Leaving the duty", FontAwesomeIcon.SignOutAlt, () =>
        {
            form.Choice("When the duty is done, leave", (int)cfg.Leave, v => cfg.Leave = (LeaveMode)v, ["Right away", "After a while", "When I do"],
                        cfg.Leave == LeaveMode.Myself ? "AetherDuty waits inside until you leave, then carries on." : null);
            if (cfg.Leave == LeaveMode.AfterWait) form.Number("Seconds to wait", cfg.LeaveSeconds, v => cfg.LeaveSeconds = v, 1, 600, step: 5, sub: true);
        }, open: false);
        form.Section("Other ways to stop", FontAwesomeIcon.StopCircle, () =>
        {
            form.Toggle("At a job level", cfg.StopAtLevel, v => cfg.StopAtLevel = v);
            if (cfg.StopAtLevel) form.Number("Level", cfg.StopLevel, v => cfg.StopLevel = v, 2, 100, sub: true);
            form.Toggle("At an average item level", cfg.StopAtItemLevel, v => cfg.StopAtItemLevel = v);
            if (cfg.StopAtItemLevel) form.Number("Item level", cfg.StopItemLevel, v => cfg.StopItemLevel = v, 1, 999, step: 5, sub: true);
            form.Toggle("When rested EXP runs out", cfg.StopWithoutRested, v => cfg.StopWithoutRested = v);
            form.Toggle("When I have every card, minion and other unlock from the duty", cfg.StopWhenLearned, v => cfg.StopWhenLearned = v, "Only when running one duty, and only for drops in its loot table. Ones in your bags count.");
            form.Toggle("When everything from the duty is stored", cfg.StopWhenStored, v => cfg.StopWhenStored = v, "Only when running one duty. The GlamourLog plugin says what's in your glamour dresser and armoire.");
            form.Custom("blue mage spells learned", SpellList);
            form.Number("When fewer bag slots than this are free", cfg.MinFreeSlots, v => cfg.MinFreeSlots = v, 1, 100);
        }, "Checked between runs, never in the middle of one.", open: false);
        form.Section("When a run goes wrong", FontAwesomeIcon.FirstAid, () =>
        {
            form.Number("Stuck: go back to the entrance first", cfg.StuckReturns, v => cfg.StuckReturns = v, 0, 5, "This many times in one run, with the game's Return, when a new path, jumping and rebuilding the map didn't help. Return has a 15 minute cooldown; while it can't be used, the next setting applies right away.");
            form.Choice("Still stuck", (int)cfg.WhenStuck, v => cfg.WhenStuck = (StuckMode)v, ["Start the duty over", "Pause and wait for me"],
                        cfg.WhenStuck == StuckMode.Restart ? "Leaves and goes in again, which counts as a failed run. With other players, or when there are no tries left, it pauses instead." : null);
            form.Number("Deaths before a run has failed", cfg.MaxDeaths, v => cfg.MaxDeaths = v, 1, 20);
            form.Number("Try a failed run again", cfg.RetryRuns, v => cfg.RetryRuns = v, 0, 10, "This many times in a row, when a run fails or is stuck. A finished run starts the count over. 0 never tries again.");
            form.Toggle("Log back in when the connection is lost", cfg.Reconnect, v => cfg.Reconnect = v,
                        $"Clicks away the game's message and logs in on the same character with Lifestream, then carries on in the duty if the game puts you back in, or starts it over. Up to {Connection.MaxTimes} times while the runs go. It doesn't count as a failed run.");
            if (cfg.Reconnect && !Ipc.LifestreamInstalled) form.Note("This needs the Lifestream plugin.", Theme.Amber);
        }, open: false);
        form.Section("When it's done", FontAwesomeIcon.DoorOpen, () =>
        {
            form.Select("Then", (int)cfg.AtEnd, v => cfg.AtEnd = (AtEnd)v, ["Do nothing", "Log out", "Close the game", "Start AutoRetainer's multi mode", "Start AutoRetainer's night mode", "Shut down the PC"],
                        "Only when the runs finish by themselves. Not when you stop them, something goes wrong or another plugin started them.");
            if (cfg.AtEnd == AtEnd.ShutDown) form.Note(Dalamud.Utility.Util.IsWine() ? "This doesn't work on Linux or Mac, so only the game closes." : "You get a minute to call it off with Stop. Save your work in other programs first.", Theme.Amber);
            form.Toggle("Play a sound", cfg.SoundAtEnd, v => cfg.SoundAtEnd = v, "Also when a run pauses because it needs you.");
            if (!cfg.SoundAtEnd) return;
            form.Text("My own sound", cfg.SoundFile, v => cfg.SoundFile = Sounds.Clean(v), "The path to a .wav file. Leave it empty for the game's sound.", @"C:\Sounds\done.wav", sub: true);
            form.Button("Hear it", "Play", () => { if (!Sounds.Play(cfg.SoundFile)) Toasts.Show("That file can't be played, so you hear the game's sound", Theme.Amber); }, sub: true);
        }, open: false);
        bool searching = form.Searching;
        if (form.End()) Set(() => { });
        // While searching, only the settings that match show.
        if (searching) return;

        var ids = cfg.Goals.Select(g => g.ItemId).Concat(cfg.KeptItems).Distinct().ToList();
        if (ids.Count == 0)
        {
            if (Widgets.Empty(width, FontAwesomeIcon.Bullseye, "Nothing here yet", "Open a duty's loot table and press Keep or Stop after.", "Open loot table")) page = Page.Loot;
            return;
        }
        Widgets.BeginCard(width);
        foreach (var item in ids)
        {
            using var _ = ImRaii.PushId((int)item);
            float h = ImGui.GetFrameHeight(), right = Widgets.CardInnerRight;
            var p = ImGui.GetCursorScreenPos();
            var row = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(item);
            Icon(row?.Icon ?? 0u, h);
            ImGui.SetCursorScreenPos(p + new Vector2(h + 8, (h - ImGui.GetTextLineHeight()) / 2));
            Widgets.Colored(Widgets.Fit(Inventory.Name(item), right - p.X - h - 340), RarityColor(row?.Rarity ?? 1));
            if (cfg.Goals.Find(g => g.ItemId == item) is { } goal)
            {
                int have = session.Goals.Progress(goal);
                ImGui.SetCursorScreenPos(new Vector2(right - 320, p.Y + (h - ImGui.GetTextLineHeight()) / 2));
                Widgets.Colored($"{have} / {goal.Target}", have >= goal.Target ? Theme.Good : Theme.Teal);
            }
            KeepAndGoal(item, right, p.Y);
            ImGui.SetCursorScreenPos(p);
            ImGui.Dummy(new Vector2(1, h));
        }
        Widgets.EndCard();
    }

    // ================================================================== between runs

    private void DrawCleanup(float width)
    {
        Widgets.PageTitle("Between runs", "Getting ready for the next run, and what happens to the gear you pick up.");
        form.Begin(width);
        // While searching, only the settings that match show.
        if (!form.Searching) ChoreCard(width);
        form.Section("Before each run", FontAwesomeIcon.Tools, () =>
        {
            form.Toggle("Put on my best gear", cfg.EquipBest, v => cfg.EquipBest = v, "Before anything is desynthesized or turned in.");
            if (cfg.EquipBest) form.Choice("Chosen by", (int)cfg.GearFrom, v => cfg.GearFrom = (GearSource)v, ["The game", "Gearsetter", "Stylist"],
                                           cfg.GearFrom == GearSource.Stylist ? "Stylist also updates the gear set you're using." : "Gearsetter and Stylist are separate plugins.",
                                           i => i == 0 || (i == 1 ? Ipc.GearsetterInstalled : Ipc.StylistInstalled), sub: true);
            if (cfg.EquipBest && cfg.GearFrom != GearSource.Stylist) form.Toggle("Save it to the gear set", cfg.SaveGearset, v => cfg.SaveGearset = v, "Replaces the gear set you're using with what you're wearing.", sub: true);
            if (cfg.EquipBest) form.Choice("What I took off goes to", (int)cfg.TakenOff, v => cfg.TakenOff = (TakenOffTo)v, ["Where the new piece was", "Armoury chest", "My bags"],
                                           cfg.TakenOff switch
                                           {
                                               TakenOffTo.Bags => "Where it can be stored, desynthesized or turned in like other gear. A piece a gear set still uses stays in the armoury chest" +
                                                                  (cfg.GearFrom == GearSource.Stylist || cfg.SaveGearset ? "." : ", so also turn on Save it to the gear set."),
                                               TakenOffTo.Armoury => "Out of your bags, so it's kept and not stored, desynthesized or turned in.",
                                               _ => "The game swaps them, so it's mostly the armoury chest.",
                                           }, sub: true);
            form.Choice("Repair gear", (int)cfg.Repair, v => cfg.Repair = (RepairMode)v, ["Off", "Myself", "At a mender"],
                        cfg.Repair == RepairMode.Mender ? cfg.Mender == null ? "Goes to the mender in your Grand Company's city with Lifestream." : "Teleports to the mender you picked." : "Doing it yourself needs dark matter and a high enough crafter.");
            if (cfg.Repair != RepairMode.Off) form.Slider("When the most worn piece is below", cfg.RepairBelow, v => cfg.RepairBelow = v, 5, 99, format: "%d%%", sub: true);
            if (cfg.Repair != RepairMode.Off) form.Toggle("Also gear in my bags and armoury chest", cfg.RepairEverything, v => cfg.RepairEverything = v,
                                                          "Not only what you're wearing." + (cfg.Repair == RepairMode.Myself
                                                              ? " Gear on its way to the armoire or glamour dresser is also repaired right before it's stored."
                                                              : " The mender repairs it on the same visit."), sub: true);
            if (cfg.Repair == RepairMode.Mender)
                SpotRow("Mender", cfg.Mender, "Your Grand Company's", "The Grand Company's", s => cfg.Mender = s, Cleanup.Upkeep.IsMender, "Target a mender in the game first.");
            form.Toggle("Extract materia", cfg.ExtractMateria, v => cfg.ExtractMateria = v, "From worn gear at 100% spiritbond.");
            var meals = Meals();
            form.Select("Food", Math.Max(0, meals.FindIndex(m => m.Id == cfg.Food)), v => cfg.Food = meals[v].Id, meals.Select(m => m.Name).ToList(), "Lists the meals in your bags.");
            if (cfg.Food != 0) form.Number("Eat when fewer minutes than this are left", cfg.FoodMinutes, v => cfg.FoodMinutes = v, 1, 60, sub: true);
            form.Custom("potions medicine squadron manuals spiritbond", BoostList);
            if (cfg.Food != 0 || cfg.Boosts.Count > 0)
                form.Number("Warn me when this many are left", cfg.SuppliesLow, v => cfg.SuppliesLow = v, 0, 99, "For the food and potions above, at the top of the window and in the small one. 0 warns only when you're out.");
        });
        form.Section("Retainers", FontAwesomeIcon.Bell, () =>
        {
            form.Toggle("Send my retainers out again when they're back", cfg.Retainers, v => cfg.Retainers = v,
                        cfg.RetainersBy == RetainerWork.AetherDuty ? "Goes to a summoning bell, collects what they found and sends them out again."
                        : "Goes to a summoning bell and switches AutoRetainer on until it's done, then off again. Choose which retainers take part in AutoRetainer.");
            WaitPlace[] bells = [WaitPlace.Inn, WaitPlace.House, WaitPlace.SharedHouse, WaitPlace.FreeCompany, WaitPlace.Apartment, WaitPlace.Nowhere];
            if (cfg.Retainers)
            {
                form.Choice("Done by", (int)cfg.RetainersBy, v => cfg.RetainersBy = (RetainerWork)v, ["AutoRetainer", "AetherDuty"],
                            "AetherDuty's own way doesn't need the AutoRetainer plugin. Other characters and submersibles still do.", sub: true);
                if (cfg.RetainersBy == RetainerWork.AetherDuty)
                {
                    form.Choice("Next venture", (int)cfg.Ventures, v => cfg.Ventures = (VentureMode)v, ["Same again", "Quick", "None"],
                                cfg.Ventures switch { VentureMode.Same => "Repeats what each retainer just did. One without a venture is left alone.", VentureMode.Quick => "Quick Exploration, also for retainers without a venture.", _ => "Only collects what they found." }, sub: true);
                    form.Toggle("Take their gil", cfg.TakeGil, v => cfg.TakeGil = v, "Moves it to you whenever a retainer is sent out again.", sub: true);
                    form.Toggle("Give them duplicates", cfg.EntrustDuplicates, v => cfg.EntrustDuplicates = v, "The game's own Entrust Duplicates: moves items to a retainer who already has some. It doesn't know about your keep list.", sub: true);
                    form.Custom("which retainers take part", lists.WhichRetainers);
                }
                int city = cfg.BellAt == WaitPlace.Nowhere ? Retainers.City(cfg.Bell) : -1;
                form.Select("Summoning bell", city >= 0 ? bells.Length + city : Math.Max(0, Array.IndexOf(bells, cfg.BellAt)), v =>
                            {
                                if (v >= bells.Length) (cfg.BellAt, cfg.Bell) = (WaitPlace.Nowhere, Retainers.Cities[v - bells.Length]);
                                else
                                {
                                    cfg.BellAt = bells[v];
                                    if (Retainers.City(cfg.Bell) >= 0) cfg.Bell = null;
                                }
                            }, ["Inn room", "My house", "Shared house", "Free company house", "Apartment", "One I pick", .. Retainers.Cities.Select(c => Travel.PlaceName(c.Territory))],
                            "One that's already close by is used first. If yours can't be reached, it goes to an inn.", sub: true);
                if (cfg.BellAt == WaitPlace.Nowhere && city < 0) SpotRow("My bell", cfg.Bell, "None yet", "Forget it", s => cfg.Bell = s, Retainers.IsBell, "Target a summoning bell in the game first.");
            }
            form.Toggle("Look after my other characters too", cfg.MultiMode, v => cfg.MultiMode = v,
                        "Every so often, AutoRetainer logs in to your other characters with its multi mode. Lifestream then brings you back to this one, and the runs go on.");
            if (!cfg.MultiMode) return;
            form.Number("Minutes in between", cfg.MultiModeMinutes, v => cfg.MultiModeMinutes = v, 10, 1440, "Counted from Start, and again from each time you're back.", step: 10, sub: true);
            form.Choice("What to do there", (int)cfg.MultiModeWork, v => cfg.MultiModeWork = (MultiModeWork)v, ["Retainers", "Submersibles", "Both"], sub: true);
        });
        form.Section("Shopping", FontAwesomeIcon.ShoppingCart, () =>
        {
            form.Toggle("Buy what's on my Knightshopper list", cfg.Shop, v => cfg.Shop = v,
                        "Knightshopper is a separate plugin. Make a list for the currency there first. What it buys is never desynthesized, turned in or discarded during these runs.");
            if (!cfg.Shop) return;
            form.Select("Currency to spend", Math.Max(0, Array.FindIndex(Shopping.Currencies, c => c.Id == cfg.ShopCurrency)), v => cfg.ShopCurrency = Shopping.Currencies[v].Id, Shopping.Currencies.Select(c => c.Name).ToList(), sub: true);
            form.Number("Shop after every ... runs", cfg.ShopEvery, v => cfg.ShopEvery = v, 1, 100, Every(cfg.ShopEvery, "Shops"), sub: true);
        }, open: cfg.Shop);
        form.Section("Selling", FontAwesomeIcon.Coins, () =>
        {
            form.Toggle("Sell through my retainers", cfg.Sell, v => cfg.Sell = v,
                        "Another plugin goes to a summoning bell, then sells and reprices the way you set it up there. Set it up first.");
            if (!cfg.Sell) return;
            form.Choice("With", (int)cfg.SellWith, v => cfg.SellWith = (Seller)v, ["AutoSeller", "AetherMarket"],
                        cfg.SellWith == Seller.AetherMarket
                            ? "AetherMarket is a separate plugin. Its guards, flags and spending limits still apply, and it sends ventures too if it's set to during runs."
                            : "AutoSeller is a separate plugin by XeldarAlz.", sub: true);
            form.Number("Sell after every ... runs", cfg.SellEvery, v => cfg.SellEvery = v, 1, 100, Every(cfg.SellEvery, "Sells"), sub: true);
            if (!Selling.Installed(cfg)) form.Note($"{Selling.Name(cfg)} isn't installed or enabled" + (cfg.SellWith == Seller.AetherMarket ? ", or it's older than 0.1.2." : "."), Theme.Amber);
        }, open: cfg.Sell);
        form.Section("Waiting and commands", FontAwesomeIcon.Terminal, () =>
        {
            form.Select("Where to wait between runs", (int)cfg.WaitAt, v => cfg.WaitAt = (WaitPlace)v, ["Wherever I am", "Inn room", "My house", "Shared house", "Free company house", "Apartment", "Squadron barracks"],
                        "Goes there with Lifestream before a run and when the runs end.");
            form.Toggle("If the walk to an inn gets stuck, free myself", cfg.FreeInnWhenStuck, v => cfg.FreeInnWhenStuck = v,
                        "Lifestream walks the last part to the innkeeper in straight lines and can get caught, like on the stairs to Gridania's inn. " +
                        "After 5 seconds without moving, AetherDuty jumps, up to 3 times. If that doesn't help, it stops Lifestream, walks the rest with vnavmesh " +
                        "and asks the innkeeper for a room itself. For every trip to an inn: waiting, retainers and storing.");
            form.Toggle("If the walk to an inn gets stuck, try another city's inn", cfg.OtherInnWhenStuck, v => cfg.OtherInnWhenStuck = v,
                        cfg.FreeInnWhenStuck
                            ? "Only when freeing yourself didn't work: AetherDuty goes to the inn in Limsa Lominsa, Ul'dah or Gridania instead."
                            : "When you haven't moved for 30 seconds, AetherDuty stops Lifestream and goes to the inn in Limsa Lominsa, Ul'dah or Gridania instead.");
            form.Number("Seconds to wait between runs", cfg.WaitBetween, v => cfg.WaitBetween = v, 0, 3600, step: 5);
            form.Text("Commands when starting", cfg.CommandsAtStart, v => cfg.CommandsAtStart = v, "Separate several with semicolons.", "/command; /another");
            form.Text("Commands between runs", cfg.CommandsBetween, v => cfg.CommandsBetween = v);
            form.Text("Commands when done", cfg.CommandsAtEnd, v => cfg.CommandsAtEnd = v);
        }, open: false);
        form.Section("Order", FontAwesomeIcon.ListOl, () => form.Custom("order of chores first last before after", lists.Steps), open: false);
        form.Section("Coffers and unlocks", FontAwesomeIcon.BoxOpen, () =>
        {
            form.Toggle("Open gear coffers", cfg.OpenCoffers, v => cfg.OpenCoffers = v, "Many give gear for the job you're on. Keep a coffer in the loot table to save it for another job.");
            form.Choice("Learn cards, minions, music and so on", (int)cfg.Learn, v => cfg.Learn = (LearnMode)v, ["Off", "Untradable", "All"],
                        cfg.Learn == LearnMode.All ? "Also uses ones you could sell. Only those you don't have yet." : "Only those you don't have yet. Untradable leaves the ones you could sell.");
            form.Note("Only uses what you picked up since Start, and nothing you keep.");
        });
        form.Section("Storing and selling", FontAwesomeIcon.Archive, () =>
        {
            form.Toggle("Put gear in the armoire", cfg.StoreArmoire, v => cfg.StoreArmoire = v, "Goes to an inn with Lifestream when there's something the armoire takes and doesn't have yet. Leaves goal items and gear you use.");
            form.Toggle("Put gear in the glamour dresser", cfg.StoreDresser, v => cfg.StoreDresser = v, "Goes to an inn with Lifestream and lets the GlamourLog plugin store what it wants.");
            if (cfg.StoreDresser) form.Note("GlamourLog chooses the gear, so your keep list and goals don't count there. Check its own settings first.", Theme.Amber);
            form.Toggle("Sell Triple Triad cards", cfg.SellCards, v => cfg.SellCards = v, "At the Gold Saucer, for MGP. Only cards you've learned, and never ones you keep.");
            if (cfg.SellCards) form.Number("Go when this many can be sold", cfg.SellCardsFrom, v => cfg.SellCardsFrom = v, 1, 200, sub: true);
        });
        form.Section("Desynthesis", FontAwesomeIcon.Recycle, () =>
        {
            form.Toggle("Desynthesize gear after each run", cfg.Desynth, v => cfg.Desynth = v, "Destroys the gear for good. Needs desynthesis unlocked and the matching crafter at level 30 or higher.");
            if (!cfg.Desynth) return;
            form.Toggle("Weapons and shields", cfg.DesynthWeapons, v => cfg.DesynthWeapons = v, sub: true);
            form.Toggle("Armor", cfg.DesynthArmor, v => cfg.DesynthArmor = v, sub: true);
            form.Toggle("Accessories", cfg.DesynthAccessories, v => cfg.DesynthAccessories = v, sub: true);
            if (!cfg.DesynthWeapons && !cfg.DesynthArmor && !cfg.DesynthAccessories) form.Note("Nothing is picked, so nothing is desynthesized.", Theme.Amber);
            form.Toggle("Only items that give experience", cfg.DesynthOnlyForExp, v => cfg.DesynthOnlyForExp = v, sub: true);
            if (cfg.DesynthOnlyForExp)
                form.Slider("XP range above item level", cfg.DesynthExpRange, v => cfg.DesynthExpRange = v, 0, 100,
                            $"An item counts while that crafter's desynthesis skill is below its item level + {cfg.DesynthExpRange}.", sub: true);
        });
        form.Section("Grand Company", FontAwesomeIcon.Medal, () =>
        {
            form.Toggle("Turn gear in to my Grand Company", cfg.TurnIn, v => cfg.TurnIn = v, "Gives the gear away for good. Goes there with Lifestream, and stops before seals would be wasted.");
            if (cfg.TurnIn)
            {
                form.Choice("When to go", cfg.TurnInEveryRun ? 0 : 1, v => cfg.TurnInEveryRun = v == 0, ["After every run", "When bags fill up"], sub: true);
                if (!cfg.TurnInEveryRun) form.Number("Go when fewer bag slots than this are free", cfg.TurnInBelowSlots, v => cfg.TurnInBelowSlots = v, 6, 140, sub: true);
            }
            form.Toggle("Turn in all gear in my bags", cfg.TurnInEverything, v => cfg.TurnInEverything = v,
                        "Also what you had before Start and what retainers bring, not only drops from your runs. Also counts for the Turn in gear button.");
            if (cfg.TurnInEverything) form.Note("Green, blue and purple gear in your bags will go. Only what's listed under What's safe stays.", Theme.Amber);
            form.Toggle("Spend seals", cfg.SpendSeals, v => cfg.SpendSeals = v, "Buys what's on your list. Also when there's gear left to turn in but no room for its seals.");
            if (cfg.SpendSeals)
            {
                form.Slider("Go when seals are this full", cfg.SealsFull, v => cfg.SealsFull = v, 5, 100, Cleanup.Seals.Most > 0 ? $"That's {(long)Cleanup.Seals.Most * cfg.SealsFull / 100:N0} of the {Cleanup.Seals.Most:N0} you can hold." : null, format: "%d%%", sub: true);
                form.Number("Seals to keep", cfg.SealsKept, v => cfg.SealsKept = v, 0, 200_000, step: 1000, sub: true);
                form.Custom("seal shop list buy ventures", lists.Shopping);
            }
            form.Toggle("Travel with aetheryte tickets", cfg.UseTickets, v => cfg.UseTickets = v, "Uses your Grand Company's tickets to get there while you have any, also for the mender.");
            if (cfg.Desynth && cfg.TurnIn)
                form.Note(cfg.DesynthOnlyForExp
                    ? "With both on, items that give experience are desynthesized first, and the rest is turned in."
                    : "With both on, whatever the Grand Company takes is turned in, and the rest is desynthesized.");
        });
        form.Section("Discard", FontAwesomeIcon.Trash, () =>
        {
            form.Toggle("Throw away items on my list", cfg.Discard, v => cfg.Discard = v, "Destroys them for good, after each run. Only items you add to the list, and never ones you keep.");
            if (cfg.Discard) form.Custom("discard list items throw away", DiscardList);
        });
        form.Section("What's safe", FontAwesomeIcon.ShieldAlt, () =>
        {
            form.Toggle("Only what I got since Start", cfg.OnlyThisDutysLoot, v => cfg.OnlyThisDutysLoot = v,
                        "Anything you already had is left alone, and so is gear that isn't on the loot table of a duty you ran. A stack stays if some of it was there before.");
            if (!cfg.OnlyThisDutysLoot) form.Note("Off: any gear in your bags can go, and everything on your discard list, including what you had before, unless it's protected below.", Theme.Amber);
            form.Toggle("Also clear drops from the armoury chest", cfg.ArmouryToo, v => cfg.ArmouryToo = v,
                        "For when the game puts new gear there. Only pieces from a duty you ran that you had no copy of at Start, for desynthesis and turn-ins.");
            form.Toggle("Keep high-quality gear", cfg.KeepHighQuality, v => cfg.KeepHighQuality = v, "If you have a high-quality copy, the normal ones stay too.");
            form.Control("Keep gear of these colours", ColourBoxesWidth(), ColourBoxes,
                         "Never desynthesized or turned in, wherever it came from. Handy for raid gear you level in. Green is most of what duties drop.");
            form.Toggle("Keep upgrades for any of my gear sets", cfg.KeepUpgrades, v => cfg.KeepUpgrades = v, "Asks the Gearsetter plugin, so gear for your other jobs isn't lost.");
            form.Button("Never touched", "See kept items", () => page = Page.Goals,
                        "Items you keep or have a goal for, anything in a gear set, anything you have a copy of equipped" + (cfg.ArmouryToo ? "" : " or in your armoury chest") + ", gear with materia, glamour or dye, and items protected in AutoRetainer.");
        });
        if (form.End()) Set(() => { });
        Widgets.Faint("This covers AetherDuty only. AutoDuty and AutoRetainer don't know about your keep list.");
    }

    /// <summary>Lets you pick something in the world by targeting it.</summary>
    private void SpotRow(string label, Spot? now, string none, string reset, Action<Spot?> set, Func<uint, bool> fits, string how)
    {
        var target = Services.Targets.Target;
        bool ok = target != null && fits(target.BaseId);
        form.Button($"{label}: {(now == null ? none : "in " + Travel.PlaceName(now.Territory))}", "Use my target", () =>
        {
            uint here = Services.ClientState.TerritoryType;
            if (!Travel.CanReach(here)) { Toasts.Show("There's no way to teleport back here, so this one can't be used", Theme.Amber); return; }
            set(new Spot { Territory = here, Id = target!.BaseId, X = target.Position.X, Y = target.Position.Y, Z = target.Position.Z });
            cfg.Save();
        }, ok ? null : how, ok, sub: true);
        if (now != null) form.Button("Go back", reset, () => { set(null); cfg.Save(); }, sub: true);
    }

    // ================================================================== one thing now

    private void ChoreCard(float width)
    {
        Widgets.BeginCard(width);
        Widgets.CardTitle("Do one now", "The same as between runs, with the settings below. Also as commands, such as /aed repair or /aed inn.", FontAwesomeIcon.HandPointer);
        bool free = !session.Running && !recorder.On && !GameUi.InDuty;
        ChoreButtons(Cleanup.Chores.Tasks, free);
        Widgets.Faint("Go to");
        ChoreButtons(Cleanup.Chores.Trips, free);
        if (!free) Widgets.Faint(GameUi.InDuty ? "Not inside a duty." : "Not while AetherDuty is busy.");
        Widgets.EndCard();
    }

    private void ChoreButtons(Cleanup.Chore[] all, bool free)
    {
        float right = Widgets.CardInnerRight, gap = Theme.Px(6), end = 0;
        foreach (var c in all)
        {
            float w = Math.Max(Widgets.ButtonWidth(c.Name, small: true, icon: c.Icon), c.Destroys ? Widgets.ButtonWidth("Really do it?", small: true) : 0);
            if (end > 0 && end + gap + w <= right) ImGui.SameLine(0, gap);
            bool go = c.Destroys ? Widgets.ConfirmButton(c.Name, "Really do it?", ButtonKind.Secondary, small: true, enabled: free) : Widgets.Button(c.Name, small: true, enabled: free, icon: c.Icon);
            end = ImGui.GetItemRectMax().X;
            if (c.Tip.Length > 0) Widgets.Tip(c.Tip);
            if (go && session.Do(c) is { } why) Toasts.Show(why, Theme.Amber);
        }
    }

    // ================================================================== profiles

    private string profileName = "", packed = "";
    private long nextPack;

    private void ProfileCard(float width)
    {
        if (Environment.TickCount64 > nextPack) (packed, nextPack) = (Profiles.Pack(cfg), Environment.TickCount64 + 1000);
        // Switching would lose settings that aren't saved anywhere.
        bool saved = cfg.Profiles.Exists(p => p.Json == packed);
        Widgets.BeginCard(width);
        Widgets.CardTitle("Profiles", "Saved sets of settings, with the duty, playlist and goals. Your keep list, the route picked per duty and the window settings stay the same in all of them. /aed profile and a name switches too.", FontAwesomeIcon.LayerGroup);
        System.Action? change = null;
        foreach (var p in cfg.Profiles)
        {
            using var _ = ImRaii.PushId(p.Name);
            float h = ImGui.GetFrameHeight(), right = Widgets.CardInnerRight;
            var at = ImGui.GetCursorScreenPos();
            bool now = p.Json == packed;
            ImGui.AlignTextToFramePadding();
            Widgets.Colored(Widgets.Fit(p.Name, right - at.X - Theme.Px(420)), now ? Theme.Good : Theme.Text);
            if (now) { ImGui.SameLine(); Widgets.Pill("In use", Theme.Good); }
            ImGui.SetCursorScreenPos(new Vector2(right - Theme.Px(400), at.Y));
            bool use = saved ? Widgets.Button("Use", small: true, enabled: !now && !session.Running) : Widgets.ConfirmButton("Use", "Lose unsaved settings?", ButtonKind.Secondary, small: true, enabled: !session.Running);
            if (use) change = () => Toasts.Show(session.Load(p.Name) ?? $"Switched to {p.Name}");
            ImGui.SetCursorScreenPos(new Vector2(right - Theme.Px(225), at.Y));
            if (Widgets.ConfirmButton("Save over", "Replace it?", small: true, enabled: !now && !session.Running)) change = () => Set(() => Profiles.Store(cfg, p.Name));
            ImGui.SetCursorScreenPos(new Vector2(right - Theme.Px(110), at.Y));
            if (Widgets.ConfirmButton("Delete", "Delete it?", small: true)) change = () => Set(() => cfg.Profiles.Remove(p));
            ImGui.SetCursorScreenPos(at);
            ImGui.Dummy(new Vector2(1, h));
        }
        Widgets.TextBox("##profile", ref profileName, "Name for the current settings", Theme.Px(280), 40);
        ImGui.SameLine();
        bool taken = Profiles.Find(cfg, profileName) != null;
        // While another plugin's run is going, the duty isn't the one you picked.
        if (Widgets.Button("Save as a profile", enabled: profileName.Trim().Length > 0 && !taken && !session.Running, icon: FontAwesomeIcon.Save))
            change = () => { Set(() => Profiles.Store(cfg, profileName)); profileName = ""; };
        if (taken) Widgets.Faint("There's already one with that name.");
        Widgets.EndCard();
        if (change == null) return;
        change();
        nextPack = nextCheck = 0;
    }

    private string spellSearch = "";

    /// <summary>The Blue Mage spells to stop for. Returns true when they changed.</summary>
    private bool SpellList()
    {
        bool changed = false;
        Widgets.Colored("When I've learned these Blue Mage spells", Theme.Text);
        Widgets.Search("##spells", ref spellSearch, "Find a spell by name or number", Theme.Px(300));
        var q = spellSearch.Trim();
        if (q.Length > 0)
        {
            var hits = BlueMage.Spells.Where(s => !cfg.StopSpells.Contains(s.Id) && (s.Number.ToString() == q || s.Name.Contains(q, StringComparison.OrdinalIgnoreCase))).Take(8).ToList();
            foreach (var s in hits)
                if (Widgets.Button($"{s.Number}. {s.Name}{(BlueMage.Learned(s.Id) ? ", learned" : "")}##spell{s.Id}", ButtonKind.Ghost, small: true, icon: FontAwesomeIcon.Plus)) { cfg.StopSpells.Add(s.Id); changed = true; }
            if (hits.Count == 0) Widgets.Faint("No other spell matches.");
        }
        foreach (var s in BlueMage.Spells.Where(s => cfg.StopSpells.Contains(s.Id)).ToList())
        {
            if (Widgets.IconButton($"##nospell{s.Id}", FontAwesomeIcon.Times, "Take it off the list")) { cfg.StopSpells.Remove(s.Id); changed = true; }
            ImGui.SameLine();
            Widgets.Colored($"{s.Number}. {s.Name}", Theme.Text);
            if (!BlueMage.Learned(s.Id)) continue;
            ImGui.SameLine();
            Widgets.Colored("Learned", Theme.Good);
        }
        return changed;
    }

    private List<(uint Id, string Name, int Count)> boosts = [];
    private long nextBoosts;

    /// <summary>Potions and manuals to keep up. Returns true when they changed.</summary>
    private bool BoostList()
    {
        if (Environment.TickCount64 > nextBoosts)
        {
            nextBoosts = Environment.TickCount64 + 3000;
            boosts = Cleanup.Upkeep.Boosts();
            foreach (var id in cfg.Boosts.Where(b => !boosts.Exists(x => x.Id == b))) boosts.Add((id, Cleanup.Upkeep.MealName(id), 0));
        }
        Widgets.Colored("Potions and squadron manuals to keep up", Theme.Text);
        if (boosts.Count == 0) Widgets.Faint("You have none in your bags. Medicine that lasts an hour or more shows up here, such as spiritbond potions.");
        bool changed = false;
        foreach (var b in boosts)
        {
            bool on = cfg.Boosts.Contains(b.Id);
            if (!Widgets.ToggleRow($"{b.Name}, {(b.Count > 0 ? $"{b.Count} left" : "none left")}##boost{b.Id}", ref on)) continue;
            if (on) cfg.Boosts.Add(b.Id); else cfg.Boosts.Remove(b.Id);
            changed = true;
        }
        return changed;
    }

    private string discardSearch = "", searched = "";
    private List<(uint Id, string Name)> found = [];
    private static List<(uint Id, string Name)>? disposable;

    // The colours the game draws item names in.
    private static readonly Dictionary<byte, Vector4> ColourOf = new()
    {
        [2] = new(0.47f, 0.85f, 0.42f, 1), [3] = new(0.42f, 0.62f, 1f, 1), [4] = new(0.76f, 0.5f, 1f, 1),
    };

    private static float ColourBoxesWidth() =>
        Cleanup.Protection.Colours.Sum(c => ImGui.GetFrameHeight() + ImGui.GetStyle().ItemInnerSpacing.X + ImGui.CalcTextSize(Cap(c.Name)).X + Theme.Px(14));

    private static string Cap(string s) => char.ToUpperInvariant(s[0]) + s[1..];

    /// <summary>A box for each colour, so any mix can be kept. Returns true when it changed.</summary>
    private bool ColourBoxes()
    {
        bool changed = false;
        bool first = true;
        foreach (var (rarity, name) in Cleanup.Protection.Colours)
        {
            if (!first) ImGui.SameLine(0, Theme.Px(14));
            first = false;
            bool on = cfg.KeepColours.Contains(rarity);
            ImGui.PushStyleColor(ImGuiCol.Text, ColourOf[rarity]);
            if (ImGui.Checkbox($"{Cap(name)}##keep{rarity}", ref on))
            {
                if (on) cfg.KeepColours.Add(rarity); else cfg.KeepColours.Remove(rarity);
                changed = true;
            }
            ImGui.PopStyleColor();
        }
        return changed;
    }

    /// <summary>The discard list, with a search to add to it. Returns true when it changed.</summary>
    private bool DiscardList()
    {
        bool changed = false;
        Widgets.Search("##discard", ref discardSearch, "Find an item to add", Theme.Px(300));
        var q = discardSearch.Trim();
        if (q != searched)
        {
            searched = q;
            disposable ??= Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Item>().Where(i => !i.IsIndisposable).Select(i => (i.RowId, i.Name.ExtractText())).Where(i => i.Item2.Length > 0).ToList();
            // What's in your bags first: that's usually what you're looking for.
            var bags = Inventory.InBags().Select(b => b.ItemId).ToHashSet();
            found = q.Length < 2 ? [] : disposable.Where(i => i.Name.Contains(q, StringComparison.OrdinalIgnoreCase)).OrderByDescending(i => bags.Contains(i.Id)).ThenBy(i => i.Name.Length).Take(8).ToList();
        }
        foreach (var (id, name) in found.Where(f => !cfg.DiscardItems.Contains(f.Id)))
            if (Widgets.Button($"{name}##add{id}", ButtonKind.Ghost, small: true, icon: FontAwesomeIcon.Plus)) { cfg.DiscardItems.Add(id); changed = true; }
        if (q.Length >= 2 && found.Count == 0) Widgets.Faint("No item that can be discarded has that name.");

        if (cfg.DiscardItems.Count == 0) Widgets.Faint("Your list is empty, so nothing is thrown away.");
        foreach (var id in cfg.DiscardItems.OrderBy(Inventory.Name).ToList())
        {
            if (Widgets.IconButton($"##remove{id}", FontAwesomeIcon.Times, "Take it off the list")) { cfg.DiscardItems.Remove(id); changed = true; }
            ImGui.SameLine();
            Widgets.Colored(Inventory.Name(id), Theme.Text);
            if (!cfg.IsKept(id)) continue;
            ImGui.SameLine();
            Widgets.Colored("You keep this, so it stays", Theme.Good);
        }
        return changed;
    }

    private List<(uint Id, string Name)> meals = [];
    private long nextMeals;

    /// <summary>The choices for food. What you picked stays in the list when you run out of it.</summary>
    private List<(uint Id, string Name)> Meals()
    {
        if (Environment.TickCount64 < nextMeals && (cfg.Food == 0 || meals.Exists(m => m.Id == cfg.Food))) return meals;
        nextMeals = Environment.TickCount64 + 3000;
        meals = [(0, "None"), .. Cleanup.Upkeep.Meals().Select(m => (m.Id, $"{m.Name}, {m.Count} left"))];
        if (cfg.Food != 0 && !meals.Exists(m => m.Id == cfg.Food)) meals.Add((cfg.Food, Cleanup.Upkeep.MealName(cfg.Food) + ", none left"));
        return meals;
    }

    // ================================================================== activity

    private void DrawHistory(float width)
    {
        Widgets.PageTitle("History", "Runs AetherDuty has done, on all your characters.");
        insights.Summary(width, canHide: false);
        Insights.Troubled(width, "Runs that had trouble", session.Incidents.All, 15, session.Running ? null : session.Incidents.Clear);
        var runs = session.History.Runs;
        if (runs.Count == 0)
        {
            Widgets.Empty(width, FontAwesomeIcon.ChartBar, "No runs yet", "Once you've done some, you'll see how long they take and how often they go wrong.");
            DesynthCard(width);
            return;
        }
        static string Time(double seconds) => TimeSpan.FromSeconds(seconds) is var t && t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes}m" : $"{t.Minutes}m {t.Seconds}s";
        var done = runs.Where(r => r.Completed).ToList();
        float gap = Theme.Gap, tile = (width - gap * 3) / 4;
        Widgets.StatTile("Completed", $"{done.Count}", Theme.Good, tile);
        ImGui.SameLine(0, gap);
        Widgets.StatTile("Not completed", $"{runs.Count - done.Count}", runs.Count > done.Count ? Theme.Amber : Theme.Text, tile);
        ImGui.SameLine(0, gap);
        Widgets.StatTile("Deaths", $"{runs.Sum(r => r.Deaths)}", Theme.Text, tile);
        ImGui.SameLine(0, gap);
        Widgets.StatTile("Time in duties", Time(runs.Sum(r => r.Seconds)), Theme.Blue, tile);

        Widgets.BeginCard(width);
        Widgets.CardTitle("By duty");
        foreach (var g in runs.GroupBy(r => r.Duty).OrderByDescending(g => g.Count()))
        {
            var ok = g.Where(r => r.Completed).ToList();
            Row(DutyName(g.Key), $"{ok.Count} of {g.Count()} completed" + (ok.Count > 0 ? $", {Time(ok.Average(r => r.Seconds))}{(Experience.Yours(ok, g.Key) is { } e ? $" and {Experience.Short(e)} EXP" : "")} on average" : ""), Theme.TextMuted);
        }
        Widgets.EndCard();

        Widgets.Search("##historysearch", ref historySearch, "Search runs: duty, job, level, date or what went wrong", Math.Min(width, Theme.Px(380)));
        ImGui.SameLine();
        Widgets.ToggleRow("Only runs that didn't complete", ref historyTrouble);
        var words = historySearch.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool filtering = words.Length > 0 || historyTrouble;
        // Every word has to be somewhere in the run's line.
        var shown = Enumerable.Reverse(runs).Where(r => (!historyTrouble || !r.Completed) &&
            words.All(w => $"{DutyName(r.Duty)} {r.Job} {r.Level} {r.Time:MMM d MMMM yyyy HH:mm} {r.Result}".Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
        Widgets.BeginCard(width);
        Widgets.CardTitle(filtering ? $"{shown.Count} matching run{(shown.Count == 1 ? "" : "s")}" : "Latest",
                          filtering && shown.Count > 200 ? "The newest 200 are shown." : null);
        if (filtering && shown.Count == 0) Widgets.Muted("No runs match. Try fewer words, or a duty's short name.");
        foreach (var r in shown.Take(filtering ? 200 : 30))
            Row($"{r.Time:MMM d, HH:mm}   {DutyName(r.Duty)}", $"{r.Job} {r.Level}, {Time(r.Seconds)}" + (r.Exp > 0 ? $", +{Experience.Short(r.Exp)} EXP{(r.BonusExp > 0 ? $" ({r.BonusExp * 100.0 / r.Exp:0}% bonuses)" : "")}" : "") + (r.Deaths > 0 ? $", {r.Deaths} death{(r.Deaths == 1 ? "" : "s")}" : ""), r.Completed ? Theme.TextMuted : Theme.Amber, r.Result);
        Widgets.EndCard();
        if (session.Trouble.Worst(10) is { Count: > 0 } worst)
        {
            Widgets.BeginCard(width, Theme.Amber);
            Widgets.CardTitle("Where runs go wrong", "The steps with the most deaths, stops and failed runs. Worth a look in the route builder, or a report.", FontAwesomeIcon.MapMarkerAlt);
            foreach (var w in worst)
                Row($"{w.Duty}, step {w.Step + 1} ({w.Name})", $"{w.Counts}, in {session.Trouble.Runs.GetValueOrDefault(w.File)} runs", Theme.TextMuted, $"{w.File}\nLast time: {w.Last:MMM d, HH:mm}");
            if (Widgets.Button("Forget these", ButtonKind.Ghost, small: true)) session.Trouble.Clear();
            Widgets.EndCard();
        }
        DesynthCard(width);
        if (Widgets.ConfirmButton("Clear history")) session.History.Clear();
    }

    /// <summary>What was desynthesized, what it gave, and why the rest of the gear stayed.</summary>
    private void DesynthCard(float width)
    {
        var all = Cleanup.DesynthLog.All;
        var left = Cleanup.DesynthLog.Left;
        if (all.Count == 0 && left.Count == 0) return;
        Widgets.BeginCard(width);
        Widgets.CardTitle("Desynthesis", "What AetherDuty desynthesized and what came out of it, on all your characters.", FontAwesomeIcon.Recycle);
        if (left.Count > 0)
        {
            int n = left.Sum(l => l.Count);
            Widgets.Colored($"At {Cleanup.DesynthLog.LeftAt:HH:mm}, {n} piece{(n == 1 ? "" : "s")} of gear stayed: " + string.Join(", ", left.Select(l => $"{l.Count} {l.Why}")), Theme.Amber, wrap: true);
            Widgets.Tip("\"You had it before\" is gear that was already there when you pressed Start: turn off Only what I got since Start under Between runs, What's safe, to let it go too.\n"
                      + "\"You're using one\" means a copy is worn or in your armoury chest.\n\"Left for your Grand Company\" waits for the next turn-in.");
            Widgets.Space(1);
        }
        if (all.Count == 0) { Widgets.Faint("Nothing desynthesized yet."); Widgets.EndCard(); return; }
        Widgets.Muted($"{all.Count:N0} piece{(all.Count == 1 ? "" : "s")} desynthesized since {all[0].Time:MMM d}");
        var totals = Cleanup.DesynthLog.Totals();
        if (Widgets.Fold("What you got, all together", true, $"{totals.Sum(t => t.Count):N0} items, {totals.Count} kinds"))
        {
            var sheet = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Item>();
            float h = ImGui.GetFrameHeight();
            foreach (var (id, count) in totals.Take(40))
            {
                if (sheet.GetRowOrDefault(id) is not { } row) continue;
                var p = ImGui.GetCursorScreenPos();
                Insights.Icon(row.Icon, h);
                ImGui.SetCursorScreenPos(p + new Vector2(h + Theme.Px(8), (h - ImGui.GetTextLineHeight()) / 2));
                Widgets.Colored(Widgets.Fit(row.Name.ExtractText(), Widgets.CardInnerRight - p.X - h - Theme.Px(90)), Insights.RarityColor(row.Rarity));
                var c = $"× {count:N0}";
                ImGui.SetCursorScreenPos(new Vector2(Widgets.CardInnerRight - ImGui.CalcTextSize(c).X, p.Y + (h - ImGui.GetTextLineHeight()) / 2));
                Widgets.Colored(c, Theme.TextMuted);
                ImGui.SetCursorScreenPos(p);
                ImGui.Dummy(new Vector2(1, h));
            }
            if (totals.Count > 40) Widgets.Faint($"And {totals.Count - 40} more kinds.");
        }
        if (Widgets.Fold("Latest", false, $"the last {Math.Min(50, all.Count)}"))
            foreach (var d in Enumerable.Reverse(all).Take(50))
            {
                var got = Cleanup.DesynthLog.Describe(d.Got) + (d.Skill > 0 ? $", +{d.Skill:0.##} {d.Crafter} skill" : "");
                Row($"{d.Time:MMM d, HH:mm}   {Inventory.Name(d.Item)}", Widgets.Fit(got, Widgets.CardInnerWidth * 0.55f), Theme.TextMuted, got);
            }
        if (Widgets.ConfirmButton("Clear desynthesis history", small: true)) Cleanup.DesynthLog.Clear();
        Widgets.EndCard();
    }

    private string DutyName(uint id) => catalog.Find(id)?.Name ?? $"Duty {id}";

    private static void Row(string left, string right, Vector4 color, string tip = "")
    {
        var p = ImGui.GetCursorScreenPos();
        float w = ImGui.CalcTextSize(right).X;
        Widgets.Colored(Widgets.Fit(left, Widgets.CardInnerRight - p.X - w - Theme.Px(12)), Theme.Text);
        ImGui.SetCursorScreenPos(new Vector2(Widgets.CardInnerRight - w, p.Y));
        Widgets.Colored(right, color);
        if (tip.Length > 0 && ImGui.IsItemHovered()) Widgets.Tooltip(tip);
    }

    private bool showSteps;

    private int logView, keptShown = 50;
    private long nextKept;
    private List<(KeptLog Log, string Result, List<string> Issues)> kept = [];
    private bool onlyIssues;

    private void DrawKeptLogs(float width)
    {
        if (Environment.TickCount64 > nextKept)
        {
            kept = RunLogs.All().Select(l => { var (how, issues) = RunLogs.About(l); return (l, how, issues); }).ToList();
            nextKept = Environment.TickCount64 + 3000;
        }
        if (kept.Count == 0) { Widgets.Empty(width, FontAwesomeIcon.List, "No runs yet", $"The log of each run shows up here and stays for {RunLogs.Days} days."); return; }
        int bad = kept.Count(k => k.Issues.Count > 0);
        Widgets.ToggleRow($"Only runs with issues ({bad} of {kept.Count})", ref onlyIssues);
        var shown = kept.Where(k => !onlyIssues || k.Issues.Count > 0).ToList();
        if (shown.Count == 0) Widgets.Faint("No run had an issue.");
        foreach (var day in shown.Take(keptShown).GroupBy(k => k.Log.Time.Date))
        {
            Widgets.BeginCard(width);
            Widgets.CardTitle(day.Key == DateTime.Today ? "Today" : day.Key == DateTime.Today.AddDays(-1) ? "Yesterday" : day.Key.ToString("dddd, MMM d"));
            foreach (var (l, how, issues) in day)
            {
                using var _ = ImRaii.PushId(l.File);
                if (Widgets.Button("Copy log", small: true, icon: FontAwesomeIcon.Copy))
                {
                    if (RunLogs.Read(l) is { } text) { ImGui.SetClipboardText(text); Toasts.Show("Log copied. Paste it with Ctrl+V"); }
                    else Toasts.Show("That log is gone", Theme.Amber);
                }
                ImGui.SameLine();
                Widgets.Colored($"{l.Time:HH:mm}  {l.Duty}", Theme.Text);
                ImGui.SameLine();
                if (issues.Count > 0)
                {
                    Widgets.Pill(issues.Count == 1 ? "Issue" : $"{issues.Count} issues", Theme.Amber);
                    if (ImGui.IsItemHovered()) Widgets.Tooltip(string.Join("\n", issues));
                    ImGui.SameLine();
                }
                Widgets.Colored(Widgets.Fit(how, Math.Max(Theme.Px(40), Widgets.CardInnerRight - ImGui.GetCursorScreenPos().X)), Theme.TextFaint);
                if (ImGui.IsItemHovered()) Widgets.Tooltip(how);
            }
            Widgets.EndCard();
        }
        if (shown.Count > keptShown && Widgets.Button($"Show more ({shown.Count - keptShown} left)", small: true)) keptShown += 50;
        Widgets.Faint("Your character's name and your Windows user name are left out.");
        if (Widgets.ConfirmButton("Delete these logs", small: true)) { RunLogs.Clear(); nextKept = 0; }
    }

    private void DrawLog(float width)
    {
        Widgets.PageTitle("Log", logView == 0 ? "What AetherDuty did lately, newest first." : $"Every run of the last {RunLogs.Days} days. Copy the one you want to share.");
        if (Widgets.Segmented("##logview", ref logView, ["Now", $"Last {RunLogs.Days} days"])) nextKept = 0;
        if (logView == 1) { DrawKeptLogs(width); return; }
        Widgets.ToggleRow("Show every route step", ref showSteps);
        ImGui.SameLine();
        var lines = Enumerable.Reverse(RunLog.Lines).Where(l => showSteps || l.Kind != LogKind.Detail).Take(300).ToList();
        if (Widgets.Button("Report a problem", icon: FontAwesomeIcon.Bug, small: true)) page = Page.Report;
        ImGui.SameLine();
        if (Widgets.Button("Copy", icon: FontAwesomeIcon.Copy, small: true, enabled: lines.Count > 0))
        {
            ImGui.SetClipboardText(string.Join("\n", RunLog.Lines.Select(l => $"{l.Time:HH:mm:ss} {l.Text}")));
            Toasts.Show("Log copied, with every step");
        }
        ImGui.SameLine();
        if (Widgets.Button("Clear", ButtonKind.Ghost, small: true, enabled: lines.Count > 0)) RunLog.Clear();
        if (lines.Count == 0) { Widgets.Empty(width, FontAwesomeIcon.List, "Nothing yet", "Start a run and you can follow it here."); return; }
        Widgets.BeginCard(width);
        foreach (var l in lines)
        {
            Widgets.Colored(l.Time.ToString(l.Time.Date == DateTime.Today ? "HH:mm:ss" : "MMM d, HH:mm"), Theme.TextFaint);
            ImGui.SameLine();
            Widgets.Colored(l.Text, l.Kind switch { LogKind.Error => Theme.Red, LogKind.Warning => Theme.Amber, LogKind.Detail => Theme.TextFaint, _ => Theme.Text }, wrap: true);
        }
        Widgets.EndCard();
    }

    // ================================================================== settings

    private int updateCount;
    private long nextUpdateCount;

    private void DrawSettings(float width)
    {
        if (Environment.TickCount64 > nextUpdateCount) (updateCount, nextUpdateCount) = (RouteUpdates.Count, Environment.TickCount64 + 1000);
        Widgets.PageTitle("Settings");
        form.Begin(width);
        // While searching, only the settings that match show.
        if (!form.Searching)
        {
            QuickSetups(width, canHide: false);
            ProfileCard(width);
        }
        form.Section("Combat", FontAwesomeIcon.FistRaised, () =>
        {
            form.Choice("Who attacks", cfg.UseWrath ? 1 : cfg.UseRotationSolver ? 2 : 0, v => (cfg.UseWrath, cfg.UseRotationSolver) = (v == 1, v == 2), ["BossMod", "Wrath Combo", "Rotation Solver"],
                        "BossMod always moves your character and dodges, using AetherDuty's own presets.", i => !session.Running && (i == 0 || (i == 1 ? Ipc.WrathInstalled : Ipc.RotationSolverInstalled)));
            if (cfg.OthersAttack)
            {
                string[] orders = ["Highest max HP", "Lowest max HP", "Most HP left", "Least HP left", "Nearest"];
                form.Select("Attack first, as a tank", (int)cfg.TankTargets, v => cfg.TankTargets = (TargetOrder)v, orders, sub: true);
                form.Select("Attack first, on other jobs", (int)cfg.OtherTargets, v => cfg.OtherTargets = (TargetOrder)v, orders, sub: true);
                form.Choice("Where melee stand", (int)cfg.MeleeSide, v => cfg.MeleeSide = (MeleeSide)v, ["Anywhere", "Flank", "Rear"], "Damage dealers only. BossMod goes there when it's safe.", sub: true);
            }
            form.Slider("Distance to target: tanks and melee", cfg.MeleeRange, v => cfg.MeleeRange = v, 1f, 10f, format: "%.1f yalms");
            form.Slider("Distance to target: healers, ranged and casters", cfg.RangedRange, v => cfg.RangedRange = v, 1f, 25f, format: "%.1f yalms");
            form.Toggle("Wait for my party before a boss", cfg.WaitForParty, v => cfg.WaitForParty = v, "Up to a minute, until the other players are alive and close by.");
        }, "Changes apply from the next Start.");
        form.Section("Loot", FontAwesomeIcon.Gem, () =>
        {
            form.Slider("How far to go for a coffer", cfg.CofferRange, v => cfg.CofferRange = v, 3f, 30f, "Measured from the route. Going further takes longer and can wake up enemies.", "%.0f yalms");
            form.Toggle("Pass on cards, minions and so on I already have", cfg.PassKnown, v => cfg.PassKnown = v, "When AetherDuty rolls for you. Set that on the Run page.");
            if (cfg.Roll != RollMode.Off && lazyLoot) form.Note("LazyLoot is on too. Turn off its automatic rolling, or whichever is faster decides.", Theme.Amber);
        });
        form.Section("Screen", FontAwesomeIcon.WindowRestore, () =>
        {
            form.Toggle("Small window during runs", cfg.Overlay, v => cfg.Overlay = v, "Shows progress with Pause and Stop while this window is closed.");
            form.Toggle("Don't draw the world during runs", cfg.NoGraphics, v => cfg.NoGraphics = v, "Saves power. Windows and menus still show. Pause to see the world again.");
        });
        form.Appearance();
        form.Section("When I'm away", FontAwesomeIcon.Bell, () =>
        {
            form.Toggle("Flash the game's taskbar button", cfg.FlashWindow, v => cfg.FlashWindow = v, "When the runs end or a run pauses because it needs you, and the game isn't the window in front.");
            form.Text("Discord webhook", cfg.NotifyWebhook, v => cfg.NotifyWebhook = v.Trim(), "Posts there when something happens. In your own Discord server: a channel's settings, Integrations, Webhooks. Keep the link to yourself.", "https://discord.com/api/webhooks/...");
            if (cfg.NotifyWebhook.Length > 0 && !Notify.Valid(cfg.NotifyWebhook)) form.Note("That isn't a Discord webhook link.", Theme.Red);
            if (Notify.Valid(cfg.NotifyWebhook))
            {
                form.Text("Ping me", cfg.NotifyUser, v => cfg.NotifyUser = v.Trim(), "Your Discord user ID, so your phone notifies you. Leave it empty for a post without a ping.", "A long number", sub: true);
                if (cfg.NotifyUser.Length > 0 && !Notify.ValidUser(cfg.NotifyUser)) form.Note("A user ID is only digits. Turn on Developer Mode in Discord, then right-click yourself and copy it.", Theme.Amber);
                form.Toggle("When the runs end", cfg.NotifyEnded, v => cfg.NotifyEnded = v, "Not when you press Stop yourself.", sub: true);
                form.Toggle("When a run pauses because it needs you", cfg.NotifyPaused, v => cfg.NotifyPaused = v, sub: true);
                form.Toggle("When a duty is started over", cfg.NotifyRetry, v => cfg.NotifyRetry = v, "After a run failed or was stuck.", sub: true);
                form.Button("Try it", "Send a test", () => _ = Notify.Post(cfg, "This is a test from AetherDuty.").ContinueWith(t => notice = t.Result ?? "Sent. Look in your Discord channel"), sub: true);
            }
            form.Toggle("Pause when a GM is nearby or writes to me", cfg.PauseOnGm, v => cfg.PauseOnGm = v, "Hands you the controls, with the sound and the notifications above.");
            form.Toggle("Pause when someone sends me a tell", cfg.PauseOnTell, v => cfg.PauseOnTell = v);
        });
        form.Section("Routes", FontAwesomeIcon.Route, () =>
        {
            form.Text("Folder", cfg.PathsFolder, v => cfg.PathsFolder = v.Trim(), System.IO.Directory.Exists(PathFile.DefaultFolder) ? "Leave it empty to use the routes that come with AetherDuty." : "Where your route files are, in AutoDuty's format. Press Reload after changing it.", PathFile.DefaultFolder);
            form.Toggle("Draw the route during runs", cfg.DrawRunRoute, v => cfg.DrawRunRoute = v, "Shows its steps in the world. The route builder has its own switch.");
            if (!catalog.FolderFound) form.Note("That folder doesn't exist.", Theme.Red);
            form.Button("Newer routes from AetherDuty's GitHub page", updates.Busy ? "Checking" : "Check now", () => updates.Check((text, ok) => Toasts.Show(text, ok ? Theme.Good : Theme.Amber)),
                        cfg.PathsFolder.Length > 0 ? "Only for the routes that come with AetherDuty, so not while you use your own folder." : "Downloads the ones that changed since your version. Your own routes aren't touched.", !updates.Busy && cfg.PathsFolder.Length == 0);
            if (updateCount > 0) form.Button($"{updateCount} downloaded", "Remove", updates.Remove, "Goes back to the routes that came with this version.", !updates.Busy && !session.Running);
            form.Button("Load the routes again", "Reload", () => { catalog.Load(); nextCheck = 0; Toasts.Show("Routes loaded"); }, "After changing the folder or the files in it.", !session.Running);
        });
        form.Section("Other plugins", FontAwesomeIcon.Plug, () =>
        {
            form.Custom("plugins vnavmesh BossMod Wrath Combo Rotation Solver Lifestream AutoRetainer Gearsetter Stylist GlamourLog Knightshopper AutoSeller AetherMarket", () =>
            {
                Dependency("vnavmesh", Ipc.NavInstalled, "walks");
                Dependency("BossMod", Ipc.BossModInstalled, "moves, dodges and attacks");
                Dependency("Wrath Combo", Ipc.WrathInstalled, "attacks instead of BossMod", optional: true);
                Dependency("Rotation Solver", Ipc.RotationSolverInstalled, "attacks instead of BossMod", optional: true);
                Dependency("Lifestream", Ipc.LifestreamInstalled, "travels outside duties and between characters", optional: true);
                Dependency("AutoRetainer", Ipc.AutoRetainerInstalled, "looks after retainers and other characters", optional: true);
                Dependency("Gearsetter", Ipc.GearsetterInstalled, "knows which gear is an upgrade", optional: true);
                Dependency("Stylist", Ipc.StylistInstalled, "can choose your best gear", optional: true);
                Dependency("Knightshopper", Ipc.KnightshopperInstalled, "buys what's on your list", optional: true);
                Dependency("AutoSeller", Ipc.AutoSellerInstalled, "sells through your retainers", optional: true);
                Dependency("AetherMarket", Ipc.AetherMarketInstalled, "sells through your retainers", optional: true);
                Dependency("GlamourLog", Ipc.GlamourLogInstalled, "fills the glamour dresser", optional: true);
                return false;
            });
        });
        if (form.End()) Set(() => { });
    }

    private static void Dependency(string name, bool ok, string what, bool optional = false)
    {
        Widgets.Pill(ok ? "Found" : optional ? "Optional" : "Missing", ok ? Theme.Good : optional ? Theme.TextMuted : Theme.Red);
        ImGui.SameLine();
        Widgets.Colored(name, Theme.Text);
        ImGui.SameLine();
        Widgets.Colored(what, Theme.TextMuted);
    }
}
