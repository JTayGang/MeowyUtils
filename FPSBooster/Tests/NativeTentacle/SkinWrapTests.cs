using System;
using System.Numerics;
using FPSBooster;

namespace NativeTentacleTests;

static class SkinWrapTests
{
    const int Nodes = 24;

    static WrapLimb Limb(Vector3 start, Vector3 end, Vector3 front) => new() { Start = start, End = end, Front = front };

    static float MaxStep(Vector3[] a, Vector3[] b)
    {
        float worst = 0f;
        for (int i = 0; i < a.Length; i++) worst = MathF.Max(worst, Vector3.Distance(a[i], b[i]));
        return worst;
    }

    public static void Run()
    {
        T.Section("Q. Skin-aware wrap: on the surface, follows the limb, never flips");

        var profile = LimbSkinProfile.Forearm();
        var start = new Vector3(0.1f, 1.1f, 0f);
        var end = start + new Vector3(0.02f, -0.27f, 0.05f);
        Vector3 axis = Vector3.Normalize(end - start);
        float length = Vector3.Distance(start, end);
        var root = new Vector3(1.4f, 0f, 0.6f);
        var front = Vector3.UnitZ;

        // 1. Geometry: nodes sit outside the skin by tube*(1-embed), measured along the true outward normal.
        foreach (float embed in new[] { 0f, 0.25f })
        {
            var settings = SkinWrapSettings.Default(0.03f);
            settings.Embed = embed;
            var wrap = new TentacleSkinWrap();
            var output = new Vector3[Nodes];
            bool ok = wrap.TryBuild(root, Limb(start, end, front), profile, settings, 0.016f, output, out int coilStart);
            Vector3 f = TentaclePoseMath.ProjectOnPlane(front, axis); f = Vector3.Normalize(f);
            Vector3 w = Vector3.Normalize(Vector3.Cross(axis, f));
            float scale = profile.ScaleFor(length, 1f);
            float worstClear = 0f; float minImplicit = float.MaxValue;
            for (int i = coilStart; i < Nodes; i++)
            {
                Vector3 rel = output[i] - start;
                float t = Vector3.Dot(rel, axis) / length;
                Vector3 radial = rel - axis * Vector3.Dot(rel, axis);
                float implicitValue = MathF.Pow(Vector3.Dot(radial, f) / profile.Deep(t, scale), 2) + MathF.Pow(Vector3.Dot(radial, w) / profile.Wide(t, scale), 2);
                minImplicit = MathF.Min(minImplicit, implicitValue);
                // Distance to the surface point sharing the node's phase should equal the clearance.
                float phi = MathF.Atan2(Vector3.Dot(radial, w) / profile.Wide(t, scale), Vector3.Dot(radial, f) / profile.Deep(t, scale));
                Vector3 surface = TentacleSkinWrap.SurfacePoint(start, axis, f, w, profile, scale, t, phi, 0f, length, out _);
                worstClear = MathF.Max(worstClear, MathF.Abs(Vector3.Distance(output[i], surface) - 0.03f * (1f - embed)));
            }
            T.Check($"embed={embed:F2}: coil is outside the skin and offset by tube*(1-embed)", ok && minImplicit >= 0.999f && worstClear < 1.5e-3f,
                $"min implicit={minImplicit:F3} clearance error={worstClear * 1000:F2} mm");
        }

        // The taper changes the surface normal: clearance must follow the slanted skin, not only the ellipse ring.
        {
            float t = 0.47f, phi = 1.13f, epsilon = 1e-3f;
            float scale = profile.ScaleFor(length, 1f);
            Vector3 point = TentacleSkinWrap.SurfacePoint(start, axis, Vector3.Normalize(TentaclePoseMath.ProjectOnPlane(front, axis)),
                Vector3.Normalize(Vector3.Cross(axis, front)), profile, scale, t, phi, 0f, length, out Vector3 normal);
            Vector3 beforeT = TentacleSkinWrap.SurfacePoint(start, axis, Vector3.Normalize(TentaclePoseMath.ProjectOnPlane(front, axis)),
                Vector3.Normalize(Vector3.Cross(axis, front)), profile, scale, t - epsilon, phi, 0f, length, out _);
            Vector3 afterT = TentacleSkinWrap.SurfacePoint(start, axis, Vector3.Normalize(TentaclePoseMath.ProjectOnPlane(front, axis)),
                Vector3.Normalize(Vector3.Cross(axis, front)), profile, scale, t + epsilon, phi, 0f, length, out _);
            Vector3 beforePhi = TentacleSkinWrap.SurfacePoint(start, axis, Vector3.Normalize(TentaclePoseMath.ProjectOnPlane(front, axis)),
                Vector3.Normalize(Vector3.Cross(axis, front)), profile, scale, t, phi - epsilon, 0f, length, out _);
            Vector3 afterPhi = TentacleSkinWrap.SurfacePoint(start, axis, Vector3.Normalize(TentaclePoseMath.ProjectOnPlane(front, axis)),
                Vector3.Normalize(Vector3.Cross(axis, front)), profile, scale, t, phi + epsilon, 0f, length, out _);
            Vector3 tangentT = afterT - beforeT, tangentPhi = afterPhi - beforePhi;
            T.Check("the taper-aware surface normal is perpendicular to both surface tangents",
                TentaclePoseMath.IsFinite(point) && TentaclePoseMath.IsFinite(normal)
                && MathF.Abs(Vector3.Dot(normal, Vector3.Normalize(tangentT))) < 2e-3f
                && MathF.Abs(Vector3.Dot(normal, Vector3.Normalize(tangentPhi))) < 2e-3f,
                $"axial dot={Vector3.Dot(normal, Vector3.Normalize(tangentT)):F4}, ring dot={Vector3.Dot(normal, Vector3.Normalize(tangentPhi)):F4}");

            float worstNormalStep = 0f;
            for (int i = 1; i < LimbSkinProfile.Samples - 1; i++)
            {
                float knot = i / (float)(LimbSkinProfile.Samples - 1);
                TentacleSkinWrap.SurfacePoint(start, axis, Vector3.Normalize(TentaclePoseMath.ProjectOnPlane(front, axis)),
                    Vector3.Normalize(Vector3.Cross(axis, front)), profile, scale, knot - 1e-4f, phi, 0f, length, out Vector3 left);
                TentacleSkinWrap.SurfacePoint(start, axis, Vector3.Normalize(TentaclePoseMath.ProjectOnPlane(front, axis)),
                    Vector3.Normalize(Vector3.Cross(axis, front)), profile, scale, knot + 1e-4f, phi, 0f, length, out Vector3 right);
                worstNormalStep = MathF.Max(worstNormalStep, Vector3.Distance(left, right));
            }
            T.Check("the interpolated limb surface remains finite and smooth across profile sample boundaries", worstNormalStep < 0.002f,
                $"largest normal change over 0.02% of limb length={worstNormalStep:F5}");
        }

        // 2. Taper and ellipse.
        {
            var wrap = new TentacleSkinWrap();
            var settings = SkinWrapSettings.Default(0.02f);
            settings.Turns = 2.2f; settings.StartT = 0.1f; settings.EndT = 0.95f;
            var output = new Vector3[Nodes];
            wrap.TryBuild(root, Limb(start, end, front), profile, settings, 0.016f, output, out int coilStart);
            float rNear = RadialDistance(output[coilStart + 1], start, axis), rFar = RadialDistance(output[Nodes - 2], start, axis);
            T.Check("the coil tapers with the forearm (smaller near the wrist than near the elbow)", rFar < rNear - 0.006f, $"elbow side={rNear:F3} wrist side={rFar:F3}");
            Vector3 f = Vector3.Normalize(TentaclePoseMath.ProjectOnPlane(front, axis));
            float minR = float.MaxValue, maxR = 0f;
            for (int i = coilStart; i < Nodes; i++)
            {
                Vector3 rel = output[i] - start;
                float t = Vector3.Dot(rel, axis) / length;
                float r = RadialDistance(output[i], start, axis) - profile.Deep(t, profile.ScaleFor(length, 1f));
                minR = MathF.Min(minR, r); maxR = MathF.Max(maxR, r);
            }
            T.Check("the cross-section is elliptical, not circular (radius varies around the limb at fixed taper)", maxR - minR > 0.003f, $"spread={maxR - minR:F4}");
        }

        // 3. Rigid equivariance: moving/rotating the whole limb (and root) moves the coil identically.
        {
            var settings = SkinWrapSettings.Default(0.03f);
            var wrapA = new TentacleSkinWrap(); var a = new Vector3[Nodes];
            wrapA.TryBuild(root, Limb(start, end, front), profile, settings, 0.016f, a, out int coilA);
            Quaternion q = Quaternion.CreateFromYawPitchRoll(0.9f, -0.7f, 1.3f);
            Vector3 shift = new(2f, 0.5f, -1f);
            Vector3 Move(Vector3 v) => Vector3.Transform(v, q) + shift;
            var wrapB = new TentacleSkinWrap(); var b = new Vector3[Nodes];
            wrapB.TryBuild(Move(root), Limb(Move(start), Move(end), Vector3.Transform(front, q)), profile, settings, 0.016f, b, out _);
            float worst = 0f;
            // Only the coil: the approach curve deliberately lifts toward world-up, so it is not rotation-equivariant.
            for (int i = coilA; i < Nodes; i++) worst = MathF.Max(worst, Vector3.Distance(Move(a[i]), b[i]));
            T.Check("the coil is rigidly attached to the limb frame (same result after any rotation/translation)", worst < 2e-3f, $"worst={worst * 1000:F2} mm");
        }

        // 4. A spinning limb drags the coil with it, smoothly.
        {
            var settings = SkinWrapSettings.Default(0.03f);
            var wrap = new TentacleSkinWrap();
            Vector3[]? prev = null; float worst = 0f;
            for (int frame = 0; frame < 480; frame++)
            {
                float roll = frame * (90f * MathF.PI / 180f) / 60f; // 90 degrees per second about the limb axis
                Vector3 spunFront = Vector3.Transform(front, Quaternion.CreateFromAxisAngle(axis, roll));
                var o = new Vector3[Nodes];
                wrap.TryBuild(root, Limb(start, end, spunFront), profile, settings, 1f / 60f, o, out _);
                if (prev != null) worst = MathF.Max(worst, MaxStep(prev, o));
                prev = o;
            }
            T.Check("a limb rolling 90°/s moves the coil by well under 2 cm per frame", worst < 0.02f, $"worst node step={worst * 100:F2} cm");
        }

        // 5. The axis sweeping through the line to the root, a degenerate case for any helix built around that direction.
        {
            var newPoints = new Vector3[Nodes];
            Vector3[]? newPrev = null;
            float newWorst = 0f;
            var settings = SkinWrapSettings.Default(0.03f);
            settings.StartT = 0.13f; settings.EndT = 0.87f; settings.Embed = 0f;
            var wrap = new TentacleSkinWrap();
            var rootBelow = new Vector3(0f, -1.0f, 0f);
            var mid = Vector3.Zero;
            for (int frame = 0; frame <= 240; frame++)
            {
                // The limb pivots about its midpoint in the X/Y plane from pointing +X, through straight at the root, to -X.
                float angle = -0.5f * MathF.PI + frame * (MathF.PI / 240f) * 1.0f;
                Vector3 dir = new(MathF.Cos(angle + MathF.PI), MathF.Sin(angle + MathF.PI), 0f);
                Vector3 s = mid - dir * 0.135f, e = mid + dir * 0.135f;
                wrap.TryBuild(rootBelow, Limb(s, e, Vector3.UnitZ), profile, settings, 1f / 60f, newPoints, out _);
                if (newPrev != null) newWorst = MathF.Max(newWorst, MaxStep(newPrev, newPoints));
                newPrev = (Vector3[])newPoints.Clone();
            }
            T.Check("sweeping the limb through the root direction does not make the coil jump", newWorst < 0.06f,
                $"worst per-frame node jump = {newWorst * 100:F1} cm");
        }

        // 6. Winding direction is remembered when the root swaps sides.
        {
            var settings = SkinWrapSettings.Default(0.03f);
            var wrap = new TentacleSkinWrap();
            var o = new Vector3[Nodes];
            wrap.TryBuild(new Vector3(1.5f, 0f, 0f), Limb(start, end, front), profile, settings, 0.016f, o, out _);
            int first = wrap.Direction;
            for (int i = 0; i < 30; i++) wrap.TryBuild(new Vector3(-1.5f, 0f, 0f), Limb(start, end, front), profile, settings, 0.016f, o, out _);
            T.Check("winding direction is stable when the root moves to the other side", wrap.Direction == first && (first == 1 || first == -1));
        }

        // 7. Degenerate inputs.
        {
            var settings = SkinWrapSettings.Default(0.03f);
            var o = new Vector3[Nodes];
            var wrap = new TentacleSkinWrap();
            bool onAxis = wrap.TryBuild(start + axis * 3f, Limb(start, end, front), profile, settings, 0.016f, o, out _);
            bool finite = true; foreach (var v in o) finite &= TentaclePoseMath.IsFinite(v);
            T.Check("a root exactly on the limb axis still produces a finite coil", onAxis && finite);
            T.Check("a zero front vector falls back safely", new TentacleSkinWrap().TryBuild(root, Limb(start, end, Vector3.Zero), profile, settings, 0.016f, o, out _));
            T.Check("a collapsed segment is rejected", !new TentacleSkinWrap().TryBuild(root, Limb(start, start + new Vector3(0, 0.01f, 0), front), profile, settings, 0.016f, o, out _));
            T.Check("NaN input is rejected", !new TentacleSkinWrap().TryBuild(new Vector3(float.NaN, 0, 0), Limb(start, end, front), profile, settings, 0.016f, o, out _));
            var minimumOutput = new Vector3[8];
            bool minimumOk = new TentacleSkinWrap().TryBuild(root, Limb(start, end, Vector3.Zero), profile, settings, 0.016f,
                minimumOutput, out _);
            bool minimumFinite = true;
            foreach (Vector3 point in minimumOutput) minimumFinite &= TentaclePoseMath.IsFinite(point);
            T.Check("the minimum supported eight-node guide is built without invalid range clamps", minimumOk && minimumFinite);
        }

        // Missing front samples should reuse a parallel-transported frame instead of selecting a new world-axis fallback.
        {
            var wrap = new TentacleSkinWrap();
            var settings = SkinWrapSettings.Default(0.025f);
            Vector3[]? previous = null;
            float worst = 0f;
            for (int frame = 0; frame <= 120; frame++)
            {
                float angle = frame * (MathF.PI / 3f) / 120f;
                Vector3 direction = Vector3.Transform(axis, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, angle));
                Vector3 midpoint = (start + end) * 0.5f;
                var output = new Vector3[Nodes];
                bool ok = wrap.TryBuild(root, Limb(midpoint - direction * (length * 0.5f), midpoint + direction * (length * 0.5f), Vector3.Zero),
                    profile, settings, 1f / 60f, output, out _);
                if (!ok) { worst = float.PositiveInfinity; break; }
                if (previous != null) worst = MathF.Max(worst, MaxStep(previous, output));
                previous = output;
            }
            T.Check("a missing front vector keeps a transported frame as the limb changes pose", worst < 0.035f,
                $"worst node step={worst * 100:F2} cm");
        }

