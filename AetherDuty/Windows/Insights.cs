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
using Lumina.Excel.Sheets;

namespace AetherDuty.Windows;

/// <summary>What the main window tells you without being asked: what's in the way, what the last runs came to, how long a goal takes, and where an item drops.</summary>
internal sealed class Insights(Configuration cfg, Catalog catalog, LootTables loot, Session session)
{
    // ================================================================== problems

    /// <summary>A list of things to know, each with a button where something can be done. Returns the fix that was clicked.</summary>
    public static Fix? List(float width, Vector4 color, string title, IReadOnlyList<Problem> items, FontAwesomeIcon icon = FontAwesomeIcon.ExclamationTriangle)
    {
        Fix? clicked = null;
        Widgets.BeginCard(width, color);
        Widgets.CardTitle(title, icon: icon);
        for (int i = 0; i < items.Count; i++)
        {
            using var _ = ImRaii.PushId(i);
            var (text, fix) = (items[i].Text, items[i].Fix);
            var p = ImGui.GetCursorScreenPos();
            float h = ImGui.GetFrameHeight(), right = Widgets.CardInnerRight;
            float button = fix == null ? 0 : ImGui.CalcTextSize(fix.Label).X + Theme.Px(30);
            ImGui.SetCursorScreenPos(p + new Vector2(0, (h - ImGui.GetTextLineHeight()) / 2));
            ImGui.PushTextWrapPos(right - button - Theme.Px(12) - ImGui.GetWindowPos().X + ImGui.GetScrollX());
            Widgets.Colored(text, Theme.Text, wrap: true);
            ImGui.PopTextWrapPos();
            float below = ImGui.GetCursorScreenPos().Y;
            if (fix != null)
            {
                ImGui.SetCursorScreenPos(new Vector2(right - button, p.Y));
                if (Widgets.Button(fix.Label, ButtonKind.Secondary, button)) clicked = fix;
            }
            ImGui.SetCursorScreenPos(new Vector2(p.X, Math.Max(below, p.Y + h + ImGui.GetStyle().ItemSpacing.Y)));
            ImGui.Dummy(new Vector2(1, 0));
        }
        Widgets.EndCard();
        return clicked;
    }

    // ================================================================== the last runs

    private static string Signed(long n) => (n > 0 ? "+" : "") + n.ToString("N0");

