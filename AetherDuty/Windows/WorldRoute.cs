using System;
using System.Collections.Generic;
using System.Numerics;
using AetherDuty.Duty;
using AetherDuty.Game;
using Dalamud.Bindings.ImGui;

namespace AetherDuty.Windows;

/// <summary>Draws a route's steps in the game world, with a line from each to the next.</summary>
public sealed class WorldRoute(Configuration cfg, Session session, RouteEditor editor, RouteRecorder recorder, RoutesPage page)
{
    private const float Range = 70;

    public void Draw()
    {
        if (GameUi.Loading || GameUi.Occupied && !GameUi.InCombat || Services.ObjectTable.LocalPlayer == null) return;
        bool editing = editor.IsOpen && cfg.DrawEditedRoute && Services.ClientState.TerritoryType == editor.Territory && (recorder.On || session.TryingRoute || Environment.TickCount64 - page.DrawnAt < 500);
        if (editing) Draw(editor.Steps, session.TryingRoute ? session.Runner?.Index ?? -1 : editor.Selected);
        else if (cfg.DrawRunRoute && session.Runner is { } r) Draw(r.Steps, r.Index);
    }

    private static void Draw(List<PathStep> steps, int current)
    {
        var dl = ImGui.GetBackgroundDrawList();
        var me = GameUi.Position;
        uint line = Theme.U32(Theme.Alpha(Theme.Accent, 0.65f)), straight = Theme.U32(Theme.Alpha(Theme.Amber, 0.75f)), black = Theme.U32(new Vector4(0, 0, 0, 0.7f));
        Vector3? before = null;
        for (int i = 0; i < steps.Count; i++)
        {
            var s = steps[i];
            if (!s.HasPosition || PathRules.IsMarker(s)) continue;
            bool near = Vector3.Distance(s.Position, me) < Range;
            // A long way from one to the next means you're taken there, not walking.
            if (before is { } b && (near || Vector3.Distance(b, me) < Range) && Vector3.Distance(b, s.Position) < 120)
                Line(dl, b, s.Position, s.Name == "MoveTo" && StepKind.IsOff(s) ? straight : line);
            before = s.Position;
        }
        for (int i = 0; i < steps.Count; i++)
        {
            var s = steps[i];
            if (!s.HasPosition || PathRules.IsMarker(s) || Vector3.Distance(s.Position, me) > Range) continue;
            if (!Services.GameGui.WorldToScreen(s.Position, out var p)) continue;
            bool now = i == current;
            var color = now ? Theme.Blue : s.Name switch { "Boss" => Theme.Red, "MoveTo" => Theme.Accent, _ => Theme.Teal };
            dl.AddCircleFilled(p, Theme.Px(now ? 7 : 5), Theme.U32(color));
            dl.AddCircle(p, Theme.Px(now ? 7 : 5), black);
            if (!now && Vector3.Distance(s.Position, me) > 40) continue;
            var text = s.Name == "MoveTo" && !now ? $"{i + 1}" : $"{i + 1} {StepKind.Describe(s, i)}";
            // Steps in the same place are written under each other.
            int row = 0;
            for (int k = i - 1; k >= 0 && i - k < 8; k--) if (steps[k].HasPosition && Vector3.Distance(steps[k].Position, s.Position) < 0.5f) row++;
            var at = p + new Vector2(Theme.Px(10), -ImGui.GetTextLineHeight() / 2 + row * ImGui.GetTextLineHeight());
            dl.AddText(at + Vector2.One, black, text);
            dl.AddText(at, Theme.U32(now ? Theme.Blue : Theme.Text), text);
        }
    }

    /// <summary>In short pieces, so a line that runs behind the camera isn't drawn across the screen.</summary>
    private static void Line(ImDrawListPtr dl, Vector3 a, Vector3 b, uint color)
    {
        int n = Math.Clamp((int)(Vector3.Distance(a, b) / 2), 1, 60);
        Vector2 from = default;
        bool had = false;
        for (int i = 0; i <= n; i++)
        {
            bool ok = Services.GameGui.WorldToScreen(Vector3.Lerp(a, b, (float)i / n), out var p, out _);
            if (ok && had) dl.AddLine(from, p, color, Theme.Px(2.5f));
            (from, had) = (p, ok);
        }
    }
}
