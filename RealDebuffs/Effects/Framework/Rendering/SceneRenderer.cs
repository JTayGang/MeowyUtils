using System.Runtime.InteropServices;
using RealDebuffs.Effects.Framework.Materials;

namespace RealDebuffs.Effects.Framework;

/// Turns a scene into GPU batches, back to front: vignette, regions, strokes with their coats and particles, free particles.
/// Over vignettes follow regions; BelowVeil particles sit between the regions and the strokes. Order is DrawSchedule's, fault isolation DrawGuard's.
public sealed class SceneRenderer
{
    readonly DrawSchedule _schedule = new();

    public void Render(EffectScene scene, Vector2 screenSize, float time, float globalAlpha)
    {
        StudioLighting.Tick(time);
        EnvironmentLighting.Refresh(time);
        var ctx = new MaterialContext(time, PixelScale(screenSize), globalAlpha, (int)screenSize.X, (int)screenSize.Y, scene.Gpu);
        FogPlan.Assign(scene, in ctx);
        MeshBuilder.Scratch.Clear();

        // the Fx layer's under picture lies beneath everything else this frame draws, its over picture above it
        var surface = scene.Gpu.Surface;
        var fx = scene.Gpu.Fx;
        if (fx != null)
        {
            fx.Screen = screenSize; fx.Over = false;
            if (fx.View == null) fx.SetWorld(scene.World);
            if (scene.Regions.Count > 0 || scene.Strokes.Count > 0 || scene.Vignette.Active || fx.HasUnder) surface?.Fx(false);
        }
        FrameProbe.Mark(FrameProbe.Phase.Resolve);
        _schedule.Build(scene);

        if (!scene.Vignette.Over) DrawVignette(scene, globalAlpha);
        DrawRegions(scene, in ctx);
        FrameProbe.Mark(FrameProbe.Phase.BelowVeil);
        DrawParticles(scene, _schedule.BelowVeil, in ctx);
        if (scene.Vignette.Over) DrawVignette(scene, globalAlpha);
        if (fx != null) { fx.LaySlots(); fx.Over = true; }

        FrameProbe.Mark(FrameProbe.Phase.Strokes);
        for (int i = 0; i < scene.Strokes.Count; i++)
        {
            DrawStroke(scene, i, in ctx);
            DrawParticles(scene, _schedule.Hosted(i), in ctx);
        }
        FrameProbe.Mark(FrameProbe.Phase.Free);
        DrawParticles(scene, _schedule.Free, in ctx);

        if (fx is { HasOver: true }) surface?.Fx(true);
        FrameProbe.EndFrame(scene);
    }

    static void DrawVignette(EffectScene scene, float globalAlpha)
    {
        ref readonly var v = ref scene.Vignette;
        if (!v.Active || v.Alpha <= 0.001f || scene.Gpu.Fx is not { } fx) return;

        FrameProbe.Mark(FrameProbe.Phase.Vignette);
        PushColorOverride(v.ColorOverride);
        try { fx.Full(FxScreen.Vignette, WithAlpha(v.Tint, 1f), globalAlpha * v.Alpha, v.ThicknessFrac, over: v.Over); }
        finally { PopColorOverride(); }
    }

    static void DrawRegions(EffectScene scene, in MaterialContext ctx)
    {
        FrameProbe.Mark(FrameProbe.Phase.Regions);
        foreach (var r in scene.Regions)
        {
            FrameProbe.Owner(r.Owner);
            IRegionMaterial? mat = null;
            PushColorOverride(r.ColorOverride);
            if (scene.Gpu.Fx is { } fx) fx.NoGlass = scene.ShownOf(r.Owner) == Shown.World;
            try
            {
                mat = scene.Materials.Region(r.Owner, r.Kind);
                if (DrawGuard.Allowed(mat, r.Owner)) { DrawGuard.Probe?.Invoke(mat!); mat!.Draw(in r, in ctx); DrawGuard.Ok(mat, r.Owner); }
            }
            catch (Exception e) { if (mat != null) DrawGuard.Fail(mat, r.Owner, e); }
            finally { PopColorOverride(); }
        }
        if (scene.Gpu.Fx is { } done) done.NoGlass = false;
    }

    /// A stroke, then the coats lying on it (a layered host takes one of them among its own passes).
    void DrawStroke(EffectScene scene, int i, in MaterialContext ctx)
    {
        var s = scene.Strokes[i];
        FrameProbe.Owner(s.Owner);
        var stroke = scene.Materials.Stroke(s.Owner, s.Role).Material;
        int coats = scene.Coats.Count, layered = -1;
        if (stroke is ICoatLayeredHost lh)
            for (int c = 0; c < coats; c++)
                if (_schedule.CoatHost(c) == i && lh.Layers(scene.Coats[c].Coat)) { layered = c; break; }

        PushColorOverride(s.ColorOverride);
        try
        {
            if (DrawGuard.Allowed(stroke, s.Owner))
            {
                DrawGuard.Probe?.Invoke(stroke!);
                if (layered >= 0) ((ICoatLayeredHost)stroke!).DrawWithCoat(in s, in ctx, scene.Coats[layered].Coat, scene.Coats[layered].Alpha);
                else stroke!.Draw(in s, in ctx);
                DrawGuard.Ok(stroke!, s.Owner);
            }
        }
        catch (Exception e) { if (stroke != null) DrawGuard.Fail(stroke, s.Owner, e); }
        finally { PopColorOverride(); }

        for (int c = 0; c < coats; c++)
            if (_schedule.CoatHost(c) == i && c != layered && !(layered >= 0 && ((ICoatLayeredHost)stroke!).Carries(scene.Coats[c].Coat, scene.Coats[layered].Coat)))
            { FrameProbe.Owner(scene.Coats[c].Owner); DrawCoat(scene.Coats[c], in ctx); }
    }

    static void DrawCoat(in CoatPrimitive c, in MaterialContext ctx)
    {
        var key = c.Coat.Matter;
        PushColorOverride(c.ColorOverride);
        try
        {
            if (!DrawGuard.Allowed(key, c.Owner)) return;
            DrawGuard.Probe?.Invoke(key); c.Coat.Draw(c.Alpha, in ctx); DrawGuard.Ok(key, c.Owner);
        }
        catch (Exception e) { DrawGuard.Fail(key, c.Owner, e); }
        finally { PopColorOverride(); }
    }

    void DrawParticles(EffectScene scene, ReadOnlySpan<int> run, in MaterialContext ctx)
    {
        var particles = CollectionsMarshal.AsSpan(scene.Particles);
        foreach (int j in run)
        {
            ref readonly var p = ref particles[j];
            var mat = _schedule.Material(j);
            FrameProbe.Owner(p.Owner);
            PushColorOverride(p.ColorOverride);
            try
            {
                if (ctx.Gpu?.Fx is { } fx) fx.ViewDepth = p.ViewDepth;
                if (DrawGuard.Allowed(mat, p.Owner)) { DrawGuard.Probe?.Invoke(mat!); mat!.Draw(in p, in ctx); DrawGuard.Ok(mat, p.Owner); }
            }
            catch (Exception e) { if (mat != null) DrawGuard.Fail(mat, p.Owner, e); }
            finally { PopColorOverride(); }
        }
        if (ctx.Gpu?.Fx is { } done) done.ViewDepth = 0f;
    }
}
