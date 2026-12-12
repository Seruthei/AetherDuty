using System;
using System.Linq;
using System.Numerics;
using AetherDuty.Game;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Windowing;

namespace AetherDuty.Windows;

/// <summary>A small window while a run is going: what it's doing, and pause and stop within reach.</summary>
public sealed class Overlay : Window
{
    private readonly Configuration cfg;
    private readonly Session session;
    private readonly MainWindow main;
    private readonly Duty.RouteRecorder recorder;

    public Overlay(Configuration cfg, Session session, MainWindow main, Duty.RouteRecorder recorder)
        : base("AetherDuty overlay###AetherDutyOverlay", ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoFocusOnAppearing)
    {
        (this.cfg, this.session, this.main, this.recorder) = (cfg, session, main, recorder);
        IsOpen = true;
        RespectCloseHotkey = false;                                      // Escape shouldn't take the pause button away
        DisableWindowSounds = true;
    }

    public override bool DrawConditions() => !main.IsOpen && (recorder.On || (session.Running && cfg.Overlay));
    public override void PreDraw() => Theme.Push(Theme.Px(14, 12));
    public override void PostDraw() => Theme.Pop();

    public override void Draw()
    {
        Widgets.Reset();
        float width = Theme.Px(330);
        if (recorder.On)
        {
            Widgets.Colored($"Recording a route, {recorder.Added} steps", Theme.Text);
            Widgets.Colored(recorder.Pulling && recorder.Status == "Recording" ? "Walking through fights" : recorder.Status, Theme.Red);
            RoutesPage.RecordButtons(recorder, small: true);
            ImGui.SameLine();
            if (Widgets.IconButton("##open", FontAwesomeIcon.Expand, "Open AetherDuty")) main.IsOpen = true;
            return;
        }
        Widgets.Colored(Widgets.Fit(session.Current?.Name ?? (session.Doing.Length > 0 ? session.Doing : "AetherDuty"), width - Theme.Px(80)), Theme.Text);
        var time = session.Elapsed.Elapsed.ToString(@"h\:mm\:ss");
        ImGui.SameLine(ImGui.GetCursorPosX() + width - ImGui.CalcTextSize(time).X);
        Widgets.Colored(time, Theme.TextFaint);

        var (text, color) = Line(session);
        var shown = Widgets.Fit(text, width);
        Widgets.Colored(shown, color);
        if (shown != text) Widgets.Tip(text);
        Widgets.ProgressBar(session.RouteProgress, width, Theme.Px(5), session.Paused ? Theme.Amber : null);

        if (Cleanup.Upkeep.Low(cfg) is { Count: > 0 } low)
        {
            Widgets.Colored(Widgets.Fit(Cleanup.Upkeep.LowText(low), width), Theme.Amber);
            Widgets.Tip(string.Join("\n", low.Select(Cleanup.Upkeep.LowText)));
        }

        Buttons(session, small: true);
        ImGui.SameLine();
        if (Widgets.IconButton("##report", FontAwesomeIcon.Bug, "Report a problem", session.PauseReason.Length > 0 ? Theme.Amber : null)) main.OpenReport();
        ImGui.SameLine();
        if (Widgets.IconButton("##open", FontAwesomeIcon.Expand, "Open AetherDuty")) main.IsOpen = true;
    }

    /// <summary>What's going on, for this window and the main one.</summary>
    internal static (string Text, Vector4 Color) Line(Session s) =>
        !s.Paused ? (s.Status, Theme.Blue) : (s.PauseReason.Length > 0 ? "Paused: " + s.PauseReason : "Paused. You have the controls", Theme.Amber);

    internal static void Buttons(Session s, bool small = false)
    {
        if (s.Paused)
        {
            if (Widgets.Button("Resume", ButtonKind.Primary, small: small, icon: FontAwesomeIcon.Play)) s.Resume();
            Widgets.Tip("Carries on from where you are now.");
        }
        else
        {
            if (Widgets.Button("Pause", small: small, icon: FontAwesomeIcon.Pause)) s.Hold();
            Widgets.Tip("Gives you the controls until you press Resume. The run carries on from where you are then.");
        }
        if (!s.Testing)
        {
            ImGui.SameLine();
            if (Widgets.Button(s.StopAfterRun ? "Keep going" : "Finish run", small: small)) s.StopAfterRun = !s.StopAfterRun;
            Widgets.Tip(s.StopAfterRun ? "Stopping after this run. Click to carry on." : "Stop once the current run is done.");
        }
        ImGui.SameLine();
        if (Widgets.Button("Stop", ButtonKind.Danger, small: small, icon: FontAwesomeIcon.Stop)) s.Stop();
        Widgets.Tip(s.Doing.Length > 0 ? "Stops this." : s.Testing ? "Stops trying the route." : "Ends the runs now. Press Start inside the duty to carry on there.");
    }
}
