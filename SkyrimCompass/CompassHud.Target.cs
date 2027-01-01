using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Interface.ManagedFontAtlas;
using Lumina.Excel;
using static SkyrimCompass.Gfx;

namespace SkyrimCompass;

// Target bar, target-of-target bar, and the name row between them.
public sealed partial class CompassHud
{
    private const float MainBarShareWithTot = 0.65f;
    private const float TargetBarRowGapFrac = 0.03f;
    private const float CastFadeDur = 0.4f;

    private ulong _castTarget = 0;
    private float _castTracked = 0f, _castFrozen = 0f, _castFadeStart = -1f;
    private float _ribbonPhase, _ribbonEnergy, _ribbonBorn = -1000f;

    private ulong _lastTargetId = 0;
    private float _dispTargetHp = 1f, _lastRawHp = 1f, _flashAlpha = 0f, _dispShield = 0f;

    private ulong _tbLabelTargetId = 0;
    private string? _tbLabelCastName;
    private string? _tbLabelSourceName;
    private int _tbLabelLevel = -1;
    private IFontHandle? _tbLabelFont;
    private string _tbLabelText = "";
    private Vector2 _tbLabelSize;

    private static readonly string[] PctLabels = BuildPctLabels();
    private readonly Vector2[] _pctSizeCache = new Vector2[101];
    private IFontHandle? _pctSizeCacheFont;

    private readonly ExcelSheet<Lumina.Excel.Sheets.Action> _actionSheet;
    private readonly Dictionary<uint, string> _actionNameCache = new();

    private static string[] BuildPctLabels()
    {
        var a = new string[101];
        for (int i = 0; i <= 100; i++) a[i] = $"{i}%";
        return a;
    }

    private (float x, float w, float totX, float totW, float rowW) SplitTargetRow(float cx, float cw, bool hasTot)
    {
        float rowW = cw * Math.Clamp(_cfg.TargetBarWidthFraction, 0.1f, 1f);
        float rowX = cx + cw*0.5f - rowW*0.5f;
        if (!hasTot) return (rowX,rowW,0f,0f,rowW);
        float mainW = rowW * MainBarShareWithTot;
        float gap = MathF.Max(10f, rowW * TargetBarRowGapFrac);
        float totW = rowW - mainW - gap;
        return (rowX, mainW, rowX + mainW + gap, totW, rowW);
    }

    private uint TargetFillColor(IGameObject obj, bool inDuty)
    {
        if (obj is ICharacter ch && (ch.StatusFlags & StatusFlags.PartyMember) != 0
            && _cfg.ShowPartyRoleIcons && (!_cfg.PartyRoleIconsOnlyInDuty || inDuty))
            return GetRoleColor(ch);
        uint baseCol = MarkerBaseColor(obj);
        return baseCol != 0u ? baseCol : C(_cfg.NpcColor);
    }

    // Health-bar outline: a rectangle whose bottom edge is shorter by Taper on each side.
    private readonly record struct Trapezoid(float X, float Y, float W, float H, float Taper)
    {
        public static Trapezoid Bar(float x, float y, float w, float h) => new(x, y, w, h, MathF.Min(h * 0.9f, w * 0.35f));
        public Trapezoid Inset(float d) => new(X + d, Y + d, W - 2f * d, H - 2f * d, Taper * ((H - 2f * d) / H));
        // u runs left to right along the slanted sides, v from top to bottom.
        public Vector2 At(float u, float v) => new(X + Taper * v + (W - 2f * Taper * v) * u, Y + H * v);
    }

    private void DrawHealthBar(ImDrawListPtr dl, in Trapezoid bar, float fill, float shield, uint col, float now, float alpha)
    {
        Vector2 tl = bar.At(0f, 0f), tr = bar.At(1f, 0f), br = bar.At(1f, 1f), bl = bar.At(0f, 1f);
        dl.AddQuadFilled(tl, tr, br, bl, WithAlpha(C(_cfg.BackgroundColor), alpha));
        var pool = bar.Inset(2f);
        fill = Math.Clamp(fill, 0f, 1f);
        DrawPool(dl, pool, 0f, fill, col, now, true);
        if (shield > 0f)
            DrawPool(dl, pool, fill, MathF.Min(1f, fill + shield), WithAlpha(C(_cfg.TargetBarShieldColor), alpha), now, false);
        dl.AddQuad(tl, tr, br, bl, WithAlpha(C(_cfg.BorderColor), alpha), 1.5f);
    }

