using System;
using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Graphics.Environment;
using RenderCamera = FFXIVClientStructs.FFXIV.Client.Graphics.Render.Camera;

namespace FPSBooster;

/// <summary>
/// The game's sun or moon and ambient light, reduced to what the tentacle shader needs: a direction, the two hues and
/// how much of the light is directional. Absolute brightness is deliberately not taken from these values (their HDR
/// scale is not known); the shader measures it from the pixels around the tentacle instead.
/// </summary>
internal readonly record struct TentacleSceneLight(
    Vector3 ToLight,
    Vector3 KeyChroma,
    float KeyShare,
    Vector3 AmbientChroma,
    float DayExposure,
    string Description)
{
    // Lowest light elevation used for shading and shadows; a grazing sun would smear shadows across the screen.
    private const float MinElevationSine = 0.574f; // 35 degrees

    // EnvState + 0x20: sunlight, moonlight and ambient colours, as used by the Brio and Ktisis environment editors.
    private const int EnvLightingOffset = 0x20;

    public static TentacleSceneLight Default => new(
        Vector3.Normalize(new Vector3(-0.34f, 0.82f, -0.46f)), Vector3.One, 0.5f, Vector3.One, 1f, "studio default");

    public static unsafe TentacleSceneLight Capture()
    {
        try
        {
            EnvManager* env = EnvManager.Instance();
            if (env == null)
                return Default with { Description = "EnvManager unavailable; studio default" };

            RenderCamera* shadow = (RenderCamera*)&env->ShadowCamera;
            Matrix4x4 view = shadow->ViewMatrix;
            var lighting = (Vector3*)((byte*)&env->EnvState + EnvLightingOffset);
            return From(new Vector3(view.M13, view.M23, view.M33), lighting[0], lighting[1], lighting[2],
                env->DayTimeSeconds / 3600f);
        }
        catch (Exception ex)
        {
            return Default with { Description = "environment read failed: " + ex.Message };
        }
    }

    public static TentacleSceneLight From(Vector3 shadowAxis, Vector3 sun, Vector3 moon, Vector3 ambient, float hours)
    {
        float day = SmoothStep(5.5f, 6.5f, hours) * (1f - SmoothStep(17.5f, 18.5f, hours));
        Vector3 key = Vector3.Lerp(IsColour(moon) ? moon : Vector3.One, IsColour(sun) ? sun : Vector3.One, day);
        if (!IsColour(ambient))
            ambient = Vector3.One;

        float keyLuminance = Luminance(key), ambientLuminance = Luminance(ambient);
        float share = Math.Clamp(keyLuminance / (keyLuminance + ambientLuminance + 1e-4f), 0.3f, 0.7f);

        Vector3 toLight = Default.ToLight;
        float length = shadowAxis.Length();
        if (float.IsFinite(length) && length > 0.5f && length < 2f)
        {
            // The axis sign is not fixed; the light that casts a ground shadow is the one above the horizon.
            toLight = shadowAxis / length;
            if (toLight.Y < 0f)
                toLight = -toLight;
            if (toLight.Y < MinElevationSine)
            {
                var flat = new Vector2(toLight.X, toLight.Z);
                flat = flat.LengthSquared() > 1e-6f ? Vector2.Normalize(flat) : Vector2.UnitX;
                flat *= MathF.Sqrt(1f - MinElevationSine * MinElevationSine);
                toLight = new Vector3(flat.X, MinElevationSine, flat.Y);
            }
        }

        return new TentacleSceneLight(toLight, Chroma(key), share, Chroma(ambient), 0.6f + 0.4f * day,
            $"hour {hours:F1}, {(day > 0.5f ? "sun" : "moon")} ({key.X:F2}, {key.Y:F2}, {key.Z:F2}), ambient ({ambient.X:F2}, {ambient.Y:F2}, {ambient.Z:F2}), directional {share:P0}, toward light ({toLight.X:F2}, {toLight.Y:F2}, {toLight.Z:F2})");
    }

    private static bool IsColour(Vector3 c)
        => c.X >= 0f && c.Y >= 0f && c.Z >= 0f && c.X <= 64f && c.Y <= 64f && c.Z <= 64f
            && c.X + c.Y + c.Z > 0.01f;

    // Hue only, pulled towards white so a strongly coloured zone tints the creature without repainting it.
    private static Vector3 Chroma(Vector3 c)
    {
        float luminance = Luminance(c);
        if (!(luminance > 1e-3f))
            return Vector3.One;
        return Vector3.Lerp(Vector3.Clamp(c / luminance, new Vector3(0.4f), new Vector3(1.8f)), Vector3.One, 0.3f);
    }

    private static float Luminance(Vector3 c) => Vector3.Dot(c, new Vector3(0.299f, 0.587f, 0.114f));

    private static float SmoothStep(float a, float b, float x)
    {
        float t = Math.Clamp((x - a) / (b - a), 0f, 1f);
        return t * t * (3f - 2f * t);
    }
}
