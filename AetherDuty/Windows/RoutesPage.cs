using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using AetherDuty.Duty;
using AetherDuty.Game;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;

namespace AetherDuty.Windows;

/// <summary>The route builder: your own routes, and the one you're working on.</summary>
public sealed class RoutesPage(Configuration cfg, Catalog catalog, Session session, RouteEditor editor, RouteRecorder recorder)
{
    private int scrollTo = -1, shownCount;
    /// <summary>Chat commands in a route that was just pasted. Someone else wrote them, and a run would send them as you.</summary>
    private List<string> pasted = [];

    /// <summary>The page is on screen, so the open route is drawn in the world.</summary>
    public long DrawnAt { get; private set; }

    public void Draw(float width)
    {
        DrawnAt = Environment.TickCount64;
        if (editor.IsOpen) DrawEditor(width);
        else DrawList(width);
    }

    // ================================================================== list

    private void DrawList(float width)
    {
        Widgets.PageTitle("Route builder", "Make your own routes by playing a duty once, or change a copy of one that's already here.");
        uint here = Services.ClientState.TerritoryType;
        var inside = Catalog.NameOf(here).Length > 0 && GameUi.InDuty;
        uint territory = inside ? here : catalog.Selected?.Territory ?? 0;
        var name = Catalog.NameOf(territory);

        Widgets.BeginCard(width, inside ? Theme.Teal : null);
        if (name.Length == 0)
        {
            Widgets.CardTitle("New route", icon: FontAwesomeIcon.Plus);
            Widgets.Muted("Go into a duty, or pick one on the Duties page, and come back here.");
        }
        else
        {
            Widgets.CardTitle(name, icon: FontAwesomeIcon.Plus);
            Widgets.Muted(inside ? "You're in this duty. Record writes down the route while you play it." : "The duty you have picked. Go inside to record a route, or start from a copy now.");
            if (inside && Widgets.Button("Record a new route", ButtonKind.Primary, icon: FontAwesomeIcon.Circle, enabled: !session.Running))
            {
                editor.Create(territory, name);
                recorder.Start();
            }
            if (inside) ImGui.SameLine();
            if (Widgets.Button("Start empty", icon: FontAwesomeIcon.Plus)) editor.Create(territory, name);
            if (catalog.Duties.Find(d => d.Territory == territory) is { } duty)
                foreach (var (file, label) in Files(duty))
                {
                    ImGui.SameLine();
                    float w = Widgets.ButtonWidth(label, icon: FontAwesomeIcon.Copy);
                    if (ImGui.GetCursorScreenPos().X + w > Widgets.CardInnerRight) ImGui.NewLine();
                    if (Widgets.Button($"{label}##{file.FileName}", icon: FontAwesomeIcon.Copy)) Copy(file, name);
                }
        }
        Widgets.EndCard();

        if (Widgets.Button("Paste a route", icon: FontAwesomeIcon.Paste))
        {
            if (editor.Import(ImGui.GetClipboardText() ?? "", territory) is { } problem) Toasts.Show(problem, Theme.Amber);
            else pasted = editor.Steps.Where(s => s.Name.Equals("ChatCommand", StringComparison.OrdinalIgnoreCase)).Select(s => s.Arg(0)).Distinct().ToList();
        }
        Widgets.Tip("Opens a route someone copied for you, as a new one of yours.");
        ImGui.SameLine();
        if (Widgets.Button("Open folder", ButtonKind.Ghost, icon: FontAwesomeIcon.FolderOpen))
        {
            System.IO.Directory.CreateDirectory(Catalog.OwnFolder);
            Dalamud.Utility.Util.OpenLink(Catalog.OwnFolder);
        }

        if (catalog.Own.Count == 0) { Widgets.Empty(width, FontAwesomeIcon.Route, "No routes of your own yet", "Duties with Duty Support, Explorer Mode or unsynced duties are the easiest to record."); return; }
        Widgets.SectionLabel("My routes");
        foreach (var p in catalog.Own.OrderBy(p => Catalog.NameOf(p.Territory)).ThenBy(p => p.Label).ToList())
        {
            var dl = ImGui.GetWindowDrawList();
            var at = ImGui.GetCursorScreenPos();
            var size = new Vector2(width, ImGui.GetFrameHeight() + Theme.Px(8));
            if (ImGui.InvisibleButton("##" + p.FileName, size)) { editor.Open(p); return; }
            bool hover = ImGui.IsItemHovered();
            if (hover) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            if (hover && p.Missing.Count > 0) Widgets.Tooltip("Can't be run yet: " + string.Join(", ", p.Missing));
            dl.AddRectFilled(at, at + size, Theme.U32(hover ? Theme.CardHover : Theme.Card), Theme.Px(6));
            float y = at.Y + (size.Y - ImGui.GetTextLineHeight()) / 2;
            var tag = p.Missing.Count > 0 ? "Not finished" : $"{p.Steps.Count} steps";
            float tw = ImGui.CalcTextSize(tag).X, half = (width - tw - Theme.Px(48)) / 2;
            dl.AddText(new Vector2(at.X + Theme.Px(12), y), Theme.U32(Theme.Text), Widgets.Fit(p.Label, half));
            dl.AddText(new Vector2(at.X + Theme.Px(24) + half, y), Theme.U32(Theme.TextMuted), Widgets.Fit(Catalog.NameOf(p.Territory), half));
            dl.AddText(new Vector2(at.X + width - Theme.Px(12) - tw, y), Theme.U32(p.Missing.Count > 0 ? Theme.Amber : Theme.TextMuted), tag);
        }
    }