    // Vertical shading of a pool of liquid: lit surface, a soft highlight just under it, then darkening with depth.
    private static readonly (float V, float Light)[] PoolRows = [(0f, 1.12f), (0.22f, 1.34f), (0.52f, 0.98f), (1f, 0.55f)];

    // One gradient mesh between lo and hi. Slow crossing waves of light move through it, and the open end glows.
    private static void DrawPool(ImDrawListPtr dl, in Trapezoid t, float lo, float hi, uint col, float now, bool glowEnd)
    {
        float px = (hi - lo) * t.W;
        if (px < 0.5f || col >> 24 == 0) return;
        int inner = Math.Clamp((int)(px / 14f) + 2, 3, 64), n = inner + 2; // plus a transparent column at each end for a smooth edge
        var g = Mesh.Reserve(dl, n, PoolRows.Length);
        for (int c = 0; c < n; c++)
        {
            bool rim = c == 0 || c == n - 1;
            float f = Math.Clamp((c - 1) / (float)(inner - 1), 0f, 1f);
            float u = Lerp(lo, hi, f);
            float nudge = c == 0 ? -0.5f : c == 1 ? 0.5f : c == n - 2 ? -0.5f : c == n - 1 ? 0.5f : 0f;
            float end = glowEnd && hi < 0.999f ? FadeOut((1f - f) * px, 0f, 14f) : 0f;
            for (int r = 0; r < PoolRows.Length; r++)
            {
                var (v, light) = PoolRows[r];
                Vector2 p = t.At(u, v);
                // Offsetting the waves by depth slants them, so they read as currents and not as stripes.
                float wave = 0.10f * MathF.Sin(p.X * 0.050f + v * 1.3f - now * 1.15f) + 0.07f * MathF.Sin(p.X * 0.113f - v * 1.7f + now * 0.8f);
                uint shade = Shade(col, light + wave);
                if (end > 0f) shade = Brighten(shade, (uint)(70f * end));
                g.Set(c, r, p + V(nudge, 0f), rim ? shade & 0x00FFFFFFu : shade);
            }
        }
    }

    private string? GetCastName(IBattleChara caster)
    {
        if (caster.CastActionType != 1) return null;
        if (!_actionNameCache.TryGetValue(caster.CastActionId, out var name))
        {
            var row = _actionSheet.GetRowOrDefault(caster.CastActionId);
            name = row.HasValue ? row.Value.Name.ToString() : string.Empty;
            _actionNameCache[caster.CastActionId] = name;
        }
        return string.IsNullOrEmpty(name) ? null : name;
    }

    private Vector2 GetPctLabelSize(int pctInt, IFontHandle activeFont)
    {
        if (!activeFont.Available)
        {
            _pctSizeCacheFont = null; // measured with the fallback font: use it for this frame, but don't keep it
            return ImGui.CalcTextSize(PctLabels[pctInt]);
        }
        if (_pctSizeCacheFont != activeFont)
        {
            Array.Fill(_pctSizeCache, new Vector2(-1f,-1f));
            _pctSizeCacheFont=activeFont;
        }
        var cached=_pctSizeCache[pctInt];
        if (cached.X<0f)
        {
            cached = ImGui.CalcTextSize(PctLabels[pctInt]);
            _pctSizeCache[pctInt]=cached;
        }
        return cached;
    }

    // Where RenderTargetBar would end, without drawing anything.
    private float HiddenTargetBarBottom(float y, IGameObject? target)
    {
        if (target == null) return y;
        float h = target is ICharacter ? MathF.Max(4f, _cfg.TargetBarHeight) : 0f;
        var fontHandle = _fonts.Get(BaseFontPx * _cfg.TargetBarFontScale);
        using var fontScope = fontHandle.Available ? fontHandle.Push() : null;
        return y + h + MathF.Max(6f, h * 0.5f) + ImGui.GetFontSize();
    }