    /// <summary>What the last press of Start came to.</summary>
    /// <param name="canHide">On the Run page it can be put away; History always has it.</param>
    public void Summary(float width, bool canHide)
    {
        if (session.Last is not { } s) return;
        Widgets.BeginCard(width, s.Failed ? Theme.Red : Theme.Good);
        Widgets.CardTitle(s.Ended.Date == DateTime.Today ? $"Your last runs, ended at {s.Ended:HH:mm}" : $"Your last runs, ended {s.Ended:MMM d, HH:mm}", icon: FontAwesomeIcon.ClipboardList);
        Widgets.Colored(s.End, s.Failed ? Theme.Red : Theme.Text, wrap: true);
        if (s.Duties.Count > 0) Widgets.Muted(string.Join(", ", s.Duties.Take(6)) + (s.Duties.Count > 6 ? $" and {s.Duties.Count - 6} more" : ""));
        Widgets.Space(1);

        float gap = Theme.Gap, tile = (Widgets.CardInnerWidth - gap * 3) / 4;
        Widgets.StatTile(s.FailedRuns > 0 ? $"Runs, and {s.FailedRuns} failed" : "Runs", $"{s.Runs}", s.FailedRuns > 0 ? Theme.Amber : Theme.Text, tile);
        ImGui.SameLine(0, gap);
        Widgets.StatTile(s.AverageRun > 0 ? $"Time, {Estimate.Time(s.AverageRun)} a run" : "Time", Estimate.Time(s.Seconds), Theme.Blue, tile);
        ImGui.SameLine(0, gap);
        Widgets.StatTile("Gil", s.Gil is { } gil ? Signed(gil) : "-", s.Gil is < 0 ? Theme.Amber : Theme.Good, tile);
        ImGui.SameLine(0, gap);
        Widgets.StatTile("Company seals", s.Seals is { } seals ? Signed(seals) : "-", Theme.Accent, tile);

        if (s.Exp > 0)
        {
            long extra = s.ExpBonuses.Values.Sum();
            Widgets.Colored($"+{Experience.Short(s.Exp)} EXP" + (extra > 0 ? $", {extra * 100.0 / s.Exp:0}% of it from bonuses" : "") + (s.Levels.Length > 0 ? $", {s.Levels}" : ""), Theme.Text);
            if (extra > 0)
            {
                var parts = s.ExpBonuses.Where(b => b.Value > 0).OrderBy(b => b.Key).Select(b => (b.Key, (double)b.Value)).Prepend((ExpKind.Base, Math.Max(0, s.Exp - extra))).ToList();
                ExpBar(parts, s.Exp, Widgets.CardInnerWidth, Theme.Px(8));
                Legend(parts.Select(x => (x.Item1, $"{ExpBonuses.Label(x.Item1)} {Experience.Short((long)x.Item2)}, {x.Item2 * 100 / s.Exp:0.#}% of the total")));
            }
        }
        var notes = new List<string>();
        if (s.Deaths > 0) notes.Add($"{s.Deaths} death{(s.Deaths == 1 ? "" : "s")}");
        if (s.Desynthesized > 0) notes.Add($"{s.Desynthesized} desynthesized");
        if (s.TurnedIn > 0) notes.Add($"{s.TurnedIn} turned in");
        if (notes.Count > 0) Widgets.Muted(string.Join(", ", notes));

        if (session.Incidents.All.Where(i => i.Time >= s.Started && i.Time <= s.Ended).ToList() is { Count: > 0 } bad)
        {
            Widgets.Space(1);
            Widgets.Colored($"{bad.Count} run{(bad.Count == 1 ? "" : "s")} had trouble. The log of each is saved, so you can still share it:", Theme.Amber, wrap: true);
            IncidentRows(bad, 10);
        }

        if (s.Loot.Count > 0)
        {
            var sheet = Services.Data.GetExcelSheet<Item>();
            var rows = s.Loot.Select(l => (Row: sheet.GetRowOrDefault(l.Key), Count: l.Value)).Where(l => l.Row != null)
                .OrderByDescending(l => cfg.Goals.Exists(g => g.ItemId == l.Row!.Value.RowId)).ThenByDescending(l => l.Row!.Value.Rarity).ThenByDescending(l => l.Count).ToList();
            if (Widgets.Fold("What you picked up", rows.Count <= 12, $"{s.Loot.Values.Sum():N0} items, {rows.Count} kinds"))
            {
                float h = ImGui.GetFrameHeight();
                foreach (var (row, count) in rows.Take(60))
                {
                    var p = ImGui.GetCursorScreenPos();
                    Icon(row!.Value.Icon, h);
                    ImGui.SetCursorScreenPos(p + new Vector2(h + Theme.Px(8), (h - ImGui.GetTextLineHeight()) / 2));
                    Widgets.Colored(Widgets.Fit(row.Value.Name.ExtractText(), Widgets.CardInnerRight - p.X - h - Theme.Px(90)), RarityColor(row.Value.Rarity));
                    var n = $"× {count:N0}";
                    ImGui.SetCursorScreenPos(new Vector2(Widgets.CardInnerRight - ImGui.CalcTextSize(n).X, p.Y + (h - ImGui.GetTextLineHeight()) / 2));
                    Widgets.Colored(n, Theme.TextMuted);
                    ImGui.SetCursorScreenPos(p);
                    ImGui.Dummy(new Vector2(1, h));
                }
                if (rows.Count > 60) Widgets.Faint($"And {rows.Count - 60} more kinds.");
            }
        }
        if (canHide && Widgets.Button("Hide", ButtonKind.Ghost, small: true)) session.HideLast();
        Widgets.EndCard();
    }

