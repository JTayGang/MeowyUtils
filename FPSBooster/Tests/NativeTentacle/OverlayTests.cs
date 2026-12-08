using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using FPSBooster;

namespace NativeTentacleTests;

/// Runs RealDebuffs' vendored renderer through TentacleOverlay with a synthetic camera, into the harness's software rasteriser.
static unsafe class OverlayTests
{
    const int W = 1280, H = 720;
    static ImDrawList _raw;

    sealed class Camera
    {
        public Matrix4x4 ViewProj; public float FocalPx;
        public Camera(Vector3 eye, Vector3 at, float fovDeg)
        {
            var view = Matrix4x4.CreateLookAt(eye, at, Vector3.UnitY);
            var proj = Matrix4x4.CreatePerspectiveFieldOfView(fovDeg * MathF.PI / 180f, W / (float)H, 0.1f, 200f);
            ViewProj = view * proj;                 // row-vector convention: world * view * proj, as in the game
            FocalPx = proj.M22 * H / 2f;
        }
        public bool Project(Vector3 world, out Vector2 screen, out float depth)
        {
            Vector4 c = Vector4.Transform(new Vector4(world, 1f), ViewProj);
            depth = c.W; screen = default;
            if (!(c.W > 0.001f)) return false;
            float nx = c.X / c.W, ny = c.Y / c.W;
            if (MathF.Abs(nx) > 16f || MathF.Abs(ny) > 16f) return false;
            screen = new Vector2((nx * 0.5f + 0.5f) * W, (1f - (ny * 0.5f + 0.5f)) * H);
            return true;
        }
    }

    static void Render(TentacleOverlay overlay, Vector2 size, float time, float dt, TentacleRig3D? rig, Camera? cam)
    {
        fixed (ImDrawList* h = &_raw)
        {
            var dl = new ImDrawListPtr(h);
            StubDrawList.Reset(h);
            overlay.Draw(dl, size, time, dt, rig, cam == null ? null : cam.Project, cam?.FocalPx ?? 0f);
        }
    }

    /// Where does the vendored renderer throw? Sweeps a capped-root stroke over visible length / width, with the guard off,
    /// then proves the shipped guard keeps every case safe.
    static void Probe()
    {
        T.Section("G0. Vendored renderer: stroke length vs width with a capped root");
        var size = new Vector2(W, H); var cam = new Camera(new Vector3(3.2f, 1.5f, -4.6f), new Vector3(0f, 0.9f, 0f), 45f);
        float worstFailRatio = 0f; int failures = 0, cases = 0; float lowestSafeAbove = 99f;
        var rows = new List<(float ratio, bool threw)>();
        foreach (float radius in new[] { 0.03f, 0.06f, 0.085f, 0.12f, 0.2f })
            for (float grow = 0.2f; grow <= 3.01f; grow += 0.4f)
            {
                var rg = new TentacleRig3D { Length = 1.6f, FloorY = 0f, AllowGrip = false, Grow = grow };
                rg.Restart(5, Vector3.Zero, Vector3.UnitZ, 0f);
                var ov = new TentacleOverlay { ShowWorld = true, FlushRoot = false, BaseRadius = radius, MinCappedVisibleWidths = 0f };
                float t = 0; bool threw = false; float ratioAtThrow = 0;
                for (int f = 1; f <= 90; f++)
                {
                    t += 1f / 60f; rg.Step(1f / 60f, t, Vector3.Zero, Vector3.UnitZ);
                    Render(ov, size, t, 1f / 60f, rg, cam);
                    if (ov.Fault != null) { threw = true; ratioAtThrow = ov.LastReveal * ov.LastPathLengthPx / MathF.Max(1f, ov.LastWidthPx); break; }
                }
                cases++; if (threw) { failures++; worstFailRatio = MathF.Max(worstFailRatio, ratioAtThrow); }
            }
        T.Info("unguarded capped root", $"{failures}/{cases} growth runs hit the fault; the longest stroke that did was {worstFailRatio:F2} widths long");
        T.Check("the failure is confined to short strokes (the guard constant sits above the longest failure)", worstFailRatio > 0f && worstFailRatio < new TentacleOverlay().MinCappedVisibleWidths,
            $"longest failure {worstFailRatio:F2} widths vs guard {new TentacleOverlay().MinCappedVisibleWidths:F1}");

        int guardedFaults = 0, guardedCases = 0;
        foreach (float radius in new[] { 0.03f, 0.06f, 0.085f, 0.12f, 0.2f })
            for (float grow = 0.2f; grow <= 3.01f; grow += 0.4f)
            {
                var rg = new TentacleRig3D { Length = 1.6f, FloorY = 0f, AllowGrip = false, Grow = grow };
                rg.Restart(5, Vector3.Zero, Vector3.UnitZ, 0f);
                var ov = new TentacleOverlay { ShowWorld = true, FlushRoot = false, BaseRadius = radius };
                float t = 0; guardedCases++;
                for (int f = 1; f <= 90; f++) { t += 1f / 60f; rg.Step(1f / 60f, t, Vector3.Zero, Vector3.UnitZ); Render(ov, size, t, 1f / 60f, rg, cam); if (ov.Fault != null) { guardedFaults++; break; } }
            }
        T.Check($"with the shipped guard, no capped-root growth run faults ({guardedCases} runs)", guardedFaults == 0, $"{guardedFaults} faults");
    }

