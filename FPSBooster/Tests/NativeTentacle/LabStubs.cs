using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Services;
using FPSBooster;

// Minimal stand-ins for the Dalamud / game / ImGui calls TentacleLab makes, so TentacleLab.cs itself compiles and runs headless.
// Every signature here was copied from the real one as FPSBooster already uses it (CollisionProbe.cs, NativeSkeletalModelProbe.cs,
// other tabs' ImGui calls). They prove TentacleLab's own logic and types; they cannot prove the real Dalamud / ImGui bindings
// accept the calls, which is why the report lists this file as not built against Dalamud.

namespace Dalamud.Plugin.Services
{
    public interface IPlayerCharacter { nint Address { get; } Vector3 Position { get; } float Rotation { get; } }
    public interface IObjectTable { IPlayerCharacter? LocalPlayer { get; } }
    public interface IFramework
    {
        delegate void OnUpdateDelegate(IFramework framework);
        event OnUpdateDelegate Update;
    }
    public interface IPluginLog
    {
        void Warning(string messageTemplate, params object[] values);
        void Warning(Exception exception, string messageTemplate, params object[] values);
    }
}

namespace Dalamud.Bindings.ImGui
{
    public struct ImGuiViewportStub { public Vector2 Pos, Size; }

    /// Scripted input and recorded output for the UI code: Draw() is run for real, "clicks" come from here.
    public static class UiScript
    {
        public static readonly List<string> Toggle = new(), Press = new();
        public static readonly List<string> Texts = new();
        public static string Clipboard = "";
        public static int TextDraws;
        public static bool Consume(List<string> keys, string label)
        {
            for (int i = 0; i < keys.Count; i++)
                if (label.Contains(keys[i], StringComparison.Ordinal)) { keys.RemoveAt(i); return true; }
            return false;
        }
    }

    public static unsafe partial class LabDraw
    {
        static ImDrawList* _handle;
        public static ImDrawList* Handle => _handle != null ? _handle : (_handle = (ImDrawList*)NativeMemory.AllocZeroed((nuint)sizeof(ImDrawList)));
    }

    public static unsafe partial class ImGui
    {
        public static ImGuiViewportStub MainViewport = new() { Pos = default, Size = new Vector2(1280, 720) };
        public static ImGuiViewportStub GetMainViewport() => MainViewport;
        public static ImDrawListPtr GetBackgroundDrawList() => new(LabDraw.Handle);
        public static uint ColorConvertFloat4ToU32(Vector4 c)
        {
            static uint B(float v) => (uint)Math.Clamp((int)(v * 255f + 0.5f), 0, 255);
            return B(c.X) | (B(c.Y) << 8) | (B(c.Z) << 16) | (B(c.W) << 24);
        }

        public static bool Checkbox(string label, ref bool v) { if (UiScript.Consume(UiScript.Toggle, label)) { v = !v; return true; } return false; }
        public static bool SliderFloat(string label, ref float v, float min, float max, string format) { v = Math.Clamp(v, min, max); return false; }
        public static bool Button(string label) => UiScript.Consume(UiScript.Press, label);
        public static bool Button(string label, Vector2 size) => UiScript.Consume(UiScript.Press, label);
        public static void Text(string s) => UiScript.Texts.Add(s);
        public static void TextWrapped(string s) => UiScript.Texts.Add(s);
        public static void TextDisabled(string s) => UiScript.Texts.Add(s);
        public static void TextColored(Vector4 c, string s) => UiScript.Texts.Add(s);
        public static void Separator() { }
        public static void SameLine() { }
        public static void BeginDisabled(bool disabled) { }
        public static void EndDisabled() { }
        public static void SetClipboardText(string s) => UiScript.Clipboard = s;
    }

    public unsafe partial struct ImDrawListPtr
    {
        public void AddText(Vector2 pos, uint col, string text) => UiScript.TextDraws++;
    }
}

namespace FPSBooster
{
    /// Scripted ground and camera, with the real projection function's body.
    public static class CollisionProbe
    {
        public static Matrix4x4 ViewProjection = Matrix4x4.Identity, Projection = Matrix4x4.Identity;
        public static bool HaveProjection = true, ThrowOnProjection, HaveGround = true;
        public static float GroundY;
        public static int GroundQueries;

        public static bool TryCaptureWorldProjection(out Matrix4x4 viewProjection, out Matrix4x4 projectionMatrix, out string status)
        {
            if (ThrowOnProjection) throw new InvalidOperationException("scripted projection failure");
            viewProjection = ViewProjection; projectionMatrix = Projection; status = HaveProjection ? "ok" : "unavailable";
            return HaveProjection;
        }