    private float RenderTargetBar(ImDrawListPtr dl, float x, float w, float y, float nameCx,
        float nameRowW, float now, float alpha, bool inDuty, IGameObject? curTarget)
    {
        if (curTarget == null)
        {
            ResetTargetHpState();
            ResetRibbonState();
            return y;
        }
        uint border = WithAlpha(C(_cfg.BorderColor), alpha), nameCol = WithAlpha(C(_cfg.CardinalColor), alpha);
        bool isChara = curTarget is ICharacter;
        float h = isChara ? MathF.Max(4f, _cfg.TargetBarHeight) : 0f;
        var bar = Trapezoid.Bar(x, y, w, h);

        if (curTarget is ICharacter ch)
            DrawTargetHp(dl, bar, ch, WithAlpha(TargetFillColor(curTarget, inDuty), alpha), now, alpha);
        else
            ResetTargetHpState();

        var fontHandle = _fonts.Get(BaseFontPx * _cfg.TargetBarFontScale);
        using var fontScope = fontHandle.Available ? fontHandle.Push() : null;
        float fontSize = ImGui.GetFontSize();

        string? castName = (curTarget is IBattleChara casting && casting.IsCasting && casting.TotalCastTime > 0f)
            ? GetCastName(casting) : null;
        string sourceName = castName ?? NameOf(curTarget, now);
        int shownLevel = (castName == null && _cfg.ShowTargetLevel && curTarget is ICharacter lv && lv.Level > 0) ? lv.Level : 0;

        // Same rule as the compass labels: never cache a measurement taken before the font has finished baking.
        bool fontReady = fontHandle.Available;
        if (_tbLabelTargetId != curTarget.GameObjectId || _tbLabelCastName != castName ||
            _tbLabelSourceName != sourceName || _tbLabelLevel != shownLevel || !fontReady || _tbLabelFont != fontHandle)
        {
            _tbLabelText = shownLevel > 0 ? $"Lv{shownLevel}  {sourceName}" : sourceName;
            _tbLabelSize = ImGui.CalcTextSize(_tbLabelText);
            _tbLabelTargetId = curTarget.GameObjectId; _tbLabelCastName = castName;
            _tbLabelSourceName = sourceName; _tbLabelLevel = shownLevel;
            _tbLabelFont = fontReady ? fontHandle : null;
        }
        string label = _tbLabelText;
        var sz = _tbLabelSize;
        float ornHH = fontSize * 0.46f, ornHW = ornHH * 0.69f;
        float ornGap = 6f;
        float maxTextW = MathF.Max(8f, nameRowW - 2f * (ornGap + ornHW) - 8f);
        float labelScale = sz.X > 0f ? MathF.Min(1f, maxTextW / sz.X) : 1f;
        float labelW = sz.X * labelScale, labelH = sz.Y * labelScale;
        float nameGap = MathF.Max(6f, h * 0.5f);
        float nameY = y + h + nameGap, tx = nameCx - labelW * 0.5f;
        uint shadow = WithAlpha(0xCC000000u, alpha);
        ShadowText(dl, fontSize * labelScale, V(tx, nameY), nameCol, shadow, label);

        ornHH *= labelScale;
        ornHW *= labelScale;
        ornGap *= labelScale;
        float textCy = nameY + labelH * 0.5f;
        float leftX = tx - ornGap - ornHW, rightX = tx + labelW + ornGap + ornHW;
        float shHW = ornHW + 2f, shHH = ornHH + 2f;
        DrawDiamond(dl, leftX, textCy, shHW, shHH, shadow);
        DrawDiamond(dl, rightX, textCy, shHW, shHH, shadow);
        DrawGem(dl, leftX, textCy, ornHW, ornHH, border);
        DrawGem(dl, rightX, textCy, ornHW, ornHH, border);

        if (isChara && _cfg.ShowTargetBarRibbons)
            DrawNameRibbons(dl, curTarget, leftX - ornHW, rightX + ornHW, nameCx, nameRowW, textCy, border, alpha, now);
        else ResetRibbonState();

        if (_cfg.ShowTargetHealthPercent && isChara)
            DrawPercent(dl, bar, _dispTargetHp, false, fontHandle, alpha);

        float clickTop = y, clickBottom = nameY + labelH;
        float clickLeft = MathF.Min(x, leftX - shHW), clickRight = MathF.Max(x + w, rightX + shHW);
        HandleTargetClick(V(clickLeft, clickTop), V(clickRight, clickBottom), curTarget, false);
        TryStartCompassDrag(V(clickLeft, clickTop), V(clickRight, clickBottom));
        return nameY + labelH;
    }

    private void ResetTargetHpState()
    {
        _lastTargetId = 0;
        _dispTargetHp = 1f;
        _lastRawHp = 1f;
        _flashAlpha = 0f;
        _dispShield = 0f;
    }

