using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace RealDebuffs.Effects.Framework;

/// Opt-in per-frame cost recorder shared by plugin and harness; arming applies at the next BeginFrame; draw thread only.
public static class FrameProbe
{
    /// Emit runs from BeginFrame (the scene clear) to the shed; Gap is whatever the host does between shed and render.
    public enum Phase { Emit, Shed, Gap, Vignette, Regions, BelowVeil, Resolve, Strokes, Free, Count }

    static readonly string[] PhaseNames = { "emit", "shed", "gap", "vignette", "regions", "below-veil", "resolve", "strokes", "free" };

    static readonly int Owners = Enum.GetValues<DebuffKind>().Max(k => (int)k) + 1;
    const int PhaseCount = (int)Phase.Count;
    const int CFrame = PhaseCount, CTube = CFrame + 1, CRibbon = CTube + 1, CSolid = CRibbon + 1, CFx = CSolid + 1, CStroke = CFx + 1, CPart = CStroke + 1, CCoat = CPart + 1, CRegion = CCoat + 1;
    static readonly int CEmit = CRegion + 1;
    static readonly int CDraw = CEmit + Owners;
    static readonly double Ms = 1000.0 / Stopwatch.Frequency;

    public static bool Armed { get; private set; }

    static bool _on;  // latched per frame
    static int _ringLen, _count, _pos;
    static float[][]? _col;
    static long[] _phaseAcc = new long[PhaseCount], _emitAcc = new long[Owners], _drawAcc = new long[Owners];
    static long _frameT0, _t, _curT;
    static int _phase, _cur = -1;

    /// Starts recording the last <paramref name="frames"/> frames; clears what was there.
    public static void Arm(int frames = 600)
    {
        _ringLen = Math.Max(8, frames);
        var col = new float[CDraw + Owners][];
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
        _cur = -1;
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
        var gpu = scene.Gpu;
        var under = gpu.HasUnder ? gpu.Under : null;
        col[CTube][i] = gpu.RowCount;
        col[CRibbon][i] = gpu.RibbonRowCount + (under?.RibbonRowCount ?? 0);
        col[CSolid][i] = gpu.SolidCount + gpu.DropCount;
        int fx = 0;
        if (gpu.Fx is { } f) foreach (var bucket in f.B) fx += bucket.Count;
        col[CFx][i] = fx;
        col[CStroke][i] = scene.Strokes.Count; col[CPart][i] = scene.Particles.Count; col[CCoat][i] = scene.Coats.Count; col[CRegion][i] = scene.Regions.Count;
        for (int k = 0; k < Owners; k++) col[CEmit + k][i] = (float)(_emitAcc[k] * Ms);
        for (int k = 0; k < Owners; k++) col[CDraw + k][i] = (float)(_drawAcc[k] * Ms);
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
    public static Stat TubeRows() => Of(_col![CTube], _count);
    public static Stat RibbonRows() => Of(_col![CRibbon], _count);
    public static Stat Solids() => Of(_col![CSolid], _count);
    public static Stat FxInstances() => Of(_col![CFx], _count);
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
        o.Add(Row("tube rows", TubeRows(), "F0")); o.Add(Row("ribbon rows", RibbonRows(), "F0")); o.Add(Row("solids+drops", Solids(), "F0")); o.Add(Row("fx instances", FxInstances(), "F0"));
        o.Add(Row("strokes", Strokes(), "F0")); o.Add(Row("particles", Particles(), "F0")); o.Add(Row("coats", Coats(), "F0")); o.Add(Row("regions", Regions(), "F0"));
        o.Add("owner         emit avg  emit p95  emit max |  draw avg  draw p95  draw max");
        string Own(string name, Stat e, Stat d) => $"{name,-12} {e.Avg,8:F3}  {e.P95,8:F3}  {e.Max,8:F3} | {d.Avg,8:F3}  {d.P95,8:F3}  {d.Max,8:F3}";
        for (int k = 0; k < Owners; k++)
        {
            var e = Of(_col[CEmit + k], _count); var d = Of(_col[CDraw + k], _count);
            if (e.Max > 0 || d.Max > 0) o.Add(Own(((DebuffKind)k).ToString(), e, d));
        }
        return o.ToArray();
    }

}
