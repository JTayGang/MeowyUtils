using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using RealDebuffs.Effects.Framework.Materials;

namespace RealDebuffs.Effects.Framework;

/// Back to front: vignette, regions, strokes + their particles, free particles; Over vignettes follow regions, BelowVeil sits between plain and Veil.
public sealed class SceneRenderer
{
    // Per particle: the stroke it is drawn after (-1 = free, -2 = already drawn below the veil) and its resolved material.
    int[] _host = new int[2048];
    int[] _coatHost = new int[16];
    IParticleMaterial?[] _material = new IParticleMaterial?[2048];
    int[] _fogCandidateIndex = new int[64];
    float[] _fogCandidateSize = new float[64];
    byte[] _fogCandidateGrid = new byte[64];

    public void Render(ImDrawListPtr dl, EffectScene scene, Vector2 screenSize, float time, float globalAlpha)
    {
        StudioLighting.Tick(time);
        EnvironmentLighting.Refresh(time);
        var ctx = new MaterialContext(time, PixelScale(screenSize), globalAlpha, (int)screenSize.X, (int)screenSize.Y, scene.Gpu);
        PrepareFogSubdivisions(scene, in ctx);
        MeshDraw.AbortBatch();

        // the Fx layer's under picture lies beneath every CPU draw of this frame, its over picture above them
        var fx = scene.Gpu.Fx;
        if (fx != null)
        {
            fx.Screen = screenSize; fx.Over = false;
            if (scene.Regions.Count > 0 || scene.Strokes.Count > 0 || scene.Vignette.Active || fx.HasUnder) fx.Place?.Invoke(dl, false);
        }
        if (!scene.Vignette.Over) DrawVignette(dl, scene, globalAlpha);
        DrawRegions(dl, scene, in ctx, veil: false);
        DrawBelowVeil(dl, scene, in ctx);
        DrawRegions(dl, scene, in ctx, veil: true);
        if (scene.Vignette.Over) DrawVignette(dl, scene, globalAlpha);
        if (fx != null) fx.Over = true;
        DrawStrokesAndParticles(dl, scene, in ctx);
        if (fx is { HasOver: true }) fx.Place?.Invoke(dl, true);
        FrameProbe.EndFrame(scene);
    }

    void PrepareFogSubdivisions(EffectScene scene, in MaterialContext ctx)
    {
        var particles = CollectionsMarshal.AsSpan(scene.Particles);
        if (_fogCandidateIndex.Length < particles.Length)
        {
            int n = Math.Max(particles.Length, _fogCandidateIndex.Length * 2);
            Array.Resize(ref _fogCandidateIndex, n);
            Array.Resize(ref _fogCandidateSize, n);
            Array.Resize(ref _fogCandidateGrid, n);
        }

        bool gpuFogReady = scene.Gpu.Ready && scene.Gpu.FogReady;
        int count = 0;
        for (int i = 0; i < particles.Length; i++)
        {
            ref var p = ref particles[i];
            p.FogSubdivision = 0;
            if (!gpuFogReady || p.Owner is not (DebuffKind.Amnesia or DebuffKind.Charm)
                || (p.Role != PrimitiveRole.Mist && p.MaterialName is null)
                || scene.Materials.Particle(in p) is not ParticlePuff puff
                || !puff.TryGetFogQuadPx(in p, in ctx, out float quadPx)) continue;
            _fogCandidateIndex[count] = i;
            _fogCandidateSize[count] = quadPx;
            count++;
        }

        if (count == 0) return;
        GpuBatch.PlanFogSubdivisions(_fogCandidateSize.AsSpan(0, count), _fogCandidateGrid.AsSpan(0, count));
        // Only the chosen subdivision is written back; particles are still submitted later in their original order.
        for (int i = 0; i < count; i++)
            particles[_fogCandidateIndex[i]].FogSubdivision = _fogCandidateGrid[i];
    }

    static void DrawVignette(ImDrawListPtr dl, EffectScene scene, float globalAlpha)
    {
        ref readonly var v = ref scene.Vignette;
        if (!v.Active || v.Alpha <= 0.001f) return;

        FrameProbe.Mark(FrameProbe.Phase.Vignette);
        PushColorOverride(v.ColorOverride);
        try
        {
            if (scene.Gpu.Fx is { } fx) fx.Full(FxScreen.Vignette, WithAlpha(v.Tint, 1f), globalAlpha * v.Alpha, v.ThicknessFrac, over: v.Over);
        }
        finally { PopColorOverride(); }
    }

