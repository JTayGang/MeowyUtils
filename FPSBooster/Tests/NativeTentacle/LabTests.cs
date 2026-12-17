using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Services;
using FPSBooster;

namespace NativeTentacleTests;

sealed class FakePlayer : IPlayerCharacter
{
    public Vector3 P; public float R; public bool Throw;
    public nint Address => 1;
    public Vector3 Position => Throw ? throw new InvalidOperationException("scripted player failure") : P;
    public float Rotation => R;
}
sealed class FakeObjects : IObjectTable { public FakePlayer? Player; public IPlayerCharacter? LocalPlayer => Player; }
sealed class FakeFramework : IFramework
{
    public event IFramework.OnUpdateDelegate? Update;
    public void Raise() => Update?.Invoke(this);
    public int Subscribers => Update?.GetInvocationList().Length ?? 0;
}
sealed class FakeLog : IPluginLog
{
    public readonly List<string> Warnings = new();
    public void Warning(string messageTemplate, params object[] values) => Warnings.Add(messageTemplate);
    public void Warning(Exception exception, string messageTemplate, params object[] values) => Warnings.Add(messageTemplate + " | " + exception.GetType().Name);
}

/// TentacleLab, compiled from the plugin's own source, run against stand-ins for the player, the framework, the camera and the probe.
sealed unsafe class LabHarness
{
    public readonly FakePlayer Player = new() { P = new Vector3(0, 0, -2), R = 0f };
    public readonly FakeObjects Objects;
    public readonly FakeFramework Framework = new();
    public readonly FakeLog Log = new();
    public readonly NativeSkeletalModelProbe Probe = new();
    public readonly TentacleLab Lab;
    public double Clock;
    public float Dt = 1f / 60f;

    public LabHarness(PureTests.Chain? chain, bool attachProbe = true)
    {
        Objects = new FakeObjects { Player = Player };
        Lab = new TentacleLab(Objects, Framework, Log, () => Clock);   // before the probe, as Plugin.cs does
        if (attachProbe) Lab.AttachProbe(Probe);
        if (chain != null)
        {
            Array.Copy(chain.Pos, Probe.RestPos, 16); Array.Copy(chain.Rot, Probe.RestRot, 16); Array.Copy(chain.Scale, Probe.RestScale, 16);
            Probe.IsSpawned = true; Probe.HasResolvedSkeleton = true; Probe.RestPoseVersion = 1;
        }
        // a fixed camera looking at the spot 2 yalms in front of the player's start
        var view = Matrix4x4.CreateLookAt(new Vector3(3.2f, 1.5f, -4.6f), new Vector3(0f, 0.9f, 0f), Vector3.UnitY);
        var proj = Matrix4x4.CreatePerspectiveFieldOfView(45f * MathF.PI / 180f, 1280f / 720f, 0.1f, 200f);
        CollisionProbe.ViewProjection = view * proj; CollisionProbe.Projection = proj;
        CollisionProbe.HaveProjection = true; CollisionProbe.ThrowOnProjection = false; CollisionProbe.HaveGround = true;
    }

    public void Click(params string[] checkboxes) { foreach (var c in checkboxes) UiScript.Toggle.Add(c); Lab.Draw(); }

    /// One game frame: the player moves, framework update runs (the lab first, as in Plugin.cs), then the probe's tick.
    public void Frame(bool move = true)
    {
        Clock += Dt;
        if (move) { Player.P = new Vector3(0.35f * (float)Clock, Player.P.Y, -2f); Player.R = 0.35f * MathF.Sin(0.5f * (float)Clock); }
        Framework.Raise();
        Probe.Tick(Dt, Player.P, Player.R);
    }

    public void Overlay()
    {
        StubDrawList.Reset(LabDraw.Handle);
        Lab.DrawOverlay();
    }
}

static unsafe class LabTests
{
    const float R0 = 0.03f;

    public static void Run()
    {
        T.Section("H. TentacleLab, compiled from the plugin's own source and run against stand-ins for Dalamud and the game");
        StubDrawList.Init();
        Ui(); Alignment(); OverlayOnly(); Resync(); Lifecycle(); Faults();
    }

    // ---- UI path -------------------------------------------------------------------------------------------------

    static void Ui()
    {
        UiScript.Toggle.Clear(); UiScript.Press.Clear(); UiScript.Texts.Clear();
        var h = new LabHarness(null);
        h.Lab.Draw();
        T.Check("Draw() runs (every tab section) before anything is switched on", UiScript.Texts.Count > 10, $"{UiScript.Texts.Count} text items");

        h.Click("World tentacle: the rig above");
        T.Check("a click on the world-tentacle checkbox reaches the overlay", h.Lab.Overlay.ShowWorld);
        h.Click("Reference: RealDebuffs' Disease effect");
        T.Check("a click on the reference checkbox reaches the overlay", h.Lab.Overlay.ShowClassic);

        UiScript.Press.Add("Spawn the native test model"); h.Lab.Draw();
        T.Check("the spawn button asks the probe to spawn", h.Probe.SpawnRequests == 1);
        UiScript.Press.Add("Remove the native test model"); h.Lab.Draw();
        T.Check("the remove button asks the probe to remove", h.Probe.RemoveRequests == 1);

        UiScript.Press.Add("Copy Tentacle Lab report"); h.Lab.Draw();
        T.Check("the report copies to the clipboard and describes the lab", UiScript.Clipboard.Contains("FPSBooster Tentacle Lab") && UiScript.Clipboard.Contains("Overlay:"), $"{UiScript.Clipboard.Length} chars");
    }

