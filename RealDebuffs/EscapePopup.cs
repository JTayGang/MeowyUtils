using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.GameFonts;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Sound;
using FFXIVClientStructs.FFXIV.Client.UI;
using Lumina.Data.Files;
using Lumina.Excel;
using RealDebuffs.Effects.Framework;

namespace RealDebuffs;

/// The popup of an EscapeTrial: the game's active time maneuver over again, in an ImGui window of ours. Pictures, words, fonts, colours, places and timing are
/// those of ui/uld/QteStreak.uld (READY) and ui/uld/QteButton.uld (the button, the bar, the outcome), whose timelines run at 30 frames a second; the numbers below are theirs.
/// Bar and figures both show the time. How far the taps have got is not shown, on purpose: it would give away that every try is easier than the last.
/// The game's own popup is never opened, for that one reports to the server how it went. Clicks on this one stay with ImGui, and so do not reach the game either.
internal sealed class EscapePopup : IDisposable
{
    /// "Escape", in the QTE sheet; MANEUVER, SUCCESS and FAILED, in the Addon sheet; the picture that says READY.
    const int TitleColumn = 13;
    const uint Title = 5, Maneuver = 1101, Success = 1103, Failed = 1104, ReadyIcon = 121871;
    const string ButtonPath = "ui/uld/Qte_Button_hr1.tex", GaugePath = "ui/uld/Parameter_Gauge_hr1.tex";
    const float Rate = 30f;
    /// What the game plays at its own, by the names its QTE sheet gives them; but for a try that failed the chat's <se.11>, which the user likes better.
    const string Sounds = "sound/battle/etc/SE_Bt_Etc_QTE_";
    const uint FailedSound = 11;
    static readonly Vector2 Size = new(320f, 120f), ButtonSheet = new(160f, 186f), GaugeSheet = new(160f, 152f), Whole = Vector2.One;
    /// Where on the screen its middle is: the game's place.
    static readonly Vector2 Place = new(0.5f, 0.5f);

    readonly ITextureProvider _textures;
    readonly IDataManager _data;
    readonly IPluginLog _log;
    readonly ISharedImmediateTexture _button, _gauge, _ready;
    readonly IFontHandle _label, _wide, _wideBig, _digits;
    readonly string _title = "Escape", _maneuver = "MANEUVER", _success = "SUCCESS", _failed = "FAILED";
    /// The cap of the button lit up, and the filling of the bar in red. The game adds colour to a picture, which ImGui cannot: so these are worked out once.
    IDalamudTextureWrap? _lit, _red;
    bool _mixed;
    float _sincePress = 9f;
    bool _saidReady, _saidOutcome, _mute;

    public EscapePopup(ITextureProvider textures, IDataManager data, IUiBuilder ui, IPluginLog log)
    {
        _textures = textures; _data = data; _log = log;
        _button = textures.GetFromGame(ButtonPath); _gauge = textures.GetFromGame(GaugePath);
        _ready = textures.GetFromGameIcon(new GameIconLookup(ReadyIcon));
        _label = ui.FontAtlas.NewGameFontHandle(new GameFontStyle(GameFontFamilyAndSize.Axis12));
        _wide = ui.FontAtlas.NewGameFontHandle(new GameFontStyle(GameFontFamilyAndSize.MiedingerMid12));
        _wideBig = ui.FontAtlas.NewGameFontHandle(new GameFontStyle(GameFontFamilyAndSize.MiedingerMid18));
        _digits = ui.FontAtlas.NewGameFontHandle(new GameFontStyle(GameFontFamilyAndSize.Meidinger20));
        try
        {
            if (data.GetExcelSheet<RawRow>(name: "QTE").TryGetRow(Title, out var row) && row.ReadStringColumn(TitleColumn).ExtractText() is { Length: > 0 } title) _title = title;
            var addon = data.GetExcelSheet<Lumina.Excel.Sheets.Addon>();
            string Word(uint id, string otherwise) => addon.TryGetRow(id, out var r) && r.Text.ExtractText() is { Length: > 0 } text ? text : otherwise;
            _maneuver = Word(Maneuver, _maneuver); _success = Word(Success, _success); _failed = Word(Failed, _failed);
        }
        catch (Exception ex) { log.Warning(ex, "RealDebuffs: couldn't read the game's words for the escape popup; it is in English."); }
    }

    public void Dispose()
    {
        _lit?.Dispose(); _red?.Dispose();
        _label.Dispose(); _wide.Dispose(); _wideBig.Dispose(); _digits.Dispose();
    }