    static void DrawRegions(ImDrawListPtr dl, EffectScene scene, in MaterialContext ctx, bool veil)
    {
        FrameProbe.Mark(FrameProbe.Phase.Regions);
        foreach (var r in scene.Regions)
        {
            if (r.Veil != veil) continue;
            FrameProbe.Owner(r.Owner);
            IRegionMaterial? mat = null;
            PushColorOverride(r.ColorOverride);
            try
            {
                mat = scene.Materials.Region(r.Owner, r.Kind);
                if (DrawGuard.Allowed(mat, r.Owner)) { DrawGuard.Probe?.Invoke(mat!); mat!.Draw(dl, in r, in ctx); DrawGuard.Ok(mat, r.Owner); }
            }
            catch (Exception e) { if (mat != null) DrawGuard.Fail(mat, r.Owner, e); }
            finally { PopColorOverride(); }
        }
    }

    static void DrawBelowVeil(ImDrawListPtr dl, EffectScene scene, in MaterialContext ctx)
    {
        FrameProbe.Mark(FrameProbe.Phase.BelowVeil);
        foreach (ref readonly var p in CollectionsMarshal.AsSpan(scene.Particles))
            if (p.BelowVeil) { FrameProbe.Owner(p.Owner); DrawParticle(dl, in p, scene.Materials.Particle(in p), in ctx); }
        MeshDraw.EndBatch(dl);
    }

    void DrawStrokesAndParticles(ImDrawListPtr dl, EffectScene scene, in MaterialContext ctx)
    {
        FrameProbe.Mark(FrameProbe.Phase.Resolve);
        int pc = scene.Particles.Count;
        if (_host.Length < pc)
        {
            int n = Math.Max(pc, _host.Length * 2);
            _host = new int[n];
            _material = new IParticleMaterial?[n];
        }

        int cc = scene.Coats.Count;
        if (_coatHost.Length < cc) _coatHost = new int[Math.Max(cc, _coatHost.Length * 2)];
        for (int c = 0; c < cc; c++)
        {
            var co = scene.Coats[c];
            _coatHost[c] = -1;
            for (int i = scene.Strokes.Count - 1; i >= 0; i--)
                if (scene.Strokes[i].Owner == co.Owner && scene.Strokes[i].Seed == co.HostSeed) { _coatHost[c] = i; break; }
        }

        // consecutive particles mostly share one stroke and material key, so the last answer per key is kept
        bool anyHosted = false;
        var parts = CollectionsMarshal.AsSpan(scene.Particles);
        var strokes = CollectionsMarshal.AsSpan(scene.Strokes);
        bool mValid = false, hValid = false;
        DebuffKind mOwner = default, hOwner = default; PrimitiveRole mRole = default; string? mName = null; IParticleMaterial? mMat = null; int hSeed = 0, hIdx = -1;
        for (int j = 0; j < pc; j++)
        {
            ref readonly var p = ref parts[j];
            _host[j] = p.BelowVeil ? -2 : -1;
            if (p.BelowVeil) { _material[j] = null; continue; }  // drawn above, before the veil; never looked at again

            IParticleMaterial? mat;
            if (mValid && p.Owner == mOwner && p.Role == mRole && ReferenceEquals(p.MaterialName, mName)) mat = mMat;
            else { mat = scene.Materials.Particle(in p); mOwner = p.Owner; mRole = p.Role; mName = p.MaterialName; mMat = mat; mValid = true; }
            _material[j] = mat;
            if (!p.HasHost || mat is null || !mat.DrawsWithHost) continue;

            int h;
            if (hValid && p.Owner == hOwner && p.HostSeed == hSeed) h = hIdx;
            else
            {
                h = -1;  // the last stroke with this owner and seed wins
                for (int i = strokes.Length - 1; i >= 0; i--)
                    if (strokes[i].Owner == p.Owner && strokes[i].Seed == p.HostSeed) { h = i; break; }
                hOwner = p.Owner; hSeed = p.HostSeed; hIdx = h; hValid = true;
            }
            if (h >= 0) { _host[j] = h; anyHosted = true; }
        }

        FrameProbe.Mark(FrameProbe.Phase.Strokes);
        for (int i = 0; i < scene.Strokes.Count; i++)
        {
            var s = scene.Strokes[i];
            FrameProbe.Owner(s.Owner);
            var stroke = scene.Materials.Stroke(s.Owner, s.Role).Material;
            int layered = -1;  // a host that places the coat among its own passes draws it itself
            if (stroke is ICoatLayeredHost lh)
                for (int c = 0; c < cc; c++)
                    if (_coatHost[c] == i && lh.Layers(scene.Coats[c].Coat)) { layered = c; break; }
            PushColorOverride(s.ColorOverride);
            try
            {
                if (DrawGuard.Allowed(stroke, s.Owner))
                {
                    DrawGuard.Probe?.Invoke(stroke!);
                    if (layered >= 0) ((ICoatLayeredHost)stroke!).DrawWithCoat(dl, in s, in ctx, scene.Coats[layered].Coat, scene.Coats[layered].Alpha);
                    else stroke!.Draw(dl, in s, in ctx);
                    DrawGuard.Ok(stroke!, s.Owner);
                }
            }
            catch (Exception e) { if (stroke != null) DrawGuard.Fail(stroke, s.Owner, e); }
            finally { PopColorOverride(); }

            for (int c = 0; c < cc; c++)
                if (_coatHost[c] == i && c != layered && !(layered >= 0 && ((ICoatLayeredHost)stroke!).Carries(scene.Coats[c].Coat, scene.Coats[layered].Coat)))
                { FrameProbe.Owner(scene.Coats[c].Owner); DrawCoat(dl, scene.Coats[c], in ctx); }

            if (!anyHosted) continue;
            for (int j = 0; j < pc; j++)
                if (_host[j] == i) { FrameProbe.Owner(scene.Particles[j].Owner); DrawParticle(dl, scene.Particles[j], _material[j], in ctx); }
            MeshDraw.EndBatch(dl);  // the next stroke draws on its own
        }

        FrameProbe.Mark(FrameProbe.Phase.Free);
        for (int j = 0; j < pc; j++)
            if (_host[j] == -1) { FrameProbe.Owner(scene.Particles[j].Owner); DrawParticle(dl, scene.Particles[j], _material[j], in ctx); }
        MeshDraw.EndBatch(dl);
    }