    private static IEnumerable<(PathFile File, string Label)> Files(DutyInfo d)
    {
        var all = Catalog.Options(d, true).Concat(Catalog.Options(d, false)).Where(o => !o.File.Own).Select(o => o.File).Distinct().ToList();
        return all.Select((f, i) => (f, all.Count == 1 ? "Change a copy" : $"Copy {i + 1}: {f.Label}"));
    }

    /// <summary>Opens a route for changing. One that comes with AetherDuty is copied first.</summary>
    public void Edit(DutyInfo d, RouteOption route)
    {
        if (route.File.Own) editor.Open(route.File);
        else Copy(route.File, d.Name);
    }

    private void Copy(PathFile file, string duty)
    {
        editor.Create(file.Territory, duty, file);
        Toasts.Show("This is your own copy. Changes are saved by themselves");
    }

    // ================================================================== editor

    private DutyInfo? Duty => catalog.Duties.Find(d => d.Territory == editor.Territory);

    private void DrawEditor(float width)
    {
        if (Widgets.Button("All routes", ButtonKind.Ghost, small: true, icon: FontAwesomeIcon.ArrowLeft))
        {
            recorder.Stop();
            editor.Close();
            pasted = [];
            return;
        }
        bool inside = Services.ClientState.TerritoryType == editor.Territory && GameUi.InDuty;

        Widgets.BeginCard(width, recorder.On ? Theme.Red : null);
        var name = editor.Name;
        if (Widgets.TextBox("##name", ref name, "Name", Math.Min(Theme.Px(320), Widgets.CardInnerWidth), 80)) editor.Rename(name);
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        Widgets.Colored($"{Catalog.NameOf(editor.Territory)}, {editor.Steps.Count} steps", Theme.TextMuted);
        if (editor.Error.Length > 0) Widgets.Colored(editor.Error, Theme.Red, wrap: true);

        if (recorder.On)
        {
            Widgets.Colored(recorder.Status, Theme.Red);
            RecordButtons(recorder);
        }
        else
        {
            if (Widgets.Button("Record", ButtonKind.Primary, icon: FontAwesomeIcon.Circle, enabled: recorder.CanStart && !session.Running)) { recorder.Start(); }
            Widgets.Tip(!inside ? "Go into the duty to record." : editor.Selected >= 0 ? $"Adds what you do after step {editor.Selected + 1}." : "Adds what you do to the end of the route.");
            ImGui.SameLine();
            if (session.TryingRoute) { if (Widgets.Button("Stop trying", ButtonKind.Danger, icon: FontAwesomeIcon.Stop)) session.Stop(); }
            else if (Widgets.Button("Try from where I am", icon: FontAwesomeIcon.Play, enabled: inside && !session.Running && editor.Steps.Count > 0)) Try(-1, int.MaxValue);
            Widgets.Tip("Runs this route in the duty you're in. It stays inside at the end, and nothing is desynthesized or turned in.");
        }
        ImGui.SameLine();
        if (Widgets.Button("Undo", icon: FontAwesomeIcon.Undo, enabled: editor.CanUndo)) editor.Undo();

        if (Duty is { } d)
        {
            bool used = catalog.RouteFor(d)?.File is { Own: true } f && f.FileName == editor.File?.FileName;
            if (used) Widgets.Colored($"Runs of {d.Name} use this route.", Theme.Good);
            else if (Widgets.Button("Use this route for runs", small: true, icon: FontAwesomeIcon.Check, enabled: editor.File is { Missing.Count: 0 }) && Option(d) is { } o) { catalog.Choose(d, o); cfg.Save(); }
            if (!used) Widgets.Tip("Remembered separately for tanks and other jobs. You can also pick it under Route on the Run page.");
            ImGui.SameLine();
        }
        if (Widgets.Button("Copy to clipboard", ButtonKind.Ghost, small: true, icon: FontAwesomeIcon.Copy)) { ImGui.SetClipboardText(editor.Share()); Toasts.Show("Route copied. Someone else can use Paste a route"); }
        ImGui.SameLine();
        if (Widgets.ConfirmButton("Delete route", small: true, enabled: !recorder.On && !session.Running)) { editor.Delete(); Widgets.EndCard(); return; }
        bool draw = cfg.DrawEditedRoute;
        if (Widgets.ToggleRow("Show the route in the world", ref draw)) { cfg.DrawEditedRoute = draw; cfg.Save(); }
        if (editor.File is { Missing.Count: > 0 } file && editor.Steps.Count > 0) Widgets.Colored("Can't be run yet: " + string.Join(", ", file.Missing), Theme.Amber, wrap: true);
        Widgets.EndCard();

        if (pasted.Count > 0 && Widgets.Callout(width, Theme.Amber, "This route runs chat commands", "Only run it if you know what these do:\n" + string.Join("\n", pasted), "Got it")) pasted = [];
        AddBar(width, inside);
        Steps(width, inside);
    }