    public static void Run(string outDir)
    {
        StubDrawList.Init();
        Probe();
        T.Section("G. World tentacle through RealDebuffs' vendored renderer (headless)");
        var faults = new List<string>();
        var overlay = new TentacleOverlay(m => faults.Add(m));
        var size = new Vector2(W, H);

        // projection and reveal mapping
        var cam = new Camera(new Vector3(3.2f, 1.5f, -4.6f), new Vector3(0f, 0.9f, 0f), 45f);
        Vector3 root = Vector3.Zero;
        Check_Projection(cam);

        var rig = new TentacleRig3D { Length = 1.6f, FloorY = 0f, AllowGrip = true, Grow = 1.3f };
        rig.Restart(5, root, Vector3.UnitZ, 0f);
        overlay.ShowWorld = true; overlay.BaseRadius = 0.085f;

        float dt = 1f / 60f; float time = 0f;
        int visibleFrames = 0, frames = 0, hidden = 0; float worstMs = 0; int maxVerts = 0;
        Dictionary<string, int> snapAt = new() { ["grow"] = 40, ["wander"] = 60 * 5, ["reach"] = -1, ["grip"] = -1 };
        string[] shotNames = { "grow", "wander", "grip" };
        var shot = new Dictionary<string, bool>();
        for (int f = 1; f <= 60 * 40; f++)
        {
            time += dt;
            rig.Step(dt, time, root, Vector3.UnitZ);
            Render(overlay, size, time, dt, rig, cam);
            frames++;
            if (overlay.LastWorldVisible) visibleFrames++; else if (f > 40) hidden++;
            worstMs = MathF.Max(worstMs, overlay.LastRenderMs); maxVerts = Math.Max(maxVerts, StubDrawList.VtxCount);

            string? name = null;
            if (f == 40) name = "grow";
            else if (f == 60 * 5) name = "wander";
            else if (rig.CurrentMode == TentacleRig3D.Mode.Grip && time - 0f > 0 && !shot.ContainsKey("grip") && f > 60 * 8 && IsSettled(rig, time)) name = "grip";
            if (name != null && !shot.ContainsKey(name))
            {
                shot[name] = true;
                Raster.Save(System.IO.Path.Combine(outDir, $"world_{name}.ppm"), W, H, 0, 0, W, H, 1, "dusk");
                Console.WriteLine($"        wrote world_{name}.ppm  (t={time:F1}s, mode {rig.CurrentMode}, {StubDrawList.VtxCount} verts)");
            }
        }
        T.Check("after the brief grow-in (the capped-root guard holds back ~10 frames) it is visible in every frame", hidden == 0, $"{visibleFrames}/{frames} visible, {hidden} hidden after frame 40");
        T.Check("the renderer raised no faults and quarantined nothing", overlay.Fault == null && TentacleOverlay.Faults == 0 && TentacleOverlay.Quarantined == 0 && faults.Count == 0, $"{overlay.Fault}; faults {TentacleOverlay.Faults}; {string.Join(";", faults)}");
        T.Check("it draws real geometry", maxVerts > 5000, $"peak {maxVerts} vertices in one frame");
        T.Info("stub-rasteriser frame cost (not the game's)", $"worst Render() {worstMs:F1} ms on this machine for one world tentacle");

        // same pose, flush root vs capped root, for a picture
        {
            var cap = new TentacleOverlay { ShowWorld = true, FlushRoot = false, BaseRadius = 0.085f };
            var flat = new TentacleOverlay { ShowWorld = true, FlushRoot = true, BaseRadius = 0.085f };
            var rg = new TentacleRig3D { Length = 1.6f, FloorY = 0f, AllowGrip = false };
            rg.Restart(5, root, Vector3.UnitZ, 0f);
            float tt = 0f;
            for (int f = 1; f <= 330; f++) { tt += dt; rg.Step(dt, tt, root, Vector3.UnitZ); Render(cap, size, tt, dt, rg, cam); }
            Raster.Save(System.IO.Path.Combine(outDir, "root_capped.ppm"), W, H, 0, 0, W, H, 1, "dusk");
            for (int f = 1; f <= 330; f++) { Render(flat, size, tt + f * dt, dt, rg, cam); }
            Raster.Save(System.IO.Path.Combine(outDir, "root_flush.ppm"), W, H, 0, 0, W, H, 1, "dusk");
        }

        // the camera behind the tentacle's root: path truncates instead of throwing or drawing garbage
        {
            var behind = new Camera(new Vector3(0f, 0.9f, 0.25f), new Vector3(0f, 0.9f, -5f), 60f);   // root in front of the camera, the tentacle reaching back past it
            var rg = new TentacleRig3D { Length = 1.6f, FloorY = 0f, AllowGrip = false };
            rg.Restart(2, root, Vector3.UnitZ, 0f);
            for (int f = 1; f <= 200; f++) rg.Step(dt, f * dt, root, Vector3.UnitZ);
            Render(overlay, size, time + 5f, dt, rg, behind);
            T.Check("a camera beside the strand: path truncated where it passes the camera plane, no exception", overlay.Fault == null && overlay.LastPathPoints >= 2 && overlay.LastPathPoints < TentacleOverlay.PathSamples, $"{overlay.LastPathPoints} of {TentacleOverlay.PathSamples} points kept");
        }

        // a camera looking away from it: nothing drawn, nothing thrown
        {
            var away = new Camera(new Vector3(0f, 1f, -6f), new Vector3(0f, 1f, -20f), 45f);
            Render(overlay, size, time + 6f, dt, rig, away);
            T.Check("camera looking away: nothing visible, nothing thrown", !overlay.LastWorldVisible);
        }

        // switching off fades out and stops drawing
        {
            overlay.ShowWorld = false;
            for (int f = 0; f < 60; f++) Render(overlay, size, time + 7f + f * dt, dt, rig, cam);
            T.Check("switched off: fades out within a second and draws nothing", StubDrawList.VtxCount == 0 && overlay.LastStrokeCount == 0);
        }

        // classic Disease through the same host
        {
            overlay.ShowClassic = true;
            int classicStrokes = 0, classicVerts = 0;
            for (int f = 0; f < 60 * 8; f++) { Render(overlay, size, time + 8f + f * dt, dt, null, null); classicStrokes = Math.Max(classicStrokes, overlay.LastStrokeCount); classicVerts = Math.Max(classicVerts, StubDrawList.VtxCount); }
            Raster.Save(System.IO.Path.Combine(outDir, "classic.ppm"), W, H, 0, 0, W, H, 1, "dusk");
            T.Check("classic Disease through this host draws its six tentacles", classicStrokes >= 6, $"{classicStrokes} strokes, {classicVerts} verts");
            T.Check("and still no faults", TentacleOverlay.Faults == 0);
        }
    }