    static void DrawCoat(ImDrawListPtr dl, in CoatPrimitive c, in MaterialContext ctx)
    {
        var key = c.Coat.Matter;
        PushColorOverride(c.ColorOverride);
        try
        {
            if (!DrawGuard.Allowed(key, c.Owner)) return;
            DrawGuard.Probe?.Invoke(key); c.Coat.Draw(dl, c.Alpha, in ctx); DrawGuard.Ok(key, c.Owner);
        }
        catch (Exception e) { DrawGuard.Fail(key, c.Owner, e); }
        finally { PopColorOverride(); }
    }

    static void DrawParticle(ImDrawListPtr dl, in ParticlePrimitive p, IParticleMaterial? mat, in MaterialContext ctx)
    {
        if (mat is IBatchedParticleMaterial) MeshDraw.BeginBatch(); else MeshDraw.EndBatch(dl);  // a run of mesh-only drops is staged; anything else draws in its place
        PushColorOverride(p.ColorOverride);
        try
        {
            if (!DrawGuard.Allowed(mat, p.Owner)) return;
            DrawGuard.Probe?.Invoke(mat!); mat!.Draw(dl, in p, in ctx); DrawGuard.Ok(mat, p.Owner);
        }
        catch (Exception e) { if (mat != null) DrawGuard.Fail(mat, p.Owner, e); }
        finally { PopColorOverride(); }
    }
}

/// A material whose Draw throws loses that primitive, not the frame; after Strikes in a row it is quarantined per owner, logged once.
internal static class DrawGuard
{
    public const int Strikes = 3;
    static readonly Dictionary<(object, DebuffKind), int> Fails = new();
    static readonly HashSet<(object, DebuffKind)> Out = new();

    /// Where a quarantine is reported; the host points it at its log.
    public static Action<string>? Log;
    /// Test hook: the harness throws from here to prove a failing material is contained.
    internal static Action<object>? Probe;
    public static int Faults, Quarantined;

    public static bool Allowed(object? material, DebuffKind owner) => material != null && (Out.Count == 0 || !Out.Contains((material, owner)));

    public static void Ok(object material, DebuffKind owner) { if (Fails.Count > 0) Fails.Remove((material, owner)); }

    public static void Fail(object material, DebuffKind owner, Exception e)
    {
        Faults++;
        var key = (material, owner);
        Fails.TryGetValue(key, out int n);
        Fails[key] = ++n;
        if (n < Strikes) return;
        Out.Add(key); Fails.Remove(key); Quarantined = Out.Count;
        Log?.Invoke($"RealDebuffs: {material.GetType().Name} for {owner} threw {Strikes} draws in a row ({e.GetType().Name}: {e.Message}) - leaving it out for the rest of this session; everything else keeps drawing.");
    }

