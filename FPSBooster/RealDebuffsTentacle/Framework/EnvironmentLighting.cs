// ---- vendored header: RealDebuffs workpack 2026-12-02, Effects/Framework/EnvironmentLighting.cs. Everything below the closing marker is byte-identical to the source. ----
// RealDebuffs.csproj supplies these project-wide; FPSBooster does not, so each vendored file carries them itself.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using RealDebuffs.Effects;
using RealDebuffs.Effects.Framework;
using RealDebuffs.Effects.Framework.Materials;
using static System.MathF;
using static RealDebuffs.Effects.Framework.DrawHelpers;
// ---- end vendored header ----
#if REALDEBUFFS_PROFILE
namespace RealDebuffs.Effects.Framework;

// The standalone harness has no game-client structs; the plugin build uses the read-only native reader below.
internal static class EnvironmentLighting
{
    public static StudioLightRig Current => StudioLighting.Current;
    public static float Rain => 0f;
    public static bool Refresh(float time) => false;
}
#else
using System.Runtime.InteropServices;
using EnvManager = FFXIVClientStructs.FFXIV.Client.Graphics.Environment.EnvManager;
using RenderCamera = FFXIVClientStructs.FFXIV.Client.Graphics.Render.Camera;
using RenderManager = FFXIVClientStructs.FFXIV.Client.Graphics.Render.Manager;

namespace RealDebuffs.Effects.Framework;

/// Read-only, low-frequency snapshot of the game's directional light for physically lit materials; paths follow FPSBooster's research, the sign comes from the day clock. Without native state, studio lighting is the fallback.
internal static unsafe class EnvironmentLighting
{
    const float PollSeconds = 0.50f;
    static float _lastPoll = float.NegativeInfinity;
    static StudioLightRig _target = StudioLighting.Default;
    static bool _hasNativeLight;
    static float _rain;
    static float _directionSign = 1f;

    public static StudioLightRig Current => StudioLighting.Current;
    public static float Rain => _rain;

    public static bool Refresh(float time)
    {
        if (time - _lastPoll < PollSeconds)
            return false;

        _lastPoll = time;
        if (!TryRead(out StudioLightRig next, out float rain))
        {
            bool changed = _hasNativeLight;
            _hasNativeLight = false;
            _rain = 0f;
            if (changed)
            {
                _target = StudioLighting.Default;
                StudioLighting.Apply(in _target, time);
            }
            return changed;
        }

        // Compare against the last baked snapshot, not the last poll, or slow daylight drift stays under the per-sample threshold and never re-bakes.
        bool different = !_hasNativeLight
            || Vector3.DistanceSquared(_target.Key, next.Key) > 0.0004f
            || Vector2.DistanceSquared(_target.ShadowDirection, next.ShadowDirection) > 0.0004f
            || MathF.Abs(_target.ShadowStrength - next.ShadowStrength) > 0.025f
            || Vector3.DistanceSquared(_target.KeyColor, next.KeyColor) > 0.0016f
            || Vector3.DistanceSquared(_target.FillColor, next.FillColor) > 0.0016f
            || Vector3.DistanceSquared(_target.RimColor, next.RimColor) > 0.0016f
            || MathF.Abs(_rain - rain) > 0.04f;

        if (!different) return false;
        _hasNativeLight = true;
        _target = next;
        _rain = rain;
        StudioLighting.Apply(in _target, time);
        return true;
    }

    static bool TryRead(out StudioLightRig rig, out float rain)
    {
        rig = StudioLighting.Default;
        rain = 0f;

        EnvManager* env = EnvManager.Instance();
        if (env == null || !Readable((nint)env, 0xA00))
            return false;

        RenderCamera* shadow = (RenderCamera*)&env->ShadowCamera;
        if (!Readable((nint)shadow, 0x210))
            return false;

        RenderManager* manager = RenderManager.Instance();
        if (manager == null || !Readable((nint)manager, 0x80))
            return false;

        RenderCamera* camera = manager->MainCamera;
        if (camera == null || !Readable((nint)camera, 0x210))
            return false;

        Matrix4x4 shadowView = shadow->ViewMatrix;
        Matrix4x4 cameraView = camera->ViewMatrix;
        Vector3 axis = new(shadowView.M13, shadowView.M23, shadowView.M33);
        float axisLength = axis.LengthSquared();
        if (!float.IsFinite(axisLength) || axisLength < 0.25f || axisLength > 4f)
            return false;
        axis /= MathF.Sqrt(axisLength);

        // Select the sign that agrees with the known daytime convention from the FPSBooster probe.
        float seconds = Math.Clamp(env->DayTimeSeconds, 0f, 86400f);
        float hours = seconds / 3600f;
        float expectedWorldY = -MathF.Sin((hours - 6f) * (MathF.PI / 12f));
        float positiveError = MathF.Abs(axis.Y - expectedWorldY);
        float negativeError = MathF.Abs(-axis.Y - expectedWorldY);
        // Y nears zero at sunrise/sunset, where the sign can't be inferred: keep the previous choice through the band to avoid a 180-degree flip.
        if (MathF.Abs(expectedWorldY) >= 0.12f)
            _directionSign = positiveError <= negativeError ? 1f : -1f;
        Vector3 worldLight = axis * _directionSign;

        // Shadow-camera direction is world-space; the tube material's normals are view-space.
        Vector3 viewLight = Vector3.TransformNormal(worldLight, cameraView);
        float viewLength = viewLight.LengthSquared();
        if (!float.IsFinite(viewLength) || viewLength < 0.05f || viewLength > 4f)
            return false;
        viewLight /= MathF.Sqrt(viewLength);

        float daylight = Math.Clamp(-expectedWorldY, 0f, 1f);
        StudioLightRig fallback = StudioLighting.Default;
        Vector3 blendedKey = Vector3.Lerp(fallback.Key, viewLight, 0.78f * daylight);
        float keyLength = blendedKey.LengthSquared();
        Vector3 key = keyLength > 1e-6f ? blendedKey / MathF.Sqrt(keyLength) : viewLight;
        Vector3 keyColor = Vector3.Lerp(new(0.32f, 0.40f, 0.62f), new(1.00f, 0.92f, 0.80f), daylight);
        Vector3 fillColor = Vector3.Lerp(new(0.18f, 0.23f, 0.38f), fallback.FillColor, daylight);
        Vector3 rimColor = Vector3.Lerp(new(0.34f, 0.43f, 0.64f), fallback.RimColor, daylight);

        rain = Math.Clamp(env->EnvState.Rain, 0f, 1f);
        // Rain/cloud cover softens the direct source and lifts the cool ambient contribution.
        keyColor = Vector3.Lerp(keyColor, new(0.48f, 0.55f, 0.66f), rain * 0.48f);
        fillColor = Vector3.Lerp(fillColor, new(0.42f, 0.49f, 0.60f), rain * 0.32f);

        // Cast-shadow direction comes from the true environment vector, before the studio blend; its projected magnitude sets strength, so shadows fade as light aligns with the camera.
        StudioLighting.ComputeProjectedShadow(viewLight, fallback.ShadowDirection, fallback.ShadowStrength,
            daylight, out Vector2 shadowDirection, out float shadowStrength);

        rig = new StudioLightRig(key, fallback.Fill, fallback.Rim, keyColor, fillColor, rimColor,
            shadowDirection, shadowStrength);
        return true;
    }

    static bool Readable(nint pointer, int bytes) =>
        pointer > 0x10000 && (pointer & 7) == 0 && !IsBadReadPtr(pointer, (nuint)bytes);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool IsBadReadPtr(nint pointer, nuint bytes);
}

#endif
