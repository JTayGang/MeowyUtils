using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Services;

namespace FPSBooster;

/// <summary>Procedural world-space shadow hands for the Hysteria visual prototype.</summary>
internal sealed class ShadowHandsProbe
{
    private sealed class Hand
    {
        public Vector3 Palm;
        public Vector3 TowardPlayer;
        public float Grab;
        public float Phase;
        public float ThumbSide;
    }

    private readonly IObjectTable _objects;
    private readonly List<Hand> _hands = new();
    private readonly List<(Vector3 A, Vector3 B, Vector3 C, uint Color)> _triangles = new(8000);
    private readonly List<(Vector2 A, float ZA, Vector2 B, float ZB, Vector2 C, float ZC, uint Color, float Sort)> _projected = new(8000);
    private bool _enabled;
    private bool _autoTrigger = true;
    private bool _idleMotion = true;
    private float _grabLeanDegrees = 30f;
    private int _count = 6;
    private float _radius = 3.0f;
    private float _reach = 1.15f;
    private float _animationTime;
    private string _status = "Spawn hands around the player to begin the proximity test.";

    public ShadowHandsProbe(IObjectTable objects) => _objects = objects;
    public bool IsActive => _enabled && _hands.Count > 0;

    public void DrawControls()
    {
        ImGui.TextWrapped("Procedural 3D shadow hands for the Hysteria effect. Hands are anchored in the world when spawned; walk toward them to trigger a visual grab. They do not apply gameplay movement or collision.");
        ImGui.Checkbox("Enable shadow hands", ref _enabled);
        ImGui.Checkbox("Auto-grab when player approaches", ref _autoTrigger);
        ImGui.Checkbox("Subtle idle movement", ref _idleMotion);
        ImGui.SliderFloat("Whole-hand grab lean", ref _grabLeanDegrees, 10f, 55f, "%.0f deg");
        ImGui.SliderInt("Hand count", ref _count, 1, 10);
        ImGui.SliderFloat("Spawn radius", ref _radius, 1.5f, 6f, "%.1f yalms");
        ImGui.SliderFloat("Grab distance", ref _reach, 0.45f, 2.5f, "%.2f yalms");
        if (ImGui.Button("Spawn around player")) Spawn();
        ImGui.SameLine();
        if (ImGui.Button("Clear hands")) { _hands.Clear(); _status = "Hands cleared."; }
        ImGui.TextDisabled($"{_hands.Count} hands · {_status}");
        ImGui.TextDisabled("Rendering uses projected 3D mesh triangles and Liquid Lab's scene-depth compositor when enabled. If scene depth is unavailable, it uses a depthless overlay.");
    }

    private void Spawn()
    {
        var player = _objects.LocalPlayer;
        if (player == null) { _status = "No local player."; return; }
        Vector3 p = player.Position;
        _hands.Clear();
        for (int i = 0; i < _count; i++)
        {
            float angle = MathF.Tau * i / _count + 0.19f;
            Vector3 toward = new(-MathF.Sin(angle), 0f, -MathF.Cos(angle));
            Vector3 palm = p + new Vector3(MathF.Sin(angle) * _radius, 0.025f, MathF.Cos(angle) * _radius);
            if (CollisionProbe.TrySampleGroundPoint(palm, 3f, 18f, 1, out Vector3 ground, out Vector3 normal) && normal.Y > 0.55f)
                palm = ground + Vector3.UnitY * 0.025f;
            _hands.Add(new Hand { Palm = palm, TowardPlayer = toward, Phase = i * 1.73f, ThumbSide = i % 2 == 0 ? -1f : 1f });
        }
        _enabled = true;
        _status = "Spawned fixed world-space anchors. Walk toward a hand to trigger it.";
    }