    public static void Reset() { Fails.Clear(); Out.Clear(); Faults = Quarantined = 0; Probe = null; }
}

/// Opt-in per-frame cost recorder shared by plugin and harness; arming applies at the next BeginFrame; counts cover only MeshDraw, draw thread only.
public static class FrameProbe
{
    /// Emit runs from BeginFrame (the scene clear) to the shed; Gap is whatever the host does between shed and render.
    public enum Phase { Emit, Shed, Gap, Vignette, Regions, BelowVeil, Resolve, Strokes, Free, Count }

    static readonly string[] PhaseNames = { "emit", "shed", "gap", "vignette", "regions", "below-veil", "resolve", "strokes", "free" };

    static readonly int Owners = Enum.GetValues<DebuffKind>().Max(k => (int)k) + 1;
    static int FlushSlot => Owners;  // draw time spent copying a staged batch into the draw list, kept apart from whichever owner happened to trigger it

    const int PhaseCount = (int)Phase.Count;
    const int CFrame = PhaseCount, CVert = CFrame + 1, CIdx = CVert + 1, CRes = CIdx + 1, CStroke = CRes + 1, CPart = CStroke + 1, CCoat = CPart + 1, CRegion = CCoat + 1;
    static readonly int CEmit = CRegion + 1;
    static readonly int CDraw = CEmit + Owners;
    static readonly double Ms = 1000.0 / Stopwatch.Frequency;

    public static bool Armed { get; private set; }

    static bool _on;  // latched per frame
    static int _ringLen, _count, _pos;
    static float[][]? _col;
    static long[] _phaseAcc = new long[PhaseCount], _emitAcc = new long[Owners], _drawAcc = new long[Owners + 1];
    static long _frameT0, _t, _curT;
    static int _phase, _cur = -1, _vtx, _idx, _res;

    /// Starts recording the last <paramref name="frames"/> frames; clears what was there.
    public static void Arm(int frames = 600)
    {
        _ringLen = Math.Max(8, frames);
        var col = new float[CDraw + Owners + 1][];
        for (int i = 0; i < col.Length; i++) col[i] = new float[_ringLen];
        _count = _pos = 0;
        _col = col;
        Armed = true;
    }

    /// Stops recording; what was recorded stays readable.
    public static void Disarm() => Armed = false;

    // ---- hooks ----

    public static void BeginFrame()
    {
        _on = Armed;
        if (!_on) return;
        Array.Clear(_phaseAcc); Array.Clear(_emitAcc); Array.Clear(_drawAcc);
        _vtx = _idx = _res = 0; _cur = -1;
        _frameT0 = _t = Stopwatch.GetTimestamp();
        _phase = (int)Phase.Emit;
    }

    /// Ticks to hand back to <see cref="Emit"/>; 0 when disarmed.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Start() => _on ? Stopwatch.GetTimestamp() : 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Emit(DebuffKind owner, long start) { if (start != 0) _emitAcc[(int)owner] += Stopwatch.GetTimestamp() - start; }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Mark(Phase p) { if (_on) MarkSlow(p); }

    static void MarkSlow(Phase p)
    {
        long now = Stopwatch.GetTimestamp();
        CloseOwner(now);
        _phaseAcc[_phase] += now - _t;
        _t = now; _phase = (int)p;
    }

    /// Draw time from here on is this owner's, until the owner changes or a phase mark.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Owner(DebuffKind owner) { if (_on && (int)owner != _cur) OwnerSlow((int)owner); }

    static void OwnerSlow(int slot)
    {
        long now = Stopwatch.GetTimestamp();
        if (_cur >= 0) _drawAcc[_cur] += now - _curT;
        _cur = slot; _curT = now;
    }

    /// Switches draw time to the flush column; give the result back to <see cref="Leave"/>.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Enter() { if (!_on) return -1; int prev = _cur; OwnerSlow(FlushSlot); return prev; }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Leave(int prev) { if (_on) LeaveSlow(prev); }

    static void LeaveSlow(int prev)
    {
        long now = Stopwatch.GetTimestamp();
        _drawAcc[FlushSlot] += now - _curT;
        _cur = prev; _curT = now;
    }

    /// One draw-list reservation of the mesh path.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Reserve(int vertices, int indices) { if (_on) { _res++; _vtx += vertices; _idx += indices; } }