    /// Draws it while there is anything to see; returns how often it was clicked this frame. tapped: a tap came in by another way.
    public int Draw(EscapeTrial trial, Vector2 screen, float dt, bool tapped)
    {
        Sound(trial);
        bool button = trial.Open || trial.OutcomeAge >= 0f;
        if (!button && trial.ReadyAge < 0f) { _sincePress = 9f; return 0; }
        if (!_mixed) Mix();
        float s = ImGuiHelpers.GlobalScale;
        Vector2 middle = ImGuiHelpers.MainViewport.Pos + screen * Place, size = Size * s, at = Vector2.Round(middle - size * 0.5f);
        ImGui.SetNextWindowPos(at); ImGui.SetNextWindowSize(size);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        var flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoFocusOnAppearing;
        if (!trial.Open) flags |= ImGuiWindowFlags.NoInputs;
        int clicks = 0;
        bool shown = ImGui.Begin("##RealDebuffsEscape", flags);
        ImGui.PopStyleVar();
        try
        {
            if (!shown) return 0;
            ImGui.SetCursorPos(Vector2.Zero);
            ImGui.InvisibleButton("##tap", size);
            if (trial.Open && ImGui.IsItemHovered() && ImGui.IsMouseClicked(ImGuiMouseButton.Left)) clicks = 1;
            _sincePress = clicks > 0 || tapped ? 0f : _sincePress + dt;
            var list = ImGui.GetWindowDrawList();
            list.PushClipRectFullScreen();
            if (button) PaintButton(list, trial, at, s);
            else PaintReady(list, trial.ReadyAge * Rate, middle, s);
            list.PopClipRect();
        }
        finally { ImGui.End(); }
        return clicks;
    }

    /// Each once, as it comes up. Played here and nowhere else: nothing of it goes to the server or to other players.
    unsafe void Sound(EscapeTrial trial)
    {
        bool ready = trial.ReadyAge >= 0f, outcome = trial.OutcomeAge >= 0f;
        bool sayReady = ready && !_saidReady && trial.ReadyAge < 0.3f, sayOutcome = outcome && !_saidOutcome && trial.OutcomeAge < 0.3f;     // not late, when the popup was hidden as it began
        _saidReady = ready; _saidOutcome = outcome;
        if (_mute || !sayReady && !sayOutcome) return;
        try
        {
            if (!sayReady && !trial.Won) { UIGlobals.PlayChatSoundEffect(FailedSound); return; }     // the sound alone, no message
            var sounds = SoundManager.Instance(); if (sounds == null) return;
            sounds->PlaySystemSound(Sounds + (sayReady ? "Ready" : "Success") + ".scd", 1f, 0, 0, true, SoundVolumeCategory.BypassVolumeRules);
        }
        catch (Exception ex) { _mute = true; _log.Warning(ex, "RealDebuffs: couldn't play the sounds of the escape popup; it is silent."); }
    }

    // ---- READY ----

    /// It flies in from the left, drifts, and flies out to the right; the band behind it stays where it is.
    void PaintReady(ImDrawListPtr list, float f, Vector2 middle, float s)
    {
        float x = Key(f, (0, -256), (4, 0), (11, 4), (20, 7), (25, 8), (30, 256)), alpha = Key(f, (0, 0), (4, 1), (25, 1), (30, 0));
        Vector2 half = new(256f, 32f);
        Part(list, _button.GetWrapOrEmpty(), ButtonSheet, new(0f, 154f, 160f, 30f), middle - half * s, middle + half * s, White(alpha));
        Vector2 to = middle + new Vector2(x, 0f) * s;
        Part(list, _ready.GetWrapOrEmpty(), Whole, new(0f, 0f, 1f, 1f), to - half * s, to + half * s, White(alpha));
    }

    // ---- the button, the bar and the outcome ----

