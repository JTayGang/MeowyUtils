using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Interface.ManagedFontAtlas;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using static SkyrimCompass.Gfx;

namespace SkyrimCompass;

// The compass strip: frame, limit-break strands, ticks, labels and center pip.
public sealed partial class CompassHud
{
    private const float LbFadeDur = 2f, LbDropThresh = 0.4f;

    private static readonly (float Deg, string Label, bool IsMajor)[] Directions =
    [
        (0f, "N", true), (45f, "NE", false), (90f, "E", true), (135f, "SE", false),
        (180f, "S", true), (225f, "SW", false), (270f, "W", true), (315f, "NW", false),
    ];

    private float _lbTracked = 0f, _lbFrozen = 0f, _lbFadeStart = -1f;

    private float _tickLabelH;
    private readonly Dictionary<string, Vector2> _dirLabelSizeCache = new();
    private IFontHandle? _labelMetricsFont;

    private void RenderBar(ImDrawListPtr dl, float bx, float by, float bw, float bh, float heading,
        IPlayerCharacter player, Vector3 origin, float now, bool inDuty)
    {
        float cx = bx + bw * 0.5f, cy = by + bh * 0.5f;
        float halfW = bw * 0.5f, halfVis = _cfg.VisibleDegrees * 0.5f, lens = _cfg.LensStrength;

        var frame = new NordicFrame(bx, by, bw, bh);
        uint border = C(_cfg.BorderColor);
        DrawPlate(dl, frame);
        frame.DrawRails(dl, border);
        DrawLimitBreak(dl, frame, bx, bw, now);
        DrawCenterPip(dl, cx, by, WithAlpha(C(_cfg.CardinalColor), 0.95f));

        // Labels and ticks slide out of sight at the knots.
        float clipInset = frame.RailInset * 0.85f;
        dl.PushClipRect(V(bx + clipInset, by), V(bx + bw - clipInset, by + bh), true);
        var fontHandle = _fonts.Get(BaseFontPx * _cfg.FontScale);
        using var fontScope = fontHandle.Available ? fontHandle.Push() : null;
        DrawTicksAndLabels(dl, cx, frame, halfVis, halfW, lens, heading, fontHandle);
        RenderMarkers(dl, cx, cy, halfVis, halfW, lens, heading, player, origin, inDuty);
        dl.PopClipRect();

        frame.DrawCaps(dl, border);
    }

    private void DrawPlate(ImDrawListPtr dl, in NordicFrame frame)
    {
        // The ends darken so labels sink into the caps; the center carries a faint warm light.
        Vector4 bg = _cfg.BackgroundColor;
        var edge = new Vector4(bg.X * 0.45f, bg.Y * 0.45f, bg.Z * 0.45f, MathF.Min(1f, bg.W * 1.12f));
        frame.DrawPlate(dl, C(bg), C(edge), C(Vector4.Lerp(bg, new Vector4(0.9f, 0.70f, 0.35f, bg.W), 0.08f)));
    }

    // Each full bar adds another pair of strands per rail, flowing in from the caps until they meet in the middle.
    private void DrawLimitBreak(ImDrawListPtr dl, in NordicFrame frame, float bx, float bw, float now)
    {
        float rawLb = GetLB();
        float shown = UpdateFadeOut(ref _lbTracked, ref _lbFrozen, ref _lbFadeStart,
            rawLb, rawLb < _lbTracked - LbDropThresh, false, true, now, LbFadeDur, out float drain);
        if (!_cfg.ShowLimitBreakGlow) return;

        // Slightly inside the knots, so the strands seem to come out of the weave.
        float x0 = bx + frame.RailInset * 0.7f, x1 = bx + bw - frame.RailInset * 0.7f;
        ReadOnlySpan<(Vector2, Vector2)> places =
        [
            (V(x0, frame.RailTop), V(1f, 1f)), (V(x1, frame.RailTop), V(-1f, 1f)),
            (V(x0, frame.RailBottom), V(1f, -1f)), (V(x1, frame.RailBottom), V(-1f, -1f)),
        ];
        for (int bar = 0; bar < 3; bar++)
        {
            float fill = Math.Clamp(shown - bar, 0f, 1f);
            if (fill <= 0f) break;
            Vector4 col = bar == 0 ? _cfg.LimitBreakGlowColor : bar == 1 ? _cfg.LimitBreakGlowColor2 : _cfg.LimitBreakGlowColor3;
            // Lower bars settle back a little as the next one builds, so each color stays readable in the braid.
            float dim = 1f - 0.35f * Math.Clamp(shown - bar - 1f, 0f, 1f);
            new MagicStrands
            {
                Length = (x1 - x0) * 0.5f * fill,
                Color = WithAlpha(C(col), dim * PulseIntensity(now * (1f + bar * 0.3f) + bar * 3.7f)),
                Strands = 2, Motes = 2,
                Amp = 3f + bar * 0.9f, WaveLen = 74f - bar * 9f, Core = 1.45f, Glow = 5.5f,
                Phase = now * (1.7f + bar * 0.45f), Seed = bar * 0.19f,
                AnchorSpread = 0.35f, TipStart = Lerp(0.6f, 1f, fill), Grow = 1f, Drain = drain,
            }.Draw(dl, places);
        }
    }

