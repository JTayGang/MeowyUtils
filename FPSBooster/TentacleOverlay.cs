using System;
using System.Diagnostics;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using RealDebuffs;
using RealDebuffs.Effects;
using RealDebuffs.Effects.Framework;

namespace FPSBooster;

// Needs the vendored RealDebuffsTentacle code, ImGui and System.Numerics; no Dalamud services, so Tests/NativeTentacle renders it headless.

/// Draws tentacles with RealDebuffs' own tentacle renderer (StrokeParasite): either RealDebuffs' Disease effect exactly as shipped
/// (six tentacles reaching in from the screen edges), or one world-space TentacleRig3D projected through the game camera.
/// The renderer, materials, lighting and slime are RealDebuffs' unmodified code.
public sealed class TentacleOverlay
{
    public const int PathSamples = 64;

    /// Projects a world point: false when it cannot be drawn (behind the camera or off at infinity).
    /// viewDepth is the distance along the view direction (the clip-space W), in world units.
    public delegate bool ProjectFn(Vector3 world, out Vector2 screen, out float viewDepth);

    readonly EffectScene _scene = new();
    StrokeShed _shed = new();
    readonly SceneRenderer _renderer = new();
    DiseaseEffect _classic = new();
    readonly StrandPath _path = new(PathSamples);
    readonly Vector3[] _dense = new Vector3[PathSamples];
    readonly float[] _worldArc = new float[PathSamples];
    float _fade;

    /// RealDebuffs' Disease effect, unmodified: six tentacles reaching in from the screen edges.
    public bool ShowClassic;

    /// The world-space rig, projected through the camera and drawn with the same renderer.
    public bool ShowWorld;

    public float Opacity = 1f;

    /// Tint over the tentacle's own colour; null = RealDebuffs' default.
    public Vector4? Tint;

    /// Radius of the world tentacle at its root, in world units.
    public float BaseRadius = 0.10f;

    /// True: the root is drawn as a flat cut (RealDebuffs' own use, root hidden behind a screen edge). False: it gets a rounded cap.
    public bool FlushRoot;

    /// With a capped root, the stroke is not drawn until its visible length is at least this many widths. RealDebuffs' coat chart
    /// lays its rows from the end of the root cap to the start of the tip cap, and for a stroke shorter than the two caps those
    /// run backwards, which makes the vendored code throw (Tests/NativeTentacle, G0, measures where). RealDebuffs never draws a
    /// capped root, so it never meets this. 0 disables the guard.
    public float MinCappedVisibleWidths = 3f;

    /// The message of the last renderer fault that switched the overlay off; null when none has.
    public string? Fault { get; private set; }

    // diagnostics
    public float LastRenderMs { get; private set; }
    public int LastStrokeCount { get; private set; }
    public int LastParticleCount { get; private set; }
    public int LastPathPoints { get; private set; }
    public bool LastWorldVisible { get; private set; }
    public float LastReveal { get; private set; }
    public float LastWidthPx { get; private set; }
    public float LastPathLengthPx { get; private set; }
    public static int Faults => DrawGuard.Faults;
    public static int Quarantined => DrawGuard.Quarantined;

    readonly Action<string>? _log;

    public TentacleOverlay(Action<string>? log = null)
    {
        _log = log;
        EffectRegistry.Register(_classic);   // gives Disease its slots and default materials (stroke.parasite, particle.slime)
        if (log != null) DrawGuard.Log = log;
    }

    /// Re-arms the overlay after a renderer fault switched it off (the toggles stay off until the user turns them on).
    public void ClearFault() => Fault = null;

    /// The next classic frame starts a fresh cast.
    public void RestartClassic()
    {
        _classic = new DiseaseEffect();
        EffectRegistry.Register(_classic);
    }

    /// One frame. rig/project may be null when only the classic effect is wanted. focalPx is the projection's vertical focal
    /// length in pixels (M22 * height / 2), which turns a world radius into pixels at a given depth.
    public void Draw(ImDrawListPtr dl, Vector2 screenSize, float time, float dt, TentacleRig3D? rig, ProjectFn? project, float focalPx)
    {
        try { DrawCore(dl, screenSize, time, dt, rig, project, focalPx); }
        catch (Exception e)
        {
            // A fault inside the vendored renderer must not repeat every frame inside the game's UI draw: switch off and say so once.
            Fault = e.GetType().Name + ": " + e.Message;
            ShowWorld = false; ShowClassic = false; _fade = 0f;
            _shed = new StrokeShed();
            _scene.Clear();
            _log?.Invoke("TentacleOverlay switched itself off after a renderer fault: " + e);
        }
    }