    void PaintButton(ImDrawListPtr list, EscapeTrial trial, Vector2 at, float s)
    {
        float f = trial.Age * Rate, over = trial.OutcomeAge * Rate;      // frames since it came up, and since it was decided
        float alpha = Key(f, (0, 0), (9, 1)), grown = Key(f, (0, 3), (9, 1)), bar = Key(f, (0, 70), (9, 80));
        if (over >= 30f) { alpha = Key(over, (30, 1), (34, 0)); grown = Key(over, (30, 1), (34, 1.2f)); bar = Key(over, (30, 80), (34, 90)); }

        PaintBar(list, trial, at + new Vector2(bar, 10f) * s, s, alpha);

        // everything of the button grows about one point
        Vector2 about = new(38f, 36f);
        Vector2 P(Vector2 p) => at + (about + (p - about) * grown) * s;
        void Piece(IDalamudTextureWrap from, Vector2 sheet, Vector4 part, Vector2 lo, Vector2 by, uint tint) => Part(list, from, sheet, part, P(lo), P(lo + by), tint);
        var sheet = _button.GetWrapOrEmpty();
        Piece(sheet, ButtonSheet, new(70f, 0f, 70f, 70f), new(0f, -2f), new(70f), White(alpha));

        float press = _sincePress * Rate, light, strength = 1f; Vector2 cap = new(70f), down = default;
        if (over >= 0f) { light = trial.Won ? 0.25f : 0f; strength = trial.Won ? 1f : 0.5f; }
        else if (press < 7f) { light = 0.25f; cap *= Key(press, (0, 0.95f), (7, 1f)); down.Y = 2f; }
        else { light = Key(f % 15f, (0, 0), (7, 1), (14, 0)); strength = 0.5f; }
        Vector2 corner = new Vector2(35f) - cap * 0.5f + down;
        Piece(sheet, ButtonSheet, new(0f, 0f, 70f, 70f), corner, cap, Tint(strength, strength, strength, alpha));
        if (_lit != null && light > 0f) Piece(_lit, Whole, new(0f, 0f, 1f, 1f), corner, cap, White(alpha * light));

        if (f < 9f)
        {
            float ring = Key(f, (0, 1), (9, 3)) * 82f; Vector2 o = new Vector2(-6f, -8f) + new Vector2(41f);
            Piece(sheet, ButtonSheet, new(0f, 70f, 82f, 82f), o - new Vector2(ring * 0.5f), new(ring), White(alpha * Key(f, (0, 1), (9, 0))));
        }

        if (over is < 0f or >= 24f) return;
        float there = Key(over, (0, 0), (4, 1), (20, 1), (24, 0)), x = Key(over, (0, 0), (4, 32), (20, 32), (24, 64));
        Part(list, sheet, ButtonSheet, new(0f, 154f, 160f, 30f), at + new Vector2(0f, 80f) * s, at + new Vector2(320f, 120f) * s, White(there));
        Write(list, _wideBig, 24f, trial.Won ? _success : _failed, at + new Vector2(x, 84f) * s, new Vector2(256f, 32f) * s, 0.5f, s,
            trial.Won ? Tint(1f, 0.882f, 0.773f, there) : Tint(1f, 0.6f, 0.6f, there), Tint(0.843f, 0.333f, 0.059f, there * 0.8f));
    }

    /// What it is called, the time that is left as a bar and in figures.
    void PaintBar(ImDrawListPtr list, EscapeTrial trial, Vector2 at, float s, float alpha)
    {
        uint white = White(alpha), dark = Tint(0f, 0f, 0f, 0.55f * alpha);
        var gauge = _gauge.GetWrapOrEmpty(); Vector2 lo = at + new Vector2(0f, 15f) * s;
        Grid(list, gauge, GaugeSheet, new(0f, 100f, 160f, 20f), lo, 16f, 1f, s, white);
        if (trial.TimeLeft > 0f)
        {
            if (_red != null) Grid(list, _red, new(160f, 20f), new(0f, 0f, 160f, 20f), lo, 7f, trial.TimeLeft, s, white);
            else Grid(list, gauge, GaugeSheet, new(0f, 40f, 160f, 20f), lo, 7f, trial.TimeLeft, s, Tint(1f, 0.15f, 0.15f, alpha));
        }
        Grid(list, gauge, GaugeSheet, new(0f, 0f, 160f, 20f), lo, 16f, 1f, s, white);
        Write(list, _label, 16f, _title, at, new Vector2(170f, 20f) * s, 0f, s, white, dark);
        Write(list, _wide, 16f, _maneuver, at + new Vector2(0f, 30f) * s, new Vector2(94f, 16f) * s, 0f, s, white, dark);
        // each figure in a place of its own, or they would jitter as they run
        float left = trial.TimeLeft * EscapeTrial.Lasts; int cs = (int)MathF.Ceiling(left * 100f);
        Write(list, _digits, 26.667f, FormattableString.Invariant($"{cs / 100:00}.{cs % 100:00}"), at + new Vector2(152f, 30f) * s, new Vector2(82f, 22f) * s, 1f, s, white, dark);
    }

    // ---- tools ----

    static uint Tint(float r, float g, float b, float a) => ImGui.ColorConvertFloat4ToU32(new Vector4(r, g, b, Math.Clamp(a, 0f, 1f)));
    static uint White(float a) => Tint(1f, 1f, 1f, a);