    // Drawn before ticks, labels and markers so they all sit on top of it.
    private static void DrawCenterPip(ImDrawListPtr dl, float cx, float by, uint col)
    {
        const float h = 10f, w = 6f;
        dl.AddTriangleFilled(V(cx + 1f, by + h + 2f), V(cx - w + 1f, by + 1f), V(cx + w + 1f, by + 1f), 0x55000000u);
        dl.AddTriangleFilled(V(cx, by + h + 1f), V(cx - w, by), V(cx + w, by), col);
    }

    private void DrawTicksAndLabels(ImDrawListPtr dl, float cx, in NordicFrame frame,
        float halfVis, float halfW, float lens, float heading, IFontHandle fontHandle)
    {
        float ext = halfVis * lens;
        uint tick = C(_cfg.TickColor), card = C(_cfg.CardinalColor), inter = C(_cfg.IntercardinalColor);
        float fontSize = ImGui.GetFontSize();
        var font = ImGui.GetFont();
        float labelTop = frame.RailTop + 1f, tickBase = frame.RailBottom - 1f;
        // Cache text sizes only once the font is Available; before that CalcTextSize measures the fallback font.
        bool fontReady = fontHandle.Available;
        if (!fontReady || _labelMetricsFont != fontHandle)
        {
            _tickLabelH = ImGui.CalcTextSize("N").Y;
            _dirLabelSizeCache.Clear();
            _labelMetricsFont = fontReady ? fontHandle : null;
        }
        float maxTickH = Math.Clamp(tickBase - (labelTop + _tickLabelH), 3f, MathF.Max(3f, (frame.RailBottom - frame.RailTop) * 0.5f));

        int firstTick = (int)MathF.Floor((heading - ext - 2f) / 5f) * 5;
        int tickCount = ext >= 180f ? 72 : Math.Min(72, (int)MathF.Ceiling((ext * 2f + 4f) / 5f) + 2);
        for (int i = 0; i < tickCount; i++)
        {
            int d = (firstTick + i * 5) % 360;
            if (d < 0) d += 360;
            float delta = Delta(heading, d);
            if (MathF.Abs(delta) > ext + 2f) continue;
            float sx = cx + Project(delta, halfVis, halfW, lens);
            bool is90 = d % 90 == 0, is45 = d % 45 == 0, is10 = d % 10 == 0;
            float th = maxTickH * (is90 ? 1f : is45 ? 0.8f : is10 ? 0.55f : 0.35f);
            float la = LensEdgeAlpha(delta, halfVis, ext);
            dl.AddLine(V(sx, tickBase - th), V(sx, tickBase), WithAlpha(is90 ? card : tick, la), is90 ? 2f : 1f);
        }

        foreach (var (deg, label, isMajor) in Directions)
        {
            float delta = Delta(heading, deg);
            if (MathF.Abs(delta) > ext + 10f) continue;
            float sx = cx + Project(delta, halfVis, halfW, lens);
            if (!_dirLabelSizeCache.TryGetValue(label, out var sz))
            {
                sz = ImGui.CalcTextSize(label);
                _dirLabelSizeCache[label] = sz;
            }
            float tx = sx - sz.X * 0.5f;
            float la = LensEdgeAlpha(delta, halfVis * 0.88f, ext);
            dl.AddText(font, fontSize, V(tx + 1f, labelTop + 1f), WithAlpha(0xBB000000u, la), label);
            dl.AddText(font, fontSize, V(tx, labelTop), WithAlpha(isMajor ? card : inter, la), label);
        }
    }

    private static unsafe float GetLB()
    {
        var ui = UIState.Instance();
        if (ui == null) return 0f;
        var lb = ui->LimitBreakController;
        return lb.BarUnits <= 0 ? 0f : Math.Clamp((float)lb.CurrentUnits / lb.BarUnits, 0f, 3f);
    }
}