    /// <summary>Runs that had trouble, in a card of their own.</summary>
    public static void Troubled(float width, string title, List<Incident> runs, int most, System.Action? clear = null)
    {
        if (runs.Count == 0) return;
        Widgets.BeginCard(width, Theme.Amber);
        Widgets.CardTitle(title, "The log of each run was saved when it happened. Names and folders are left out.", FontAwesomeIcon.ExclamationTriangle);
        IncidentRows(runs, most);
        if (clear != null && Widgets.ConfirmButton("Delete these logs")) clear();
        Widgets.EndCard();
    }

    private static void IncidentRows(List<Incident> runs, int most)
    {
        foreach (var i in Enumerable.Reverse(runs).Take(most))
        {
            using var _ = ImRaii.PushId(i.Id);
            Widgets.Colored($"{(i.Time.Date == DateTime.Today ? i.Time.ToString("HH:mm") : i.Time.ToString("MMM d, HH:mm"))}  {i.Duty}", Theme.Text);
            foreach (var e in i.Events.TakeLast(6)) Widgets.Muted(e);
            if (i.Outcome.Length > 0) Widgets.Faint(i.Outcome + ".");
            if (Widgets.Button("Copy log", small: true, icon: FontAwesomeIcon.Copy)) Copy(i);
            Widgets.Tip("Copies what went wrong and the log of this run. Paste it with Ctrl+V wherever you want to share it.");
            ImGui.SameLine();
            if (Widgets.Button("Copy log and open Discord", ButtonKind.Ghost, small: true, icon: FontAwesomeIcon.Comments) && Copy(i)) Dalamud.Utility.Util.OpenLink(Report.Discussion);
            Widgets.Tip("Opens #duty-discussion on the Aether Plugins server. Nothing is posted until you paste and send it there.");
            Widgets.Space(1);
        }
        if (runs.Count > most) Widgets.Faint($"And {runs.Count - most} more before that.");
    }

    private static bool Copy(Incident i)
    {
        if (Incidents.Log(i) is not { } log) { Toasts.Show("That log is gone", Theme.Amber); return false; }
        ImGui.SetClipboardText(log);
        Toasts.Show("Log copied. Paste it with Ctrl+V");
        return true;
    }

    internal static Vector4 RarityColor(byte r) => r switch { 2 => Theme.Good, 3 => Theme.Blue, 4 => Theme.Accent, 7 => new Vector4(0.95f, 0.55f, 0.75f, 1), _ => Theme.Text };

    internal static void Icon(uint icon, float size)
    {
        if (Services.Textures.GetFromGameIcon(new GameIconLookup(icon)).GetWrapOrDefault() is { } t) ImGui.Image(t.Handle, new Vector2(size));
        else ImGui.Dummy(new Vector2(size));
    }

    // ================================================================== how long it takes

    private readonly Dictionary<uint, string?> etas = new();
    public string? TimeLeft { get; private set; }

    /// <summary>Once a second: reading the whole history for every frame would be too much.</summary>
    public void Tick()
    {
        etas.Clear();
        TimeLeft = null;
        CompareExp();
        var d = cfg.Mode == PlayMode.OneDuty ? catalog.Selected : session.Current;
        if (d == null) return;
        double? seconds = Estimate.RunSeconds(session.RunTimes, session.History.Runs, d.Id);
        if (cfg.Mode == PlayMode.OneDuty && cfg.Runs > 0 && seconds is { } each && cfg.Runs - session.RunsDone is > 0 and var left)
            TimeLeft = $"About {Estimate.Time(left * each)} for the {(session.RunsDone > 0 ? "remaining " : "")}{left} run{(left == 1 ? "" : "s")}";
        // Chances are for one duty, so a playlist gets no guess.
        if (cfg.Mode == PlayMode.Playlist) return;
        foreach (var g in cfg.Goals.Where(g => g.Enabled))
        {
            int have = session.Goals.Progress(g);
            double perRun = Estimate.PerRun(loot.For(d.Id), g.ItemId);
            // No chance known: go by what these runs gave so far.
            if (perRun <= 0 && session.Running && session.RunsDone >= 3) perRun = session.Goals.Gained.GetValueOrDefault(g.ItemId) / (double)session.RunsDone;
            etas[g.ItemId] = Estimate.Line(g.Target - have, perRun, seconds);
        }
    }