    static bool IsSettled(TentacleRig3D rig, float time) => rig.Age > 3f && Vector3.Distance(rig.Tip, rig.GripPoint) < 0.02f;

    static void Check_Projection(Camera cam)
    {
        // the point the camera looks at lands in the middle of the screen, at the expected depth
        var target = new Vector3(0f, 0.9f, 0f);
        bool ok = cam.Project(target, out var sp, out float d);
        float expectDepth = Vector3.Distance(new Vector3(3.2f, 1.5f, -4.6f), target);
        T.Check("the look-at point projects to the screen centre", ok && Vector2.Distance(sp, new Vector2(W / 2f, H / 2f)) < 1f, $"{sp}");
        T.Check("view depth equals the distance along the view direction", MathF.Abs(d - expectDepth) < 0.01f, $"{d:F3} vs {expectDepth:F3}");
        // a unit step to the camera's right is focal/depth pixels wide, which is what the overlay uses to size the stroke
        Vector3 fwd = Vector3.Normalize(target - new Vector3(3.2f, 1.5f, -4.6f)); Vector3 right = Vector3.Normalize(Vector3.Cross(fwd, Vector3.UnitY));
        cam.Project(target + right, out var sp2, out _);
        float px = Vector2.Distance(sp, sp2);
        T.Check("world size to pixels: 1 unit at depth d spans FocalPx / d pixels", MathF.Abs(px - cam.FocalPx / d) < 0.02f * px, $"{px:F1} px vs {cam.FocalPx / d:F1}");
    }
}