// The carved frame around the compass: a dark plate with pointed ends, two rails, and a woven knot where the rails cross.
// Each cap is one continuous weave: the rails cross, open into the pointed tip, and a ring is threaded over and under them.
internal readonly struct NordicFrame
{
    private readonly float _x0, _x1, _cy, _half, _line;
    private readonly float _r;    // rail distance from the center line; also half the height of the tip
    private readonly float _ring; // half-diagonal of the woven ring
    private readonly float _tip;  // how far the tip reaches out from the crossing

    public float RailTop => _cy - _r;
    public float RailBottom => _cy + _r;
    // Where the straight part of the rails begins, measured in from each end of the bar.
    public float RailInset => _r;

    public NordicFrame(float x, float y, float w, float h)
    {
        _x0 = x; _x1 = x + w; _half = h * 0.5f; _cy = y + _half;
        _line = Math.Clamp(h * 0.048f, 1.25f, 3f);
        _r = _half - MathF.Max(2.5f, h * 0.1f);
        _ring = _r * 0.8f;
        _tip = _r * 2.35f;
    }

    // One mesh for the whole silhouette, so translucent backgrounds never show seams between bar and caps.
    public void DrawPlate(ImDrawListPtr dl, uint bg, uint edge, uint center)
    {
        float w = _x1 - _x0, margin = _half - _r;
        ReadOnlySpan<(float X, float Half, uint Col)> left =
        [
            (_x0 - _tip - margin * 1.7f, 0f, edge),
            (_x0 - _r, _half, edge),
            (_x0 - _r * 0.12f, _ring + margin * 1.2f, edge),
            (_x0 + _r * 0.45f, _half, edge),
            (_x0 + w * 0.14f, _half, bg),
            (_x0 + w * 0.28f, _half, bg),
        ];
        int n = left.Length * 2 + 1;
        var g = Mesh.Reserve(dl, n, 4);
        for (int i = 0; i < n; i++)
        {
            var (x, half, col) = i < left.Length ? left[i] : i == left.Length ? (_x0 + w * 0.5f, _half, center) : left[n - 1 - i];
            if (i > left.Length) x = _x0 + _x1 - x;
            uint none = col & 0x00FFFFFFu;
            g.Set(i, 0, V(x, _cy - half - 1f), none);
            g.Set(i, 1, V(x, _cy - half), col);
            g.Set(i, 2, V(x, _cy + half), col);
            g.Set(i, 3, V(x, _cy + half + 1f), none);
        }
    }

    public void DrawRails(ImDrawListPtr dl, uint col)
    {
        float gap = Gap, under = _ring * 0.5f + gap;
        // The top rail runs over the ring and stops at the crossing; the bottom one also ducks under the ring.
        Stroke(dl, [At(0, gap, -gap), At(0, _r, -_r), At(1, _r, -_r), At(1, gap, -gap)], col, _line);
        Stroke(dl, [At(0, under, under), At(0, _r, _r), At(1, _r, _r), At(1, under, under)], col, _line);
    }

    public void DrawCaps(ImDrawListPtr dl, uint col)
    {
        for (int side = 0; side < 2; side++) DrawCap(dl, side, col);
    }

    // Local cap space: +x points along the bar, the rails cross at (0, 0), the tip is at (-_tip, 0).
    private void DrawCap(ImDrawListPtr dl, int side, uint col)
    {
        float gap = Gap, mid = _ring * 0.5f, near = mid - gap, far = mid + gap;

        // Outer tip, joining the ends of both rails after they cross.
        Stroke(dl, [At(side, -gap, gap), At(side, -_r, _r), At(side, -_tip, 0f), At(side, -_r, -_r), At(side, -far, -far)], col, _line);
        // The short piece of the bottom rail that passes over the crossing, inside the ring.
        Stroke(dl, [At(side, near, near), At(side, -near, -near)], col, _line);
        // The ring, broken where the top rail passes over it.
        Stroke(dl, [At(side, near, -far), At(side, 0f, -_ring), At(side, -_ring, 0f), At(side, -far, near)], col, _line);
        Stroke(dl, [At(side, far, -near), At(side, _ring, 0f), At(side, 0f, _ring), At(side, -near, far)], col, _line);

        Vector2 stone = At(side, -(_ring + _tip) * 0.5f - _line * 0.5f, 0f);
        float s = MathF.Max(1.6f, _r * 0.17f);
        DrawDiamond(dl, stone.X, stone.Y, s, s, Brighten(col, 60u));
    }

    // Half the opening left in a strand where another one crosses over it, along each axis.
    private float Gap => (_line * 0.5f + MathF.Max(0.9f, _line * 0.75f)) * 0.7071f;

    private Vector2 At(int side, float x, float y) => V(side == 0 ? _x0 + x : _x1 - x, _cy + y);
}