    private RouteOption? Option(DutyInfo d) => Catalog.Options(d, Catalog.OnTank).Find(o => o.File.Own && o.File.FileName == editor.File?.FileName);

    private void Try(int from, int last)
    {
        editor.Save();
        if (Duty is not { } d || Option(d) is not { } o) return;
        // With wall-to-wall steps, the way you'd run it.
        if (catalog.RouteFor(d) is { } chosen && chosen.File == o.File) o = chosen;
        if (session.Test(d, o, from, last) is { } problem) Toasts.Show(problem, Theme.Amber);
    }

    /// <summary>What you need within reach while recording, here and in the small window.</summary>
    internal static void RecordButtons(RouteRecorder r, bool small = false)
    {
        if (Widgets.Button("Stop recording", ButtonKind.Danger, small: small, icon: FontAwesomeIcon.Stop)) r.Stop();
        ImGui.SameLine();
        if (Widgets.Button("Boss here", small: small, icon: FontAwesomeIcon.Skull)) r.AddBoss();
        Widgets.Tip("Bosses that BossMod knows are added by themselves. Use this for others, and in Explorer Mode: stand where the boss would be.");
        ImGui.SameLine();
        if (Widgets.Button(r.Pulling ? "Fight here" : "Pull more", small: small, icon: r.Pulling ? FontAwesomeIcon.HandPaper : FontAwesomeIcon.Running)) r.SetPulling(!r.Pulling);
        Widgets.Tip(r.Pulling ? "From here the run stops and fights what's following it." : "From here the run keeps walking while enemies follow, until you press Fight here.");
    }

