using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace AetherDuty.Windows;

/// <summary>
/// The AetherDuty crest: a dungeon's stone gate with an aether portal in it, at the top of golden steps.
/// </summary>
internal static class Crest
{
    private const int Stones = 5;
    private const float Outer = 9.2f, Inner = 5.9f, Spring = -1.6f, Floor = 7.8f;

    private static uint C(float r, float g, float b, float a = 1) => Theme.U32(new Vector4(r, g, b, a));

    public static void Draw(ImDrawListPtr dl, Vector2 c, float radius)
    {
        float t = (float)ImGui.GetTime(), s = radius / 16f;              // drawn for a 32x32 box
        Vector2 At(float x, float y) => c + new Vector2(x, y) * s;
        Vector2 Arc(float r, float turn) => At(-MathF.Cos(turn * MathF.PI) * r, Spring - MathF.Sin(turn * MathF.PI) * r);

        Paint.Brand(dl, At(-16, -16), At(16, 16), 9f * s);
        dl.AddCircleFilled(At(0, -1), 13f * s, C(1, 1, 1, 0.10f), 40);

        // The portal: dark at the edge, brighter towards the middle, slowly breathing.
        float glow = 0.5f + 0.5f * MathF.Sin(t * 1.8f);
        void Opening(float inset, uint color)
        {
            float r = Inner + 0.4f - inset;
            dl.PathLineTo(At(-r, Floor));
            for (int i = 0; i <= 16; i++) dl.PathLineTo(Arc(r, i / 16f));
            dl.PathLineTo(At(r, Floor));
            dl.PathFillConvex(color);
        }
        Opening(0, C(0.17f, 0.11f, 0.40f));
        Opening(1.2f, C(0.30f, 0.27f, 0.75f, 0.75f));
        Opening(2.4f, C(0.36f, 0.62f, 0.98f, 0.55f + 0.2f * glow));
        Opening(3.7f, C(0.72f, 0.95f, 1f, 0.6f + 0.3f * glow));

        // Pillars and arch, lit from the right.
        dl.AddRectFilled(At(-Outer, Spring), At(-Inner, Floor), C(0.66f, 0.77f, 0.99f));
        dl.AddRectFilled(At(Inner, Spring), At(Outer, Floor), C(1, 1, 1));
        for (int i = 0; i < Stones; i++)
        {
            float a = i / (float)Stones, b = (i + 1) / (float)Stones, light = i / (float)(Stones - 1);
            dl.AddQuadFilled(Arc(Outer, a), Arc(Outer, b), Arc(Inner, b), Arc(Inner, a), C(0.66f + 0.34f * light, 0.77f + 0.23f * light, 0.99f + 0.01f * light));
        }
        var joint = C(0.25f, 0.20f, 0.45f, 0.35f);
        for (int i = 0; i <= Stones; i++) dl.AddLine(Arc(Outer, i / (float)Stones), Arc(Inner, i / (float)Stones), joint, 0.5f * s);
        foreach (var x in new[] { -Outer, Inner }) dl.AddLine(At(x, 3.2f), At(x + Outer - Inner, 3.2f), joint, 0.5f * s);

        // Keystone and steps.
        dl.AddQuadFilled(At(0, -13f), At(0, -5.8f), At(-2.5f, -9.6f), At(-2.5f, -9.6f), C(0.95f, 0.76f, 0.42f));
        dl.AddQuadFilled(At(0, -13f), At(2.5f, -9.6f), At(2.5f, -9.6f), At(0, -5.8f), C(1f, 0.91f, 0.64f));
        dl.AddRectFilled(At(-10.4f, Floor), At(10.4f, Floor + 2), C(1f, 0.89f, 0.60f), 0.5f * s);
        dl.AddRectFilled(At(-12, Floor + 2), At(12, Floor + 4), C(0.91f, 0.72f, 0.42f), 0.5f * s);

        dl.AddRectFilled(At(-2.8f, Floor), At(2.8f, Floor + 2), C(0.86f, 0.98f, 1f, 0.45f + 0.35f * glow));

        Sparkle(dl, At(10.6f, -9.8f), 3.6f * s, 0.6f + 0.4f * MathF.Sin(t * 3.1f));
        Sparkle(dl, At(-10.8f, -8.4f), 2.4f * s, 0.6f + 0.4f * MathF.Sin(t * 2.3f + 2f));
    }

    private static void Sparkle(ImDrawListPtr dl, Vector2 p, float r, float alpha)
    {
        uint color = C(1f, 0.95f, 0.75f, alpha);
        float w = r * 0.24f;
        dl.AddQuadFilled(p + new Vector2(0, -r), p + new Vector2(w, 0), p + new Vector2(0, r), p + new Vector2(-w, 0), color);
        dl.AddQuadFilled(p + new Vector2(-r, 0), p + new Vector2(0, -w), p + new Vector2(r, 0), p + new Vector2(0, w), color);
    }
}