using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace AetherUI;

/// <summary>
/// The living header: aether drifting off the crest, in the look's colors, that shows what the plugin is doing
/// without a word. Idle, it drifts. While something runs, it streams across the header and a light rides the
/// progress line. When the run ends, it bursts once. When something has failed, it turns red and sinks.
/// AppWindow draws it; a plugin does nothing. Nothing here is remembered per mote and nothing is allocated:
/// where each one is comes from its number and the clock.
/// </summary>
internal sealed class HeaderScene
{
    private const int Motes = 30;

    private float flow;      // 0 drifting, 1 streaming
    private float alarm;     // 0 fine, 1 failed
    private float travel;    // how far the stream has run: it speeds up and slows down smoothly
    private double burstAt = -10, failAt = -10;
    private bool wasFailed;
    private bool wasRunning;
    private double last;

    /// <summary>One burst from the crest, for a moment worth marking. A finished run does it by itself.</summary>
    public void Burst() => burstAt = ImGui.GetTime();

    private static float Hash(int i, int salt)
    {
        uint x = (uint)(i * 374761393 + salt * 668265263);
        x = (x ^ (x >> 13)) * 1274126177;
        return ((x ^ (x >> 16)) & 0xFFFFFF) / (float)0x1000000;
    }

    public void Draw(ImDrawListPtr dl, Vector2 pos, float w, float h, Vector2 crest, bool running, float? progress, bool failed, ImDrawFlags corners)
    {
        double now = ImGui.GetTime();
        float dt = (float)Math.Clamp(now - last, 0, 0.1);
        last = now;
        if (wasRunning && !running && !failed) Burst();
        wasRunning = running;
        if (failed && !wasFailed) failAt = now;
        wasFailed = failed;

        bool moving = Looks.Motion;
        float ease = 1 - MathF.Exp(-dt * 3f);
        flow += ((running ? 1 : 0) - flow) * ease;
        alarm += ((failed ? 1 : 0) - alarm) * ease;
        travel += dt * (0.02f + 0.33f * flow) * (1 - 0.7f * alarm);
        float t = moving ? (float)now : 0, run = moving ? travel : 0;
        float s = Theme.Scale, a = ImGui.GetStyle().Alpha;

        Vector4 Tone(float mix) => Vector4.Lerp(Vector4.Lerp(Theme.GradientA, Theme.GradientB, mix), Theme.Red, alarm * 0.85f);

        dl.PushClipRect(pos + new Vector2(2 * s, 2 * s), pos + new Vector2(w - 2 * s, h), true);

        // ---- failed: the whole header goes red, slowly breathing, with a hard flash the moment it happens
        if (alarm > 0.01f)
        {
            float breath = moving ? 0.78f + 0.22f * MathF.Sin(t * 2.4f) : 1;
            float struck = (float)(now - failAt), flash = moving && struck is >= 0 and < 0.7f ? 1 - struck / 0.7f : 0;
            float k = alarm * a;
            Paint.Gradient(dl, pos, pos + new Vector2(w, h), Theme.Red with { W = (0.30f * breath + 0.35f * flash) * k },
                           Theme.Red with { W = (0.07f * breath + 0.25f * flash) * k }, Theme.Px(12), corners);
            // Light pooling at the bottom, where everything is sinking to.
            dl.AddRectFilledMultiColor(pos + new Vector2(0, h * 0.45f), pos + new Vector2(w, h),
                                       Theme.U32(Theme.Red with { W = 0 }), Theme.U32(Theme.Red with { W = 0 }),
                                       Theme.U32(Theme.Red with { W = 0.20f * breath * k }), Theme.U32(Theme.Red with { W = 0.30f * breath * k }));
            dl.AddRectFilled(pos + new Vector2(0, h - 2.5f * s), pos + new Vector2(w, h), Theme.U32(Theme.Red with { W = (0.75f * breath + 0.25f * flash) * k }));
            // A warning ring around the crest that beats outward.
            float beat = moving ? t * 0.9f % 1f : 0.3f;
            dl.AddCircle(crest, (19 + 12 * beat) * s, Theme.U32(Theme.Red with { W = 0.75f * (1 - beat) * k }), 40, 2 * s);
            Paint.Glow(dl, crest, 46 * s, Theme.Red, (0.55f * breath + 0.4f * flash) * k);
        }

        // ---- the stream: three ribbons of light that only show while something runs
        if (flow > 0.02f)
        {
            const int Steps = 36;
            for (int r = 0; r < 3; r++)
            {
                float phase = r * 2.1f, lift = h * (0.30f + 0.2f * r);
                Vector2 before = default;
                for (int i = 0; i <= Steps; i++)
                {
                    float u = i / (float)Steps, x = pos.X + u * w;
                    float y = pos.Y + lift + MathF.Sin(u * 5.2f + phase - t * (1.1f + 0.25f * r)) * h * 0.13f
                                           + MathF.Sin(u * 11f - t * 0.7f + phase) * h * 0.035f;
                    var at = new Vector2(x, y);
                    if (i > 0)
                    {
                        // Brightest where its own light is passing, and gone at both ends of the header.
                        float pulse = 0.5f + 0.5f * MathF.Sin(u * 6.283f * 1.5f - t * 2.2f + phase);
                        float fade = MathF.Sin(u * MathF.PI);
                        float alpha = flow * fade * (0.07f + 0.26f * pulse * pulse) * a;
                        dl.AddLine(before, at, Theme.U32(Tone(u) with { W = alpha }), (1.2f + 0.9f * pulse) * s);
                    }
                    before = at;
                }
            }
        }

        // ---- the motes
        for (int i = 0; i < Motes; i++)
        {
            float seed = Hash(i, 1), depth = 0.35f + 0.65f * Hash(i, 2);
            // Each one crosses the header again and again. Idle they rise off the crest and thin out to the
            // right; streaming they spread over the whole width and run with the ribbons.
            float life = (seed + run * (0.5f + depth)) % 1f;
            float reach = (0.30f + 0.70f * flow) * w;
            float x = crest.X + life * reach * (0.35f + 0.65f * depth) + (Hash(i, 3) - 0.5f) * 18 * s;
            float sway = MathF.Sin(t * (0.5f + depth) + seed * 30f) * 4 * s;
            float y = pos.Y + h * (0.12f + 0.76f * Hash(i, 4)) + sway
                      - life * h * 0.22f * (1 - flow) * (1 - alarm)   // drifting up when idle
                      + life * h * 0.30f * alarm;                      // sinking when something failed
            float twinkle = 0.55f + 0.45f * MathF.Sin(t * (1.3f + 2f * Hash(i, 5)) + seed * 50f);
            float fade = MathF.Sin(life * MathF.PI);                   // in and out, never popping
            float alpha = fade * twinkle * depth * (0.42f + 0.25f * flow + 0.30f * alarm) * a;
            if (alpha < 0.01f) continue;
            float size = (0.9f + 1.7f * depth) * s;
            var c = new Vector2(x, y);
            var tone = Tone(Hash(i, 6));
            dl.AddCircleFilled(c, size * 3.2f, Theme.U32(tone with { W = alpha * 0.22f }), 12);
            dl.AddCircleFilled(c, size, Theme.U32(Vector4.Lerp(tone, Theme.White, 0.45f * (1 - alarm)) with { W = alpha }), 10);
            // A short tail while streaming, so speed reads as speed.
            if (flow > 0.3f) dl.AddLine(c, c - new Vector2(size * 7 * flow, 0), Theme.U32(tone with { W = alpha * 0.45f }), size);
        }

        // ---- a light riding the front of the progress line
        if (progress is { } p && flow > 0.05f)
        {
            var head = new Vector2(pos.X + w * Math.Clamp(p, 0, 1), pos.Y + h - 1.5f * s);
            float beat = 0.75f + 0.25f * MathF.Sin(t * 5f);
            var lit = Vector4.Lerp(Tone(1), Theme.White, 0.5f);
            Paint.Glow(dl, head, 20 * s, lit, 0.55f * flow * beat * a);
            dl.AddCircleFilled(head, 2.2f * s, Theme.U32(Theme.White with { W = 0.9f * flow * a }), 12);
        }

        // ---- the burst: the run is done. The whole header lights up, the line completes, light and sparks
        // rush from the crest to the far end, and it all settles back to the drift.
        const float Long = 2.2f;
        float since = (float)(now - burstAt);
        if (moving && since is >= 0 and < Long)
        {
            float k = since / Long, outE = 1 - MathF.Pow(1 - k, 3), fade = (1 - k) * (1 - k);
            var lit = Vector4.Lerp(Tone(0.5f), Theme.White, 0.35f);
            var hot = Vector4.Lerp(Tone(0.5f), Theme.White, 0.8f);

            // The header itself flashes in the look's color, brightest at the start.
            float flash = MathF.Max(0, 1 - since / 0.9f);
            Paint.Gradient(dl, pos, pos + new Vector2(w, h), Tone(0) with { W = (0.42f * flash + 0.14f * fade) * a },
                           Tone(1) with { W = (0.30f * flash + 0.08f * fade) * a }, Theme.Px(12), corners);

            // The progress line, complete from edge to edge, glowing and then letting go.
            Paint.Brand(dl, pos + new Vector2(0, h - 3.5f * s), pos + new Vector2(w, h), 0, 0.5f, fade * a);
            dl.AddRectFilledMultiColor(pos + new Vector2(0, h * 0.5f), pos + new Vector2(w, h),
                                       Theme.U32(lit with { W = 0 }), Theme.U32(lit with { W = 0 }),
                                       Theme.U32(lit with { W = 0.22f * fade * a }), Theme.U32(lit with { W = 0.22f * fade * a }));

            // A wave of light that crosses the header once, with a bright leading edge.
            float sx = pos.X + outE * (w + 260 * s) - 60 * s, band = 220 * s;
            Paint.Gradient(dl, new Vector2(sx - band, pos.Y), new Vector2(sx, pos.Y + h), hot with { W = 0 }, hot with { W = 0.42f * (1 - k) * a });
            Paint.Gradient(dl, new Vector2(sx, pos.Y), new Vector2(sx + band * 0.18f, pos.Y + h), hot with { W = 0.42f * (1 - k) * a }, hot with { W = 0 });
            dl.AddLine(new Vector2(sx, pos.Y), new Vector2(sx, pos.Y + h), Theme.U32(Theme.White with { W = 0.55f * (1 - k) * a }), 1.5f * s);

            // The crest flares, and two rings leave it.
            Paint.Glow(dl, crest, (40 + 50 * outE) * s, hot, 0.9f * fade * a);
            dl.AddCircle(crest, (18 + 130 * outE) * s, Theme.U32(lit with { W = 0.70f * (1 - k) * a }), 64, (4f - 3f * k) * s);
            dl.AddCircle(crest, (18 + 70 * outE) * s, Theme.U32(hot with { W = 0.45f * (1 - k) * a }), 48, 1.6f * s);

            // Sparks thrown the length of the header, each with a tail.
            for (int i = 0; i < 36; i++)
            {
                float speed = 0.45f + 0.75f * Hash(i, 8), rise = (Hash(i, 9) - 0.5f) * h * 0.95f;
                float far = outE * speed * (w - crest.X + pos.X);
                var at = new Vector2(crest.X + far, crest.Y + rise * MathF.Min(1, outE * 2.2f));
                float size = (1.3f + 1.9f * Hash(i, 10)) * (1 - 0.6f * k) * s;
                float alpha = (1 - k) * (0.55f + 0.45f * Hash(i, 11)) * a;
                var tone = Vector4.Lerp(Tone(Hash(i, 6)), Theme.White, 0.5f);
                dl.AddLine(at, at - new Vector2((28 + 60 * speed) * (1 - k) * s, rise * 0.05f), Theme.U32(tone with { W = alpha * 0.5f }), size);
                dl.AddCircleFilled(at, size * 3f, Theme.U32(tone with { W = alpha * 0.22f }), 12);
                dl.AddCircleFilled(at, size, Theme.U32(Theme.White with { W = alpha }), 10);
            }
        }

        dl.PopClipRect();
    }
}