    public void Render(ImDrawListPtr drawList, in Matrix4x4 viewProjection, Vector2 viewportPos,
        Vector2 viewportSize, LiquidLabDepthRenderer? depthRenderer, float dt)
    {
        if (!_enabled || _hands.Count == 0) return;
        var player = _objects.LocalPlayer;
        if (player == null) return;
        _animationTime += Math.Clamp(dt, 0f, 0.05f);
        Vector3 playerPos = player.Position;
        _triangles.Clear();

        float nearestDistance = float.MaxValue;
        int grabbingCount = 0;
        foreach (Hand hand in _hands)
        {
            Vector3 toPlayer = playerPos - hand.Palm;
            toPlayer.Y = 0;
            float distance = toPlayer.Length();
            nearestDistance = MathF.Min(nearestDistance, distance);
            bool grabbing = _autoTrigger && distance < _reach;
            if (grabbing) grabbingCount++;
            float target = grabbing ? 1f : 0f;
            hand.Grab += (target - hand.Grab) * (1f - MathF.Exp(-dt * (grabbing ? 8f : 3.5f)));
            Vector3 toward = toPlayer.LengthSquared() > 0.01f ? Vector3.Normalize(toPlayer) : hand.TowardPlayer;
            BuildHand(hand, toward);
        }
        _status = $"Nearest hand {nearestDistance:F2} yalms · {grabbingCount} currently grabbing";

        // Project complete 3D triangles. With the depth renderer, use the exact same VP/depth
        // snapshot as Liquid Lab; otherwise painter-sort far-to-near for a usable visual preview.
        _projected.Clear();
        foreach (var tri in _triangles)
        {
            if (!CollisionProbe.TryProjectWorldPoint(tri.A, viewProjection, viewportPos, viewportSize, out var a, out float za) ||
                !CollisionProbe.TryProjectWorldPoint(tri.B, viewProjection, viewportPos, viewportSize, out var b, out float zb) ||
                !CollisionProbe.TryProjectWorldPoint(tri.C, viewProjection, viewportPos, viewportSize, out var c, out float zc)) continue;
            _projected.Add((a, za, b, zb, c, zc, tri.Color, (za + zb + zc) / 3f));
        }
        if (depthRenderer != null)
        {
            foreach (var t in _projected)
                depthRenderer.AddTriangle(t.A - viewportPos, t.ZA, t.Color, t.B - viewportPos, t.ZB, t.Color, t.C - viewportPos, t.ZC, t.Color);
        }
        else
        {
            _projected.Sort((a, b) => a.Sort.CompareTo(b.Sort));
            foreach (var t in _projected)
                drawList.AddTriangleFilled(t.A, t.B, t.C, t.Color);
        }
    }

    private void BuildHand(Hand hand, Vector3 toward)
    {
        // Pose the complete arm/hand as one articulated silhouette. Positive pitch rotates
        // the palm and fingers from vertical toward the player around the wrist/forearm axis.
        toward.Y = 0f;
        if (toward.LengthSquared() < 0.0001f) toward = hand.TowardPlayer;
        toward = Vector3.Normalize(toward);
        Vector3 worldUp = Vector3.UnitY;
        Vector3 side = Vector3.Normalize(Vector3.Cross(worldUp, toward));
        Vector3 ground = hand.Palm;

        // Idle motion is deliberately subtle and independent per hand: slow lateral drift,
        // gentle breathing, and a few millimeters of finger flex. It fades out as the grab starts.
        float idleWeight = _idleMotion ? 1f - hand.Grab : 0f;
        float idleCycle = _animationTime * 1.35f + hand.Phase;
        float idleSway = MathF.Sin(idleCycle) * 0.014f * idleWeight;
        float idleBob = MathF.Sin(_animationTime * 1.9f + hand.Phase * 1.17f) * 0.012f * idleWeight;
        float idleTilt = MathF.Sin(_animationTime * 1.08f + hand.Phase * 0.83f) * 0.035f * idleWeight;

        // This is the principal grab motion: the wrist, palm, and fingers all rotate together.
        // Finger curl remains a secondary detail, rather than doing all the reaching by itself.
        float grabTilt = _grabLeanDegrees * (MathF.PI / 180f) * hand.Grab;
        float tilt = idleTilt + grabTilt;
        float cos = MathF.Cos(tilt);
        float sin = MathF.Sin(tilt);
        Vector3 posedUp = Vector3.Normalize(worldUp * cos + toward * sin);
        Vector3 posedFacing = Vector3.Normalize(toward * cos - worldUp * sin);

        Vector3 wristBase = ground + side * idleSway + worldUp * (0.025f + idleBob);
        float palmLift = 0.605f + 0.018f + 0.032f * hand.Grab;
        Vector3 palmCenter = wristBase + posedUp * palmLift + posedFacing * (0.025f + 0.018f * hand.Grab);

        // The arm's entire centerline follows the same pitch as the hand. Its root remains
        // planted, while each successive control point leans farther toward the player.
        Vector3 armStart = ground + worldUp * 0.025f;
        Vector3 armControl1 = wristBase + posedUp * 0.185f + posedFacing * (0.006f + 0.010f * hand.Grab);
        Vector3 armControl2 = wristBase + posedUp * 0.355f + posedFacing * (0.012f + 0.030f * hand.Grab);
        Vector3 wristJoin = palmCenter - posedUp * 0.172f;
        AddCubicTube(armStart, armControl1, armControl2, wristJoin,
            0.061f, 0.057f, 0.051f, 0.047f, 12, 0.98f);

        // Palm and digits share the rotated local frame, so the full hand tilts as one shape.
        AddPalmLoft(palmCenter, side, posedUp, posedFacing, 0.98f);

        // Fingers stay relaxed during idle. On approach they curl toward the player, but the
        // whole-hand pitch above supplies the major reaching/grabbing gesture.
        ReadOnlySpan<float> offsets = stackalloc float[] { -0.068f, -0.022f, 0.022f, 0.068f };
        ReadOnlySpan<float> lengths = stackalloc float[] { 0.305f, 0.365f, 0.345f, 0.295f };
        for (int i = 0; i < 4; i++)
        {
            float length = lengths[i];
            float spread = offsets[i];
            float fingerWave = MathF.Sin(_animationTime * 2.15f + hand.Phase + i * 0.77f)
                * 0.008f * idleWeight;
            Vector3 root = palmCenter + posedUp * 0.142f + side * spread + posedFacing * 0.012f;
            Vector3 joint = root + posedUp * (length * 0.60f + fingerWave * 0.35f)
                + posedFacing * (0.010f + 0.022f * hand.Grab)
                + side * (spread * 0.08f + fingerWave * 0.18f);
            Vector3 tip = root + posedUp * (length * (0.97f - 0.36f * hand.Grab) + fingerWave)
                + posedFacing * (0.018f + 0.125f * hand.Grab)
                + side * (spread * 0.18f + fingerWave * 0.32f);
            AddTube(root, joint, tip, 0.024f, 0.017f, 0.0085f, 10, 0.96f);
        }

        // Thumb rests beside the palm with a visible web-space gap. It only adducts and curls
        // during the grab, and follows the same rotated palm frame as the four fingers.
        float thumbSide = hand.ThumbSide;
        Vector3 thumbRoot = palmCenter + side * (thumbSide * 0.108f) - posedUp * 0.055f + posedFacing * 0.006f;
        Vector3 thumbJoint = palmCenter + side * (thumbSide * (0.158f - 0.018f * hand.Grab))
            + posedUp * 0.018f + posedFacing * (0.018f + 0.035f * hand.Grab);
        Vector3 thumbTip = palmCenter + side * (thumbSide * (0.178f - 0.095f * hand.Grab))
            + posedUp * (0.105f - 0.018f * hand.Grab) + posedFacing * (0.035f + 0.125f * hand.Grab);
        AddTube(thumbRoot, thumbJoint, thumbTip, 0.032f, 0.024f, 0.011f, 10, 0.98f);
    }