    /// A timeline of the game's: where it stands at frame f, coming to each key gently.
    static float Key(float f, params ReadOnlySpan<(float At, float Value)> keys)
    {
        if (f <= keys[0].At) return keys[0].Value;
        for (int i = 1; i < keys.Length; i++)
        {
            if (f >= keys[i].At) continue;
            float t = (f - keys[i - 1].At) / (keys[i].At - keys[i - 1].At); t *= 2f - t;
            return keys[i - 1].Value + (keys[i].Value - keys[i - 1].Value) * t;
        }
        return keys[^1].Value;
    }

    /// part: a place in the picture, in the units the game's own layout has it in.
    static void Part(ImDrawListPtr list, IDalamudTextureWrap from, Vector2 sheet, Vector4 part, Vector2 lo, Vector2 hi, uint tint) =>
        list.AddImage(from.Handle, lo, hi, new Vector2(part.X, part.Y) / sheet, new Vector2(part.X + part.Z, part.Y + part.W) / sheet, tint);

    /// The bar's pieces are 240 wide from a picture of 160, whose ends keep their shape. full: drawn in together about its left end, colours and all.
    static void Grid(ImDrawListPtr list, IDalamudTextureWrap from, Vector2 sheet, Vector4 part, Vector2 lo, float end, float full, float s, uint tint)
    {
        const float wide = 240f, about = 7f;
        float X(float x) => lo.X + (about + (x - about) * full) * s;
        void Piece(float u, float w, float x, float by) => Part(list, from, sheet, new(part.X + u, part.Y, w, part.W), new(X(x), lo.Y), new(X(x + by), lo.Y + part.W * s), tint);
        Piece(0f, end, 0f, end); Piece(end, part.Z - 2f * end, end, wide - 2f * end); Piece(part.Z - end, end, wide - end, end);
    }

    /// side 0: from the left, 0.5: in the middle, 1: up to the right. What is too long for its box runs out of it, as in the game.
    static void Write(ImDrawListPtr list, IFontHandle handle, float px, string text, Vector2 at, Vector2 box, float side, float s, uint tint, uint edge)
    {
        using var pushed = handle.Push();
        var font = ImGui.GetFont(); float size = px * s;
        Vector2 by = ImGui.CalcTextSize(text) * (size / ImGui.GetFontSize());
        Vector2 p = Vector2.Round(at + new Vector2((box.X - by.X) * side, (box.Y - by.Y) * 0.5f));
        ReadOnlySpan<Vector2> round = [new(-1f, 0f), new(1f, 0f), new(0f, -1f), new(0f, 1f)];
        foreach (var o in round) list.AddText(font, size, p + o * s, edge, text);
        list.AddText(font, size, p, tint, text);
    }

    void Mix()
    {
        _mixed = true;
        try
        {
            // the lit cap: 64 more of every colour; the red filling: 96 more red, and little of the rest
            _lit = Mixed(ButtonPath, 0f, 0f, 70f, 70f, static (r, g, b) => (r + 64, g + 64, b + 64), "button");
            _red = Mixed(GaugePath, 0f, 40f, 160f, 20f, static (r, g, b) => (r + 96, g * 15 / 100, b * 15 / 100), "bar");
        }
        catch (Exception ex) { _log.Warning(ex, "RealDebuffs: couldn't work out the colours of the escape popup; its button does not light up."); }
    }

    IDalamudTextureWrap? Mixed(string path, float x, float y, float w, float h, Func<int, int, int, (int, int, int)> mix, string name)
    {
        if (_data.GetFile<TexFile>(path) is not { } file) return null;
        byte[] from = file.ImageData; int across = file.Header.Width; const int scale = 2;
        int left = (int)x * scale, top = (int)y * scale, wide = (int)w * scale, high = (int)h * scale;
        var to = new byte[wide * high * 4];
        for (int j = 0; j < high; j++)
        for (int i = 0; i < wide; i++)
        {
            int p = ((top + j) * across + left + i) * 4, q = (j * wide + i) * 4;     // blue first in the file, red first in ours
            var (r, g, b) = mix(from[p + 2], from[p + 1], from[p]);
            to[q] = (byte)Math.Min(r, 255); to[q + 1] = (byte)Math.Min(g, 255); to[q + 2] = (byte)Math.Min(b, 255); to[q + 3] = from[p + 3];
        }
        return _textures.CreateFromRaw(RawImageSpecification.Rgba32(wide, high), to, "RealDebuffs escape " + name);
    }
}