    private static Vector4 ColorOf(ExpKind k) => k switch
    {
        ExpKind.Base => Theme.Accent, ExpKind.Armoury => Theme.Blue, ExpKind.Rested => Theme.Teal, ExpKind.Gear => Theme.Amber, ExpKind.Food => Theme.Good,
        ExpKind.Battle => new Vector4(0.95f, 0.55f, 0.75f, 1), ExpKind.Mentor => new Vector4(0.80f, 0.90f, 0.45f, 1), ExpKind.Road => new Vector4(0.95f, 0.50f, 0.30f, 1), _ => Theme.TextMuted,
    };

    /// <summary>A bar in pieces, one for each source.</summary>
    /// <param name="full">What a full bar would be.</param>
    private static void ExpBar(IEnumerable<(ExpKind Kind, double Amount)> parts, double full, float width, float height)
    {
        var dl = ImGui.GetWindowDrawList();
        var p = ImGui.GetCursorScreenPos();
        ImGui.Dummy(new Vector2(width, height));
        dl.AddRectFilled(p, p + new Vector2(width, height), Theme.U32(Theme.Frame), height / 2);
        float x = p.X;
        foreach (var (kind, amount) in parts)
        {
            float w = full <= 0 ? 0 : (float)(width * amount / full);
            if (w < 0.5f) continue;
            float to = Math.Min(p.X + width, x + w);
            dl.AddRectFilled(new Vector2(x, p.Y), new Vector2(Math.Max(x + 1, to - 1), p.Y + height), Theme.U32(ColorOf(kind)), Theme.Px(2));
            x = to;
        }
    }

    /// <summary>What the colors mean, on as many lines as it takes.</summary>
    private static void Legend(IEnumerable<(ExpKind Kind, string Text)> items)
    {
        float dot = Theme.Px(9), right = Widgets.CardInnerRight, end = 0, h = ImGui.GetTextLineHeight();
        foreach (var (kind, text) in items)
        {
            float w = dot + Theme.Px(6) + ImGui.CalcTextSize(text).X;
            if (end > 0 && end + Theme.Px(16) + w <= right) ImGui.SameLine(0, Theme.Px(16));
            var p = ImGui.GetCursorScreenPos();
            ImGui.GetWindowDrawList().AddRectFilled(p + new Vector2(0, (h - dot) / 2), p + new Vector2(dot, (h + dot) / 2), Theme.U32(ColorOf(kind)), Theme.Px(2));
            ImGui.GetWindowDrawList().AddText(p + new Vector2(dot + Theme.Px(6), 0), Theme.U32(Theme.TextMuted), text);
            ImGui.Dummy(new Vector2(w, h));
            end = p.X + w;
        }
    }

    /// <param name="Seconds">Your own time, or null when you haven't run it.</param>
    /// <param name="Counted">The time it counts as when picking: yours, or the average of the ones you have run.</param>
    private sealed record ExpRow(DutyInfo Duty, long? Yours, double? Seconds, double Counted, List<(ExpKind Kind, double Amount)> Parts, string Why)
    {
        /// <summary>What picks the dungeon: the game's EXP without bonuses, over the time a run counts as.</summary>
        public double Hour => Duty.Exp * 3600 / Counted;
        public double Total { get; } = Parts.Sum(x => x.Amount);
        public double Extra => Total - Duty.Exp;
    }
    private List<ExpBonus> bonuses = [];
    private int runsToNext, measured;
    private bool skipping;
    private double unrunAs;
    private List<ExpRow> exp = [];
    private uint expPick;
    private ExpState me;
    private long levelTakes;