        // Non-finite tuning values fall back to safe defaults instead of poisoning the guide curve.
        {
            var settings = SkinWrapSettings.Default(float.NaN);
            settings.Embed = float.NaN; settings.Turns = float.NaN; settings.StartT = float.NaN;
            settings.EndT = float.NaN; settings.Girth = float.NaN; settings.PhaseRate = float.NaN;
            var output = new Vector3[Nodes];
            bool ok = new TentacleSkinWrap().TryBuild(root, Limb(start, end, front), profile, settings, float.NaN, output, out _);
            bool finite = true;
            foreach (Vector3 point in output) finite &= TentaclePoseMath.IsFinite(point);
            T.Check("non-finite wrap settings fall back to finite geometry", ok && finite);
        }

        // 8. Scale: a half-length forearm gets half the girth, and the girth slider scales it.
        {
            float full = profile.ScaleFor(0.27f, 1f), half = profile.ScaleFor(0.135f, 1f), fat = profile.ScaleFor(0.27f, 1.5f);
            T.Check("girth follows segment length and the slider", MathF.Abs(half - 0.5f * full) < 1e-4f && MathF.Abs(fat - 1.5f * full) < 1e-4f);
            var shin = LimbSkinProfile.Shin();
            T.Check("the calf bulges in the upper third and narrows toward the ankle",
                shin.Deep(0.3f, 1f) > shin.Deep(0f, 1f) && shin.Deep(0.3f, 1f) > shin.Deep(1f, 1f) + 0.015f);
        }
    }

    static float RadialDistance(Vector3 point, Vector3 start, Vector3 axis)
    {
        Vector3 rel = point - start;
        return (rel - axis * Vector3.Dot(rel, axis)).Length();
    }
}