    void DrawCore(ImDrawListPtr dl, Vector2 screenSize, float time, float dt, TentacleRig3D? rig, ProjectFn? project, float focalPx)
    {
        bool world = ShowWorld && rig != null && project != null;
        bool want = ShowClassic || world;
        float rate = want ? 1f / CastTracker.FadeInSeconds : 1f / 0.6f;
        float target = want ? 1f : 0f;
        _fade = MathF.Abs(target - _fade) <= rate * dt ? target : _fade + MathF.Sign(target - _fade) * rate * dt;
        LastWorldVisible = false;
        if (_fade <= 0.001f || screenSize.X < 64f || screenSize.Y < 64f) { LastStrokeCount = 0; LastRenderMs = 0f; return; }

        float alpha = _fade * Math.Clamp(Opacity, 0f, 1f);
        _scene.Clear();
        _scene.ScreenSize = screenSize;
        _scene.CurrentOwner = DebuffKind.Disease;

        if (ShowClassic) _classic.Emit(_scene, screenSize, alpha, time, dt, Tint);
        if (world) EmitWorld(rig!, project!, focalPx, screenSize, time, alpha);

        _shed.Update(_scene, time, dt);
        long t0 = Stopwatch.GetTimestamp();
        _renderer.Render(dl, _scene, screenSize, time, 1f);
        LastRenderMs = (float)((Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency);
        LastStrokeCount = _scene.Strokes.Count;
        LastParticleCount = _scene.Particles.Count;
    }

    void EmitWorld(TentacleRig3D rig, ProjectFn project, float focalPx, Vector2 screenSize, float time, float alpha)
    {
        rig.SampleDense(_dense);

        // Project from the root outward; the path ends at the first sample that cannot be drawn.
        int n = 0;
        float rootDepth = 0f, worldTotal = 0f;
        _worldArc[0] = 0f;
        for (int i = 0; i < PathSamples; i++)
        {
            if (i > 0) { worldTotal += Vector3.Distance(_dense[i - 1], _dense[i]); _worldArc[i] = worldTotal; }
            if (n != i) continue;   // already truncated: keep measuring the world arc only
            if (!project(_dense[i], out Vector2 sp, out float depth) || !(depth > 0.05f) || !float.IsFinite(sp.X + sp.Y)) continue;
            if (i == 0) rootDepth = depth;
            _path.Points[i] = sp;
            n++;
        }
        LastPathPoints = n;
        if (n < 2 || !(rootDepth > 0.05f)) return;

        _path.Count = n;
        _path.BuildArc();
        if (!(_path.Length > 4f)) return;

        // Reveal is a fraction of the *screen* path; the rig's is a fraction of its world length. Map one onto the other along the path.
        float reveal = 1f;
        float wantArc = rig.Reveal * worldTotal;
        if (wantArc < _worldArc[n - 1])
        {
            int j = 0;
            while (j < n - 2 && _worldArc[j + 1] < wantArc) j++;
            float span = _worldArc[j + 1] - _worldArc[j];
            float f = span > 1e-8f ? Math.Clamp((wantArc - _worldArc[j]) / span, 0f, 1f) : 0f;
            reveal = Math.Clamp((_path.Arc[j] + (_path.Arc[j + 1] - _path.Arc[j]) * f) / _path.Length, 0f, 1f);
        }
        if (reveal <= 0.002f) return;
        float widthPx = 2f * BaseRadius * focalPx / rootDepth;
        if (!FlushRoot && reveal * _path.Length < MinCappedVisibleWidths * widthPx) return;   // see MinCappedVisibleWidths

        float growing = Math.Clamp(1f - rig.Reveal, 0f, 1f);
        LastReveal = reveal; LastPathLengthPx = _path.Length; LastWidthPx = widthPx;
        _scene.AddStroke(new StrokePrimitive
        {
            Path = _path,
            Role = PrimitiveRole.MainStroke,
            Reveal = reveal,
            FlushStart = FlushRoot,
            WidthHint = widthPx,   // the stroke's own taper takes it down from here
            Brightness = alpha,
            TipFlare = growing > 0.02f ? MathF.Min(1f, growing * 1.6f) : 0f,
            Seed = rig.Seed,
            Phase = rig.Phase,
            Depth = 0.5f * Math.Clamp((rootDepth - 4f) / 26f, 0f, 1f),   // farther = a little hazier
            Agitation = rig.Agitation,
            Twist = rig.Twist(time),
            ColorOverride = Tint,
        });
        LastWorldVisible = true;
    }
}