    private void CompareExp()
    {
        exp = [];
        if (cfg.Mode != PlayMode.Leveling || cfg.LevelTrust) return;
        me = Experience.Now();
        // Nothing at the highest level.
        if ((levelTakes = Experience.ToNext(me.Level)) <= 0 || me.Level >= Session.MaxLevel()) return;
        bonuses = ExpBonuses.Active();
        long pool = ExpBonuses.RestedPool;
        var options = catalog.LevelingOptions().ToList();
        skipping = Game.Ipc.SkipsCutscenes;
        var own = options.Select(d => Estimate.LevelSeconds(session.History.Runs, d, skipping)).ToList();
        var counted = LevelPick.Times(own);
        var times = options.Select((d, i) => (d.Id, Own: own[i], Counted: counted[i])).ToDictionary(x => x.Id);
        var now = session.Running ? session.Current : catalog.ForLeveling(session.History.Runs);
        expPick = now?.Id ?? 0;
        exp = Experience.Compare(options, now).Select(d => new ExpRow(d, Experience.Yours(session.History.Runs, d.Id), times[d.Id].Own, times[d.Id].Counted,
            ExpBonuses.Run(d.Exp - d.FinishExp, d.FinishExp, bonuses, pool).OrderBy(x => x.Key).Select(x => (x.Key, x.Value)).ToList(),
            ExpBonuses.Explain(d.Exp - d.FinishExp, d.FinishExp, bonuses, pool))).OrderByDescending(x => x.Duty.Id == expPick).ToList();   // the picked one at the top
        measured = own.Count(s => s is > 0);
        unrunAs = measured > 0 ? own.Where(s => s is > 0).Average(s => s!.Value) : LevelPick.Assumed;
        runsToNext = now == null ? 0 : ExpBonuses.Runs(Math.Max(1, levelTakes - me.Exp), now.Exp - now.FinishExp, now.FinishExp, bonuses, pool, Experience.Factor(session.History.Runs, now));
    }