    private void AddPalmLoft(Vector3 center, Vector3 side, Vector3 up, Vector3 facing, float alpha)
    {
        // Cross-sections run from the wrist heel to the knuckle line. Width/depth profiles
        // create a recognizably elongated palm instead of a round ball or featureless capsule.
        ReadOnlySpan<float> heights = stackalloc float[] { -0.178f, -0.142f, -0.090f, -0.025f, 0.045f, 0.105f, 0.153f };
        ReadOnlySpan<float> widths  = stackalloc float[] {  0.058f,  0.078f,  0.101f,  0.118f, 0.126f, 0.121f, 0.104f };
        ReadOnlySpan<float> depths  = stackalloc float[] {  0.042f,  0.050f,  0.058f,  0.064f, 0.066f, 0.061f, 0.052f };
        const int around = 16;
        Span<Vector3> vertices = stackalloc Vector3[7 * around];

        for (int ring = 0; ring < heights.Length; ring++)
        {
            for (int j = 0; j < around; j++)
            {
                float angle = MathF.Tau * j / around;
                float lateral = MathF.Cos(angle) * widths[ring];
                float depth = MathF.Sin(angle) * depths[ring];
                // The heel tucks slightly backward while the upper palm rolls toward the fingers.
                float faceBias = ring switch
                {
                    0 => -0.008f,
                    1 => -0.004f,
                    5 => 0.004f,
                    6 => 0.008f,
                    _ => 0f,
                };
                vertices[ring * around + j] = center + up * heights[ring]
                    + side * lateral + facing * (depth + faceBias);
            }
        }

        uint baseColor = Color(0.022f, 0.008f, 0.042f, alpha);
        uint rimColor = Color(0.19f, 0.045f, 0.32f, alpha * 0.72f);
        for (int ring = 0; ring < heights.Length - 1; ring++)
        {
            for (int j = 0; j < around; j++)
            {
                int next = (j + 1) % around;
                Vector3 a = vertices[ring * around + j];
                Vector3 b = vertices[ring * around + next];
                Vector3 c = vertices[(ring + 1) * around + j];
                Vector3 d = vertices[(ring + 1) * around + next];
                // Edge-facing strips receive a restrained violet rim, preserving a dark palm.
                bool edge = j == 0 || j == around / 2 - 1;
                uint color = edge ? rimColor : baseColor;
                _triangles.Add((a, c, b, color));
                _triangles.Add((b, c, d, color));
            }
        }
        // Cap the wrist heel and upper knuckle edge to avoid open loft boundaries.
        AddPalmCap(center + up * heights[0], vertices, 0, around, reverse: true, color: baseColor);
        AddPalmCap(center + up * heights[^1], vertices, (heights.Length - 1) * around, around, reverse: false, color: baseColor);
    }