    private void AddBar(float width, bool inside)
    {
        Widgets.BeginCard(width);
        Widgets.CardTitle(editor.Selected >= 0 ? $"Add after step {editor.Selected + 1}" : "Add to the end");
        if (Widgets.Button("Walk here", icon: FontAwesomeIcon.Walking, enabled: inside)) recorder.AddHere("MoveTo");
        ImGui.SameLine();
        if (Widgets.Button("Boss", icon: FontAwesomeIcon.Skull, enabled: inside)) recorder.AddBoss();
        Widgets.Tip("At your target if that's an enemy, otherwise where you're standing.");
        ImGui.SameLine();
        var target = Usable();
        if (Widgets.Button("Use target", icon: FontAwesomeIcon.HandPointer, enabled: inside && target != null) && target != null) recorder.AddTarget(target);
        Widgets.Tip(target != null ? $"Uses {target.Name.TextValue} from where you're standing." : "Target a door, switch or person first.");
        ImGui.SameLine();
        if (Widgets.Button("Wait", icon: FontAwesomeIcon.Clock)) editor.Add(RouteEditor.Step("Wait", arg: "2000"));
        ImGui.SameLine();
        ImGui.SetNextItemWidth(Theme.Px(170));
        Widgets.PushMenu();
        if (Widgets.BeginSelect("##more", "Something else"))
        {
            foreach (var k in StepKind.All.Where(k => k.Name is not ("MoveTo" or "Boss" or "Interactable" or "Wait")))
            {
                // Away from the duty, your position means nothing to the route.
                using (ImRaii.Disabled(k.Here && !inside))
                    if (ImGui.Selectable(k.Label)) editor.Add(RouteEditor.Step(k.Name, k.Here ? GameUi.Position : default, k.Arg));
                Widgets.Tip(k.Help);
            }
            ImGui.EndCombo();
        }
        Widgets.PopMenu();
        if (!inside) Widgets.Faint("Steps that belong to a place can only be added inside the duty.");
        Widgets.EndCard();
    }

    private static Dalamud.Game.ClientState.Objects.Types.IGameObject? Usable() =>
        Services.Targets.Target is { ObjectKind: ObjectKind.EventObj or ObjectKind.EventNpc } t ? t : null;

    // ================================================================== steps

    private void Steps(float width, bool inside)
    {
        if (editor.Steps.Count == 0) { Widgets.Empty(width, FontAwesomeIcon.Route, "No steps yet", "Press Record and play the duty, or add steps one by one."); return; }
        // Follow along while recording or trying the route out.
        if (recorder.On && editor.Steps.Count != shownCount) scrollTo = editor.Selected >= 0 ? editor.Selected : editor.Steps.Count - 1;
        shownCount = editor.Steps.Count;
        int now = session.TryingRoute ? session.Runner?.Index ?? -1 : -1;
        Widgets.BeginCard(width);
        for (int i = 0; i < editor.Steps.Count; i++)
        {
            using var _ = ImRaii.PushId(i);
            Row(i, i == now, inside);
            if (scrollTo == i) { ImGui.SetScrollHereY(0.7f); scrollTo = -1; }
            if (i == editor.Selected && i < editor.Steps.Count) Details(i, inside);
        }
        Widgets.EndCard();
    }