    /// <summary>What the dungeons your job can do give, so you can see why one is picked. Returns the one you'd rather run.</summary>
    public DutyInfo? ExpCard(float width)
    {
        if (exp.Count == 0) return null;
        DutyInfo? wanted = null;
        Widgets.BeginCard(width);
        Widgets.CardTitle("EXP for each run", "Bosses and finishing, from the game's data, with the bonuses you have right now. Most bonuses only count for bosses.", FontAwesomeIcon.ChartBar);
        if (runsToNext > 0 && exp.Find(x => x.Duty.Id == expPick) is { } pick)
        {
            int runs = runsToNext;
            Widgets.Colored($"About {runs:N0} run{(runs == 1 ? "" : "s")} of {pick.Duty.Name} to level {me.Level + 1}" + (pick.Seconds is { } s ? $", roughly {Estimate.Time(runs * s)}" : ""), Theme.Text, wrap: true);
            Widgets.Space(1);
        }
        if (bonuses.Count > 0)
        {
            Legend(bonuses.OrderBy(b => b.Kind).Select(b => (b.Kind, $"{b.Name} +{b.Listed}%")).Prepend((ExpKind.Base, ExpBonuses.Label(ExpKind.Base))));
            Widgets.Space(1);
        }
        else Widgets.Faint("You have no EXP bonus right now. Food gives 3%.");
        Widgets.Muted("The pick is the most EXP an hour: what a run gives, over how long your runs of it take. " + (measured > 0
            ? $"A dungeon you haven't run counts as {Estimate.Time(unrunAs)}, the average of the ones you have."
            : $"Until you've run some, each counts as {Estimate.Time(unrunAs)}, so it's the most EXP a run."));
        if (exp.Exists(x => PathRules.LongCutscenes(x.Duty.Territory)))
        {
            if (skipping) Widgets.Muted("SkipCutscene is on, so Castrum Meridianum and The Praetorium go without their long cutscenes. Only your runs with it count for their times.");
            else Widgets.Faint("Castrum Meridianum and The Praetorium have long cutscenes the game won't let you skip. The SkipCutscene plugin skips them, which makes these two much quicker.");
        }
        Widgets.Space(1);
        double most = Math.Max(1, exp.Max(x => x.Total));
        foreach (var x in exp)
        {
            using var _ = ImRaii.PushId((int)x.Duty.Id);
            bool picked = x.Duty.Id == expPick;
            var p = ImGui.GetCursorScreenPos();
            float h = ImGui.GetFrameHeight(), line = ImGui.GetTextLineHeight(), right = Widgets.CardInnerRight, button = Theme.Px(86), end = right - button - Theme.Px(12);
            var gives = $"{Experience.Short((long)x.Total)} EXP" + (x.Extra > 0 ? $" ({Experience.Short((long)x.Extra)} or {x.Extra * 100 / x.Total:0}% of it from bonuses)" : "") + $", {x.Total * 100 / levelTakes:0}% of a level";
            float w = ImGui.CalcTextSize(gives).X;
            ImGui.SetCursorScreenPos(p + new Vector2(0, (h - line) / 2));
            Widgets.Colored(Widgets.Fit($"{x.Duty.Level}  {x.Duty.Name}", end - w - Theme.Px(12) - p.X), picked ? Theme.Accent : Theme.Text);
            ImGui.SetCursorScreenPos(new Vector2(end - w, p.Y + (h - line) / 2));
            Widgets.Colored(gives, picked ? Theme.Text : Theme.TextMuted);
            ImGui.SetCursorScreenPos(new Vector2(right - button, p.Y));
            if (picked) { ImGui.SetCursorScreenPos(new Vector2(right - button, p.Y + (h - line) / 2)); Widgets.Pill(session.Running ? "Running" : "Picked", Theme.Good); Widgets.Tip("Leveling goes by EXP an hour, without bonuses. With them, another dungeon can come out a few percent ahead."); }
            else
            {
                if (Widgets.Button("Run this", ButtonKind.Secondary, button, enabled: !session.Running)) wanted = x.Duty;
                Widgets.Tip("Switches to One duty with this dungeon. It then stays there instead of moving on as you level up.");
            }
            ImGui.SetCursorScreenPos(p + new Vector2(0, h + Theme.Px(2)));
            ExpBar(x.Parts, most, end - p.X, Theme.Px(7));
            Widgets.Tip(x.Why);
            // Every row shows the same number the pick uses, so they can be compared with each other.
            if (x.Seconds is { } s)
            {
                Widgets.Muted($"Your runs: {Estimate.Time(s)} a run, {Experience.Short((long)x.Hour)} EXP an hour");
                Widgets.Tip("EXP an hour is the game's EXP for the dungeon, without bonuses, over your time, so every dungeon is compared the same way."
                    + (x.Yours is { } y ? $" With your bonuses, your runs got {Experience.Short(y)} EXP each." : ""));
            }
            else if (x.Duty.Territory == PathRules.Praetorium && Catalog.PraetoriumFirst(skipping))
                Widgets.Colored("Picked first: with cutscenes skipped, The Praetorium is the quickest leveling from 50 to 62. After you've run it, your own time decides, like for the others.", Theme.Text, wrap: true);
            else Widgets.Faint($"Not run yet: counted as {Estimate.Time(x.Counted)} a run, {Experience.Short((long)x.Hour)} EXP an hour");
            Widgets.Space(1);
        }
        Widgets.EndCard();
        return wanted;
    }

    public string? Eta(uint item) => etas.GetValueOrDefault(item);

    // ================================================================== where an item drops

    private sealed record Drop(LootItem Item, DutyInfo Duty, string Source);

    private string query = "", searched = "";
    private List<Drop>? everything;
    private int indexed;
    private List<IGrouping<uint, Drop>> hits = [];