    // ---- the main check: do the bones land where the overlay says? ---------------------------------------------------

    /// Worst distance, as a fraction of length, between the skinned tube's ring centres (model space, taken to world with the
    /// game's convention) and the rig's own world-space curve. This is what the on-screen trace lets you see in game.
    static (float worst, float root, float placement, int poses) Measure(PureTests.Chain chain, float gameYawSign, bool flip)
    {
        UiScript.Toggle.Clear();
        CollisionProbe.GroundY = 0.35f;
        var h = new LabHarness(chain);
        h.Click("Drive the native model", "World tentacle: the rig above");
        if (flip) h.Click("Debug: flip the sign of the model's yaw");

        var tube = PureTests.BuildTube(chain, R0);
        var dense = new Vector3[64];
        float worst = 0f, rootErr = 0f, placeErr = 0f; int poses = 0;
        for (int f = 1; f <= 700; f++)
        {
            h.Frame();
            if (f < 260 || f % 17 != 0 || !h.Probe.Wrote) continue;

            var rig = h.Lab.Rig; float L = rig.Length;
            rig.SampleDense(dense);
            var q = Quaternion.CreateFromAxisAngle(Vector3.UnitY, gameYawSign * h.Probe.ActorYaw);
            Vector3 ToWorld(Vector3 m) => h.Probe.ActorPosition + Vector3.Transform(m, q);

            var skinned = PureTests.Skin(tube, chain, h.Probe.WrittenPos, h.Probe.WrittenRot, h.Probe.WrittenScale);
            poses++;
            rootErr = MathF.Max(rootErr, Vector3.Distance(ToWorld(h.Probe.WrittenPos[0]), rig.Strand.Pos[0]) / L);
            placeErr = MathF.Max(placeErr, MathF.Abs(h.Probe.ActorPosition.Y - 0.35f));
            for (int st = 0; st < tube.Stations; st++)
            {
                float s = tube.StationS(st); if (s < 0.5f || s > 14.5f) continue;
                Vector3 c = default; for (int k = 0; k < tube.PerRing; k++) c += skinned[st * tube.PerRing + k];
                c = ToWorld(c / tube.PerRing);
                float near = float.MaxValue; for (int d = 0; d < 63; d++) near = MathF.Min(near, PureTests.DistToSegment(c, dense[d], dense[d + 1]));
                worst = MathF.Max(worst, near / L);
            }
        }
        h.Lab.Dispose();
        return (worst, rootErr, placeErr, poses);
    }

    static void Alignment()
    {
        T.Section("H2. The bones the lab writes, skinned onto a tube and taken to world space, against the rig's own world curve");
        float limit = 2f * 0.5f * R0 / 1.5f;   // one tube radius, as in the pure tests (the 16-bone resolution limit measured in section E)
        foreach (var chain in new[] { PureTests.Conventions_()[0], PureTests.Conventions_()[3], PureTests.Conventions_()[4] })
        {
            var a = Measure(chain, +1f, flip: false);
            T.Check($"game yaw matches the lab's assumption ({chain.Name}): ring centres within one tube radius of the rig's curve", a.worst < limit && a.poses > 10,
                $"{a.worst * 100:F2}% (limit {limit * 100:F1}%), {a.poses} poses");
            T.Check("  bone 0 sits on the rig's root", a.root < 0.002f, $"{a.root * 100:F3}%");
            T.Check("  the actor stands on the sampled ground (planted root)", a.placement < 1e-4f, $"off by {a.placement:E1}");

            var b = Measure(chain, -1f, flip: false);
            var c = Measure(chain, -1f, flip: true);
            T.Check($"game yaw opposite to the assumption: the mismatch is detectable (this is what the on-screen trace would show)", b.worst > 4f * a.worst && b.worst > 0.05f, $"{b.worst * 100:F1}% vs {a.worst * 100:F2}%");
            T.Check("  and the debug flip switch repairs it", c.worst < limit, $"{c.worst * 100:F2}%");
        }
    }

    // ---- overlay and drawing -------------------------------------------------------------------------------------