    // Minions have no real HP, so they always show a full bar.
    private static float HpFraction(ICharacter ch) =>
        ch.ObjectKind == ObjectKind.Companion ? 1f : ch.MaxHp == 0 ? 0f : Math.Clamp(ch.CurrentHp / (float)ch.MaxHp, 0f, 1f);

    private void DrawTargetHp(ImDrawListPtr dl, in Trapezoid bar, ICharacter ch, uint fill, float now, float alpha)
    {
        bool isMinion = ch.ObjectKind == ObjectKind.Companion;
        float raw = HpFraction(ch);
        float rawShield = _cfg.ShowTargetBarShield && !isMinion ? Math.Clamp(ch.ShieldPercentage / 100f, 0f, 1f) : 0f;

        float dt = ImGui.GetIO().DeltaTime;
        if (!float.IsFinite(dt) || dt < 0f) dt = 0f;

        bool tookDamage = false;
        if (isMinion || ch.GameObjectId != _lastTargetId)
        {
            _lastTargetId = ch.GameObjectId;
            _dispTargetHp = raw;
            _lastRawHp = raw;
            _flashAlpha = 0f;
            _dispShield = rawShield;
        }
        else
        {
            tookDamage = raw < _lastRawHp - 0.001f;
            if (tookDamage)
                _flashAlpha = 1f;
            else if (raw > _lastRawHp + 0.001f)
                _flashAlpha = 0f; // recovery should never inherit a damage flash

            _lastRawHp = raw;
            float blend = 1f - MathF.Exp(-dt * 14f);
            _dispTargetHp += (raw - _dispTargetHp) * blend;
            _dispShield += (rawShield - _dispShield) * blend;
        }

        if (!tookDamage)
            _flashAlpha = MathF.Max(0f, _flashAlpha - dt / 0.4f);

        DrawHealthBar(dl, bar, _dispTargetHp, _dispShield > 0.001f ? _dispShield : 0f, fill, now, alpha);

        // The white segment marks recently lost HP only; it is cleared as soon as HP recovers.
        if (_flashAlpha > 0f && raw < _dispTargetHp)
            DrawPool(dl, bar.Inset(2f), raw, _dispTargetHp, WithAlpha(0xFFFFFFFFu, _flashAlpha * 0.6f * alpha), now, false);
    }

    private void ResetRibbonState()
    {
        _castTarget = 0;
        _castTracked = 0f;
        _castFrozen = 0f;
        _castFadeStart = -1f;
        _ribbonEnergy = 0f;
        _ribbonBorn = -1000f;
    }

    // Strands of magic flow out from both sides of the name; they grow in on a new target and brighten with the warning color while it casts.
    private void DrawNameRibbons(ImDrawListPtr dl, IGameObject curTarget, float leftEdge, float rightEdge,
        float nameCx, float rowW, float textCy, uint border, float alpha, float t)
    {
        float inset = MathF.Max(8f, rowW * 0.06f);
        float rL = MathF.Min(nameCx - rowW * 0.5f + inset, leftEdge - 24f);
        float rR = MathF.Max(nameCx + rowW * 0.5f - inset, rightEdge + 24f);

        if (curTarget.GameObjectId != _castTarget)
        {
            _castTarget = curTarget.GameObjectId;
            _castTracked = 0f;
            _castFrozen = 0f;
            _castFadeStart = -1f;
            _ribbonEnergy = 0f;
            _ribbonBorn = t;
        }
        var bt = curTarget as IBattleChara;
        bool isCasting = bt?.IsCasting ?? false;
        float totalCast = bt?.TotalCastTime ?? 0f;
        float currentCast = bt?.CurrentCastTime ?? 0f;
        float castReal = isCasting && float.IsFinite(totalCast) && totalCast > 0f && float.IsFinite(currentCast)
            ? Math.Clamp(currentCast / totalCast, 0f, 1f) : 0f;
        float castDisp = UpdateFadeOut(ref _castTracked, ref _castFrozen, ref _castFadeStart,
            castReal, !isCasting && _castTracked > 0f, isCasting, false, t, CastFadeDur, out float castWipe);

        float dt = ImGui.GetIO().DeltaTime;
        if (!float.IsFinite(dt) || dt < 0f) dt = 0f;
        _ribbonEnergy += ((castDisp > 0f ? 1f : 0f) - _ribbonEnergy) * (1f - MathF.Exp(-dt * 6f));
        _ribbonPhase += dt * (1.6f + 2.4f * _ribbonEnergy);
        float grow = SmoothStep(Math.Clamp((t - _ribbonBorn) / 0.5f, 0f, 1f));
        uint castCol = WithAlpha(C(_cfg.AggroWarningColor), alpha);

        var strands = new MagicStrands
        {
            Length = leftEdge - rL,
            Color = Brighten(border, 24u), Strands = 3, Motes = 3,
            Amp = 5f + 1.2f * _ribbonEnergy, WaveLen = 70f, Core = 1.35f, Glow = 4.5f, Phase = _ribbonPhase,
            TipStart = 0.45f, Grow = grow, Shadow = 0.38f,
            CastColor = castCol, Cast = castDisp, CastWipe = castWipe,
        };
        strands.Draw(dl, [(V(leftEdge, textCy), V(-1f, 1f))]);
        // The right side runs on its own phase so the pair never looks stamped.
        strands.Length = rR - rightEdge;
        strands.Phase += 2.1f;
        strands.Seed = 0.37f;
        strands.Draw(dl, [(V(rightEdge, textCy), V(1f, 1f))]);
    }