    private void Row(int i, bool running, bool inside)
    {
        var s = editor.Steps[i];
        var dl = ImGui.GetWindowDrawList();
        var p = ImGui.GetCursorScreenPos();
        var size = new Vector2(Widgets.CardInnerWidth, ImGui.GetTextLineHeight() + Theme.Px(8));
        if (ImGui.InvisibleButton("##row", size)) editor.Selected = editor.Selected == i ? -1 : i;
        bool hover = ImGui.IsItemHovered(), selected = editor.Selected == i;
        if (hover) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        if (hover || selected || running) dl.AddRectFilled(p, p + size, Theme.U32(selected ? Theme.AccentSoft : running ? Theme.Alpha(Theme.Blue, 0.2f) : Theme.CardHover), Theme.Px(5));
        bool remark = PathRules.IsMarker(s);
        float y = p.Y + Theme.Px(4);
        dl.AddText(new Vector2(p.X + Theme.Px(6), y), Theme.U32(Theme.TextFaint), $"{i + 1}");
        Fonts.Icon(dl, StepKind.Of(s)?.Icon ?? (remark ? FontAwesomeIcon.Comment : FontAwesomeIcon.Code), new Vector2(p.X + Theme.Px(50), p.Y + size.Y / 2), running ? Theme.Blue : s.Name == "Boss" ? Theme.Amber : Theme.TextMuted, 0.8f);
        var right = string.Join("   ", new[] { StepKind.When(s), s.HasPosition && inside ? $"{Vector3.Distance(GameUi.Position, s.Position):0} y" : "" }.Where(t => t.Length > 0));
        float rw = ImGui.CalcTextSize(right).X;
        dl.AddText(new Vector2(p.X + size.X - rw - Theme.Px(6), y), Theme.U32(Theme.TextFaint), right);
        dl.AddText(new Vector2(p.X + Theme.Px(70), y), Theme.U32(remark ? Theme.TextFaint : Theme.Text), Widgets.Fit(StepKind.Describe(s, i), size.X - rw - Theme.Px(90)));
    }

    private static void Label(string text)
    {
        ImGui.AlignTextToFramePadding();
        Widgets.Colored(text, Theme.TextMuted);
        ImGui.SameLine();
    }