    static void OverlayOnly()
    {
        T.Section("H3. Overlay only (no native model), and the trace");
        UiScript.Toggle.Clear(); UiScript.TextDraws = 0;
        CollisionProbe.GroundY = 0f;
        var h = new LabHarness(null, attachProbe: false);
        h.Click("World tentacle: the rig above", "Trace the driven bone positions");
        int maxVerts = 0;
        for (int f = 0; f < 240; f++) { h.Frame(); h.Overlay(); maxVerts = Math.Max(maxVerts, StubDrawList.VtxCount); }
        T.Check("with no probe the rig still runs and the world tentacle is drawn", h.Lab.Rig.Age > 3f && h.Lab.Overlay.LastWorldVisible && maxVerts > 2000, $"age {h.Lab.Rig.Age:F1}s, peak {maxVerts} verts");
        T.Check("it is not claiming the actor (no placement request)", !h.Lab.TryGetPlacement(out _, out _));
        T.Check("the bone trace draws its labels", UiScript.TextDraws > 0, $"{UiScript.TextDraws} labels");
        T.Check("no renderer fault", h.Lab.Overlay.Fault == null && h.Log.Warnings.Count == 0, string.Join(";", h.Log.Warnings));

        h.Click("World tentacle: the rig above", "Trace the driven bone positions");
        for (int f = 0; f < 120; f++) { h.Frame(); h.Overlay(); }
        T.Check("switched off, the rig goes idle and nothing is drawn", StubDrawList.VtxCount == 0);
        h.Lab.Dispose();
    }

    static void Resync()
    {
        T.Section("H4. A respawned model (new rest pose) is picked up");
        UiScript.Toggle.Clear(); CollisionProbe.GroundY = 0f;
        var first = PureTests.Conventions_()[0]; var second = PureTests.Conventions_()[2];
        var h = new LabHarness(first);
        h.Click("Drive the native model", "World tentacle: the rig above");
        for (int f = 0; f < 120; f++) h.Frame();
        T.Check("driving with the first rest pose", h.Probe.Wrote);

        Array.Copy(second.Pos, h.Probe.RestPos, 16); Array.Copy(second.Rot, h.Probe.RestRot, 16); Array.Copy(second.Scale, h.Probe.RestScale, 16);
        h.Probe.RestPoseVersion = 2;
        int wrote = 0; for (int f = 0; f < 10; f++) { h.Frame(); if (h.Probe.Wrote) wrote++; }
        T.Check("after a new rest pose it keeps driving (no stale solver, no gap longer than a frame or two)", wrote >= 8, $"{wrote}/10 frames wrote");

        h.Probe.HasResolvedSkeleton = false;
        h.Frame();
        T.Check("while the skeleton is unresolved nothing is written", !h.Probe.Wrote);
        h.Lab.Dispose();
    }

    static void Lifecycle()
    {
        T.Section("H5. Lifecycle");
        UiScript.Toggle.Clear(); CollisionProbe.GroundY = 0f;
        var h = new LabHarness(PureTests.Conventions_()[0]);
        h.Click("Drive the native model", "World tentacle: the rig above");
        for (int f = 0; f < 30; f++) h.Frame();
        T.Check("the driver is attached while driving", ReferenceEquals(h.Probe.Driver, h.Lab));
        h.Click("Drive the native model");
        T.Check("unticking the driver detaches it (the probe goes back to its own test curve)", h.Probe.Driver == null);
        h.Click("Drive the native model");
        h.Lab.Dispose();
        T.Check("Dispose unsubscribes from the framework", h.Framework.Subscribers == 0);
        T.Check("Dispose detaches the driver", h.Probe.Driver == null);
        float age = h.Lab.Rig.Age; for (int f = 0; f < 30; f++) h.Frame();
        T.Check("after Dispose the rig no longer steps", h.Lab.Rig.Age == age);
    }

    static void Faults()
    {
        T.Section("H6. Faults stay contained and are logged once");
        UiScript.Toggle.Clear(); CollisionProbe.GroundY = 0f;
        var h = new LabHarness(null, attachProbe: false);
        h.Click("World tentacle: the rig above");
        for (int f = 0; f < 60; f++) { h.Frame(); h.Overlay(); }

        CollisionProbe.ThrowOnProjection = true;
        bool threw = false;
        try { for (int f = 0; f < 8; f++) { h.Frame(); h.Overlay(); } } catch { threw = true; }
        T.Check("a failing camera capture does not propagate out of the draw callback", !threw);
        int afterDraw = h.Log.Warnings.Count;
        T.Check("and it is logged once, not every frame", afterDraw == 1, $"{afterDraw} log lines for 8 failing frames");
        CollisionProbe.ThrowOnProjection = false;

        h.Player.Throw = true;
        try { for (int f = 0; f < 8; f++) h.Frame(); } catch { threw = true; }
        T.Check("a failing framework update does not propagate either", !threw);
        T.Check("and it is also logged once", h.Log.Warnings.Count == afterDraw + 1, $"{h.Log.Warnings.Count - afterDraw} new log lines for 8 failing frames");
        h.Player.Throw = false;
        for (int f = 0; f < 5; f++) h.Frame();
        T.Check("it recovers when the player comes back", h.Lab.Rig.Age > 0f);
        h.Lab.Dispose();

        // a driver that is attached but not asked to drive must not claim the actor or write bones
        var g = new LabHarness(PureTests.Conventions_()[0]);
        g.Probe.Driver = g.Lab;
        for (int f = 0; f < 10; f++) g.Frame();
        T.Check("attached but not switched on: no placement claim, nothing written", !g.Probe.Wrote && !g.Lab.TryGetPlacement(out _, out _));
        g.Lab.Dispose();
    }
}