    // Sits under the bar's left or right end, just inside the slanted side.
    private void DrawPercent(ImDrawListPtr dl, in Trapezoid bar, float frac, bool rightSide, IFontHandle fontHandle, float alpha)
    {
        int pct = Math.Clamp((int)MathF.Ceiling(frac * 100f), 0, 100);
        float size = ImGui.GetFontSize(), textW = GetPctLabelSize(pct, fontHandle).X;
        float px = rightSide ? bar.X + bar.W - bar.Taper - textW : bar.X + bar.Taper;
        px = Math.Clamp(px, bar.X + 2f, MathF.Max(bar.X + 2f, bar.X + bar.W - textW - 2f));
        ShadowText(dl, size, V(px, bar.Y + bar.H + MathF.Max(4f, size * 0.25f)),
            WithAlpha(C(_cfg.CardinalColor), alpha), WithAlpha(0xCC000000u, alpha), PctLabels[pct]);
    }

    private void RenderTotBar(ImDrawListPtr dl, float x, float w, float y,
        IPlayerCharacter player, float now, float alpha, bool inDuty, IGameObject curTarget, IGameObject tot)
    {
        if (tot is not ICharacter ch) return;
        bool targetingMe = _cfg.HighlightIfTargetingMe && curTarget.TargetObjectId == player.GameObjectId;
        float h = MathF.Max(4f, _cfg.TargetBarHeight);
        uint fill = targetingMe ? C(_cfg.AggroWarningColor) : TargetFillColor(tot, inDuty);
        float frac = HpFraction(ch);
        var bar = Trapezoid.Bar(x, y, w, h);
        float pulse = targetingMe ? 0.82f + 0.18f * MathF.Sin(now * 5f) : 1f;
        DrawHealthBar(dl, bar, frac, 0f, WithAlpha(fill, pulse * alpha), now, alpha);
        var totFontHandle = _fonts.Get(BaseFontPx * _cfg.TargetBarFontScale);
        using var totFontScope = totFontHandle.Available ? totFontHandle.Push() : null;

        if (_cfg.ShowTargetHealthPercent && _cfg.ShowTargetOfTargetHealthPercent)
            DrawPercent(dl, bar, frac, true, totFontHandle, alpha);

        if (_cfg.ShowTargetOfTargetName)
        {
            bool isPlayer = ch.GameObjectId == player.GameObjectId;
            string label = (isPlayer && _cfg.TargetOfTargetShowYou) ? Loc.T("YOU") : NameOf(ch, now);
            if (_cfg.TargetOfTargetFirstNameOnly) { int sp = label.IndexOf(' '); if (sp > 0) label = label[..sp]; }
            float scale = 1f;
            var baseSz = ImGui.CalcTextSize(label);
            float maxW = MathF.Max(4f, w - 4f);
            if (baseSz.X > 0f && baseSz.X > maxW) scale = maxW / baseSz.X;
            var sz = baseSz * scale;
            ShadowText(dl, ImGui.GetFontSize() * scale, V(x + (w - sz.X) * 0.5f, y + (h - sz.Y) * 0.5f),
                WithAlpha(C(_cfg.CardinalColor), alpha), WithAlpha(0xCC000000u, alpha), label);
        }
        HandleTargetClick(V(x, y), V(x + w, y + h), ch, true);
        TryStartCompassDrag(V(x, y), V(x + w, y + h));
    }
}