    private void Details(int i, bool inside)
    {
        var s = editor.Steps[i];
        void Set(PathStep to) => editor.Replace(i, to);
        void Arg(string a) => Set(s with { Args = [a] });
        ImGui.Indent(Theme.Px(44));
        Widgets.Space(2);
        if (StepKind.Of(s) is { } kind) Widgets.Faint(kind.Help);

        switch (s.Name.ToLowerInvariant())
        {
            case "moveto":
                bool line = StepKind.IsOff(s);
                if (Widgets.ToggleRow("In a straight line, without looking for a way around", ref line)) Arg(line ? "false" : "");
                break;
            case "wait" or "automovefor" or "jump":
                Label("Seconds");
                float sec = (int.TryParse(s.Arg(0), out var ms) ? ms : 0) / 1000f;
                if (Widgets.Number("##seconds", ref sec, 0, s.Name.Equals("Wait", StringComparison.OrdinalIgnoreCase) ? 120 : 60, s.Name == "Jump" ? 0.1f : 0.5f)) Arg($"{(int)MathF.Round(sec * 1000)}");
                break;
            case "waitfor":
                Label("Until");
                int w = StepKind.Waits.FindIndex(x => x.Arg.Equals(s.Arg(0), StringComparison.OrdinalIgnoreCase));
                if (Widgets.Select("##until", ref w, StepKind.Waits.Select(x => x.Label).ToList(), Theme.Px(220)) && w >= 0) Arg(StepKind.Waits[w].Arg);
                if (w < 0) { ImGui.SameLine(); Widgets.Colored(s.Arg(0), Theme.TextMuted); }
                break;
            case "killinrange":
                Label("Yalms");
                int range = int.TryParse(s.Arg(0), out var r) ? r : 15;
                if (Widgets.Number("##range", ref range, 3, 100)) Arg($"{range}");
                break;
            case "interactable":
                Label("Object");
                var id = s.Arg(0);
                if (Widgets.TextBox("##object", ref id, "Object ID", Theme.Px(260))) Arg(id);
                ImGui.SameLine();
                if (Widgets.Button("Use my target", small: true, enabled: Usable() != null) && Usable() is { } t) Arg($"{t.BaseId} ({t.Name.TextValue})");
                break;
            case "stopforcombat" or "rotation" or "bossmod":
                int off = StepKind.IsOff(s) ? 1 : 0;
                if (Widgets.Segmented("##on", ref off, ["On", "Off"], Theme.Px(160))) Arg(s.Name.Equals("StopForCombat", StringComparison.OrdinalIgnoreCase) ? (off == 0 ? "True" : "False") : off == 0 ? "ON" : "OFF");
                break;
            case "selectyesno":
                int no = s.Arg(0).Equals("no", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
                if (Widgets.Segmented("##yes", ref no, ["Yes", "No"], Theme.Px(160))) Arg(no == 0 ? "Yes" : "No");
                break;
            case "selectstring":
                Label("Entry, counted from the top");
                int entry = (int.TryParse(s.Arg(0), out var e) ? e : 0) + 1;
                if (Widgets.Number("##entry", ref entry, 1, 30)) Arg($"{entry - 1}");
                break;
            case "chatcommand":
                var cmd = s.Arg(0);
                if (Widgets.TextBox("##command", ref cmd, "/command", Theme.Px(320))) Arg(cmd);
                break;
            case "modifyindex" or "conditionaction" when RouteEditor.Target(s, i) is >= 0 and var to:
                Label("Step");
                int step = to + 1;
                if (Widgets.Number("##step", ref step, 1, editor.Steps.Count) && step - 1 != i) Set(RouteEditor.JumpTo(s, i, step - 1));
                if (s.Name == "ConditionAction") Widgets.Faint("Only when: " + s.Arg(0).Split('&')[0]);
                break;
        }

        // Where
        if (s.HasPosition) Widgets.Colored($"At {s.Position.X:0.0}, {s.Position.Y:0.0}, {s.Position.Z:0.0}", Theme.TextMuted);
        if (Widgets.Button(s.HasPosition ? "Move it to where I am" : "Do it where I am", small: true, enabled: inside)) Set(s with { Position = GameUi.Position });
        if (s.HasPosition)
        {
            ImGui.SameLine();
            if (Widgets.Button("Walk there", small: true, enabled: inside && !session.Running && Ipc.NavReady)) Ipc.PathTo(s.Position);
            if (Ipc.Moving && !session.Running) { ImGui.SameLine(); if (Widgets.Button("Stop walking", small: true)) Ipc.StopMoving(); }
            if (StepKind.Of(s) is { Here: false })
            {
                ImGui.SameLine();
                if (Widgets.Button("Do it anywhere", ButtonKind.Ghost, small: true)) Set(s with { Position = default });
            }
        }

        // When
        int when = s.Tags.Contains("Synced") ? 1 : s.Tags.Contains("Unsynced") ? 2 : 0;
        Label("When");
        if (Widgets.Segmented("##when", ref when, ["Always", "Synced only", "Unsynced only"], Theme.Px(330))) Set(s with { Tags = Tagged(Tagged(s.Tags, "Synced", when == 1), "Unsynced", when == 2) });
        bool w2w = s.Tags.Contains("W2W"), coffers = s.Tags.Contains("Treasure");
        if (Widgets.ToggleRow("Only in wall-to-wall runs", ref w2w)) Set(s with { Tags = Tagged(s.Tags, "W2W", w2w) });
        if (Widgets.ToggleRow("Only when opening coffers, for a detour", ref coffers)) Set(s with { Tags = Tagged(s.Tags, "Treasure", coffers) });
        ConditionList("Only when", s.Conditions, l => Set(s with { Conditions = l }));
        ConditionList("Again while", s.While, l => Set(s with { While = l }));
        ConditionList("Again until", s.Until, l => Set(s with { Until = l }));
        AddCondition(inside, c => Set(s with { Conditions = [.. s.Conditions, c] }));
        var note = s.Note;
        Label("Note");
        if (Widgets.TextBox("##note", ref note, "For yourself", Theme.Px(320))) Set(s with { Note = note });

        // What to do with it
        System.Action? act = null;
        if (Widgets.Button("Try this step", small: true, icon: FontAwesomeIcon.Play, enabled: inside && !session.Running && !recorder.On)) act = () => Try(i, i);
        ImGui.SameLine();
        if (Widgets.Button("Try from here", small: true, icon: FontAwesomeIcon.FastForward, enabled: inside && !session.Running && !recorder.On)) act = () => Try(i, int.MaxValue);
        ImGui.SameLine();
        if (Widgets.IconButton("##up", FontAwesomeIcon.ArrowUp, "Move up")) act = () => editor.Move(i, -1);
        ImGui.SameLine();
        if (Widgets.IconButton("##down", FontAwesomeIcon.ArrowDown, "Move down")) act = () => editor.Move(i, 1);
        ImGui.SameLine();
        if (Widgets.IconButton("##copy", FontAwesomeIcon.Copy, "Add the same step again")) act = () => editor.Add(s);
        ImGui.SameLine();
        if (Widgets.IconButton("##delete", FontAwesomeIcon.Trash, "Delete this step", Theme.Red)) act = () => editor.Remove(i);
        Widgets.Space(6);
        ImGui.Unindent(Theme.Px(44));
        act?.Invoke();
    }

    /// <summary>All of them have to be true.</summary>
    private static void ConditionList(string label, List<System.Text.Json.JsonElement> list, Action<List<System.Text.Json.JsonElement>> set)
    {
        for (int n = 0; n < list.Count; n++)
        {
            using var _ = ImRaii.PushId($"{label}{n}");
            int at = n;
            if (Widgets.IconButton("##remove", FontAwesomeIcon.Times, "Remove this condition")) { set(list.Where((_, i) => i != at).ToList()); return; }
            ImGui.SameLine();
            Label(n == 0 ? label : "and");
            Widgets.Colored(Conditions.Describe(list[n]), Theme.Text);
            if (Conditions.Distance(list[n]) is not { } d) continue;
            ImGui.SameLine();
            float yalms = d.Yalms;
            if (Widgets.Number("##yalms", ref yalms, 1, 200, 1)) { set(list.Select((c, i) => i == at ? Conditions.Near(d.Place, yalms, d.Near) : c).ToList()); return; }
        }
    }

    private static void AddCondition(bool inside, Action<System.Text.Json.JsonElement> add)
    {
        ImGui.SetNextItemWidth(Theme.Px(220));
        Widgets.PushMenu();
        if (Widgets.BeginSelect("##condition", "Add a condition"))
        {
            foreach (var (role, label) in Conditions.Roles) if (ImGui.Selectable(label)) add(Conditions.Role(role));
            var target = Usable();
            using (ImRaii.Disabled(target == null))
            {
                var name = target?.Name.TextValue ?? "My target";
                if (ImGui.Selectable($"{name} can be used##can") && target != null) add(Conditions.Usable(target.BaseId, true));
                if (ImGui.Selectable($"{name} can't be used##cannot") && target != null) add(Conditions.Usable(target.BaseId, false));
            }
            using (ImRaii.Disabled(!inside))
            {
                if (ImGui.Selectable("You're near where you stand now")) add(Conditions.Near(GameUi.Position, 15, true));
                if (ImGui.Selectable("You're far from where you stand now")) add(Conditions.Near(GameUi.Position, 15, false));
            }
            ImGui.EndCombo();
        }
        Widgets.PopMenu();
        Widgets.Tip("The step is left out unless all its conditions are true. Target a door or switch first to use it here.");
    }

    private static HashSet<string> Tagged(HashSet<string> tags, string tag, bool on)
    {
        var res = new HashSet<string>(tags, StringComparer.OrdinalIgnoreCase);
        if (on) res.Add(tag); else res.Remove(tag);
        return res;
    }
}