    static void CloseOwner(long now)
    {
        if (_cur < 0) return;
        _drawAcc[_cur] += now - _curT;
        _cur = -1;
    }

    public static void EndFrame(EffectScene scene)
    {
        if (!_on) return;
        _on = false;
        long now = Stopwatch.GetTimestamp();
        CloseOwner(now);
        _phaseAcc[_phase] += now - _t;

        var col = _col!; int i = _pos;
        for (int p = 0; p < PhaseCount; p++) col[p][i] = (float)(_phaseAcc[p] * Ms);
        col[CFrame][i] = (float)((now - _frameT0) * Ms);
        col[CVert][i] = _vtx; col[CIdx][i] = _idx; col[CRes][i] = _res;
        col[CStroke][i] = scene.Strokes.Count; col[CPart][i] = scene.Particles.Count; col[CCoat][i] = scene.Coats.Count; col[CRegion][i] = scene.Regions.Count;
        for (int k = 0; k < Owners; k++) col[CEmit + k][i] = (float)(_emitAcc[k] * Ms);
        for (int k = 0; k <= Owners; k++) col[CDraw + k][i] = (float)(_drawAcc[k] * Ms);
        _pos = (_pos + 1) % _ringLen;
        if (_count < _ringLen) _count++;
    }

    // ---- reading ----

    public readonly record struct Stat(double Avg, double P50, double P95, double P99, double Max);

    static Stat Of(float[] x, int n)
    {
        if (n == 0) return default;
        var s = new float[n]; Array.Copy(x, s, n);  // the ring is not ordered once it wraps, and the statistics do not care
        Array.Sort(s);
        double sum = 0; for (int i = 0; i < n; i++) sum += s[i];
        float P(double q) => s[Math.Min(n - 1, (int)(q * n))];
        return new(sum / n, P(.5), P(.95), P(.99), s[n - 1]);
    }

    public static Stat FrameStat() => Of(_col![CFrame], _count);
    public static Stat Vertices() => Of(_col![CVert], _count);
    public static Stat Indices() => Of(_col![CIdx], _count);
    public static Stat Reservations() => Of(_col![CRes], _count);
    public static Stat Strokes() => Of(_col![CStroke], _count);
    public static Stat Particles() => Of(_col![CPart], _count);
    public static Stat Coats() => Of(_col![CCoat], _count);
    public static Stat Regions() => Of(_col![CRegion], _count);

    public static string[] Report()
    {
        if (_col is null || _count == 0) return new[] { "FrameProbe: nothing recorded (arm it, let some frames draw, then ask again)." };
        var o = new List<string> { $"FrameProbe: last {_count} frames (ms unless noted)", "phase              avg       p50       p95       p99       max" };
        string Row(string name, Stat s, string f = "F3") => $"{name,-12} {s.Avg.ToString(f),9} {s.P50.ToString(f),9} {s.P95.ToString(f),9} {s.P99.ToString(f),9} {s.Max.ToString(f),9}";
        for (int p = 0; p < PhaseCount; p++) o.Add(Row(PhaseNames[p], Of(_col[p], _count)));
        o.Add(Row("FRAME", Of(_col[CFrame], _count)));
        o.Add("per frame          avg       p50       p95       p99       max");
        o.Add(Row("vertices", Vertices(), "F0")); o.Add(Row("indices", Indices(), "F0")); o.Add(Row("reservations", Reservations(), "F0"));
        o.Add(Row("strokes", Strokes(), "F0")); o.Add(Row("particles", Particles(), "F0")); o.Add(Row("coats", Coats(), "F0")); o.Add(Row("regions", Regions(), "F0"));
        o.Add("owner         emit avg  emit p95  emit max |  draw avg  draw p95  draw max");
        string Own(string name, Stat e, Stat d) => $"{name,-12} {e.Avg,8:F3}  {e.P95,8:F3}  {e.Max,8:F3} | {d.Avg,8:F3}  {d.P95,8:F3}  {d.Max,8:F3}";
        for (int k = 0; k < Owners; k++)
        {
            var e = Of(_col[CEmit + k], _count); var d = Of(_col[CDraw + k], _count);
            if (e.Max > 0 || d.Max > 0) o.Add(Own(((DebuffKind)k).ToString(), e, d));
        }
        var fl = Of(_col[CDraw + FlushSlot], _count);
        if (fl.Max > 0) o.Add(Own("(flush)", default, fl));
        return o.ToArray();
    }

}