    private void AddPalmCap(Vector3 center, ReadOnlySpan<Vector3> vertices, int offset, int count, bool reverse, uint color)
    {
        for (int j = 0; j < count; j++)
        {
            int next = (j + 1) % count;
            Vector3 a = vertices[offset + j];
            Vector3 b = vertices[offset + next];
            _triangles.Add(reverse ? (center, b, a, color) : (center, a, b, color));
        }
    }

    private void AddTube(Vector3 p0, Vector3 control, Vector3 p2,
        float r0, float r1, float r2, int sides, float alpha)
    {
        const int rings = 10;
        Span<Vector3> centers = stackalloc Vector3[rings];
        Span<float> radii = stackalloc float[rings];
        for (int i = 0; i < rings; i++)
        {
            float t = i / (float)(rings - 1);
            float u = 1f - t;
            centers[i] = p0 * (u * u) + control * (2f * u * t) + p2 * (t * t);
            radii[i] = r0 * (u * u) + r1 * (2f * u * t) + r2 * (t * t);
        }
        AddTubeRings(centers, radii, sides, alpha);
    }

    private void AddCubicTube(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3,
        float r0, float r1, float r2, float r3, int sides, float alpha)
    {
        const int rings = 16;
        Span<Vector3> centers = stackalloc Vector3[rings];
        Span<float> radii = stackalloc float[rings];
        for (int i = 0; i < rings; i++)
        {
            float t = i / (float)(rings - 1);
            float u = 1f - t;
            centers[i] = p0 * (u * u * u) + p1 * (3f * u * u * t)
                + p2 * (3f * u * t * t) + p3 * (t * t * t);
            radii[i] = r0 * (u * u * u) + r1 * (3f * u * u * t)
                + r2 * (3f * u * t * t) + r3 * (t * t * t);
        }
        AddTubeRings(centers, radii, sides, alpha);
    }

    private void AddTubeRings(ReadOnlySpan<Vector3> centers, ReadOnlySpan<float> radii, int sides, float alpha)
    {
        uint baseColor = Color(0.018f, 0.007f, 0.036f, alpha);
        uint rimColor = Color(0.27f, 0.055f, 0.46f, alpha * 0.68f);
        for (int i = 0; i < centers.Length - 1; i++)
        {
            Vector3 tangent = Vector3.Normalize(centers[Math.Min(i + 1, centers.Length - 1)]
                - centers[Math.Max(i - 1, 0)]);
            Vector3 nextTangent = Vector3.Normalize(centers[Math.Min(i + 2, centers.Length - 1)] - centers[i]);
            Vector3 reference = MathF.Abs(Vector3.Dot(tangent, Vector3.UnitY)) > 0.92f
                ? Vector3.UnitZ : Vector3.UnitY;
            Vector3 nextReference = MathF.Abs(Vector3.Dot(nextTangent, Vector3.UnitY)) > 0.92f
                ? Vector3.UnitZ : Vector3.UnitY;
            Vector3 side = Vector3.Normalize(Vector3.Cross(tangent, reference));
            Vector3 up = Vector3.Normalize(Vector3.Cross(side, tangent));
            Vector3 sideNext = Vector3.Normalize(Vector3.Cross(nextTangent, nextReference));
            Vector3 upNext = Vector3.Normalize(Vector3.Cross(sideNext, nextTangent));
            for (int j = 0; j < sides; j++)
            {
                float a0 = MathF.Tau * j / sides;
                float a1 = MathF.Tau * (j + 1) / sides;
                Vector3 v00 = centers[i] + (side * MathF.Cos(a0) + up * MathF.Sin(a0)) * radii[i];
                Vector3 v01 = centers[i] + (side * MathF.Cos(a1) + up * MathF.Sin(a1)) * radii[i];
                Vector3 v10 = centers[i + 1] + (sideNext * MathF.Cos(a0) + upNext * MathF.Sin(a0)) * radii[i + 1];
                Vector3 v11 = centers[i + 1] + (sideNext * MathF.Cos(a1) + upNext * MathF.Sin(a1)) * radii[i + 1];
                uint color = j == 0 || j == sides - 1 ? rimColor : baseColor;
                _triangles.Add((v00, v10, v01, color));
                _triangles.Add((v01, v10, v11, color));
            }
        }
    }

    private static uint Color(float r, float g, float b, float a)
        => ImGui.GetColorU32(new Vector4(r, g, b, a));
}