    /// <summary>A search over every duty's loot. True while it shows results, so the page shows nothing else.</summary>
    /// <param name="farm">Called with the duty and item to set up.</param>
    public bool Finder(float width, Action<DutyInfo, LootItem> farm)
    {
        Widgets.Search("##finditem", ref query, "Find an item in any duty", Math.Min(width, Theme.Px(360)));
        var q = query.Trim();
        if (q.Length < 2) return false;
        if (everything == null || indexed != catalog.Duties.Count)
        {
            everything = catalog.Duties.SelectMany(d => loot.For(d.Id).SelectMany(s => s.Items.Select(i => new Drop(i, d, s.Name)))).ToList();
            indexed = catalog.Duties.Count;
            searched = "";
        }
        if (q != searched)
        {
            searched = q;
            hits = everything.Where(x => x.Item.Name.Contains(q, StringComparison.OrdinalIgnoreCase)).GroupBy(x => x.Item.Id)
                .OrderBy(g => g.First().Item.Name.Length).ThenBy(g => g.First().Item.Name).Take(15).ToList();
        }
        if (hits.Count == 0)
        {
            Widgets.Empty(width, FontAwesomeIcon.Search, "No duty drops that", "Only duties AetherDuty has a route for are searched, and loot data for new duties can be missing.");
            return true;
        }
        if (session.Running) Widgets.Colored("Stop the current runs to set up another.", Theme.Amber);
        foreach (var g in hits)
        {
            var item = g.First().Item;
            using var id = ImRaii.PushId((int)item.Id);
            Widgets.BeginCard(width);
            float h = ImGui.GetFrameHeight();
            var p = ImGui.GetCursorScreenPos();
            Icon(item.Icon, h);
            ImGui.SetCursorScreenPos(p + new Vector2(h + Theme.Px(8), (h - ImGui.GetTextLineHeight()) / 2));
            Widgets.Colored(item.Name, RarityColor(item.Rarity));
            ImGui.SetCursorScreenPos(p);
            ImGui.Dummy(new Vector2(1, h));

            // One line per duty: where it's most likely, and what you can run now first.
            var places = g.GroupBy(x => x.Duty.Id).Select(x => x.OrderByDescending(y => y.Item.Chance ?? 0).First())
                .OrderByDescending(x => catalog.FitOf(x.Duty).Ok).ThenByDescending(x => x.Item.Chance ?? 0).ThenBy(x => x.Duty.Level).ToList();
            foreach (var x in places.Take(6))
            {
                using var row = ImRaii.PushId((int)x.Duty.Id);
                var fit = catalog.FitOf(x.Duty);
                var at = ImGui.GetCursorScreenPos();
                float right = Widgets.CardInnerRight, button = Theme.Px(96);
                ImGui.SetCursorScreenPos(at + new Vector2(0, (h - ImGui.GetTextLineHeight()) / 2));
                Widgets.Colored(Widgets.Fit($"{x.Duty.Level}  {x.Duty.Name}", right - at.X - button - Theme.Px(300)), fit.Ok ? Theme.Text : Theme.TextFaint);
                if (!fit.Ok) Widgets.Tip(fit.Why);
                var detail = x.Source + (x.Item.Chance is > 0 ? $", {x.Item.Chance:0.#}%" : "") + (fit.Ok ? "" : $", {fit.Short}");
                detail = Widgets.Fit(detail, Theme.Px(280));
                ImGui.SetCursorScreenPos(new Vector2(right - button - Theme.Px(12) - ImGui.CalcTextSize(detail).X, at.Y + (h - ImGui.GetTextLineHeight()) / 2));
                Widgets.Colored(detail, fit.Ok ? Theme.TextMuted : Theme.Amber);
                ImGui.SetCursorScreenPos(new Vector2(right - button, at.Y));
                if (Widgets.Button("Farm this", fit.Ok ? ButtonKind.Primary : ButtonKind.Secondary, button, enabled: !session.Running))
                {
                    farm(x.Duty, x.Item);
                    query = "";
                }
                Widgets.Tip($"Picks {x.Duty.Name} and keeps running it until you have one. You press Start.");
                ImGui.SetCursorScreenPos(at);
                ImGui.Dummy(new Vector2(1, h));
            }
            if (places.Count > 6) Widgets.Faint($"And {places.Count - 6} more duties.");
            Widgets.EndCard();
        }
        return true;
    }
}