        public static bool TryCaptureOverlayProjection(out Matrix4x4 viewProjection, out Matrix4x4 projectionMatrix, out string status)
            => TryCaptureWorldProjection(out viewProjection, out projectionMatrix, out status);

        public static bool TryProjectWorldScreenAllowOffscreen(Vector3 world, Matrix4x4 viewProjection, Vector2 viewportPos, Vector2 viewportSize, out Vector2 screen)
        {
            screen = default;
            Vector4 clip = Vector4.Transform(new Vector4(world, 1f), viewProjection);
            if (!float.IsFinite(clip.W) || clip.W <= 0.001f) return false;
            float inverseW = 1f / clip.W;
            float ndcX = clip.X * inverseW, ndcY = clip.Y * inverseW;
            const float maxNdcMagnitude = 16f;
            if (!float.IsFinite(ndcX) || !float.IsFinite(ndcY) || MathF.Abs(ndcX) > maxNdcMagnitude || MathF.Abs(ndcY) > maxNdcMagnitude) return false;
            screen = viewportPos + new Vector2((ndcX * 0.5f + 0.5f) * viewportSize.X, (0.5f - ndcY * 0.5f) * viewportSize.Y);
            return float.IsFinite(screen.X) && float.IsFinite(screen.Y);
        }

        public static bool TrySampleGroundPoint(Vector3 position, float startHeight, float maxDistance, int layerMask, out Vector3 hitPoint, out Vector3 surfaceNormal)
        {
            GroundQueries++;
            hitPoint = new Vector3(position.X, GroundY, position.Z);
            surfaceNormal = Vector3.UnitY;
            return HaveGround;
        }
    }

    /// The public surface TentacleLab uses, plus a Tick that does what the real probe's framework tick does with a driver:
    /// placement, then Solve, then the same finite-value rejection, then a record of what would have been written to Havok.
    public sealed class NativeSkeletalModelProbe
    {
        public bool IsSpawned, HasResolvedSkeleton;
        public int RestPoseVersion;
        public INativeBoneDriver? Driver { get; set; }
        public Vector3[] RestPos = new Vector3[16], RestScale = new Vector3[16];
        public Quaternion[] RestRot = new Quaternion[16];
        public int SpawnRequests, RemoveRequests;

        public Vector3 ActorPosition; public float ActorYaw;
        public Vector3[] WrittenPos = new Vector3[16], WrittenScale = new Vector3[16];
        public Quaternion[] WrittenRot = new Quaternion[16];
        public bool Wrote, Rejected;

        public bool TryGetRestPose(Span<Vector3> positions, Span<Quaternion> rotations, Span<Vector3> scales)
        {
            if (!HasResolvedSkeleton || positions.Length < 16 || rotations.Length < 16 || scales.Length < 16) return false;
            RestPos.CopyTo(positions); RestRot.CopyTo(rotations); RestScale.CopyTo(scales);
            return true;
        }
        public void RequestSpawn() { SpawnRequests++; IsSpawned = true; }
        public void RequestRemove() { RemoveRequests++; IsSpawned = false; }

        public void Tick(float dt, Vector3 playerPosition, float playerRotation)
        {
            Wrote = false; Rejected = false;
            if (!IsSpawned) return;
            Vector3 forward = new(MathF.Sin(playerRotation), 0f, MathF.Cos(playerRotation));
            ActorPosition = playerPosition + forward * 2.0f;
            ActorYaw = playerRotation;
            if (Driver != null && Driver.TryGetPlacement(out Vector3 p, out float y) && float.IsFinite(p.X + p.Y + p.Z) && float.IsFinite(y)) { ActorPosition = p; ActorYaw = y; }
            if (Driver == null || !HasResolvedSkeleton) return;

            Span<Vector3> pos = stackalloc Vector3[16]; Span<Quaternion> rot = stackalloc Quaternion[16]; Span<Vector3> scl = stackalloc Vector3[16];
            if (!Driver.Solve(dt, RestPos, RestRot, RestScale, pos, rot, scl)) return;
            for (int i = 0; i < 16; i++)
            {
                float q = rot[i].LengthSquared();
                bool bad = !float.IsFinite(pos[i].X + pos[i].Y + pos[i].Z) || !float.IsFinite(scl[i].X + scl[i].Y + scl[i].Z) || !float.IsFinite(q) || q < 0.5f || q > 2f;
                if (bad) { Rejected = true; return; }
            }
            pos.CopyTo(WrittenPos); rot.CopyTo(WrittenRot); scl.CopyTo(WrittenScale);
            Wrote = true;
        }
    }
}
